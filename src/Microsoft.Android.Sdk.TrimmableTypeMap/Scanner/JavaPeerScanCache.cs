using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Hashing;
using System.Reflection.Metadata;
using System.Threading;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Reuses per-assembly <see cref="JavaPeerScanner"/> results across scans of the same assembly
/// universe, for example across incremental builds in a reused MSBuild node.
/// </summary>
/// <remarks>
/// An assembly's cached peers are reused only when its identity and the identities of every
/// assembly name consulted while scanning it — transitively, including names that did not
/// resolve — are unchanged. Universe-wide type-name lookups are tracked by the first matching
/// assembly and invalidate when that match could differ. The cache
/// holds no <see cref="System.Reflection.PortableExecutable.PEReader"/> or
/// <see cref="AssemblyIndex"/>; reused peers are cloned so callers may mutate them.
/// A scan that cannot acquire the cache (concurrent use) performs a full uncached scan.
/// </remarks>
public sealed class JavaPeerScanCache
{
	/// <summary>Dependency key prefix: which assembly first defines a type name.</summary>
	internal const string TypeQueryPrefix = "\0T:";
	/// <summary>Dependency key prefix: which assembly first defines a type name as an enum.</summary>
	internal const string EnumQueryPrefix = "\0E:";

	readonly object gate = new ();

	internal string? ContextKey { get; set; }
	internal Dictionary<AssemblyIdentity, AssemblyScanEntry> Entries { get; set; } = [];
	internal Dictionary<string, AssemblyIdentity?> NameResolutions { get; set; } = new (StringComparer.Ordinal);
	internal List<(string Name, AssemblyIdentity Identity)> Universe { get; set; } = [];
	/// <summary>Universe-wide type queries, mapped to the name of the first matching assembly.</summary>
	internal Dictionary<string, string?> TypeQueries { get; set; } = new (StringComparer.Ordinal);

	/// <summary>Statistics from the most recent scan that used this cache.</summary>
	public JavaPeerScanStatistics? LastStatistics { get; internal set; }

	/// <summary>Test hook: assembly names that must be rescanned even when their entries are valid.</summary>
	internal Func<string, bool>? ForceRescan { get; set; }

	internal static bool IsTypeQuery (string dependency) => dependency.Length > 0 && dependency [0] == '\0';

	internal static string GetQueriedTypeName (string key) => key.Substring (TypeQueryPrefix.Length);

	internal bool TryAcquire () => Monitor.TryEnter (gate);

	internal void Release () => Monitor.Exit (gate);
}

/// <param name="AssemblyCount">Assemblies selected for scanning after duplicate resolution.</param>
/// <param name="ReusedAssemblyCount">Assemblies whose cached peers were reused.</param>
/// <param name="ScannedAssemblyCount">Assemblies scanned during this run.</param>
/// <param name="IndexedAssemblyCount">Assembly indexes built during this run, including duplicates.</param>
public sealed record JavaPeerScanStatistics (int AssemblyCount, int ReusedAssemblyCount, int ScannedAssemblyCount, int IndexedAssemblyCount);

/// <summary>
/// Identifies assembly content. Rooted on-disk inputs use path, size, last-write time and MVID;
/// other inputs (for example in-memory images) use a hash of the entire PE image.
/// </summary>
readonly record struct AssemblyIdentity (string Name, string Path, Guid Mvid, long Length, long LastWriteTimeUtcTicks, UInt128 ImageHash)
{
	internal static AssemblyIdentity Create (AssemblyInput input)
	{
		var reader = input.Reader.GetMetadataReader ();
		var mvid = reader.GetGuid (reader.GetModuleDefinition ().Mvid);
		if (input.Path.Length > 0 && System.IO.Path.IsPathRooted (input.Path)) {
			var file = new FileInfo (input.Path);
			if (file.Exists) {
				return new AssemblyIdentity (input.Name, input.Path, mvid, file.Length, file.LastWriteTimeUtc.Ticks, default);
			}
		}
		var image = input.Reader.GetEntireImage ().GetContent ();
		return new AssemblyIdentity (input.Name, input.Path, mvid, image.Length, 0, XxHash128.HashToUInt128 (image.AsSpan ()));
	}
}

/// <summary>Context-independent facts about an assembly needed before deciding what to scan.</summary>
sealed record AssemblyScanFacts (string AssemblyName, string MetadataAssemblyName, string AssemblyPath, bool IsReferenceAssembly, int CallbackFormatVersion)
{
	internal bool UsesUnmanagedCallersOnlyCallbacks =>
		CallbackFormatVersion == JavaPeerCallbackFormat.UnmanagedCallersOnlyCallbacks;

	internal static AssemblyScanFacts Create (AssemblyIndex index) =>
		new (index.AssemblyName, index.MetadataAssemblyName, index.AssemblyPath, index.IsReferenceAssembly, index.CallbackFormatVersion);
}

/// <summary>The detached result of scanning one assembly.</summary>
sealed record AssemblyScanResult (
	IReadOnlyList<JavaPeerInfo> Peers,
	IReadOnlyList<Action<ITrimmableTypeMapLogger>> Diagnostics,
	AssemblyManifestInfo ManifestInfo,
	IReadOnlyList<string> ApplicationTypeReferences,
	IReadOnlyCollection<string> Dependencies);

sealed record AssemblyScanEntry (AssemblyScanFacts Facts, AssemblyScanResult? Result);
