#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

public sealed partial class JavaPeerScanner
{
	const int MaxBaseSynthesisDepth = 4;
	const string ResourceDesignerTypePrefix = "_Microsoft.Android.Resource.Designer.Resource+";

	enum RawArgKind { Int32, Int64, Null, String, Param }
	readonly record struct RawArg (RawArgKind Kind, long Value = 0, string? Text = null);

	Dictionary<MethodDefinitionHandle, (string OwnJniSignature, string SuperArgumentsString)> AnalyzeConstructorSuperArguments (
		TypeDefinition typeDef,
		AssemblyIndex index,
		List<BaseCtorInfo> baseRegisteredCtors,
		out HashSet<string> directlyUsedBaseSignatures,
		out bool hasUnresolvedBaseCall,
		int depth = 0)
	{
		directlyUsedBaseSignatures = new HashSet<string> (StringComparer.Ordinal);
		hasUnresolvedBaseCall = false;
		var results = new Dictionary<MethodDefinitionHandle, (string, string)> ();

		if (depth >= MaxBaseSynthesisDepth ||
		    typeDef.GetGenericParameters ().Count > 0 ||
		    !TryResolveBaseType (typeDef, index, out var baseTypeDef, out var baseHandle, out var baseIndex, out _, out _, out var baseTypeRef)) {
			return results;
		}

		bool baseDoNotGenerateAcw = baseIndex.RegisterInfoByType.TryGetValue (baseHandle, out var baseReg) && baseReg.DoNotGenerateAcw;
		var availableBaseSignatures = new HashSet<string> (StringComparer.Ordinal);
		foreach (var baseCtor in baseRegisteredCtors) {
			if (baseCtor.RegisterInfo.Signature is string sig) {
				availableBaseSignatures.Add (sig);
			}
		}

		var scratchArgs = new List<RawArg> (4);
		foreach (var methodHandle in typeDef.GetMethods ()) {
			var methodDef = index.Reader.GetMethodDefinition (methodHandle);
			if ((methodDef.Attributes & MethodAttributes.Static) != 0 ||
			    !index.Reader.StringComparer.Equals (methodDef.Name, ".ctor")) {
				continue;
			}

			var sig = methodDef.DecodeSignature (index.TypeRefSignatureProvider, index);
			if (IsActivationConstructor (sig.ParameterTypes)) {
				continue;
			}

			bool hasRegistration = TryGetMethodRegisterInfo (methodDef, index, out var registerInfo, out var exportInfo);
			if (hasRegistration && exportInfo is null) {
				if (registerInfo?.Signature is string explicitSig) {
					directlyUsedBaseSignatures.Add (explicitSig);
				}
				continue;
			}

			var body = index.TryGetMethodBody (methodDef);
			if (body is null ||
			    !TryScanConstructorBody (
				    typeDef,
				    body,
				    index,
				    baseTypeDef,
				    baseIndex,
				    baseTypeRef,
				    baseDoNotGenerateAcw,
				    availableBaseSignatures,
				    baseRegisteredCtors,
				    scratchArgs,
				    depth,
				    out var targetBaseJniSignature,
				    out var capturedArgs,
				    out bool isSelfChain)) {
				hasUnresolvedBaseCall = true;
				continue;
			}

			if (isSelfChain) {
				continue;
			}

			if (targetBaseJniSignature is not null) {
				directlyUsedBaseSignatures.Add (targetBaseJniSignature);
			}

			if (hasRegistration || capturedArgs is null || targetBaseJniSignature is null) {
				continue;
			}

			var access = methodDef.Attributes & MethodAttributes.MemberAccessMask;
			bool isPublic = access == MethodAttributes.Public;
			bool isFamily = access is MethodAttributes.Family or MethodAttributes.FamORAssem;
			if (!isPublic && !isFamily) {
				continue;
			}

			if (BuildJniCtorSignature (sig) is not string ownJniSignature ||
			    (!isPublic && !availableBaseSignatures.Contains (ownJniSignature))) {
				continue;
			}

			var ownJniParams = JniSignatureHelper.ParseParameters (ownJniSignature);
			var targetBaseJniParams = JniSignatureHelper.ParseParameters (targetBaseJniSignature);
			if (capturedArgs.Length != targetBaseJniParams.Count ||
			    !TryFormatCapturedArguments (capturedArgs, ownJniParams, targetBaseJniParams, out var superArgs, out bool isIdentity) ||
			    (targetBaseJniSignature == ownJniSignature && isIdentity)) {
				continue;
			}

			if (HasValidSuperArgumentReferences (superArgs, ownJniParams.Count)) {
				results [methodHandle] = (ownJniSignature, superArgs);
			}
		}

		return results;
	}

	bool TryScanConstructorBody (
		TypeDefinition currentTypeDef,
		MethodBodyBlock body,
		AssemblyIndex index,
		TypeDefinition baseTypeDef,
		AssemblyIndex baseIndex,
		TypeRefData baseTypeRef,
		bool baseDoNotGenerateAcw,
		HashSet<string> availableBaseSignatures,
		List<BaseCtorInfo> baseRegisteredCtors,
		List<RawArg> scratchArgs,
		int depth,
		out string? baseJniSignature,
		out RawArg []? capturedArgs,
		out bool isSelfChain)
	{
		baseJniSignature = null;
		capturedArgs = null;
		isSelfChain = false;
		scratchArgs.Clear ();

		Dictionary<EntityHandle, int>? capturedParamFields = null;
		Dictionary<int, RawArg>? spilledLocals = null;
		bool collecting = false;
		bool pendingFieldLoadThis = false;
		int baseCallCount = 0;
		int selfCallCount = 0;
		var reader = body.GetILReader ();

		void ResetCollecting ()
		{
			collecting = false;
			pendingFieldLoadThis = false;
			scratchArgs.Clear ();
			spilledLocals?.Clear ();
		}

		void ResetBeforePush ()
		{
			if (pendingFieldLoadThis) {
				scratchArgs.Clear ();
				spilledLocals?.Clear ();
				pendingFieldLoadThis = false;
			}
		}

		while (reader.RemainingBytes > 0) {
			byte b1 = reader.ReadByte ();
			ILOpCode op;
			if (b1 == 0xFE) {
				if (reader.RemainingBytes < 1) {
					return false;
				}
				op = (ILOpCode) (0xFE00 | reader.ReadByte ());
			} else {
				op = (ILOpCode) b1;
			}

			if (op == ILOpCode.Nop) {
				continue;
			}

			if (op == ILOpCode.Ldarg_0) {
				if (!collecting) {
					collecting = true;
					pendingFieldLoadThis = false;
					scratchArgs.Clear ();
				} else if (!pendingFieldLoadThis) {
					pendingFieldLoadThis = true;
				} else {
					scratchArgs.Clear ();
				}
				continue;
			}

			if (op is >= ILOpCode.Ldc_i4_m1 and <= ILOpCode.Ldc_i4_8) {
				if (collecting) {
					ResetBeforePush ();
					scratchArgs.Add (new RawArg (RawArgKind.Int32, (int) op - (int) ILOpCode.Ldc_i4_0));
				}
				continue;
			}

			if (op is ILOpCode.Ldc_i4_s or ILOpCode.Ldc_i4) {
				int need = op == ILOpCode.Ldc_i4_s ? 1 : 4;
				if (reader.RemainingBytes < need) {
					return false;
				}
				int val = op == ILOpCode.Ldc_i4_s ? reader.ReadSByte () : reader.ReadInt32 ();
				if (collecting) {
					ResetBeforePush ();
					scratchArgs.Add (new RawArg (RawArgKind.Int32, val));
				}
				continue;
			}

			if (op is ILOpCode.Conv_i8 or ILOpCode.Conv_u8) {
				if (collecting && !pendingFieldLoadThis && scratchArgs.Count > 0 && scratchArgs [^1].Kind == RawArgKind.Int32) {
					long widened = op == ILOpCode.Conv_u8 ? (uint) (int) scratchArgs [^1].Value : scratchArgs [^1].Value;
					scratchArgs [^1] = new RawArg (RawArgKind.Int64, widened);
				} else {
					collecting = false;
					pendingFieldLoadThis = false;
					scratchArgs.Clear ();
				}
				continue;
			}

			if (op == ILOpCode.Ldc_i8) {
				if (reader.RemainingBytes < 8) {
					return false;
				}
				long val = reader.ReadInt64 ();
				if (collecting) {
					ResetBeforePush ();
					scratchArgs.Add (new RawArg (RawArgKind.Int64, val));
				}
				continue;
			}

			if (op == ILOpCode.Ldnull) {
				if (collecting) {
					ResetBeforePush ();
					scratchArgs.Add (new RawArg (RawArgKind.Null));
				}
				continue;
			}

			if (op == ILOpCode.Ldstr) {
				if (reader.RemainingBytes < 4) {
					return false;
				}
				var strHandle = MetadataTokens.Handle (reader.ReadInt32 ());
				if (collecting && strHandle.Kind == HandleKind.UserString) {
					ResetBeforePush ();
					scratchArgs.Add (new RawArg (RawArgKind.String, Text: index.Reader.GetUserString ((UserStringHandle) strHandle)));
				} else {
					collecting = false;
					pendingFieldLoadThis = false;
					scratchArgs.Clear ();
				}
				continue;
			}

			if (op is ILOpCode.Ldarg_1 or ILOpCode.Ldarg_2 or ILOpCode.Ldarg_3 or ILOpCode.Ldarg_s or ILOpCode.Ldarg) {
				int argOrdinal;
				if (op is ILOpCode.Ldarg_s && reader.RemainingBytes >= 1) {
					argOrdinal = reader.ReadByte ();
				} else if (op is ILOpCode.Ldarg && reader.RemainingBytes >= 2) {
					argOrdinal = reader.ReadUInt16 ();
				} else if (op is ILOpCode.Ldarg_1 or ILOpCode.Ldarg_2 or ILOpCode.Ldarg_3) {
					argOrdinal = (int) op - (int) ILOpCode.Ldarg_0;
				} else {
					return false;
				}

				if (argOrdinal == 0) {
					if (!collecting) {
						collecting = true;
						pendingFieldLoadThis = false;
						scratchArgs.Clear ();
					} else if (!pendingFieldLoadThis) {
						pendingFieldLoadThis = true;
					} else {
						scratchArgs.Clear ();
					}
				} else if (collecting) {
					ResetBeforePush ();
					scratchArgs.Add (new RawArg (RawArgKind.Param, argOrdinal - 1));
				}
				continue;
			}

			if (op is ILOpCode.Stloc_0 or ILOpCode.Stloc_1 or ILOpCode.Stloc_2 or ILOpCode.Stloc_3 or ILOpCode.Stloc_s or ILOpCode.Stloc) {
				int localIdx;
				if (op == ILOpCode.Stloc_s && reader.RemainingBytes >= 1) {
					localIdx = reader.ReadByte ();
				} else if (op == ILOpCode.Stloc && reader.RemainingBytes >= 2) {
					localIdx = reader.ReadUInt16 ();
				} else if (op is >= ILOpCode.Stloc_0 and <= ILOpCode.Stloc_3) {
					localIdx = (int) op - (int) ILOpCode.Stloc_0;
				} else {
					return false;
				}

				if (collecting && !pendingFieldLoadThis && scratchArgs.Count > 0) {
					(spilledLocals ??= new ()) [localIdx] = scratchArgs [^1];
					scratchArgs.RemoveAt (scratchArgs.Count - 1);
				} else {
					ResetCollecting ();
				}
				continue;
			}

			if (op is ILOpCode.Ldloc_0 or ILOpCode.Ldloc_1 or ILOpCode.Ldloc_2 or ILOpCode.Ldloc_3 or ILOpCode.Ldloc_s or ILOpCode.Ldloc) {
				int localIdx;
				if (op == ILOpCode.Ldloc_s && reader.RemainingBytes >= 1) {
					localIdx = reader.ReadByte ();
				} else if (op == ILOpCode.Ldloc && reader.RemainingBytes >= 2) {
					localIdx = reader.ReadUInt16 ();
				} else if (op is >= ILOpCode.Ldloc_0 and <= ILOpCode.Ldloc_3) {
					localIdx = (int) op - (int) ILOpCode.Ldloc_0;
				} else {
					return false;
				}

				if (collecting && spilledLocals is not null && spilledLocals.TryGetValue (localIdx, out var spilled)) {
					ResetBeforePush ();
					scratchArgs.Add (spilled);
				} else {
					ResetCollecting ();
				}
				continue;
			}

			if (op is ILOpCode.Ldloca_s or ILOpCode.Ldloca) {
				int need = op == ILOpCode.Ldloca_s ? 1 : 2;
				if (reader.RemainingBytes < need) {
					return false;
				}
				int localIdx = op == ILOpCode.Ldloca_s ? reader.ReadByte () : reader.ReadUInt16 ();
				spilledLocals?.Remove (localIdx);
				ResetCollecting ();
				continue;
			}

			if (op == ILOpCode.Stfld) {
				if (reader.RemainingBytes < 4) {
					return false;
				}
				var fieldHandle = MetadataTokens.EntityHandle (reader.ReadInt32 ());
				if (baseCallCount == 0 &&
				    selfCallCount == 0 &&
				    collecting &&
				    !pendingFieldLoadThis &&
				    scratchArgs.Count == 1 &&
				    scratchArgs [0].Kind == RawArgKind.Param &&
				    (capturedParamFields is null || !capturedParamFields.ContainsKey (fieldHandle))) {
					(capturedParamFields ??= new ()) [fieldHandle] = (int) scratchArgs [0].Value;
				} else {
					capturedParamFields?.Remove (fieldHandle);
				}
				ResetCollecting ();
				continue;
			}

			if (op == ILOpCode.Ldflda) {
				if (reader.RemainingBytes < 4) {
					return false;
				}
				capturedParamFields?.Remove (MetadataTokens.EntityHandle (reader.ReadInt32 ()));
				ResetCollecting ();
				continue;
			}

			if (op == ILOpCode.Ldfld) {
				if (reader.RemainingBytes < 4) {
					return false;
				}
				var fieldHandle = MetadataTokens.EntityHandle (reader.ReadInt32 ());
				if (collecting &&
				    pendingFieldLoadThis &&
				    capturedParamFields is not null &&
				    capturedParamFields.TryGetValue (fieldHandle, out int capturedIdx)) {
					pendingFieldLoadThis = false;
					scratchArgs.Add (new RawArg (RawArgKind.Param, capturedIdx));
				} else {
					ResetCollecting ();
				}
				continue;
			}

			if (op == ILOpCode.Call) {
				if (reader.RemainingBytes < 4) {
					return false;
				}
				var callHandle = MetadataTokens.EntityHandle (reader.ReadInt32 ());
				if (IsSameTypeConstructorCall (callHandle, currentTypeDef, index)) {
					selfCallCount++;
					ResetCollecting ();
				} else if (TryMatchBaseConstructor (
					callHandle,
					index,
					baseTypeDef,
					baseIndex,
					baseTypeRef,
					baseDoNotGenerateAcw,
					availableBaseSignatures,
					baseRegisteredCtors,
					depth,
					out var matchedSig)) {
					baseCallCount++;
					baseJniSignature = matchedSig;
					capturedArgs = collecting && !pendingFieldLoadThis ? scratchArgs.ToArray () : null;
					ResetCollecting ();
				} else if (collecting && TryResolveResourceDesignerGetter (callHandle, index, out int resId)) {
					ResetBeforePush ();
					scratchArgs.Add (new RawArg (RawArgKind.Int32, resId));
				} else {
					ResetCollecting ();
				}
				continue;
			}

			ResetCollecting ();
			if (!TrySkipOperand (op, ref reader)) {
				return false;
			}
		}

		if (selfCallCount == 1 && baseCallCount == 0) {
			isSelfChain = true;
			return true;
		}

		if (baseCallCount != 1 || baseJniSignature is null) {
			baseJniSignature = null;
			capturedArgs = null;
			return false;
		}

		return true;
	}

	static bool IsSameTypeConstructorCall (EntityHandle callHandle, TypeDefinition currentTypeDef, AssemblyIndex index)
	{
		if (callHandle.Kind != HandleKind.MethodDefinition) {
			return false;
		}
		var methodDef = index.Reader.GetMethodDefinition ((MethodDefinitionHandle) callHandle);
		if ((methodDef.Attributes & MethodAttributes.Static) != 0 ||
		    !index.Reader.StringComparer.Equals (methodDef.Name, ".ctor")) {
			return false;
		}
		var declaringDef = index.Reader.GetTypeDefinition (methodDef.GetDeclaringType ());
		return declaringDef.Name == currentTypeDef.Name &&
		       declaringDef.Namespace == currentTypeDef.Namespace &&
		       declaringDef.GetDeclaringType () == currentTypeDef.GetDeclaringType ();
	}

	bool TryMatchBaseConstructor (
		EntityHandle callHandle,
		AssemblyIndex callerIndex,
		TypeDefinition baseTypeDef,
		AssemblyIndex baseIndex,
		TypeRefData baseTypeRef,
		bool baseDoNotGenerateAcw,
		HashSet<string> availableBaseSignatures,
		List<BaseCtorInfo> baseRegisteredCtors,
		int depth,
		[NotNullWhen (true)] out string? baseJniSignature)
	{
		baseJniSignature = null;
		MethodSignature<TypeRefData> callSig;
		TypeRefData? callParentRef = null;

		if (callHandle.Kind == HandleKind.MemberReference) {
			var memberRef = callerIndex.Reader.GetMemberReference ((MemberReferenceHandle) callHandle);
			if (!callerIndex.Reader.StringComparer.Equals (memberRef.Name, ".ctor")) {
				return false;
			}
			callParentRef = ResolveEntityHandle (memberRef.Parent, callerIndex);
			if (callParentRef is null || callParentRef.ManagedTypeName != baseTypeRef.ManagedTypeName) {
				return false;
			}
			callSig = memberRef.DecodeMethodSignature (callerIndex.TypeRefSignatureProvider, callerIndex);
		} else if (callHandle.Kind == HandleKind.MethodDefinition) {
			var methodDef = callerIndex.Reader.GetMethodDefinition ((MethodDefinitionHandle) callHandle);
			if ((methodDef.Attributes & MethodAttributes.Static) != 0 ||
			    !callerIndex.Reader.StringComparer.Equals (methodDef.Name, ".ctor") ||
			    callerIndex.GetTypeRef (methodDef.GetDeclaringType (), rawTypeKind: 0).ManagedTypeName != baseTypeRef.ManagedTypeName) {
				return false;
			}
			callSig = methodDef.DecodeSignature (callerIndex.TypeRefSignatureProvider, callerIndex);
		} else {
			return false;
		}

		foreach (var baseCtor in baseRegisteredCtors) {
			if (baseCtor.DeclaringType.ManagedTypeName != baseTypeRef.ManagedTypeName ||
			    baseCtor.RegisterInfo.Signature is not string registeredSig) {
				continue;
			}

			var baseSig = baseCtor.Method.DecodeSignature (baseCtor.Index.TypeRefSignatureProvider, baseCtor.Index);
			if (ParametersMatch (baseSig.ParameterTypes, baseTypeRef, callSig.ParameterTypes, callParentRef)) {
				baseJniSignature = registeredSig;
				return true;
			}
		}

		if (!baseDoNotGenerateAcw) {
			foreach (var baseMethodHandle in baseTypeDef.GetMethods ()) {
				var baseMethodDef = baseIndex.Reader.GetMethodDefinition (baseMethodHandle);
				if ((baseMethodDef.Attributes & MethodAttributes.Static) != 0 ||
				    !baseIndex.Reader.StringComparer.Equals (baseMethodDef.Name, ".ctor")) {
					continue;
				}
				var baseSig = baseMethodDef.DecodeSignature (baseIndex.TypeRefSignatureProvider, baseIndex);
				if (!ParametersMatch (baseSig.ParameterTypes, baseTypeRef, callSig.ParameterTypes, callParentRef)) {
					continue;
				}
				var sb = new StringBuilder ("(");
				bool valid = true;
				foreach (var p in baseSig.ParameterTypes) {
					var desc = TryGetConstructorJniDescriptor (SubstituteGenericArguments (p, baseTypeRef));
					if (desc is null) {
						valid = false;
						break;
					}
					sb.Append (desc);
				}
				if (!valid) {
					return false;
				}
				sb.Append (")V");
				string candidateSig = sb.ToString ();
				var baseAccess = baseMethodDef.Attributes & MethodAttributes.MemberAccessMask;
				bool isPublicBaseCtor = baseAccess == MethodAttributes.Public;
				bool isFamilyBaseCtor = baseAccess is MethodAttributes.Family or MethodAttributes.FamORAssem;
				if (availableBaseSignatures.Contains (candidateSig) ||
				    ((isPublicBaseCtor || isFamilyBaseCtor) && availableBaseSignatures.Contains ("()V")) ||
				    (isPublicBaseCtor && HasSynthesizedConstructorOnBase (baseTypeDef, baseMethodHandle, baseIndex, depth + 1))) {
					baseJniSignature = candidateSig;
					return true;
				}
				return false;
			}
		}

		return false;
	}

	bool HasSynthesizedConstructorOnBase (TypeDefinition baseTypeDef, MethodDefinitionHandle baseMethodHandle, AssemblyIndex baseIndex, int nextDepth)
	{
		if (nextDepth >= MaxBaseSynthesisDepth) {
			return false;
		}
		var ancestorCtors = CollectBaseRegisteredCtors (baseTypeDef, baseIndex);
		if (ancestorCtors.Count == 0) {
			return false;
		}
		return AnalyzeConstructorSuperArguments (baseTypeDef, baseIndex, ancestorCtors, out _, out _, nextDepth)
			.ContainsKey (baseMethodHandle);
	}

	static bool ParametersMatch (
		IReadOnlyList<TypeRefData> baseParams,
		TypeRefData baseContext,
		IReadOnlyList<TypeRefData> callParams,
		TypeRefData? callContext)
	{
		if (baseParams.Count != callParams.Count) {
			return false;
		}
		for (int i = 0; i < baseParams.Count; i++) {
			var expected = SubstituteGenericArguments (baseParams [i], baseContext);
			var actual = callContext is null ? callParams [i] : SubstituteGenericArguments (callParams [i], callContext);
			if (expected.DisplayName != actual.DisplayName) {
				return false;
			}
		}
		return true;
	}

	bool TryFormatCapturedArguments (
		RawArg [] capturedArgs,
		IReadOnlyList<JniParameterInfo> ownJniParams,
		IReadOnlyList<JniParameterInfo> targetBaseJniParams,
		[NotNullWhen (true)] out string? superArgumentsString,
		out bool isIdentityForwarding)
	{
		superArgumentsString = null;
		isIdentityForwarding = capturedArgs.Length == ownJniParams.Count;
		if (capturedArgs.Length == 0) {
			superArgumentsString = "";
			return true;
		}

		var parts = new string [capturedArgs.Length];
		for (int i = 0; i < capturedArgs.Length; i++) {
			var arg = capturedArgs [i];
			string targetJni = targetBaseJniParams [i].JniType;
			if (arg.Kind != RawArgKind.Param ||
			    arg.Value < 0 ||
			    arg.Value >= ownJniParams.Count ||
			    ownJniParams [(int) arg.Value].JniType != targetJni) {
				isIdentityForwarding = false;
			}

			string? formatted = arg.Kind switch {
				RawArgKind.Int32 => targetJni switch {
					"Z" => arg.Value != 0 ? "true" : "false",
					"I" => ((int) arg.Value).ToString (CultureInfo.InvariantCulture),
					"J" => $"{((int) arg.Value).ToString (CultureInfo.InvariantCulture)}L",
					_ => null,
				},
				RawArgKind.Int64 => targetJni == "J" ? $"{arg.Value.ToString (CultureInfo.InvariantCulture)}L" : null,
				RawArgKind.Null => targetJni.Length > 0 && targetJni [0] is 'L' or '['
					? $"(({FormatJavaCastType (targetJni)}) null)"
					: null,
				RawArgKind.String => arg.Text is null ? null : targetJni switch {
					"Ljava/lang/String;" => EscapeJavaString (arg.Text),
					"Ljava/lang/CharSequence;" or "Ljava/lang/Object;" => $"(({FormatJavaCastType (targetJni)}) {EscapeJavaString (arg.Text)})",
					_ => null,
				},
				RawArgKind.Param => FormatParameterArgument ((int) arg.Value, ownJniParams, targetJni),
				_ => null,
			};
			if (formatted is null) {
				return false;
			}
			parts [i] = formatted;
		}

		superArgumentsString = string.Join (", ", parts);
		return true;
	}

	string? FormatParameterArgument (int paramIndex, IReadOnlyList<JniParameterInfo> ownJniParams, string targetJni)
	{
		if (paramIndex < 0 || paramIndex >= ownJniParams.Count) {
			return null;
		}
		string ownJni = ownJniParams [paramIndex].JniType;
		if (ownJni == targetJni) {
			return $"p{paramIndex}";
		}
		if (ownJni == "Ljava/lang/String;" && targetJni is "Ljava/lang/CharSequence;" or "Ljava/lang/Object;") {
			return $"(({FormatJavaCastType (targetJni)}) p{paramIndex})";
		}
		return null;
	}

	string FormatJavaCastType (string jniType)
	{
		int arrayDepth = 0;
		while (arrayDepth < jniType.Length && jniType [arrayDepth] == '[') {
			arrayDepth++;
		}

		string elementJni = jniType.Substring (arrayDepth);
		string elementJava;
		if (elementJni.Length >= 3 && elementJni [0] == 'L' && elementJni [elementJni.Length - 1] == ';') {
			string internalName = elementJni.Substring (1, elementJni.Length - 2);
			elementJava = IsGeneratedPeerJniName (internalName)
				? JniSignatureHelper.JniNameToJavaBinaryName (internalName)
				: JniSignatureHelper.JniNameToJavaName (internalName);
		} else {
			elementJava = JniSignatureHelper.JniTypeToJava (elementJni);
		}

		if (arrayDepth == 0) {
			return elementJava;
		}

		var sb = new StringBuilder (elementJava.Length + arrayDepth * 2);
		sb.Append (elementJava);
		for (int i = 0; i < arrayDepth; i++) {
			sb.Append ("[]");
		}
		return sb.ToString ();
	}

	bool IsGeneratedPeerJniName (string jniName)
	{
		foreach (var candidateIndex in assemblyCache.Values) {
			foreach (var kvp in candidateIndex.RegisterInfoByType) {
				if (kvp.Value.JniName == jniName) {
					return !kvp.Value.DoNotGenerateAcw;
				}
			}
			foreach (var kvp in candidateIndex.AttributesByType) {
				if (kvp.Value.JniName == jniName) {
					return true;
				}
			}
		}
		return jniName.StartsWith ("crc64", StringComparison.OrdinalIgnoreCase);
	}

	bool TryResolveResourceDesignerGetter (EntityHandle callHandle, AssemblyIndex callerIndex, out int resourceId)
	{
		resourceId = 0;
		if (callHandle.Kind != HandleKind.MemberReference) {
			return false;
		}

		var memberRef = callerIndex.Reader.GetMemberReference ((MemberReferenceHandle) callHandle);
		string getterName = callerIndex.Reader.GetString (memberRef.Name);
		if (!getterName.StartsWith ("get_", StringComparison.Ordinal)) {
			return false;
		}

		var parentRef = ResolveEntityHandle (memberRef.Parent, callerIndex);
		if (parentRef is null || !parentRef.ManagedTypeName.StartsWith (ResourceDesignerTypePrefix, StringComparison.Ordinal)) {
			return false;
		}

		var sig = memberRef.DecodeMethodSignature (SignatureTypeProvider.Instance, genericContext: null);
		if (sig.ParameterTypes.Length != 0 ||
		    sig.ReturnType != "System.Int32" ||
		    !TryResolveType (parentRef.ManagedTypeName, parentRef.AssemblyName, out var groupHandle, out var designerIndex)) {
			return false;
		}

		foreach (var methodHandle in designerIndex.Reader.GetTypeDefinition (groupHandle).GetMethods ()) {
			var methodDef = designerIndex.Reader.GetMethodDefinition (methodHandle);
			if ((methodDef.Attributes & MethodAttributes.Static) == 0 ||
			    !designerIndex.Reader.StringComparer.Equals (methodDef.Name, getterName)) {
				continue;
			}
			var body = designerIndex.TryGetMethodBody (methodDef);
			return body is not null && TryReadSingleInt32Return (body, out resourceId);
		}

		return false;
	}

	static bool TryReadSingleInt32Return (MethodBodyBlock body, out int value)
	{
		value = 0;
		var reader = body.GetILReader ();
		bool haveValue = false;
		while (reader.RemainingBytes > 0) {
			var op = (ILOpCode) reader.ReadByte ();
			if (op == ILOpCode.Nop) {
				continue;
			}
			if (!haveValue) {
				if (op is >= ILOpCode.Ldc_i4_m1 and <= ILOpCode.Ldc_i4_8) {
					value = (int) op - (int) ILOpCode.Ldc_i4_0;
					haveValue = true;
					continue;
				}
				if (op == ILOpCode.Ldc_i4_s && reader.RemainingBytes >= 1) {
					value = reader.ReadSByte ();
					haveValue = true;
					continue;
				}
				if (op == ILOpCode.Ldc_i4 && reader.RemainingBytes >= 4) {
					value = reader.ReadInt32 ();
					haveValue = true;
					continue;
				}
				return false;
			}
			if (op == ILOpCode.Ret) {
				while (reader.RemainingBytes > 0) {
					if ((ILOpCode) reader.ReadByte () != ILOpCode.Nop) {
						return false;
					}
				}
				return true;
			}
			return false;
		}
		return false;
	}

	static string EscapeJavaString (string value)
	{
		var sb = new StringBuilder (value.Length + 2);
		sb.Append ('"');
		foreach (char c in value) {
			switch (c) {
			case '\\': sb.Append ("\\\\"); break;
			case '"': sb.Append ("\\\""); break;
			case '\n': sb.Append ("\\n"); break;
			case '\r': sb.Append ("\\r"); break;
			case '\t': sb.Append ("\\t"); break;
			default:
				if (c < 0x20 || c >= 0x7f) {
					sb.Append ("\\u");
					sb.Append (((ushort) c).ToString ("x4", CultureInfo.InvariantCulture));
				} else {
					sb.Append (c);
				}
				break;
			}
		}
		sb.Append ('"');
		return sb.ToString ();
	}

	static void UpdateSeedConstructorSuperArguments (List<MarshalMethodInfo> methods, string jniSignature, string superArgumentsString)
	{
		for (int i = 0; i < methods.Count; i++) {
			var existing = methods [i];
			if (existing.IsConstructor && !existing.IsExport && existing.SuperArgumentsString is null && existing.JniSignature == jniSignature) {
				methods [i] = existing with { SuperArgumentsString = superArgumentsString };
				return;
			}
		}
	}

	static bool TrySkipOperand (ILOpCode op, ref BlobReader reader)
	{
		if (op == ILOpCode.Switch) {
			if (reader.RemainingBytes < 4) {
				return false;
			}
			long switchBytes = (long) reader.ReadUInt32 () * 4;
			if (switchBytes > reader.RemainingBytes) {
				return false;
			}
			reader.Offset += (int) switchBytes;
			return true;
		}

		int size = GetOperandByteCount (op);
		if (size < 0 || reader.RemainingBytes < size) {
			return false;
		}
		reader.Offset += size;
		return true;
	}

	static int GetOperandByteCount (ILOpCode op) => op switch {
		>= ILOpCode.Nop and <= ILOpCode.Stloc_3 => 0,
		>= ILOpCode.Ldarg_s and <= ILOpCode.Stloc_s => 1,
		>= ILOpCode.Ldnull and <= ILOpCode.Ldc_i4_8 => 0,
		ILOpCode.Ldc_i4_s => 1,
		ILOpCode.Ldc_i4 or ILOpCode.Ldc_r4 or (>= ILOpCode.Jmp and <= ILOpCode.Calli) or (>= ILOpCode.Br and <= ILOpCode.Blt_un) => 4,
		ILOpCode.Ldc_i8 or ILOpCode.Ldc_r8 => 8,
		ILOpCode.Dup or ILOpCode.Pop or ILOpCode.Ret => 0,
		>= ILOpCode.Br_s and <= ILOpCode.Blt_un_s => 1,
		>= ILOpCode.Ldind_i1 and <= ILOpCode.Conv_u8 => 0,
		>= ILOpCode.Callvirt and <= ILOpCode.Isinst => 4,
		ILOpCode.Conv_r_un or ILOpCode.Throw => 0,
		ILOpCode.Unbox or (>= ILOpCode.Ldfld and <= ILOpCode.Stobj) => 4,
		>= ILOpCode.Conv_ovf_i1_un and <= ILOpCode.Conv_ovf_u_un => 0,
		ILOpCode.Box or ILOpCode.Newarr or ILOpCode.Ldelema => 4,
		ILOpCode.Ldlen or (>= ILOpCode.Ldelem_i1 and <= ILOpCode.Stelem_ref) => 0,
		>= ILOpCode.Ldelem and <= ILOpCode.Unbox_any => 4,
		>= ILOpCode.Conv_ovf_i1 and <= ILOpCode.Conv_ovf_u8 => 0,
		ILOpCode.Refanyval or ILOpCode.Mkrefany or ILOpCode.Ldtoken or ILOpCode.Leave => 4,
		ILOpCode.Ckfinite or (>= ILOpCode.Conv_u2 and <= ILOpCode.Endfinally) or ILOpCode.Stind_i or ILOpCode.Conv_u => 0,
		ILOpCode.Leave_s or ILOpCode.Unaligned => 1,
		>= ILOpCode.Arglist and <= ILOpCode.Clt_un => 0,
		ILOpCode.Ldftn or ILOpCode.Ldvirtftn or ILOpCode.Initobj or ILOpCode.Constrained or ILOpCode.Sizeof => 4,
		>= ILOpCode.Ldarg and <= ILOpCode.Stloc => 2,
		ILOpCode.Localloc or ILOpCode.Endfilter or ILOpCode.Volatile or ILOpCode.Tail or ILOpCode.Cpblk or ILOpCode.Initblk or ILOpCode.Rethrow or ILOpCode.Refanytype or ILOpCode.Readonly => 0,
		_ => -1,
	};
}
