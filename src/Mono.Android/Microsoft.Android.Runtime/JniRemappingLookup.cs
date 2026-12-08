#nullable enable

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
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

static class JniRemappingLookup
{
	const int AsciiComparisonChunkSize = 16;
	const uint HeaderSize = 56;
	const uint TypeStride = 12;
	const uint IndexStride = 16;
	const uint MethodStride = 32;
	const uint FieldStride = 28;

	readonly ref struct NativeJniRemappingHeader
	{
		readonly ReadOnlySpan<byte> data;

		public NativeJniRemappingHeader (ReadOnlySpan<byte> data)
		{
			this.data = data.Slice (0, (int)HeaderSize);
		}

		public uint type_replacement_count => Read (0);
		public uint reverse_type_replacement_count => Read (4);
		public uint method_replacement_index_count => Read (8);
		public uint field_replacement_index_count => Read (12);
		public uint type_replacements => Read (16);
		public uint reverse_type_replacements => Read (20);
		public uint method_replacement_index => Read (24);
		public uint field_replacement_index => Read (28);
		public uint methods => Read (32);
		public uint fields => Read (36);
		public uint strings => Read (40);
		public uint strings_length => Read (44);
		public uint method_count => Read (48);
		public uint field_count => Read (52);

		// Android's supported ABIs are little-endian.
		uint Read (int offset) => BitConverter.ToUInt32 (data.Slice (offset, sizeof (uint)));

		public uint GetCount (int section) => section switch {
			0 => type_replacement_count,
			1 => reverse_type_replacement_count,
			2 => method_replacement_index_count,
			3 => field_replacement_index_count,
			4 => method_count,
			5 => field_count,
			_ => throw new ArgumentOutOfRangeException (nameof (section)),
		};

		public uint GetOffset (int section) => section switch {
			0 => type_replacements,
			1 => reverse_type_replacements,
			2 => method_replacement_index,
			3 => field_replacement_index,
			4 => methods,
			5 => fields,
			_ => throw new ArgumentOutOfRangeException (nameof (section)),
		};
	}

	struct NativeJniRemappingString
	{
		public uint  length;
		public byte* str;
	}

	struct NativeJniRemappingReplacementMethod
	{
		public byte* target_type;
		public byte* target_name;
		public byte* target_signature;
		public byte  is_static;
	}

	struct NativeJniRemappingReplacementField
	{
		public byte* target_type;
		public byte* target_name;
		public byte* target_signature;
	}

	struct NativeJniRemappingIndexMethodEntry
	{
		public NativeJniRemappingString            name;
		public NativeJniRemappingString            signature;
		public uint                               replacement;
	}

	struct NativeJniRemappingIndexTypeEntry
	{
		public NativeJniRemappingString            name;
		public uint                                method_count;
		public uint                                methods;
	}

	struct NativeJniRemappingTypeReplacementEntry
	{
		public NativeJniRemappingString name;
		public byte*                    replacement;
	}

	struct NativeJniRemappingIndexFieldEntry
	{
		public NativeJniRemappingString           name;
		public NativeJniRemappingString           signature;
		public uint                              replacement;
	}

	struct NativeJniRemappingIndexFieldTypeEntry
	{
		public NativeJniRemappingString          name;
		public uint                              field_count;
		public uint                              fields;
	}

	[ExtendedLayout (ExtendedLayoutKind.CStruct)]
	readonly struct NativeBinaryBlobPayload
	{
		// SAFETY: Descriptor fields copy scalar values; reading the native body retains Initialize's caller contract.
		public safe readonly IntPtr data;
		public safe readonly uint size;

		public bool IsValid () => data != IntPtr.Zero && size >= HeaderSize && size <= 256 * 1024 * 1024;
	}

	static byte* table;
	static uint size;
	static readonly ConcurrentDictionary<string, string> reverseTypes = new (StringComparer.Ordinal);
	static readonly ConcurrentDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> reverseTypesBySpan =
		reverseTypes.GetAlternateLookup<ReadOnlySpan<char>> ();

	static NativeJniRemappingHeader Header => new (Data);

	static ReadOnlySpan<byte> Data {
		get {
			unsafe {
				// SAFETY: Initialize validates size; the native host retains the mapped or decoded body for the process lifetime.
				return new ReadOnlySpan<byte> (table, checked ((int)size));
			}
		}
	}

	/// <safety>
	/// When nonzero, <paramref name="data"/> must address a live native BinaryBlobPayload descriptor whose body
	/// remains readable for its declared size throughout the process lifetime.
	/// The body must be a valid generated remapping table, including in-bounds record/string offsets and lengths
	/// and readable NUL-terminated UTF-8 strings; descriptor/section checks alone do not prove those invariants.
	/// Serialize initialization against lookups and any other initialization. The table pointer is published
	/// before validation finishes: on failure, keep its storage live and do not perform lookups on that state.
	/// </safety>
	internal static unsafe void Initialize (IntPtr data)
	{
		unsafe {
			// SAFETY: the caller supplies the descriptor and process-lifetime body; checks below validate its declared layout.
			reverseTypes.Clear ();
			if (!RuntimeFeature.JniRemapping || data == IntPtr.Zero) {
				table = null;
				return;
			}

			// SAFETY: both native hosts pass a process-lifetime descriptor, not a body or temporary stack address.
			NativeBinaryBlobPayload payload = unsafe(*(NativeBinaryBlobPayload*)data);
			if (!payload.IsValid ())
				throw new InvalidDataException ("Invalid native JNI remapping table.");

			table = (byte*)payload.data;
			size = payload.size;
			var header = Header;
			uint strings = header.strings;
			uint stringsLength = header.strings_length;
			if (strings < HeaderSize || !Contains (strings, stringsLength) ||
					stringsLength == 0 || Data [(int)strings] != 0)
				throw new InvalidDataException ("Invalid JNI remapping string section.");
			for (int i = 0; i < 6; i++) {
				uint stride = i < 2 ? TypeStride : i < 4 ? IndexStride : i == 4 ? MethodStride : FieldStride;
				uint offset = header.GetOffset (i);
				uint count = header.GetCount (i);
				if (!Contains (offset, (ulong)count * stride) || offset < HeaderSize ||
						(ulong)offset + (ulong)count * stride > strings)
					throw new InvalidDataException ("JNI remapping table index is outside the declared data.");
			}
		}
	}

	static bool Contains (uint offset, ulong length) => offset <= size && length <= size - offset;

	static uint Read (uint offset)
	{
		if (!Contains (offset, 4))
			throw new InvalidDataException ("JNI remapping table access exceeds its bounds.");
		return BitConverter.ToUInt32 (Data.Slice ((int)offset, sizeof (uint)));
	}

	// SAFETY: Read bounds the string record; Initialize's caller guarantees the target's
	// pointer/length describe process-lifetime readable UTF-8 data, not these record checks.
	static NativeJniRemappingString ReadString (uint offset)
		=> unsafe(new () {
			str = table + Read (offset),
			length = Read (offset + 4),
		});

	// SAFETY: Read bounds this type record; the producer guarantees the target extents/terminators
	// borrowed through ReadString and CString.
	static NativeJniRemappingTypeReplacementEntry ReadType (uint offset)
		=> unsafe(new () {
			name = ReadString (offset),
			replacement = CString (Read (offset + 8)),
		});

	static NativeJniRemappingIndexTypeEntry ReadMethodType (uint offset)
		=> new () { name = ReadString (offset), method_count = Read (offset + 12), methods = Read (offset + 8) };

	static NativeJniRemappingIndexFieldTypeEntry ReadFieldType (uint offset)
		=> new () { name = ReadString (offset), field_count = Read (offset + 12), fields = Read (offset + 8) };

	static NativeJniRemappingIndexMethodEntry ReadMethod (uint offset)
		=> new () { name = ReadString (offset), signature = ReadString (offset + 8), replacement = offset + 16 };

	static NativeJniRemappingIndexFieldEntry ReadField (uint offset)
		=> new () { name = ReadString (offset), signature = ReadString (offset + 8), replacement = offset + 16 };

	static NativeJniRemappingReplacementMethod ReadReplacementMethod (uint offset)
	{
		unsafe {
			// SAFETY: Read bounds the replacement record and validates the static flag; target strings borrow the producer-validated process-lifetime table, without copying.
			uint isStatic = Read (offset + 12);
			if (isStatic > 1)
				throw new InvalidDataException ("JNI remapping method has an invalid instance-to-static flag.");
			return new () {
				target_type = CString (Read (offset)),
				target_name = CString (Read (offset + 4)),
				target_signature = CString (Read (offset + 8)),
				is_static = (byte)isStatic,
			};
		}
	}

	// SAFETY: Read bounds the three field offsets; CString borrows their producer-validated,
	// process-lifetime NUL-terminated targets.
	static NativeJniRemappingReplacementField ReadReplacementField (uint offset)
		=> unsafe(new () {
			target_type = CString (Read (offset)),
			target_name = CString (Read (offset + 4)),
			target_signature = CString (Read (offset + 8)),
		});

	static uint Entry (int section, uint position, uint stride)
	{
		if (position >= Header.GetCount (section))
			throw new InvalidDataException ("JNI remapping entry exceeds its bounds.");
		uint offset = checked (Header.GetOffset (section) + position * stride);
		if (!Contains (offset, stride))
			throw new InvalidDataException ("JNI remapping entry exceeds its bounds.");
		return offset;
	}

	// The build-time writer validates string offsets, byte lengths, UTF-8 and NUL terminators.
	// SAFETY: offset is a generated-table string offset or zero; Initialize's caller guarantees
	// the target extent/terminator. Pointer addition does not validate that storage.
	static byte* CString (uint offset) => unsafe(offset == 0 ? null : table + offset);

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
			Logger.Log (LogLevel.Debug, "DOTNET-assembly", message);
		}

		return replacements;
	}

	internal static string? GetReplacementType (string? jniSimpleReference)
	{
		unsafe {
			// SAFETY: generated-table strings are NUL-terminated and retained by the native host; only a managed copy escapes.
			byte* replacement = GetReplacementTypeUtf8 (jniSimpleReference);
			return replacement == null ? null : Marshal.PtrToStringUTF8 ((IntPtr) replacement);
		}
	}

	/// <safety>
	/// Retain the native table owner through every use of returned NUL-terminated bytes;
	/// no alias may modify/free them or race table reinitialization with readers. Read-only
	/// aliasing is allowed. No ownership transfers, including on failure.
	/// </safety>
	internal static byte* GetReplacementTypeUtf8 (string? jniSimpleReference)
	{
		unsafe {
			// SAFETY: the input is managed text; only Initialize-owned process-lifetime table storage is inspected, and the returned pointer merely borrows that storage.
			if (!RuntimeFeature.JniRemapping || jniSimpleReference is null || table == null || jniSimpleReference.Length == 0)
				return null;

			return LookupType (0, jniSimpleReference);
		}
	}

	internal static string? GetReverseType (string? jniSimpleReference)
	{
		unsafe {
			// SAFETY: the cache factory reads the retained native table and copies any matched string to managed storage; no input pointer comes from the managed caller.
			if (!RuntimeFeature.JniRemapping || jniSimpleReference is null || table == null || jniSimpleReference.Length == 0)
				return null;

			return GetReverseType (jniSimpleReference.AsSpan ());
		}
	}

	internal static string? GetReverseType (scoped ReadOnlySpan<char> jniSimpleReference)
	{
		unsafe {
			// SAFETY: the cache factory reads the retained native table and copies any matched string to managed storage; the input is a bounded managed span.
			if (!RuntimeFeature.JniRemapping || table == null || jniSimpleReference.IsEmpty)
				return null;

			if (reverseTypesBySpan.TryGetValue (jniSimpleReference, out var replacement)) {
				return replacement.AsSpan ().SequenceEqual (jniSimpleReference) ? null : replacement;
			}

			string name = jniSimpleReference.ToString ();
			replacement = reverseTypes.GetOrAdd (name, static source => LookupReverseType (source));
			return replacement.AsSpan ().SequenceEqual (jniSimpleReference) ? null : replacement;
		}
	}

	static string LookupReverseType (string jniSimpleReference)
	{
		unsafe {
			// SAFETY: LookupType returns null or a process-lifetime generated-table string; PtrToStringUTF8 consumes that producer-validated NUL-terminated region.
			byte* replacement = LookupType (1, jniSimpleReference);
			return replacement == null
				? jniSimpleReference
				: Marshal.PtrToStringUTF8 ((IntPtr)replacement) ?? jniSimpleReference;
		}
	}

	internal static JniRuntime.ReplacementMethodInfo? GetReplacementMethodInfo (string jniSourceType, string jniMethodName, string jniMethodSignature)
	{
		unsafe {
			// SAFETY: all source inputs are managed strings; target pointers borrow the generated table while PtrToStringUTF8 creates the existing managed copies.
			var replacement = GetReplacementMethodInfo (jniSourceType, jniMethodName.AsSpan (), jniMethodSignature.AsSpan ());
			if (replacement is not JniRuntime.ReplacementMethodInfo info)
				return null;

			info.SourceJniType = jniSourceType;
			info.SourceJniMethodName = jniMethodName;
			info.SourceJniMethodSignature = jniMethodSignature;
			info.TargetJniType = Marshal.PtrToStringUTF8 ((IntPtr) info.TargetJniTypeUtf8Pointer)
				?? throw new InvalidOperationException ("JNI remapping target type is not valid UTF-8.");
			info.TargetJniMethodName = Marshal.PtrToStringUTF8 ((IntPtr) info.TargetJniMethodNameUtf8Pointer)
				?? throw new InvalidOperationException ("JNI remapping target method name is not valid UTF-8.");
			info.TargetJniMethodSignature ??= info.TargetJniMethodSignatureUtf8Pointer == null
				? jniMethodSignature
				: Marshal.PtrToStringUTF8 ((IntPtr) info.TargetJniMethodSignatureUtf8Pointer)
					?? throw new InvalidOperationException ("JNI remapping target method signature is not valid UTF-8.");
			return info;
		}
	}

	internal static JniRuntime.ReplacementMethodInfo? GetReplacementMethodInfo (string jniSourceType, ReadOnlySpan<char> jniMethodName, ReadOnlySpan<char> jniMethodSignature)
	{
		unsafe {
			// SAFETY: the null raw source selects the managed-name path; target borrows refer only to the process-lived table.
			return GetReplacementMethodInfo (jniSourceType.AsSpan (), null, jniMethodName, jniMethodSignature);
		}
	}

	/// <safety>
	/// Keep source bytes readable through their NUL and unchanged until return or throw;
	/// no alias may write/free them. Targets borrow the host-retained table; do not race
	/// mutation/reinitialization with readers. Source ownership does not transfer.
	/// </safety>
	internal static unsafe JniRuntime.ReplacementMethodInfo? GetReplacementMethodInfo (byte* jniSourceTypeUtf8, ReadOnlySpan<char> jniMethodName, ReadOnlySpan<char> jniMethodSignature)
	{
		if (jniSourceTypeUtf8 == null)
			throw new ArgumentNullException (nameof (jniSourceTypeUtf8));
		unsafe {
			// SAFETY: the caller keeps the source NUL-terminated buffer live for this synchronous table lookup.
			return GetReplacementMethodInfo (default, jniSourceTypeUtf8, jniMethodName, jniMethodSignature);
		}
	}

	/// <safety>
	/// A non-null source has the raw overload's call-duration contract; null selects the
	/// managed span. Keep the native table immutable and alive through all returned target
	/// reads, including failure diagnostics. No source ownership transfers.
	/// </safety>
	static unsafe JniRuntime.ReplacementMethodInfo? GetReplacementMethodInfo (
		ReadOnlySpan<char> jniSourceType,
		byte* jniSourceTypeUtf8,
		ReadOnlySpan<char> jniMethodName,
		ReadOnlySpan<char> jniMethodSignature)
	{
		unsafe {
			// SAFETY: the optional native source name is caller-retained and NUL-terminated; all replacement pointers come from producer-validated table offsets, retained even if lookup throws.
			if (!RuntimeFeature.JniRemapping || table == null)
				return null;

			byte* matchedSignature;
			// SAFETY: the native JNI type-name caller supplies a live NUL-terminated UTF-8 string.
			NativeJniRemappingReplacementMethod? result = jniSourceTypeUtf8 == null
				? LookupMethod (jniSourceType, jniMethodName, jniMethodSignature, out matchedSignature)
				: LookupMethod (MemoryMarshal.CreateReadOnlySpanFromNullTerminated (jniSourceTypeUtf8),
					jniMethodName, jniMethodSignature, out matchedSignature);

			if (result is not { } method)
				return null;
			if (method.target_type == null || method.target_name == null) {
				string sourceType = GetSourceTypeForDiagnostics (jniSourceType, jniSourceTypeUtf8);
				throw new InvalidDataException (
					$"JNI remapping entry for `{sourceType}.{jniMethodName}{jniMethodSignature}` has invalid target information.");
			}

			int? paramCount = null;
			bool isStatic = method.is_static != 0;
			string? targetSignature = null;
			if (isStatic) {
				string sourceType = GetSourceTypeForDiagnostics (jniSourceType, jniSourceTypeUtf8);
				string sourceSignature = jniMethodSignature.ToString ();
				paramCount = JniMemberSignature.GetParameterCountFromMethodSignature (sourceSignature) + 1;
				targetSignature = method.target_signature == null
					? $"(L{sourceType};" + sourceSignature.Substring ("(".Length)
					: Marshal.PtrToStringUTF8 ((IntPtr)method.target_signature);
			}

			var ret = new JniRuntime.ReplacementMethodInfo {
				TargetJniTypeUtf8Pointer        = method.target_type,
				TargetJniMethodNameUtf8Pointer  = method.target_name,
				TargetJniMethodSignature        = targetSignature,
				TargetJniMethodSignatureUtf8Pointer = isStatic
					? null
					: method.target_signature == null ? matchedSignature : method.target_signature,
				TargetJniMethodParameterCount   = paramCount,
				TargetJniMethodInstanceToStatic = isStatic,
			};

			if (Logger.LogAssembly) {
				string sourceType = GetSourceTypeForDiagnostics (jniSourceType, jniSourceTypeUtf8);
				string targetType = Marshal.PtrToStringUTF8 ((IntPtr)method.target_type) ?? "";
				string targetName = Marshal.PtrToStringUTF8 ((IntPtr)method.target_name) ?? "";
				string effectiveTargetSignature = targetSignature ??
					(matchedSignature == null ? jniMethodSignature.ToString () : Marshal.PtrToStringUTF8 ((IntPtr)matchedSignature) ?? "");
				var message = $"Remapping method `{sourceType}.{jniMethodName}{jniMethodSignature}` to " +
					$"`{targetType}.{targetName}{effectiveTargetSignature}`; " +
					$"param-count: {paramCount}; instance-to-static? {isStatic}";
				Logger.Log (LogLevel.Debug, "DOTNET-assembly", message);
			}

			return ret;
		}
	}

	internal static JniRuntime.ReplacementFieldInfo? GetReplacementFieldInfo (string jniSourceType, string jniFieldName, string jniFieldSignature)
		=> GetReplacementFieldInfo (jniSourceType, jniFieldName.AsSpan (), jniFieldSignature.AsSpan ());

	internal static JniRuntime.ReplacementFieldInfo? GetReplacementFieldInfo (
		string jniSourceType,
		ReadOnlySpan<char> jniFieldName,
		ReadOnlySpan<char> jniFieldSignature)
	{
		unsafe {
			// SAFETY: source field names are managed; matched target strings borrow the generated process-lifetime table while the existing managed result strings are created.
			if (!RuntimeFeature.JniRemapping || table == null)
				return null;

			NativeJniRemappingReplacementField? result = LookupField (
				jniSourceType,
				jniFieldName,
				jniFieldSignature);
			if (result is not { } field)
				return null;
			if (field.target_type == null || field.target_name == null) {
				throw new InvalidDataException (
					$"JNI remapping entry for `{jniSourceType}.{jniFieldName}:{jniFieldSignature}` has invalid target information.");
			}

			string targetType = Marshal.PtrToStringUTF8 ((IntPtr)field.target_type) ?? "";
			string targetName = Marshal.PtrToStringUTF8 ((IntPtr)field.target_name) ?? "";
			string targetSignature = field.target_signature == null
				? jniFieldSignature.ToString ()
				: Marshal.PtrToStringUTF8 ((IntPtr)field.target_signature) ?? "";

			if (Logger.LogAssembly) {
				var message = $"Remapping field `{jniSourceType}.{jniFieldName}:{jniFieldSignature}` to " +
					$"`{targetType}.{targetName}:{targetSignature}`";
				Logger.Log (LogLevel.Debug, "DOTNET-assembly", message);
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
	}

	/// <safety>
	/// Keep non-null source bytes readable through their NUL and unchanged until return or
	/// throw, without writes/frees through aliases. Null uses the managed source; no bytes are retained.
	/// </safety>
	static unsafe string GetSourceTypeForDiagnostics (ReadOnlySpan<char> jniSourceType, byte* jniSourceTypeUtf8)
	{
		if (jniSourceTypeUtf8 == null)
			return jniSourceType.ToString ();
		unsafe {
			// SAFETY: the lookup caller retains the source through error/log formatting; conversion copies before returning.
			return Marshal.PtrToStringUTF8 ((IntPtr) jniSourceTypeUtf8) ?? "";
		}
	}

	static bool Equal (NativeJniRemappingString value, ReadOnlySpan<byte> key)
	{
		// SAFETY: value comes from the generated table and retains its producer-validated byte extent; equality first checks length, then reads exactly key.Length bytes.
		return unsafe(value.length == (uint)key.Length &&
			new ReadOnlySpan<byte> (value.str, key.Length).SequenceEqual (key));
	}

	static bool Equal (NativeJniRemappingString value, ReadOnlySpan<char> key, bool keyIsAscii)
	{
		unsafe {
			// SAFETY: value's pointer/length come from the producer-validated retained table; checked conversion limits the managed span length, not the underlying native extent.
			ReadOnlySpan<byte> utf8 = new ReadOnlySpan<byte> (value.str, checked ((int)value.length));
			return keyIsAscii
				? Ascii.Equals (utf8, key)
				: CompareUtf8ToUtf16 (utf8, key) == 0;
		}
	}

	static int Compare (NativeJniRemappingString value, ReadOnlySpan<byte> key)
	{
		// SAFETY: value's generated-table pointer remains readable for value.length bytes during comparison; checked conversion prevents an oversized managed span length.
		return unsafe(new ReadOnlySpan<byte> (value.str, checked ((int)value.length)).SequenceCompareTo (key));
	}

	static int Compare (NativeJniRemappingString value, ReadOnlySpan<char> key, bool keyIsAscii)
	{
		unsafe {
			// SAFETY: value's producer-validated byte extent is retained with the native table; the managed key spans bound the ASCII/UTF-16 comparison.
			ReadOnlySpan<byte> utf8 = new ReadOnlySpan<byte> (value.str, checked ((int)value.length));
			return keyIsAscii ? CompareUtf8ToAscii (utf8, key) : CompareUtf8ToUtf16 (utf8, key);
		}
	}

	static int CompareUtf8ToAscii (ReadOnlySpan<byte> utf8, ReadOnlySpan<char> ascii)
	{
		int commonLength = Math.Min (utf8.Length, ascii.Length);
		int offset = 0;
		while (commonLength - offset >= AsciiComparisonChunkSize) {
			ReadOnlySpan<byte> utf8Chunk = utf8.Slice (offset, AsciiComparisonChunkSize);
			ReadOnlySpan<char> asciiChunk = ascii.Slice (offset, AsciiComparisonChunkSize);
			if (!Ascii.Equals (utf8Chunk, asciiChunk)) {
				for (int i = 0; i < AsciiComparisonChunkSize; i++) {
					int result = utf8Chunk [i].CompareTo ((byte)asciiChunk [i]);
					if (result != 0)
						return result;
				}
			}
			offset += AsciiComparisonChunkSize;
		}

		ReadOnlySpan<byte> utf8Tail = utf8.Slice (offset, commonLength - offset);
		ReadOnlySpan<char> asciiTail = ascii.Slice (offset, commonLength - offset);
		if (!Ascii.Equals (utf8Tail, asciiTail)) {
			for (int i = 0; i < utf8Tail.Length; i++) {
				int result = utf8Tail [i].CompareTo ((byte)asciiTail [i]);
				if (result != 0)
					return result;
			}
		}
		return utf8.Length.CompareTo (ascii.Length);
	}

	static int CompareUtf8ToUtf16 (ReadOnlySpan<byte> utf8, ReadOnlySpan<char> utf16)
	{
		// Generated table strings and runtime JNI names are well-formed Unicode. Replacement behavior
		// below only keeps the comparator deterministic if malformed input reaches this internal API.
		while (!utf8.IsEmpty && !utf16.IsEmpty) {
			while (!utf8.IsEmpty && !utf16.IsEmpty && utf8 [0] < 0x80 && utf16 [0] < 0x80) {
				int result = utf8 [0].CompareTo ((byte)utf16 [0]);
				if (result != 0)
					return result;
				utf8 = utf8.Slice (1);
				utf16 = utf16.Slice (1);
			}
			if (utf8.IsEmpty || utf16.IsEmpty)
				break;

			OperationStatus utf8Status = Rune.DecodeFromUtf8 (utf8, out Rune utf8Rune, out int utf8Consumed);
			if (utf8Status != OperationStatus.Done) {
				utf8Rune = Rune.ReplacementChar;
				utf8Consumed = 1;
			}

			OperationStatus utf16Status = Rune.DecodeFromUtf16 (utf16, out Rune utf16Rune, out int utf16Consumed);
			if (utf16Status != OperationStatus.Done) {
				utf16Rune = Rune.ReplacementChar;
				utf16Consumed = 1;
			}

			int runeComparison = utf8Rune.Value.CompareTo (utf16Rune.Value);
			if (runeComparison != 0)
				return runeComparison;

			utf8 = utf8.Slice (utf8Consumed);
			utf16 = utf16.Slice (utf16Consumed);
		}

		if (utf8.IsEmpty)
			return utf16.IsEmpty ? 0 : -1;
		return 1;
	}

	static uint LowerBoundByName (int section, uint start, uint count, uint stride, ReadOnlySpan<byte> key)
	{
		uint left = start;
		uint right = start + count;
		while (left < right) {
			uint middle = left + (right - left) / 2;
			var entryName = ReadString (Entry (section, middle, stride));
			if (Compare (entryName, key) < 0) {
				left = middle + 1;
			} else {
				right = middle;
			}
		}
		return left;
	}

	static uint LowerBoundByName (int section, uint start, uint count, uint stride, ReadOnlySpan<char> key, bool keyIsAscii)
	{
		uint left = start;
		uint right = start + count;
		while (left < right) {
			uint middle = left + (right - left) / 2;
			var entryName = ReadString (Entry (section, middle, stride));
			if (Compare (entryName, key, keyIsAscii) < 0) {
				left = middle + 1;
			} else {
				right = middle;
			}
		}
		return left;
	}

	static byte* LookupType (int section, ReadOnlySpan<char> key)
	{
		unsafe {
			// SAFETY: the managed key is bounded; Entry checks record positions while CString borrows the producer-validated, process-lifetime replacement string.
			bool keyIsAscii = Ascii.IsValid (key);
			uint index = LowerBoundByName (section, 0, Header.GetCount (section), TypeStride, key, keyIsAscii);
			if (index >= Header.GetCount (section))
				return null;
			uint offset = Entry (section, index, TypeStride);
			if (!Equal (ReadString (offset), key, keyIsAscii))
				return null;
			return ReadType (offset).replacement;
		}
	}

	static NativeJniRemappingReplacementMethod? LookupMethod (
		ReadOnlySpan<byte> sourceType, ReadOnlySpan<char> name, ReadOnlySpan<char> signature, out byte* matchedSignature)
	{
		unsafe {
			// SAFETY: the native-name overload supplies a bounded borrowed span; table records and target strings retain the extents guaranteed by the Initialize caller.
			matchedSignature = null;
			uint typeIndex = LowerBoundByName (2, 0, Header.method_replacement_index_count, IndexStride, sourceType);
			if (typeIndex >= Header.method_replacement_index_count)
				return null;
			var type = ReadMethodType (Entry (2, typeIndex, IndexStride));
			return Equal (type.name, sourceType) ? LookupMethod (type, name, signature, out matchedSignature) : null;
		}
	}

	static NativeJniRemappingReplacementMethod? LookupMethod (
		ReadOnlySpan<char> sourceType, ReadOnlySpan<char> name, ReadOnlySpan<char> signature, out byte* matchedSignature)
	{
		unsafe {
			// SAFETY: the managed source/name/signature spans are bounded; the table owner retains every record/string extent read by the shared lookup.
			matchedSignature = null;
			bool sourceTypeIsAscii = Ascii.IsValid (sourceType);
			uint typeIndex = LowerBoundByName (2, 0, Header.method_replacement_index_count, IndexStride, sourceType, sourceTypeIsAscii);
			if (typeIndex >= Header.method_replacement_index_count)
				return null;
			var type = ReadMethodType (Entry (2, typeIndex, IndexStride));
			return Equal (type.name, sourceType, sourceTypeIsAscii)
				? LookupMethod (type, name, signature, out matchedSignature) : null;
		}
	}

	static NativeJniRemappingReplacementMethod? LookupMethod (
		NativeJniRemappingIndexTypeEntry type, ReadOnlySpan<char> name, ReadOnlySpan<char> signature, out byte* matchedSignature)
	{
		unsafe {
			// SAFETY: matchedSignature borrows the generated table; bounded managed keys are compared against producer-validated native string extents until lookup completes.
			matchedSignature = null;
			if (type.methods > Header.method_count || type.method_count > Header.method_count - type.methods)
				throw new InvalidDataException ("JNI remapping method group exceeds its table.");
			uint end = type.methods + type.method_count;
			bool nameIsAscii = Ascii.IsValid (name);
			uint first = LowerBoundByName (4, type.methods, type.method_count, MethodStride, name, nameIsAscii);
			if (first >= end || !Equal (ReadMethod (Entry (4, first, MethodStride)).name, name, nameIsAscii))
				return null;

			uint last = first + 1;
			while (last < end && Equal (ReadMethod (Entry (4, last, MethodStride)).name, name, nameIsAscii))
				last++;

			if (signature.Length > 0) {
				bool signatureIsAscii = Ascii.IsValid (signature);
				for (uint i = first; i < last; i++) {
					var entry = ReadMethod (Entry (4, i, MethodStride));
					if (entry.signature.length != 0 && Equal (entry.signature, signature, signatureIsAscii)) {
						matchedSignature = entry.signature.str;
						return ReadReplacementMethod (entry.replacement);
					}
				}

				int closeParenthesis = signature.Length - 1;
				while (closeParenthesis >= 0 && signature [closeParenthesis] != ')')
					closeParenthesis--;
				int prefixLength = closeParenthesis + 1;
				if (prefixLength > 0 && prefixLength != signature.Length) {
					ReadOnlySpan<char> signaturePrefix = signature.Slice (0, prefixLength);
					bool signaturePrefixIsAscii = signatureIsAscii || Ascii.IsValid (signaturePrefix);
					for (uint i = first; i < last; i++) {
						var entry = ReadMethod (Entry (4, i, MethodStride));
						if (entry.signature.length != 0 && Equal (entry.signature, signaturePrefix, signaturePrefixIsAscii))
							return ReadReplacementMethod (entry.replacement);
					}
				}
			}

			for (uint i = first; i < last; i++) {
				var entry = ReadMethod (Entry (4, i, MethodStride));
				if (entry.signature.length == 0)
					return ReadReplacementMethod (entry.replacement);
			}
			return null;
		}
	}

	static NativeJniRemappingReplacementField? LookupField (
		ReadOnlySpan<char> sourceType, ReadOnlySpan<char> name, ReadOnlySpan<char> signature)
	{
		bool sourceTypeIsAscii = Ascii.IsValid (sourceType);
		uint typeIndex = LowerBoundByName (3, 0, Header.field_replacement_index_count, IndexStride, sourceType, sourceTypeIsAscii);
		if (typeIndex >= Header.field_replacement_index_count)
			return null;
		var type = ReadFieldType (Entry (3, typeIndex, IndexStride));
		if (!Equal (type.name, sourceType, sourceTypeIsAscii))
			return null;
		if (type.fields > Header.field_count || type.field_count > Header.field_count - type.fields)
			throw new InvalidDataException ("JNI remapping field group exceeds its table.");

		uint end = type.fields + type.field_count;
		bool nameIsAscii = Ascii.IsValid (name);
		uint first = LowerBoundByName (5, type.fields, type.field_count, FieldStride, name, nameIsAscii);
		if (first >= end || !Equal (ReadField (Entry (5, first, FieldStride)).name, name, nameIsAscii))
			return null;

		uint last = first + 1;
		while (last < end && Equal (ReadField (Entry (5, last, FieldStride)).name, name, nameIsAscii))
			last++;

		bool signatureIsAscii = Ascii.IsValid (signature);
		for (uint i = first; i < last; i++) {
			var entry = ReadField (Entry (5, i, FieldStride));
			if (entry.signature.length != 0 && Equal (entry.signature, signature, signatureIsAscii))
				return ReadReplacementField (entry.replacement);
		}
		for (uint i = first; i < last; i++) {
			var entry = ReadField (Entry (5, i, FieldStride));
			if (entry.signature.length == 0)
				return ReadReplacementField (entry.replacement);
		}
		return null;
	}
}
