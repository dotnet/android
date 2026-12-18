using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Xamarin.Android.Tasks;
using Properties = Xamarin.Android.Tasks.Properties;

namespace Microsoft.Android.Tasks;

[MSBuildMultiThreadableTask]
public partial class PrepareAndroidGradleProjects : MultithreadedAndroidTask
{
	[GeneratedRegex (""""(?<string>""".*?"""|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')|(?<comment>/\*.*?\*/|//[^\r\n]*)"""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
	static partial Regex GradleCommentsAndStrings { get; }

	[GeneratedRegex ("""(?s)\bplugins\s*\{(?<plugins>[^{}]*)\}""", RegexOptions.CultureInvariant)]
	static partial Regex GradlePluginsBlock { get; }

	[GeneratedRegex ("""\bbuildscript\s*\{""", RegexOptions.CultureInvariant)]
	static partial Regex GradleBuildscriptBlock { get; }

	[GeneratedRegex ("""id\s*\(?\s*["']com\.android\.(?:library|application)["']\s*\)?\s*version\b""", RegexOptions.CultureInvariant)]
	static partial Regex ExplicitAgpVersion { get; }

	[GeneratedRegex ("""(?:(?:id\s*\(?\s*["']org\.jetbrains\.kotlin\.(?:android|jvm)["']\s*\)?)|(?:kotlin\s*\(\s*["'](?:android|jvm)["']\s*\)))\s*version\b""", RegexOptions.CultureInvariant)]
	static partial Regex ExplicitKotlinVersion { get; }

	[GeneratedRegex ("""alias\s*\(\s*libs\.plugins\.(?<alias>[\w.]+)""", RegexOptions.CultureInvariant)]
	static partial Regex PluginAlias { get; }

	public override string TaskPrefix => "PAGP";

	[Required]
	public ITaskItem [] Projects { get; set; } = [];

	[Required]
	public string SdkWrapperDirectory { get; set; } = "";

	public string? WrapperDirectory { get; set; }

	[Required]
	public string PluginVersion { get; set; } = "";

	[Required]
	public string KotlinVersion { get; set; } = "";

	public string? RepositoryUrl { get; set; }

	public string? DefaultNamespace { get; set; }
	public string? CompileSdk { get; set; }
	public string? MinSdk { get; set; }
	public string? InitScriptPath { get; set; }
	/// <summary>False when the user sets a custom init script. Gradle then always runs, because the script can add work.</summary>
	public bool DefaultInitScript { get; set; } = true;
	public string? AndroidSdkDirectory { get; set; }
	public string? JavaSdkDirectory { get; set; }
	public string? ProjectAssetsLockFile { get; set; }
	public string? TargetFramework { get; set; }
	public ITaskItem []? PackageReferences { get; set; }

	[Output]
	public ITaskItem []? PreparedProjects { get; set; }

	[Output]
	public ITaskItem []? GeneratedFiles { get; set; }

	public override bool RunTask ()
	{
		var projects = new System.Collections.Generic.List<ITaskItem> ();
		var files = new System.Collections.Generic.List<ITaskItem> ();
		string [] dependencies = [];
		if (Projects.Any (project => !string.Equals (project.GetMetadata ("ImportNuGetDependencies"), "false", StringComparison.OrdinalIgnoreCase)) &&
				!string.IsNullOrEmpty (ProjectAssetsLockFile) && !string.IsNullOrEmpty (TargetFramework)) {
			var finder = NuGetPackageVersionFinder.Create (ProjectAssetsLockFile, Log, TaskEnvironment);
			var artifacts = finder?.GetArtifactsInTargetFramework (TargetFramework, PackageReferences, Log);
			if (artifacts is null) {
				Log.LogCodedError ("XAGRDL1006", Properties.Resources.XAGRDL1006, ProjectAssetsLockFile, TargetFramework);
				return false;
			}
			dependencies = artifacts
				.Select (artifact => artifact.VersionedArtifactString).Distinct (StringComparer.Ordinal)
				.OrderBy (artifact => artifact, StringComparer.Ordinal).ToArray ();
		}
		string tool = OperatingSystem.IsWindows () ? "gradlew.bat" : "gradlew";
		foreach (var input in Projects) {
			var project = new TaskItem (input);
			string buildFile = TaskEnvironment.GetAbsolutePath (input.ItemSpec).GetCanonicalForm ().Value;
			if (!File.Exists (TaskEnvironment.GetAbsolutePath (buildFile))) {
				Log.LogCodedError ("XA0116", Properties.Resources.XA0116, buildFile);
				continue;
			}
			string directory = Path.GetDirectoryName (buildFile) ?? throw new InvalidOperationException (buildFile);
			string output = TaskEnvironment.GetAbsolutePath (input.GetMetadata ("OutputPath")).GetCanonicalForm ().Value;
			string wrapper = !string.IsNullOrEmpty (WrapperDirectory) ?
				Path.Combine (TaskEnvironment.GetAbsolutePath (WrapperDirectory), tool) :
				File.Exists (TaskEnvironment.GetAbsolutePath (Path.Combine (directory, tool))) ? Path.Combine (directory, tool) :
				Path.Combine (TaskEnvironment.GetAbsolutePath (SdkWrapperDirectory), tool);
			if (!File.Exists (TaskEnvironment.GetAbsolutePath (wrapper))) {
				Log.LogCodedError ("XAGRDL1000", Properties.Resources.XAGRDL1000, directory);
				continue;
			}
			string module = project.GetMetadata ("ModuleName");
			bool noOp = false;
			if (module.Length == 0 && !File.Exists (TaskEnvironment.GetAbsolutePath (Path.Combine (directory, "settings.gradle"))) &&
					!File.Exists (TaskEnvironment.GetAbsolutePath (Path.Combine (directory, "settings.gradle.kts")))) {
				noOp = DefaultInitScript && IsNoOp (buildFile, Path.Combine (directory, "src"));
				string root = Path.Combine (output, "root");
				string relativeBuildFile = Path.GetRelativePath (TaskEnvironment.GetAbsolutePath ("."), buildFile).Replace ('\\', '/');
				module = "module-" + Convert.ToHexString (SHA256.HashData (Encoding.UTF8.GetBytes (relativeBuildFile))).Substring (0, 16).ToLowerInvariant ();
				string catalog = Path.Combine (directory, "gradle", "libs.versions.toml");
				string versionCatalog = File.Exists (TaskEnvironment.GetAbsolutePath (catalog)) ?
					$"versionCatalogs {{ create(\"libs\") {{ from(files({Literal (catalog)})) }} }}" : "";
				Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (root));
				string repository = string.IsNullOrEmpty (RepositoryUrl) ?
					"""
					if (System.getenv("RUNNINGONCI") == "true") {
					    maven { url = uri("https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-public-maven/maven/v1") }
					} else {
					    google()
					    mavenCentral()
					}
					""" :
					$"maven {{ url = uri({Literal (RepositoryUrl)}) }}";
				string settings = $$"""
					pluginManagement {
					    plugins {
					        id("com.android.library") version {{Literal (PluginVersion)}}
					        id("com.android.application") version {{Literal (PluginVersion)}}
					        id("org.jetbrains.kotlin.android") version {{Literal (KotlinVersion)}}
					        id("org.jetbrains.kotlin.jvm") version {{Literal (KotlinVersion)}}
					    }
					    repositories {
					        {{repository}}
					        {{(string.IsNullOrEmpty (RepositoryUrl) ? "if (System.getenv(\"RUNNINGONCI\") != \"true\") { gradlePluginPortal() }" : "")}}
					    }
					}
					dependencyResolutionManagement {
					    repositories {
					        {{repository}}
					    }
					    {{versionCatalog}}
					}
					rootProject.name = "net-android"
					include({{Literal (":" + module)}})
					project({{Literal (":" + module)}}).projectDir = file({{Literal (directory)}})
					project({{Literal (":" + module)}}).buildFileName = {{Literal (Path.GetFileName (buildFile))}}

					""";
				Write (Path.Combine (root, "settings.gradle.kts"), settings);
				string buildScript = GradleCommentsAndStrings.Replace (File.ReadAllText (TaskEnvironment.GetAbsolutePath (buildFile)),
					match => match.Groups ["comment"].Success ? "" : match.Value);
				var pluginsBlock = GradlePluginsBlock.Match (buildScript);
				string declaredPlugins = pluginsBlock.Success ? pluginsBlock.Groups ["plugins"].Value : "";
				bool loadPinnedPlugins = !GradleBuildscriptBlock.IsMatch (buildScript);
				string? agpAlias = FindPluginAlias (declaredPlugins, "android.library", "android.application", "agp");
				string? kotlinAlias = FindPluginAlias (declaredPlugins, "kotlin.android", "kotlin.jvm");
				bool loadAgp = loadPinnedPlugins && !ExplicitAgpVersion.IsMatch (declaredPlugins) &&
					agpAlias is null;
				bool loadKotlin = loadPinnedPlugins && !ExplicitKotlinVersion.IsMatch (declaredPlugins) &&
					kotlinAlias is null;
				var pinnedPlugins = new StringBuilder ();
				if (loadAgp) {
					pinnedPlugins.Append ("    id(\"com.android.library\") version ").Append (Literal (PluginVersion)).AppendLine (" apply false");
					pinnedPlugins.Append ("    id(\"com.android.application\") version ").Append (Literal (PluginVersion)).AppendLine (" apply false");
				} else if (loadPinnedPlugins && agpAlias is not null) {
					pinnedPlugins.Append ("    alias(libs.plugins.").Append (agpAlias).AppendLine (") apply false");
				}
				if (loadKotlin) {
					pinnedPlugins.Append ("    kotlin(\"jvm\") version ").Append (Literal (KotlinVersion)).AppendLine (" apply false");
				} else if (loadPinnedPlugins && kotlinAlias is not null) {
					pinnedPlugins.Append ("    alias(libs.plugins.").Append (kotlinAlias).AppendLine (") apply false");
				}
				string rootBuild = pinnedPlugins.Length == 0 ? "" : $"plugins {{{Environment.NewLine}{pinnedPlugins}}}{Environment.NewLine}";
				Write (Path.Combine (root, "build.gradle.kts"), rootBuild);
				string gradleProperties = Path.Combine (directory, "gradle.properties");
				Write (Path.Combine (root, "gradle.properties"),
					File.Exists (TaskEnvironment.GetAbsolutePath (gradleProperties)) ?
						File.ReadAllText (TaskEnvironment.GetAbsolutePath (gradleProperties)) : "");
				directory = root;
				project.SetMetadata ("_AndroidGradleSyntheticModule", module);
			}
			project.SetMetadata ("_AndroidGradleWrapperPath", wrapper);
			project.SetMetadata ("_AndroidGradleProjectDirectory", directory);
			project.SetMetadata ("_AndroidGradleAssembleTask", $"{(module.Length == 0 ? "" : module + ":")}assemble{project.GetMetadata ("Configuration")}");
			project.SetMetadata ("_AndroidGradleIsNoOp", noOp ? "true" : "false");
			project.SetMetadata ("OutputPath", Path.TrimEndingDirectorySeparator (output) + Path.DirectorySeparatorChar);
			// Only the values that Gradle uses. Changes to other MSBuild properties do not run Gradle again.
			string projectDependencies = string.Equals (input.GetMetadata ("ImportNuGetDependencies"), "false", StringComparison.OrdinalIgnoreCase)
				? ""
				: string.Join ("\n", dependencies);
			Write (Path.Combine (output, "nuget-dependencies.txt"), projectDependencies);
			Write (Path.Combine (output, "gradle.inputs.cache"), $"""
				PluginVersion={PluginVersion}
				KotlinVersion={KotlinVersion}
				RepositoryUrl={RepositoryUrl}
				DefaultNamespace={DefaultNamespace}
				CompileSdk={CompileSdk}
				MinSdk={MinSdk}
				Configuration={project.GetMetadata ("Configuration")}
				ResolveDependencies={project.GetMetadata ("ResolveDependencies")}
				ModuleName={project.GetMetadata ("ModuleName")}
				ProjectDirectory={directory}
				AssembleTask={project.GetMetadata ("_AndroidGradleAssembleTask")}
				_AndroidGradleIsNoOp={noOp}
				InitScriptPath={InitScriptPath}
				WrapperPath={wrapper}
				AndroidSdkDirectory={AndroidSdkDirectory}
				JavaSdkDirectory={JavaSdkDirectory}

				""");
			if (noOp) {
				// Not added to GeneratedFiles: it is an output of the Gradle step, not an input.
				ResolveAndroidGradleOutputs.WriteFiles (Path.Combine (output, ResolveAndroidGradleOutputs.ResultsFileName), [], TaskEnvironment);
			}
			projects.Add (project);
		}
		PreparedProjects = projects.ToArray ();
		GeneratedFiles = files.ToArray ();
		return !Log.HasLoggedErrors;

		void Write (string path, string content)
		{
			using var stream = new MemoryStream (Encoding.UTF8.GetBytes (content));
			Files.CopyIfStreamChanged (stream, TaskEnvironment.GetAbsolutePath (path), TaskEnvironment);
			files.Add (new TaskItem (path));
		}
	}

	static string Literal (string value) =>
		"\"" + value.Replace ("\\", "/").Replace ("\"", "\\\"").Replace ("$", "\\$").Replace ("\r", "\\r").Replace ("\n", "\\n") + "\"";

	static string? FindPluginAlias (string plugins, params string [] aliases)
	{
		foreach (Match match in PluginAlias.Matches (plugins)) {
			string path = "." + match.Groups ["alias"].Value + ".";
			foreach (string alias in aliases) {
				if (path.Contains ("." + alias + ".", StringComparison.OrdinalIgnoreCase)) {
					return match.Groups ["alias"].Value;
				}
			}
		}
		return null;
	}

	[GeneratedRegex (@"\s+", RegexOptions.CultureInvariant)]
	static partial Regex Whitespace { get; }

	// Only plugins { id("com.android.library") }, android { namespace / compileSdk } and empty dependencies { }.
	[GeneratedRegex ("""
		^(?:
			plugins\{(?:id\(?(?:"com\.android\.library"|'com\.android\.library')\)?)?\}
			|android\{(?:namespace=?\(?(?:"[^"]*"|'[^']*')\)?|compileSdk=?\(?\d+\)?)*\}
			|dependencies\{\}
		)*$
		""", RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
	static partial Regex EmptyBuildFile { get; }

	/// <summary>
	/// True when the build file does not declare anything that Gradle must build and there is no source.
	/// Then MSBuild does not start Gradle.
	/// </summary>
	bool IsNoOp (string buildFile, string sourceDirectory)
	{
		string source = TaskEnvironment.GetAbsolutePath (sourceDirectory);
		if (Directory.Exists (source) && Directory.EnumerateFiles (source, "*", SearchOption.AllDirectories).Any ()) {
			return false;
		}
		string text = File.ReadAllText (TaskEnvironment.GetAbsolutePath (buildFile));
		text = Whitespace.Replace (GradleCommentsAndStrings.Replace (text, match => match.Groups ["comment"].Success ? "" : match.Value), "");
		return EmptyBuildFile.IsMatch (text);
	}
}
