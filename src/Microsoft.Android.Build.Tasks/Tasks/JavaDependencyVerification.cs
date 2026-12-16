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

	public ITaskItem []? GradleDependencies { get; set; }

	/// <summary>
	/// The file location of 'microsoft-packages.json'.
	/// </summary>
	public string? MicrosoftPackagesFile { get; set; }

	public string? ProjectAssetsLockFile { get; set; }
	public string? TargetFramework { get; set; }
	public string? RuntimeIdentifier { get; set; }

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
		var resolver = new DependencyResolver (ProjectAssetsLockFile, TaskEnvironment.Fallback, TargetFramework, RuntimeIdentifier, Log);

		resolver.AddAndroidLibraries (AndroidLibraries);
		resolver.AddPackageReferences (PackageReferences);
		resolver.AddProjectReferences (ProjectReferences);
		resolver.AddIgnoredDependencies (IgnoredDependencies);
		resolver.AddGradleDependencies (GradleDependencies);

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
	readonly Dictionary<string, List<ArtifactProvider>> artifacts = new (StringComparer.Ordinal);
	readonly Dictionary<string, Artifact> gradleArtifacts = new (StringComparer.Ordinal);

	readonly NuGetPackageVersionFinder? finder;
	readonly bool hasAssetsFile;
	readonly bool hasActiveTarget;
	readonly TaskLoggingHelper log;

	public DependencyResolver (string? lockFile, TaskEnvironment environment, string? targetFramework, string? runtimeIdentifier, TaskLoggingHelper log)
	{
		this.log = log;
		hasAssetsFile = lockFile is string assetsFile && File.Exists (assetsFile);
		hasActiveTarget = hasAssetsFile && targetFramework is { Length: > 0 };

		if (hasAssetsFile && lockFile is string file)
			finder = NuGetPackageVersionFinder.Create (file, log, environment, targetFramework, runtimeIdentifier);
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
		if (dependency.Classifier.HasValue ())
			artifact_spec += $":{dependency.Classifier}";

		if (suggestion is string nuget)
			log.LogCodedError ("XA4242", Properties.Resources.XA4242, artifact_spec, nuget);
		else
			log.LogCodedError ("XA4241", Properties.Resources.XA4241, artifact_spec);

		return false;
	}

	public void AddAndroidLibraries (ITaskItem []? tasks)
	{
		foreach (var task in tasks.OrEmpty ()) {
			if (MavenExtensions.TryParseArtifacts (task.GetJavaArtifactSpecs (), log, out var parsed)) {
				foreach (var art in parsed) {
					log.LogMessage ("Found Java dependency '{0}:{1}' version '{2}' from AndroidLibrary '{3}'", art.GroupId, art.Id, art.Version, task.ItemSpec);
					AddArtifact (art, string.Equals (task.GetMetadata ("Bind"), "true", StringComparison.OrdinalIgnoreCase));
				}
			}
		}
	}

	public void AddPackageReferences (ITaskItem []? tasks)
	{
		foreach (var task in tasks.OrEmpty ()) {
			if (!task.IncludesBindingAssets ())
				continue;
			if (hasActiveTarget && (finder is null || !finder.HasBindingAssets (task.ItemSpec)))
				continue;

			// See if JavaArtifact override was used
			if (task.TryParseJavaArtifacts ("PackageReference", log, out var explicit_artifacts, out var attributes_specified)) {
				foreach (var explicit_artifact in explicit_artifacts)
					AddArtifact (explicit_artifact);

				continue;
			}

			// If user tried to specify JavaArtifact, but did it incorrectly, we do not perform any fallback
			if (attributes_specified)
				continue;

			// Try parsing the NuGet metadata for Java version information instead
			var metadata_artifacts = finder?.GetArtifactsInNugetPackage (task.ItemSpec, task.GetMetadataOrDefault ("Version", string.Empty), log);

			foreach (var artifact in metadata_artifacts ?? []) {
				log.LogMessage ("Found Java dependency '{0}:{1}' version '{2}' from PackageReference '{3}'", artifact.GroupId, artifact.Id, artifact.Version, task.ItemSpec);
				AddArtifact (artifact);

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
					AddArtifact (explicit_artifact);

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
					AddArtifact (art);
				}
			}
		}
	}

	void AddArtifact (Artifact artifact)
		=> AddArtifact (artifact, true);

	void AddArtifact (Artifact artifact, bool isManagedBinding)
	{
		string identity = ResolveAndroidGradleOutputs.GetArtifactIdentity (artifact);
		if (!artifacts.TryGetValue (identity, out var providers)) {
			artifacts.Add (identity, providers = []);
		}
		providers.Add (new (artifact, isManagedBinding));
	}

	public void AddGradleDependencies (ITaskItem []? tasks)
	{
		foreach (var item in tasks.OrEmpty ()) {
			string coordinate = item.GetMetadata ("_AndroidGradleDependencyArtifact");
			if (Artifact.TryParse (coordinate, allowClassifier: true, out var artifact)) {
				gradleArtifacts.TryAdd (ResolveAndroidGradleOutputs.GetArtifactIdentity (artifact), artifact);
			} else {
				log.LogCodedError ("XA4249", Properties.Resources.XA4249, coordinate);
			}
		}
	}

	bool TrySatisfyDependency (ResolvedDependency dependency)
	{
		string identity = ResolveAndroidGradleOutputs.GetArtifactIdentity (dependency.ArtifactString, dependency.Classifier);
		if (!dependency.Version.HasValue ())
			return HasProvider (identity) || HasManagedBinding (dependency.ArtifactString) || gradleArtifacts.ContainsKey (identity);

		var dep_versions = MavenVersionRange.Parse (dependency.Version);

		return Matches (identity) ||
			(identity != dependency.ArtifactString && MatchesManagedBinding (dependency.ArtifactString)) ||
			(gradleArtifacts.TryGetValue (identity, out var gradleArtifact) && MatchesVersion (gradleArtifact));

		bool Matches (string key) => artifacts.TryGetValue (key, out var providers) && providers.Any (provider => MatchesVersion (provider.Artifact));
		bool MatchesManagedBinding (string key) => artifacts.TryGetValue (key, out var providers) && providers.Any (provider => provider.IsManagedBinding && MatchesVersion (provider.Artifact));
		bool HasProvider (string key) => artifacts.TryGetValue (key, out var providers) && providers.Count != 0;
		bool HasManagedBinding (string key) => artifacts.TryGetValue (key, out var providers) && providers.Any (provider => provider.IsManagedBinding);
		bool MatchesVersion (Artifact artifact)
		{
			var version = MavenVersion.Parse (artifact.Version);
			return dep_versions.Any (range => range.ContainsVersion (version));
		}
	}

	record ArtifactProvider (Artifact Artifact, bool IsManagedBinding);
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
	readonly Dictionary<string, Dictionary<NuGetVersion, Package>> libraries = new (StringComparer.OrdinalIgnoreCase);
	readonly HashSet<string> targetPackagesWithRuntimeAssets = new (StringComparer.OrdinalIgnoreCase);
	readonly string [] package_folders;
	readonly TaskEnvironment environment;

	internal List<(string Name, string Version)> TargetPackages { get; } = [];

	internal bool HasBindingAssets (string packageName)
		=> TargetPackages.Any (package => string.Equals (package.Name, packageName, StringComparison.OrdinalIgnoreCase));

	internal bool HasRuntimeAssets (string packageName)
		=> targetPackagesWithRuntimeAssets.Contains (packageName);

	[GeneratedRegex (@"artifact(?:_versioned)?=(?<GroupId>[^:\s;,]+):(?<ArtifactId>[^:\s;,]+):(?<Version>[^:\s;,]+)(?::(?<Classifier>[^:\s;,]+))?(?=$|[\s;,])", RegexOptions.Compiled, 5000)]
	static partial Regex TagRegex { get; }

	NuGetPackageVersionFinder (JsonElement lockFile, TaskEnvironment environment, string? targetFramework, string? runtimeIdentifier)
	{
		this.environment = environment;
		package_folders = lockFile.TryGetProperty ("packageFolders", out var folders)
			? folders.EnumerateObject ().Select (folder => folder.Name).ToArray ()
			: [];

		if (!lockFile.TryGetProperty ("libraries", out var entries))
			return;

		static bool HasAssets (JsonElement package, string name)
		{
			return package.TryGetProperty (name, out var assets) && assets.ValueKind == JsonValueKind.Object &&
				assets.EnumerateObject ().Any (asset => !string.Equals (asset.Name.Split ('/').Last (), "_._", StringComparison.Ordinal));
		}

		static bool HasBindingAssets (JsonElement package) => HasAssets (package, "compile") || HasAssets (package, "runtime");

		static bool HasRuntimeAssets (JsonElement package) => HasAssets (package, "runtime") || HasAssets (package, "runtimeTargets");

		if (targetFramework is not null && lockFile.TryGetProperty ("targets", out var targets)) {
			string target = GetTargetName (lockFile, targetFramework);
			if (!string.IsNullOrEmpty (runtimeIdentifier)) {
				target += $"/{runtimeIdentifier}";
			}
			if (!targets.TryGetProperty (target, out var packages)) {
				throw new JsonException ($"No target '{target}' in the NuGet assets file.");
			}
			foreach (var package in packages.EnumerateObject ()) {
				if (package.Value.TryGetProperty ("type", out var type) && type.GetString () == "package" && HasBindingAssets (package.Value)) {
					int separator = package.Name.LastIndexOf ('/');
					if (separator <= 0) {
						throw new JsonException ($"Invalid NuGet package '{package.Name}' in target '{target}'.");
					}
					string packageName = package.Name.Substring (0, separator);
					TargetPackages.Add ((packageName, package.Name.Substring (separator + 1)));
					if (HasRuntimeAssets (package.Value))
						targetPackagesWithRuntimeAssets.Add (packageName);
				}
			}
		}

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

	static string GetTargetName (JsonElement lockFile, string targetFramework)
	{
		if (lockFile.TryGetProperty ("project", out var project) && project.TryGetProperty ("frameworks", out var frameworks)) {
			foreach (var framework in frameworks.EnumerateObject ()) {
				if (framework.Value.TryGetProperty ("targetAlias", out var alias) &&
						string.Equals (targetFramework, alias.GetString (), StringComparison.OrdinalIgnoreCase)) {
					return framework.Name;
				}
			}
		}
		return targetFramework;
	}

	public static NuGetPackageVersionFinder? Create (string filename, TaskLoggingHelper log) => Create (filename, log, TaskEnvironment.Fallback, null, null);

	internal static NuGetPackageVersionFinder? Create (string filename, TaskLoggingHelper log, TaskEnvironment environment, string? targetFramework, string? runtimeIdentifier)
	{
		try {
			using var stream = File.OpenRead (environment.GetAbsolutePath (filename));
			using var document = JsonDocument.Parse (stream, new JsonDocumentOptions {
				AllowTrailingCommas = true,
				CommentHandling = JsonCommentHandling.Skip,
			});
			return new NuGetPackageVersionFinder (document.RootElement, environment, targetFramework, runtimeIdentifier);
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

	void AddArtifactsFromNuspec (List<Artifact> artifacts, string nugetPackagePath, Package package)
	{
		// Check NuGet tags
		if (package.Path is not string path || package.Nuspec is not string filename)
			return;

		var nuspec = environment.GetAbsolutePath (Path.Combine (nugetPackagePath, path, filename));

		if (!File.Exists (nuspec))
			return;

		var root = XDocument.Load (nuspec).Root ?? throw new InvalidDataException ($"Missing root element in NuGet specification '{nuspec}'.");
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
				string coordinate = $"{match.Groups ["GroupId"].Value}:{match.Groups ["ArtifactId"].Value}:{match.Groups ["Version"].Value}";
				if (match.Groups ["Classifier"].Success)
					coordinate += $":{match.Groups ["Classifier"].Value}";
				if (!Artifact.TryParse (coordinate, allowClassifier: true, out var artifact))
					continue;

				if (!artifacts.Any (a => a.VersionedArtifactString == artifact.VersionedArtifactString))
					artifacts.Add (artifact);
			}
		} catch (RegexMatchTimeoutException) {
			return;
		}
	}
}
