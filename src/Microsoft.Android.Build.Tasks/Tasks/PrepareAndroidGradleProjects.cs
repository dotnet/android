using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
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
public class PrepareAndroidGradleProjects : MultithreadedAndroidTask
{
	static readonly Regex GradleCommentsAndStrings = new (""""(?<string>""".*?"""|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')|(?<comment>/\*.*?\*/|//[^\r\n]*)"""", RegexOptions.CultureInvariant | RegexOptions.Singleline);
	static readonly Regex GradlePluginsBlock = new ("""(?s)\bplugins\s*\{(?<plugins>[^{}]*)\}""", RegexOptions.CultureInvariant);
	static readonly Regex GradleBuildscriptBlock = new ("""\bbuildscript\s*\{""", RegexOptions.CultureInvariant);
	static readonly Regex ExplicitAgpVersion = new ("""id\s*\(?\s*["']com\.android\.(?:library|application)["']\s*\)?\s*version\b""", RegexOptions.CultureInvariant);
	static readonly Regex ExplicitKotlinVersion = new ("""(?:(?:id\s*\(?\s*["']org\.jetbrains\.kotlin\.(?:android|jvm)["']\s*\)?)|(?:kotlin\s*\(\s*["'](?:android|jvm)["']\s*\)))\s*version\b""", RegexOptions.CultureInvariant);
	static readonly Regex PluginAlias = new ("""alias\s*\(\s*libs\.plugins\.(?<alias>[\w.]+)""", RegexOptions.CultureInvariant);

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
	public string? AndroidSdkDirectory { get; set; }
	public string? JavaSdkDirectory { get; set; }
	public ITaskItem [] JavaSources { get; set; } = [];
	public ITaskItem [] CompileLibraries { get; set; } = [];

	[Output]
	public ITaskItem []? PreparedProjects { get; set; }

	[Output]
	public ITaskItem []? GeneratedFiles { get; set; }

	[Output]
	public ITaskItem []? CompileInputs { get; set; }

	public override bool RunTask ()
	{
		var projects = new System.Collections.Generic.List<ITaskItem> ();
		var files = new System.Collections.Generic.List<ITaskItem> ();
		var compileInputs = new System.Collections.Generic.List<ITaskItem> ();
		var localProjects = Projects.Where (p => p.GetMetadata ("_AndroidGradlePackage").Length == 0).ToArray ();
		var sourceOwner = localProjects.FirstOrDefault (p => Path.GetDirectoryName (GetPath (p.ItemSpec)) == GetPath (".")) ?? localProjects.FirstOrDefault ();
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
			var sources = input == sourceOwner ? JavaSources : [];
			string sourceDirectory = Path.Combine (directory, module.Replace (':', Path.DirectorySeparatorChar).TrimStart (Path.DirectorySeparatorChar), "src");
			bool hasSources = sources.Length != 0 || (Directory.Exists (TaskEnvironment.GetAbsolutePath (sourceDirectory)) &&
				Directory.EnumerateFiles (TaskEnvironment.GetAbsolutePath (sourceDirectory), "*", SearchOption.AllDirectories)
					.Any (p => Path.GetExtension (p) is ".java" or ".kt"));
			bool bind = string.Equals (project.GetMetadata ("Bind"), "true", StringComparison.OrdinalIgnoreCase);
			string boundDirectory = Path.Combine (output, "javasource-bound");
			var staged = new System.Collections.Generic.HashSet<string> (StringComparer.Ordinal);
			foreach (bool bound in new [] { true, false }) {
				var paths = sources.Where (s => string.Equals (s.GetMetadata ("Bind"), "true", StringComparison.OrdinalIgnoreCase) == bound)
					.Select (s => GetPath (s.ItemSpec)).Distinct (StringComparer.Ordinal).OrderBy (s => s, StringComparer.Ordinal).ToArray ();
				string list = Path.Combine (output, bound ? "javasource-bound.txt" : "javasource-unbound.txt");
				if (paths.Length != 0 || File.Exists (TaskEnvironment.GetAbsolutePath (list))) {
					Write (list, string.Join ("\n", paths));
				}
				if (bound && bind) {
					// SourceDirectorySet accepts directories, not individual files. Stage only the exact
					// bound list, keeping files with the same name in different directories separate.
					foreach (string path in paths) {
						string destination = Path.Combine (boundDirectory, Convert.ToHexString (SHA256.HashData (Encoding.UTF8.GetBytes (Path.GetDirectoryName (path) ?? ""))), Path.GetFileName (path));
						using var stream = File.OpenRead (TaskEnvironment.GetAbsolutePath (path));
						Files.CopyIfStreamChanged (stream, TaskEnvironment.GetAbsolutePath (destination), TaskEnvironment);
						staged.Add (destination);
						files.Add (new TaskItem (destination));
					}
				}
			}
			if (Directory.Exists (TaskEnvironment.GetAbsolutePath (boundDirectory))) {
				foreach (string path in Directory.EnumerateFiles (TaskEnvironment.GetAbsolutePath (boundDirectory), "*.java", SearchOption.AllDirectories).Where (p => !staged.Contains (p))) {
					File.Delete (TaskEnvironment.GetAbsolutePath (path));
				}
			}
			var classpath = new System.Collections.Generic.SortedSet<string> (StringComparer.Ordinal);
			if (hasSources) {
				foreach (string library in CompileLibraries.Select (i => GetPath (i.ItemSpec)).Distinct (StringComparer.Ordinal)) {
					if (Path.GetExtension (library).Equals (".jar", StringComparison.OrdinalIgnoreCase)) {
						classpath.Add (library);
					} else if (Path.GetExtension (library).Equals (".aar", StringComparison.OrdinalIgnoreCase) || Path.GetExtension (library).Equals (".zip", StringComparison.OrdinalIgnoreCase)) {
						using var archive = ZipFile.OpenRead (TaskEnvironment.GetAbsolutePath (library));
						string cache = Path.Combine (output, "compile-libraries", Convert.ToHexString (SHA256.HashData (Encoding.UTF8.GetBytes (library))));
						foreach (var entry in archive.Entries.Where (e => e.FullName == "classes.jar" ||
								(e.FullName.StartsWith ("libs/", StringComparison.Ordinal) && e.FullName.EndsWith (".jar", StringComparison.OrdinalIgnoreCase)))) {
							// Flatten archive names: never allow an archive path to escape the cache.
							string destination = Path.Combine (cache, Convert.ToHexString (SHA256.HashData (Encoding.UTF8.GetBytes (entry.FullName))) + ".jar");
							using var stream = entry.Open ();
							using var content = new MemoryStream ();
							stream.CopyTo (content);
							Files.CopyIfStreamChanged (content, TaskEnvironment.GetAbsolutePath (destination), TaskEnvironment);
							classpath.Add (destination);
							files.Add (new TaskItem (destination));
						}
					}
				}
			}
			string classpathFile = Path.Combine (output, "compile-classpath.txt");
			if (hasSources || File.Exists (TaskEnvironment.GetAbsolutePath (classpathFile))) {
				Write (classpathFile, string.Join ("\n", classpath));
			}
			compileInputs.AddRange (classpath.Select (p => new TaskItem (p)));
			bool noOp = false;
			if (module.Length == 0 && !File.Exists (TaskEnvironment.GetAbsolutePath (Path.Combine (directory, "settings.gradle"))) &&
					!File.Exists (TaskEnvironment.GetAbsolutePath (Path.Combine (directory, "settings.gradle.kts")))) {
				noOp = !hasSources && IsNoOp (buildFile, Path.Combine (directory, "src"));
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
			Write (Path.Combine (output, "gradle.inputs.cache"), $"""
				PluginVersion={PluginVersion}
				KotlinVersion={KotlinVersion}
				RepositoryUrl={RepositoryUrl}
				DefaultNamespace={DefaultNamespace}
				CompileSdk={CompileSdk}
				MinSdk={MinSdk}
				Configuration={project.GetMetadata ("Configuration")}
				Bind={project.GetMetadata ("Bind")}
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
		CompileInputs = compileInputs.ToArray ();
		return !Log.HasLoggedErrors;

		void Write (string path, string content)
		{
			using var stream = new MemoryStream (Encoding.UTF8.GetBytes (content));
			Files.CopyIfStreamChanged (stream, TaskEnvironment.GetAbsolutePath (path), TaskEnvironment);
			files.Add (new TaskItem (path));
		}
	}

	string GetPath (string path) => TaskEnvironment.GetAbsolutePath (path).GetCanonicalForm ().Value;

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

	static readonly Regex Whitespace = new (@"\s+", RegexOptions.CultureInvariant);
	// Only plugins { id("com.android.library") }, android { namespace / compileSdk } and empty dependencies { }.
	static readonly Regex EmptyBuildFile = new ("""
		^(?:
			plugins\{(?:id\(?(?:"com\.android\.library"|'com\.android\.library')\)?)?\}
			|android\{(?:namespace=?\(?(?:"[^"]*"|'[^']*')\)?|compileSdk=?\(?\d+\)?)*\}
			|dependencies\{\}
		)*$
		""", RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant);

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
