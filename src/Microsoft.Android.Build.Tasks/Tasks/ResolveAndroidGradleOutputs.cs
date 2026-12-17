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

	public ITaskItem [] Projects { get; set; } = [];

	public bool ValidateOnly { get; set; }
	public bool DesignTimeBuild { get; set; }
	public ITaskItem []? ExistingAndroidLibraries { get; set; }
	public ITaskItem []? ProjectReferenceLibraries { get; set; }
	public ITaskItem []? References { get; set; }
	public ITaskItem []? PackageReferences { get; set; }
	public string? ProjectAssetsFile { get; set; }
	public string? TargetFramework { get; set; }
	public string? RuntimeIdentifier { get; set; }
	public string? ReferenceCacheFile { get; set; }
	public bool ReadReferenceCache { get; set; }
	public string? PackTargetsPath { get; set; }
	public ITaskItem []? PackageArtifacts { get; set; }

	[Output]
	public ITaskItem []? AndroidLibraries { get; set; }

	[Output]
	public ITaskItem []? BindingOnlyLibraries { get; set; }

	[Output]
	public ITaskItem []? ReplacedAndroidLibraries { get; set; }

	[Output]
	public ITaskItem []? AppOutputs { get; set; }

	[Output]
	public ITaskItem []? ReferenceOutputs { get; set; }

	public override bool RunTask ()
	{
		ReferenceOutputs = null;
		if (ReadReferenceCache) {
			return ReadReferenceOutputs ();
		}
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
				if (ValidateOnly) {
					File.Delete (results);
				}
				continue;
			}
			if (IsTrue (project, "_AndroidGradleResolveDependencies")) {
				string manifest = TaskEnvironment.GetAbsolutePath (Path.Combine (project.GetMetadata ("OutputPath"), DependenciesFileName));
				if (ReadDependencies (manifest) is { } resolved) {
					if (!ValidateOnly) {
						foreach (var dependency in resolved) {
							AddDependency (IsTrue (project, "_AndroidGradlePackage") ? dependency with { Origin = DependencyOrigin.Package, RestoreOnPack = false } : dependency);
						}
					}
				} else if (ValidateOnly) {
					Log.LogDebugMessage ("Ignoring invalid or stale Gradle dependency results '{0}'.", manifest);
					File.Delete (manifest);
				} else if (!DesignTimeBuild) {
					Log.LogCodedError ("XAGRDL1002", Properties.Resources.XAGRDL1002, manifest);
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
		var upstreamBindings = new Dictionary<string, ExistingArtifact> (StringComparer.Ordinal);
		var packageRestore = new SortedDictionary<string, PackageRestoreArtifact> (StringComparer.Ordinal);
		var packageOwnership = new XElement ("ItemGroup", new XAttribute ("Condition", " '$(TargetPlatformIdentifier)' == 'android' "));
		foreach (var item in PackageArtifacts ?? []) {
			if (IsTrue (item, "_AndroidGradleBindingOnly")) {
				foreach (var artifact in GetArtifacts (item)) {
					AddUpstreamBinding (artifact, artifact.Version, item.ItemSpec);
				}
			}
		}
		foreach (var item in ProjectReferenceLibraries ?? []) {
			if (!Artifact.TryParse (item.GetMetadata ("_AndroidGradleDependencyArtifact"), allowClassifier: true, out var artifact)) {
				continue;
			}
			var selection = ReadArtifactSelection (item);
			AddDependency (new (item.ItemSpec, artifact, Bind: false, DependencyOrigin.ProjectReference, RestoreOnPack: false, Selection: selection));
			if (item.GetMetadata ("_AndroidGradleUpstreamBindingVersion") is { Length: > 0 } version) {
				string project = item.GetMetadata ("MSBuildSourceProjectFile");
				AddUpstreamBinding (artifact, version, project.Length != 0 ? project : item.ItemSpec);
			}
		}
		var replaced = new List<ITaskItem> ();
		var bindingOnly = new List<ITaskItem> ();
		if (dependencies.Count != 0) {
			ResolveDependencies (dependencies.Values, upstreamBindings, libraries, replaced, bindingOnly, packageRestore, packageOwnership);
		}
		AndroidLibraries = libraries.ToArray ();
		BindingOnlyLibraries = bindingOnly.ToArray ();
		ReplacedAndroidLibraries = replaced.ToArray ();
		AppOutputs = apps.ToArray ();
		if (!ValidateOnly && !DesignTimeBuild && !Log.HasLoggedErrors && ReferenceCacheFile is { Length: > 0 } cacheFile) {
			WriteReferenceOutputs (cacheFile, libraries, bindingOnly);
		}
		if (!ValidateOnly && !DesignTimeBuild && !Log.HasLoggedErrors && PackTargetsPath is { Length: > 0 } targetsPath) {
			WritePackageFiles (targetsPath, packageRestore, packageOwnership);
		}
		return !Log.HasLoggedErrors;

		void AddUpstreamBinding (Artifact payload, string version, string owner)
		{
			string identity = GetArtifactIdentity (payload);
			var binding = new Artifact (payload.GroupId, payload.Id, version);
			// Every upstream binding must support the selected binary, not just the newest binding.
			if (!upstreamBindings.TryGetValue (identity, out var previous) || CompareVersions (binding, previous.Artifact) < 0) {
				upstreamBindings [identity] = new (binding, owner, null, true);
			}
		}

		void AddDependency (DependencyOutput dependency)
		{
			string identity = GetDependencyIdentity (dependency);
			if (dependencies.TryGetValue (identity, out var previous)) {
				int order = CompareVersions (dependency.Artifact, previous.Artifact);
				var selected = order > 0 || (order == 0 && (dependency.Origin != previous.Origin
					? dependency.Origin > previous.Origin : StringComparer.Ordinal.Compare (dependency.Path, previous.Path) < 0))
					? dependency : previous;
				dependencies [identity] = selected with {
					Bind = dependency.Bind || previous.Bind,
					RestoreOnPack = dependency.RestoreOnPack || previous.RestoreOnPack,
					Selection = selected.Selection ?? previous.Selection ?? dependency.Selection,
				};
			} else {
				dependencies.Add (identity, dependency);
			}
		}
	}

	void ResolveDependencies (IEnumerable<DependencyOutput> dependencies, Dictionary<string, ExistingArtifact> upstreamBindings, List<ITaskItem> libraries, List<ITaskItem> replaced,
		List<ITaskItem> bindingOnly, SortedDictionary<string, PackageRestoreArtifact> packageRestore, XElement packageOwnership)
	{
		var providers = GetExistingArtifacts ();
		var paths = new Dictionary<string, ITaskItem> (OperatingSystem.IsWindows () ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		foreach (var item in (ExistingAndroidLibraries ?? []).Concat (libraries)) {
			paths.TryAdd (CanonicalPath (item.ItemSpec), item);
		}
		var replacements = new Dictionary<ITaskItem, ITaskItem> ();
		foreach (var dependency in dependencies) {
			var artifact = dependency.Artifact;
			string identity = GetArtifactIdentity (artifact);
			string path = CanonicalPath (dependency.Path);
			bool bind = dependency.Bind;
			ITaskItem? existing = null;
			if (providers.TryGetValue (identity, out var provider)) {
				if (CompareVersions (artifact, provider.Artifact) > 0) {
					Log.LogCodedError ("XAGRDL1003", Properties.Resources.XAGRDL1003, identity, artifact.Version, provider.Artifact.Version, provider.Name);
					continue;
				}
				existing = provider.Library;
				artifact = provider.Artifact;
			} else {
				paths.TryGetValue (path, out existing);
			}
			string upstreamVersion = "";
			if (upstreamBindings.TryGetValue (identity, out var upstream)) {
				upstreamVersion = upstream.Artifact.Version;
				if (CompareVersions (artifact, upstream.Artifact) > 0) {
					Log.LogCodedError ("XAGRDL1003", Properties.Resources.XAGRDL1003, identity, artifact.Version, upstreamVersion, upstream.Name);
					continue;
				}
				if (bind) {
					Log.LogCodedWarning ("XAGRDL1004", Properties.Resources.XAGRDL1004, artifact.VersionedArtifactString, upstream.Name, upstreamVersion);
					bind = false;
				}
			}
			if (provider is not null) {
				if (bind && provider.HasBinding) {
					Log.LogCodedWarning ("XAGRDL1004", Properties.Resources.XAGRDL1004, dependency.Artifact.VersionedArtifactString, provider.Name, provider.Artifact.Version);
				}
				if (existing is null) {
					if (bind && !provider.HasBinding) {
						if (CompareVersions (dependency.Artifact, provider.Artifact) != 0) {
							Log.LogCodedError ("XAGRDL1003", Properties.Resources.XAGRDL1003, identity, dependency.Artifact.Version, provider.Artifact.Version, provider.Name);
							continue;
						}
						var binding = new TaskItem (path);
						binding.SetMetadata ("Bind", "true");
						binding.SetMetadata ("Pack", "false");
						binding.SetMetadata ("_AndroidGradleDependencyArtifact", dependency.Artifact.VersionedArtifactString);
						binding.SetMetadata ("_AndroidGradleUpstreamBindingVersion", dependency.Artifact.Version);
						SetArtifactSelection (binding, dependency.Selection);
						binding.SetMetadata ("_AndroidGradleBindingOnlyKey", GetBindingOnlyKey (dependency.Artifact, dependency.Selection));
						bindingOnly.Add (binding);
						artifact = dependency.Artifact;
						AddPackageArtifact (restore: false, binding: true, packsPayload: false);
					}
					continue;
				}
			}
			if (existing is not null) {
				if (existing.GetMetadata ("NuGetPackageId").Length != 0) {
					continue;
				}
				if (!replacements.TryGetValue (existing, out var replacement)) {
					replacement = new TaskItem (existing);
					replacements.Add (existing, replacement);
					if (!libraries.Remove (existing)) {
						replaced.Add (existing);
					}
					libraries.Add (replacement);
				}
				if (bind) {
					replacement.SetMetadata ("Bind", "true");
				}
				replacement.SetMetadata ("_AndroidGradleDependency", "Existing");
				replacement.SetMetadata ("_AndroidGradleDependencyArtifact", artifact.VersionedArtifactString);
				replacement.SetMetadata ("_AndroidGradleUpstreamBindingVersion", upstreamVersion);
				SetArtifactSelection (replacement, dependency.Selection);
				bool packsPayload = !string.Equals (replacement.GetMetadata ("Pack"), "false", StringComparison.OrdinalIgnoreCase);
				AddPackageArtifact (restore: !packsPayload, binding: IsTrue (replacement, "Bind"), packsPayload);
				continue;
			}
			var item = new TaskItem (path);
			item.SetMetadata ("Bind", bind ? "true" : "false");
			item.SetMetadata ("Pack", "false");
			item.SetMetadata ("JavaArtifact", artifact.VersionedArtifactString);
			item.SetMetadata ("JavaVersion", artifact.Version);
			if (artifact.Classifier is string classifier) {
				item.SetMetadata ("JavaClassifier", classifier);
			}
			item.SetMetadata ("VerifyDependencies", "false");
			item.SetMetadata ("_AndroidGradleDependency", dependency.Origin == DependencyOrigin.ProjectReference ? "ProjectReference" : "true");
			item.SetMetadata ("_AndroidGradleDependencyArtifact", artifact.VersionedArtifactString);
			item.SetMetadata ("_AndroidGradleUpstreamBindingVersion", upstreamVersion);
			SetArtifactSelection (item, dependency.Selection);
			paths.Add (path, item);
			libraries.Add (item);
			AddPackageArtifact (restore: dependency.RestoreOnPack, binding: bind, packsPayload: false);

			void AddPackageArtifact (bool restore, bool binding, bool packsPayload)
			{
				if (PackTargetsPath is not { Length: > 0 }) {
					return;
				}
				if (restore) {
					string key = GetRestoreArtifactKey (artifact, dependency.Selection);
					packageRestore [key] = new (artifact, dependency.Selection);
				}
				if (binding || packsPayload) {
					packageOwnership.Add (new XElement ("_AndroidGradlePackageArtifact",
						new XAttribute ("Include", "$(MSBuildThisFileName)"),
						new XElement ("JavaArtifact", artifact.VersionedArtifactString),
						new XElement ("Bind", binding ? "true" : "false"),
						new XElement ("_AndroidGradleBindingOnly", packsPayload ? "false" : "true")));
				}
			}
		}
	}

	Dictionary<string, ExistingArtifact> GetExistingArtifacts ()
	{
		var existing = new Dictionary<string, ExistingArtifact> (StringComparer.Ordinal);
		foreach (var item in ExistingAndroidLibraries ?? []) {
			Add (item, item, IsTrue (item, "Bind") || item.GetMetadata ("NuGetPackageId").Length != 0);
		}
		foreach (var item in References ?? []) {
			Add (item, null, true);
		}
		foreach (var item in PackageReferences ?? []) {
			Add (item, null, true);
		}
		foreach (var item in PackageArtifacts ?? []) {
			if (!IsTrue (item, "_AndroidGradleBindingOnly")) {
				Add (item, null, IsTrue (item, "Bind"));
			}
		}
		if (ProjectAssetsFile is { Length: > 0 } assetsFile && TargetFramework is { Length: > 0 } framework) {
			string assets = TaskEnvironment.GetAbsolutePath (assetsFile);
			if (File.Exists (assets) && NuGetPackageVersionFinder.Create (assets, Log, TaskEnvironment, framework, RuntimeIdentifier) is { } finder) {
				foreach (var (name, version) in finder.TargetPackages) {
					if ((PackageReferences ?? []).Any (p => string.Equals (p.ItemSpec, name, StringComparison.OrdinalIgnoreCase) && p.GetMetadata ("JavaArtifact").Length != 0)) {
						continue;
					}
					foreach (var artifact in finder.GetArtifactsInNugetPackage (name, version, Log)) {
						Register (new (artifact, name, null, true));
					}
				}
			}
		}
		return existing;

		void Add (ITaskItem item, ITaskItem? library, bool hasBinding)
		{
			foreach (var artifact in GetArtifacts (item)) {
				Register (new (artifact, item.ItemSpec, library, hasBinding));
			}
		}

		void Register (ExistingArtifact candidate)
		{
			string identity = GetArtifactIdentity (candidate.Artifact);
			if (!existing.TryGetValue (identity, out var previous)) {
				existing.Add (identity, candidate);
				return;
			}
			int comparison = CompareVersions (candidate.Artifact, previous.Artifact);
			if (comparison > 0 || (comparison == 0 && candidate.HasBinding && !previous.HasBinding)) {
				existing [identity] = candidate;
			}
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
	static string GetDependencyIdentity (DependencyOutput dependency)
	{
		string identity = GetArtifactIdentity (dependency.Artifact);
		if (!HasCustomSelection (dependency.Selection)) {
			return identity;
		}
		return $"{identity}\0{JsonSerializer.Serialize (dependency.Selection)}";
	}
	internal static int CompareVersions (Artifact left, Artifact right) => MavenVersion.Parse (left.Version).CompareTo (MavenVersion.Parse (right.Version));
	static bool IsTrue (ITaskItem item, string metadata) => string.Equals (item.GetMetadata (metadata), "true", StringComparison.OrdinalIgnoreCase);
	string CanonicalPath (string path) => TaskEnvironment.GetAbsolutePath (path).GetCanonicalForm ().Value;

	static ArtifactSelection? ReadArtifactSelection (ITaskItem item)
	{
		string value = item.GetMetadata ("_AndroidGradleDependencySelection");
		if (value.Length == 0) {
			return null;
		}
		try {
			return JsonSerializer.Deserialize<ArtifactSelection> (Convert.FromBase64String (value));
		} catch (Exception e) when (e is FormatException or JsonException) {
			return null;
		}
	}

	static void SetArtifactSelection (ITaskItem item, ArtifactSelection? selection)
	{
		if (selection is not null) {
			item.SetMetadata ("_AndroidGradleDependencySelection", Convert.ToBase64String (JsonSerializer.SerializeToUtf8Bytes (selection)));
		}
	}

	static string GetBindingOnlyKey (Artifact artifact, ArtifactSelection? selection)
	{
		using var sha256 = SHA256.Create ();
		byte [] hash = sha256.ComputeHash (Encoding.UTF8.GetBytes (GetRestoreArtifactKey (artifact, selection)));
		return BitConverter.ToString (hash).Replace ("-", "");
	}

	enum DependencyOrigin { Project, ProjectReference, Package }
	record DependencyOutput (string Path, Artifact Artifact, bool Bind, DependencyOrigin Origin = DependencyOrigin.Project, bool RestoreOnPack = true, ArtifactSelection? Selection = null);
	record ArtifactSelector (string Name, string Type, string Extension, string? Classifier);
	record ArtifactCapability (string Group, string Name, string Version);
	record ArtifactAttribute (string Name, string Type, string Value);
	record ArtifactSelection (ArtifactSelector? Selector, string Extension, ArtifactCapability [] Capabilities, ArtifactAttribute [] Attributes);
	record PackageRestoreArtifact (Artifact Artifact, ArtifactSelection? Selection);
	record ExistingArtifact (Artifact Artifact, string Name, ITaskItem? Library, bool HasBinding);
	record ReferenceOutput (string Path, string Artifact, string BindingVersion, ArtifactSelection? Selection = null);

	void WritePackageFiles (string targetsPath, SortedDictionary<string, PackageRestoreArtifact> restore, XElement ownership)
	{
		var targets = TaskEnvironment.GetAbsolutePath (targetsPath).GetCanonicalForm ();
		var script = TaskEnvironment.GetAbsolutePath (Path.ChangeExtension (targets.Value, ".gradle.kts"));
		if (restore.Count == 0) {
			if (File.Exists (script)) {
				File.Delete (script);
			}
			if (!ownership.HasElements) {
				if (File.Exists (targets)) {
					File.Delete (targets);
				}
				return;
			}
		} else {
			var gradle = new StringBuilder ("plugins { id(\"com.android.library\") }\n\ndependencies {\n");
			foreach (var item in restore.Values) {
				// The Gradle manifest already contains the resolved closure, including any exclusions.
				var selection = item.Selection;
				bool customSelector = selection?.Selector is not null;
				bool hasVariantSelection = selection is { Selector: null } &&
					(selection.Capabilities.Length != 0 || selection.Attributes.Length != 0);
				string extension = selection?.Extension ?? "jar";
				string coordinate = customSelector ?
					$"{item.Artifact.ArtifactString}:{item.Artifact.Version}" :
					item.Artifact.VersionedArtifactString + (extension != "jar" && !hasVariantSelection ? $"@{extension}" : "");
				bool hasSelection = selection?.Selector is not null || extension != "jar" ||
					(selection?.Capabilities.Length ?? 0) != 0 || (selection?.Attributes.Length ?? 0) != 0;
				if (!hasSelection) {
					gradle.Append ("\timplementation(\"").Append (EscapeGradleString (coordinate))
						.Append ("\") { isTransitive = false }\n");
					continue;
				}
				gradle.Append ("\timplementation(\"").Append (EscapeGradleString (coordinate)).Append ("\") {\n");
				if (selection?.Selector is { } artifact) {
					gradle.Append ("\t\tartifact {\n")
						.Append ("\t\t\tname = \"").Append (EscapeGradleString (artifact.Name)).Append ("\"\n")
						.Append ("\t\t\ttype = \"").Append (EscapeGradleString (artifact.Type)).Append ("\"\n")
						.Append ("\t\t\textension = \"").Append (EscapeGradleString (artifact.Extension)).Append ("\"\n");
					if (artifact.Classifier is { Length: > 0 } classifier) {
						gradle.Append ("\t\t\tclassifier = \"").Append (EscapeGradleString (classifier)).Append ("\"\n");
					}
					gradle.Append ("\t\t}\n");
				}
				if (selection is { Selector: null, Capabilities.Length: >0 } selectedCapabilities) {
					gradle.Append ("\t\tcapabilities {\n");
					foreach (var capability in selectedCapabilities.Capabilities) {
						gradle.Append ("\t\t\trequireCapability(\"")
							.Append (EscapeGradleString ($"{capability.Group}:{capability.Name}:{capability.Version}"))
							.Append ("\")\n");
					}
					gradle.Append ("\t\t}\n");
				}
				if (selection is { Selector: null, Attributes.Length: >0 } selectedAttributes) {
					foreach (var attribute in selectedAttributes.Attributes) {
						gradle.Append ("\t\tattributes {\n")
							.Append ("\t\t\tval netAndroidAttributeType = Class.forName(\"").Append (EscapeGradleString (attribute.Type)).Append("\") as Class<Any>\n")
							.Append ("\t\t\tval netAndroidAttributeValue: Any = when {\n")
							.Append ("\t\t\t\tnetAndroidAttributeType == String::class.java -> \"").Append (EscapeGradleString (attribute.Value)).Append ("\"\n")
							.Append ("\t\t\t\tnetAndroidAttributeType == Class.forName(\"java.lang.Boolean\") -> \"").Append (EscapeGradleString (attribute.Value)).Append ("\".toBoolean()\n")
							.Append ("\t\t\t\tnetAndroidAttributeType == Class.forName(\"java.lang.Integer\") -> \"").Append (EscapeGradleString (attribute.Value)).Append ("\".toInt()\n")
							.Append ("\t\t\t\tnetAndroidAttributeType == Class.forName(\"java.lang.Long\") -> \"").Append (EscapeGradleString (attribute.Value)).Append ("\".toLong()\n")
							.Append ("\t\t\t\tnetAndroidAttributeType == Class.forName(\"java.lang.Float\") -> \"").Append (EscapeGradleString (attribute.Value)).Append ("\".toFloat()\n")
							.Append ("\t\t\t\tnetAndroidAttributeType == Class.forName(\"java.lang.Double\") -> \"").Append (EscapeGradleString (attribute.Value)).Append ("\".toDouble()\n")
							.Append ("\t\t\t\tnetAndroidAttributeType.isEnum -> netAndroidAttributeType.enumConstants.first { (it as Enum<*>).name == \"").Append (EscapeGradleString (attribute.Value)).Append ("\" }\n")
							.Append ("\t\t\t\torg.gradle.api.Named::class.java.isAssignableFrom(netAndroidAttributeType) -> project.objects.named(netAndroidAttributeType.asSubclass(org.gradle.api.Named::class.java), \"").Append (EscapeGradleString (attribute.Value)).Append ("\")\n")
							.Append ("\t\t\t\telse -> error(\"Cannot restore Gradle variant attribute '").Append (EscapeGradleString (attribute.Name)).Append ("' of type '").Append (EscapeGradleString (attribute.Type)).Append ("'.\")\n")
							.Append ("\t\t\t}\n")
							.Append ("\t\t\tattribute(org.gradle.api.attributes.Attribute.of(\"").Append (EscapeGradleString (attribute.Name)).Append ("\", netAndroidAttributeType), netAndroidAttributeValue)\n")
							.Append ("\t\t}\n");
					}
				}
				gradle.Append ("\t\tisTransitive = false\n\t}\n");
			}
			gradle.Append ("}\n");
			Write (script.Value, gradle.ToString ());
			ownership.Add (new XElement ("AndroidGradleProject",
				new XAttribute ("Include", "$(MSBuildThisFileDirectory)$(MSBuildThisFileName).gradle.kts"),
				new XAttribute ("Bind", "false"),
				new XAttribute ("Pack", "false"),
				new XAttribute ("CreateAndroidLibrary", "false"),
				new XAttribute ("Configuration", "Release"),
				new XAttribute ("ModuleName", ""),
				new XAttribute ("OutputPath", ""),
				new XAttribute ("ResolveDependencies", "true"),
				new XElement ("_AndroidGradlePackage", "true")));
		}
		Write (targets.Value, new XElement ("Project", ownership) + "\n");

		void Write (string path, string content)
		{
			using var stream = new MemoryStream (Encoding.UTF8.GetBytes (content));
			Files.CopyIfStreamChanged (stream, TaskEnvironment.GetAbsolutePath (path), TaskEnvironment);
		}
	}

	static bool HasCustomSelection (ArtifactSelection? selection) =>
		selection is not null &&
		(selection.Selector is not null || selection.Extension != "jar" ||
			selection.Capabilities.Length != 0 || selection.Attributes.Length != 0);
	static string EscapeGradleString (string value) => value.Replace ("\\", "\\\\").Replace ("\"", "\\\"").Replace ("$", "\\$");
	static string GetRestoreArtifactKey (Artifact artifact, ArtifactSelection? selection) =>
		$"{artifact.VersionedArtifactString}\0{JsonSerializer.Serialize (selection)}";

	void WriteReferenceOutputs (string cacheFile, List<ITaskItem> libraries, List<ITaskItem> bindingOnly)
	{
		var path = TaskEnvironment.GetAbsolutePath (cacheFile).GetCanonicalForm ();
		var outputs = new List<ReferenceOutput> ();
		foreach (var library in libraries.Concat (bindingOnly)) {
			string artifact = library.GetMetadata ("_AndroidGradleDependencyArtifact");
			if (!string.Equals (library.GetMetadata ("Pack"), "false", StringComparison.OrdinalIgnoreCase) ||
					!Artifact.TryParse (artifact, allowClassifier: true, out var parsed)) {
				continue;
			}
			string bindingVersion = IsTrue (library, "Bind") ? parsed.Version : library.GetMetadata ("_AndroidGradleUpstreamBindingVersion");
			outputs.Add (new (CanonicalPath (library.ItemSpec), artifact, bindingVersion, ReadArtifactSelection (library)));
		}
		if (outputs.Count == 0 && !File.Exists (path)) {
			return;
		}
		Files.CopyIfStringChanged (JsonSerializer.Serialize (outputs), path);
		ReferenceOutputs = outputs.Select (CreateReferenceItem).ToArray ();
	}

	bool ReadReferenceOutputs ()
	{
		if (ReferenceCacheFile is not { Length: > 0 } cacheFile) {
			return true;
		}
		var path = TaskEnvironment.GetAbsolutePath (cacheFile);
		if (!File.Exists (path)) {
			return true;
		}
		try {
			var outputs = JsonSerializer.Deserialize<ReferenceOutput []> (File.ReadAllBytes (path));
			if (outputs is not null && outputs.All (o => o is not null && o.BindingVersion is not null &&
					Path.IsPathFullyQualified (o.Path) && File.Exists (TaskEnvironment.GetAbsolutePath (o.Path)) &&
					Artifact.TryParse (o.Artifact, allowClassifier: true, out _))) {
				ReferenceOutputs = outputs.Select (CreateReferenceItem).ToArray ();
				return true;
			}
		} catch (JsonException) {
		}
		if (DesignTimeBuild) {
			Log.LogDebugMessage ("Ignoring invalid or stale Gradle reference results '{0}'.", path);
			return true;
		}
		Log.LogCodedError ("XAGRDL1002", Properties.Resources.XAGRDL1002, cacheFile);
		return false;
	}

	static ITaskItem CreateReferenceItem (ReferenceOutput output)
	{
		var item = new TaskItem (output.Path);
		item.SetMetadata ("_AndroidGradleDependencyArtifact", output.Artifact);
		item.SetMetadata ("_AndroidGradleUpstreamBindingVersion", output.BindingVersion);
		SetArtifactSelection (item, output.Selection);
		return item;
	}

	List<DependencyOutput>? ReadDependencies (string manifest)
	{
		if (!File.Exists (TaskEnvironment.GetAbsolutePath (manifest))) {
			return null;
		}
		try {
			using var document = JsonDocument.Parse (File.ReadAllBytes (TaskEnvironment.GetAbsolutePath (manifest)));
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object ||
					!root.TryGetProperty ("schemaVersion", out var version) || version.GetInt32 () != SchemaVersion ||
					!root.TryGetProperty ("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Array) {
				return null;
			}
			var dependencies = new List<DependencyOutput> ();
			foreach (var output in outputs.EnumerateArray ()) {
				if (output.ValueKind != JsonValueKind.Object ||
						!output.TryGetProperty ("origin", out var origin) || origin.GetString () != "dependency" ||
						!output.TryGetProperty ("path", out var p) || p.GetString () is not string path || !Path.IsPathFullyQualified (path) ||
						!output.TryGetProperty ("kind", out var k) || k.GetString () is not ("jar" or "aar") ||
						!string.Equals (Path.GetExtension (path), $".{k.GetString ()}", StringComparison.OrdinalIgnoreCase) ||
						!output.TryGetProperty ("javaArtifact", out var javaArtifact) || !Artifact.TryParse (javaArtifact.GetString (), allowClassifier: true, out var artifact) ||
						!output.TryGetProperty ("bind", out var bind) || !File.Exists (TaskEnvironment.GetAbsolutePath (path))) {
					return null;
				}
				ArtifactSelector? selector = null;
				if (output.TryGetProperty ("artifactSelector", out var artifactSelector) && artifactSelector.ValueKind == JsonValueKind.Object &&
						artifactSelector.TryGetProperty ("name", out var name) && name.GetString () is string artifactName &&
						artifactSelector.TryGetProperty ("type", out var type) && type.GetString () is string artifactType &&
						artifactSelector.TryGetProperty ("extension", out var extension) && extension.GetString () is string artifactExtension) {
					string? classifier = artifactSelector.TryGetProperty ("classifier", out var selectorClassifier) && selectorClassifier.ValueKind == JsonValueKind.String
						? selectorClassifier.GetString () : null;
					selector = new (artifactName, artifactType, artifactExtension, classifier);
				}
				var capabilities = new List<ArtifactCapability> ();
				if (output.TryGetProperty ("variantCapabilities", out var variantCapabilities)) {
					if (variantCapabilities.ValueKind != JsonValueKind.Array) {
						return null;
					}
					foreach (var capability in variantCapabilities.EnumerateArray ()) {
						if (capability.ValueKind != JsonValueKind.Object ||
								!capability.TryGetProperty ("group", out var group) || group.GetString () is not string capabilityGroup ||
								!capability.TryGetProperty ("name", out var capabilityName) || capabilityName.GetString () is not string capabilityId ||
								!capability.TryGetProperty ("version", out var capabilityVersion) || capabilityVersion.GetString () is not string versionString) {
							return null;
						}
						capabilities.Add (new (capabilityGroup, capabilityId, versionString));
					}
				}
				var attributes = new List<ArtifactAttribute> ();
				if (output.TryGetProperty ("variantAttributes", out var variantAttributes)) {
					if (variantAttributes.ValueKind != JsonValueKind.Array) {
						return null;
					}
					foreach (var attribute in variantAttributes.EnumerateArray ()) {
						if (attribute.ValueKind != JsonValueKind.Object ||
								!attribute.TryGetProperty ("name", out var attributeName) || attributeName.GetString () is not string attributeId ||
								!attribute.TryGetProperty ("type", out var attributeType) || attributeType.GetString () is not string typeName ||
								!attribute.TryGetProperty ("value", out var attributeValue) || attributeValue.GetString () is not string valueString) {
							return null;
						}
						if (attributeId == "artifactType") {
							continue;
						}
						attributes.Add (new (attributeId, typeName, valueString));
					}
				}
				var selection = new ArtifactSelection (selector, k.GetString () ?? "jar", capabilities.ToArray (), attributes.ToArray ());
				dependencies.Add (new (path, artifact, bind.GetBoolean (), Selection: selection));
			}
			return dependencies;
		} catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) {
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
		} catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) {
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
