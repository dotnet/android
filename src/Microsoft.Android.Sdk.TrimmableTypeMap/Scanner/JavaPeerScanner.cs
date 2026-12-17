using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Scans assemblies for Java peer types using System.Reflection.Metadata.
/// Two-phase architecture:
///   Phase 1: Build per-assembly indices (fast, O(1) lookups)
///   Phase 2: Analyze types using cached indices
/// </summary>
public sealed partial class JavaPeerScanner : IDisposable
{
	enum HashedPackageNamingPolicy {
		Crc64,
		LowercaseCrc64,
	}

	readonly record struct ResolvabilityResult (bool IsResolvable, string? UnresolvedTypeName, string? UnresolvedAssemblyName);
	readonly record struct PublicConstructorInfo (ImmutableArray<TypeRefData> ParameterTypes, string JniParameterSignature);
	readonly record struct ImplementedInterfaceInfo (TypeRefData Type, string JavaName);

	sealed class AssemblySlot (AssemblyInput input, AssemblyScanFacts facts, AssemblyIdentity? identity, AssemblyScanEntry? entry)
	{
		public AssemblyInput Input { get; } = input;
		public AssemblyScanFacts Facts { get; } = facts;
		public AssemblyIdentity? Identity { get; } = identity;
		public AssemblyScanEntry? Entry { get; } = entry;
		public AssemblyIndex? Index { get; set; }
		public AssemblyManifestInfo? ManifestInfo { get; set; }
		public IReadOnlyList<string>? ApplicationTypeReferences { get; set; }
	}

	/// <summary>
	/// Pops a dependency owner pushed by <see cref="EnterDependencyOwner"/>. A default value is a no-op.
	/// </summary>
	internal readonly struct DependencyOwnerScope (List<string>? owners) : IDisposable
	{
		public void Dispose () => owners?.RemoveAt (owners.Count - 1);
	}

	// Selected assemblies keyed by assembly name, in scan order. Indexes may be created lazily.
	readonly Dictionary<string, AssemblySlot> assemblySlots = new (StringComparer.Ordinal);
	readonly Dictionary<string, AssemblySlot?> assemblyLookupCache = new (StringComparer.Ordinal);
	readonly List<AssemblyIndex> createdIndexes = new ();
	// Dependency recording, enabled only while scanning with a JavaPeerScanCache.
	List<string>? dependencyOwners;
	Dictionary<string, HashSet<string>>? dependencyEdges;
	Dictionary<string, string?>? typeQueryResults;
	readonly Dictionary<(string typeName, string assemblyName), ActivationCtorInfo> activationCtorCache = new ();
	readonly Dictionary<string, ResolvabilityResult? []> resolvabilityCache = new (StringComparer.Ordinal);
	readonly HashSet<(string AssemblyName, int TypeRow)> resolvabilityVisited = new ();
	readonly Dictionary<int, IReadOnlyList<ExportParameterKindInfo>> defaultExportKinds = new ();
	ITrimmableTypeMapLogger? logger;
	readonly HashedPackageNamingPolicy packageNamingPolicy;
	readonly HashSet<string> frameworkAssemblyNames;
	readonly bool errorOnCustomJavaObject;
	readonly bool collectMarshalMethodsForNonAcw;
	readonly JavaAnnotationParser annotationParser;

	public JavaPeerScanner (string? packageNamingPolicy = null, ITrimmableTypeMapLogger? logger = null, HashSet<string>? frameworkAssemblyNames = null, bool errorOnCustomJavaObject = true)
		: this (packageNamingPolicy, logger, frameworkAssemblyNames, errorOnCustomJavaObject, collectMarshalMethodsForNonAcw: true)
	{
	}

	internal JavaPeerScanner (string? packageNamingPolicy, ITrimmableTypeMapLogger? logger, HashSet<string>? frameworkAssemblyNames,
		bool errorOnCustomJavaObject, bool collectMarshalMethodsForNonAcw)
	{
		this.packageNamingPolicy = ParsePackageNamingPolicy (packageNamingPolicy);
		this.logger = logger;
		this.frameworkAssemblyNames = frameworkAssemblyNames ?? new HashSet<string> (StringComparer.OrdinalIgnoreCase);
		this.errorOnCustomJavaObject = errorOnCustomJavaObject;
		this.collectMarshalMethodsForNonAcw = collectMarshalMethodsForNonAcw;
		annotationParser = new JavaAnnotationParser (this, ResolveTypeOfArgumentToJniName);
	}

	/// <summary>
	/// Resolves a type name + assembly name to a TypeDefinitionHandle + AssemblyIndex.
	/// Checks the specified assembly (by name) in the assembly cache.
	/// </summary>
	bool TryResolveType (string typeName, string assemblyName, out TypeDefinitionHandle handle, [NotNullWhen (true)] out AssemblyIndex? resolvedIndex)
	{
		HashSet<string>? visitedAssemblies = null;
		while (TryGetAssemblyIndex (assemblyName, out resolvedIndex)) {
			if (resolvedIndex.TypesByFullName.TryGetValue (typeName, out handle)) {
				return true;
			}
			if (!resolvedIndex.ForwardedTypeAssemblies.TryGetValue (typeName, out var forwardedAssemblyName) || forwardedAssemblyName is null) {
				break;
			}
			visitedAssemblies ??= new HashSet<string> (StringComparer.Ordinal) { assemblyName };
			if (!visitedAssemblies.Add (forwardedAssemblyName)) {
				break;
			}
			assemblyName = forwardedAssemblyName;
		}
		handle = default;
		resolvedIndex = null;
		return false;
	}

	bool TryGetAssemblyIndex (string assemblyName, [NotNullWhen (true)] out AssemblyIndex? index)
	{
		RecordDependency (assemblyName);
		if (!assemblyLookupCache.TryGetValue (assemblyName, out var slot)) {
			slot = FindAssemblySlot (assemblyName);
			assemblyLookupCache.Add (assemblyName, slot);
		}
		index = slot is null ? null : GetIndex (slot);
		return index is not null;
	}

	/// <summary>
	/// Resolves an assembly name to a selected assembly by its scan name, then by its metadata
	/// assembly name. Does not record a dependency.
	/// </summary>
	AssemblySlot? FindAssemblySlot (string assemblyName)
	{
		if (assemblySlots.TryGetValue (assemblyName, out var slot)) {
			return slot;
		}
		foreach (var candidate in assemblySlots.Values) {
			if (string.Equals (candidate.Facts.MetadataAssemblyName, assemblyName, StringComparison.Ordinal)) {
				return candidate;
			}
		}
		return null;
	}

	/// <summary>
	/// Looks up a selected assembly by its scan name only, recording the dependency.
	/// </summary>
	internal bool TryGetIndexByName (string assemblyName, [NotNullWhen (true)] out AssemblyIndex? index)
	{
		RecordDependency (assemblyName);
		if (assemblySlots.TryGetValue (assemblyName, out var slot)) {
			index = GetIndex (slot);
			return true;
		}
		index = null;
		return false;
	}

	/// <summary>
	/// Enumerates every selected assembly in scan order for a universe-wide lookup of a type name.
	/// Callers bracket the lookup with <see cref="BeginTypeQuery"/> and <see cref="CompleteTypeQuery"/>.
	/// </summary>
	IEnumerable<AssemblyIndex> GetAllIndexes ()
	{
		foreach (var slot in assemblySlots.Values) {
			yield return GetIndex (slot);
		}
	}

	/// <summary>
	/// Records that the current computation depends on which assembly first defines
	/// <paramref name="typeName"/> (optionally restricted by the query kind in <paramref name="prefix"/>).
	/// Returns the query key, or null when no cache is recording dependencies.
	/// </summary>
	string? BeginTypeQuery (string prefix, ReadOnlySpan<char> typeName)
	{
		if (typeQueryResults is null) {
			return null;
		}
		var key = string.Concat (prefix.AsSpan (), typeName);
		RecordDependency (key);
		return key;
	}

	void CompleteTypeQuery (string? key, AssemblyIndex? match)
	{
		if (key is null || typeQueryResults is null) {
			return;
		}
		if (match is not null) {
			RecordDependency (match.AssemblyName);
		}
		typeQueryResults [key] = match?.AssemblyName;
	}

	AssemblyIndex GetIndex (AssemblySlot slot) => slot.Index ??= CreateIndex (slot.Input);

	AssemblyIndex CreateIndex (AssemblyInput assembly)
	{
		var index = AssemblyIndex.Create (assembly.Reader, assembly.Name, assembly.Path);
		createdIndexes.Add (index);
		return index;
	}

	/// <summary>
	/// Records that the computation currently being attributed to the innermost dependency owner
	/// consulted <paramref name="assemblyName"/>, whether or not that name resolves.
	/// </summary>
	internal void RecordDependency (string assemblyName)
	{
		if (dependencyOwners is not { Count: > 0 } owners || dependencyEdges is null) {
			return;
		}
		var owner = owners [owners.Count - 1];
		if (string.Equals (owner, assemblyName, StringComparison.Ordinal)) {
			return;
		}
		if (!dependencyEdges.TryGetValue (owner, out var edges)) {
			edges = new HashSet<string> (StringComparer.Ordinal);
			dependencyEdges.Add (owner, edges);
		}
		edges.Add (assemblyName);
	}

	/// <summary>
	/// Attributes a memoized computation about a type in <paramref name="owner"/> to that assembly,
	/// so a later memo hit from another assembly's scan can depend on the owner's recorded
	/// dependencies instead of on the scan that happened to compute it first.
	/// </summary>
	internal DependencyOwnerScope EnterDependencyOwner (string owner)
	{
		if (dependencyOwners is null) {
			return default;
		}
		RecordDependency (owner);
		dependencyOwners.Add (owner);
		return new DependencyOwnerScope (dependencyOwners);
	}

	/// <summary>
	/// Resolves the type that declares the native <c>n_*</c> callback. When the [Register] connector
	/// names a declaring type (e.g. an <c>*Invoker</c> in another assembly) that type is used;
	/// otherwise the callback lives on the scanned method's own declaring type.
	/// </summary>
	TypeRefData GetNativeCallbackDeclaringType (TypeRefData declaringType, string? connector)
	{
		ParseConnectorDeclaringType (connector, out var typeName, out var assemblyName);
		if (typeName.IsNullOrEmpty () ||
		    (typeName == declaringType.ManagedTypeName &&
		     (assemblyName.IsNullOrEmpty () || assemblyName == declaringType.AssemblyName))) {
			return declaringType;
		}

		if (assemblyName.IsNullOrEmpty ()) {
			// Prefer the registration's assembly for type-only connectors before searching others.
			assemblyName = declaringType.AssemblyName;
			if (TryResolveType (typeName, assemblyName, out _, out _)) {
				return new TypeRefData { ManagedTypeName = typeName, AssemblyName = assemblyName };
			}
			var query = BeginTypeQuery (JavaPeerScanCache.TypeQueryPrefix, typeName.AsSpan ());
			AssemblyIndex? match = null;
			foreach (var candidate in GetAllIndexes ()) {
				if (candidate.TypesByFullName.ContainsKey (typeName)) {
					match = candidate;
					assemblyName = candidate.AssemblyName;
					break;
				}
			}
			CompleteTypeQuery (query, match);
		}

		return new TypeRefData { ManagedTypeName = typeName, AssemblyName = assemblyName };
	}

	bool MustResolveNativeCallback (TypeRefData callbackType, string registrationAssemblyName)
	{
		if (TryResolveType (callbackType.ManagedTypeName, callbackType.AssemblyName, out _, out var index) ||
		    TryGetAssemblyIndex (callbackType.AssemblyName, out index)) {
			return index.UsesUnmanagedCallersOnlyCallbacks;
		}
		return TryGetAssemblyIndex (registrationAssemblyName, out index) && index.UsesUnmanagedCallersOnlyCallbacks;
	}

	/// <summary>
	/// Reads the real native <c>n_*</c> callback method's metadata signature so the emitter can
	/// mirror it exactly. The <c>n_*</c> signature is
	/// <c>(IntPtr jnienv, IntPtr native__this, &lt;native params...&gt;)</c>; the leading IntPtr pair
	/// is dropped and the remaining parameter type names (plus the return type name) are returned.
	/// Distinguishing e.g. <c>System.Boolean</c> from <c>System.SByte</c> here is what lets the
	/// callback MemberRef bind against bindings compiled by either the pre- or post-#1296 generator.
	/// </summary>
	static bool TryReadNativeCallbackSignature (AssemblyIndex callbackIndex, TypeDefinitionHandle callbackTypeHandle,
		string nativeCallbackName, int jniParameterCount,
		[NotNullWhen (true)] out IReadOnlyList<string>? parameterTypeNames, [NotNullWhen (true)] out string? returnTypeName,
		out bool isUnmanagedCallersOnly)
	{
		parameterTypeNames = null;
		returnTypeName = null;
		isUnmanagedCallersOnly = false;

		var reader = callbackIndex.Reader;
		var typeDef = reader.GetTypeDefinition (callbackTypeHandle);
		foreach (var methodHandle in typeDef.GetMethods ()) {
			var methodDef = reader.GetMethodDefinition (methodHandle);
			if ((methodDef.Attributes & MethodAttributes.Static) == 0) {
				continue;
			}
			if (!reader.StringComparer.Equals (methodDef.Name, nativeCallbackName)) {
				continue;
			}

			var signature = methodDef.DecodeSignature (SignatureTypeProvider.Instance, genericContext: null);
			// n_* callbacks take (IntPtr jnienv, IntPtr native__this) before the native parameters.
			// Verify both the arity and that leading pair so a same-named static method with a
			// coincidentally-matching arity can never feed the wrong native param types into the ref.
			if (signature.ParameterTypes.Length != jniParameterCount + 2) {
				continue;
			}
			if (signature.ParameterTypes [0] != "System.IntPtr" || signature.ParameterTypes [1] != "System.IntPtr") {
				continue;
			}

			var names = new string [jniParameterCount];
			for (int i = 0; i < jniParameterCount; i++) {
				names [i] = signature.ParameterTypes [i + 2];
			}
			parameterTypeNames = names;
			returnTypeName = signature.ReturnType;
			isUnmanagedCallersOnly = callbackIndex.UsesUnmanagedCallersOnlyCallbacks &&
				HasUnmanagedCallersOnlyAttribute (methodDef, reader);
			return true;
		}

		return false;
	}

	/// <summary>
	/// True when a generated <c>n_*</c> callback carries
	/// <c>[System.Runtime.InteropServices.UnmanagedCallersOnly]</c>, meaning it can only be reached
	/// through JNI: it has no <c>Get*Handler ()</c> connector, and managed code — including a
	/// generated forwarding wrapper — must never call it.
	/// </summary>
	static bool HasUnmanagedCallersOnlyAttribute (MethodDefinition methodDef, MetadataReader reader)
	{
		foreach (var caHandle in methodDef.GetCustomAttributes ()) {
			var ca = reader.GetCustomAttribute (caHandle);
			if (AssemblyIndex.IsCustomAttributeMatch (ca, reader, "System.Runtime.InteropServices", "UnmanagedCallersOnlyAttribute")) {
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// Captures the real n_* callback signature on the resolved callback owner. A missing callback in
	/// the versioned format cannot safely be assumed to be a managed-callable legacy callback.
	/// </summary>
	(IReadOnlyList<string>? ParameterTypeNames, string? ReturnTypeName, bool IsUnmanagedCallersOnly) CaptureNativeCallbackSignature (
		TypeRefData declaringType, string nativeCallbackName, string jniSignature, bool mustResolve)
	{
		if (TryResolveType (declaringType.ManagedTypeName, declaringType.AssemblyName, out var handle, out var index)) {
			int jniParameterCount = JniSignatureHelper.ParseParameterTypes (jniSignature).Count;
			if (TryReadNativeCallbackSignature (index, handle, nativeCallbackName, jniParameterCount, out var parameterTypeNames, out var returnTypeName, out var isUnmanagedCallersOnly)) {
				return (parameterTypeNames, returnTypeName, isUnmanagedCallersOnly);
			}
		}
		if (mustResolve) {
			throw new InvalidOperationException (
				$"Cannot resolve binding callback '{declaringType.ManagedTypeName}.{nativeCallbackName}' with JNI signature '{jniSignature}' in assembly '{declaringType.AssemblyName}'. " +
				"The UnmanagedCallersOnly callback format requires the callback's metadata; provide the binding implementation assembly rather than a reference assembly.");
		}
		return (null, null, false);
	}

	/// <summary>
	/// True when at least one scanned assembly declares the
	/// <c>[UnmanagedCallersOnly]</c> callback format.  When no assembly does — the overwhelmingly
	/// common case — the scanner skips the extra callback resolution entirely.
	/// </summary>
	bool AnyUnmanagedCallersOnlyAssembly { get; set; }

	/// <summary>
	/// Looks up the [Register] JNI name for a type identified by name + assembly.
	/// </summary>
	string? ResolveRegisterJniName (string typeName, string assemblyName)
	{
		if (TryResolveType (typeName, assemblyName, out var handle, out var resolvedIndex) &&
		    resolvedIndex.RegisterInfoByType.TryGetValue (handle, out var regInfo)) {
			return regInfo.JniName;
		}
		return null;
	}

	/// <summary>
	/// Phase 1: Build indices for all assemblies.
	/// Phase 2: Scan all types and produce JavaPeerInfo records.
	/// </summary>
	public List<JavaPeerInfo> Scan (IReadOnlyList<(string Name, PEReader Reader)> assemblies)
		=> Scan (assemblies.Select (a => new AssemblyInput (a.Name, "", a.Reader)));

	public List<JavaPeerInfo> Scan (IEnumerable<AssemblyInput> assemblies) => Scan (assemblies, cache: null);

	/// <summary>
	/// Scans <paramref name="assemblies"/>, reusing per-assembly results from <paramref name="cache"/>
	/// when they are still valid and updating it afterwards. If the cache is in use by another
	/// scan, this scan neither reads nor updates it.
	/// </summary>
	internal List<JavaPeerInfo> Scan (IEnumerable<AssemblyInput> assemblies, JavaPeerScanCache? cache)
	{
		if (cache is not null && !cache.TryAcquire ()) {
			cache = null;
		}
		try {
			return ScanCore (assemblies, cache);
		} finally {
			cache?.Release ();
		}
	}

	List<JavaPeerInfo> ScanCore (IEnumerable<AssemblyInput> assemblies, JavaPeerScanCache? cache)
	{
		assemblyLookupCache.Clear ();
		constructorSuperArgCache.Clear ();
		int indexedBefore = createdIndexes.Count;
		var inputSlots = new List<AssemblySlot> ();
		foreach (var assembly in assemblies) {
			AssemblyIdentity? identity = null;
			AssemblyScanEntry? entry = null;
			if (cache is not null) {
				var id = AssemblyIdentity.Create (assembly);
				identity = id;
				cache.Entries.TryGetValue (id, out entry);
			}
			AssemblyIndex? index = null;
			var facts = entry?.Facts;
			if (facts is null) {
				index = CreateIndex (assembly);
				facts = AssemblyScanFacts.Create (index);
			}
			var slot = new AssemblySlot (assembly, facts, identity, entry) { Index = index };
			inputSlots.Add (slot);

			var assemblyName = facts.AssemblyName;
			if (assemblySlots.TryGetValue (assemblyName, out var existing)) {
				if (!existing.Facts.IsReferenceAssembly && !facts.IsReferenceAssembly) {
					if ((existing.Facts.UsesUnmanagedCallersOnlyCallbacks || facts.UsesUnmanagedCallersOnlyCallbacks) &&
					    !HasEquivalentCallbackMetadata (GetIndex (existing), GetIndex (slot))) {
						if (logger is not null) {
							logger.LogRidSpecificCallbackMetadataMismatchError (
								assemblyName,
								existing.Facts.AssemblyPath,
								facts.AssemblyPath);
							return [];
						}
						throw new InvalidOperationException (
							$"Assembly '{assemblyName}' has different Java peer callback metadata across runtime-specific implementations " +
							$"'{existing.Facts.AssemblyPath}' and '{facts.AssemblyPath}'. A shared trimmable typemap requires equivalent callback metadata for every RuntimeIdentifier.");
					}
					continue;
				}
				if (!existing.Facts.IsReferenceAssembly && facts.IsReferenceAssembly) {
					continue;
				}
			}
			assemblySlots [assemblyName] = slot;
			resolvabilityCache [assemblyName] = new ResolvabilityResult? [assembly.Reader.GetMetadataReader ().TypeDefinitions.Count + 1];
			AnyUnmanagedCallersOnlyAssembly |= facts.UsesUnmanagedCallersOnlyCallbacks;
		}

		// Key by (managedTypeName, assemblyName) to avoid collisions when two assemblies
		// define a type with the same managed name (e.g. Java.Lang.Throwable in both
		// Java.Interop and Mono.Android).
		var resultsByQualifiedName = new Dictionary<(string ManagedName, string AssemblyName), JavaPeerInfo> ();
		if (cache is null) {
			foreach (var slot in assemblySlots.Values) {
				ScanAssembly (GetIndex (slot), resultsByQualifiedName);
			}
		} else {
			ScanWithCache (cache, inputSlots, resultsByQualifiedName, indexedBefore);
		}
		ForceUnconditionalCrossReferences (resultsByQualifiedName);
		return new List<JavaPeerInfo> (resultsByQualifiedName.Values);
	}

	void ScanWithCache (JavaPeerScanCache cache, List<AssemblySlot> inputSlots,
		Dictionary<(string ManagedName, string AssemblyName), JavaPeerInfo> results, int indexedBefore)
	{
		var contextKey = GetCacheContextKey ();
		var universe = new List<(string Name, AssemblyIdentity Identity)> (assemblySlots.Count);
		foreach (var slot in assemblySlots.Values) {
			universe.Add ((slot.Facts.AssemblyName, GetIdentity (slot)));
		}
		var invalidated = string.Equals (cache.ContextKey, contextKey, StringComparison.Ordinal)
			? GetInvalidatedAssemblyNames (cache, universe)
			: null;

		var originalLogger = logger;
		var recorder = new ScanDiagnosticRecorder (originalLogger);
		var scannedResults = new Dictionary<string, AssemblyScanResult> (StringComparer.Ordinal);
		int reused = 0;
		logger = recorder;
		dependencyOwners = [];
		dependencyEdges = new Dictionary<string, HashSet<string>> (StringComparer.Ordinal);
		typeQueryResults = new Dictionary<string, string?> (StringComparer.Ordinal);
		try {
			foreach (var slot in assemblySlots.Values) {
				var assemblyName = slot.Facts.AssemblyName;
				if (invalidated is not null && slot.Entry?.Result is { } cached &&
				    !invalidated.Contains (assemblyName) && cache.ForceRescan?.Invoke (assemblyName) != true) {
					foreach (var peer in cached.Peers) {
						results [(peer.ManagedTypeName, peer.AssemblyName)] = peer with { };
					}
					if (originalLogger is not null) {
						foreach (var diagnostic in cached.Diagnostics) {
							diagnostic (originalLogger);
						}
					}
					slot.ManifestInfo = cached.ManifestInfo;
					slot.ApplicationTypeReferences = cached.ApplicationTypeReferences;
					reused++;
					continue;
				}

				var index = GetIndex (slot);
				var diagnostics = new List<Action<ITrimmableTypeMapLogger>> ();
				var scannedKeys = new List<(string ManagedName, string AssemblyName)> ();
				recorder.Current = diagnostics;
				dependencyOwners.Add (assemblyName);
				try {
					ScanAssembly (index, results, scannedKeys);
				} finally {
					dependencyOwners.RemoveAt (dependencyOwners.Count - 1);
					recorder.Current = null;
				}
				// Snapshot before whole-program passes mutate the returned peers.
				var snapshot = scannedKeys.ConvertAll (key => results [key] with { });
				scannedResults.Add (assemblyName, new AssemblyScanResult (
					snapshot,
					diagnostics,
					GetManifestInfo (slot),
					GetApplicationTypeReferences (slot),
					Array.Empty<string> ()));
			}
			UpdateCache (cache, contextKey, universe, inputSlots, scannedResults);
		} finally {
			logger = originalLogger;
			dependencyOwners = null;
			dependencyEdges = null;
			typeQueryResults = null;
		}
		cache.LastStatistics = new JavaPeerScanStatistics (
			assemblySlots.Count, reused, scannedResults.Count, createdIndexes.Count - indexedBefore);
	}

	static AssemblyIdentity GetIdentity (AssemblySlot slot) =>
		slot.Identity ?? throw new InvalidOperationException ($"Assembly '{slot.Facts.AssemblyName}' has no cache identity.");

	string GetCacheContextKey ()
	{
		var builder = new StringBuilder ();
		builder.Append (packageNamingPolicy).Append ('|')
			.Append (errorOnCustomJavaObject).Append ('|')
			.Append (collectMarshalMethodsForNonAcw).Append ('|')
			.Append (AnyUnmanagedCallersOnlyAssembly);
		foreach (var name in frameworkAssemblyNames.Order (StringComparer.OrdinalIgnoreCase)) {
			builder.Append ('|').Append (name);
		}
		return builder.ToString ();
	}

	/// <summary>
	/// Returns the assembly names whose cached results cannot be reused: names whose resolution
	/// changed (including newly present or removed names) and every name that transitively depends
	/// on them, including universe-wide type queries whose result may have changed.
	/// </summary>
	HashSet<string> GetInvalidatedAssemblyNames (JavaPeerScanCache cache, List<(string Name, AssemblyIdentity Identity)> universe)
	{
		var invalidated = new HashSet<string> (StringComparer.Ordinal);
		var pending = new Queue<string> ();
		void Invalidate (string name)
		{
			if (invalidated.Add (name)) {
				pending.Enqueue (name);
			}
		}

		foreach (var (name, previous) in cache.NameResolutions) {
			if (FindAssemblySlot (name)?.Identity != previous) {
				Invalidate (name);
			}
		}
		foreach (var slot in assemblySlots.Values) {
			if (!cache.NameResolutions.ContainsKey (slot.Facts.AssemblyName)) {
				Invalidate (slot.Facts.AssemblyName);
			}
		}
		InvalidateTypeQueries (cache, universe, Invalidate);

		var dependents = new Dictionary<string, List<string>> (StringComparer.Ordinal);
		void AddDependent (string dependency, string dependent)
		{
			if (!dependents.TryGetValue (dependency, out var list)) {
				list = [];
				dependents.Add (dependency, list);
			}
			list.Add (dependent);
		}
		foreach (var slot in assemblySlots.Values) {
			if (slot.Entry?.Result is not { } result) {
				continue;
			}
			foreach (var dependency in result.Dependencies) {
				if (JavaPeerScanCache.IsTypeQuery (dependency)
					? !cache.TypeQueries.ContainsKey (dependency)
					: !cache.NameResolutions.ContainsKey (dependency)) {
					Invalidate (dependency);
				}
				AddDependent (dependency, slot.Facts.AssemblyName);
			}
		}
		// A name resolved through a metadata-name alias depends on the assembly it resolves to.
		foreach (var name in cache.NameResolutions.Keys) {
			if (FindAssemblySlot (name) is { } target && !string.Equals (target.Facts.AssemblyName, name, StringComparison.Ordinal)) {
				AddDependent (target.Facts.AssemblyName, name);
			}
		}

		while (pending.Count > 0) {
			if (dependents.TryGetValue (pending.Dequeue (), out var list)) {
				foreach (var dependent in list) {
					Invalidate (dependent);
				}
			}
		}
		return invalidated;
	}

	/// <summary>
	/// Invalidates universe-wide type queries whose first matching assembly may differ: the
	/// relative order of unchanged assemblies changed, the previous match changed or disappeared,
	/// or a changed or added assembly now defines the queried type name.
	/// </summary>
	void InvalidateTypeQueries (JavaPeerScanCache cache, List<(string Name, AssemblyIdentity Identity)> universe, Action<string> invalidate)
	{
		if (cache.TypeQueries.Count == 0) {
			return;
		}
		var previous = new Dictionary<string, AssemblyIdentity> (StringComparer.Ordinal);
		foreach (var (name, identity) in cache.Universe) {
			previous [name] = identity;
		}
		var current = new HashSet<string> (StringComparer.Ordinal);
		var changed = new HashSet<string> (StringComparer.Ordinal);
		foreach (var (name, identity) in universe) {
			current.Add (name);
			if (!previous.TryGetValue (name, out var old) || old != identity) {
				changed.Add (name);
			}
		}
		foreach (var name in previous.Keys) {
			if (!current.Contains (name)) {
				changed.Add (name);
			}
		}
		bool orderChanged = !universe.Select (u => u.Name).Where (previous.ContainsKey)
			.SequenceEqual (cache.Universe.Select (u => u.Name).Where (current.Contains), StringComparer.Ordinal);
		var changedIndexes = new List<AssemblyIndex> ();
		foreach (var name in changed) {
			if (assemblySlots.TryGetValue (name, out var slot)) {
				changedIndexes.Add (GetIndex (slot));
			}
		}
		foreach (var (key, match) in cache.TypeQueries) {
			if (orderChanged || (match is not null && changed.Contains (match))) {
				invalidate (key);
				continue;
			}
			var typeName = JavaPeerScanCache.GetQueriedTypeName (key);
			foreach (var index in changedIndexes) {
				if (index.TypesByFullName.ContainsKey (typeName)) {
					invalidate (key);
					break;
				}
			}
		}
	}

	void UpdateCache (JavaPeerScanCache cache, string contextKey, List<(string Name, AssemblyIdentity Identity)> universe,
		List<AssemblySlot> inputSlots, Dictionary<string, AssemblyScanResult> scannedResults)
	{
		var edgesByAssembly = new Dictionary<string, HashSet<string>> (StringComparer.Ordinal);
		if (dependencyEdges is not null) {
			foreach (var (owner, edges) in dependencyEdges) {
				if (FindAssemblySlot (owner) is not { } ownerSlot) {
					continue;
				}
				var ownerName = ownerSlot.Facts.AssemblyName;
				if (!edgesByAssembly.TryGetValue (ownerName, out var set)) {
					set = new HashSet<string> (StringComparer.Ordinal);
					edgesByAssembly.Add (ownerName, set);
				}
				set.UnionWith (edges);
				set.Remove (ownerName);
			}
		}

		var entries = new Dictionary<AssemblyIdentity, AssemblyScanEntry> ();
		var dependencyNames = new HashSet<string> (StringComparer.Ordinal);
		foreach (var slot in inputSlots) {
			var assemblyName = slot.Facts.AssemblyName;
			AssemblyScanResult? result = null;
			if (assemblySlots.TryGetValue (assemblyName, out var selected) && ReferenceEquals (selected, slot)) {
				HashSet<string> dependencies;
				if (scannedResults.TryGetValue (assemblyName, out var scanned)) {
					result = scanned;
					dependencies = new HashSet<string> (StringComparer.Ordinal);
				} else {
					result = slot.Entry?.Result ?? throw new InvalidOperationException ($"Assembly '{assemblyName}' was neither scanned nor reused.");
					dependencies = new HashSet<string> (result.Dependencies, StringComparer.Ordinal);
				}
				if (edgesByAssembly.TryGetValue (assemblyName, out var edges)) {
					dependencies.UnionWith (edges);
				}
				dependencyNames.UnionWith (dependencies);
				result = result with { Dependencies = dependencies };
			}
			entries [GetIdentity (slot)] = new AssemblyScanEntry (slot.Facts, result);
		}

		var nameResolutions = new Dictionary<string, AssemblyIdentity?> (StringComparer.Ordinal);
		foreach (var slot in assemblySlots.Values) {
			nameResolutions [slot.Facts.AssemblyName] = slot.Identity;
		}
		var typeQueries = new Dictionary<string, string?> (StringComparer.Ordinal);
		foreach (var key in dependencyNames) {
			if (!JavaPeerScanCache.IsTypeQuery (key)) {
				continue;
			}
			if (typeQueryResults is not null && typeQueryResults.TryGetValue (key, out var match)) {
				typeQueries.Add (key, match);
			} else if (cache.TypeQueries.TryGetValue (key, out match)) {
				typeQueries.Add (key, match);
			}
		}
		dependencyNames.RemoveWhere (JavaPeerScanCache.IsTypeQuery);
		foreach (var name in dependencyNames) {
			if (!nameResolutions.ContainsKey (name)) {
				nameResolutions.Add (name, FindAssemblySlot (name)?.Identity);
			}
		}

		cache.ContextKey = contextKey;
		cache.Entries = entries;
		cache.NameResolutions = nameResolutions;
		cache.Universe = universe;
		cache.TypeQueries = typeQueries;
	}

	static bool HasEquivalentCallbackMetadata (AssemblyIndex left, AssemblyIndex right)
	{
		if (left.CallbackFormatVersion != right.CallbackFormatVersion) {
			return false;
		}
		var leftMetadata = left.GetCallbackMetadata ();
		var rightMetadata = right.GetCallbackMetadata ();
		if (leftMetadata.Count != rightMetadata.Count) {
			return false;
		}
		for (int i = 0; i < leftMetadata.Count; i++) {
			if (!string.Equals (leftMetadata [i], rightMetadata [i], StringComparison.Ordinal)) {
				return false;
			}
		}
		return true;
	}

	/// <summary>
	/// Scans all loaded assemblies for assembly-level manifest attributes.
	/// Must be called after <see cref="Scan"/>.
	/// </summary>
	internal AssemblyManifestInfo ScanAssemblyManifestInfo ()
	{
		var info = new AssemblyManifestInfo ();
		foreach (var slot in assemblySlots.Values) {
			info.Append (GetManifestInfo (slot));
		}
		return info;
	}

	AssemblyManifestInfo GetManifestInfo (AssemblySlot slot)
	{
		if (slot.ManifestInfo is null) {
			var info = new AssemblyManifestInfo ();
			GetIndex (slot).ScanAssemblyAttributes (info);
			slot.ManifestInfo = info;
		}
		return slot.ManifestInfo;
	}

	IReadOnlyList<string> GetApplicationTypeReferences (AssemblySlot slot)
	{
		if (slot.ApplicationTypeReferences is null) {
			var references = new List<string> ();
			foreach (var attrInfo in GetIndex (slot).AttributesByType.Values) {
				if (attrInfo is ApplicationAttributeInfo applicationAttributeInfo) {
					if (applicationAttributeInfo.BackupAgent is { } backupAgent) {
						references.Add (backupAgent);
					}
					if (applicationAttributeInfo.ManageSpaceActivity is { } manageSpaceActivity) {
						references.Add (manageSpaceActivity);
					}
				}
			}
			slot.ApplicationTypeReferences = references;
		}
		return slot.ApplicationTypeReferences;
	}

	/// <summary>
	/// Types referenced by [Application(BackupAgent = typeof(X))] or
	/// [Application(ManageSpaceActivity = typeof(X))] must be unconditional,
	/// because the manifest will reference them even if nothing else does.
	/// </summary>
	void ForceUnconditionalCrossReferences (Dictionary<(string ManagedName, string AssemblyName), JavaPeerInfo> results)
	{
		foreach (var slot in assemblySlots.Values) {
			if (frameworkAssemblyNames.Contains (slot.Facts.AssemblyName)) {
				continue;
			}
			foreach (var managedTypeName in GetApplicationTypeReferences (slot)) {
				ForceUnconditionalIfPresent (results, managedTypeName);
			}
		}
	}

	static void ForceUnconditionalIfPresent (Dictionary<(string ManagedName, string AssemblyName), JavaPeerInfo> results, string? managedTypeName)
	{
		if (managedTypeName is null || managedTypeName.IsNullOrWhiteSpace ()) {
			return;
		}
		var peers = results.Values.ToList ();
		var peer = AssemblyLevelElementBuilder.FindPeerByAssemblyQualifiedName (peers, managedTypeName);
		if (peer is not null) {
			peer.IsUnconditional = true;
		}
	}

	void ScanAssembly (AssemblyIndex index, Dictionary<(string ManagedName, string AssemblyName), JavaPeerInfo> results,
		List<(string ManagedName, string AssemblyName)>? scannedKeys = null)
	{
		foreach (var typeHandle in index.Reader.TypeDefinitions) {
			var typeDef = index.Reader.GetTypeDefinition (typeHandle);

			// Skip module-level types
			if (index.Reader.StringComparer.Equals (typeDef.Name, "<Module>")) {
				continue;
			}

			// Kotlin value-class structs are not Java peers. They get only a typemap entry,
			// so R8 keeps the Kotlin class when the struct survives trimming.
			if (IsValueType (index.Reader, typeDef)) {
				if (index.RegisterInfoByType.TryGetValue (typeHandle, out var valueClassInfo)) {
					var valueClassName = index.GetTypeFullName (typeHandle);
					AddResult (results, (valueClassName, index.AssemblyName), scannedKeys, new JavaPeerInfo {
						JavaName = valueClassInfo.JniName,
						CompatJniName = valueClassInfo.JniName,
						ManagedTypeName = valueClassName,
						ManagedTypeNamespace = ExtractNamespace (valueClassName),
						ManagedTypeShortName = ExtractShortName (valueClassName),
						AssemblyName = index.AssemblyName,
						DoNotGenerateAcw = true,
						IsKotlinValueClass = true,
					});
				}
				continue;
			}

			var fullName = index.GetTypeFullName (typeHandle);

			// Determine the JNI name and whether this is a known Java peer.
			// Priority:
			//   1. [Register] attribute → use JNI name from attribute
			//   2. Component attribute Name property → convert dots to slashes
			//   3. Extends a known Java peer → auto-compute JNI name via CRC64
			//   4. None of the above → not a Java peer, skip
			string? jniName = null;
			string? compatJniName = null;
			bool doNotGenerateAcw = false;

			index.RegisterInfoByType.TryGetValue (typeHandle, out var registerInfo);
			index.AttributesByType.TryGetValue (typeHandle, out var attrInfo);

			if (registerInfo is not null && !string.IsNullOrEmpty (registerInfo.JniName)) {
				// [JniTypeSignature] with ArrayRank > 0 represents a JNI array wrapper
				// (e.g., JavaBooleanArray, JavaObjectArray<T>, JavaPrimitiveArray<T>).
				// These are handled by the built-in tables in JniRuntime.JniTypeManager
				// and must not be added to the typemap — keyword types (Z, B, etc.)
				// would collide with GetPrimitiveArrayTypesForSimpleReference, and
				// non-keyword array types would add unnecessary aliases.
				if (registerInfo.IsArrayType) {
					continue;
				}
				jniName = registerInfo.JniName;
				compatJniName = jniName;
				doNotGenerateAcw = registerInfo.DoNotGenerateAcw;
			} else if (attrInfo?.JniName is not null) {
				// User type with [Activity(Name = "...")] but no [Register]
				jniName = attrInfo.JniName;
				compatJniName = jniName;
			} else {
				// No explicit JNI name — check if this type extends a known Java peer.
				// If so, auto-compute JNI name from the managed type name via CRC64.
				if (ExtendsJavaPeer (typeHandle, typeDef, index)) {
					(jniName, compatJniName) = ComputeAutoJniNames (typeDef, index);
				} else {
					// A managed class that implements Android.Runtime.IJavaObject but does not
					// derive from a Java peer (Java.Lang.Object / Java.Lang.Throwable) cannot be
					// marshaled to Java. Preserve the XA4212 diagnostic from the former
					// XAJavaTypeScanner / GenerateJavaStubs pipeline.
					if (IsCustomJavaObject (typeHandle, typeDef, index)) {
						if (errorOnCustomJavaObject) {
							logger?.LogCustomJavaObjectError (fullName);
						} else {
							logger?.LogCustomJavaObjectWarning (fullName);
						}
					}
					continue;
				}
			}

			if (!IsResolvableJavaPeerType (typeHandle, index, out var unresolvedTypeName, out var unresolvedAssemblyName)) {
				RecordDependency (unresolvedAssemblyName);
				var unresolvedAssemblyPath = assemblySlots.TryGetValue (unresolvedAssemblyName, out var unresolvedAssembly)
					? unresolvedAssembly.Facts.AssemblyPath
					: "";
				logger?.LogUnresolvableJavaPeerSkippedWarning (fullName, index.AssemblyName, unresolvedTypeName, unresolvedAssemblyName, unresolvedAssemblyPath);
				continue;
			}

			var isGenericDefinition = typeDef.GetGenericParameters ().Count > 0;
			var isInterface = (typeDef.Attributes & TypeAttributes.Interface) != 0;
			var isAbstract = (typeDef.Attributes & TypeAttributes.Abstract) != 0;
			var isSealed = (typeDef.Attributes & TypeAttributes.Sealed) != 0;

			var isFrameworkAssembly = frameworkAssemblyNames.Contains (index.AssemblyName);
			var isUnconditional = !isFrameworkAssembly &&
				(attrInfo is not null || registerInfo?.IsFromJniTypeSignature == true);
			var cannotRegisterInStaticConstructor = attrInfo is ApplicationAttributeInfo or InstrumentationAttributeInfo;
			string? invokerTypeName = null;
			ActivationCtorStyle? invokerActivationCtorStyle = null;

			// Resolve base Java type name
			var baseJavaName = ResolveBaseJavaName (typeDef, index, results);

			// Resolve implemented Java interface names
			var (implementedInterfaces, javaCallableWrapperInterfaces) = ResolveImplementedInterfaceJavaNames (typeDef, index);

			// Collect marshal methods (including constructors).
			// Override and interface detection is only for user ACW class types:
			// - MCW types (DoNotGenerateAcw) already have [Register] on every method
			// - Interface types don't implement other interfaces' methods in JCWs
			List<MarshalMethodInfo>? marshalMethods = null;
			List<JavaFieldInfo>? exportFields = null;
			var rejectedExportConstructors = new HashSet<MethodDefinitionHandle> ();
			if (!doNotGenerateAcw || collectMarshalMethodsForNonAcw) {
				(marshalMethods, exportFields, rejectedExportConstructors) =
					CollectMarshalMethods (typeDef, index, detectBaseOverrides: !doNotGenerateAcw && !isInterface);
			}

			// Resolve activation constructor
			var activationCtor = ResolveActivationCtor (fullName, typeDef, index);

			// For interfaces/abstract types, try to find invoker type name
			if (isInterface || isAbstract) {
				invokerTypeName = TryFindInvokerTypeName (fullName, typeHandle, index);
			}

			// Interface/abstract peers create their invoker, not the target type.
			// Keep ActivationCtor scoped to the target/base hierarchy for legacy parity,
			// and store the invoker ctor style separately for CreateInstance emission.
			if (invokerTypeName is not null) {
				invokerActivationCtorStyle = TryResolveActivationCtorOnInvoker (invokerTypeName, index)?.Style;
			}

			var peer = new JavaPeerInfo {
				JavaName = jniName,
				CompatJniName = compatJniName,
				ManagedTypeName = fullName,
				ManagedTypeNamespace = ExtractNamespace (fullName),
				ManagedTypeShortName = ExtractShortName (fullName),
				AssemblyName = index.AssemblyName,
				IsFrameworkAssembly = isFrameworkAssembly,
				BaseJavaName = baseJavaName,
				ImplementedInterfaceJavaNames = implementedInterfaces,
				JavaCallableWrapperInterfaceJavaNames = javaCallableWrapperInterfaces,
				Annotations = annotationParser.Parse (typeDef.GetCustomAttributes (), index),
				IsInterface = isInterface,
				IsAbstract = isAbstract,
				IsSealed = isSealed,
				DoNotGenerateAcw = doNotGenerateAcw,
				IsFromJniTypeSignature = registerInfo?.IsFromJniTypeSignature ?? false,
				IsUnconditional = isUnconditional,
				CannotRegisterInStaticConstructor = cannotRegisterInStaticConstructor,
				MarshalMethods = marshalMethods ?? [],
				JavaConstructors = marshalMethods is not null ? BuildJavaConstructors (marshalMethods, typeDef, index) : [],
				ConstructorDiagnostics = doNotGenerateAcw || marshalMethods is null
					? []
					: AnalyzeConstructorDiagnostics (typeDef, index, marshalMethods, rejectedExportConstructors),
				JavaFields = exportFields ?? [],
				ActivationCtor = activationCtor,
				InvokerTypeName = invokerTypeName,
				InvokerActivationCtorStyle = invokerActivationCtorStyle,
				IsGenericDefinition = isGenericDefinition,
				ComponentAttribute = ToComponentInfo (attrInfo),
			};

			AddResult (results, (fullName, index.AssemblyName), scannedKeys, peer);
		}
	}

	static void AddResult (Dictionary<(string ManagedName, string AssemblyName), JavaPeerInfo> results,
		(string ManagedName, string AssemblyName) key, List<(string ManagedName, string AssemblyName)>? scannedKeys, JavaPeerInfo peer)
	{
		if (results.TryAdd (key, peer)) {
			scannedKeys?.Add (key);
		} else {
			results [key] = peer;
		}
	}

	bool IsResolvableJavaPeerType (
		TypeDefinitionHandle typeDefHandle,
		AssemblyIndex index,
		[NotNullWhen (false)] out string? unresolvedTypeName,
		[NotNullWhen (false)] out string? unresolvedAssemblyName)
	{
		// The base/interface graph of valid managed metadata is acyclic, so the
		// per-call visited set only guards against generic self-references (e.g.
		// class Foo : Bar<Foo>). It is reused across peers and cleared per call to
		// avoid an allocation for every candidate on large peer graphs. Keying it
		// (and the cache) by type-definition row avoids building full type names on
		// the hot path and on cache hits.
		resolvabilityVisited.Clear ();
		return IsResolvableTypeDefinition (typeDefHandle, index, resolvabilityVisited, out unresolvedTypeName, out unresolvedAssemblyName);
	}

	bool IsResolvableTypeDefinition (
		TypeDefinitionHandle typeDefHandle,
		AssemblyIndex index,
		HashSet<(string AssemblyName, int TypeRow)> visited,
		[NotNullWhen (false)] out string? unresolvedTypeName,
		[NotNullWhen (false)] out string? unresolvedAssemblyName)
	{
		int typeRow = MetadataTokens.GetRowNumber (typeDefHandle);
		var cache = resolvabilityCache [index.AssemblyName];

		if (cache [typeRow] is ResolvabilityResult cached) {
			RecordDependency (index.AssemblyName);
			unresolvedTypeName = cached.UnresolvedTypeName;
			unresolvedAssemblyName = cached.UnresolvedAssemblyName;
			return cached.IsResolvable;
		}

		var cacheKey = (index.AssemblyName, typeRow);
		if (!visited.Add (cacheKey)) {
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		}

		using var dependencyOwner = EnterDependencyOwner (index.AssemblyName);
		var typeDef = index.Reader.GetTypeDefinition (typeDefHandle);

		if (!IsResolvableTypeHandle (typeDef.BaseType, index, visited, out unresolvedTypeName, out unresolvedAssemblyName)) {
			cache [typeRow] = new (false, unresolvedTypeName, unresolvedAssemblyName);
			return false;
		}

		foreach (var interfaceHandle in typeDef.GetInterfaceImplementations ()) {
			var interfaceImplementation = index.Reader.GetInterfaceImplementation (interfaceHandle);
			if (!IsResolvableTypeHandle (interfaceImplementation.Interface, index, visited, out unresolvedTypeName, out unresolvedAssemblyName)) {
				cache [typeRow] = new (false, unresolvedTypeName, unresolvedAssemblyName);
				return false;
			}
		}

		// Generic-definition peers are rooted in the type map (the emitter ldtokens
		// the open-generic target), so a constraint referencing a stale type would
		// also fail to resolve at NativeAOT time. Walk constraints like base types.
		foreach (var genericParameterHandle in typeDef.GetGenericParameters ()) {
			var genericParameter = index.Reader.GetGenericParameter (genericParameterHandle);
			foreach (var constraintHandle in genericParameter.GetConstraints ()) {
				var constraint = index.Reader.GetGenericParameterConstraint (constraintHandle);
				if (!IsResolvableTypeHandle (constraint.Type, index, visited, out unresolvedTypeName, out unresolvedAssemblyName)) {
					cache [typeRow] = new (false, unresolvedTypeName, unresolvedAssemblyName);
					return false;
				}
			}
		}

		unresolvedTypeName = null;
		unresolvedAssemblyName = null;
		cache [typeRow] = new (true, null, null);
		return true;
	}

	bool IsResolvableTypeHandle (
		EntityHandle handle,
		AssemblyIndex index,
		HashSet<(string AssemblyName, int TypeRow)> visited,
		[NotNullWhen (false)] out string? unresolvedTypeName,
		[NotNullWhen (false)] out string? unresolvedAssemblyName)
	{
		if (handle.IsNil) {
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		}

		switch (handle.Kind) {
		case HandleKind.TypeDefinition:
			return IsResolvableTypeDefinition ((TypeDefinitionHandle) handle, index, visited, out unresolvedTypeName, out unresolvedAssemblyName);
		case HandleKind.TypeReference:
			return IsResolvableTypeReference ((TypeReferenceHandle) handle, index, visited, out unresolvedTypeName, out unresolvedAssemblyName);
		case HandleKind.TypeSpecification:
			return IsResolvableTypeSpecification ((TypeSpecificationHandle) handle, index, visited, out unresolvedTypeName, out unresolvedAssemblyName);
		default:
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		}
	}

	bool IsResolvableTypeReference (
		TypeReferenceHandle handle,
		AssemblyIndex index,
		HashSet<(string AssemblyName, int TypeRow)> visited,
		[NotNullWhen (false)] out string? unresolvedTypeName,
		[NotNullWhen (false)] out string? unresolvedAssemblyName)
	{
		var typeRef = index.GetTypeRef (handle, rawTypeKind: 0);
		var typeName = typeRef.ManagedTypeName;
		var assemblyName = typeRef.AssemblyName;
		if (!TryGetIndexByName (assemblyName, out var resolvedIndex)) {
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		}

		if (resolvedIndex.TypesByFullName.TryGetValue (typeName, out var typeHandle)) {
			return IsResolvableTypeDefinition (typeHandle, resolvedIndex, visited, out unresolvedTypeName, out unresolvedAssemblyName);
		}

		if (resolvedIndex.ExportedTypeNames.Contains (typeName)) {
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		}

		unresolvedTypeName = typeName;
		unresolvedAssemblyName = assemblyName;
		return false;
	}

	bool IsResolvableTypeSpecification (
		TypeSpecificationHandle handle,
		AssemblyIndex index,
		HashSet<(string AssemblyName, int TypeRow)> visited,
		[NotNullWhen (false)] out string? unresolvedTypeName,
		[NotNullWhen (false)] out string? unresolvedAssemblyName)
	{
		var reader = index.Reader.GetBlobReader (index.Reader.GetTypeSpecification (handle).Signature);
		return IsResolvableSignatureType (ref reader, index, visited, out unresolvedTypeName, out unresolvedAssemblyName);
	}

	bool IsResolvableSignatureType (
		ref BlobReader reader,
		AssemblyIndex index,
		HashSet<(string AssemblyName, int TypeRow)> visited,
		[NotNullWhen (false)] out string? unresolvedTypeName,
		[NotNullWhen (false)] out string? unresolvedAssemblyName)
	{
		if (reader.RemainingBytes == 0) {
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		}

		var rawTypeCode = reader.ReadByte ();
		if ((SignatureTypeKind) rawTypeCode is SignatureTypeKind.ValueType or SignatureTypeKind.Class) {
			return IsResolvableTypeDefOrRefEncodedHandle (reader.ReadCompressedInteger (), index, visited, out unresolvedTypeName, out unresolvedAssemblyName);
		}

		var typeCode = (SignatureTypeCode) rawTypeCode;
		switch (typeCode) {
		case SignatureTypeCode.GenericTypeParameter:
		case SignatureTypeCode.GenericMethodParameter:
			reader.ReadCompressedInteger ();
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		case SignatureTypeCode.SZArray:
			return IsResolvableSignatureType (ref reader, index, visited, out unresolvedTypeName, out unresolvedAssemblyName);
		case SignatureTypeCode.Array:
			if (!IsResolvableSignatureType (ref reader, index, visited, out unresolvedTypeName, out unresolvedAssemblyName)) {
				return false;
			}
			SkipArrayShape (ref reader);
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		case SignatureTypeCode.GenericTypeInstance:
			if ((SignatureTypeKind) reader.ReadByte () is not (SignatureTypeKind.ValueType or SignatureTypeKind.Class)) {
				unresolvedTypeName = null;
				unresolvedAssemblyName = null;
				return true;
			}
			if (!IsResolvableTypeDefOrRefEncodedHandle (reader.ReadCompressedInteger (), index, visited, out unresolvedTypeName, out unresolvedAssemblyName)) {
				return false;
			}
			int genericArgumentCount = reader.ReadCompressedInteger ();
			for (int i = 0; i < genericArgumentCount; i++) {
				if (!IsResolvableSignatureType (ref reader, index, visited, out unresolvedTypeName, out unresolvedAssemblyName)) {
					return false;
				}
			}
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		default:
			// Pointers, byrefs, custom modifiers, and any encoding we don't
			// specifically decode default to resolvable so we never wrongly skip
			// a Java peer over metadata shapes this scanner doesn't model.
			unresolvedTypeName = null;
			unresolvedAssemblyName = null;
			return true;
		}
	}

	bool IsResolvableTypeDefOrRefEncodedHandle (
		int encodedHandle,
		AssemblyIndex index,
		HashSet<(string AssemblyName, int TypeRow)> visited,
		[NotNullWhen (false)] out string? unresolvedTypeName,
		[NotNullWhen (false)] out string? unresolvedAssemblyName)
	{
		int tag = encodedHandle & 0x3;
		int row = encodedHandle >> 2;
		EntityHandle handle = tag switch {
			0 => MetadataTokens.TypeDefinitionHandle (row),
			1 => MetadataTokens.TypeReferenceHandle (row),
			2 => MetadataTokens.TypeSpecificationHandle (row),
			_ => default,
		};
		return IsResolvableTypeHandle (handle, index, visited, out unresolvedTypeName, out unresolvedAssemblyName);
	}

	static void SkipArrayShape (ref BlobReader reader)
	{
		reader.ReadCompressedInteger ();
		int sizes = reader.ReadCompressedInteger ();
		for (int i = 0; i < sizes; i++) {
			reader.ReadCompressedInteger ();
		}
		int lowerBounds = reader.ReadCompressedInteger ();
		for (int i = 0; i < lowerBounds; i++) {
			reader.ReadCompressedSignedInteger ();
		}
	}

	(List<MarshalMethodInfo>, List<JavaFieldInfo>, HashSet<MethodDefinitionHandle>) CollectMarshalMethods (
		TypeDefinition typeDef,
		AssemblyIndex index,
		bool detectBaseOverrides)
	{
		var methods = new List<MarshalMethodInfo> ();
		var fields = new List<JavaFieldInfo> ();
		HashSet<string>? registeredMethodKeys = detectBaseOverrides ? new (StringComparer.Ordinal) : null;
		var rejectedExportConstructors = new HashSet<MethodDefinitionHandle> ();
		bool isGenericType = typeDef.GetGenericParameters ().Count > 0;

		// Pass 1: collect methods with [Register], [Export], or [ExportField] directly on them
		foreach (var methodHandle in typeDef.GetMethods ()) {
			var methodDef = index.Reader.GetMethodDefinition (methodHandle);
			var methodName = index.Reader.GetString (methodDef.Name);
			if (methodName == ".cctor" && (methodDef.Attributes & MethodAttributes.Static) != 0) {
				continue;
			}

			if (!ValidateExportField (methodDef, index, isGenericType)) {
				continue;
			}
			if (!ValidateExportSignature (methodDef, index, isGenericType)) {
				if (methodName == ".ctor") {
					rejectedExportConstructors.Add (methodHandle);
				}
				continue;
			}

			// Check for [ExportField] — produces both a marshal method AND a field
			CollectExportField (methodDef, index, fields);

			if (!TryGetMethodRegisterInfo (methodDef, index, out var registerInfo, out var exportInfo) || registerInfo is null) {
				continue;
			}

			AddMarshalMethod (methods, registerInfo, methodDef, index, exportInfo);
			// Only [Register]-direct (and [JniConstructorSignature]) registrations
			// should preempt Pass 3 base-override detection. [Export]/[ExportField]
			// are orthogonal to a [Register]-driven override on the same method —
			// e.g., `[Export("foo")] public override void OnCreate(...)` needs both
			// the [Register]-driven override entry (Get*Handler connector) AND the
			// [Export]-driven entry. Skip the dedup key for [Export]/[ExportField].
			if (registeredMethodKeys is not null && exportInfo is null) {
				var sig = methodDef.DecodeSignature (SignatureTypeProvider.Instance, genericContext: default);
				registeredMethodKeys.Add ($"{index.Reader.GetString (methodDef.Name)}({string.Join (",", sig.ParameterTypes)})");
			}
		}

		// Pass 2: collect [Register] from properties (attribute is on the property, not the getter)
		foreach (var propHandle in typeDef.GetProperties ()) {
			var propDef = index.Reader.GetPropertyDefinition (propHandle);
			var propRegister = TryGetPropertyRegisterInfo (propDef, index);
			if (propRegister is null) {
				continue;
			}

			var accessors = propDef.GetAccessors ();
			if (!accessors.Getter.IsNil) {
				var getterDef = index.Reader.GetMethodDefinition (accessors.Getter);
				AddMarshalMethod (methods, propRegister, getterDef, index);
				if (registeredMethodKeys is not null) {
					var sig = getterDef.DecodeSignature (SignatureTypeProvider.Instance, genericContext: default);
					registeredMethodKeys.Add ($"{index.Reader.GetString (getterDef.Name)}({string.Join (",", sig.ParameterTypes)})");
				}
			}
		}

		// Pass 3–4: detect overrides and constructors from base hierarchy.
		// Only for user ACW types — MCW types (DoNotGenerateAcw=true) already have
		// [Register] on every method that matters. Running override detection on them
		// would incorrectly pick up internal overrides (e.g., JavaObject.equals).
		if (registeredMethodKeys is not null) {
			CollectBaseMethodOverrides (typeDef, index, methods, registeredMethodKeys);
		}

		// Pass 4: detect interface method implementations.
		// When a type implements a Java interface (e.g., IOnClickListener), the
		// implementing method may not have [Register].
		if (registeredMethodKeys is not null) {
			CollectInterfaceMethodImplementations (typeDef, index, methods, registeredMethodKeys);
		}

		// Pass 5: detect Java constructors that chain from base registered ctors.
		if (registeredMethodKeys is not null) {
			CollectBaseConstructorChain (typeDef, index, methods);
		}

		return (methods, fields, rejectedExportConstructors);
	}

	static bool IsExportFieldAttribute (CustomAttribute attribute, AssemblyIndex index)
	{
		return AssemblyIndex.IsCustomAttributeMatch (attribute, index.Reader, "Java.Interop", "ExportFieldAttribute");
	}

	static bool IsExportAttribute (CustomAttribute attribute, AssemblyIndex index)
	{
		return AssemblyIndex.IsCustomAttributeMatch (attribute, index.Reader, "Java.Interop", "ExportAttribute");
	}

	static bool IsExportParameterAttribute (CustomAttribute attribute, AssemblyIndex index)
	{
		return AssemblyIndex.IsCustomAttributeMatch (attribute, index.Reader, "Java.Interop", "ExportParameterAttribute");
	}

	bool ValidateExportField (MethodDefinition methodDef, AssemblyIndex index, bool isGenericType)
	{
		foreach (var caHandle in methodDef.GetCustomAttributes ()) {
			var ca = index.Reader.GetCustomAttribute (caHandle);
			if (!IsExportFieldAttribute (ca, index)) {
				continue;
			}

			if (isGenericType) {
				logger?.LogExportFieldOnGenericTypeError ();
				return false;
			}

			var sig = methodDef.DecodeSignature (index.TypeRefSignatureProvider, index);
			if (sig.ParameterTypes.Length != 0) {
				logger?.LogExportFieldWithParametersError ();
				return false;
			}
			if (sig.ReturnType.ManagedTypeName == "System.Void") {
				logger?.LogExportFieldReturnsVoidError ();
				return false;
			}
			return true;
		}

		return true;
	}

	bool ValidateExportSignature (MethodDefinition methodDef, AssemblyIndex index, bool isGenericType)
	{
		bool isExport = false;
		bool isExportField = false;
		foreach (var caHandle in methodDef.GetCustomAttributes ()) {
			var ca = index.Reader.GetCustomAttribute (caHandle);
			if (IsExportAttribute (ca, index)) {
				isExport = true;
			} else if (IsExportFieldAttribute (ca, index)) {
				isExportField = true;
			}
		}
		if (!isExport && !isExportField) {
			return true;
		}

		var methodName = index.Reader.GetString (methodDef.Name);
		bool isConstructor = methodName == ".ctor";
		if (isConstructor && !isExport) {
			return true;
		}
		if (!isConstructor && isExport && isGenericType) {
			logger?.LogExportOnGenericTypeError ();
			return false;
		}

		var sig = methodDef.DecodeSignature (index.TypeRefSignatureProvider, index);
		var (parameterKinds, returnKind) = GetExportParameterKinds (methodDef, index, sig.ParameterTypes.Length);
		var declaringType = index.Reader.GetTypeDefinition (methodDef.GetDeclaringType ());
		string declaringTypeName = MetadataTypeNameResolver.GetFullName (declaringType, index.Reader);
		string memberName = methodName [0] == '.'
			? declaringTypeName + methodName
			: $"{declaringTypeName}.{methodName}";

		if (TryGetUnsupportedExportParameterType (sig.ParameterTypes, parameterKinds, isConstructor, out var unsupportedType)) {
			logger?.LogUnsupportedExportSignatureError (memberName, unsupportedType);
			return false;
		}
		if (isConstructor) {
			return true;
		}
		if (!HasExportSignatureMapping (sig.ReturnType, returnKind)) {
			logger?.LogUnsupportedExportSignatureError (memberName, sig.ReturnType.DisplayName);
			return false;
		}
		return true;
	}

	bool TryGetUnsupportedExportParameterType (
		IReadOnlyList<TypeRefData> parameterTypes,
		IReadOnlyList<ExportParameterKindInfo> parameterKinds,
		bool isConstructor,
		out string unsupportedType)
	{
		for (int i = 0; i < parameterTypes.Count; i++) {
			if (isConstructor && IsOwnedByConstructorDiagnostics (parameterTypes [i])) {
				continue;
			}
			if (!HasExportSignatureMapping (parameterTypes [i], parameterKinds [i])) {
				unsupportedType = parameterTypes [i].DisplayName;
				return true;
			}
		}

		unsupportedType = "";
		return false;
	}

	/// <summary>
	/// PR #12567 owns XA4260 for signature shapes that no Java constructor can represent.
	/// This layer only adds XA4263 for unresolved types and invalid [ExportParameter] pairs.
	/// </summary>
	internal static bool IsOwnedByConstructorDiagnostics (TypeRefData parameterType)
	{
		string managedTypeName = parameterType.ManagedTypeName;
		if (managedTypeName.EndsWith ("[]", StringComparison.Ordinal)) {
			return IsOwnedByConstructorDiagnostics (parameterType with {
				ManagedTypeName = managedTypeName.Substring (0, managedTypeName.Length - 2),
			});
		}
		return parameterType.GenericArguments.Count > 0 ||
			managedTypeName.StartsWith ("!", StringComparison.Ordinal) ||
			managedTypeName == "delegate*" ||
			managedTypeName.EndsWith ("&", StringComparison.Ordinal) ||
			managedTypeName.EndsWith ("*", StringComparison.Ordinal) ||
			(managedTypeName.EndsWith ("]", StringComparison.Ordinal) &&
			 !managedTypeName.EndsWith ("[]", StringComparison.Ordinal));
	}

	internal bool HasExportSignatureMapping (TypeRefData managedType, ExportParameterKindInfo exportKind)
	{
		return TryManagedTypeToJniDescriptor (managedType, exportKind, out _);
	}

	/// <summary>
	/// For each virtual override method on <paramref name="typeDef"/> that wasn't already
	/// collected (no direct [Register]), walks up the base type hierarchy to find a
	/// registered base method with matching name and compatible signature. If found,
	/// adds the registration info as a marshal method with the declaring type set to
	/// the base type that owns the [Register] attribute.
	/// </summary>
	void CollectBaseMethodOverrides (TypeDefinition typeDef, AssemblyIndex index,
		List<MarshalMethodInfo> methods, HashSet<string> alreadyRegistered)
	{
		foreach (var methodHandle in typeDef.GetMethods ()) {
			var methodDef = index.Reader.GetMethodDefinition (methodHandle);
			var attrs = methodDef.Attributes;

			// Only virtual overrides: must be Virtual and NOT NewSlot (new keyword).
			// NewSlot means a new virtual method, not an override.
			if ((attrs & MethodAttributes.Virtual) == 0 ||
			    (attrs & MethodAttributes.NewSlot) != 0 ||
			    (attrs & MethodAttributes.Static) != 0) {
				continue;
			}

			var methodName = index.Reader.GetString (methodDef.Name);

			// Skip constructors
			if (methodName == ".ctor" || methodName == ".cctor") {
				continue;
			}

			// Build a unique key from the managed signature to allow multiple
			// overloads with the same name (e.g., Read(), Read(byte[]), Read(byte[],int,int))
			var sig = methodDef.DecodeSignature (SignatureTypeProvider.Instance, genericContext: default);
			var sigKey = $"{methodName}({string.Join (",", sig.ParameterTypes)})";

			// Skip methods already collected from direct [Register]
			if (alreadyRegistered.Contains (sigKey)) {
				continue;
			}

			// Walk base types looking for a registered method with this name
			var baseRegistration = FindBaseRegisteredMethod (typeDef, index, methodName, methodDef);
			if (baseRegistration is not null) {
				methods.Add (baseRegistration);
				alreadyRegistered.Add (sigKey);
			}
		}

		// Also check property overrides: a derived type may override a property
		// whose getter is registered on a base type (e.g., Throwable.Message)
		CollectBasePropertyOverrides (typeDef, index, methods, alreadyRegistered);
	}

	/// <summary>
	/// Checks for property overrides where the base property has [Register] on the property
	/// definition. Property [Register] attributes are on the PropertyDefinition, not the getter,
	/// so we need separate handling.
	/// </summary>
	void CollectBasePropertyOverrides (TypeDefinition typeDef, AssemblyIndex index,
		List<MarshalMethodInfo> methods, HashSet<string> alreadyRegistered)
	{
		foreach (var propHandle in typeDef.GetProperties ()) {
			var propDef = index.Reader.GetPropertyDefinition (propHandle);
			var accessors = propDef.GetAccessors ();
			if (accessors.Getter.IsNil) {
				continue;
			}

			var getterDef = index.Reader.GetMethodDefinition (accessors.Getter);
			var attrs = getterDef.Attributes;

			if ((attrs & MethodAttributes.Virtual) == 0 ||
			    (attrs & MethodAttributes.NewSlot) != 0 ||
			    (attrs & MethodAttributes.Static) != 0) {
				continue;
			}

			var getterName = index.Reader.GetString (getterDef.Name);
			var sig = getterDef.DecodeSignature (SignatureTypeProvider.Instance, genericContext: default);
			var sigKey = $"{getterName}({string.Join (",", sig.ParameterTypes)})";
			if (alreadyRegistered.Contains (sigKey)) {
				continue;
			}

			var baseRegistration = FindBaseRegisteredProperty (typeDef, index, getterName, getterDef, index);
			if (baseRegistration is not null) {
				methods.Add (baseRegistration);
				alreadyRegistered.Add (sigKey);
			}
		}
	}

	/// <summary>
	/// Detects methods from implemented Java interfaces that aren't directly [Register]'d
	/// on the implementing type:
	/// for each implemented interface with [Register], adds its registered methods to the type.
	/// </summary>
	void CollectInterfaceMethodImplementations (TypeDefinition typeDef, AssemblyIndex index,
		List<MarshalMethodInfo> methods, HashSet<string> alreadyRegistered)
	{
		foreach (var implHandle in typeDef.GetInterfaceImplementations ()) {
			var impl = index.Reader.GetInterfaceImplementation (implHandle);
			var resolved = ResolveEntityHandle (impl.Interface, index);
			if (resolved is null) {
				continue;
			}

			var ifaceTypeName = resolved.ManagedTypeName;
			var ifaceAssemblyName = resolved.AssemblyName;
			if (!TryResolveType (ifaceTypeName, ifaceAssemblyName, out var ifaceHandle, out var ifaceIndex)) {
				continue;
			}

			// Only process interfaces that are Java peers (have [Register])
			if (!ifaceIndex.RegisterInfoByType.ContainsKey (ifaceHandle)) {
				continue;
			}

			var ifaceTypeDef = ifaceIndex.Reader.GetTypeDefinition (ifaceHandle);

			// Add registered methods from this interface
			foreach (var ifaceMethodHandle in ifaceTypeDef.GetMethods ()) {
				var ifaceMethodDef = ifaceIndex.Reader.GetMethodDefinition (ifaceMethodHandle);

				if ((ifaceMethodDef.Attributes & MethodAttributes.Static) != 0) {
					continue;
				}

				if (!TryGetMethodRegisterInfo (ifaceMethodDef, ifaceIndex, out var registerInfo, out _) || registerInfo is null) {
					continue;
				}

				// Skip type-level [Register] (no signature = just the JNI name)
				if (registerInfo.Signature is null && registerInfo.Connector is null) {
					continue;
				}

				string jniSignature = registerInfo.Signature ?? "()V";
				var jniKey = $"{registerInfo.JniName}:{jniSignature}";

				if (alreadyRegistered.Contains (jniKey)) {
					continue;
				}

				// Also check by managed signature to avoid duplicates from
				// direct [Register] that used different dedup keys
				var managedName = ifaceIndex.Reader.GetString (ifaceMethodDef.Name);
				var sig = ifaceMethodDef.DecodeSignature (SignatureTypeProvider.Instance, genericContext: default);
				var managedKey = $"{managedName}({string.Join (",", sig.ParameterTypes)})";
				if (alreadyRegistered.Contains (managedKey)) {
					continue;
				}

				AddMarshalMethod (methods, registerInfo, ifaceMethodDef, ifaceIndex, isInterfaceImplementation: true);

				alreadyRegistered.Add (jniKey);
				alreadyRegistered.Add (managedKey);
			}

			// Also add registered properties from this interface
			foreach (var ifacePropHandle in ifaceTypeDef.GetProperties ()) {
				var ifacePropDef = ifaceIndex.Reader.GetPropertyDefinition (ifacePropHandle);
				var propRegister = TryGetPropertyRegisterInfo (ifacePropDef, ifaceIndex);
				if (propRegister is null || propRegister.Signature is null) {
					continue;
				}

				var jniKey = $"{propRegister.JniName}:{propRegister.Signature}";
				if (alreadyRegistered.Contains (jniKey)) {
					continue;
				}

				var accessors = ifacePropDef.GetAccessors ();
				if (!accessors.Getter.IsNil) {
					var getterDef = ifaceIndex.Reader.GetMethodDefinition (accessors.Getter);
					AddMarshalMethod (methods, propRegister, getterDef, ifaceIndex, isInterfaceImplementation: true);
				}

				alreadyRegistered.Add (jniKey);
			}
		}
	}

	/// <summary>
	/// Detects Java constructors by chaining from base registered ctors.
	/// 1. Walk the base type hierarchy collecting registered ctors (stopping at DoNotGenerateAcw)
	/// 2. Add all base registered ctors as seed constructors (legacy adds them to the wrapper directly)
	/// 3. For each ctor on this type without [Register], accept it if a base registered ctor
	///    has compatible parameters.
	/// 4. Fallback: if any base registered ctor is parameterless, accept the user ctor and
	///    compute its JNI signature from the managed parameter types.
	/// </summary>
	void CollectBaseConstructorChain (TypeDefinition typeDef, AssemblyIndex index,
		List<MarshalMethodInfo> methods)
	{
		// Collect JNI signatures of ctors already registered via Pass 1 (direct [Register])
		var alreadyRegisteredSignatures = new HashSet<string> (StringComparer.Ordinal);
		foreach (var m in methods) {
			if (m.IsConstructor) {
				alreadyRegisteredSignatures.Add (m.JniSignature);
			}
		}

		// Collect registered ctors from base type hierarchy
		var baseRegisteredCtors = CollectBaseRegisteredCtors (typeDef, index);
		if (baseRegisteredCtors.Count == 0) {
			return;
		}

		// Add all base registered ctors as seed constructors.
		bool hasParameterlessBaseCtor = false;
		foreach (var baseCtor in baseRegisteredCtors) {
			var signature = baseCtor.RegisterInfo.Signature;
			if (signature is null) {
				continue;
			}
			if (!alreadyRegisteredSignatures.Contains (signature)) {
				methods.Add (new MarshalMethodInfo {
					JniName = baseCtor.RegisterInfo.JniName,
					JniSignature = signature,
					Connector = baseCtor.RegisterInfo.Connector,
					ManagedMethodName = ".ctor",
					NativeCallbackName = "n_ctor",
					IsConstructor = true,
					ThrownNames = baseCtor.ThrownNames,
					Annotations = annotationParser.Parse (baseCtor.Method.GetCustomAttributes (), baseCtor.Index),
				});
				alreadyRegisteredSignatures.Add (signature);
			}
			if (signature == "()V") {
				hasParameterlessBaseCtor = true;
			}
		}

		var synthesizedSuperArgs = AnalyzeConstructorSuperArguments (
			typeDef,
			index,
			baseRegisteredCtors,
			out var directlyUsedBaseSignatures,
			out bool hasUnresolvedBaseCall,
			out var seedThrownNames);
		foreach (var (signature, thrownNames) in seedThrownNames) {
			UpdateSeedConstructorThrownNames (methods, signature, thrownNames);
		}

		// Check each ctor on this type for additional constructors not yet covered
		constructors: foreach (var methodHandle in typeDef.GetMethods ()) {
			var methodDef = index.Reader.GetMethodDefinition (methodHandle);
			if (!index.Reader.StringComparer.Equals (methodDef.Name, ".ctor")) {
				continue;
			}

			// Skip if this ctor already has [Register] or [JniConstructorSignature] (collected in Pass 1)
			if (TryGetMethodRegisterInfo (methodDef, index, out _, out _)) {
				continue;
			}

			bool hasSynthesized = synthesizedSuperArgs.TryGetValue (methodHandle, out var synthesized);

			// Check if this ctor's params are already covered by a base registered ctor
			foreach (var baseCtor in baseRegisteredCtors) {
				if (HaveIdenticalParameterTypes (methodDef, index, baseCtor.Method, baseCtor.Index, baseCtor.DeclaringType)) {
					if (hasSynthesized &&
					    !hasUnresolvedBaseCall &&
					    !directlyUsedBaseSignatures.Contains (synthesized.OwnJniSignature)) {
						UpdateSeedConstructorSuperArguments (methods, synthesized.OwnJniSignature, synthesized.SuperArgumentsString, synthesized.ThrownNames);
					}
					continue constructors;
				}
			}

			if (!hasSynthesized && !hasParameterlessBaseCtor) {
				continue;
			}

			var sig = methodDef.DecodeSignature (index.TypeRefSignatureProvider, index);
			var jniSignature = BuildJniCtorSignature (sig);
			if (jniSignature is null) {
				continue;
			}

			if (alreadyRegisteredSignatures.Contains (jniSignature)) {
				if (hasSynthesized &&
				    !hasUnresolvedBaseCall &&
				    !directlyUsedBaseSignatures.Contains (jniSignature)) {
					UpdateSeedConstructorSuperArguments (methods, jniSignature, synthesized.SuperArgumentsString, synthesized.ThrownNames);
				}
				continue;
			}

			methods.Add (new MarshalMethodInfo {
				JniName = ".ctor",
				JniSignature = jniSignature,
				Connector = "",
				ManagedMethodName = ".ctor",
				NativeCallbackName = "n_ctor",
				IsConstructor = true,
				SuperArgumentsString = hasSynthesized ? synthesized.SuperArgumentsString : "",
				ThrownNames = hasSynthesized ? synthesized.ThrownNames : null,
			});
			alreadyRegisteredSignatures.Add (jniSignature);
		}
	}

	string? BuildJniCtorSignature (MethodSignature<TypeRefData> sig)
	{
		var sb = new System.Text.StringBuilder ();
		sb.Append ('(');
		foreach (var param in sig.ParameterTypes) {
			// Legacy GetJniSignature returns null for non-Java types (System.IntPtr,
			// System.Object, System.Action, etc.). ManagedTypeToJniDescriptor maps
			// these to "Ljava/lang/Object;" by default, but legacy would reject the
			// whole ctor. Use the nullable variant to match legacy behavior.
			var jniType = TryGetConstructorJniDescriptor (param);
			if (jniType is null) {
				return null;
			}
			sb.Append (jniType);
		}
		sb.Append (")V");
		return sb.ToString ();
	}

	/// <summary>
	/// Maps a managed type name to its JNI descriptor for constructor signature
	/// computation. Returns null for types that can't be mapped to JNI
	/// (matching legacy GetJniSignature behavior). For Java peer object types,
	/// resolves to "L&lt;jniName&gt;;" via assembly cache.
	/// </summary>
	string? ManagedTypeToJniDescriptorOrNull (string managedType)
	{
		var primitive = TryGetPrimitiveJniDescriptor (managedType);
		if (primitive is not null) {
			return primitive;
		}

		if (managedType.EndsWith ("[]")) {
			var elementType = ManagedTypeToJniDescriptorOrNull (managedType.Substring (0, managedType.Length - 2));
			return elementType is not null ? $"[{elementType}" : null;
		}

		// Try to resolve as a Java peer type with [Register]
		return TryResolveJniObjectDescriptor (managedType);
	}

	/// <summary>
	/// Looks up a managed type in its referenced assembly and returns its JNI
	/// object descriptor, or null if it is not a Java peer.
	/// </summary>
	string? TryResolveJniObjectDescriptor (TypeRefData managedType)
	{
		if (!TryResolveType (managedType.ManagedTypeName, managedType.AssemblyName, out var handle, out var index)) {
			return null;
		}
		return GetJniObjectDescriptor (handle, index);
	}

	/// <summary>
	/// Looks up an unqualified managed type name across loaded assemblies.
	/// Used only by legacy-compatible constructor signature discovery.
	/// </summary>
	string? TryResolveJniObjectDescriptor (ReadOnlySpan<char> managedType)
	{
		var query = BeginTypeQuery (JavaPeerScanCache.TypeQueryPrefix, managedType);
		foreach (var index in GetAllIndexes ()) {
			if (index.TypesByFullName.GetAlternateLookup<ReadOnlySpan<char>> ().TryGetValue (managedType, out var handle)) {
				CompleteTypeQuery (query, index);
				return GetJniObjectDescriptor (handle, index);
			}
		}
		CompleteTypeQuery (query, null);
		return null;
	}

	string? GetJniObjectDescriptor (TypeDefinitionHandle handle, AssemblyIndex index)
	{
		if (index.RegisterInfoByType.TryGetValue (handle, out var registerInfo)) {
			return $"L{registerInfo.JniName};";
		}

		if (index.AttributesByType.TryGetValue (handle, out var attributeInfo) && attributeInfo.JniName is not null) {
			return $"L{attributeInfo.JniName};";
		}

		// Match ScanAssembly's CRC64 fallback when the peer has no explicit JNI name.
		var typeDef = index.Reader.GetTypeDefinition (handle);
		if (ExtendsJavaPeer (handle, typeDef, index)) {
			var (jniName, _) = ComputeAutoJniNames (typeDef, index);
			return $"L{jniName};";
		}
		return null;
	}

	/// <summary>
	/// Resolves a `typeof(X)` argument captured as an assembly-qualified name
	/// (e.g. <c>"Java.IO.IOException, Mono.Android, ..."</c>) to its JNI internal
	/// name (<c>java/io/IOException</c>). Returns null when the type cannot be
	/// found among the loaded assemblies or has no [Register] attribute.
	/// </summary>
	string? ResolveTypeOfArgumentToJniName (string assemblyQualifiedName)
	{
		var commaIdx = assemblyQualifiedName.IndexOf (',');
		var qualifiedName = assemblyQualifiedName.AsSpan ();
		var typeName = (commaIdx >= 0 ? qualifiedName [..commaIdx] : qualifiedName).Trim ();
		var descriptor = TryResolveJniObjectDescriptor (typeName);
		if (descriptor is null || descriptor.Length < 3) {
			return null;
		}
		// Strip leading 'L' and trailing ';' to get "java/io/IOException".
		return descriptor.Substring (1, descriptor.Length - 2);
	}

	/// <summary>
	/// If <paramref name="managedType"/> resolves to an enum type, returns the
	/// JNI descriptor of its underlying primitive ("I", "B", "S", "J"). Otherwise
	/// returns null. Mirrors legacy CallbackCode behavior, where enum parameters
	/// are passed via their underlying integer JNI ABI rather than as objects.
	/// </summary>
	string? TryResolveEnumUnderlyingDescriptor (string managedType, string? assemblyName = null)
	{
		var typeDef = TryFindEnumTypeDefinition (managedType, assemblyName);
		if (typeDef is null) {
			return null;
		}

		return GetEnumUnderlyingPrimitiveDescriptor (typeDef.Value.typeDef, typeDef.Value.index);
	}

	/// <summary>
	/// Returns true if <paramref name="managedType"/>, or — for array types —
	/// its element type, resolves to an enum. The IL emitter uses this to encode
	/// the type as a valuetype rather than a class in signatures and member refs.
	/// </summary>
	bool IsEnumOrEnumArray (string managedType, string? assemblyName = null)
	{
		while (managedType.EndsWith ("[]", StringComparison.Ordinal)) {
			managedType = managedType.Substring (0, managedType.Length - 2);
		}

		return TryFindEnumTypeDefinition (managedType, assemblyName) is not null;
	}

	(TypeDefinition typeDef, AssemblyIndex index)? TryFindEnumTypeDefinition (string managedType, string? assemblyName = null)
	{
		if (assemblyName is { Length: > 0 }) {
			if (!TryResolveType (managedType, assemblyName, out var resolvedHandle, out var resolvedIndex)) {
				return null;
			}
			var resolvedType = resolvedIndex.Reader.GetTypeDefinition (resolvedHandle);
			return IsEnumType (resolvedType, resolvedIndex) ? (resolvedType, resolvedIndex) : null;
		}

		var query = BeginTypeQuery (JavaPeerScanCache.EnumQueryPrefix, managedType.AsSpan ());
		foreach (var index in GetAllIndexes ()) {
			if (!index.TypesByFullName.TryGetValue (managedType, out var handle)) {
				continue;
			}

			var typeDef = index.Reader.GetTypeDefinition (handle);
			if (IsEnumType (typeDef, index)) {
				CompleteTypeQuery (query, index);
				return (typeDef, index);
			}
		}

		CompleteTypeQuery (query, null);
		return null;
	}

	/// <summary>
	/// Returns <paramref name="type"/> with <see cref="TypeRefData.IsEnum"/> set
	/// when the managed type — or, for arrays, the element type — resolves to an
	/// enum. Used to thread enum-ness from the scanner to the emitter so that
	/// signatures and member refs encode the type as a valuetype.
	/// </summary>
	TypeRefData EnrichTypeRefWithEnumInfo (TypeRefData type)
	{
		if (type.IsEnum || string.IsNullOrEmpty (type.ManagedTypeName)) {
			return type;
		}

		return IsEnumOrEnumArray (type.ManagedTypeName, type.AssemblyName)
			? type with { IsEnum = true, IsValueType = true }
			: EnrichTypeRefWithAndroidGraphicsColorInfo (type);
	}

	TypeRefData EnrichTypeRefWithAndroidGraphicsColorInfo (TypeRefData type)
		=> !type.IsAndroidGraphicsColor && IsAndroidGraphicsColor (type) ? type with { IsAndroidGraphicsColor = true } : type;

	static bool IsEnumType (TypeDefinition typeDef, AssemblyIndex index)
	{
		var baseType = typeDef.BaseType;
		if (baseType.IsNil) {
			return false;
		}

		var baseFullName = baseType.Kind switch {
			HandleKind.TypeReference => MetadataTypeNameResolver.GetTypeFromReference (index.Reader, (TypeReferenceHandle) baseType, rawTypeKind: 0),
			HandleKind.TypeDefinition => MetadataTypeNameResolver.GetTypeFromDefinition (index.Reader, (TypeDefinitionHandle) baseType, rawTypeKind: 0),
			_ => null,
		};

		return baseFullName == "System.Enum";
	}

	static string GetEnumUnderlyingPrimitiveDescriptor (TypeDefinition typeDef, AssemblyIndex index)
	{
		foreach (var fieldHandle in typeDef.GetFields ()) {
			var field = index.Reader.GetFieldDefinition (fieldHandle);
			if ((field.Attributes & System.Reflection.FieldAttributes.Static) != 0) {
				continue;
			}

			var sig = field.DecodeSignature (SignatureTypeProvider.Instance, genericContext: null);
			return TryGetPrimitiveJniDescriptor (sig) ?? "I";
		}

		return "I";
	}

	/// <summary>
	/// Walks the base type hierarchy collecting constructors with Java registration metadata.
	/// Stops after the first base type with DoNotGenerateAcw=true.
	/// Returns them ordered from nearest base to furthest ancestor.
	/// </summary>
	List<BaseCtorInfo> CollectBaseRegisteredCtors (TypeDefinition typeDef, AssemblyIndex index)
	{
		var result = new List<BaseCtorInfo> ();
		var currentTypeDef = typeDef;
		var currentIndex = index;

		TypeRefData? currentTypeRef = null;
		while (TryResolveBaseType (currentTypeDef, currentIndex, currentTypeRef, out var baseTypeDef, out var baseHandle, out var baseIndex, out _, out _, out var baseTypeRef)) {
			foreach (var methodHandle in baseTypeDef.GetMethods ()) {
				var methodDef = baseIndex.Reader.GetMethodDefinition (methodHandle);
				if (!baseIndex.Reader.StringComparer.Equals (methodDef.Name, ".ctor")) {
					continue;
				}

				if (TryGetMethodRegisterInfo (methodDef, baseIndex, out var registerInfo, out var exportInfo) &&
				    registerInfo is not null && registerInfo.Signature is not null) {
					result.Add (new BaseCtorInfo (methodDef, baseIndex, registerInfo, exportInfo?.ThrownNames, baseTypeRef));
				}
			}

			// Stop after the first MCW base type — its registered ctors are collected above,
			// but we don't need to walk further up.
			if (baseIndex.RegisterInfoByType.TryGetValue (baseHandle, out var baseRegInfo) && baseRegInfo.DoNotGenerateAcw) {
				break;
			}

			currentTypeDef = baseTypeDef;
			currentIndex = baseIndex;
			currentTypeRef = baseTypeRef;
		}

		return result;
	}

	/// <summary>
	/// Resolves the base type of the given type definition, returning its TypeDefinition,
	/// TypeDefinitionHandle, and AssemblyIndex for further inspection.
	/// </summary>
	bool TryResolveBaseType (TypeDefinition typeDef, AssemblyIndex index,
		out TypeDefinition baseTypeDef, out TypeDefinitionHandle baseHandle, [NotNullWhen (true)] out AssemblyIndex? baseIndex,
		out string baseTypeName, out string baseAssemblyName, out TypeRefData baseTypeRef)
		=> TryResolveBaseType (typeDef, index, currentTypeRef: null, out baseTypeDef, out baseHandle, out baseIndex, out baseTypeName, out baseAssemblyName, out baseTypeRef);

	bool TryResolveBaseType (TypeDefinition typeDef, AssemblyIndex index, TypeRefData? currentTypeRef,
		out TypeDefinition baseTypeDef, out TypeDefinitionHandle baseHandle, [NotNullWhen (true)] out AssemblyIndex? baseIndex,
		out string baseTypeName, out string baseAssemblyName, out TypeRefData baseTypeRef)
	{
		baseTypeDef = default;
		baseHandle = default;
		baseIndex = null;
		baseTypeName = "";
		baseAssemblyName = "";
		baseTypeRef = new TypeRefData {
			ManagedTypeName = "",
			AssemblyName = "",
		};

		var baseInfo = GetBaseTypeInfo (typeDef, index);
		if (baseInfo is null) {
			return false;
		}

		baseTypeRef = currentTypeRef is null ? baseInfo : SubstituteGenericArguments (baseInfo, currentTypeRef);
		baseTypeName = baseTypeRef.ManagedTypeName;
		baseAssemblyName = baseTypeRef.AssemblyName;

		if (!TryResolveType (baseTypeName, baseAssemblyName, out baseHandle, out baseIndex)) {
			return false;
		}

		baseTypeDef = baseIndex.Reader.GetTypeDefinition (baseHandle);
		return true;
	}

	static TypeRefData SubstituteGenericArguments (TypeRefData type, TypeRefData context)
	{
		if (type.ManagedTypeName.EndsWith ("[]", StringComparison.Ordinal)) {
			var elementType = SubstituteGenericArguments (type with {
				ManagedTypeName = type.ManagedTypeName.Substring (0, type.ManagedTypeName.Length - 2),
			}, context);
			return elementType with {
				ManagedTypeName = $"{elementType.ManagedTypeName}[]",
			};
		}

		if (type.ManagedTypeName.StartsWith ("!", StringComparison.Ordinal) &&
		    !type.ManagedTypeName.StartsWith ("!!", StringComparison.Ordinal) &&
		    int.TryParse (type.ManagedTypeName.Substring (1), out int parameterIndex) &&
		    (uint) parameterIndex < (uint) context.GenericArguments.Count) {
			return context.GenericArguments [parameterIndex];
		}

		if (type.GenericArguments.Count == 0) {
			return type;
		}

		var arguments = new TypeRefData [type.GenericArguments.Count];
		for (int i = 0; i < arguments.Length; i++) {
			arguments [i] = SubstituteGenericArguments (type.GenericArguments [i], context);
		}
		return type with {
			GenericArguments = arguments,
		};
	}

	readonly record struct BaseCtorInfo (
		MethodDefinition Method,
		AssemblyIndex Index,
		RegisterInfo RegisterInfo,
		IReadOnlyList<string>? ThrownNames,
		TypeRefData DeclaringType);

	/// <summary>
	/// Walks the base type hierarchy looking for a method with [Register] that matches
	/// the given method name and has a compatible signature. Returns the registration
	/// info along with the declaring type's full name and assembly name (needed so
	/// UCO wrappers call n_* on the correct base type).
	/// </summary>
	(RegisterInfo Info, TypeRefData DeclaringType)? FindBaseRegisteredMethodInfo (
		TypeDefinition typeDef, AssemblyIndex index, string methodName, MethodDefinition derivedMethod, AssemblyIndex derivedIndex, TypeRefData? currentTypeRef = null)
	{
		if (!TryResolveBaseType (typeDef, index, currentTypeRef, out var baseTypeDef, out _, out var baseIndex, out _, out _, out var baseTypeRef)) {
			return null;
		}

		// Check methods on this base type
		foreach (var baseMethodHandle in baseTypeDef.GetMethods ()) {
			var baseMethodDef = baseIndex.Reader.GetMethodDefinition (baseMethodHandle);
			if (!baseIndex.Reader.StringComparer.Equals (baseMethodDef.Name, methodName)) {
				continue;
			}

			if ((baseMethodDef.Attributes & MethodAttributes.Virtual) == 0 &&
			    (baseMethodDef.Attributes & MethodAttributes.Abstract) == 0) {
				continue;
			}

			if (!HaveIdenticalParameterTypes (derivedMethod, derivedIndex, baseMethodDef, baseIndex, baseTypeRef)) {
				continue;
			}

			// Found a matching base method — check if it has [Register].
			// [Export] / [ExportField] are AttributeUsage(Inherited=false), so a
			// derived override must NOT inherit a base [Export] registration —
			// only [Register]-driven entries propagate through inheritance.
			if (TryGetMethodRegisterInfo (baseMethodDef, baseIndex, out var registerInfo, out var exportInfo) && registerInfo is not null && exportInfo is null) {
				return (registerInfo, baseTypeRef);
			}
		}

		// Keep walking the full base hierarchy so overrides can inherit [Register]
		// metadata declared above an intermediate MCW base type.
		return FindBaseRegisteredMethodInfo (baseTypeDef, baseIndex, methodName, derivedMethod, derivedIndex, baseTypeRef);
	}

	MarshalMethodInfo? FindBaseRegisteredMethod (TypeDefinition typeDef, AssemblyIndex index,
		string methodName, MethodDefinition derivedMethod)
	{
		var result = FindBaseRegisteredMethodInfo (typeDef, index, methodName, derivedMethod, index);
		if (result is null || result.Value.Info.Signature is null) {
			return null;
		}

		var registerInfo = result.Value.Info;
		bool isConstructor = registerInfo.JniName == "<init>" || registerInfo.JniName == ".ctor";
		string nativeCallbackName = GetNativeCallbackName (registerInfo.Connector, methodName, isConstructor);
		var callbackType = GetNativeCallbackDeclaringType (result.Value.DeclaringType, registerInfo.Connector);
		var (callbackParameterTypeNames, callbackReturnTypeName, isUnmanagedCallersOnlyCallback) =
			!isConstructor && (JniSignatureHelper.HasAmbiguousCallbackType (registerInfo.Signature) || AnyUnmanagedCallersOnlyAssembly)
				? CaptureNativeCallbackSignature (callbackType, nativeCallbackName, registerInfo.Signature,
					MustResolveNativeCallback (callbackType, result.Value.DeclaringType.AssemblyName))
				: (null, null, false);
		return new MarshalMethodInfo {
			JniName = registerInfo.JniName,
			JniSignature = registerInfo.Signature,
			Connector = registerInfo.Connector,
			ManagedMethodName = methodName,
			NativeCallbackName = nativeCallbackName,
			NativeCallbackParameterTypeNames = callbackParameterTypeNames,
			NativeCallbackReturnTypeName = callbackReturnTypeName,
			IsUnmanagedCallersOnlyCallback = isUnmanagedCallersOnlyCallback,
			IsConstructor = isConstructor,
			DeclaringTypeName = callbackType.ManagedTypeName,
			DeclaringAssemblyName = callbackType.AssemblyName,
			DeclaringType = callbackType,
			Annotations = annotationParser.Parse (derivedMethod.GetCustomAttributes (), index),
		};
	}

	/// <summary>
	/// Walks the base type hierarchy looking for a property with [Register] whose getter
	/// matches the given getter name and has a compatible signature.
	/// </summary>
	MarshalMethodInfo? FindBaseRegisteredProperty (TypeDefinition typeDef, AssemblyIndex index,
		string getterName, MethodDefinition derivedGetter, AssemblyIndex derivedIndex, TypeRefData? currentTypeRef = null)
	{
		if (!TryResolveBaseType (typeDef, index, currentTypeRef, out var baseTypeDef, out _, out var baseIndex, out _, out _, out var baseTypeRef)) {
			return null;
		}

		// Check properties on this base type
		foreach (var basePropHandle in baseTypeDef.GetProperties ()) {
			var basePropDef = baseIndex.Reader.GetPropertyDefinition (basePropHandle);
			var baseAccessors = basePropDef.GetAccessors ();
			if (baseAccessors.Getter.IsNil) {
				continue;
			}

			var baseGetterDef = baseIndex.Reader.GetMethodDefinition (baseAccessors.Getter);
			if (!baseIndex.Reader.StringComparer.Equals (baseGetterDef.Name, getterName)) {
				continue;
			}

			if ((baseGetterDef.Attributes & MethodAttributes.Virtual) == 0 &&
			    (baseGetterDef.Attributes & MethodAttributes.Abstract) == 0) {
				continue;
			}

			// Check if the base property has [Register]
			var propRegister = TryGetPropertyRegisterInfo (basePropDef, baseIndex);
			if (propRegister is not null && propRegister.Signature is not null) {
				string nativeCallbackName = GetNativeCallbackName (propRegister.Connector, getterName, false);
				var callbackType = GetNativeCallbackDeclaringType (baseTypeRef, propRegister.Connector);
				var (callbackParameterTypeNames, callbackReturnTypeName, isUnmanagedCallersOnlyCallback) =
					JniSignatureHelper.HasAmbiguousCallbackType (propRegister.Signature) || AnyUnmanagedCallersOnlyAssembly
						? CaptureNativeCallbackSignature (callbackType, nativeCallbackName, propRegister.Signature,
							MustResolveNativeCallback (callbackType, baseIndex.AssemblyName))
						: (null, null, false);
				return new MarshalMethodInfo {
					JniName = propRegister.JniName,
					JniSignature = propRegister.Signature,
					Connector = propRegister.Connector,
					ManagedMethodName = getterName,
					NativeCallbackName = nativeCallbackName,
					NativeCallbackParameterTypeNames = callbackParameterTypeNames,
					NativeCallbackReturnTypeName = callbackReturnTypeName,
					IsUnmanagedCallersOnlyCallback = isUnmanagedCallersOnlyCallback,
					IsConstructor = false,
					DeclaringTypeName = callbackType.ManagedTypeName,
					DeclaringAssemblyName = callbackType.AssemblyName,
					DeclaringType = callbackType,
					Annotations = annotationParser.Parse (derivedGetter.GetCustomAttributes (), derivedIndex),
				};
			}
		}

		// Keep walking the full base hierarchy so property overrides can inherit
		// [Register] metadata declared above an intermediate MCW base type.
		return FindBaseRegisteredProperty (baseTypeDef, baseIndex, getterName, derivedGetter, derivedIndex, baseTypeRef);
	}

	/// <summary>
	/// Checks if two methods have identical parameter types by comparing their decoded signatures.
	/// </summary>
	static bool HaveIdenticalParameterTypes (MethodDefinition derivedMethod, AssemblyIndex derivedIndex, MethodDefinition baseMethod, AssemblyIndex baseIndex, TypeRefData baseTypeRef)
	{
		var derivedSig = derivedMethod.DecodeSignature (derivedIndex.TypeRefSignatureProvider, genericContext: derivedIndex);
		var baseSig = baseMethod.DecodeSignature (baseIndex.TypeRefSignatureProvider, genericContext: baseIndex);

		if (derivedSig.ParameterTypes.Length != baseSig.ParameterTypes.Length) {
			return false;
		}

		for (int i = 0; i < derivedSig.ParameterTypes.Length; i++) {
			var baseParameterType = SubstituteGenericArguments (baseSig.ParameterTypes [i], baseTypeRef);
			if (!derivedSig.ParameterTypes [i].Equals (baseParameterType)) {
				return false;
			}
		}

		return true;
	}

	void AddMarshalMethod (List<MarshalMethodInfo> methods, RegisterInfo registerInfo, MethodDefinition methodDef, AssemblyIndex index, ExportInfo? exportInfo = null, bool isInterfaceImplementation = false)
	{
		// Skip methods that are just the JNI name (type-level [Register])
		if (registerInfo.Signature is null && registerInfo.Connector is null) {
			return;
		}

		bool isConstructor = registerInfo.JniName == "<init>" || registerInfo.JniName == ".ctor";
		bool isExport = exportInfo is not null;
		string managedName = index.Reader.GetString (methodDef.Name);
		string jniSignature = registerInfo.Signature ?? "()V";

		string declaringTypeName = "";
		string declaringAssemblyName = "";
		ParseConnectorDeclaringType (registerInfo.Connector, out declaringTypeName, out declaringAssemblyName);

		bool mayCallManagedMethodDirectly = ShouldCallManagedMethodDirectly (isConstructor, isExport, declaringTypeName);

		// Only decode TypeRefData signatures for methods that need direct dispatch IL
		// generation; static n_* callback forwarders already encode from the JNI signature.
		var managedTypeSig = mayCallManagedMethodDirectly
			? methodDef.DecodeSignature (index.TypeRefSignatureProvider, index)
			: default;
		bool callManagedMethodDirectly = isExport || (mayCallManagedMethodDirectly && SupportsDirectManagedMethodCall (managedTypeSig));
		var parameterKinds = exportInfo?.ParameterKinds ??
			(callManagedMethodDirectly ? GetDefaultExportKinds (managedTypeSig.ParameterTypes.Length) : []);

		IReadOnlyList<TypeRefData> managedParameterTypes = [];
		if (callManagedMethodDirectly) {
			var parameters = new TypeRefData [managedTypeSig.ParameterTypes.Length];
			for (int i = 0; i < parameters.Length; i++) {
				parameters [i] = EnrichTypeRefWithEnumInfo (managedTypeSig.ParameterTypes [i]);
			}
			managedParameterTypes = parameters;
		}

		string nativeCallbackName = GetNativeCallbackName (registerInfo.Connector, managedName, isConstructor);

		// For methods that forward to a generated static n_* callback, capture the real n_* signature
		// so the emitted MemberRef mirrors it exactly. This is essential for JNI boolean/char, which
		// older bindings declare as bool/char and post-#1296 bindings declare as sbyte/ushort. We
		// capture whenever the signature has an ambiguous (boolean/char) type, regardless of whether
		// this method currently dispatches directly — a caller may re-target it to n_* forwarding.
		IReadOnlyList<string>? nativeCallbackParameterTypeNames = null;
		string? nativeCallbackReturnTypeName = null;
		bool isUnmanagedCallersOnlyCallback = false;
		if (!isConstructor && !isExport &&
		    (JniSignatureHelper.HasAmbiguousCallbackType (jniSignature) || AnyUnmanagedCallersOnlyAssembly)) {
			var callbackType = GetNativeCallbackDeclaringType (
				index.GetTypeRef (methodDef.GetDeclaringType (), rawTypeKind: 0), registerInfo.Connector);
			(nativeCallbackParameterTypeNames, nativeCallbackReturnTypeName, isUnmanagedCallersOnlyCallback) =
				CaptureNativeCallbackSignature (callbackType, nativeCallbackName, jniSignature,
					!callManagedMethodDirectly && MustResolveNativeCallback (callbackType, index.AssemblyName));
			if (!declaringTypeName.IsNullOrEmpty ()) {
				declaringTypeName = callbackType.ManagedTypeName;
				declaringAssemblyName = callbackType.AssemblyName;
			}
		}

		methods.Add (new MarshalMethodInfo {
			JniName = registerInfo.JniName,
			JniSignature = jniSignature,
			Connector = registerInfo.Connector,
			ManagedMethodName = managedName,
			DeclaringTypeName = declaringTypeName,
			DeclaringAssemblyName = declaringAssemblyName,
			NativeCallbackName = nativeCallbackName,
			NativeCallbackParameterTypeNames = nativeCallbackParameterTypeNames,
			NativeCallbackReturnTypeName = nativeCallbackReturnTypeName,
			ManagedParameterTypes = managedParameterTypes,
			ManagedParameterExportKinds = parameterKinds,
			ManagedReturnType = callManagedMethodDirectly
				? EnrichTypeRefWithEnumInfo (managedTypeSig.ReturnType)
				: MarshalMethodInfo.DefaultReturnType,
			ManagedReturnExportKind = exportInfo?.ReturnKind ?? ExportParameterKindInfo.Unspecified,
			IsStatic = (methodDef.Attributes & MethodAttributes.Static) == MethodAttributes.Static,
			IsConstructor = isConstructor,
			IsExport = isExport,
			IsInterfaceImplementation = isInterfaceImplementation,
			JavaAccess = isExport ? GetJavaAccess (methodDef.Attributes & MethodAttributes.MemberAccessMask) : null,
			ThrownNames = exportInfo?.ThrownNames,
			SuperArgumentsString = exportInfo?.SuperArgumentsString,
			CallManagedMethodDirectly = callManagedMethodDirectly,
			IsUnmanagedCallersOnlyCallback = isUnmanagedCallersOnlyCallback,
			Annotations = exportInfo?.IsField == true ? [] : annotationParser.Parse (methodDef.GetCustomAttributes (), index),
		});
	}

	static bool ShouldCallManagedMethodDirectly (bool isConstructor, bool isExport, string declaringTypeName)
	{
		if (isExport) {
			return true;
		}

		if (isConstructor) {
			return false;
		}

		// Direct [Register] methods have no connector-declared callback owner, so forwarding
		// through n_* may bind to an inherited callback. If the type hides a base virtual
		// member with "new virtual" but keeps the same JNI method, that inherited callback
		// dispatches through the base slot instead of the scanned method. Calling the managed
		// method body directly keeps the wrapper tied to this managed method.
		return declaringTypeName.IsNullOrEmpty ();
	}

	static bool SupportsDirectManagedMethodCall (MethodSignature<TypeRefData> managedTypeSig)
	{
		if (!SupportsDirectManagedMethodCall (managedTypeSig.ReturnType)) {
			return false;
		}

		foreach (var parameterType in managedTypeSig.ParameterTypes) {
			if (!SupportsDirectManagedMethodCall (parameterType)) {
				return false;
			}
		}

		return true;
	}

	static bool SupportsDirectManagedMethodCall (TypeRefData type)
	{
		if (type.GenericArguments.Count > 0) {
			return false;
		}

		var typeName = type.ManagedTypeName;
		if (typeName.EndsWith ("&", StringComparison.Ordinal) || typeName.EndsWith ("*", StringComparison.Ordinal)) {
			return false;
		}

		while (typeName.EndsWith ("[]", StringComparison.Ordinal)) {
			typeName = typeName.Substring (0, typeName.Length - 2);
		}

		return !typeName.StartsWith ("!", StringComparison.Ordinal);
	}

	static string GetJavaAccess (MethodAttributes access)
	{
		return access switch {
			MethodAttributes.Public => "public",
			MethodAttributes.FamORAssem => "protected",
			MethodAttributes.Family => "protected",
			_ => "private",
		};
	}

	string? ResolveBaseJavaName (TypeDefinition typeDef, AssemblyIndex index, Dictionary<(string ManagedName, string AssemblyName), JavaPeerInfo> results)
	{
		if (!TryResolveBaseType (typeDef, index, out var baseTypeDef, out var baseTypeHandle, out var baseIndex, out var baseTypeName, out _, out _)) {
			return null;
		}

		// First try [Register] attribute
		var registerJniName = ResolveRegisterJniName (baseTypeName, baseIndex.AssemblyName);
		if (registerJniName is not null) {
			return registerJniName;
		}

		// Fall back to already-scanned results (component-attributed or hashed-package peers)
		if (results.TryGetValue ((baseTypeName, baseIndex.AssemblyName), out var basePeer)) {
			return basePeer.JavaName;
		}

		// Base type may be a Java peer without [Register] that hasn't been scanned yet
		// (scan order within an assembly is not guaranteed). Resolve it the same way
		// ScanAssembly does: check ExtendsJavaPeer and compute the auto JNI name.
		if (ExtendsJavaPeer (baseTypeHandle, baseTypeDef, baseIndex)) {
			var (jniName, _) = ComputeAutoJniNames (baseTypeDef, baseIndex);
			return jniName;
		}

		return null;
	}

	(List<string> ImplementedInterfaces, List<string> JavaCallableWrapperInterfaces) ResolveImplementedInterfaceJavaNames (
		TypeDefinition typeDef,
		AssemblyIndex index)
	{
		var interfaces = new List<ImplementedInterfaceInfo> ();
		var implementedInterfaces = new List<string> ();
		foreach (var implHandle in typeDef.GetInterfaceImplementations ()) {
			var impl = index.Reader.GetInterfaceImplementation (implHandle);
			var resolved = ResolveEntityHandle (impl.Interface, index);
			if (resolved is null) {
				continue;
			}

			var javaName = ResolveRegisterJniName (resolved.ManagedTypeName, resolved.AssemblyName);
			if (javaName is not null) {
				interfaces.Add (new ImplementedInterfaceInfo (resolved, javaName));
				implementedInterfaces.Add (javaName);
			}
		}

		var javaCallableWrapperInterfaces = new List<string> ();
		var addedJavaNames = new HashSet<string> (StringComparer.Ordinal);
		var assignabilityVisited = new HashSet<(string ManagedTypeName, string AssemblyName)> ();
		interfaces: foreach (var iface in interfaces) {
			foreach (var other in interfaces) {
				if (IsSameTypeDefinition (iface.Type, other.Type)) {
					continue;
				}

				assignabilityVisited.Clear ();
				if (IsInterfaceAssignableFrom (iface.Type, other.Type, assignabilityVisited)) {
					continue interfaces;
				}
			}

			if (addedJavaNames.Add (iface.JavaName)) {
				javaCallableWrapperInterfaces.Add (iface.JavaName);
			}
		}

		return (implementedInterfaces, javaCallableWrapperInterfaces);
	}

	bool IsInterfaceAssignableFrom (
		TypeRefData target,
		TypeRefData candidate,
		HashSet<(string ManagedTypeName, string AssemblyName)> visited)
	{
		if (IsSameTypeDefinition (target, candidate)) {
			return true;
		}

		var candidateKey = (candidate.ManagedTypeName, candidate.AssemblyName);
		if (!visited.Add (candidateKey) ||
		    !TryResolveType (candidate.ManagedTypeName, candidate.AssemblyName, out var candidateHandle, out var candidateIndex)) {
			return false;
		}

		var candidateDefinition = candidateIndex.Reader.GetTypeDefinition (candidateHandle);
		foreach (var implHandle in candidateDefinition.GetInterfaceImplementations ()) {
			var impl = candidateIndex.Reader.GetInterfaceImplementation (implHandle);
			var parent = ResolveEntityHandle (impl.Interface, candidateIndex);
			if (parent is not null && IsInterfaceAssignableFrom (target, parent, visited)) {
				return true;
			}
		}

		return false;
	}

	static bool IsSameTypeDefinition (TypeRefData left, TypeRefData right)
	{
		return string.Equals (left.ManagedTypeName, right.ManagedTypeName, StringComparison.Ordinal) &&
			string.Equals (left.AssemblyName, right.AssemblyName, StringComparison.Ordinal);
	}

	bool TryGetMethodRegisterInfo (MethodDefinition methodDef, AssemblyIndex index, out RegisterInfo? registerInfo, out ExportInfo? exportInfo)
	{
		RegisterInfo? explicitRegisterInfo = null;
		RegisterInfo? exportRegisterInfo = null;
		exportInfo = null;
		foreach (var caHandle in methodDef.GetCustomAttributes ()) {
			var ca = index.Reader.GetCustomAttribute (caHandle);
			var attrName = index.GetCustomAttributeName (ca);

			if (attrName == "RegisterAttribute" && explicitRegisterInfo is null) {
				explicitRegisterInfo = index.ParseRegisterAttribute (ca);
				continue;
			}

			if (IsExportAttribute (ca, index) && exportInfo is null) {
				(exportRegisterInfo, exportInfo) = ParseExportAttribute (ca, methodDef, index);
				continue;
			}

			if (IsExportFieldAttribute (ca, index) && exportInfo is null) {
				(exportRegisterInfo, exportInfo) = ParseExportFieldAsMethod (ca, methodDef, index);
				continue;
			}

			// JI-style constructor registration: [JniConstructorSignature("()V")]
			// Single arg = JNI signature; name is always ".ctor", connector is empty.
			if (attrName == "JniConstructorSignatureAttribute" && explicitRegisterInfo is null) {
				var value = index.DecodeAttribute (ca);
				var jniSignature = value.FixedArguments.Length > 0 ? (string?)value.FixedArguments [0].Value : null;
				if (jniSignature is not null) {
					explicitRegisterInfo = new RegisterInfo { JniName = ".ctor", Signature = jniSignature, Connector = "", DoNotGenerateAcw = false };
				}
			}
		}
		registerInfo = explicitRegisterInfo ?? exportRegisterInfo;
		return registerInfo is not null;
	}

	static RegisterInfo? TryGetPropertyRegisterInfo (PropertyDefinition propDef, AssemblyIndex index)
	{
		foreach (var caHandle in propDef.GetCustomAttributes ()) {
			var ca = index.Reader.GetCustomAttribute (caHandle);
			var attrName = index.GetCustomAttributeName (ca);

			if (attrName == "RegisterAttribute") {
				return index.ParseRegisterAttribute (ca);
			}
		}
		return null;
	}

	(RegisterInfo registerInfo, ExportInfo exportInfo) ParseExportAttribute (CustomAttribute ca, MethodDefinition methodDef, AssemblyIndex index)
	{
		var value = index.DecodeAttribute (ca);
		var managedName = index.Reader.GetString (methodDef.Name);

		// [Export("name")] or [Export] (uses method name)
		string? exportName = null;
		if (value.FixedArguments.Length > 0) {
			exportName = (string?)value.FixedArguments [0].Value;
		}

		List<string>? thrownNames = null;
		string? superArguments = null;

		// Check Named arguments
		foreach (var named in value.NamedArguments) {
			if (named.Name == "Name" && named.Value is string name) {
				exportName = name;
			} else if (named.Name == "ThrownNames" && named.Value is ImmutableArray<CustomAttributeTypedArgument<string>> names) {
				thrownNames = new List<string> (names.Length);
				foreach (var item in names) {
					if (item.Value is string s) {
						thrownNames.Add (s);
					}
				}
			} else if (named.Name == "Throws" && named.Value is ImmutableArray<CustomAttributeTypedArgument<string>> throwsTypes) {
				// Throws is `Type[]` in source, but the metadata blob serializes each
				// `typeof(X)` as a string (assembly-qualified type name) routed through
				// our CustomAttributeTypeProvider's GetTypeFromSerializedName. Resolve
				// each to its [Register]-driven JNI internal name so the runtime can
				// emit `throws` clauses on the generated Java method.
				thrownNames ??= new List<string> (throwsTypes.Length);
				foreach (var item in throwsTypes) {
					if (item.Value is string aqn) {
						var jni = ResolveTypeOfArgumentToJniName (aqn);
						if (jni is not null) {
							thrownNames.Add (jni);
						}
					}
				}
			} else if (named.Name == "SuperArgumentsString" && named.Value is string superArgs) {
				superArguments = superArgs;
			}
		}

		if (string.IsNullOrEmpty (exportName)) {
			exportName = managedName;
		}
		if (managedName == ".ctor") {
			exportName = ".ctor";
		}
		string resolvedExportName = exportName ?? throw new InvalidOperationException ("Export name should not be null at this point.");

		// Build JNI signature from method signature
		var sig = methodDef.DecodeSignature (index.TypeRefSignatureProvider, index);
		var (parameterKinds, returnKind) = GetExportParameterKinds (methodDef, index, sig.ParameterTypes.Length);
		var jniSig = BuildJniSignatureFromManaged (sig, parameterKinds, returnKind);

		return (
			new RegisterInfo { JniName = resolvedExportName, Signature = jniSig, Connector = null, DoNotGenerateAcw = false },
			new ExportInfo {
				ThrownNames = thrownNames,
				SuperArgumentsString = superArguments,
				ParameterKinds = parameterKinds,
				ReturnKind = returnKind,
			}
		);
	}

	IReadOnlyList<ExportParameterKindInfo> GetDefaultExportKinds (int parameterCount)
	{
		if (parameterCount == 0) {
			return [];
		}
		if (!defaultExportKinds.TryGetValue (parameterCount, out var kinds)) {
			kinds = new ExportParameterKindInfo [parameterCount];
			defaultExportKinds.Add (parameterCount, kinds);
		}
		return kinds;
	}

	static (IReadOnlyList<ExportParameterKindInfo> parameterKinds, ExportParameterKindInfo returnKind) GetExportParameterKinds (MethodDefinition methodDef, AssemblyIndex index, int parameterCount)
	{
		var parameterKinds = new ExportParameterKindInfo [parameterCount];
		var returnKind = ExportParameterKindInfo.Unspecified;

		foreach (var parameterHandle in methodDef.GetParameters ()) {
			var parameter = index.Reader.GetParameter (parameterHandle);
			var kind = GetExportParameterKind (parameter, index);
			if (kind == ExportParameterKindInfo.Unspecified) {
				continue;
			}

			if (parameter.SequenceNumber == 0) {
				returnKind = kind;
			} else {
				int parameterIndex = parameter.SequenceNumber - 1;
				if (parameterIndex >= 0 && parameterIndex < parameterKinds.Length) {
					parameterKinds [parameterIndex] = kind;
				}
			}
		}

		return (parameterKinds, returnKind);
	}

	static ExportParameterKindInfo GetExportParameterKind (Parameter parameter, AssemblyIndex index)
	{
		foreach (var caHandle in parameter.GetCustomAttributes ()) {
			var ca = index.Reader.GetCustomAttribute (caHandle);
			if (!IsExportParameterAttribute (ca, index)) {
				continue;
			}

			var value = index.DecodeAttribute (ca);
			if (value.FixedArguments.Length > 0) {
				return ConvertExportParameterKind (value.FixedArguments [0].Value);
			}

			foreach (var named in value.NamedArguments) {
				if (named.Name == "Kind") {
					return ConvertExportParameterKind (named.Value);
				}
			}

			return ExportParameterKindInfo.Invalid;
		}

		return ExportParameterKindInfo.Unspecified;
	}

	static ExportParameterKindInfo ConvertExportParameterKind (object? value) =>
		value is int i ? (ExportParameterKindInfo) i : ExportParameterKindInfo.Invalid;

	string BuildJniSignatureFromManaged (MethodSignature<TypeRefData> sig, IReadOnlyList<ExportParameterKindInfo> parameterKinds, ExportParameterKindInfo returnKind)
	{
		var sb = new System.Text.StringBuilder ();
		sb.Append ('(');
		for (int i = 0; i < sig.ParameterTypes.Length; i++) {
			var exportKind = i < parameterKinds.Count ? parameterKinds [i] : ExportParameterKindInfo.Unspecified;
			sb.Append (ManagedTypeToJniDescriptor (sig.ParameterTypes [i], exportKind));
		}
		sb.Append (')');
		sb.Append (ManagedTypeToJniDescriptor (sig.ReturnType, returnKind));
		return sb.ToString ();
	}

	/// <summary>
	/// Parses an [ExportField] attribute as a marshal method registration.
	/// [ExportField] methods use the managed method name as the JNI name and have
	/// a connector of "__export__".
	/// </summary>
	(RegisterInfo registerInfo, ExportInfo exportInfo) ParseExportFieldAsMethod (CustomAttribute ca, MethodDefinition methodDef, AssemblyIndex index)
	{
		var managedName = index.Reader.GetString (methodDef.Name);
		var sig = methodDef.DecodeSignature (index.TypeRefSignatureProvider, index);
		var (parameterKinds, returnKind) = GetExportParameterKinds (methodDef, index, sig.ParameterTypes.Length);
		var jniSig = BuildJniSignatureFromManaged (sig, parameterKinds, returnKind);

		return (
			new RegisterInfo { JniName = managedName, Signature = jniSig, Connector = "__export__", DoNotGenerateAcw = false },
			new ExportInfo {
				ThrownNames = null,
				SuperArgumentsString = null,
				IsField = true,
				ParameterKinds = parameterKinds,
				ReturnKind = returnKind,
			}
		);
	}

	/// <summary>
	/// Maps a managed type name to its JNI descriptor. Resolves Java-bound types
	/// via their [Register] attribute, falling back to "Ljava/lang/Object;" only
	/// for types that cannot be resolved (used by [Export] signature computation).
	/// </summary>
	string ManagedTypeToJniDescriptor (TypeRefData managedType, ExportParameterKindInfo exportKind = ExportParameterKindInfo.Unspecified)
	{
		return TryManagedTypeToJniDescriptor (managedType, exportKind, out var descriptor)
			? descriptor
			: "Ljava/lang/Object;";
	}

	bool TryManagedTypeToJniDescriptor (
		TypeRefData managedType,
		ExportParameterKindInfo exportKind,
		out string descriptor)
	{
		if (exportKind != ExportParameterKindInfo.Unspecified) {
			return TryGetExportParameterDescriptor (managedType, exportKind, out descriptor);
		}

		if (managedType.ManagedTypeName.EndsWith ("[]", StringComparison.Ordinal)) {
			var elementType = managedType with {
				ManagedTypeName = managedType.ManagedTypeName.Substring (0, managedType.ManagedTypeName.Length - 2),
			};
			if (TryManagedTypeToJniDescriptor (elementType, ExportParameterKindInfo.Unspecified, out var elementDescriptor)) {
				descriptor = $"[{elementDescriptor}";
				return true;
			}
			descriptor = "";
			return false;
		}

		if (IsAndroidGraphicsColor (managedType)) {
			descriptor = "I";
			return true;
		}

		var primitive = TryGetPrimitiveJniDescriptor (managedType.ManagedTypeName);
		if (primitive is not null &&
		    IsSpecialManagedType (
			    managedType,
			    managedType.ManagedTypeName,
			    "System.Runtime",
			    "System.Private.CoreLib",
			    "mscorlib")) {
			descriptor = primitive;
			return true;
		}

		// Try to resolve as a Java peer type with [Register]
		var resolved = TryResolveJniObjectDescriptor (managedType);
		if (resolved is not null) {
			descriptor = resolved;
			return true;
		}

		// Well-known interface types that legacy CallbackCode mapped explicitly
		// to their canonical Java type. ICharSequence is in Mono.Android but is
		// not annotated with [Register]; the non-generic collection interfaces
		// live in System.Collections (no Java peer at all) and are wrapped at
		// runtime by JavaList/JavaDictionary/JavaCollection.
		var wellKnown = managedType.ManagedTypeName switch {
			"Java.Lang.ICharSequence" when IsSpecialManagedType (
				managedType,
				"Java.Lang.ICharSequence",
				"Mono.Android") =>
				"Ljava/lang/CharSequence;",
			"System.Collections.IList" when IsSpecialManagedType (
				managedType,
				"System.Collections.IList",
				"System.Runtime",
				"System.Collections.NonGeneric",
				"System.Private.CoreLib",
				"mscorlib") =>
				"Ljava/util/List;",
			"System.Collections.IDictionary" when IsSpecialManagedType (
				managedType,
				"System.Collections.IDictionary",
				"System.Runtime",
				"System.Collections.NonGeneric",
				"System.Private.CoreLib",
				"mscorlib") =>
				"Ljava/util/Map;",
			"System.Collections.ICollection" when IsSpecialManagedType (
				managedType,
				"System.Collections.ICollection",
				"System.Runtime",
				"System.Collections.NonGeneric",
				"System.Private.CoreLib",
				"mscorlib") =>
				"Ljava/util/Collection;",
			_ => null,
		};
		if (wellKnown is not null) {
			descriptor = wellKnown;
			return true;
		}

		// Enum parameters use their underlying primitive JNI ABI (matches legacy
		// CallbackCode behavior).
		var enumDescriptor = TryResolveEnumUnderlyingDescriptor (managedType.ManagedTypeName, managedType.AssemblyName);
		if (enumDescriptor is not null) {
			descriptor = enumDescriptor;
			return true;
		}

		descriptor = "";
		return false;
	}

	bool TryGetExportParameterDescriptor (
		TypeRefData managedType,
		ExportParameterKindInfo exportKind,
		out string descriptor)
	{
		descriptor = exportKind switch {
			ExportParameterKindInfo.InputStream when IsSpecialManagedType (managedType, "System.IO.Stream", "System.Runtime", "System.Private.CoreLib") =>
				"Ljava/io/InputStream;",
			ExportParameterKindInfo.OutputStream when IsSpecialManagedType (managedType, "System.IO.Stream", "System.Runtime", "System.Private.CoreLib") =>
				"Ljava/io/OutputStream;",
			ExportParameterKindInfo.XmlPullParser when IsSpecialManagedType (
				managedType,
				"System.Xml.XmlReader",
				"System.Xml.ReaderWriter",
				"System.Private.Xml") =>
				"Lorg/xmlpull/v1/XmlPullParser;",
			ExportParameterKindInfo.XmlResourceParser when IsSpecialManagedType (
				managedType,
				"System.Xml.XmlReader",
				"System.Xml.ReaderWriter",
				"System.Private.Xml") =>
				"Landroid/content/res/XmlResourceParser;",
			_ => "",
		};
		return descriptor.Length > 0;
	}

	bool IsSpecialManagedType (TypeRefData managedType, string managedTypeName, params ReadOnlySpan<string> assemblyNames)
	{
		if (!string.Equals (managedType.ManagedTypeName, managedTypeName, StringComparison.Ordinal)) {
			return false;
		}
		if (assemblyNames.Contains (managedType.AssemblyName, StringComparer.Ordinal)) {
			return true;
		}
		return TryResolveType (managedTypeName, managedType.AssemblyName, out _, out var resolvedIndex) &&
			assemblyNames.Contains (resolvedIndex.MetadataAssemblyName, StringComparer.Ordinal);
	}

	bool IsAndroidGraphicsColor (TypeRefData managedType)
		=> IsSpecialManagedType (managedType, "Android.Graphics.Color", "Mono.Android");

	/// <summary>
	/// Returns the JNI descriptor for primitive types and System.String.
	/// Returns null for all other types.
	/// </summary>
	static string? TryGetPrimitiveJniDescriptor (string managedType)
	{
		return managedType switch {
			"System.Void" => "V",
			"System.Boolean" => "Z",
			"System.Byte" => "B",
			"System.SByte" => "B",
			"System.Char" => "C",
			"System.Int16" => "S",
			"System.UInt16" => "S",
			"System.Int32" => "I",
			"System.UInt32" => "I",
			"System.Int64" => "J",
			"System.UInt64" => "J",
			"System.Single" => "F",
			"System.Double" => "D",
			"System.String" => "Ljava/lang/String;",
			_ => null,
		};
	}

	string? TryGetPrimitiveJniDescriptor (TypeRefData managedType)
	{
		var descriptor = TryGetPrimitiveJniDescriptor (managedType.ManagedTypeName);
		return descriptor is not null &&
			IsSpecialManagedType (
				managedType,
				managedType.ManagedTypeName,
				"System.Runtime",
				"System.Private.CoreLib",
				"mscorlib",
				"netstandard")
			? descriptor
			: null;
	}

	ActivationCtorInfo? ResolveActivationCtor (string typeName, TypeDefinition typeDef, AssemblyIndex index, TypeRefData? currentTypeRef = null)
	{
		var cacheKey = (currentTypeRef?.DisplayName ?? typeName, index.AssemblyName);
		if (activationCtorCache.TryGetValue (cacheKey, out var cached)) {
			RecordDependency (index.AssemblyName);
			return cached;
		}

		using var dependencyOwner = EnterDependencyOwner (index.AssemblyName);
		// Check this type's constructors
		var ownCtor = FindActivationCtorOnType (typeDef, index);
		if (ownCtor is not null) {
			var info = new ActivationCtorInfo {
				DeclaringTypeName = typeName,
				DeclaringAssemblyName = index.AssemblyName,
				DeclaringType = new TypeRefData {
					ManagedTypeName = typeName,
					AssemblyName = index.AssemblyName,
				},
				Style = ownCtor.Value,
			};
			if (currentTypeRef is not null) {
				info = info with {
					DeclaringType = currentTypeRef,
				};
			}
			activationCtorCache [cacheKey] = info;
			return info;
		}

		// Walk base type hierarchy
		var baseInfo = GetBaseTypeInfo (typeDef, index);
		if (baseInfo is not null) {
			baseInfo = currentTypeRef is null ? baseInfo : SubstituteGenericArguments (baseInfo, currentTypeRef);
			var baseTypeName = baseInfo.ManagedTypeName;
			var baseAssemblyName = baseInfo.AssemblyName;
			if (TryResolveType (baseTypeName, baseAssemblyName, out var baseHandle, out var baseIndex)) {
				var baseTypeDef = baseIndex.Reader.GetTypeDefinition (baseHandle);
				var result = ResolveActivationCtor (baseTypeName, baseTypeDef, baseIndex, baseInfo);
				if (result is not null) {
					activationCtorCache [cacheKey] = result;
				}
				return result;
			}
		}

		return null;
	}

	ActivationCtorStyle? FindActivationCtorOnType (TypeDefinition typeDef, AssemblyIndex index)
	{
		foreach (var methodHandle in typeDef.GetMethods ()) {
			var method = index.Reader.GetMethodDefinition (methodHandle);
			if (!index.Reader.StringComparer.Equals (method.Name, ".ctor") ||
			    (method.Attributes & MethodAttributes.Static) != 0) {
				continue;
			}

			var sig = method.DecodeSignature (index.TypeRefSignatureProvider, index);
			var style = GetActivationConstructorStyle (sig.ParameterTypes);
			if (style is not null) {
				return style;
			}
		}

		return null;
	}

	/// <summary>
	/// Resolves a TypeSpecificationHandle (generic instantiation) to the underlying
	/// type's (fullName, assemblyName) by reading the raw signature blob.
	/// </summary>
	TypeRefData? ResolveTypeSpecification (TypeSpecificationHandle specHandle, AssemblyIndex index)
	{
		var typeSpec = index.Reader.GetTypeSpecification (specHandle);
		return typeSpec.DecodeSignature (index.TypeRefSignatureProvider, index);
	}

	/// <summary>
	/// Resolves an EntityHandle (TypeDef, TypeRef, or TypeSpec) to (typeName, assemblyName).
	/// Shared by base type resolution, interface resolution, and any handle-to-name lookup.
	/// </summary>
	TypeRefData? ResolveEntityHandle (EntityHandle handle, AssemblyIndex index)
	{
		switch (handle.Kind) {
		case HandleKind.TypeDefinition:
			return index.GetTypeRef ((TypeDefinitionHandle)handle, rawTypeKind: 0);
		case HandleKind.TypeReference:
			return index.GetTypeRef ((TypeReferenceHandle)handle, rawTypeKind: 0);
		case HandleKind.TypeSpecification:
			return ResolveTypeSpecification ((TypeSpecificationHandle)handle, index);
		default:
			return null;
		}
	}

	TypeRefData? GetBaseTypeInfo (TypeDefinition typeDef, AssemblyIndex index)
	{
		return typeDef.BaseType.IsNil ? null : ResolveEntityHandle (typeDef.BaseType, index);
	}

	string? TryFindInvokerTypeName (string typeName, TypeDefinitionHandle typeHandle, AssemblyIndex index)
	{
		if (index.RegisterInfoByType.TryGetValue (typeHandle, out var registerInfo)) {
			var explicitInvokerTypeName = registerInfo.InvokerTypeName;
			if (explicitInvokerTypeName is { Length: > 0 }) {
				return TryGetSameAssemblyTypeName (explicitInvokerTypeName, index.AssemblyName);
			}
		}

		// First, check the [Register] attribute's connector arg (3rd arg).
		// In real Mono.Android, interfaces have [Register("jni/name", "", "InvokerTypeName, Assembly")]
		// where the connector contains the assembly-qualified invoker type name.
		if (registerInfo is not null && registerInfo.Connector is not null) {
			var connector = registerInfo.Connector;
			if (connector.Length > 0) {
				return TryGetSameAssemblyTypeName (connector, index.AssemblyName);
			}
		}

		// Fallback: convention-based lookup — invoker type is TypeName + "Invoker"
		var invokerName = $"{typeName}Invoker";
		if (index.TypesByFullName.ContainsKey (invokerName)) {
			return invokerName;
		}
		return null;
	}

	static string? TryGetSameAssemblyTypeName (string value, string defaultAssemblyName)
	{
		var commaIndex = value.IndexOf (',');
		if (commaIndex < 0) {
			return value.Trim ().Replace ('/', '+');
		}

		var qualifiedName = value.AsSpan ();
		var remainder = qualifiedName [(commaIndex + 1)..].Trim ();
		var nextCommaIndex = remainder.IndexOf (',');
		var assemblyName = nextCommaIndex < 0 ? remainder : remainder [..nextCommaIndex].Trim ();
		return assemblyName.Equals (defaultAssemblyName, StringComparison.Ordinal)
			? NormalizeConnectorManagedTypeName (qualifiedName [..commaIndex])
			: null;
	}

	static string NormalizeConnectorManagedTypeName (ReadOnlySpan<char> managedTypeName)
	{
		var typeName = managedTypeName.Trim ();
		return string.Create (typeName.Length, typeName, static (destination, name) =>
			name.Replace (destination, '/', '+'));
	}

	/// <summary>
	/// Resolve the activation ctor on a known invoker type in its target assembly.
	/// Used for interface peers, whose own type definition has no constructors.
	/// </summary>
	ActivationCtorInfo? TryResolveActivationCtorOnInvoker (string invokerTypeName, AssemblyIndex index)
	{
		if (!index.TypesByFullName.TryGetValue (invokerTypeName, out var invokerHandle)) {
			return null;
		}
		var invokerDef = index.Reader.GetTypeDefinition (invokerHandle);
		return ResolveActivationCtor (invokerTypeName, invokerDef, index);
	}

	public void Dispose ()
	{
		foreach (var index in createdIndexes) {
			index.Dispose ();
		}
		createdIndexes.Clear ();
		assemblySlots.Clear ();
	}

	readonly Dictionary<(string AssemblyName, int TypeRow), bool> extendsJavaPeerCache = new ();

	const string IJavaObjectFullName = "Android.Runtime.IJavaObject";

	readonly Dictionary<(string AssemblyName, int TypeRow), bool> implementsIJavaObjectCache = new ();

	static bool IsValueType (MetadataReader reader, TypeDefinition typeDef)
	{
		if (typeDef.BaseType.Kind != HandleKind.TypeReference) {
			return false;
		}
		var baseType = reader.GetTypeReference ((TypeReferenceHandle) typeDef.BaseType);
		return reader.StringComparer.Equals (baseType.Namespace, "System") && reader.StringComparer.Equals (baseType.Name, "ValueType");
	}

	/// <summary>
	/// Determines whether a type is a "custom" Java object: a managed class that implements
	/// Android.Runtime.IJavaObject but does not derive from a Java peer (Java.Lang.Object /
	/// Java.Lang.Throwable). Such types cannot be marshaled and produce XA4212. Interfaces and
	/// System.Exception subclasses are excluded, matching the legacy XAJavaTypeScanner.
	/// </summary>
	bool IsCustomJavaObject (TypeDefinitionHandle typeHandle, TypeDefinition typeDef, AssemblyIndex index)
	{
		if ((typeDef.Attributes & TypeAttributes.Interface) != 0) {
			return false;
		}
		if (!ImplementsIJavaObject (typeHandle, typeDef, index)) {
			return false;
		}
		if (IsSubclassOfSystemException (typeDef, index)) {
			return false;
		}
		return true;
	}

	/// <summary>
	/// Check whether a type implements Android.Runtime.IJavaObject, directly or through an
	/// interface that extends it, or via a base class. Results are cached; false-before-recurse
	/// prevents cycles.
	/// </summary>
	bool ImplementsIJavaObject (TypeDefinitionHandle typeHandle, TypeDefinition typeDef, AssemblyIndex index)
	{
		var key = (index.AssemblyName, MetadataTokens.GetRowNumber (typeHandle));

		if (implementsIJavaObjectCache.TryGetValue (key, out var cached)) {
			RecordDependency (index.AssemblyName);
			return cached;
		}

		using var dependencyOwner = EnterDependencyOwner (index.AssemblyName);

		// Mark as false to prevent cycles, then compute
		implementsIJavaObjectCache [key] = false;

		foreach (var implHandle in typeDef.GetInterfaceImplementations ()) {
			var impl = index.Reader.GetInterfaceImplementation (implHandle);
			var resolved = ResolveEntityHandle (impl.Interface, index);
			if (resolved is null) {
				continue;
			}

			if (resolved.ManagedTypeName == IJavaObjectFullName) {
				implementsIJavaObjectCache [key] = true;
				return true;
			}

			// Recurse into the interface's own base interfaces
			if (TryResolveType (resolved.ManagedTypeName, resolved.AssemblyName, out var ifaceHandle, out var ifaceIndex)) {
				var ifaceDef = ifaceIndex.Reader.GetTypeDefinition (ifaceHandle);
				if (ImplementsIJavaObject (ifaceHandle, ifaceDef, ifaceIndex)) {
					implementsIJavaObjectCache [key] = true;
					return true;
				}
			}
		}

		// Walk the base class chain
		var baseInfo = GetBaseTypeInfo (typeDef, index);
		if (baseInfo is not null &&
		    TryResolveType (baseInfo.ManagedTypeName, baseInfo.AssemblyName, out var baseHandle, out var baseIndex)) {
			var baseDef = baseIndex.Reader.GetTypeDefinition (baseHandle);
			if (ImplementsIJavaObject (baseHandle, baseDef, baseIndex)) {
				implementsIJavaObjectCache [key] = true;
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Walk the base type chain to determine whether the type derives from System.Exception.
	/// </summary>
	bool IsSubclassOfSystemException (TypeDefinition typeDef, AssemblyIndex index)
	{
		var baseInfo = GetBaseTypeInfo (typeDef, index);
		int guard = 0;
		while (baseInfo is not null && guard++ < 256) {
			if (baseInfo.ManagedTypeName == "System.Exception") {
				return true;
			}
			if (!TryResolveType (baseInfo.ManagedTypeName, baseInfo.AssemblyName, out var baseHandle, out var baseIndex)) {
				return false;
			}
			var baseDef = baseIndex.Reader.GetTypeDefinition (baseHandle);
			baseInfo = GetBaseTypeInfo (baseDef, baseIndex);
		}
		return false;
	}

	/// <summary>
	/// Check if a type extends a known Java peer (has [Register] or component attribute)
	/// by walking the base type chain. Results are cached; false-before-recurse prevents cycles.
	/// </summary>
	bool ExtendsJavaPeer (TypeDefinitionHandle typeHandle, TypeDefinition typeDef, AssemblyIndex index)
	{
		var key = (index.AssemblyName, MetadataTokens.GetRowNumber (typeHandle));

		if (extendsJavaPeerCache.TryGetValue (key, out var cached)) {
			RecordDependency (index.AssemblyName);
			return cached;
		}

		using var dependencyOwner = EnterDependencyOwner (index.AssemblyName);

		// Mark as false to prevent cycles, then compute
		extendsJavaPeerCache [key] = false;

		var baseInfo = GetBaseTypeInfo (typeDef, index);
		if (baseInfo is null) {
			return false;
		}

		var baseTypeName = baseInfo.ManagedTypeName;
		var baseAssemblyName = baseInfo.AssemblyName;

		if (!TryResolveType (baseTypeName, baseAssemblyName, out var baseHandle, out var baseIndex)) {
			return false;
		}

		// Direct hit: base has [Register] or component attribute
		if (baseIndex.RegisterInfoByType.ContainsKey (baseHandle)) {
			extendsJavaPeerCache [key] = true;
			return true;
		}
		if (baseIndex.AttributesByType.ContainsKey (baseHandle)) {
			extendsJavaPeerCache [key] = true;
			return true;
		}

		// Recurse up the hierarchy
		var baseDef = baseIndex.Reader.GetTypeDefinition (baseHandle);
		var result = ExtendsJavaPeer (baseHandle, baseDef, baseIndex);
		extendsJavaPeerCache [key] = result;
		return result;
	}

	/// <summary>
	/// Compute both JNI name and compat JNI name for a type without [Register] or component Name.
	/// JNI name uses the selected package naming policy hash for "namespace:assemblyName".
	/// Compat JNI name uses the raw managed namespace (lowercased).
	/// If a declaring type has [Register], its JNI name is used as prefix for both.
	/// Generic backticks are replaced with _.
	/// </summary>
	(string jniName, string compatJniName) ComputeAutoJniNames (TypeDefinition typeDef, AssemblyIndex index)
	{
		var (typeName, parentJniName, ns) = ComputeTypeNameParts (typeDef, index);

		if (parentJniName is not null) {
			var name = $"{parentJniName}_{typeName}";
			return (name, name);
		}

		var packageName = GetHashedPackageName (ns, index.AssemblyName);
		var jniName = $"{packageName}/{typeName}";

		string compatName = ns.Length == 0
			? typeName
			: $"{ns.ToLowerInvariant ().Replace ('.', '/')}/{typeName}";

		return (jniName, compatName);
	}

	/// <summary>
	/// Builds the type name part (handling nesting) and returns either a parent's
	/// registered JNI name or the outermost namespace.
	/// Matches JavaNativeTypeManager.ToJniName behavior: walks up declaring types
	/// and if a parent has [Register] or a component attribute JNI name, uses that
	/// as prefix instead of computing hashed package names from the namespace.
	/// </summary>
	static (string typeName, string? parentJniName, string ns) ComputeTypeNameParts (TypeDefinition typeDef, AssemblyIndex index)
	{
		var firstName = index.Reader.GetString (typeDef.Name).Replace ('`', '_');

		// Fast path: non-nested types (the vast majority)
		if (!typeDef.IsNested) {
			return (firstName, null, index.Reader.GetString (typeDef.Namespace));
		}

		// Nested type: walk up declaring types, collecting name parts
		var nameParts = new List<string> (4) { firstName };
		var current = typeDef;
		string? parentJniName = null;

		do {
			var parentHandle = current.GetDeclaringType ();
			current = index.Reader.GetTypeDefinition (parentHandle);

			// Check if the parent has a registered JNI name
			if (index.RegisterInfoByType.TryGetValue (parentHandle, out var parentRegister) && !string.IsNullOrEmpty (parentRegister.JniName)) {
				parentJniName = parentRegister.JniName;
				break;
			}
			if (index.AttributesByType.TryGetValue (parentHandle, out var parentAttr) && parentAttr.JniName is not null) {
				parentJniName = parentAttr.JniName;
				break;
			}

			nameParts.Add (index.Reader.GetString (current.Name).Replace ('`', '_'));
		} while (current.IsNested);

		nameParts.Reverse ();
		var typeName = string.Join ("_", nameParts);
		var ns = index.Reader.GetString (current.Namespace);

		return (typeName, parentJniName, ns);
	}

	/// <summary>
	/// Derives the native callback method name from a <c>[Register]</c> attribute's Connector field.
	/// <para>
	/// A legacy connector names the <c>Get*Handler</c> connector method, either bare
	/// (<c>"GetOnCreate_Landroid_os_Bundle_Handler"</c>) or with a type qualifier
	/// (<c>"GetOnClick_Landroid_view_View_Handler:Android.Views.View/IOnClickListenerInvoker, Mono.Android, …"</c>),
	/// and the callback name is recovered by rewriting <c>Get…Handler</c> to <c>n_…</c>.
	/// </para>
	/// <para>
	/// An assembly using the <see cref="JavaPeerCallbackFormatAttribute" /> version 2 format has no
	/// connector method for a callback which became <c>[UnmanagedCallersOnly]</c>; there is nothing
	/// left to derive a name from, because the callback name no longer encodes the Java signature.
	/// Such a connector therefore stores the callback name itself, keeping any type qualifier:
	/// <c>"n_OnClick_1:Android.Views.View/IOnClickListenerInvoker, Mono.Android, …"</c>.  The
	/// leading <c>n_</c> is what distinguishes the two forms — no legacy connector method name can
	/// begin with it, since they all begin with <c>Get</c>.
	/// </para>
	/// Falls back to <c>"n_{managedName}"</c> when the Connector doesn't follow either pattern.
	/// </summary>
	static string GetNativeCallbackName (string? connector, string managedName, bool isConstructor)
	{
		if (isConstructor) {
			return "n_ctor";
		}

		if (connector is not null) {
			// Strip the optional type qualifier after ':'
			int colonIndex = connector.IndexOf (':');
			var handlerName = colonIndex >= 0 ? connector.AsSpan (0, colonIndex) : connector.AsSpan ();

			if (handlerName.StartsWith ("n_", StringComparison.Ordinal)) {
				return handlerName.ToString ();
			}

			if (handlerName.StartsWith ("Get", StringComparison.Ordinal)
				&& handlerName.EndsWith ("Handler", StringComparison.Ordinal)) {
				return string.Concat ("n_".AsSpan (), handlerName.Slice ("Get".Length, handlerName.Length - "Get".Length - "Handler".Length));
			}
		}

		return $"n_{managedName}";
	}

	/// <summary>
	/// Parses the type qualifier from a Connector string.
	/// Connector format is either assembly-qualified:
	/// <c>"GetOnClickHandler:Android.Views.View/IOnClickListenerInvoker, Mono.Android, Version=…"</c>
	/// or type-only: <c>"GetOnClickHandler:Android.Views.IOnClickListenerInvoker"</c>.
	/// Extracts the managed type name (converting <c>/</c> → <c>+</c> for nested types) and assembly name (if present).
	/// </summary>
	static void ParseConnectorDeclaringType (string? connector, out string declaringTypeName, out string declaringAssemblyName)
	{
		declaringTypeName = "";
		declaringAssemblyName = "";

		if (connector is null) {
			return;
		}

		int colonIndex = connector.IndexOf (':');
		if (colonIndex < 0) {
			return;
		}

		// After ':' is typically "TypeName, AssemblyName, Version=…" (assembly-qualified name),
		// but some connectors only provide "TypeName" without an assembly.
		var typeQualified = connector.AsSpan (colonIndex + 1);
		int commaIndex = typeQualified.IndexOf (',');

		if (commaIndex < 0) {
			// No assembly information; treat the whole segment as the type name
			declaringTypeName = NormalizeConnectorManagedTypeName (typeQualified);
			return;
		}

		declaringTypeName = NormalizeConnectorManagedTypeName (typeQualified [..commaIndex]);
		var rest = typeQualified [(commaIndex + 1)..].Trim ();
		int nextComma = rest.IndexOf (',');
		declaringAssemblyName = (nextComma >= 0 ? rest [..nextComma].Trim () : rest).ToString ();
	}

	string GetHashedPackageName (string ns, string assemblyName)
	{
		// Only Mono.Android preserves the namespace directly
		if (assemblyName == "Mono.Android") {
			return ns.ToLowerInvariant ().Replace ('.', '/');
		}

		return packageNamingPolicy switch {
			HashedPackageNamingPolicy.LowercaseCrc64 => "crc64" + ScannerHashingHelper.ToLegacyCrc64 (ns, assemblyName),
			HashedPackageNamingPolicy.Crc64 => "scrc64" + ScannerHashingHelper.ToCrc64 (ns, assemblyName),
			_ => throw new InvalidOperationException ($"Unsupported package naming policy: {packageNamingPolicy}"),
		};
	}

	static HashedPackageNamingPolicy ParsePackageNamingPolicy (string? packageNamingPolicy)
	{
		if (packageNamingPolicy.IsNullOrEmpty ()) {
			return HashedPackageNamingPolicy.Crc64;
		}
		if (string.Equals (packageNamingPolicy, "Crc64", StringComparison.OrdinalIgnoreCase)) {
			return HashedPackageNamingPolicy.Crc64;
		}
		if (string.Equals (packageNamingPolicy, "LowercaseCrc64", StringComparison.OrdinalIgnoreCase)) {
			return HashedPackageNamingPolicy.LowercaseCrc64;
		}
		throw new ArgumentException ($"Unsupported AndroidPackageNamingPolicy value '{packageNamingPolicy}' for trimmable typemap. Supported values are 'Crc64' and 'LowercaseCrc64'.", nameof (packageNamingPolicy));
	}

	static string ExtractNamespace (string fullName)
	{
		// Strip nested type suffix (e.g., "My.Namespace.Outer+Inner" → "My.Namespace.Outer")
		int plusIndex = fullName.IndexOf ('+');
		var nameForNamespace = plusIndex >= 0 ? fullName.AsSpan (0, plusIndex) : fullName.AsSpan ();
		int lastDot = nameForNamespace.LastIndexOf ('.');
		return lastDot >= 0 ? nameForNamespace [..lastDot].ToString () : "";
	}

	static string ExtractShortName (string fullName)
	{
		var span = fullName.AsSpan ();
		int lastDot = span.LastIndexOf ('.');
		var typePart = lastDot >= 0 ? span.Slice (lastDot + 1) : span;
		int lastPlus = typePart.LastIndexOf ('+');
		return (lastPlus >= 0 ? typePart.Slice (lastPlus + 1) : typePart).ToString ();
	}

	List<JavaConstructorInfo> BuildJavaConstructors (List<MarshalMethodInfo> marshalMethods, TypeDefinition typeDef, AssemblyIndex index)
	{
		var ctors = new List<JavaConstructorInfo> ();
		List<PublicConstructorInfo>? publicConstructors = null;
		int ctorIndex = 0;
		foreach (var mm in marshalMethods) {
			if (!mm.IsConstructor) {
				continue;
			}
			// Try to find a managed ctor whose signature matches the JNI ctor.
			// Unsupported managed parameter shapes fail in model building for [Export]
			// constructors; non-[Export] registrations keep the legacy activation fallback.
			publicConstructors ??= GetSupportedPublicConstructors (typeDef, index);
			var managedParams = TryGetMatchingPublicConstructorParameterTypes (
				publicConstructors,
				mm.JniSignature,
				mm.ManagedParameterExportKinds);
			ctors.Add (new JavaConstructorInfo {
				JniSignature = mm.JniSignature,
				ConstructorIndex = ctorIndex,
				SuperArgumentsString = mm.SuperArgumentsString,
				ThrownNames = mm.ThrownNames,
				HasMatchingManagedCtor = managedParams != null,
				ManagedParameterTypes = managedParams ?? [],
				Annotations = mm.Annotations,
				ManagedParameterExportKinds = mm.ManagedParameterExportKinds,
			});
			ctorIndex++;
		}
		return ctors;
	}

	List<PublicConstructorInfo> GetSupportedPublicConstructors (TypeDefinition typeDef, AssemblyIndex index)
	{
		var constructors = new List<PublicConstructorInfo> ();
		constructors: foreach (var methodHandle in typeDef.GetMethods ()) {
			var methodDef = index.Reader.GetMethodDefinition (methodHandle);
			if ((methodDef.Attributes & MethodAttributes.Static) != 0 ||
			    (methodDef.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public ||
			    !index.Reader.StringComparer.Equals (methodDef.Name, ".ctor")) {
				continue;
			}

			var sig = methodDef.DecodeSignature (index.TypeRefSignatureProvider, genericContext: index);
			foreach (var parameter in sig.ParameterTypes) {
				if (IsOwnedByConstructorDiagnostics (parameter)) {
					continue constructors;
				}
			}
			var signature = new StringBuilder ();
			signature.Append ('(');
			foreach (var parameter in sig.ParameterTypes) {
				signature.Append (ManagedTypeToJniDescriptor (parameter));
			}
			signature.Append (')');
			var parameterTypes = ImmutableArray.CreateBuilder<TypeRefData> (sig.ParameterTypes.Length);
			foreach (var parameter in sig.ParameterTypes) {
				parameterTypes.Add (EnrichTypeRefWithAndroidGraphicsColorInfo (parameter));
			}
			constructors.Add (new (parameterTypes.MoveToImmutable (), signature.ToString ()));
		}
		return constructors;
	}

	IReadOnlyList<ConstructorDiagnosticInfo> AnalyzeConstructorDiagnostics (
		TypeDefinition typeDef,
		AssemblyIndex index,
		IReadOnlyList<MarshalMethodInfo> marshalMethods,
		HashSet<MethodDefinitionHandle> rejectedExportConstructors)
	{
		var diagnostics = new List<ConstructorDiagnosticInfo> ();
		var signatures = new Dictionary<string, IReadOnlyList<TypeRefData>> (StringComparer.Ordinal);
		var reportedAmbiguousSignatures = new HashSet<string> (StringComparer.Ordinal);
		var baseConstructors = CollectBaseRegisteredCtors (typeDef, index);

		foreach (var methodHandle in typeDef.GetMethods ()) {
			var methodDef = index.Reader.GetMethodDefinition (methodHandle);
			if ((methodDef.Attributes & MethodAttributes.Static) != 0 ||
			    index.Reader.GetString (methodDef.Name) != ".ctor") {
				continue;
			}
			if (rejectedExportConstructors.Contains (methodHandle)) {
				continue;
			}

			bool hasExplicitRegistration = TryGetMethodRegisterInfo (methodDef, index, out var registerInfo, out var exportInfo);
			if ((methodDef.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public &&
			    !hasExplicitRegistration) {
				continue;
			}

			var signature = methodDef.DecodeSignature (index.TypeRefSignatureProvider, index);
			if (IsActivationConstructor (signature.ParameterTypes)) {
				continue;
			}
			string jniSignature;
			string unsupportedParameterType;
			if (registerInfo?.Signature is string registeredSignature) {
				if (exportInfo is not null &&
				    !TryValidateConstructorParameterShapes (signature.ParameterTypes, out unsupportedParameterType)) {
					diagnostics.Add (new ConstructorDiagnosticInfo {
						Kind = ConstructorDiagnosticKind.UnsupportedParameterType,
						Detail = unsupportedParameterType,
					});
					continue;
				}
				jniSignature = registeredSignature;
			} else if (!TryBuildConstructorJniSignature (signature.ParameterTypes, out jniSignature, out _)) {
				// Legacy JCW generation silently skips ordinary constructors whose
				// managed parameters cannot be represented in Java.
				continue;
			}

			if (signatures.TryGetValue (jniSignature, out var existingManagedSignature) &&
			    !existingManagedSignature.SequenceEqual (signature.ParameterTypes) &&
			    reportedAmbiguousSignatures.Add (jniSignature)) {
				diagnostics.Add (new ConstructorDiagnosticInfo {
					Kind = ConstructorDiagnosticKind.AmbiguousJniSignature,
					Detail = jniSignature,
				});
			} else {
				signatures [jniSignature] = signature.ParameterTypes;
			}

			if (exportInfo?.SuperArgumentsString is string superArgumentsString &&
			    superArgumentsString.Length > 0) {
				continue;
			}

			string forwardedBaseSignature = exportInfo?.SuperArgumentsString == "" ? "()V" : jniSignature;
			bool hasCompatibleBaseConstructor = baseConstructors.Any (baseCtor =>
				baseCtor.RegisterInfo.Signature is string baseJniSignature
					? baseJniSignature == forwardedBaseSignature
					: HaveIdenticalParameterTypes (methodDef, index, baseCtor.Method, baseCtor.Index, baseCtor.DeclaringType));
			if (hasExplicitRegistration &&
			    baseConstructors.Count > 0 &&
			    !hasCompatibleBaseConstructor) {
				diagnostics.Add (new ConstructorDiagnosticInfo {
					Kind = ConstructorDiagnosticKind.MissingBaseConstructor,
					Detail = jniSignature,
				});
			}
		}

		foreach (var constructor in marshalMethods.Where (m => m.IsConstructor && m.SuperArgumentsString is not null)) {
			if (!HasValidSuperArgumentReferences (constructor.SuperArgumentsString ?? "", JniSignatureHelper.ParseParameters (constructor.JniSignature).Count)) {
				diagnostics.Add (new ConstructorDiagnosticInfo {
					Kind = ConstructorDiagnosticKind.InvalidSuperArgumentsString,
					Detail = constructor.SuperArgumentsString ?? "",
				});
			}
		}

		return diagnostics;
	}

	bool TryBuildConstructorJniSignature (
		IReadOnlyList<TypeRefData> parameterTypes,
		out string jniSignature,
		out string unsupportedParameterType)
	{
		if (!TryValidateConstructorParameterShapes (parameterTypes, out unsupportedParameterType)) {
			jniSignature = "";
			return false;
		}

		var descriptors = new List<string> (parameterTypes.Count);
		foreach (var parameterType in parameterTypes) {
			var descriptor = TryGetConstructorJniDescriptor (parameterType);
			if (descriptor is null) {
				jniSignature = "";
				unsupportedParameterType = parameterType.DisplayName;
				return false;
			}
			descriptors.Add (descriptor);
		}

		jniSignature = $"({string.Join ("", descriptors)})V";
		unsupportedParameterType = "";
		return true;
	}

	static bool TryValidateConstructorParameterShapes (
		IReadOnlyList<TypeRefData> parameterTypes,
		out string unsupportedParameterType)
	{
		foreach (var parameterType in parameterTypes) {
			if (IsOwnedByConstructorDiagnostics (parameterType)) {
				unsupportedParameterType = parameterType.DisplayName;
				return false;
			}
		}

		unsupportedParameterType = "";
		return true;
	}

	string? TryGetConstructorJniDescriptor (TypeRefData parameterType)
	{
		if (parameterType.ManagedTypeName.EndsWith ("[]", StringComparison.Ordinal)) {
			var elementType = parameterType with {
				ManagedTypeName = parameterType.ManagedTypeName.Substring (0, parameterType.ManagedTypeName.Length - 2),
			};
			var elementDescriptor = TryGetConstructorJniDescriptor (elementType);
			return elementDescriptor is null ? null : $"[{elementDescriptor}";
		}

		if (IsAndroidGraphicsColor (parameterType)) {
			return "I";
		}

		var primitiveDescriptor = TryGetPrimitiveJniDescriptor (parameterType);
		if (primitiveDescriptor is not null) {
			return primitiveDescriptor;
		}

		var enumDescriptor = TryResolveEnumUnderlyingDescriptor (parameterType.ManagedTypeName, parameterType.AssemblyName);
		if (enumDescriptor is not null) {
			return enumDescriptor;
		}

		return TryResolveJniObjectDescriptor (parameterType);
	}

	bool IsActivationConstructor (IReadOnlyList<TypeRefData> parameterTypes)
		=> GetActivationConstructorStyle (parameterTypes) is not null;

	ActivationCtorStyle? GetActivationConstructorStyle (IReadOnlyList<TypeRefData> parameterTypes)
	{
		if (parameterTypes.Count != 2) {
			return null;
		}

		bool isJniObjectReference = parameterTypes [0].ManagedTypeName is
			"Java.Interop.JniObjectReference" or "Java.Interop.JniObjectReference&";
		var jniObjectReference = parameterTypes [0] with {
			ManagedTypeName = "Java.Interop.JniObjectReference",
		};
		if (IsSpecialManagedType (parameterTypes [0], "System.IntPtr", "System.Runtime", "System.Private.CoreLib", "mscorlib") &&
		    IsActivationFrameworkType (parameterTypes [1], "Android.Runtime.JniHandleOwnership", "Mono.Android")) {
			return ActivationCtorStyle.XamarinAndroid;
		}
		if (isJniObjectReference &&
		    IsActivationFrameworkType (jniObjectReference, "Java.Interop.JniObjectReference", "Java.Interop") &&
		    IsActivationFrameworkType (parameterTypes [1], "Java.Interop.JniObjectReferenceOptions", "Java.Interop")) {
			return ActivationCtorStyle.JavaInterop;
		}
		return null;
	}

	bool IsActivationFrameworkType (TypeRefData type, string managedTypeName, string assemblyName) =>
		IsSpecialManagedType (type, managedTypeName, assemblyName) ||
		(string.Equals (type.ManagedTypeName, managedTypeName, StringComparison.Ordinal) &&
		 frameworkAssemblyNames.Contains (type.AssemblyName));

	static bool HasValidSuperArgumentReferences (string superArgumentsString, int parameterCount)
	{
		var tokens = TokenizeJavaExpression (superArgumentsString);
		if (tokens.Any (token => token.Text is "->" or "::")) {
			return true;
		}

		var typeTokenIndices = CollectTypeReferenceTokenIndices (tokens);
		for (int i = 0; i < tokens.Count; i++) {
			if (typeTokenIndices?.Contains (i) == true) {
				continue;
			}
			var token = tokens [i];
			if (!token.IsIdentifier || token.Text.Length < 2 || token.Text [0] != 'p' ||
			    token.Text.Skip (1).Any (c => !char.IsDigit (c))) {
				continue;
			}
			if (i > 0 && tokens [i - 1].Text == ".") {
				continue;
			}

			var parameterToken = token.Text.Substring (1);
			if ((parameterToken.Length > 1 && parameterToken [0] == '0') ||
			    !int.TryParse (parameterToken, out int parameterIndex) ||
			    parameterIndex >= parameterCount) {
				return false;
			}
		}
		return true;
	}

	static HashSet<int>? CollectTypeReferenceTokenIndices (List<JavaLexicalToken> tokens)
	{
		HashSet<int>? indices = null;
		for (int i = 0; i < tokens.Count; i++) {
			if (tokens [i].Text == "(" &&
			    TryReadJavaReferenceType (tokens, i + 1, out int closeIdx) &&
			    closeIdx < tokens.Count &&
			    tokens [closeIdx].Text == ")" &&
			    closeIdx + 1 < tokens.Count &&
			    IsJavaReferenceCastOperandStart (tokens [closeIdx + 1])) {
				MarkRange (ref indices, i + 1, closeIdx);
				continue;
			}

			if (tokens [i].IsIdentifier &&
			    tokens [i].Text is "new" or "instanceof" &&
			    TryReadJavaReferenceType (tokens, i + 1, out int endIdx)) {
				MarkRange (ref indices, i + 1, endIdx);
				continue;
			}

			if (tokens [i].IsIdentifier &&
			    TryReadJavaReferenceType (tokens, i, out int dotIdx) &&
			    dotIdx + 1 < tokens.Count &&
			    tokens [dotIdx].Text == "." &&
			    tokens [dotIdx + 1].IsIdentifier &&
			    tokens [dotIdx + 1].Text == "class") {
				MarkRange (ref indices, i, dotIdx);
			}
		}
		return indices;

		static void MarkRange (ref HashSet<int>? set, int startInclusive, int endExclusive)
		{
			set ??= new ();
			for (int k = startInclusive; k < endExclusive; k++) {
				set.Add (k);
			}
		}
	}

	static bool TryReadJavaReferenceType (List<JavaLexicalToken> tokens, int startIndex, out int nextIndex)
	{
		nextIndex = startIndex;
		if (startIndex >= tokens.Count ||
		    !tokens [startIndex].IsIdentifier ||
		    IsJavaNonTypeKeyword (tokens [startIndex].Text)) {
			return false;
		}

		int idx = startIndex + 1;
		while (idx < tokens.Count) {
			if (tokens [idx].Text == "<") {
				if (!TrySkipJavaTypeArguments (tokens, idx, out idx)) {
					return false;
				}
			}
			if (idx + 1 < tokens.Count &&
			    tokens [idx].Text == "." &&
			    tokens [idx + 1].IsIdentifier &&
			    !IsJavaNonTypeKeyword (tokens [idx + 1].Text)) {
				idx += 2;
				continue;
			}
			break;
		}

		while (idx + 1 < tokens.Count && tokens [idx].Text == "[" && tokens [idx + 1].Text == "]") {
			idx += 2;
		}

		nextIndex = idx;
		return true;
	}

	static bool TrySkipJavaTypeArguments (List<JavaLexicalToken> tokens, int openAngleIndex, out int nextIndex)
	{
		nextIndex = openAngleIndex;
		int depth = 0;
		for (int i = openAngleIndex; i < tokens.Count; i++) {
			string text = tokens [i].Text;
			if (text == "<") {
				depth++;
			} else if (text == ">") {
				depth--;
				if (depth == 0) {
					nextIndex = i + 1;
					return true;
				}
			} else if (!tokens [i].IsIdentifier && text is not ("." or "," or "?" or "&" or "[" or "]")) {
				return false;
			}
		}
		return false;
	}

	static bool IsJavaNonTypeKeyword (string text) =>
		text is "null" or "true" or "false" or "new" or "this" or "super" or "instanceof" or "class";

	static bool IsJavaReferenceCastOperandStart (JavaLexicalToken token) =>
		(token.IsIdentifier && token.Text != "instanceof") ||
		token.IsLiteral ||
		token.Text is "(" or "~" or "!";

	readonly record struct JavaLexicalToken (string Text, bool IsIdentifier, bool IsLiteral = false);

	static List<JavaLexicalToken> TokenizeJavaExpression (string value)
	{
		var tokens = new List<JavaLexicalToken> ();
		for (int i = 0; i < value.Length;) {
			if (char.IsWhiteSpace (value [i])) {
				i++;
				continue;
			}
			if (i + 1 < value.Length && value [i] == '/' && (value [i + 1] == '/' || value [i + 1] == '*')) {
				bool block = value [i + 1] == '*';
				i += 2;
				while (i < value.Length && (block ? !(i + 1 < value.Length && value [i] == '*' && value [i + 1] == '/') : value [i] != '\r' && value [i] != '\n')) {
					i++;
				}
				i = block && i < value.Length ? Math.Min (i + 2, value.Length) : i;
				continue;
			}
			if (value [i] == '"' || value [i] == '\'') {
				char quote = value [i++];
				while (i < value.Length) {
					if (value [i] == '\\') {
						i = Math.Min (i + 2, value.Length);
					} else if (value [i++] == quote) {
						break;
					}
				}
				tokens.Add (new JavaLexicalToken ("\"\"", IsIdentifier: false, IsLiteral: true));
				continue;
			}
			if (char.IsDigit (value [i])) {
				int start = i++;
				while (i < value.Length && (char.IsLetterOrDigit (value [i]) || value [i] == '.' || value [i] == '_')) {
					i++;
				}
				tokens.Add (new JavaLexicalToken (value.Substring (start, i - start), IsIdentifier: false, IsLiteral: true));
				continue;
			}
			if (char.IsLetter (value [i]) || value [i] == '_' || value [i] == '$') {
				int start = i++;
				while (i < value.Length && IsJavaIdentifierCharacter (value [i])) {
					i++;
				}
				tokens.Add (new JavaLexicalToken (value.Substring (start, i - start), IsIdentifier: true));
				continue;
			}
			int symbolLength = i + 1 < value.Length &&
				((value [i] == '-' && value [i + 1] == '>') ||
				 (value [i] == ':' && value [i + 1] == ':') ||
				 (value [i] == '!' && value [i + 1] == '=') ||
				 (value [i] == '=' && value [i + 1] == '=') ||
				 (value [i] == '<' && value [i + 1] == '=') ||
				 (value [i] == '>' && value [i + 1] == '=') ||
				 (value [i] == '&' && value [i + 1] == '&') ||
				 (value [i] == '|' && value [i + 1] == '|')) ? 2 : 1;
			tokens.Add (new JavaLexicalToken (value.Substring (i, symbolLength), IsIdentifier: false));
			i += symbolLength;
		}
		return tokens;
	}

	static bool IsJavaIdentifierCharacter (char value) =>
		char.IsLetterOrDigit (value) || value == '_' || value == '$';

	/// <summary>
	/// Attempts to find a managed instance constructor in <paramref name="publicConstructors"/>
	/// whose parameters match the supplied JNI signature, and returns its managed
	/// parameter types. Returns <see langword="null"/> when no compatible
	/// constructor exists.
	/// </summary>
	IReadOnlyList<TypeRefData>? TryGetMatchingPublicConstructorParameterTypes (
		List<PublicConstructorInfo> publicConstructors,
		string jniSignature,
		IReadOnlyList<ExportParameterKindInfo> parameterKinds)
	{
		int closeParen = jniSignature.IndexOf (')');
		if (closeParen < 0) {
			throw new ArgumentException ($"Malformed JNI signature '{jniSignature}': missing ')'");
		}
		int parameterSignatureLength = closeParen + 1;
		var jniParams = parameterKinds.Any (kind => kind != ExportParameterKindInfo.Unspecified)
			? JniSignatureHelper.ParseParameters (jniSignature)
			: null;
		foreach (var constructor in publicConstructors) {
			if (jniParams is null) {
				if (constructor.JniParameterSignature.Length != parameterSignatureLength ||
				    string.CompareOrdinal (jniSignature, 0, constructor.JniParameterSignature, 0, parameterSignatureLength) != 0) {
					continue;
				}
			} else if (!ManagedConstructorParametersMatchJniSignature (constructor.ParameterTypes, parameterKinds, jniParams)) {
				continue;
			}
			// If multiple overloads with the same JNI-compatible signature exist, match
			// the first public constructor in metadata order, like TypeManager.Activate.
			return constructor.ParameterTypes;
		}
		return null;
	}

	bool ManagedConstructorParametersMatchJniSignature (
		IReadOnlyList<TypeRefData> managedParams,
		IReadOnlyList<ExportParameterKindInfo> parameterKinds,
		IReadOnlyList<JniParameterInfo> jniParams)
	{
		if (managedParams.Count != jniParams.Count) {
			return false;
		}

		for (int i = 0; i < managedParams.Count; i++) {
			var parameterKind = i < parameterKinds.Count ? parameterKinds [i] : ExportParameterKindInfo.Unspecified;
			var managedDescriptor = ManagedTypeToJniDescriptor (managedParams [i], parameterKind);
			if (!string.Equals (managedDescriptor, jniParams [i].JniType, StringComparison.Ordinal)) {
				return false;
			}
		}
		return true;
	}

	/// <summary>
	/// Checks a single method for [ExportField] and adds a JavaFieldInfo if found.
	/// Called inline during Pass 1 to avoid a separate iteration.
	/// </summary>
	void CollectExportField (MethodDefinition methodDef, AssemblyIndex index, List<JavaFieldInfo> fields)
	{
		foreach (var caHandle in methodDef.GetCustomAttributes ()) {
			var ca = index.Reader.GetCustomAttribute (caHandle);

			if (!IsExportFieldAttribute (ca, index)) {
				continue;
			}

			var value = index.DecodeAttribute (ca);
			if (value.FixedArguments.Length == 0) {
				continue;
			}

			var fieldName = (string?)value.FixedArguments [0].Value;
			if (fieldName is null) {
				continue;
			}

			var managedName = index.Reader.GetString (methodDef.Name);
			var sig = methodDef.DecodeSignature (index.TypeRefSignatureProvider, index);
			var (parameterKinds, returnKind) = GetExportParameterKinds (methodDef, index, sig.ParameterTypes.Length);
			var jniSig = BuildJniSignatureFromManaged (sig, parameterKinds, returnKind);
			var jniReturnType = JniSignatureHelper.ParseReturnTypeString (jniSig);
			var javaReturnType = JniSignatureHelper.JniTypeToJava (jniReturnType);
			var access = GetJavaAccess (methodDef.Attributes & MethodAttributes.MemberAccessMask);
			var isStatic = (methodDef.Attributes & MethodAttributes.Static) != 0;

			fields.Add (new JavaFieldInfo {
				FieldName = fieldName,
				JavaTypeName = javaReturnType,
				JniTypeName = jniReturnType,
				InitializerMethodName = managedName,
				Visibility = access,
				IsStatic = isStatic,
				Annotations = annotationParser.Parse (methodDef.GetCustomAttributes (), index),
			});
		}
	}

	static ComponentInfo? ToComponentInfo (TypeAttributeInfo? attrInfo)
	{
		if (attrInfo is null || !attrInfo.IsComponentAttribute) {
			return null;
		}

		var kind = attrInfo.AttributeName switch {
			"ActivityAttribute" => ComponentKind.Activity,
			"ServiceAttribute" => ComponentKind.Service,
			"BroadcastReceiverAttribute" => ComponentKind.BroadcastReceiver,
			"ContentProviderAttribute" => ComponentKind.ContentProvider,
			"ApplicationAttribute" => ComponentKind.Application,
			"InstrumentationAttribute" => ComponentKind.Instrumentation,
			_ => (ComponentKind?)null,
		};

		if (kind is null) {
			return null;
		}

		return new ComponentInfo {
			Kind = kind.Value,
			Properties = attrInfo.Properties,
			IntentFilters = attrInfo.IntentFilters,
			MetaData = attrInfo.MetaData,
			ManifestProperties = attrInfo.ManifestProperties,
			UsesLibraries = attrInfo.UsesLibraries,
			GrantUriPermissions = attrInfo.GrantUriPermissions,
			LayoutProperties = attrInfo.LayoutProperties,
		};
	}
}
