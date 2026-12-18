using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using Java.Interop.Tools.Maven.Models;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Xamarin.Android.Tasks;
using Properties = Xamarin.Android.Tasks.Properties;

namespace Microsoft.Android.Tasks;

/// <summary>
/// Reads %(OutputPath)net-android-gradle.results.json for each AndroidGradleProject and
/// returns the recorded outputs. A results file that is invalid, has an unsupported
/// schema version, or refers to a missing file is deleted, so the next build runs Gradle again.
/// </summary>
[MSBuildMultiThreadableTask]
public class ResolveAndroidGradleOutputs : MultithreadedAndroidTask
{
	public const string ResultsFileName = "net-android-gradle.results.json";
	public const string DependenciesFileName = "net-android-gradle.dependencies.json";
	const int SchemaVersion = 1;

	public override string TaskPrefix => "RAGO";

	[Required]
	public ITaskItem [] Projects { get; set; } = [];

	public bool ValidateOnly { get; set; }
	public bool DesignTimeBuild { get; set; }
	public ITaskItem []? ExistingAndroidLibraries { get; set; }
	/// <summary>
	/// Other Java inputs that _CheckDuplicateJavaLibraries compares by filename.
	/// </summary>
	public ITaskItem []? ExistingJavaLibraries { get; set; }
	public ITaskItem []? References { get; set; }
	public ITaskItem []? PackageReferences { get; set; }
	public string? ProjectAssetsFile { get; set; }
	public string? TargetFramework { get; set; }
	public string? RuntimeIdentifier { get; set; }

	[Output]
	public ITaskItem []? AndroidLibraries { get; set; }

	[Output]
	public ITaskItem []? ReplacedAndroidLibraries { get; set; }

	[Output]
	public ITaskItem []? VerificationDependencies { get; set; }

	[Output]
	public ITaskItem []? AppOutputs { get; set; }

	public override bool RunTask ()
	{
		var libraries = new List<ITaskItem> ();
		var apps = new List<ITaskItem> ();
		var dependencies = new Dictionary<string, DependencyOutput> (StringComparer.Ordinal);
		foreach (var project in Projects) {
			string results = TaskEnvironment.GetAbsolutePath (Path.Combine (project.GetMetadata ("OutputPath"), ResultsFileName));
			if (!File.Exists (results)) {
				continue;
			}
			var outputs = Read (results, TaskEnvironment);
			if (outputs is null) {
				Log.LogDebugMessage ("Ignoring invalid or stale Gradle results '{0}'.", results);
				File.Delete (results);
				continue;
			}
			if (IsTrue (project, "_AndroidGradleResolveDependencies")) {
				string manifest = TaskEnvironment.GetAbsolutePath (Path.Combine (project.GetMetadata ("OutputPath"), DependenciesFileName));
				if (ReadDependencies (manifest, out string invalidReason) is { } resolved) {
					if (!ValidateOnly) {
						foreach (var dependency in resolved) {
							// Gradle can select both an explicit @jar and @aar artifact for one coordinate.
							string identity = $"{GetArtifactIdentity (dependency.Artifact)}|{Path.GetExtension (dependency.Path).ToLowerInvariant ()}";
							if (dependencies.TryGetValue (identity, out var previous)) {
								int order = CompareVersions (dependency.Artifact, previous.Artifact);
								var selected = order > 0 || (order == 0 && StringComparer.Ordinal.Compare (dependency.Path, previous.Path) < 0)
									? dependency : previous;
								dependencies [identity] = selected with { Bind = dependency.Bind || previous.Bind };
							} else {
								dependencies.Add (identity, dependency);
							}
						}
					}
				} else if (ValidateOnly) {
					Log.LogDebugMessage ("Ignoring invalid or stale Gradle dependency results '{0}': {1}.", manifest, invalidReason);
					try {
						File.Delete (manifest);
					} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
						Log.LogCodedError ("XAGRDL1002", Properties.Resources.XAGRDL1002, manifest, $"{invalidReason}; could not delete the invalid manifest: {e.Message}");
					}
				} else if (!DesignTimeBuild) {
					Log.LogCodedError ("XAGRDL1002", Properties.Resources.XAGRDL1002, manifest, invalidReason);
				}
			}
			if (ValidateOnly) {
				continue;
			}
			foreach (var (path, kind) in outputs) {
				var item = new TaskItem (path);
				if (kind == "apk") {
					apps.Add (item);
				} else if (string.Equals (project.GetMetadata ("CreateAndroidLibrary"), "true", StringComparison.OrdinalIgnoreCase)) {
					item.SetMetadata ("Bind", project.GetMetadata ("Bind"));
					item.SetMetadata ("Pack", project.GetMetadata ("Pack"));
					item.SetMetadata ("Visible", project.GetMetadata ("Visible"));
					libraries.Add (item);
				}
			}
		}
		var replaced = new List<ITaskItem> ();
		var verificationDependencies = new List<ITaskItem> ();
		if (dependencies.Count != 0) {
			ResolveDependencies (dependencies.Values, libraries, replaced, verificationDependencies);
		}
		AndroidLibraries = libraries.ToArray ();
		ReplacedAndroidLibraries = replaced.ToArray ();
		VerificationDependencies = verificationDependencies.ToArray ();
		AppOutputs = apps.ToArray ();
		return !Log.HasLoggedErrors;
	}

	void ResolveDependencies (IEnumerable<DependencyOutput> dependencies, List<ITaskItem> libraries, List<ITaskItem> replaced, List<ITaskItem> verificationDependencies)
	{
		var providers = GetExistingArtifacts (verificationDependencies);
		var paths = new Dictionary<string, ITaskItem> (OperatingSystem.IsWindows () ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		foreach (var item in (ExistingAndroidLibraries ?? []).Concat (libraries)) {
			paths.TryAdd (CanonicalPath (item.ItemSpec), item);
		}
		var existingLibraries = (ExistingAndroidLibraries ?? []).Concat (ExistingJavaLibraries ?? []).Concat (libraries).ToArray ();
		var jarNames = new HashSet<string> (existingLibraries
			.Where (item => string.Equals (Path.GetExtension (item.ItemSpec), ".jar", StringComparison.OrdinalIgnoreCase))
			.Select (item => Path.GetFileName (item.ItemSpec)), StringComparer.OrdinalIgnoreCase);
		foreach (string aar in existingLibraries.Select (item => item.ItemSpec)
				.Concat (dependencies.Select (dependency => dependency.Path))
				.Where (path => string.Equals (Path.GetExtension (path), ".aar", StringComparison.OrdinalIgnoreCase))) {
			foreach (string name in GetAarJarNames (aar)) {
				jarNames.Add (name);
			}
		}
		var sourceJarNames = new HashSet<string> (dependencies
			.Where (dependency => string.Equals (Path.GetExtension (dependency.Path), ".jar", StringComparison.OrdinalIgnoreCase))
			.Select (dependency => Path.GetFileName (dependency.Path)), StringComparer.OrdinalIgnoreCase);
		var replacements = new Dictionary<ITaskItem, ITaskItem> ();
		// One library can provide several artifacts, so decide its binding after visiting all of them.
		var ownership = new Dictionary<ITaskItem, (ExistingArtifact? Bound, Artifact? Unbound)> ();
		foreach (var dependency in dependencies) {
			var artifact = dependency.Artifact;
			string path = CanonicalPath (dependency.Path);
			ITaskItem? existing = null;
			ExistingArtifact? bindingProvider = null;
			if (providers.TryGetValue (GetArtifactIdentity (artifact), out var artifactProviders)) {
				var payloadProvider = artifactProviders.Payload;
				bindingProvider = artifactProviders.Binding;
				var versionProvider = bindingProvider;
				if (payloadProvider is not null && (versionProvider is null || CompareVersions (payloadProvider.Artifact, versionProvider.Artifact) < 0)) {
					versionProvider = payloadProvider;
				}
				if (versionProvider is not null && CompareVersions (artifact, versionProvider.Artifact) > 0) {
					Log.LogCodedError ("XAGRDL1003", Properties.Resources.XAGRDL1003, GetArtifactIdentity (artifact), artifact.Version, versionProvider.Artifact.Version, versionProvider.Name);
					continue;
				}
				var selectedPayload = payloadProvider?.Artifact ?? artifact;
				if (bindingProvider is not null && CompareVersions (bindingProvider.Artifact, selectedPayload) > 0) {
					Log.LogCodedError ("XAGRDL1003", Properties.Resources.XAGRDL1003, GetArtifactIdentity (artifact), artifact.Version, bindingProvider.Artifact.Version, bindingProvider.Name);
					continue;
				}
				if (dependency.Bind && bindingProvider is not null) {
					Log.LogCodedWarning ("XAGRDL1004", Properties.Resources.XAGRDL1004, artifact.VersionedArtifactString, bindingProvider.Name, bindingProvider.Artifact.Version);
				}
				if (payloadProvider?.Library is ITaskItem library) {
					existing = library;
					artifact = payloadProvider.Artifact;
				}
			}
			if (existing is null) {
				paths.TryGetValue (path, out existing);
			}
			if (existing is not null) {
				if (!replacements.TryGetValue (existing, out var replacement)) {
					replacement = new TaskItem (existing);
					replacements.Add (existing, replacement);
					if (!libraries.Remove (existing)) {
						replaced.Add (existing);
					}
					libraries.Add (replacement);
				}
				ownership.TryGetValue (replacement, out var owner);
				if (bindingProvider is not null) {
					owner.Bound ??= bindingProvider with { Artifact = artifact };
				} else if (dependency.Bind) {
					owner.Unbound ??= artifact;
				}
				ownership [replacement] = owner;
				replacement.SetMetadata ("_AndroidGradleDependency", "Existing");
				replacement.SetMetadata ("_AndroidGradleDependencyArtifact", artifact.VersionedArtifactString);
				continue;
			}
			string libraryPath = path;
			if (string.Equals (Path.GetExtension (path), ".jar", StringComparison.OrdinalIgnoreCase) &&
					!jarNames.Add (Path.GetFileName (path))) {
				// CheckDuplicateJavaLibraries compares filenames, so give colliding Maven artifacts distinct inputs.
				string hash = Files.HashString (artifact.VersionedArtifactString);
				string name = $"gradle-{hash}.jar";
				for (int suffix = 1; sourceJarNames.Contains (name) || jarNames.Contains (name); suffix++) {
					name = $"gradle-{hash}-{suffix}.jar";
				}
				jarNames.Add (name);
				libraryPath = CanonicalPath (Path.Combine (Projects [0].GetMetadata ("OutputPath"), "dependency-jars", name));
				Files.CopyIfChanged (TaskEnvironment.GetAbsolutePath (path), TaskEnvironment.GetAbsolutePath (libraryPath), TaskEnvironment);
			}
			var item = new TaskItem (libraryPath);
			item.SetMetadata ("Bind", dependency.Bind && bindingProvider is null ? "true" : "false");
			item.SetMetadata ("Pack", "false");
			item.SetMetadata ("JavaArtifact", artifact.VersionedArtifactString);
			item.SetMetadata ("VerifyDependencies", "false");
			item.SetMetadata ("_AndroidGradleDependency", "true");
			item.SetMetadata ("_AndroidGradleDependencyArtifact", artifact.VersionedArtifactString);
			paths.Add (path, item);
			libraries.Add (item);
		}
		foreach (var pair in ownership) {
			var (bound, unbound) = pair.Value;
			if (bound is not null && unbound is not null) {
				Log.LogCodedError ("XAGRDL1007", Properties.Resources.XAGRDL1007, pair.Key.ItemSpec, bound.Artifact.VersionedArtifactString, bound.Name, unbound.VersionedArtifactString);
			} else if (bound is not null) {
				pair.Key.SetMetadata ("Bind", "false");
			} else if (unbound is not null) {
				pair.Key.SetMetadata ("Bind", "true");
			}
		}
	}

	IEnumerable<string> GetAarJarNames (string aar)
	{
		string absoluteAar = TaskEnvironment.GetAbsolutePath (aar);
		if (!File.Exists (absoluteAar)) {
			yield break;
		}
		using var archive = ZipFile.OpenRead (absoluteAar);
		foreach (var entry in archive.Entries) {
			if (entry.FullName.EndsWith (".jar", StringComparison.OrdinalIgnoreCase)) {
				yield return Path.GetFileName (entry.FullName);
			}
		}
	}

	Dictionary<string, ExistingArtifactProviders> GetExistingArtifacts (List<ITaskItem> verificationDependencies)
	{
		var existing = new Dictionary<string, ExistingArtifactProviders> (StringComparer.Ordinal);
		foreach (var item in ExistingAndroidLibraries ?? []) {
			Add (item, item, hasBinding: false, hasPayload: true);
		}
		foreach (var item in References ?? []) {
			Add (item, null, true, hasPayload: false, addToVerification: true);
		}
		NuGetPackageVersionFinder? finder = null;
		if (ProjectAssetsFile is { Length: > 0 } assetsFile && TargetFramework is { Length: > 0 } framework) {
			string assets = TaskEnvironment.GetAbsolutePath (assetsFile);
			if (File.Exists (assets)) {
				finder = NuGetPackageVersionFinder.Create (assets, Log, TaskEnvironment, framework, RuntimeIdentifier);
			}
		}
		bool hasActiveTarget = finder is not null;
		foreach (var item in PackageReferences ?? []) {
			if (item.IncludesBindingAssets () && (!hasActiveTarget || finder?.HasBindingAssets (item.ItemSpec) == true))
				Add (item, null, true, hasPayload: false);
		}
		if (finder is not null) {
			foreach (var (name, version) in finder.TargetPackages) {
				var packageReference = (PackageReferences ?? []).FirstOrDefault (p => string.Equals (p.ItemSpec, name, StringComparison.OrdinalIgnoreCase));
				if (packageReference is not null && packageReference.GetMetadata ("JavaArtifact").Length != 0) {
					continue;
				}
				foreach (var artifact in finder.GetArtifactsInNugetPackage (name, version, Log)) {
					Register (new (artifact, name, null, true, HasPayload: false));
					verificationDependencies.Add (CreateVerificationItem (artifact));
				}
			}
		}
		return existing;

		void Add (ITaskItem item, ITaskItem? library, bool hasBinding, bool hasPayload, bool addToVerification = false)
		{
			foreach (var artifact in GetArtifacts (item)) {
				Register (new (artifact, item.ItemSpec, library, hasBinding, hasPayload));
				if (addToVerification) {
					verificationDependencies.Add (CreateVerificationItem (artifact));
				}
			}
		}

		void Register (ExistingArtifact candidate)
		{
			string identity = GetArtifactIdentity (candidate.Artifact);
			existing.TryGetValue (identity, out var previous);
			var payload = candidate.HasPayload ? Select (candidate, previous?.Payload) : previous?.Payload;
			var binding = candidate.HasBinding ? Select (candidate, previous?.Binding) : previous?.Binding;
			existing [identity] = new (payload, binding);
		}

		static ExistingArtifact Select (ExistingArtifact candidate, ExistingArtifact? previous)
		{
			return previous is null || CompareVersions (candidate.Artifact, previous.Artifact) > 0 ? candidate : previous;
		}

		ITaskItem CreateVerificationItem (Artifact artifact)
		{
			var item = new TaskItem (artifact.VersionedArtifactString);
			item.SetMetadata ("_AndroidGradleDependencyArtifact", artifact.VersionedArtifactString);
			return item;
		}
	}

	internal static IEnumerable<Artifact> GetArtifacts (ITaskItem item)
	{
		foreach (string coordinate in item.GetJavaArtifactSpecs ()) {
			if (Artifact.TryParse (coordinate, allowClassifier: true, out var artifact)) {
				yield return artifact;
			}
		}
	}

	internal static string GetArtifactIdentity (Artifact artifact) => GetArtifactIdentity (artifact.ArtifactString, artifact.Classifier);
	internal static string GetArtifactIdentity (string module, string? classifier) => string.IsNullOrEmpty (classifier) ? module : $"{module}:{classifier}";
	internal static int CompareVersions (Artifact left, Artifact right) => MavenVersion.Parse (left.Version).CompareTo (MavenVersion.Parse (right.Version));
	static bool IsTrue (ITaskItem item, string metadata) => string.Equals (item.GetMetadata (metadata), "true", StringComparison.OrdinalIgnoreCase);
	string CanonicalPath (string path) => TaskEnvironment.GetAbsolutePath (path).GetCanonicalForm ().Value;

	record DependencyOutput (string Path, Artifact Artifact, bool Bind);
	record ExistingArtifact (Artifact Artifact, string Name, ITaskItem? Library, bool HasBinding, bool HasPayload);
	record ExistingArtifactProviders (ExistingArtifact? Payload, ExistingArtifact? Binding);

	List<DependencyOutput>? ReadDependencies (string manifest, out string invalidReason)
	{
		invalidReason = "";
		if (!File.Exists (TaskEnvironment.GetAbsolutePath (manifest))) {
			invalidReason = "the manifest file does not exist";
			return null;
		}
		try {
			using var document = JsonDocument.Parse (File.ReadAllBytes (TaskEnvironment.GetAbsolutePath (manifest)));
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object ||
					!root.TryGetProperty ("schemaVersion", out var version) || version.GetInt32 () != SchemaVersion ||
					!root.TryGetProperty ("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Array) {
				invalidReason = $"the document must contain schemaVersion {SchemaVersion} and an outputs array";
				return null;
			}
			var dependencies = new List<DependencyOutput> ();
			int index = 0;
			foreach (var output in outputs.EnumerateArray ()) {
				if (output.ValueKind != JsonValueKind.Object ||
						!output.TryGetProperty ("origin", out var origin) || origin.GetString () != "dependency" ||
						!output.TryGetProperty ("path", out var p) || p.GetString () is not string path || !Path.IsPathFullyQualified (path)) {
					invalidReason = $"outputs[{index}] must be a dependency entry with an absolute path";
					return null;
				}
				if (!output.TryGetProperty ("kind", out var k) || k.GetString () is not ("jar" or "aar") ||
						!string.Equals (Path.GetExtension (path), $".{k.GetString ()}", StringComparison.OrdinalIgnoreCase)) {
					invalidReason = $"outputs[{index}] has a kind that does not match '{path}'";
					return null;
				}
				if (!output.TryGetProperty ("javaArtifact", out var javaArtifact) || !Artifact.TryParse (javaArtifact.GetString (), allowClassifier: true, out var artifact)) {
					invalidReason = $"outputs[{index}] has an invalid javaArtifact coordinate";
					return null;
				}
				if (!output.TryGetProperty ("bind", out var bind) || bind.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) {
					invalidReason = $"outputs[{index}] must have a boolean bind value";
					return null;
				}
				if (!File.Exists (TaskEnvironment.GetAbsolutePath (path))) {
					invalidReason = $"outputs[{index}] references missing artifact '{path}'";
					return null;
				}
				dependencies.Add (new (path, artifact, bind.GetBoolean ()));
				index++;
			}
			return dependencies;
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException) {
			invalidReason = e.Message;
			return null;
		}
	}

	static List<(string Path, string Kind)>? Read (string results, TaskEnvironment environment)
	{
		try {
			using var document = JsonDocument.Parse (File.ReadAllBytes (environment.GetAbsolutePath (results)));
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object ||
					!root.TryGetProperty ("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32 () != SchemaVersion ||
					!root.TryGetProperty ("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Array) {
				return null;
			}
			var list = new List<(string, string)> ();
			foreach (var output in outputs.EnumerateArray ()) {
				if (output.ValueKind != JsonValueKind.Object ||
						!output.TryGetProperty ("path", out var p) || p.ValueKind != JsonValueKind.String ||
						!output.TryGetProperty ("kind", out var k) || k.ValueKind != JsonValueKind.String) {
					return null;
				}
				string path = p.GetString () ?? "";
				string kind = k.GetString () ?? "";
				if ((kind != "aar" && kind != "apk") || !Path.IsPathFullyQualified (path) || !File.Exists (environment.GetAbsolutePath (path))) {
					return null;
				}
				list.Add ((path, kind));
			}
			return list;
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException) {
			return null;
		}
	}

	/// <summary>
	/// Writes a results file that lists the .aar and .apk files in the Gradle output directories.
	/// </summary>
	internal static void Write (string results, string outputPath, TaskEnvironment environment)
	{
		var files = new List<string> ();
		foreach (string relativeDirectory in new [] { "outputs", Path.Combine ("root-build", "outputs"), "projects" }) {
			var directory = environment.GetAbsolutePath (Path.Combine (outputPath, relativeDirectory));
			if (!Directory.Exists (directory)) {
				continue;
			}
			foreach (string file in Directory.EnumerateFiles (directory, "*", SearchOption.AllDirectories)) {
				string extension = Path.GetExtension (file);
				if (!extension.Equals (".aar", StringComparison.OrdinalIgnoreCase) && !extension.Equals (".apk", StringComparison.OrdinalIgnoreCase)) {
					continue;
				}
				// Below projects/, only use files in a module's outputs/ directory, not its intermediates.
				string relative = Path.GetRelativePath (outputPath, file);
				if (relative.Split (Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains ("outputs")) {
					files.Add (file);
				}
			}
		}
		files.Sort (StringComparer.Ordinal);
		WriteFiles (results, files, environment);
	}

	internal static void WriteFiles (string results, IEnumerable<string> files, TaskEnvironment environment)
	{
		using var stream = new MemoryStream ();
		using (var writer = new Utf8JsonWriter (stream, new JsonWriterOptions { Indented = true })) {
			writer.WriteStartObject ();
			writer.WriteNumber ("schemaVersion", SchemaVersion);
			writer.WriteStartArray ("outputs");
			foreach (string file in files) {
				writer.WriteStartObject ();
				writer.WriteString ("path", file);
				writer.WriteString ("kind", Path.GetExtension (file).TrimStart ('.').ToLowerInvariant ());
				writer.WriteEndObject ();
			}
			writer.WriteEndArray ();
			writer.WriteEndObject ();
		}
		Files.CopyIfStreamChanged (stream, environment.GetAbsolutePath (results), environment);
	}
}
