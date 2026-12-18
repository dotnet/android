#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Synthesizes the Java <c>super (...)</c> arguments of JCW constructors from the C# <c>: base (...)</c> call.
/// The supported values are constants, resource designer IDs, and the parameters of the constructor, also when
/// C# keeps a parameter in a primary constructor field, in a closure, or in a local for a named argument.
/// </summary>
public sealed partial class JavaPeerScanner
{
	const string ResourceDesignerTypePrefix = "_Microsoft.Android.Resource.Designer.Resource+";

	// Stops the walk through `this (...)` calls and intermediate base classes for malformed IL.
	const int MaxConstructorChainDepth = 32;

	// The first byte of the two-byte IL opcodes, such as `ldarg` and `stloc`.
	const byte TwoByteOpCodePrefix = 0xFE;

	enum RawArgKind { Int32, Int64, Null, String, Param, Local, Field }

	/// <summary>
	/// A value that IL gives to a constructor. For <see cref="RawArgKind.Local"/>, <c>Value</c> is the local index.
	/// For <see cref="RawArgKind.Field"/>, <c>Value</c> is the field token and <c>Object</c> loads the object.
	/// </summary>
	readonly record struct RawArg (RawArgKind Kind, long Value = 0, string? Text = null, ILInstruction Object = default);

	/// <summary>
	/// An IL instruction. Short forms use the long opcode: <c>ldarg.1</c> is <c>ldarg</c> with operand 1.
	/// </summary>
	readonly record struct ILInstruction (int Offset, ILOpCode OpCode, long Operand);

	/// <summary>
	/// The base constructor call of a managed constructor.
	/// <c>ReachedSignature</c> is the registered signature of the bound base constructor that the managed calls
	/// reach. That constructor creates the Java object with the JCW constructor that has the same signature.
	/// When <c>TargetSignature</c> is set, the Java call <c>super (Args)</c> to the constructor with that
	/// signature has the same result as the managed base call.
	/// </summary>
	readonly record struct BaseCall (
		string? ReachedSignature,
		string? TargetSignature = null,
		IReadOnlyList<TypeRefData>? TargetParameterTypes = null,
		RawArg []? Args = null);

	/// <summary>
	/// Returns the constructors of <paramref name="typeDef"/> whose JCW constructor must give <c>super (...)</c>
	/// other values than its own parameters, with the Java text of these values.
	/// <paramref name="reachedSignatures"/> gets the signatures of the bound base constructors that the managed
	/// constructors reach. A JCW constructor with one of these signatures must keep forwarding its parameters.
	/// <paramref name="hasUnresolvedBaseCall"/> is true when the base call of a constructor is not known.
	/// </summary>
	Dictionary<MethodDefinitionHandle, (string OwnJniSignature, string SuperArgumentsString)> AnalyzeConstructorSuperArguments (
		TypeDefinition typeDef,
		AssemblyIndex index,
		out HashSet<string> reachedSignatures,
		out bool hasUnresolvedBaseCall)
	{
		var results = new Dictionary<MethodDefinitionHandle, (string, string)> ();
		reachedSignatures = new HashSet<string> (StringComparer.Ordinal);
		hasUnresolvedBaseCall = false;
		if (typeDef.GetGenericParameters ().Count > 0) {
			return results;
		}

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

			bool isRegistered = TryGetMethodRegisterInfo (methodDef, index, out var registerInfo, out var exportInfo);
			if (exportInfo is null && registerInfo?.Signature is string registeredSignature) {
				reachedSignatures.Add (registeredSignature);
			}

			if (!TryGetBaseCall (typeDef, index, typeRef: null, methodDef, depth: 0, out var call) ||
			    call.ReachedSignature is null) {
				hasUnresolvedBaseCall = true;
				continue;
			}
			reachedSignatures.Add (call.ReachedSignature);

			var access = methodDef.Attributes & MethodAttributes.MemberAccessMask;
			if (isRegistered ||
			    access is not (MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem) ||
			    call is not { TargetSignature: string targetSignature, TargetParameterTypes: { } targetTypes, Args: { } args } ||
			    BuildJniCtorSignature (sig) is not string ownSignature ||
			    ownSignature == targetSignature) {
				continue;
			}

			var ownParameters = JniSignatureHelper.ParseParameters (ownSignature);
			var targetParameters = JniSignatureHelper.ParseParameters (targetSignature);
			if (targetParameters.Count == args.Length &&
			    TryFormatCapturedArguments (args, ownParameters, targetParameters, targetTypes, out var superArgs)) {
				results [methodHandle] = (ownSignature, superArgs);
			}
		}

		return results;
	}

	/// <summary>
	/// Reads the base constructor call of <paramref name="ctorDef"/>, a constructor of <paramref name="typeDef"/>.
	/// Follows <c>this (...)</c> calls and intermediate managed base classes to the bound base constructor.
	/// Returns false when the IL does not have exactly one call to a constructor of the type or of its base type.
	/// </summary>
	bool TryGetBaseCall (TypeDefinition typeDef, AssemblyIndex index, TypeRefData? typeRef, MethodDefinition ctorDef, int depth, out BaseCall call)
	{
		call = default;
		if (depth > MaxConstructorChainDepth ||
		    index.TryGetMethodBody (ctorDef) is not { } body ||
		    DecodeInstructions (body, out var branchTargets) is not { } instructions ||
		    !TryResolveBaseType (typeDef, index, typeRef, out var baseDef, out var baseHandle, out var baseIndex, out _, out _, out var baseRef)) {
			return false;
		}

		int callIndex = -1;
		bool isSelfCall = false;
		MethodDefinition target = default;
		for (int i = 0; i < instructions.Count; i++) {
			if (instructions [i].OpCode != ILOpCode.Call) {
				continue;
			}
			var handle = MetadataTokens.EntityHandle ((int) instructions [i].Operand);
			bool isSelf = IsSelfConstructorCall (handle, ctorDef, index, out var found);
			if (!isSelf && !TryFindMatchingConstructorOnType (handle, index, baseDef, baseIndex, baseRef, out found)) {
				continue;
			}
			if (callIndex >= 0) {
				return false;
			}
			callIndex = i;
			isSelfCall = isSelf;
			target = found;
		}

		if (callIndex < 0) {
			return false;
		}

		if (isSelfCall) {
			if (!TryGetBaseCall (typeDef, index, typeRef, target, depth + 1, out var selfCall)) {
				return false;
			}
			call = new BaseCall (selfCall.ReachedSignature);
			return true;
		}

		var targetSig = target.DecodeSignature (baseIndex.TypeRefSignatureProvider, baseIndex);
		if (IsActivationConstructor (targetSig.ParameterTypes)) {
			// The constructor creates the Java object itself, with its registered signature.
			bool isRegistered = TryGetMethodRegisterInfo (ctorDef, index, out var ownRegisterInfo, out var ownExportInfo) && ownExportInfo is null;
			call = new BaseCall (isRegistered ? ownRegisterInfo?.Signature : null);
			return true;
		}

		var targetTypes = SubstituteParameterTypes (targetSig.ParameterTypes, baseRef);
		var args = TryReadArguments (instructions, branchTargets, callIndex, targetTypes.Count, index);
		if (baseIndex.RegisterInfoByType.TryGetValue (baseHandle, out var baseRegisterInfo) && baseRegisterInfo.DoNotGenerateAcw) {
			string? signature = TryGetMethodRegisterInfo (target, baseIndex, out var registerInfo, out _) ? registerInfo?.Signature : null;
			call = new BaseCall (signature, signature, targetTypes, args);
			return true;
		}

		// The JCW constructor of an intermediate base class does the same as its managed constructor only when the
		// managed constructor is not registered and gives its parameters unchanged to a base constructor with the
		// same parameter types. The JCW then has a seed constructor that forwards its parameters to that constructor.
		if (!TryGetBaseCall (baseDef, baseIndex, baseRef, target, depth + 1, out var inner)) {
			return false;
		}
		bool forwardsParameters = inner is { TargetSignature: not null, TargetParameterTypes: { } innerTypes, Args: { } innerArgs } &&
			!TryGetMethodRegisterInfo (target, baseIndex, out _, out _) &&
			IsParameterForwarding (innerArgs, targetTypes.Count) &&
			targetTypes.SequenceEqual (innerTypes);
		call = forwardsParameters ? inner with { Args = args } : new BaseCall (inner.ReachedSignature);
		return true;
	}

	static bool IsSelfConstructorCall (EntityHandle handle, MethodDefinition ctorDef, AssemblyIndex index, out MethodDefinition target)
	{
		target = default;
		if (handle.Kind != HandleKind.MethodDefinition) {
			return false;
		}
		target = index.Reader.GetMethodDefinition ((MethodDefinitionHandle) handle);
		return target.GetDeclaringType () == ctorDef.GetDeclaringType () &&
		       index.Reader.StringComparer.Equals (target.Name, ".ctor");
	}

	static bool IsParameterForwarding (RawArg [] args, int parameterCount)
	{
		if (args.Length != parameterCount) {
			return false;
		}
		for (int i = 0; i < args.Length; i++) {
			if (args [i] != new RawArg (RawArgKind.Param, i)) {
				return false;
			}
		}
		return true;
	}

	/// <summary>
	/// Reads the values that the IL gives to the constructor call at <paramref name="callIndex"/>, from the last
	/// value back to the <c>this</c> argument. Returns null when a value is not a constant, a resource designer ID,
	/// or an unchanged parameter of the calling constructor.
	/// </summary>
	RawArg []? TryReadArguments (List<ILInstruction> instructions, HashSet<int> branchTargets, int callIndex, int count, AssemblyIndex index)
	{
		var args = new RawArg [count];
		Dictionary<long, RawArg>? locals = null;
		int next = count - 1;
		int i = callIndex - 1;
		while (i >= 0 && (next >= 0 || instructions [i].OpCode == ILOpCode.Stloc)) {
			if (instructions [i].OpCode == ILOpCode.Stloc) {
				// C# keeps named arguments that are not in parameter order in locals.
				long local = instructions [i].Operand;
				i = TryReadValue (instructions, i - 1, index, out var stored);
				if (i < 0 || !(locals ??= new ()).TryAdd (local, stored)) {
					return null;
				}
			} else {
				i = TryReadValue (instructions, i, index, out args [next--]);
				if (i < 0) {
					return null;
				}
			}
			i--;
		}

		if (i < 0 || next >= 0 || instructions [i] is not { OpCode: ILOpCode.Ldarg, Operand: 0 }) {
			return null;
		}
		for (int j = i + 1; j <= callIndex; j++) {
			if (branchTargets.Contains (instructions [j].Offset)) {
				return null;
			}
		}

		for (int a = 0; a < args.Length; a++) {
			var arg = args [a];
			if (arg.Kind == RawArgKind.Local && (locals is null || !locals.TryGetValue (arg.Value, out arg))) {
				return null;
			}
			if (arg.Kind == RawArgKind.Field) {
				int parameter = FindCapturedParameter (instructions, callIndex, arg);
				if (parameter < 0) {
					return null;
				}
				arg = new RawArg (RawArgKind.Param, parameter);
			}
			if (arg.Kind == RawArgKind.Local ||
			    (arg.Kind == RawArgKind.Param && IsParameterChanged (instructions, callIndex, arg.Value + 1))) {
				return null;
			}
			args [a] = arg;
		}
		return args;
	}

	/// <summary>
	/// Reads one value that ends at <c>instructions [end]</c>. Returns the index of its first instruction, or -1.
	/// </summary>
	int TryReadValue (List<ILInstruction> instructions, int end, AssemblyIndex index, out RawArg value)
	{
		value = default;
		if (end < 0) {
			return -1;
		}

		var instruction = instructions [end];
		var previous = end > 0 ? instructions [end - 1] : default;
		switch (instruction.OpCode) {
		case ILOpCode.Ldarg when instruction.Operand > 0:
			value = new RawArg (RawArgKind.Param, instruction.Operand - 1);
			return end;
		case ILOpCode.Ldloc:
			value = new RawArg (RawArgKind.Local, instruction.Operand);
			return end;
		case ILOpCode.Ldc_i4:
			value = new RawArg (RawArgKind.Int32, instruction.Operand);
			return end;
		case ILOpCode.Ldc_i8:
			value = new RawArg (RawArgKind.Int64, instruction.Operand);
			return end;
		case ILOpCode.Conv_i8 or ILOpCode.Conv_u8 when previous.OpCode == ILOpCode.Ldc_i4:
			value = new RawArg (RawArgKind.Int64, instruction.OpCode == ILOpCode.Conv_u8 ? (uint) previous.Operand : previous.Operand);
			return end - 1;
		case ILOpCode.Ldnull:
			value = new RawArg (RawArgKind.Null);
			return end;
		case ILOpCode.Ldstr when MetadataTokens.Handle ((int) instruction.Operand) is { Kind: HandleKind.UserString } handle:
			value = new RawArg (RawArgKind.String, Text: index.Reader.GetUserString ((UserStringHandle) handle));
			return end;
		case ILOpCode.Call when TryResolveResourceDesignerGetter (MetadataTokens.EntityHandle ((int) instruction.Operand), index, out int resourceId):
			value = new RawArg (RawArgKind.Int32, resourceId);
			return end;
		case ILOpCode.Ldfld when previous.OpCode is ILOpCode.Ldarg or ILOpCode.Ldloc or ILOpCode.Ldloca:
			// A primary constructor parameter field or a closure field.
			value = new RawArg (RawArgKind.Field, instruction.Operand, Object: previous);
			return end - 1;
		default:
			return -1;
		}
	}

	/// <summary>
	/// Finds the constructor parameter that a primary constructor field or a closure field keeps. The IL before
	/// <c>instructions [end]</c> must store the field one time, as <c>object; ldarg k; stfld field</c>, on the
	/// object that <paramref name="field"/> reads. Returns -1 when this is not known.
	/// </summary>
	static int FindCapturedParameter (List<ILInstruction> instructions, int end, RawArg field)
	{
		var obj = field.Object;
		bool inLocal = obj.OpCode is ILOpCode.Ldloc or ILOpCode.Ldloca;
		if (!inLocal && obj is not { OpCode: ILOpCode.Ldarg, Operand: 0 }) {
			return -1;
		}

		int store = -1;
		int localStore = -1;
		for (int i = 0; i < end; i++) {
			var instruction = instructions [i];
			if (instruction.Operand == field.Value && instruction.OpCode is ILOpCode.Stfld or ILOpCode.Ldflda) {
				if (instruction.OpCode == ILOpCode.Ldflda || store >= 0 || i < 2 ||
				    instructions [i - 1] is not { OpCode: ILOpCode.Ldarg, Operand: > 0 } ||
				    !IsSameObject (instructions [i - 2], obj)) {
					return -1;
				}
				store = i;
			} else if (inLocal && instruction.Operand == obj.Operand && instruction.OpCode == ILOpCode.Stloc) {
				// A class closure is stored in its local one time, before its fields.
				if (localStore >= 0) {
					return -1;
				}
				localStore = i;
			} else if (inLocal && instruction.Operand == obj.Operand && instruction.OpCode == ILOpCode.Ldloca &&
			           (i + 2 >= end || instructions [i + 1].OpCode != ILOpCode.Ldarg || instructions [i + 2].OpCode != ILOpCode.Stfld)) {
				// The address of a struct closure is used only to store parameters.
				return -1;
			}
		}

		return store >= 0 && localStore < store ? (int) instructions [store - 1].Operand - 1 : -1;
	}

	static bool IsSameObject (ILInstruction first, ILInstruction second) =>
		first.Operand == second.Operand &&
		(first.OpCode == ILOpCode.Ldarg
			? second.OpCode == ILOpCode.Ldarg
			: first.OpCode is ILOpCode.Ldloc or ILOpCode.Ldloca && second.OpCode is ILOpCode.Ldloc or ILOpCode.Ldloca);

	static bool IsParameterChanged (List<ILInstruction> instructions, int end, long ordinal)
	{
		for (int i = 0; i < end; i++) {
			if (instructions [i].Operand == ordinal && instructions [i].OpCode is ILOpCode.Starg or ILOpCode.Ldarga) {
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// Decodes a method body without its <c>nop</c> instructions, and collects the offsets that branches go to.
	/// Returns null for malformed IL.
	/// </summary>
	static List<ILInstruction>? DecodeInstructions (MethodBodyBlock body, out HashSet<int> branchTargets)
	{
		var instructions = new List<ILInstruction> ();
		branchTargets = new HashSet<int> ();
		var reader = body.GetILReader ();
		while (reader.RemainingBytes > 0) {
			int offset = reader.Offset;
			byte first = reader.ReadByte ();
			ILOpCode op;
			if (first == TwoByteOpCodePrefix) {
				if (reader.RemainingBytes < 1) {
					return null;
				}
				op = (ILOpCode) ((TwoByteOpCodePrefix << 8) | reader.ReadByte ());
			} else {
				op = (ILOpCode) first;
			}

			long operand = 0;
			if (op == ILOpCode.Switch) {
				if (reader.RemainingBytes < sizeof (uint)) {
					return null;
				}
				uint count = reader.ReadUInt32 ();
				if ((long) count * sizeof (int) > reader.RemainingBytes) {
					return null;
				}
				int next = reader.Offset + (int) count * sizeof (int);
				for (uint i = 0; i < count; i++) {
					branchTargets.Add (next + reader.ReadInt32 ());
				}
			} else {
				int size = GetOperandByteCount (op);
				if (size < 0 || reader.RemainingBytes < size) {
					return null;
				}
				bool isBranch = op.IsBranch ();
				operand = size switch {
					1 => isBranch || op == ILOpCode.Ldc_i4_s ? (long) reader.ReadSByte () : reader.ReadByte (),
					2 => reader.ReadUInt16 (),
					4 => reader.ReadInt32 (),
					8 => reader.ReadInt64 (),
					_ => 0,
				};
				if (isBranch) {
					branchTargets.Add (reader.Offset + (int) operand);
				}
			}

			if (op == ILOpCode.Nop) {
				continue;
			}
			instructions.Add (op switch {
				>= ILOpCode.Ldarg_0 and <= ILOpCode.Ldarg_3 => new (offset, ILOpCode.Ldarg, (int) op - (int) ILOpCode.Ldarg_0),
				>= ILOpCode.Ldloc_0 and <= ILOpCode.Ldloc_3 => new (offset, ILOpCode.Ldloc, (int) op - (int) ILOpCode.Ldloc_0),
				>= ILOpCode.Stloc_0 and <= ILOpCode.Stloc_3 => new (offset, ILOpCode.Stloc, (int) op - (int) ILOpCode.Stloc_0),
				>= ILOpCode.Ldc_i4_m1 and <= ILOpCode.Ldc_i4_8 => new (offset, ILOpCode.Ldc_i4, (int) op - (int) ILOpCode.Ldc_i4_0),
				ILOpCode.Ldc_i4_s => new (offset, ILOpCode.Ldc_i4, operand),
				ILOpCode.Ldarg_s => new (offset, ILOpCode.Ldarg, operand),
				ILOpCode.Ldarga_s => new (offset, ILOpCode.Ldarga, operand),
				ILOpCode.Starg_s => new (offset, ILOpCode.Starg, operand),
				ILOpCode.Ldloc_s => new (offset, ILOpCode.Ldloc, operand),
				ILOpCode.Ldloca_s => new (offset, ILOpCode.Ldloca, operand),
				ILOpCode.Stloc_s => new (offset, ILOpCode.Stloc, operand),
				_ => new (offset, op, operand),
			});
		}
		return instructions;
	}

	bool TryDecodeConstructorCall (
		EntityHandle callHandle,
		AssemblyIndex callerIndex,
		TypeRefData expectedTypeRef,
		out MethodSignature<TypeRefData> callSig,
		out TypeRefData? callParentRef)
	{
		callSig = default;
		callParentRef = null;

		if (callHandle.Kind == HandleKind.MemberReference) {
			var memberRef = callerIndex.Reader.GetMemberReference ((MemberReferenceHandle) callHandle);
			if (!callerIndex.Reader.StringComparer.Equals (memberRef.Name, ".ctor")) {
				return false;
			}
			callParentRef = ResolveEntityHandle (memberRef.Parent, callerIndex);
			if (callParentRef is null ||
			    callParentRef.ManagedTypeName != expectedTypeRef.ManagedTypeName ||
			    callParentRef.AssemblyName != expectedTypeRef.AssemblyName) {
				return false;
			}
			callSig = memberRef.DecodeMethodSignature (callerIndex.TypeRefSignatureProvider, callerIndex);
			return true;
		}

		if (callHandle.Kind == HandleKind.MethodDefinition) {
			if (callerIndex.AssemblyName != expectedTypeRef.AssemblyName) {
				return false;
			}
			var methodDef = callerIndex.Reader.GetMethodDefinition ((MethodDefinitionHandle) callHandle);
			if ((methodDef.Attributes & MethodAttributes.Static) != 0 ||
			    !callerIndex.Reader.StringComparer.Equals (methodDef.Name, ".ctor") ||
			    callerIndex.GetTypeRef (methodDef.GetDeclaringType (), rawTypeKind: 0).ManagedTypeName != expectedTypeRef.ManagedTypeName) {
				return false;
			}
			callSig = methodDef.DecodeSignature (callerIndex.TypeRefSignatureProvider, callerIndex);
			return true;
		}

		return false;
	}

	static IReadOnlyList<TypeRefData> SubstituteParameterTypes (IReadOnlyList<TypeRefData> parameterTypes, TypeRefData typeContext)
	{
		if (parameterTypes.Count == 0) {
			return [];
		}
		var substituted = new TypeRefData [parameterTypes.Count];
		for (int i = 0; i < parameterTypes.Count; i++) {
			substituted [i] = SubstituteGenericArguments (parameterTypes [i], typeContext);
		}
		return substituted;
	}

	bool TryFindMatchingConstructorOnType (
		EntityHandle callHandle,
		AssemblyIndex callerIndex,
		TypeDefinition targetTypeDef,
		AssemblyIndex targetIndex,
		TypeRefData targetTypeRef,
		out MethodDefinition matchedMethodDef)
	{
		matchedMethodDef = default;
		if (!TryDecodeConstructorCall (callHandle, callerIndex, targetTypeRef, out var callSig, out var callParentRef)) {
			return false;
		}

		foreach (var methodHandle in targetTypeDef.GetMethods ()) {
			var methodDef = targetIndex.Reader.GetMethodDefinition (methodHandle);
			if ((methodDef.Attributes & MethodAttributes.Static) != 0 ||
			    !targetIndex.Reader.StringComparer.Equals (methodDef.Name, ".ctor")) {
				continue;
			}
			var methodSig = methodDef.DecodeSignature (targetIndex.TypeRefSignatureProvider, targetIndex);
			if (ParametersMatch (methodSig.ParameterTypes, targetTypeRef, callSig.ParameterTypes, callParentRef)) {
				matchedMethodDef = methodDef;
				return true;
			}
		}

		return false;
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
			if (!expected.Equals (actual)) {
				return false;
			}
		}
		return true;
	}

	bool TryFormatCapturedArguments (
		RawArg [] capturedArgs,
		IReadOnlyList<JniParameterInfo> ownJniParams,
		IReadOnlyList<JniParameterInfo> targetBaseJniParams,
		IReadOnlyList<TypeRefData> targetBaseManagedParamTypes,
		[NotNullWhen (true)] out string? superArgumentsString)
	{
		superArgumentsString = null;
		if (capturedArgs.Length == 0) {
			superArgumentsString = "";
			return true;
		}

		var parts = new string [capturedArgs.Length];
		for (int i = 0; i < capturedArgs.Length; i++) {
			var arg = capturedArgs [i];
			string targetJni = targetBaseJniParams [i].JniType;
			var targetManagedParamType = targetBaseManagedParamTypes [i];

			string? formatted = arg.Kind switch {
				RawArgKind.Int32 => targetJni switch {
					"Z" => arg.Value != 0 ? "true" : "false",
					"I" => ((int) arg.Value).ToString (CultureInfo.InvariantCulture),
					"J" => $"{((int) arg.Value).ToString (CultureInfo.InvariantCulture)}L",
					_ => null,
				},
				RawArgKind.Int64 => targetJni == "J" ? $"{arg.Value.ToString (CultureInfo.InvariantCulture)}L" : null,
				RawArgKind.Null => targetJni.Length > 0 && targetJni [0] is 'L' or '['
					? $"(({FormatJavaCastType (targetJni, targetManagedParamType)}) null)"
					: null,
				RawArgKind.String => arg.Text is null ? null : targetJni switch {
					"Ljava/lang/String;" => EscapeJavaString (arg.Text),
					"Ljava/lang/CharSequence;" or "Ljava/lang/Object;" => $"(({FormatJavaCastType (targetJni, targetManagedParamType)}) {EscapeJavaString (arg.Text)})",
					_ => null,
				},
				RawArgKind.Param => FormatParameterArgument ((int) arg.Value, ownJniParams, targetJni, targetManagedParamType),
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

	string? FormatParameterArgument (int paramIndex, IReadOnlyList<JniParameterInfo> ownJniParams, string targetJni, TypeRefData targetManagedParamType)
	{
		if (paramIndex < 0 || paramIndex >= ownJniParams.Count) {
			return null;
		}
		string ownJni = ownJniParams [paramIndex].JniType;
		if (ownJni == targetJni) {
			return $"p{paramIndex}";
		}
		if (ownJni == "Ljava/lang/String;" && targetJni is "Ljava/lang/CharSequence;" or "Ljava/lang/Object;") {
			return $"(({FormatJavaCastType (targetJni, targetManagedParamType)}) p{paramIndex})";
		}
		return null;
	}

	string FormatJavaCastType (string jniType, TypeRefData targetManagedParamType) =>
		JniSignatureHelper.JniTypeToJava (jniType, isGeneratedPeer: IsGeneratedPeerForCast (jniType, targetManagedParamType));

	bool IsGeneratedPeerForCast (string jniType, TypeRefData targetManagedParamType)
	{
		int rank = 0;
		while (rank < jniType.Length && jniType [rank] == '[') {
			rank++;
		}
		if (jniType.Length - rank < 3 || jniType [rank] != 'L' || jniType [^1] != ';') {
			return false;
		}

		string elementTypeName = targetManagedParamType.ManagedTypeName;
		while (elementTypeName.EndsWith ("[]", StringComparison.Ordinal)) {
			elementTypeName = elementTypeName.Substring (0, elementTypeName.Length - 2);
		}

		if (!TryResolveType (elementTypeName, targetManagedParamType.AssemblyName, out var handle, out var index) ||
		    !IsGeneratedPeerClass (handle, index)) {
			return false;
		}

		return GetJniObjectDescriptor (handle, index) == jniType.Substring (rank);
	}

	bool IsGeneratedPeerClass (TypeDefinitionHandle handle, AssemblyIndex index)
	{
		var typeDef = index.Reader.GetTypeDefinition (handle);
		if ((typeDef.Attributes & TypeAttributes.Interface) != 0) {
			return false;
		}
		if (index.RegisterInfoByType.TryGetValue (handle, out var registerInfo) && !string.IsNullOrEmpty (registerInfo.JniName)) {
			return !registerInfo.IsArrayType && !registerInfo.DoNotGenerateAcw;
		}
		if (index.AttributesByType.TryGetValue (handle, out var attrInfo) && attrInfo.JniName is not null) {
			return true;
		}
		return ExtendsJavaPeer (handle, typeDef, index);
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
			if (designerIndex.TryGetMethodBody (methodDef) is { } body &&
			    DecodeInstructions (body, out _) is [{ OpCode: ILOpCode.Ldc_i4 } value, { OpCode: ILOpCode.Ret }]) {
				resourceId = (int) value.Operand;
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

	static void UpdateSeedConstructorSuperArguments (
		List<MarshalMethodInfo> methods,
		string jniSignature,
		string superArgumentsString)
	{
		for (int i = 0; i < methods.Count; i++) {
			var existing = methods [i];
			if (existing.IsConstructor && !existing.IsExport && existing.SuperArgumentsString is null && existing.JniSignature == jniSignature) {
				methods [i] = existing with { SuperArgumentsString = superArgumentsString };
				return;
			}
		}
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
