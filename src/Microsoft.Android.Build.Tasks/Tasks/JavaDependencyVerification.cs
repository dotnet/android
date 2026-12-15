#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Java.Interop.Tools.Maven;
using Java.Interop.Tools.Maven.Models;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using NuGet.Versioning;
using Xamarin.Android.Tasks;
using Properties = Xamarin.Android.Tasks.Properties;

namespace Microsoft.Android.Tasks;

public class JavaDependencyVerification : AndroidTask
{
	public override string TaskPrefix => "JDV";

	/// <summary>
	/// Java libraries whose dependencies we are being asked to verify.
	/// </summary>
	public ITaskItem []? AndroidLibraries { get; set; }

	/// <summary>
	/// Additional POM files (like parent POMs) that we should use to resolve dependencies.
	/// </summary>
	public ITaskItem []? AdditionalManifests { get; set; }

	/// <summary>
	/// NuGet packages this project consumes, which may fulfill Java dependencies.
	/// </summary>
	public ITaskItem []? PackageReferences { get; set; }

	/// <summary>
	/// Projects this project references, which may fulfill Java dependencies.
	/// </summary>
	public ITaskItem []? ProjectReferences { get; set; }

	/// <summary>
	/// Dependencies that we should ignore if they are missing.
	/// </summary>
	public ITaskItem []? IgnoredDependencies { get; set; }

	/// <summary>
	/// The file location of 'microsoft-packages.json'.
	/// </summary>
	public string? MicrosoftPackagesFile { get; set; }

	public string? ProjectAssetsLockFile { get; set; }

	public override bool RunTask ()
	{
		// Bail if no <AndroidLibrary> specifies a "Manifest" we need to verify
		if (!(AndroidLibraries?.Select (al => al.GetMetadata ("Manifest")).Any (al => al.HasValue ()) ?? false))
			return true;

		// Populate the POM resolver with the POMs we know about
		var pom_resolver = new MSBuildLoggingPomResolver (Log);
		var poms_to_verify = new List<Artifact> ();

		foreach (var pom in AndroidLibraries ?? [])
			if (pom_resolver.RegisterFromAndroidLibrary (pom) is Artifact art)
				poms_to_verify.Add (art);

		foreach (var pom in AdditionalManifests ?? [])
			pom_resolver.RegisterFromAndroidAdditionalJavaManifest (pom);

		// If there were errors loading the requested POMs, bail
		if (Log.HasLoggedErrors)
			return false;

		// Populate the dependency resolver with every dependency we know about
		var resolver = new DependencyResolver (ProjectAssetsLockFile, Log);

		resolver.AddAndroidLibraries (AndroidLibraries);
		resolver.AddPackageReferences (PackageReferences);
		resolver.AddProjectReferences (ProjectReferences);
		resolver.AddIgnoredDependencies (IgnoredDependencies);

		// Parse microsoft-packages.json so we can provide package recommendations
		var ms_packages = new MicrosoftNuGetPackageFinder (MicrosoftPackagesFile, Log);

		// Verify dependencies
		foreach (var pom in poms_to_verify) {
			if (TryResolveProject (pom, pom_resolver, out var resolved_pom)) {
				foreach (var dependency in resolved_pom.Dependencies.Where (d => (d.IsRuntimeDependency () || d.IsCompileDependency ()) && !d.IsOptional ()))
					resolver.EnsureDependencySatisfied (dependency, ms_packages);
			}
		}

		return !Log.HasLoggedErrors;
	}

	static bool TryResolveProject (Artifact artifact, IProjectResolver resolver, [NotNullWhen (true)]out ResolvedProject? project)
	{
		// ResolvedProject.FromArtifact will throw if a POM cannot be resolved, but our MSBuildLoggingPomResolver
		// has already logged the failure as an MSBuild error.  We don't want to log it again as an unhandled exception.
		try {
			project = ResolvedProject.FromArtifact (artifact, resolver);
			return true;
		} catch (PomNotRegisteredException) {
			project = null;
			return false;
		}
	}
}

class DependencyResolver
{
	readonly Dictionary<string, Artifact> artifacts = new ();
	readonly Dictionary<string, HashSet<string>> ignoredVersions = new ();

	readonly NuGetPackageVersionFinder? finder;
	readonly TaskLoggingHelper log;

	public DependencyResolver (string? lockFile, TaskLoggingHelper log)
	{
		this.log = log;

		if (!lockFile.IsNullOrEmpty () && File.Exists (lockFile))
			finder = NuGetPackageVersionFinder.Create (lockFile, log);
	}

	public bool EnsureDependencySatisfied (ResolvedDependency dependency, MicrosoftNuGetPackageFinder packages)
	{
		if (!dependency.Version.HasValue ())
			log.LogMessage ("Could not determine required version of Java dependency '{0}:{1}'. Validation of this dependency will not take version into account.", dependency.GroupId, dependency.ArtifactId);

		var satisfied = TrySatisfyDependency (dependency);

		if (satisfied)
			return true;

		var suggestion = packages.GetNuGetPackage ($"{dependency.GroupId}:{dependency.ArtifactId}");
		var artifact_spec = dependency.Version.HasValue () ? dependency.VersionedArtifactString : dependency.ArtifactString;

		if (suggestion is string nuget)
			log.LogCodedError ("XA4242", Properties.Resources.XA4242, artifact_spec, nuget);
		else
			log.LogCodedError ("XA4241", Properties.Resources.XA4241, artifact_spec);

		return false;
	}

	public void AddAndroidLibraries (ITaskItem []? tasks)
	{
		foreach (var task in tasks.OrEmpty ()) {
			var id = task.GetMetadataOrDefault ("JavaArtifact", string.Empty);

			if (MavenExtensions.TryParseArtifacts (id, log, out var parsed)) {
				foreach (var art in parsed) {
					log.LogMessage ("Found Java dependency '{0}:{1}' version '{2}' from AndroidLibrary '{3}'", art.GroupId, art.Id, art.Version, task.ItemSpec);
					artifacts.Add (art.ArtifactString, art);
				}
			}
		}
	}

	public void AddPackageReferences (ITaskItem []? tasks)
	{
		foreach (var task in tasks.OrEmpty ()) {

			// See if JavaArtifact override was used
			if (task.TryParseJavaArtifacts ("PackageReference", log, out var explicit_artifacts, out var attributes_specified)) {
				foreach (var explicit_artifact in explicit_artifacts)
					artifacts.Add (explicit_artifact.ArtifactString, explicit_artifact);

				continue;
			}

			// If user tried to specify JavaArtifact, but did it incorrectly, we do not perform any fallback
			if (attributes_specified)
				continue;

			// Try parsing the NuGet metadata for Java version information instead
			var metadata_artifacts = finder?.GetArtifactsInNugetPackage (task.ItemSpec, task.GetMetadataOrDefault ("Version", string.Empty), log);

			foreach (var artifact in metadata_artifacts ?? []) {
				log.LogMessage ("Found Java dependency '{0}:{1}' version '{2}' from PackageReference '{3}'", artifact.GroupId, artifact.Id, artifact.Version, task.ItemSpec);
				artifacts.Add (artifact.ArtifactString, artifact);

				continue;
			}

			log.LogMessage ("No Java artifact information found for PackageReference '{0}'", task.ItemSpec);
		}
	}

	public void AddProjectReferences (ITaskItem []? tasks)
	{
		foreach (var task in tasks.OrEmpty ()) {
			// See if JavaArtifact override was used
			if (task.TryParseJavaArtifacts ("ProjectReference", log, out var explicit_artifacts, out var attributes_specified)) {
				foreach (var explicit_artifact in explicit_artifacts)
					artifacts.Add (explicit_artifact.ArtifactString, explicit_artifact);

				continue;
			}

			// If user tried to specify JavaArtifact, but did it incorrectly, we do not perform any fallback
			if (attributes_specified)
				continue;

			// There currently is no alternate way to figure this out. Perhaps in
			// the future we could somehow parse the project to find it automatically?
		}
	}

	public void AddIgnoredDependencies (ITaskItem []? tasks)
	{
		foreach (var task in tasks.OrEmpty ()) {
			var id = task.ItemSpec;

			if (MavenExtensions.TryParseArtifacts (id, log, out var parsed)) {
				foreach (var art in parsed) {
					log.LogMessage ("Ignoring Java dependency '{0}'", art.VersionedArtifactString);
					if (!ignoredVersions.TryGetValue (art.ArtifactString, out var versions)) {
						versions = new HashSet<string> (StringComparer.Ordinal);
						ignoredVersions.Add (art.ArtifactString, versions);
					}
					versions.Add (art.Version);
				}
			}
		}
	}

	bool TrySatisfyDependency (ResolvedDependency dependency)
	{
		ignoredVersions.TryGetValue (dependency.ArtifactString, out var versions);
		if (!dependency.Version.HasValue ())
			return artifacts.ContainsKey (dependency.ArtifactString) || versions is not null;

		var dep_versions = MavenVersionRange.Parse (dependency.Version);

		if (artifacts.TryGetValue (dependency.ArtifactString, out var artifact) && ContainsVersion (artifact.Version))
			return true;

		return versions?.Any (ContainsVersion) == true;

		bool ContainsVersion (string version) => dep_versions.Any (r => r.ContainsVersion (MavenVersion.Parse (version)));
	}
}

class MSBuildLoggingPomResolver : IProjectResolver
{
	readonly TaskLoggingHelper logger;
	readonly Dictionary<string, Project> poms = new ();

	public MSBuildLoggingPomResolver (TaskLoggingHelper logger)
	{
		this.logger = logger;
	}

	public Artifact? RegisterFromAndroidLibrary (ITaskItem item)
	{
		var pom_file = item.GetMetadata ("Manifest");

		if (!pom_file.HasValue ())
			return null;

		return RegisterFromTaskItem (item, "AndroidLibrary", pom_file);
	}

	public Artifact? RegisterFromAndroidAdditionalJavaManifest (ITaskItem item)
		=> RegisterFromTaskItem (item, "AndroidAdditionalJavaManifest", item.ItemSpec);

	Artifact? RegisterFromTaskItem (ITaskItem item, string itemName, string filename)
	{
		item.TryParseJavaArtifact (itemName, logger, out var artifact, out var _);

		if (!File.Exists (filename)) {
			logger.LogCodedError ("XA4245", Properties.Resources.XA4245, filename);
			return null;
		}

		try {
			using (var file = File.OpenRead (filename)) {
				var project = Project.Load (file);

				// POMs may inherit GroupId/Version from a <parent> element, so fall back to
				// the parent's values when the project itself doesn't declare them. (Without
				// this, building an Artifact would fail validation with an empty coordinate.)
				var groupId = project.GroupId.HasValue () ? project.GroupId : (project.Parent?.GroupId ?? "");
				var version = project.Version.HasValue () ? project.Version : (project.Parent?.Version ?? "");
				var registered_artifact = new Artifact (groupId, project.ArtifactId ?? "", version);

				// Return the registered artifact, preferring any overrides specified in the task item
				var final_artifact = new Artifact (
					artifact?.GroupId ?? registered_artifact.GroupId,
					artifact?.Id ?? registered_artifact.Id,
					artifact?.Version ?? registered_artifact.Version
				);

				// Use index instead of Add to handle duplicates
				poms [final_artifact.VersionedArtifactString] = project;

				logger.LogDebugMessage ("Registered POM for artifact '{0}' from '{1}'", final_artifact, filename);

				return final_artifact;
			}
		} catch (Exception ex) {
			logger.LogCodedError ("XA4246", Properties.Resources.XA4246, filename, ex.Message);
			return null;
		}
	}

	public Project Resolve (Artifact artifact)
	{
		if (poms.TryGetValue (artifact.VersionedArtifactString, out var project))
			return project;

		logger.LogCodedError ("XA4247", Properties.Resources.XA4247, artifact);

		throw new PomNotRegisteredException ($"No POM registered for {artifact}");
	}
}

// Thrown after MSBuildLoggingPomResolver has already logged XA4247
class PomNotRegisteredException : InvalidOperationException
{
	public PomNotRegisteredException (string message) : base (message)
	{
	}
}

partial class MicrosoftNuGetPackageFinder
{
	readonly PackageListFile? package_list;

	public MicrosoftNuGetPackageFinder (string? file, TaskLoggingHelper log)
	{
		if (file is null || !File.Exists (file)) {
			log.LogMessage ("'microsoft-packages.json' file not found, Android NuGet suggestions will not be provided");
			return;
		}

		try {
			var json = File.ReadAllText (file);
			package_list = JsonSerializer.Deserialize<PackageListFile> (json, PackageListFileContext.Default.PackageListFile);
		} catch (Exception ex) {
			log.LogMessage ("There was an error reading 'microsoft-packages.json', Android NuGet suggestions will not be provided: {0}", ex);
		}
	}

	public string? GetNuGetPackage (string javaId)
	{
		return package_list?.Packages?.FirstOrDefault (p => p.JavaId?.Equals (javaId, StringComparison.OrdinalIgnoreCase) == true)?.NuGetId;
	}

	public class PackageListFile
	{
		public List<Package>? Packages { get; set; }
	}

	public class Package
	{
		public string? JavaId { get; set; }
		public string? NuGetId { get; set; }
	}

	[JsonSourceGenerationOptions(
		AllowTrailingCommas = true,
		WriteIndented = true,
		PropertyNameCaseInsensitive = true
	)]
	[JsonSerializable(typeof(PackageListFile))]
	[JsonSerializable(typeof(List<Package>))]
	[JsonSerializable(typeof(string))]
	internal partial class PackageListFileContext : JsonSerializerContext
	{
	}
}

public partial class NuGetPackageVersionFinder
{
	static readonly string [] PackageAssetGroups = ["runtime", "runtimeTargets", "build", "buildMultitargeting", "buildTransitive"];

	readonly Dictionary<string, Dictionary<NuGetVersion, Package>> libraries = new (StringComparer.OrdinalIgnoreCase);
	readonly Dictionary<string, string []> target_libraries = new (StringComparer.OrdinalIgnoreCase);
	readonly string [] package_folders;
	readonly TaskEnvironment taskEnvironment;

	[GeneratedRegex (@"artifact(?:_versioned)?=(?<GroupId>[^:\s;,]+):(?<ArtifactId>[^:\s;,]+):(?<Version>[^:\s;,]+)", RegexOptions.Compiled, 5000)]
	static partial Regex TagRegex { get; }

	NuGetPackageVersionFinder (JsonElement lockFile, TaskEnvironment taskEnvironment)
	{
		this.taskEnvironment = taskEnvironment;
		if (lockFile.TryGetProperty ("targets", out var targets)) {
			foreach (var target in targets.EnumerateObject ())
				target_libraries.Add (target.Name, target.Value.EnumerateObject ()
					.Where (entry => entry.Value.TryGetProperty ("type", out var type) && type.GetString () == "package" && HasSelectedAssets (entry.Value))
					.Select (entry => entry.Name).ToArray ());
		}
		if (lockFile.TryGetProperty ("project", out var project) && project.TryGetProperty ("frameworks", out var frameworks)) {
			foreach (var framework in frameworks.EnumerateObject ()) {
				if (framework.Value.TryGetProperty ("targetAlias", out var alias) && alias.ValueKind == JsonValueKind.String &&
						alias.GetString () is string targetAlias && target_libraries.TryGetValue (framework.Name, out var packages)) {
					target_libraries [targetAlias] = packages;
				}
			}
		}
		package_folders = lockFile.TryGetProperty ("packageFolders", out var folders)
			? folders.EnumerateObject ().Select (folder => folder.Name).ToArray ()
			: [];

		if (!lockFile.TryGetProperty ("libraries", out var entries))
			return;

		foreach (var entry in entries.EnumerateObject ()) {
			var separator = entry.Name.LastIndexOf ('/');
			if (separator <= 0 || !NuGetVersion.TryParse (entry.Name.Substring (separator + 1), out var version) || version is null)
				throw new JsonException ($"Invalid NuGet library '{entry.Name}' in assets file.");

			var name = entry.Name.Substring (0, separator);
			var path = entry.Value.TryGetProperty ("path", out var package_path) ? package_path.GetString () : null;
			var nuspec = entry.Value.TryGetProperty ("files", out var files)
				? files.EnumerateArray ().Select (file => file.GetString ()).FirstOrDefault (file => file?.EndsWith (".nuspec", StringComparison.OrdinalIgnoreCase) == true)
				: null;

			if (nuspec is not null && path is null)
				throw new JsonException ($"Missing package path for NuGet library '{entry.Name}' in assets file.");

			if (!libraries.TryGetValue (name, out var versions)) {
				versions = new ();
				libraries.Add (name, versions);
			}

			if (!versions.ContainsKey (version))
				versions.Add (version, new Package (path, nuspec));
		}
	}

	static bool HasSelectedAssets (JsonElement entry)
	{
		foreach (string name in PackageAssetGroups) {
			if (entry.TryGetProperty (name, out var assets) && assets.ValueKind == JsonValueKind.Object &&
					assets.EnumerateObject ().Any (asset => Path.GetFileName (asset.Name) != "_._")) {
				return true;
			}
		}
		return false;
	}

	public static NuGetPackageVersionFinder? Create (string filename, TaskLoggingHelper log)
		=> Create (filename, log, TaskEnvironment.Fallback);

	public static NuGetPackageVersionFinder? Create (string filename, TaskLoggingHelper log, TaskEnvironment taskEnvironment)
	{
		ArgumentNullException.ThrowIfNull (taskEnvironment);
		try {
			using var stream = File.OpenRead (taskEnvironment.GetAbsolutePath (filename));
			using var document = JsonDocument.Parse (stream, new JsonDocumentOptions {
				AllowTrailingCommas = true,
				CommentHandling = JsonCommentHandling.Skip,
			});
			return new NuGetPackageVersionFinder (document.RootElement, taskEnvironment);
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) {
			log.LogMessage ("Could not parse NuGet lock file. Java dependencies fulfilled by NuGet packages may not be available: '{0}'.", e.Message);
			return null;
		}
	}

	public List<Artifact> GetArtifactsInNugetPackage (string library, string version, TaskLoggingHelper log)
	{
		var artifacts = new List<Artifact> ();
		Package? package = null;

		if (libraries.TryGetValue (library, out var versions)) {
			if (version.IsNullOrEmpty ()) {
				// Central Package Management leaves PackageReference.Version empty.
				if (versions.Count == 1)
					package = versions.Values.Single ();
				else
					log.LogMessage ("Multiple versions of NuGet package '{0}' were restored: {1}. Specify JavaArtifact metadata on the PackageReference to identify its Java dependencies.", library, string.Join (", ", versions.Keys));
			} else if (NuGetVersion.TryParse (version, out var parsed_version) && parsed_version is not null) {
				versions.TryGetValue (parsed_version, out package);
			}
		}

		if (package is null) {
			log.LogCodedError ("XA4248", Properties.Resources.XA4248, library, version);
			return artifacts;
		}

		foreach (var path in package_folders)
			AddArtifactsFromNuspec (artifacts, path, package);

		return artifacts;
	}

	internal List<Artifact>? GetArtifactsInTargetFramework (string targetFramework, ITaskItem []? packageReferences, TaskLoggingHelper log)
	{
		if (!target_libraries.TryGetValue (targetFramework, out var packages))
			return null;

		var artifacts = new List<Artifact> ();
		foreach (var package in packages) {
			var separator = package.LastIndexOf ('/');
			if (separator <= 0 || separator == package.Length - 1) {
				log.LogMessage ("Invalid NuGet target package '{0}' in assets file.", package);
				return null;
			}
			string name = package.Substring (0, separator);
			string version = package.Substring (separator + 1);
			var packageReference = packageReferences?.FirstOrDefault (reference =>
				string.Equals (reference.ItemSpec, name, StringComparison.OrdinalIgnoreCase));
			if (packageReference is not null) {
				if (packageReference.TryParseJavaArtifacts ("PackageReference", log, out var overriddenArtifacts, out var overrideSpecified)) {
					artifacts.AddRange (overriddenArtifacts);
					continue;
				}
				if (overrideSpecified)
					continue;
			}
			artifacts.AddRange (GetArtifactsInNugetPackage (name, version, log));
		}
		return artifacts;
	}

	void AddArtifactsFromNuspec (List<Artifact> artifacts, string nugetPackagePath, Package package)
	{
		// Check NuGet tags
		if (package.Path is not string path || package.Nuspec is not string filename)
			return;

		var nuspec = Path.Combine (nugetPackagePath, path, filename);

		if (!File.Exists (taskEnvironment.GetAbsolutePath (nuspec)))
			return;

		using var stream = File.OpenRead (taskEnvironment.GetAbsolutePath (nuspec));
		var root = XDocument.Load (stream).Root ?? throw new InvalidDataException ($"Missing root element in NuGet specification '{nuspec}'.");
		var metadata = root.Elements ().FirstOrDefault (element => element.Name.LocalName.Equals ("metadata", StringComparison.OrdinalIgnoreCase));
		var tags = metadata?.Elements ().FirstOrDefault (element => element.Name.LocalName.Equals ("tags", StringComparison.OrdinalIgnoreCase))?.Value ?? "";

		AddArtifactsFromNuspecTags (artifacts, tags);

		// TODO: Define a well-known file that can be included in the package like "java-package.txt"
	}

	sealed class Package
	{
		public Package (string? path, string? nuspec)
		{
			Path = path;
			Nuspec = nuspec;
		}

		public string? Path { get; }
		public string? Nuspec { get; }
	}

	public static void AddArtifactsFromNuspecTags (List<Artifact> artifacts, string tags)
	{
		// Try the first tag format
		try {
			var matches = TagRegex.Matches (tags);

			if (matches is null || matches.Count == 0)
				return;

			foreach (Match match in matches) {
				var artifact = new Artifact (match.Groups ["GroupId"].Value, match.Groups ["ArtifactId"].Value, match.Groups ["Version"].Value);

				if (!artifacts.Any (a => a.VersionedArtifactString == artifact.VersionedArtifactString))
					artifacts.Add (artifact);
			}
		} catch (RegexMatchTimeoutException) {
			return;
		}
	}
}
