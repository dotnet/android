using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Shared plumbing for building PE assemblies with System.Reflection.Metadata.
/// Owns the <see cref="MetadataBuilder"/>, common assembly/type references, scratch blob builders,
/// and the final PE serialisation.  Both <see cref="TypeMapAssemblyEmitter"/> and
/// <see cref="RootTypeMapAssemblyGenerator"/> delegate to this instead of duplicating boilerplate.
/// </summary>
sealed class PEAssemblyBuilder
{
	const int MinimumMaxStack = 8;
	const int MaxStackSafetyPadding = 4;

	// Mono.Android strong name public key token (84e04ff9cfb79065)
	static readonly byte [] MonoAndroidPublicKeyToken = { 0x84, 0xe0, 0x4f, 0xf9, 0xcf, 0xb7, 0x90, 0x65 };

	readonly Dictionary<string, AssemblyReferenceHandle> _asmRefCache = new (StringComparer.OrdinalIgnoreCase);
	readonly Dictionary<(string AssemblyName, string TypeName, bool EncodeAsValueType, string? Arguments), EntityHandle> _typeRefCache = new ();

	// Reusable scratch BlobBuilders — avoids allocating a new one per method body / attribute / member ref.
	// Each is Clear()'d before use. Safe because all emission is single-threaded and non-reentrant.
	readonly BlobBuilder _sigBlob = new BlobBuilder (64);
	readonly BlobBuilder _codeBlob = new BlobBuilder (256);
	readonly BlobBuilder _attrBlob = new BlobBuilder (64);

	MemberReferenceHandle _debuggerDisableUserUnhandledExceptionsCtorRef;
	BlobHandle _debuggerDisableUserUnhandledExceptionsBlob;
	MemberReferenceHandle _assemblyMetadataAttributeCtorRef;

	// Holds raw byte data for fields with FieldAttributes.HasFieldRVA (e.g., UTF-8 string literals).
	// Passed to ManagedPEBuilder as the mappedFieldData section.
	readonly BlobBuilder _mappedFieldData = new BlobBuilder ();

	// Cache of sized value types for RVA fields, keyed by byte length.
	// Avoids creating duplicate __utf8_N types when multiple fields share the same size.
	readonly Dictionary<int, TypeDefinitionHandle> _sizedTypeCache = new ();

	// JNI signatures are owner-independent and can safely share one RVA field. JNI method names
	// are owner-specific after R8 rewriting, so each registration receives its own field.
	readonly Dictionary<string, FieldDefinitionHandle> _sharedUtf8FieldCache = new (StringComparer.Ordinal);
	readonly Dictionary<string, Queue<FieldDefinitionHandle>> _uniqueUtf8FieldCache = new (StringComparer.Ordinal);
	TypeDefinitionHandle _privateImplDetailsType;
	int _utf8FieldCounter;

	readonly Version _systemRuntimeVersion;

	public MetadataBuilder Metadata { get; } = new MetadataBuilder ();
	public BlobBuilder ILBuilder { get; } = new BlobBuilder ();

	public AssemblyReferenceHandle SystemRuntimeRef { get; private set; }
	public AssemblyReferenceHandle SystemRuntimeInteropServicesRef { get; private set; }
	public AssemblyReferenceHandle MonoAndroidRef { get; private set; }

	public PEAssemblyBuilder (Version systemRuntimeVersion)
	{
		_systemRuntimeVersion = systemRuntimeVersion ?? throw new ArgumentNullException (nameof (systemRuntimeVersion));
	}

	/// <summary>
	/// Emits the assembly definition, module definition, common assembly references, and &lt;Module&gt; type.
	/// Call this first.
	/// </summary>
	public void EmitPreamble (string assemblyName, string moduleName, ReadOnlySpan<byte> contentFingerprint = default)
	{
		_asmRefCache.Clear ();
		_typeRefCache.Clear ();

		Metadata.AddAssembly (
			Metadata.GetOrAddString (assemblyName),
			new Version (1, 0, 0, 0),
			culture: default,
			publicKey: default,
			flags: 0,
			hashAlgorithm: AssemblyHashAlgorithm.None);

		Metadata.AddModule (
			generation: 0,
			Metadata.GetOrAddString (moduleName),
			Metadata.GetOrAddGuid (MetadataHelper.DeterministicMvid (moduleName, contentFingerprint)),
			encId: default,
			encBaseId: default);

		// Common assembly references
		SystemRuntimeRef = AddAssemblyRef ("System.Runtime", _systemRuntimeVersion);
		SystemRuntimeInteropServicesRef = AddAssemblyRef ("System.Runtime.InteropServices", _systemRuntimeVersion);
		MonoAndroidRef = AddAssemblyRef ("Mono.Android", new Version (0, 0, 0, 0), MonoAndroidPublicKeyToken);

		// <Module> type
		Metadata.AddTypeDefinition (
			default, default,
			Metadata.GetOrAddString ("<Module>"),
			default,
			MetadataTokens.FieldDefinitionHandle (1),
			MetadataTokens.MethodDefinitionHandle (1));

		// Generated typemaps are reflection-free; mark them like the _Microsoft.Android.TypeMaps reference assembly.
		EmitAssemblyMetadataAttribute ("IsTrimmable", "True");
		EmitAssemblyMetadataAttribute ("IsAotCompatible", "True");
	}

	void EmitAssemblyMetadataAttribute (string key, string value)
	{
		if (_assemblyMetadataAttributeCtorRef.IsNil) {
			var attributeType = Metadata.AddTypeReference (SystemRuntimeRef,
				Metadata.GetOrAddString ("System.Reflection"),
				Metadata.GetOrAddString ("AssemblyMetadataAttribute"));
			_assemblyMetadataAttributeCtorRef = AddMemberRef (attributeType, ".ctor",
				sig => sig.MethodSignature (isInstanceMethod: true).Parameters (2,
					rt => rt.Void (),
					p => {
						p.AddParameter ().Type ().String ();
						p.AddParameter ().Type ().String ();
					}));
		}
		Metadata.AddCustomAttribute (EntityHandle.AssemblyDefinition, _assemblyMetadataAttributeCtorRef,
			BuildAttributeBlob (key, value));
	}

	/// <summary>
	/// Serialises the metadata + IL into a PE DLL and writes it to the given <paramref name="stream"/>.
	/// </summary>
	public void WritePE (Stream stream)
	{
		var peBlob = SerializePE ();
		if (stream is MemoryStream memoryStream && memoryStream.Length == 0 && memoryStream.Capacity < peBlob.Count) {
			memoryStream.Capacity = peBlob.Count;
		}
		peBlob.WriteContentTo (stream);
	}

	/// <summary>
	/// Serialises the metadata + IL into a PE DLL and returns a read-only stream over the
	/// serialised bytes. Unlike <see cref="WritePE(Stream)"/> the image is not copied into a
	/// second contiguous buffer.
	/// </summary>
	public Stream CreatePEStream () => new BlobBuilderStream (SerializePE ());

	BlobBuilder SerializePE ()
	{
		var peBuilder = new ManagedPEBuilder (
			new PEHeaderBuilder (imageCharacteristics: Characteristics.Dll),
			new MetadataRootBuilder (Metadata),
			ILBuilder,
			mappedFieldData: _mappedFieldData.Count > 0 ? _mappedFieldData : null,
			// ManagedPEBuilder otherwise uses a time-based id, changing bytes on every regeneration.
			deterministicIdProvider: DeterministicContentId);
		var peBlob = new BlobBuilder ();
		peBuilder.Serialize (peBlob);
		return peBlob;
	}

	static BlobContentId DeterministicContentId (IEnumerable<Blob> content)
	{
		using var hash = IncrementalHash.CreateHash (HashAlgorithmName.SHA256);
		foreach (var blob in content) {
			var segment = blob.GetBytes ();
			if (segment.Count == 0) {
				continue;
			}
			Debug.Assert (segment.Array is not null);
			hash.AppendData (segment.Array, segment.Offset, segment.Count);
		}
		return BlobContentId.FromHash (hash.GetHashAndReset ());
	}

	/// <summary>
	/// Adds (or retrieves from cache) an assembly reference.
	/// </summary>
	public AssemblyReferenceHandle AddAssemblyRef (string name, Version version, byte []? publicKeyOrToken = null)
	{
		if (_asmRefCache.TryGetValue (name, out var existing)) {
			return existing;
		}
		var handle = Metadata.AddAssemblyReference (
			Metadata.GetOrAddString (name), version, default,
			publicKeyOrToken != null ? Metadata.GetOrAddBlob (publicKeyOrToken) : default, 0, default);
		_asmRefCache [name] = handle;
		return handle;
	}

	/// <summary>
	/// Finds an existing assembly reference or adds one with version 0.0.0.0.
	/// </summary>
	public AssemblyReferenceHandle FindOrAddAssemblyRef (string assemblyName)
		=> AddAssemblyRef (assemblyName, new Version (0, 0, 0, 0));

	/// <summary>
	/// Adds a member reference using the reusable signature blob builder.
	/// </summary>
	public MemberReferenceHandle AddMemberRef (EntityHandle parent, string name, Action<BlobEncoder> encodeSig)
		=> AddMemberRef (parent, name, GetOrAddSignature (encodeSig));

	public MemberReferenceHandle AddMemberRef (EntityHandle parent, string name, BlobHandle signature)
		=> Metadata.AddMemberReference (parent, Metadata.GetOrAddString (name), signature);

	public BlobHandle GetOrAddSignature (Action<BlobEncoder> encodeSig)
	{
		_sigBlob.Clear ();
		encodeSig (new BlobEncoder (_sigBlob));
		return Metadata.GetOrAddBlob (_sigBlob);
	}

	/// <summary>
	/// Resolves a <see cref="TypeRefData"/> to a TypeReference/TypeSpecification handle, with caching.
	/// </summary>
	public EntityHandle ResolveTypeRef (TypeRefData typeRef)
	{
		var arguments = typeRef.GenericArguments.Count == 0
			? null
			: string.Join (",", typeRef.GenericArguments.Select (GetTypeRefCacheKey));
		var cacheKey = (typeRef.AssemblyName, typeRef.ManagedTypeName, typeRef.EncodeAsValueType, arguments);
		if (_typeRefCache.TryGetValue (cacheKey, out var cached)) {
			return cached;
		}
		var asmRef = FindOrAddAssemblyRef (typeRef.AssemblyName);
		EntityHandle result;
		if (typeRef.GenericArguments.Count > 0) {
			var openType = MakeTypeRefForManagedName (asmRef, typeRef.ManagedTypeName);
			var blob = new BlobBuilder (64);
			WriteGenericInstantiationSignature (blob, openType, typeRef);
			result = Metadata.AddTypeSpecification (Metadata.GetOrAddBlob (blob));
		} else {
			result = MakeTypeRefForManagedName (asmRef, typeRef.ManagedTypeName);
		}
		_typeRefCache [cacheKey] = result;
		return result;
	}

	static string GetTypeRefCacheKey (TypeRefData typeRef)
	{
		var typeKind = typeRef.EncodeAsValueType ? "valuetype" : "class";
		if (typeRef.GenericArguments.Count == 0) {
			return $"{typeKind}:{typeRef.AssemblyName}:{typeRef.ManagedTypeName}";
		}
		return $"{typeKind}:{typeRef.AssemblyName}:{typeRef.ManagedTypeName}<{string.Join (",", typeRef.GenericArguments.Select (GetTypeRefCacheKey))}>";
	}

	void WriteGenericInstantiationSignature (BlobBuilder blob, EntityHandle openType, TypeRefData typeRef)
	{
		blob.WriteByte ((byte) SignatureTypeCode.GenericTypeInstance);
		blob.WriteByte ((byte) (typeRef.EncodeAsValueType ? SignatureTypeKind.ValueType : SignatureTypeKind.Class));
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (openType));
		blob.WriteCompressedInteger (typeRef.GenericArguments.Count);
		foreach (var argument in typeRef.GenericArguments) {
			WriteTypeSignature (blob, argument);
		}
	}

	public void WriteTypeSignature (BlobBuilder blob, TypeRefData typeRef)
	{
		if (typeRef.ManagedTypeName.EndsWith ("[]", StringComparison.Ordinal)) {
			blob.WriteByte ((byte) SignatureTypeCode.SZArray);
			WriteTypeSignature (blob, typeRef with {
				ManagedTypeName = typeRef.ManagedTypeName.Substring (0, typeRef.ManagedTypeName.Length - 2),
			});
			return;
		}

		switch (typeRef.ManagedTypeName) {
		case "System.Boolean": blob.WriteByte ((byte) SignatureTypeCode.Boolean); return;
		case "System.Char":    blob.WriteByte ((byte) SignatureTypeCode.Char);    return;
		case "System.SByte":   blob.WriteByte ((byte) SignatureTypeCode.SByte);   return;
		case "System.Byte":    blob.WriteByte ((byte) SignatureTypeCode.Byte);    return;
		case "System.Int16":   blob.WriteByte ((byte) SignatureTypeCode.Int16);   return;
		case "System.UInt16":  blob.WriteByte ((byte) SignatureTypeCode.UInt16);  return;
		case "System.Int32":   blob.WriteByte ((byte) SignatureTypeCode.Int32);   return;
		case "System.UInt32":  blob.WriteByte ((byte) SignatureTypeCode.UInt32);  return;
		case "System.Int64":   blob.WriteByte ((byte) SignatureTypeCode.Int64);   return;
		case "System.UInt64":  blob.WriteByte ((byte) SignatureTypeCode.UInt64);  return;
		case "System.Single":  blob.WriteByte ((byte) SignatureTypeCode.Single);  return;
		case "System.Double":  blob.WriteByte ((byte) SignatureTypeCode.Double);  return;
		case "System.String":  blob.WriteByte ((byte) SignatureTypeCode.String);  return;
		case "System.Object":  blob.WriteByte ((byte) SignatureTypeCode.Object);  return;
		case "System.IntPtr":  blob.WriteByte ((byte) SignatureTypeCode.IntPtr);  return;
		}

		if (typeRef.GenericArguments.Count > 0) {
			var asmRef = FindOrAddAssemblyRef (typeRef.AssemblyName);
			var openType = MakeTypeRefForManagedName (asmRef, typeRef.ManagedTypeName);
			WriteGenericInstantiationSignature (blob, openType, typeRef);
			return;
		}

		if (typeRef.ManagedTypeName.StartsWith ("!!", StringComparison.Ordinal)) {
			blob.WriteByte ((byte) SignatureTypeCode.GenericMethodParameter);
			blob.WriteCompressedInteger (int.Parse (typeRef.ManagedTypeName.Substring (2), System.Globalization.CultureInfo.InvariantCulture));
			return;
		}
		if (typeRef.ManagedTypeName.StartsWith ("!", StringComparison.Ordinal)) {
			blob.WriteByte ((byte) SignatureTypeCode.GenericTypeParameter);
			blob.WriteCompressedInteger (int.Parse (typeRef.ManagedTypeName.Substring (1), System.Globalization.CultureInfo.InvariantCulture));
			return;
		}

		var typeHandle = ResolveTypeRef (typeRef);
		blob.WriteByte ((byte) (typeRef.EncodeAsValueType ? SignatureTypeKind.ValueType : SignatureTypeKind.Class));
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (typeHandle));
	}

	TypeReferenceHandle MakeTypeRefForManagedName (EntityHandle scope, string managedTypeName)
	{
		int plusIndex = managedTypeName.IndexOf ('+');
		if (plusIndex >= 0) {
			var outerRef = MakeTypeRefForManagedName (scope, managedTypeName.Substring (0, plusIndex));
			return MakeTypeRefForManagedName (outerRef, managedTypeName.Substring (plusIndex + 1));
		}
		int lastDot = managedTypeName.LastIndexOf ('.');
		var ns = lastDot >= 0 ? managedTypeName.Substring (0, lastDot) : "";
		var name = lastDot >= 0 ? managedTypeName.Substring (lastDot + 1) : managedTypeName;
		return Metadata.AddTypeReference (scope, Metadata.GetOrAddString (ns), Metadata.GetOrAddString (name));
	}

	/// <summary>
	/// Emits RVA fields containing the supplied null-terminated UTF-8 strings.
	/// <paramref name="sharedValues"/> are deduplicated, while every occurrence in
	/// <paramref name="uniqueValues"/> receives a separate field.
	/// Fields are grouped by size so each group is emitted contiguously on its sized helper
	/// type before any consuming types are emitted.
	/// </summary>
	public void PrepareUtf8Fields (IEnumerable<string> sharedValues, IEnumerable<string> uniqueValues)
	{
		var sharedValuesBySize = new SortedDictionary<int, SortedSet<string>> ();
		foreach (string value in sharedValues) {
			int size = System.Text.Encoding.UTF8.GetByteCount (value) + 1;
			if (!sharedValuesBySize.TryGetValue (size, out var valuesForSize)) {
				valuesForSize = new SortedSet<string> (StringComparer.Ordinal);
				sharedValuesBySize.Add (size, valuesForSize);
			}
			valuesForSize.Add (value);
		}

		var uniqueValuesBySize = new SortedDictionary<int, SortedDictionary<string, int>> ();
		foreach (string value in uniqueValues) {
			int size = System.Text.Encoding.UTF8.GetByteCount (value) + 1;
			if (!uniqueValuesBySize.TryGetValue (size, out var valuesForSize)) {
				valuesForSize = new SortedDictionary<string, int> (StringComparer.Ordinal);
				uniqueValuesBySize.Add (size, valuesForSize);
			}
			valuesForSize.TryGetValue (value, out int count);
			valuesForSize [value] = count + 1;
		}

		var sizes = new SortedSet<int> (sharedValuesBySize.Keys);
		sizes.UnionWith (uniqueValuesBySize.Keys);
		foreach (int size in sizes) {
			var sizedType = GetOrCreateSizedType (size);
			if (sharedValuesBySize.TryGetValue (size, out var sharedForSize)) {
				foreach (string value in sharedForSize) {
					_sharedUtf8FieldCache.Add (value, AddUtf8Field (value, sizedType));
				}
			}
			if (uniqueValuesBySize.TryGetValue (size, out var uniqueForSize)) {
				foreach (var pair in uniqueForSize) {
					var fields = new Queue<FieldDefinitionHandle> (pair.Value);
					for (int i = 0; i < pair.Value; i++) {
						fields.Enqueue (AddUtf8Field (pair.Key, sizedType));
					}
					_uniqueUtf8FieldCache.Add (pair.Key, fields);
				}
			}
		}
	}

	FieldDefinitionHandle AddUtf8Field (string value, TypeDefinitionHandle sizedType)
	{
		// Encode to null-terminated UTF-8 (all JNI names/signatures are ASCII).
		_sigBlob.Clear ();
		new BlobEncoder (_sigBlob).FieldSignature ().Type (sizedType, true);

		int rva = _mappedFieldData.Count;
		_mappedFieldData.WriteUTF8 (value);
		_mappedFieldData.WriteByte (0);

		var fieldHandle = Metadata.AddFieldDefinition (
			FieldAttributes.Static | FieldAttributes.Assembly | FieldAttributes.HasFieldRVA | FieldAttributes.InitOnly,
			Metadata.GetOrAddString ($"__utf8_{_utf8FieldCounter++}"),
			Metadata.GetOrAddBlob (_sigBlob));

		Metadata.AddFieldRelativeVirtualAddress (fieldHandle, rva);
		return fieldHandle;
	}

	/// <summary>
	/// Returns a previously prepared UTF-8 RVA field.
	/// </summary>
	public FieldDefinitionHandle GetUtf8Field (string value)
	{
		if (_sharedUtf8FieldCache.TryGetValue (value, out var existing)) {
			return existing;
		}

		throw new InvalidOperationException ($"UTF-8 field '{value}' was not prepared before type emission.");
	}

	/// <summary>
	/// Returns and consumes one previously prepared unique UTF-8 RVA field.
	/// </summary>
	public FieldDefinitionHandle GetUniqueUtf8Field (string value)
	{
		if (_uniqueUtf8FieldCache.TryGetValue (value, out var fields) && fields.Count > 0) {
			return fields.Dequeue ();
		}

		throw new InvalidOperationException ($"Unique UTF-8 field '{value}' was not prepared before type emission.");
	}

	void EnsurePrivateImplDetailsType ()
	{
		if (!_privateImplDetailsType.IsNil) {
			return;
		}

		int typeFieldStart = Metadata.GetRowCount (TableIndex.Field) + 1;
		int typeMethodStart = Metadata.GetRowCount (TableIndex.MethodDef) + 1;

		_privateImplDetailsType = Metadata.AddTypeDefinition (
			TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Abstract | TypeAttributes.BeforeFieldInit,
			default,
			Metadata.GetOrAddString ("<PrivateImplementationDetails>"),
			Metadata.AddTypeReference (SystemRuntimeRef,
				Metadata.GetOrAddString ("System"), Metadata.GetOrAddString ("Object")),
			MetadataTokens.FieldDefinitionHandle (typeFieldStart),
			MetadataTokens.MethodDefinitionHandle (typeMethodStart));
	}

	TypeDefinitionHandle GetOrCreateSizedType (int size)
	{
		if (_sizedTypeCache.TryGetValue (size, out var existing)) {
			return existing;
		}

		EnsurePrivateImplDetailsType ();

		int typeFieldStart = Metadata.GetRowCount (TableIndex.Field) + 1;
		int typeMethodStart = Metadata.GetRowCount (TableIndex.MethodDef) + 1;

		var handle = Metadata.AddTypeDefinition (
			TypeAttributes.NestedAssembly | TypeAttributes.ExplicitLayout | TypeAttributes.Sealed | TypeAttributes.AnsiClass,
			default,
			Metadata.GetOrAddString ($"__utf8_{size}"),
			Metadata.AddTypeReference (SystemRuntimeRef,
				Metadata.GetOrAddString ("System"), Metadata.GetOrAddString ("ValueType")),
			MetadataTokens.FieldDefinitionHandle (typeFieldStart),
			MetadataTokens.MethodDefinitionHandle (typeMethodStart));

		Metadata.AddTypeLayout (handle, packingSize: 1, size: (uint) size);
		Metadata.AddNestedType (handle, _privateImplDetailsType);

		_sizedTypeCache [size] = handle;
		return handle;
	}

	/// <summary>
	/// Emits a method body and definition in one call.
	/// </summary>
	public MethodDefinitionHandle EmitBody (string name, MethodAttributes attrs,
		Action<BlobEncoder> encodeSig, Action<TrackedInstructionEncoder> emitIL)
		=> EmitBody (name, attrs, encodeSig, emitIL, encodeLocals: null, useBranches: false);

	public MethodDefinitionHandle EmitBody (string name, MethodAttributes attrs,
		BlobHandle signature, Action<TrackedInstructionEncoder> emitIL)
		=> EmitBody (name, attrs, signature, emitIL, encodeLocals: null, useBranches: false);

	public MethodDefinitionHandle EmitBody (string name, MethodAttributes attrs,
		BlobHandle signature, Action<TrackedInstructionEncoder> emitIL,
		Action<BlobBuilder>? encodeLocals)
		=> EmitBody (name, attrs, signature, emitIL, encodeLocals, useBranches: false);

	/// <summary>
	/// Emits a method body and definition with optional local variable declarations.
	/// </summary>
	/// <param name="encodeLocals">
	/// If non-null, writes the local variable signature blob. The callback receives a fresh
	/// <see cref="BlobBuilder"/> and must write the full <c>LOCAL_SIG</c> blob (header 0x07,
	/// compressed count, then each variable type).
	/// </param>
	/// <param name="useBranches">
	/// If true, creates a <see cref="ControlFlowBuilder"/> so the emitted IL can use
	/// <see cref="InstructionEncoder.DefineLabel"/>, <see cref="InstructionEncoder.Branch"/>,
	/// and <see cref="InstructionEncoder.MarkLabel"/>.
	/// </param>
	public MethodDefinitionHandle EmitBody (string name, MethodAttributes attrs,
		Action<BlobEncoder> encodeSig, Action<TrackedInstructionEncoder> emitIL,
		Action<BlobBuilder>? encodeLocals)
		=> EmitBody (name, attrs, encodeSig, emitIL, encodeLocals, useBranches: false);

	public MethodDefinitionHandle EmitBody (string name, MethodAttributes attrs,
		Action<BlobEncoder> encodeSig, Action<TrackedInstructionEncoder> emitIL,
		Action<BlobBuilder>? encodeLocals, bool useBranches)
	{
		// Capture the sig blob handle before emitIL, because emitIL callbacks
		// may call AddMemberRef which clears and repopulates _sigBlob.
		return EmitBody (name, attrs, GetOrAddSignature (encodeSig), emitIL, encodeLocals, useBranches);
	}

	MethodDefinitionHandle EmitBody (string name, MethodAttributes attrs,
		BlobHandle signature, Action<TrackedInstructionEncoder> emitIL,
		Action<BlobBuilder>? encodeLocals, bool useBranches)
	{
		StandaloneSignatureHandle localSigHandle = default;
		if (encodeLocals != null) {
			var localSigBlob = new BlobBuilder (32);
			encodeLocals (localSigBlob);
			localSigHandle = Metadata.AddStandaloneSignature (Metadata.GetOrAddBlob (localSigBlob));
		}

		_codeBlob.Clear ();
		ControlFlowBuilder? cfb = useBranches ? new ControlFlowBuilder () : null;
		var encoder = new TrackedInstructionEncoder (new InstructionEncoder (_codeBlob, cfb));
		emitIL (encoder);

		while (ILBuilder.Count % 4 != 0) {
			ILBuilder.WriteByte (0);
		}
		var bodyEncoder = new MethodBodyStreamEncoder (ILBuilder);
		int bodyOffset = bodyEncoder.AddMethodBody (encoder.Encoder, encoder.MaxStackWithPadding, localSigHandle,
			localSigHandle.IsNil ? default : MethodBodyAttributes.InitLocals,
			encoder.HasDynamicStackAllocation);

		return Metadata.AddMethodDefinition (
			attrs, MethodImplAttributes.IL,
			Metadata.GetOrAddString (name),
			signature,
			bodyOffset, MetadataTokens.ParameterHandle (Metadata.GetRowCount (TableIndex.Param) + 1));
	}

	/// <summary>
	/// Emits a method body with full support for exception regions (try/catch/finally).
	/// The callback receives both the <see cref="InstructionEncoder"/> and the
	/// <see cref="ControlFlowBuilder"/> so it can emit IL and register exception regions
	/// (e.g. via <c>cfb.AddCatchRegion</c> / <c>cfb.AddFinallyRegion</c>) in one pass.
	/// A <see cref="ControlFlowBuilder"/> is always created for this overload.
	/// </summary>
	public MethodDefinitionHandle EmitBody (string name, MethodAttributes attrs,
		Action<BlobEncoder> encodeSig,
		Action<TrackedInstructionEncoder, ControlFlowBuilder> emitIL,
		Action<BlobBuilder>? encodeLocals)
	{
		_sigBlob.Clear ();
		encodeSig (new BlobEncoder (_sigBlob));
		// Capture the sig blob handle before emitIL, because emitIL callbacks
		// may call AddMemberRef which clears and repopulates _sigBlob.
		var sigBlobHandle = Metadata.GetOrAddBlob (_sigBlob);
		return EmitBody (name, attrs, sigBlobHandle, emitIL, encodeLocals);
	}

	public MethodDefinitionHandle EmitBody (string name, MethodAttributes attrs,
		BlobHandle signature, Action<TrackedInstructionEncoder, ControlFlowBuilder> emitIL,
		Action<BlobBuilder>? encodeLocals)
	{
		StandaloneSignatureHandle localSigHandle = default;
		if (encodeLocals != null) {
			var localSigBlob = new BlobBuilder (32);
			encodeLocals (localSigBlob);
			localSigHandle = Metadata.AddStandaloneSignature (Metadata.GetOrAddBlob (localSigBlob));
		}

		_codeBlob.Clear ();
		var cfb = new ControlFlowBuilder ();
		var encoder = new TrackedInstructionEncoder (new InstructionEncoder (_codeBlob, cfb));
		emitIL (encoder, cfb);

		while (ILBuilder.Count % 4 != 0) {
			ILBuilder.WriteByte (0);
		}
		var bodyEncoder = new MethodBodyStreamEncoder (ILBuilder);
		int bodyOffset = bodyEncoder.AddMethodBody (encoder.Encoder, encoder.MaxStackWithPadding, localSigHandle,
			localSigHandle.IsNil ? default : MethodBodyAttributes.InitLocals,
			encoder.HasDynamicStackAllocation);

		return Metadata.AddMethodDefinition (
			attrs, MethodImplAttributes.IL,
			Metadata.GetOrAddString (name),
			signature,
			bodyOffset, MetadataTokens.ParameterHandle (Metadata.GetRowCount (TableIndex.Param) + 1));
	}

	/// <summary>
	/// Builds a <c>TypeSpec</c> for a closed generic type with a single type argument.
	/// For example, <c>MakeGenericTypeSpec(openAttrRef, javaLangObjectRef)</c> produces
	/// <c>TypeMapAttribute&lt;Java.Lang.Object&gt;</c>.
	/// </summary>
	public TypeSpecificationHandle MakeGenericTypeSpec (EntityHandle openType, EntityHandle typeArg)
	{
		_sigBlob.Clear ();
		_sigBlob.WriteByte ((byte) SignatureTypeCode.GenericTypeInstance);
		_sigBlob.WriteByte ((byte) SignatureTypeKind.Class);
		_sigBlob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (openType));
		_sigBlob.WriteCompressedInteger (1); // generic arity = 1
		_sigBlob.WriteByte ((byte) SignatureTypeKind.Class);
		_sigBlob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (typeArg));
		return Metadata.AddTypeSpecification (Metadata.GetOrAddBlob (_sigBlob));
	}

	/// <summary>
	/// Writes a custom attribute blob. Calls <paramref name="writePayload"/> to fill in the
	/// payload between the prolog and NumNamed footer.
	/// </summary>
	public BlobHandle BuildAttributeBlob (Action<BlobBuilder> writePayload)
	{
		_attrBlob.Clear ();
		_attrBlob.WriteUInt16 (0x0001); // Prolog
		writePayload (_attrBlob);
		_attrBlob.WriteUInt16 (0x0000); // NumNamed
		return Metadata.GetOrAddBlob (_attrBlob);
	}

	public void AddDebuggerDisableUserUnhandledExceptionsAttribute (MethodDefinitionHandle method)
	{
		if (_debuggerDisableUserUnhandledExceptionsCtorRef.IsNil) {
			var attributeType = Metadata.AddTypeReference (SystemRuntimeRef,
				Metadata.GetOrAddString ("System.Diagnostics"),
				Metadata.GetOrAddString ("DebuggerDisableUserUnhandledExceptionsAttribute"));
			_debuggerDisableUserUnhandledExceptionsCtorRef = AddMemberRef (attributeType, ".ctor",
				sig => sig.MethodSignature (isInstanceMethod: true).Parameters (0, rt => rt.Void (), p => { }));
			_debuggerDisableUserUnhandledExceptionsBlob = BuildAttributeBlob (b => { });
		}

		// The boundary's catch delegates the user-unhandled decision to runtime policy.
		Metadata.AddCustomAttribute (method, _debuggerDisableUserUnhandledExceptionsCtorRef,
			_debuggerDisableUserUnhandledExceptionsBlob);
	}

	public BlobHandle BuildAttributeBlob (string first, string second)
	{
		_attrBlob.Clear ();
		_attrBlob.WriteUInt16 (0x0001);
		_attrBlob.WriteSerializedString (first);
		_attrBlob.WriteSerializedString (second);
		_attrBlob.WriteUInt16 (0x0000);
		return Metadata.GetOrAddBlob (_attrBlob);
	}

	public BlobHandle BuildAttributeBlob (string first, string second, string third)
	{
		_attrBlob.Clear ();
		_attrBlob.WriteUInt16 (0x0001);
		_attrBlob.WriteSerializedString (first);
		_attrBlob.WriteSerializedString (second);
		_attrBlob.WriteSerializedString (third);
		_attrBlob.WriteUInt16 (0x0000);
		return Metadata.GetOrAddBlob (_attrBlob);
	}

	/// <summary>
	/// Emits the <c>IgnoresAccessChecksToAttribute</c> type and applies
	/// <c>[assembly: IgnoresAccessChecksTo("...")]</c> for each assembly name.
	/// </summary>
	public void EmitIgnoresAccessChecksToAttribute (List<string> assemblyNames)
	{
		var attributeTypeRef = Metadata.AddTypeReference (SystemRuntimeRef,
			Metadata.GetOrAddString ("System"), Metadata.GetOrAddString ("Attribute"));

		int typeFieldStart = Metadata.GetRowCount (TableIndex.Field) + 1;
		int typeMethodStart = Metadata.GetRowCount (TableIndex.MethodDef) + 1;

		var baseAttrCtorRef = AddMemberRef (attributeTypeRef, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (0, rt => rt.Void (), p => { }));

		var ctorDef = EmitBody (".ctor",
			MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (1,
				rt => rt.Void (),
				p => p.AddParameter ().Type ().String ()),
			encoder => {
				encoder.LoadArgument (0);
				encoder.Call (baseAttrCtorRef, parameterCount: 0, isInstance: true);
				encoder.Return ();
			});

		Metadata.AddTypeDefinition (
			TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
			Metadata.GetOrAddString ("System.Runtime.CompilerServices"),
			Metadata.GetOrAddString ("IgnoresAccessChecksToAttribute"),
			attributeTypeRef,
			MetadataTokens.FieldDefinitionHandle (typeFieldStart),
			MetadataTokens.MethodDefinitionHandle (typeMethodStart));

		foreach (var asmName in assemblyNames) {
			var blob = BuildAttributeBlob (b => b.WriteSerializedString (asmName));
			Metadata.AddCustomAttribute (EntityHandle.AssemblyDefinition, ctorDef, blob);
		}
	}

	public sealed class TrackedInstructionEncoder
	{
		int currentStack;
		int maxStack;

		public InstructionEncoder Encoder { get; }
		public bool HasDynamicStackAllocation { get; private set; }

		public int MaxStackWithPadding {
			get {
				long padded = (long) maxStack + MaxStackSafetyPadding;
				padded = Math.Max (MinimumMaxStack, padded);
				return padded > ushort.MaxValue ? ushort.MaxValue : (int) padded;
			}
		}

		public TrackedInstructionEncoder (InstructionEncoder encoder)
		{
			Encoder = encoder;
		}

		public LabelHandle DefineLabel () => Encoder.DefineLabel ();

		public void MarkLabel (LabelHandle label, int stackDepth = -1)
		{
			Encoder.MarkLabel (label);
			if (stackDepth >= 0) {
				SetStack (stackDepth);
			}
		}

		public void Branch (ILOpCode code, LabelHandle label)
		{
			switch (code) {
			case ILOpCode.Brfalse:
			case ILOpCode.Brfalse_s:
			case ILOpCode.Brtrue:
			case ILOpCode.Brtrue_s:
				Encoder.Branch (code, label);
				Pop (1);
				break;
			case ILOpCode.Leave:
			case ILOpCode.Leave_s:
				Encoder.Branch (code, label);
				SetStack (0);
				break;
			case ILOpCode.Br:
			case ILOpCode.Br_s:
				throw new NotSupportedException ($"Branch opcode '{code}' preserves the evaluation stack and is not supported by the maxstack tracker.");
			default:
				throw new NotSupportedException ($"Branch opcode '{code}' is not supported by the maxstack tracker.");
			}
		}

		public void BranchPreservingStack (ILOpCode code, LabelHandle label)
		{
			switch (code) {
			case ILOpCode.Br:
			case ILOpCode.Br_s:
				// Unconditional branches preserve the current stack; Branch() rejects
				// them because most callers need stack-depth tracking to change.
				Encoder.Branch (code, label);
				break;
			default:
				throw new NotSupportedException ($"Branch opcode '{code}' does not preserve the evaluation stack.");
			}
		}

		public void LoadArgument (int argumentIndex)
		{
			Encoder.LoadArgument (argumentIndex);
			Push (1);
		}

		public void LoadLocal (int slotIndex)
		{
			Encoder.LoadLocal (slotIndex);
			Push (1);
		}

		public void LoadLocalAddress (int slotIndex)
		{
			Encoder.LoadLocalAddress (slotIndex);
			Push (1);
		}

		public void StoreLocal (int slotIndex)
		{
			Encoder.StoreLocal (slotIndex);
			Pop (1);
		}

		public void LoadConstantI4 (int value)
		{
			Encoder.LoadConstantI4 (value);
			Push (1);
		}

		public void LoadString (UserStringHandle handle)
		{
			Encoder.LoadString (handle);
			Push (1);
		}

		public void LoadToken (EntityHandle handle)
		{
			Encoder.OpCode (ILOpCode.Ldtoken);
			Encoder.Token (handle);
			Push (1);
		}

		public void LoadStaticFieldAddress (FieldDefinitionHandle handle)
		{
			Encoder.OpCode (ILOpCode.Ldsflda);
			Encoder.Token (handle);
			Push (1);
		}

		public void LoadFunction (MethodDefinitionHandle handle) => LoadFunction ((EntityHandle) handle);

		/// <summary>
		/// <c>ldftn</c> against an arbitrary method token. The <see cref="EntityHandle" /> overload
		/// exists so RegisterNatives can take the address of an external
		/// <c>[UnmanagedCallersOnly]</c> callback through a MemberRef.
		/// </summary>
		public void LoadFunction (EntityHandle handle)
		{
			Encoder.OpCode (ILOpCode.Ldftn);
			Encoder.Token (handle);
			Push (1);
		}

		public void SizeOf (EntityHandle type)
		{
			Encoder.OpCode (ILOpCode.Sizeof);
			Encoder.Token (type);
			Push (1);
		}

		public void CastClass (EntityHandle type)
		{
			Encoder.OpCode (ILOpCode.Castclass);
			Encoder.Token (type);
		}

		public void NewArray (EntityHandle type)
		{
			Encoder.OpCode (ILOpCode.Newarr);
			Encoder.Token (type);
			Pop (1);
			Push (1);
		}

		public void StoreObject (EntityHandle type)
		{
			Encoder.OpCode (ILOpCode.Stobj);
			Encoder.Token (type);
			Pop (2);
		}

		public void Call (EntityHandle method, int parameterCount, bool returnsValue = false, bool isInstance = false)
		{
			Encoder.OpCode (ILOpCode.Call);
			Encoder.Token (method);
			ApplyCallStackDelta (parameterCount, returnsValue, isInstance);
		}

		public void Callvirt (EntityHandle method, int parameterCount, bool returnsValue = false)
		{
			Encoder.OpCode (ILOpCode.Callvirt);
			Encoder.Token (method);
			ApplyCallStackDelta (parameterCount, returnsValue, isInstance: true);
		}

		public void NewObject (EntityHandle constructor, int parameterCount)
		{
			Encoder.OpCode (ILOpCode.Newobj);
			Encoder.Token (constructor);
			Pop (parameterCount);
			Push (1);
		}

		public void Return (bool returnsValue = false)
		{
			Encoder.OpCode (ILOpCode.Ret);
			if (returnsValue) {
				Pop (1);
			}
			SetStack (0);
		}

		public void Throw ()
		{
			Encoder.OpCode (ILOpCode.Throw);
			Pop (1);
			SetStack (0);
		}

		public void PopValue ()
		{
			Encoder.OpCode (ILOpCode.Pop);
			Pop (1);
		}

		public void OpCode (ILOpCode code)
		{
			Encoder.OpCode (code);
			switch (code) {
			case ILOpCode.Add:
			case ILOpCode.Cgt_un:
			case ILOpCode.Mul:
				Pop (1);
				break;
			case ILOpCode.Conv_u1:
				break;
			case ILOpCode.Dup:
				Push (1);
				break;
			case ILOpCode.Endfinally:
				SetStack (0);
				break;
			case ILOpCode.Ldarg_0:
			case ILOpCode.Ldarg_1:
			case ILOpCode.Ldarg_2:
			case ILOpCode.Ldloc_0:
			case ILOpCode.Ldloc_1:
			case ILOpCode.Ldnull:
				Push (1);
				break;
			case ILOpCode.Localloc:
				HasDynamicStackAllocation = true;
				Pop (1);
				Push (1);
				break;
			case ILOpCode.Pop:
			case ILOpCode.Stloc_0:
			case ILOpCode.Stloc_1:
				Pop (1);
				break;
			case ILOpCode.Stelem_ref:
				Pop (3);
				break;
			default:
				throw new NotSupportedException ($"Opcode '{code}' is not supported by the maxstack tracker. Use an explicit tracked helper.");
			}
		}

		void ApplyCallStackDelta (int parameterCount, bool returnsValue, bool isInstance)
		{
			Pop (parameterCount + (isInstance ? 1 : 0));
			if (returnsValue) {
				Push (1);
			}
		}

		void Push (int count)
		{
			if (count <= 0) {
				return;
			}
			SetStack (currentStack + count);
		}

		void Pop (int count)
		{
			if (count <= 0) {
				return;
			}
			if (currentStack < count) {
				throw new InvalidOperationException ($"IL evaluation stack underflow while computing maxstack. Current depth is {currentStack}, pop count is {count}.");
			}
			SetStack (currentStack - count);
		}

		void SetStack (int depth)
		{
			currentStack = depth;
			if (currentStack > maxStack) {
				maxStack = currentStack;
			}
		}
	}
}
