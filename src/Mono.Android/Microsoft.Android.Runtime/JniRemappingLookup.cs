#nullable enable

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Android.Runtime;
using Java.Interop;

namespace Microsoft.Android.Runtime;

static class JniStaticMethodFallback
{
	internal static IReadOnlyList<string> GetTypes (string jniSimpleReference)
	{
		int slash = jniSimpleReference.LastIndexOf ('/');
		var desugarType = slash > 0
			? $"{jniSimpleReference.Substring (0, slash + 1)}Desugar{jniSimpleReference.Substring (slash + 1)}"
			: $"Desugar{jniSimpleReference}";

		return [$"{desugarType}$_CC", $"{jniSimpleReference}$-CC"];
	}
}

// The lookups themselves are implemented in the native runtime (see `jni-remapping.cc`), which
// binary searches the `jni_remapping_data` tables generated at build time.
static class JniRemappingLookup
{
	const int MaxStackallocBytes = 512;

#pragma warning disable CS0649 // Fields are only read from native memory
	// MUST match `JniRemappingReplacementMethod` in xamarin-app.hh
	unsafe struct NativeJniRemappingReplacementMethod
	{
		public byte* target_type;
		public byte* target_name;
		public byte* target_signature;
		public byte  is_static;
	}

	// MUST match `JniRemappingReplacementField` in xamarin-app.hh
	unsafe struct NativeJniRemappingReplacementField
	{
		public byte* target_type;
		public byte* target_name;
		public byte* target_signature;
	}

#pragma warning restore CS0649

	static readonly ConcurrentDictionary<string, string> reverseTypes = new (StringComparer.Ordinal);

	static bool IsInUse => RuntimeFeature.JniRemapping && JNIEnvInit.jniRemappingInUse;

	internal static IReadOnlyList<string> GetStaticMethodFallbackTypes (string jniSimpleReference, bool useReplacementTypes)
	{
		if (useReplacementTypes) {
			jniSimpleReference = GetReverseType (jniSimpleReference) ?? jniSimpleReference;
		}

		var fallbackTypes = JniStaticMethodFallback.GetTypes (jniSimpleReference);
		string typeWithPrefix = fallbackTypes [0];
		string typeWithSuffix = fallbackTypes [1];
		var replacements = new[] {
			useReplacementTypes ? GetReplacementType (typeWithPrefix) ?? typeWithPrefix : typeWithPrefix,
			useReplacementTypes ? GetReplacementType (typeWithSuffix) ?? typeWithSuffix : typeWithSuffix,
		};

		if (useReplacementTypes && Logger.LogAssembly) {
			var message = $"Remapping type `{jniSimpleReference}` to one of {{ `{replacements [0]}`, `{replacements [1]}` }}";
			Logger.Log (LogLevel.Debug, "monodroid-assembly", message);
		}

		return replacements;
	}

	internal static string? GetReplacementType (string? jniSimpleReference)
	{
		IntPtr replacement = GetReplacementTypeUtf8 (jniSimpleReference);
		return replacement == IntPtr.Zero ? null : Marshal.PtrToStringUTF8 (replacement);
	}

	internal static IntPtr GetReplacementTypeUtf8 (string? jniSimpleReference)
	{
		if (!IsInUse || string.IsNullOrEmpty (jniSimpleReference))
			return IntPtr.Zero;

		return RuntimeNativeMethods._monodroid_lookup_replacement_type (jniSimpleReference);
	}

	internal static string? GetReverseType (string? jniSimpleReference)
	{
		if (!IsInUse || string.IsNullOrEmpty (jniSimpleReference))
			return null;

		string replacement = reverseTypes.GetOrAdd (jniSimpleReference, static source => LookupReverseType (source));
		return string.Equals (replacement, jniSimpleReference, StringComparison.Ordinal) ? null : replacement;
	}

	static string LookupReverseType (string jniSimpleReference)
	{
		IntPtr replacement = RuntimeNativeMethods._monodroid_lookup_reverse_type (jniSimpleReference);
		return replacement == IntPtr.Zero
			? jniSimpleReference
			: Marshal.PtrToStringUTF8 (replacement) ?? jniSimpleReference;
	}

	internal static JniRuntime.ReplacementMethodInfo? GetReplacementMethodInfo (string jniSourceType, string jniMethodName, string jniMethodSignature)
	{
		var replacement = GetReplacementMethodInfo (jniSourceType, jniMethodName.AsSpan (), jniMethodSignature.AsSpan ());
		if (replacement is not JniRuntime.ReplacementMethodInfo info)
			return null;

		info.SourceJniType = jniSourceType;
		info.SourceJniMethodName = jniMethodName;
		info.SourceJniMethodSignature = jniMethodSignature;
		info.TargetJniType = Marshal.PtrToStringUTF8 (info.TargetJniTypeUtf8)
			?? throw new InvalidOperationException ("JNI remapping target type is not valid UTF-8.");
		info.TargetJniMethodName = Marshal.PtrToStringUTF8 (info.TargetJniMethodNameUtf8)
			?? throw new InvalidOperationException ("JNI remapping target method name is not valid UTF-8.");
		info.TargetJniMethodSignature ??= info.TargetJniMethodSignatureUtf8 == IntPtr.Zero
			? jniMethodSignature
			: Marshal.PtrToStringUTF8 (info.TargetJniMethodSignatureUtf8)
				?? throw new InvalidOperationException ("JNI remapping target method signature is not valid UTF-8.");
		return info;
	}

	internal static JniRuntime.ReplacementMethodInfo? GetReplacementMethodInfo (string jniSourceType, ReadOnlySpan<char> jniMethodName, ReadOnlySpan<char> jniMethodSignature)
		=> GetReplacementMethodInfo (jniSourceType, IntPtr.Zero, jniMethodName, jniMethodSignature);

	internal static JniRuntime.ReplacementMethodInfo? GetReplacementMethodInfo (IntPtr jniSourceTypeUtf8, ReadOnlySpan<char> jniMethodName, ReadOnlySpan<char> jniMethodSignature)
	{
		if (jniSourceTypeUtf8 == IntPtr.Zero)
			throw new ArgumentNullException (nameof (jniSourceTypeUtf8));
		return GetReplacementMethodInfo (null, jniSourceTypeUtf8, jniMethodName, jniMethodSignature);
	}

	static unsafe JniRuntime.ReplacementMethodInfo? GetReplacementMethodInfo (
		string? jniSourceType,
		IntPtr jniSourceTypeUtf8,
		ReadOnlySpan<char> jniMethodName,
		ReadOnlySpan<char> jniMethodSignature)
	{
		if (!IsInUse || jniMethodName.IsEmpty)
			return null;

		NativeJniRemappingReplacementMethod* method;
		using (var name = new NullTerminatedUtf8 (jniMethodName, stackalloc byte [MaxStackallocBytes / 2]))
		using (var signature = new NullTerminatedUtf8 (jniMethodSignature, stackalloc byte [MaxStackallocBytes / 2])) {
			fixed (byte* namePtr = name.Bytes)
			fixed (byte* signaturePtr = signature.Bytes) {
				method = (NativeJniRemappingReplacementMethod*)(jniSourceTypeUtf8 == IntPtr.Zero
					? RuntimeNativeMethods._monodroid_lookup_replacement_method_info (jniSourceType ?? "", namePtr, signaturePtr)
					: RuntimeNativeMethods._monodroid_lookup_replacement_method_info ((byte*)jniSourceTypeUtf8, namePtr, signaturePtr));
			}
		}

		if (method == null)
			return null;
		if (method->target_type == null || method->target_name == null) {
			string sourceType = GetSourceTypeForDiagnostics (jniSourceType, jniSourceTypeUtf8);
			throw new InvalidOperationException (
				$"JNI remapping entry for `{sourceType}.{jniMethodName}{jniMethodSignature}` is missing target information.");
		}

		int? paramCount = null;
		bool isStatic = method->is_static != 0;
		string? targetSignature = null;
		if (isStatic) {
			string sourceType = GetSourceTypeForDiagnostics (jniSourceType, jniSourceTypeUtf8);
			string sourceSignature = jniMethodSignature.ToString ();
			paramCount = JniMemberSignature.GetParameterCountFromMethodSignature (sourceSignature) + 1;
			targetSignature = method->target_signature == null
				? $"(L{sourceType};" + sourceSignature.Substring ("(".Length)
				: Marshal.PtrToStringUTF8 ((IntPtr)method->target_signature);
		}

		// When the target signature is not specified, the caller keeps using the source signature.
		var ret = new JniRuntime.ReplacementMethodInfo {
			TargetJniTypeUtf8               = (IntPtr)method->target_type,
			TargetJniMethodNameUtf8         = (IntPtr)method->target_name,
			TargetJniMethodSignature        = targetSignature,
			TargetJniMethodSignatureUtf8    = isStatic ? IntPtr.Zero : (IntPtr)method->target_signature,
			TargetJniMethodParameterCount   = paramCount,
			TargetJniMethodInstanceToStatic = isStatic,
		};

		if (Logger.LogAssembly) {
			string sourceType = GetSourceTypeForDiagnostics (jniSourceType, jniSourceTypeUtf8);
			string targetType = Marshal.PtrToStringUTF8 ((IntPtr)method->target_type) ?? "";
			string targetName = Marshal.PtrToStringUTF8 ((IntPtr)method->target_name) ?? "";
			string effectiveTargetSignature = targetSignature ??
				(method->target_signature == null ? jniMethodSignature.ToString () : Marshal.PtrToStringUTF8 ((IntPtr)method->target_signature) ?? "");
			var message = $"Remapping method `{sourceType}.{jniMethodName}{jniMethodSignature}` to " +
				$"`{targetType}.{targetName}{effectiveTargetSignature}`; " +
				$"param-count: {paramCount}; instance-to-static? {isStatic}";
			Logger.Log (LogLevel.Debug, "monodroid-assembly", message);
		}

		return ret;
	}

	internal static JniRuntime.ReplacementFieldInfo? GetReplacementFieldInfo (string jniSourceType, string jniFieldName, string jniFieldSignature)
		=> GetReplacementFieldInfo (jniSourceType, jniFieldName.AsSpan (), jniFieldSignature.AsSpan ());

	internal static unsafe JniRuntime.ReplacementFieldInfo? GetReplacementFieldInfo (
		string jniSourceType,
		ReadOnlySpan<char> jniFieldName,
		ReadOnlySpan<char> jniFieldSignature)
	{
		if (!IsInUse || string.IsNullOrEmpty (jniSourceType) || jniFieldName.IsEmpty)
			return null;

		NativeJniRemappingReplacementField* field;
		using (var name = new NullTerminatedUtf8 (jniFieldName, stackalloc byte [MaxStackallocBytes / 2]))
		using (var signature = new NullTerminatedUtf8 (jniFieldSignature, stackalloc byte [MaxStackallocBytes / 2])) {
			fixed (byte* namePtr = name.Bytes)
			fixed (byte* signaturePtr = signature.Bytes) {
				field = (NativeJniRemappingReplacementField*)RuntimeNativeMethods._monodroid_lookup_replacement_field_info (jniSourceType, namePtr, signaturePtr);
			}
		}

		if (field == null)
			return null;
		if (field->target_type == null || field->target_name == null) {
			throw new InvalidOperationException (
				$"JNI remapping entry for `{jniSourceType}.{jniFieldName}:{jniFieldSignature}` is missing target information.");
		}

		string targetType = Marshal.PtrToStringUTF8 ((IntPtr)field->target_type) ?? "";
		string targetName = Marshal.PtrToStringUTF8 ((IntPtr)field->target_name) ?? "";
		string targetSignature = field->target_signature == null
			? jniFieldSignature.ToString ()
			: Marshal.PtrToStringUTF8 ((IntPtr)field->target_signature) ?? "";

		if (Logger.LogAssembly) {
			var message = $"Remapping field `{jniSourceType}.{jniFieldName}:{jniFieldSignature}` to " +
				$"`{targetType}.{targetName}:{targetSignature}`";
			Logger.Log (LogLevel.Debug, "monodroid-assembly", message);
		}

		return new JniRuntime.ReplacementFieldInfo {
			SourceJniType = jniSourceType,
			SourceJniFieldName = jniFieldName.ToString (),
			SourceJniFieldSignature = jniFieldSignature.ToString (),
			TargetJniType = targetType,
			TargetJniFieldName = targetName,
			TargetJniFieldSignature = targetSignature,
		};
	}

	static string GetSourceTypeForDiagnostics (string? jniSourceType, IntPtr jniSourceTypeUtf8)
	{
		if (jniSourceTypeUtf8 == IntPtr.Zero)
			return jniSourceType ?? "";
		return Marshal.PtrToStringUTF8 (jniSourceTypeUtf8) ?? "";
	}

	ref struct NullTerminatedUtf8
	{
		byte[]? rented;

		public Span<byte> Bytes { get; }

		public NullTerminatedUtf8 (ReadOnlySpan<char> value, Span<byte> buffer)
		{
			int length = Encoding.UTF8.GetByteCount (value) + 1;
			if (length > buffer.Length) {
				rented = ArrayPool<byte>.Shared.Rent (length);
				buffer = rented;
			} else {
				rented = null;
			}

			int written = Encoding.UTF8.GetBytes (value, buffer);
			buffer [written] = 0;
			Bytes = buffer.Slice (0, written + 1);
		}

		public void Dispose ()
		{
			if (rented is not null) {
				ArrayPool<byte>.Shared.Return (rented);
				rented = null;
			}
		}
	}
}
