using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Java.Interop.Tools.Maven.Models;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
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

	public ITaskItem []? ExistingAndroidLibraries { get; set; }

	public ITaskItem []? ProjectReferenceLibraries { get; set; }

	public ITaskItem []? AndroidMavenLibraries { get; set; }

	public ITaskItem []? References { get; set; }

	public ITaskItem []? PackageReferences { get; set; }

	public string? ProjectAssetsFile { get; set; }

	public string? PackTargetsPath { get; set; }

	public string? PackageId { get; set; }

	public string PackDirectory { get; set; } = "buildTransitive/android";

	[Output]
	public ITaskItem []? AndroidLibraries { get; set; }

	[Output]
	public ITaskItem []? AppOutputs { get; set; }

	[Output]
	public ITaskItem []? RemovedAndroidLibraries { get; set; }

	[Output]
	public ITaskItem []? IgnoredJavaDependencies { get; set; }

	[Output]
	public ITaskItem []? PackageFiles { get; set; }

	[Output]
	public bool PackageRestoreUsesCustomRepositories { get; set; }

	public override bool RunTask ()
	{
		AndroidLibraries = AppOutputs = RemovedAndroidLibraries = IgnoredJavaDependencies = PackageFiles = null;
		PackageRestoreUsesCustomRepositories = false;
		var projects = new List<(ITaskItem Project, List<GradleOutput> Outputs)> ();
		var dependencyOutputs = new Dictionary<string, GradleOutput> (StringComparer.Ordinal);
		var packDependencies = new Dictionary<string, Artifact> (StringComparer.Ordinal);
		bool customRepositories = false;
		foreach (var project in Projects) {
			string results = TaskEnvironment.GetAbsolutePath (Path.Combine (project.GetMetadata ("OutputPath"), ResultsFileName));
			if (!File.Exists (results)) {
				continue;
			}
			var outputs = Read (results, TaskEnvironment, out _, out bool projectHasCustomRepositories);
			if (outputs is null) {
				if (ValidateOnly) {
					File.Delete (results);
				} else {
					Log.LogDebugMessage ("Ignoring invalid or stale Gradle results '{0}'.", results);
				}
				continue;
			}
			if (ValidateOnly) {
				continue;
			}
			projects.Add ((project, outputs));
			bool packProject = !string.IsNullOrEmpty (PackTargetsPath) && project.GetMetadata ("_AndroidGradlePackage").Length == 0;
			foreach (var output in outputs) {
				if (output.Origin != "dependency" || output.Artifact is not Artifact artifact) {
					continue;
				}
				string identity = GetArtifactIdentity (artifact);
				if (dependencyOutputs.TryGetValue (identity, out var previous) && previous.Artifact is Artifact previousArtifact) {
					var selected = CompareVersions (artifact, previousArtifact) > 0 ? output : previous;
					dependencyOutputs [identity] = selected with { Bind = output.Bind == true || previous.Bind == true };
				} else {
					dependencyOutputs.Add (identity, output);
				}
				if (packProject) {
					customRepositories |= projectHasCustomRepositories;
					if (!packDependencies.TryGetValue (identity, out var previousPackArtifact) || CompareVersions (artifact, previousPackArtifact) > 0) {
						packDependencies [identity] = artifact;
					}
				}
			}
		}
		if (ValidateOnly) {
			return true;
		}

		var forwarded = new Dictionary<string, ExistingArtifact> (StringComparer.Ordinal);
		var upstreamBindings = new Dictionary<string, ExistingArtifact> (StringComparer.Ordinal);
		foreach (var item in ProjectReferenceLibraries ?? []) {
			foreach (var artifact in GetArtifacts (item)) {
				string identity = GetArtifactIdentity (artifact);
				var candidate = new ExistingArtifact (artifact, item, isLibrary: true, isNuGet: false);
				if (!forwarded.TryGetValue (identity, out var previous) || CompareVersions (artifact, previous.Artifact) > 0) {
					forwarded [identity] = candidate;
				}
				if (candidate.HasBinding &&
						(!upstreamBindings.TryGetValue (identity, out var binding) || CompareVersions (artifact, binding.Artifact) > 0)) {
					upstreamBindings [identity] = candidate;
				}
			}
		}
		var existing = GetExistingArtifacts ();
		var libraries = new List<ITaskItem> ();
		var apps = new List<ITaskItem> ();
		var removed = (ExistingAndroidLibraries ?? []).Where (IsGradleDependency).ToList ();
		var ignored = new List<ITaskItem> ();
		var provided = new Dictionary<string, (Artifact Artifact, bool Bind, bool BindingOnly)> (StringComparer.Ordinal);
		var paths = new Dictionary<string, ITaskItem> (PathComparer);
		foreach (var library in (ExistingAndroidLibraries ?? []).Where (i => !IsGradleDependency (i))) {
			paths.TryAdd (GetPath (library.ItemSpec), library);
		}
		foreach (string identity in dependencyOutputs.Keys.Union (forwarded.Keys)) {
			dependencyOutputs.TryGetValue (identity, out var local);
			forwarded.TryGetValue (identity, out var reference);
			Artifact? localArtifact = local?.Artifact;
			bool useReference = reference is not null && (localArtifact is null || CompareVersions (reference.Artifact, localArtifact) >= 0);
			Artifact? selected = useReference ? reference?.Artifact : localArtifact;
			string? selectedPath = useReference ? reference?.Item.ItemSpec : local?.Path;
			if (selected is not Artifact artifact || selectedPath is null) {
				continue;
			}
			bool bind = local?.Bind == true;
			bool hasPackDependency = packDependencies.ContainsKey (identity);
			bool hasUpstreamBinding = upstreamBindings.TryGetValue (identity, out var upstream);
			if (bind && upstream is not null) {
				WarnDuplicateBinding (artifact, upstream);
				bind = false;
			}
			if (ResolveDuplicate (artifact, ref bind, existing, libraries, removed)) {
				if (existing.TryGetValue (identity, out var supplied)) {
					if (supplied.IsLibrary) {
						paths [GetPath (supplied.Item.ItemSpec)] = supplied.Item;
					}
					if (!hasPackDependency) {
						continue;
					}
					bool payload = supplied.IsNuGet || (supplied.IsLibrary && !string.Equals (supplied.Item.GetMetadata ("Pack"), "false", StringComparison.OrdinalIgnoreCase));
					if (payload) {
						packDependencies.Remove (identity);
					} else {
						packDependencies [identity] = supplied.Artifact;
					}
					if (payload || supplied.HasBinding) {
						provided [identity] = (supplied.Artifact, supplied.HasBinding, !payload);
					}
				}
				continue;
			}
			string path = GetPath (selectedPath);
			if (paths.TryGetValue (path, out var samePath)) {
				if (bind && string.Equals (samePath.GetMetadata ("Bind"), "false", StringComparison.OrdinalIgnoreCase)) {
					if (!libraries.Contains (samePath)) {
						removed.Add (samePath);
						samePath = new TaskItem (samePath);
						libraries.Add (samePath);
						paths [path] = samePath;
					}
					samePath.SetMetadata ("Bind", "true");
				}
				if (hasPackDependency) {
					bool payload = !string.Equals (samePath.GetMetadata ("Pack"), "false", StringComparison.OrdinalIgnoreCase);
					bool binds = !string.Equals (samePath.GetMetadata ("Bind"), "false", StringComparison.OrdinalIgnoreCase);
					if (payload) {
						packDependencies.Remove (identity);
					}
					if (binds || payload) {
						provided [identity] = (artifact, binds, !payload);
					}
				}
				continue;
			}
			var item = new TaskItem (selectedPath);
			item.SetMetadata ("Bind", bind ? "true" : "false");
			item.SetMetadata ("Pack", "false");
			item.SetMetadata ("JavaArtifact", artifact.ArtifactString);
			item.SetMetadata ("JavaVersion", artifact.Version);
			if (artifact.Classifier is not null) {
				item.SetMetadata ("JavaClassifier", artifact.Classifier);
			}
			item.SetMetadata ("VerifyDependencies", "false");
			item.SetMetadata ("_AndroidGradleDependency", useReference && !bind ? "ProjectReference" : "true");
			if (hasUpstreamBinding) {
				item.SetMetadata ("_AndroidGradleBindingOnly", "true");
			}
			libraries.Add (item);
			paths.Add (path, item);
			ignored.Add (new TaskItem (artifact.VersionedArtifactString));
			if (bind && hasPackDependency) {
				packDependencies [identity] = artifact;
				provided [identity] = (artifact, true, true);
			}
		}
		foreach (var (project, outputs) in projects) {
			foreach (var output in outputs.Where (o => o.Origin == "project")) {
				var item = new TaskItem (output.Path);
				if (output.Kind == "apk") {
					apps.Add (item);
				} else if (string.Equals (project.GetMetadata ("CreateAndroidLibrary"), "true", StringComparison.OrdinalIgnoreCase)) {
					if (!paths.TryAdd (GetPath (output.Path), item)) {
						continue;
					}
					item.SetMetadata ("Bind", project.GetMetadata ("Bind"));
					item.SetMetadata ("Pack", project.GetMetadata ("Pack"));
					item.SetMetadata ("Visible", project.GetMetadata ("Visible"));
					libraries.Add (item);
				}
			}
		}
		AndroidLibraries = libraries.ToArray ();
		AppOutputs = apps.ToArray ();
		RemovedAndroidLibraries = removed.ToArray ();
		IgnoredJavaDependencies = ignored.ToArray ();
		if (!Log.HasLoggedErrors && !string.IsNullOrEmpty (PackTargetsPath)) {
			PackageFiles = WritePackageFiles (packDependencies.Values, provided.Values);
			PackageRestoreUsesCustomRepositories = customRepositories && packDependencies.Count != 0;
		}
		return !Log.HasLoggedErrors;
	}

	static StringComparer PathComparer => OperatingSystem.IsWindows () ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	static bool IsGradleDependency (ITaskItem item) => !string.IsNullOrEmpty (item.GetMetadata ("_AndroidGradleDependency"));

	static string GetArtifactIdentity (Artifact artifact) => artifact.Classifier is null
		? artifact.ArtifactString
		: $"{artifact.ArtifactString}:{artifact.Classifier}";

	static int CompareVersions (Artifact left, Artifact right) => MavenVersion.Parse (left.Version).CompareTo (MavenVersion.Parse (right.Version));

	string GetPath (string path) => TaskEnvironment.GetAbsolutePath (path).GetCanonicalForm ().Value;

	Dictionary<string, ExistingArtifact> GetExistingArtifacts ()
	{
		var artifacts = new Dictionary<string, ExistingArtifact> (StringComparer.Ordinal);
		foreach (var item in ExistingAndroidLibraries ?? []) {
			if (!IsGradleDependency (item)) {
				Add (item, isLibrary: true, isNuGet: !string.IsNullOrEmpty (item.GetMetadata ("NuGetPackageId")));
			}
		}
		foreach (var item in AndroidMavenLibraries ?? []) {
			Add (item, maven: true);
		}
		foreach (var item in References ?? []) {
			Add (item, isNuGet: !string.IsNullOrEmpty (item.GetMetadata ("NuGetPackageId")));
		}
		foreach (var item in PackageReferences ?? []) {
			Add (item, isNuGet: true);
		}

		if (!string.IsNullOrEmpty (ProjectAssetsFile)) {
			string assets = TaskEnvironment.GetAbsolutePath (ProjectAssetsFile);
			if (File.Exists (assets) && NuGetPackageVersionFinder.Create (assets, Log, TaskEnvironment) is NuGetPackageVersionFinder finder) {
				using var document = JsonDocument.Parse (File.ReadAllBytes (assets), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
				if (document.RootElement.TryGetProperty ("libraries", out var entries)) {
					foreach (var entry in entries.EnumerateObject ()) {
						if (!entry.Value.TryGetProperty ("type", out var type) || type.GetString () != "package") {
							continue;
						}
						int separator = entry.Name.LastIndexOf ('/');
						if (separator <= 0) {
							continue;
						}
						string name = entry.Name.Substring (0, separator);
						if ((PackageReferences ?? []).Any (p => string.Equals (p.ItemSpec, name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty (p.GetMetadata ("JavaArtifact")))) {
							continue;
						}
						foreach (var artifact in finder.GetArtifactsInNugetPackage (name, entry.Name.Substring (separator + 1), Log)) {
							Register (new ExistingArtifact (artifact, new TaskItem (name), isLibrary: false, isNuGet: true));
						}
					}
				}
			}
		}
		return artifacts;

		void Add (ITaskItem item, bool isLibrary = false, bool isNuGet = false, bool maven = false)
		{
			foreach (var artifact in GetArtifacts (item, maven)) {
				Register (new ExistingArtifact (artifact, item, isLibrary, isNuGet));
			}
		}

		void Register (ExistingArtifact candidate)
		{
			string identity = GetArtifactIdentity (candidate.Artifact);
			if (!artifacts.TryGetValue (identity, out var previous)) {
				artifacts.Add (identity, candidate);
				return;
			}
			int comparison = CompareVersions (candidate.Artifact, previous.Artifact);
			if (comparison > 0 || (comparison == 0 &&
					((candidate.IsNuGet && (!previous.IsNuGet || (previous.BindingOnly && !candidate.BindingOnly))) ||
					 (candidate.IsNuGet == previous.IsNuGet && candidate.BindingOnly == previous.BindingOnly && !previous.HasBinding && candidate.HasBinding)))) {
				artifacts [identity] = candidate;
			}
		}
	}

	static IEnumerable<Artifact> GetArtifacts (ITaskItem item, bool maven = false)
	{
		string coordinates = maven ? item.ItemSpec : item.GetMetadata ("JavaArtifact");
		string version = item.GetMetadata (maven ? "Version" : "JavaVersion");
		string classifier = maven ? "" : item.GetMetadata ("JavaClassifier");
		foreach (string coordinate in coordinates.Split ([';', ',', ' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)) {
			int separators = coordinate.Count (c => c == ':');
			string value = separators == 1 ? $"{coordinate}:{version}" : coordinate;
			if (classifier.Length != 0 && separators is 1 or 2) {
				value += $":{classifier}";
			}
			if (Artifact.TryParse (value, out var artifact)) {
				yield return artifact;
			}
		}
	}

	bool ResolveDuplicate (Artifact artifact, ref bool bind, Dictionary<string, ExistingArtifact> existing, List<ITaskItem> libraries, List<ITaskItem> removed)
	{
		if (!existing.TryGetValue (GetArtifactIdentity (artifact), out var previous)) {
			return false;
		}
		if (CompareVersions (artifact, previous.Artifact) > 0) {
			Log.LogCodedError ("XAGRDL1003", Properties.Resources.XAGRDL1003, artifact.ArtifactString, artifact.Version, previous.Artifact.Version, previous.Item.ItemSpec);
			return true;
		}
		if (previous.BindingOnly) {
			// The package carries managed bindings, but Pack=false left the Java payload to Gradle.
			if (bind) {
				WarnDuplicateBinding (artifact, previous);
			}
			bind = false;
			return false;
		} else if (bind) {
			if (previous.HasBinding || previous.IsNuGet) {
				WarnDuplicateBinding (artifact, previous);
			} else if (previous.IsLibrary) {
				// Bind the existing artifact, rather than adding another copy to the package.
				removed.Add (previous.Item);
				previous.Item = new TaskItem (previous.Item);
				libraries.Add (previous.Item);
				previous.Item.SetMetadata ("Bind", "true");
			}
		}
		return true;
	}

	void WarnDuplicateBinding (Artifact artifact, ExistingArtifact previous) =>
		Log.LogCodedWarning ("XAGRDL1004", Properties.Resources.XAGRDL1004, artifact.VersionedArtifactString, previous.Item.ItemSpec, previous.Artifact.Version);

	ITaskItem [] WritePackageFiles (IEnumerable<Artifact> dependencies, IEnumerable<(Artifact Artifact, bool Bind, bool BindingOnly)> provided)
	{
		var artifacts = dependencies.OrderBy (a => a.VersionedArtifactString, StringComparer.Ordinal).ToArray ();
		var supplied = provided.OrderBy (a => a.Artifact.VersionedArtifactString, StringComparer.Ordinal).ToArray ();
		if ((artifacts.Length == 0 && supplied.Length == 0) || string.IsNullOrEmpty (PackTargetsPath)) {
			return [];
		}
		string targets = TaskEnvironment.GetAbsolutePath (PackTargetsPath);
		string script = Path.ChangeExtension (targets, ".gradle.kts");
		string packageId = string.IsNullOrEmpty (PackageId) ? Path.GetFileNameWithoutExtension (targets) : PackageId;
		string identity = Convert.ToHexString (SHA256.HashData (Encoding.UTF8.GetBytes (packageId))).Substring (0, 12).ToLowerInvariant ();
		var gradle = new StringBuilder ("plugins { id(\"com.android.library\") }\n\ndependencies {\n");
		foreach (var artifact in artifacts) {
			gradle.Append ("\timplementation(\"").Append (EscapeKotlin (artifact.VersionedArtifactString)).Append ("\") { isTransitive = false }\n");
		}
		gradle.Append ("}\n");
		Files.CopyIfStringChanged (gradle.ToString (), TaskEnvironment.GetAbsolutePath (script));
		var providedArtifacts = supplied.Select (entry =>
			new XElement ("_AndroidGradleProvidedArtifact", new XAttribute ("Include", entry.Artifact.ArtifactString),
				new XAttribute ("JavaArtifact", entry.Artifact.VersionedArtifactString),
				new XAttribute ("NuGetPackageId", packageId),
				new XAttribute ("Bind", entry.Bind ? "true" : "false"),
				new XElement ("_AndroidGradleBindingOnly", entry.BindingOnly ? "true" : "false")));
		var document = new XDocument (
			new XElement ("Project",
				new XElement ("ItemGroup",
					providedArtifacts,
					new XElement ("AndroidGradleProject",
						new XAttribute ("Include", "$(MSBuildThisFileDirectory)" + Path.GetFileName (script)),
						new XAttribute ("ResolveDependencies", "true"),
						new XAttribute ("Bind", "false"),
						new XAttribute ("Pack", "false"),
						new XAttribute ("CreateAndroidLibrary", "false"),
						new XElement ("_AndroidGradlePackage", identity))),
				new XElement ("Target", new XAttribute ("Name", "_AndroidGradlePackage" + identity),
					new XAttribute ("BeforeTargets", "_CalculateAndroidGradleProjectOutputPath"),
					new XElement ("ItemGroup",
						new XElement ("AndroidGradleProject", new XAttribute ("Update", "@(AndroidGradleProject)"),
							new XAttribute ("Condition", $"'%(AndroidGradleProject._AndroidGradlePackage)' == '{identity}'"),
							new XElement ("OutputPath", $"$(IntermediateOutputPath)gradle\\package-{identity}\\"))))));
		Files.CopyIfStringChanged (document.ToString () + "\n", TaskEnvironment.GetAbsolutePath (targets));
		return new [] { targets, script }.Select (path => {
			var item = new TaskItem (path);
			item.SetMetadata ("PackagePath", PackDirectory.TrimEnd ('/', '\\') + "/" + Path.GetFileName (path));
			return (ITaskItem) item;
		}).ToArray ();
	}

	static string EscapeKotlin (string value) => value.Replace ("\\", "\\\\").Replace ("\"", "\\\"").Replace ("$", "\\$");

	sealed class ExistingArtifact (Artifact artifact, ITaskItem item, bool isLibrary, bool isNuGet)
	{
		public Artifact Artifact { get; } = artifact;
		public ITaskItem Item { get; set; } = item;
		public bool IsLibrary { get; } = isLibrary;
		public bool IsNuGet { get; } = isNuGet;
		public bool HasBinding => !string.Equals (Item.GetMetadata ("Bind"), "false", StringComparison.OrdinalIgnoreCase) ||
			BindingOnly;
		public bool BindingOnly => string.Equals (Item.GetMetadata ("_AndroidGradleBindingOnly"), "true", StringComparison.OrdinalIgnoreCase);
	}

	sealed record GradleOutput (string Path, string Kind, string Origin = "project", bool? Bind = null, Artifact? Artifact = null);

	static List<GradleOutput>? Read (string results, TaskEnvironment environment, out bool includeProjectOutputs, out bool customRepositories)
	{
		includeProjectOutputs = true;
		customRepositories = false;
		try {
			using var document = JsonDocument.Parse (File.ReadAllBytes (environment.GetAbsolutePath (results)));
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object ||
					!root.TryGetProperty ("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32 () != SchemaVersion ||
					!root.TryGetProperty ("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Array) {
				return null;
			}
			if (root.TryGetProperty ("includeProjectOutputs", out var include)) {
				if (include.ValueKind != JsonValueKind.True && include.ValueKind != JsonValueKind.False) {
					return null;
				}
				includeProjectOutputs = include.GetBoolean ();
			}
			if (root.TryGetProperty ("customRepositories", out var custom)) {
				if (custom.ValueKind != JsonValueKind.True && custom.ValueKind != JsonValueKind.False) {
					return null;
				}
				customRepositories = custom.GetBoolean ();
			}
			var list = new List<GradleOutput> ();
			foreach (var output in outputs.EnumerateArray ()) {
				if (output.ValueKind != JsonValueKind.Object ||
						!output.TryGetProperty ("path", out var p) || p.ValueKind != JsonValueKind.String ||
						!output.TryGetProperty ("kind", out var k) || k.ValueKind != JsonValueKind.String) {
					return null;
				}
				string path = p.GetString () ?? "";
				string kind = k.GetString () ?? "";
				if ((kind != "aar" && kind != "jar" && kind != "apk") || !Path.IsPathFullyQualified (path) || !File.Exists (environment.GetAbsolutePath (path))) {
					return null;
				}
				string origin = "project";
				bool? bind = null;
				Artifact? artifact = null;
				if (output.TryGetProperty ("origin", out var o)) {
					if (o.ValueKind != JsonValueKind.String || (o.GetString () != "project" && o.GetString () != "dependency")) {
						return null;
					}
					origin = o.GetString () ?? "";
				}
				if (output.TryGetProperty ("bind", out var b)) {
					if (b.ValueKind != JsonValueKind.True && b.ValueKind != JsonValueKind.False) {
						return null;
					}
					bind = b.GetBoolean ();
				}
				if (output.TryGetProperty ("javaArtifact", out var a) &&
						(a.ValueKind != JsonValueKind.String || !Artifact.TryParse (a.GetString (), out artifact))) {
					return null;
				}
				if (origin == "dependency" && (artifact is null || bind is null || kind == "apk")) {
					return null;
				}
				list.Add (new GradleOutput (path, kind, origin, bind, artifact));
			}
			return list;
		} catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or ArgumentException) {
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
		var outputs = files.Select (file => new GradleOutput (file, Path.GetExtension (file).TrimStart ('.').ToLowerInvariant ())).ToList ();
		string manifest = environment.GetAbsolutePath (Path.Combine (outputPath, DependenciesFileName));
		bool customRepositories = false;
		if (File.Exists (manifest)) {
			var dependencies = Read (manifest, environment, out bool includeProjectOutputs, out customRepositories);
			if (dependencies is null || dependencies.Any (d => d.Origin != "dependency")) {
				throw new InvalidDataException ($"Missing, invalid, or stale Gradle dependency manifest '{manifest}'.");
			}
			if (!includeProjectOutputs) {
				outputs.Clear ();
			}
			outputs.AddRange (dependencies);
		}
		WriteOutputs (results, outputs, environment, customRepositories);
	}

	internal static void WriteFiles (string results, IEnumerable<string> files, TaskEnvironment environment)
		=> WriteOutputs (results, files.Select (file => new GradleOutput (file, Path.GetExtension (file).TrimStart ('.').ToLowerInvariant ())), environment);

	static void WriteOutputs (string results, IEnumerable<GradleOutput> outputs, TaskEnvironment environment, bool customRepositories = false)
	{
		using var stream = new MemoryStream ();
		using (var writer = new Utf8JsonWriter (stream, new JsonWriterOptions { Indented = true })) {
			writer.WriteStartObject ();
			writer.WriteNumber ("schemaVersion", SchemaVersion);
			if (customRepositories) {
				writer.WriteBoolean ("customRepositories", true);
			}
			writer.WriteStartArray ("outputs");
			foreach (var output in outputs) {
				writer.WriteStartObject ();
				writer.WriteString ("path", output.Path);
				writer.WriteString ("kind", output.Kind);
				writer.WriteString ("origin", output.Origin);
				if (output.Bind is bool bind) {
					writer.WriteBoolean ("bind", bind);
				}
				if (output.Artifact is Artifact artifact) {
					writer.WriteString ("javaArtifact", artifact.VersionedArtifactString);
				}
				writer.WriteEndObject ();
			}
			writer.WriteEndArray ();
			writer.WriteEndObject ();
		}
		Files.CopyIfStreamChanged (stream, environment.GetAbsolutePath (results), environment);
	}
}
