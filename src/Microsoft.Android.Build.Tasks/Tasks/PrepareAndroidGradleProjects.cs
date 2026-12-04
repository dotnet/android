using System;
using System.IO;
using System.Linq;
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

	[Output]
	public ITaskItem []? PreparedProjects { get; set; }

	[Output]
	public ITaskItem []? GeneratedFiles { get; set; }

	public override bool RunTask ()
	{
		var projects = new System.Collections.Generic.List<ITaskItem> ();
		var files = new System.Collections.Generic.List<ITaskItem> ();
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
				noOp = IsNoOp (buildFile, Path.Combine (directory, "src"));
				string root = Path.Combine (output, "root");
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
					    plugins { id("com.android.library") version {{Literal (PluginVersion)}} }
					    repositories {
					        {{repository}}
					        {{(string.IsNullOrEmpty (RepositoryUrl) ? "if (System.getenv(\"RUNNINGONCI\") != \"true\") { gradlePluginPortal() }" : "")}}
					    }
					}
					dependencyResolutionManagement {
					    repositories {
					        {{repository}}
					    }
					}
					rootProject.name = "net-android"
					include(":module")
					project(":module").projectDir = file({{Literal (directory)}})
					project(":module").buildFileName = {{Literal (Path.GetFileName (buildFile))}}

					""";
				Write (Path.Combine (root, "settings.gradle.kts"), settings);
				Write (Path.Combine (root, "build.gradle.kts"), $$"""
					plugins {
					    id("com.android.library") version {{Literal (PluginVersion)}} apply false
					    kotlin("jvm") version {{Literal (KotlinVersion)}} apply false
					}

					""");
				directory = root;
				module = "module";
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

	static readonly Regex Comments = new (@"//[^\r\n]*|/\*.*?\*/", RegexOptions.Singleline | RegexOptions.CultureInvariant);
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
		text = Whitespace.Replace (Comments.Replace (text, ""), "");
		return EmptyBuildFile.IsMatch (text);
	}
}
