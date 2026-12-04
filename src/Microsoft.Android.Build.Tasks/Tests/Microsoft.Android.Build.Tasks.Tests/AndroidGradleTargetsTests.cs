using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Collections.Generic;
using Microsoft.Android.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Build.Tests;

[TestClass]
[DoNotParallelize]
public class AndroidGradleTargetsTests : BaseTest
{
	[TestMethod]
	[DataRow ("")]
	[DataRow ("feature$HOME")]
	public void CleanThenBuildPassesLiteralPathsAndResolvedSdkEnvironment (string moduleName)
	{
		string directory = Path.Combine (Root, "temp", TestName, "gradle $HOME `echo x` %PATH% apostrophe's");
		string gradleProject = Path.Combine (directory, "lib");
		string sdk = Path.Combine (directory, "sdk");
		string jdk = Path.Combine (directory, "jdk");
		string stamps = Path.Combine (directory, "stamp");
		foreach (string d in new [] { gradleProject, sdk, jdk, stamps }) {
			Directory.CreateDirectory (d);
		}
		string log = Path.Combine (gradleProject, "invocations.log");
		if (File.Exists (log)) {
			File.Delete (log);
		}
		string buildGradle = Path.Combine (gradleProject, "build.gradle.kts");
		File.WriteAllText (buildGradle, "");
		File.WriteAllText (Path.Combine (gradleProject, "settings.gradle.kts"), "");
		string initScript = Path.Combine (directory, "init.gradle.kts");
		if (File.Exists (initScript)) {
			File.Delete (initScript);
		}
		string wrapper = Path.Combine (gradleProject, OperatingSystem.IsWindows () ? "gradlew.bat" : "gradlew");
		File.WriteAllText (wrapper, OperatingSystem.IsWindows () ? """
			@echo off
			>> "%~dp0invocations.log" echo ANDROID_HOME=%ANDROID_HOME%
			>> "%~dp0invocations.log" echo JAVA_HOME=%JAVA_HOME%
			>> "%~dp0invocations.log" echo ARGS=%*
			>> "%~dp0invocations.log" echo END

			""" : """
			#!/bin/sh
			{
				printf 'ANDROID_HOME=%s\n' "$ANDROID_HOME"
				printf 'JAVA_HOME=%s\n' "$JAVA_HOME"
				for arg in "$@"; do
					printf 'ARG=%s\n' "$arg"
				done
				printf 'END\n'
			} >> "$(dirname "$0")/invocations.log"

			""");
		if (!OperatingSystem.IsWindows ()) {
			File.SetUnixFileMode (wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		string targets = Path.Combine (NativeAotBootstrapTestTools.FindRepositoryRoot (), "src", "Xamarin.Android.Build.Tasks",
			"MSBuild", "Xamarin", "Android", "Microsoft.Android.Sdk.Bindings.Gradle.targets");
		string intermediate = Path.Combine (directory, "obj") + Path.DirectorySeparatorChar;
		string project = Path.Combine (directory, "gradle.proj");
		// Paths come from $(MSBuildProjectDirectory), as in real projects, so MSBuild keeps special characters escaped.
		new XDocument (
			new XElement ("Project",
				new XElement ("UsingTask", new XAttribute ("TaskName", typeof (PrepareAndroidGradleProjects).FullName),
					new XAttribute ("AssemblyFile", typeof (PrepareAndroidGradleProjects).Assembly.Location), new XAttribute ("Runtime", "NET")),
				new XElement ("UsingTask", new XAttribute ("TaskName", typeof (RunAndroidGradle).FullName),
					new XAttribute ("AssemblyFile", typeof (RunAndroidGradle).Assembly.Location), new XAttribute ("Runtime", "NET")),
				new XElement ("UsingTask", new XAttribute ("TaskName", typeof (ResolveAndroidGradleOutputs).FullName),
					new XAttribute ("AssemblyFile", typeof (ResolveAndroidGradleOutputs).Assembly.Location), new XAttribute ("Runtime", "NET")),
				new XElement ("PropertyGroup",
					new XElement ("AndroidGradlePluginVersion", "9.5.1"),
					new XElement ("AndroidGradleKotlinVersion", "2.4.21"),
					new XElement ("AndroidGradleDaemon", "false"),
					new XElement ("IntermediateOutputPath", "obj/"),
					new XElement ("_AndroidStampDirectory", "$(MSBuildProjectDirectory)/stamp/"),
					new XElement ("_AGPInitScriptPath", "$(MSBuildProjectDirectory)/init.gradle.kts")),
				new XElement ("ItemGroup",
					new XElement ("AndroidGradleProject", new XAttribute ("Include", "lib/build.gradle.kts"),
						new XElement ("ModuleName", moduleName))),
				new XElement ("Import", new XAttribute ("Project", targets)),
				new XElement ("Target", new XAttribute ("Name", "_SetupMSBuildAllProjects")),
				// Mirrors AndroidPrepareForBuild, which resolves the SDK/JDK only during Build.
				new XElement ("Target", new XAttribute ("Name", "AndroidPrepareForBuild"),
					new XElement ("PropertyGroup",
						new XElement ("AndroidSdkDirectory", "$(MSBuildProjectDirectory)/sdk"),
						new XElement ("JavaSdkDirectory", "$(MSBuildProjectDirectory)/jdk"))),
				// Mirrors CopyResource, which creates the init script inside _RunAndroidGradleProjects after its dependencies ran.
				new XElement ("Target", new XAttribute ("Name", "_CreateInitScript"), new XAttribute ("BeforeTargets", "_RunAndroidGradleProjects"),
					new XElement ("WriteLinesToFile", new XAttribute ("File", "$(_AGPInitScriptPath)"), new XAttribute ("Lines", ""), new XAttribute ("Overwrite", "true"), new XAttribute ("WriteOnlyWhenDifferent", "true"))),
				new XElement ("Target", new XAttribute ("Name", "Clean"), new XAttribute ("DependsOnTargets", "_CleanAndroidGradleProjects")),
				new XElement ("Target", new XAttribute ("Name", "Build"), new XAttribute ("DependsOnTargets", "_BuildAndroidGradleProjects"))))
			.Save (project);

		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		var result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Clean;Build", "-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);

		Assert.IsTrue (File.Exists (log), "The wrapper path must reach the shell literally.\n" + result.Output);
		var invocations = File.ReadAllText (log).Replace ("\r\n", "\n").Split ("END\n", StringSplitOptions.RemoveEmptyEntries)
			.Select (i => i.Split ('\n', StringSplitOptions.RemoveEmptyEntries))
			.ToArray ();
		Assert.AreEqual (1, invocations.Length, File.ReadAllText (log));

		// Nothing changed: Gradle must not run again.
		result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Build", "-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		Assert.Contains ("Skipping target \"_RunAndroidGradleProjects\"", result.Output);

		AssertInvocation (invocations [0], "assembleRelease");
		Assert.Contains ($"ANDROID_HOME={sdk}".Replace ('\\', '/'), invocations [0].Select (l => l.Replace ('\\', '/')), "assemble must see the SDK resolved after Clean ran.");
		Assert.Contains ($"JAVA_HOME={jdk}".Replace ('\\', '/'), invocations [0].Select (l => l.Replace ('\\', '/')), "assemble must see the JDK resolved after Clean ran.");

		void AssertInvocation (string [] lines, string task)
		{
			if (moduleName.Length != 0) {
				task = $"{moduleName}:{task}";
			}
			var args = OperatingSystem.IsWindows () ?
				System.Text.RegularExpressions.Regex.Matches (lines.Single (l => l.StartsWith ("ARGS=", StringComparison.Ordinal)), "\"([^\"]*)\"")
					.Select (m => m.Groups [1].Value).ToArray () :
				lines.Where (l => l.StartsWith ("ARG=", StringComparison.Ordinal)).Select (l => l.Substring (4)).ToArray ();
			Assert.AreEqual (task, args [0], string.Join ("\n", lines));
			Assert.Contains ("--project-cache-dir", args);
			Assert.Contains ("--console=plain", args);
			Assert.Contains ("--no-daemon", args);
			Assert.Contains ("--init-script", args);
			Assert.IsTrue (args.Any (a => a.Replace ('\\', '/') == initScript.Replace ('\\', '/')), string.Join ("\n", args));
			string buildDir = args.Single (a => a.StartsWith ("-PnetAndroidBuildDirOverride=", StringComparison.Ordinal));
			Assert.StartsWith ($"-PnetAndroidBuildDirOverride={Path.Combine (intermediate, "gradle", moduleName + "Release-")}", buildDir);
		}
	}

	[TestMethod]
	[DataRow ("sdk", false)]
	[DataRow ("local", false)]
	[DataRow ("explicit", false)]
	[DataRow ("sdk", true)]
	public void PrepareWrapperAndRoot (string source, bool localSettings)
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		try {
			string sdk = Path.Combine (directory, "sdk");
			string explicitWrapper = Path.Combine (directory, "wrapper");
			Directory.CreateDirectory (sdk);
			Directory.CreateDirectory (explicitWrapper);
			string tool = OperatingSystem.IsWindows () ? "gradlew.bat" : "gradlew";
			File.WriteAllText (Path.Combine (sdk, tool), "");
			if (source != "sdk") {
				File.WriteAllText (Path.Combine (directory, tool), "");
			}
			if (source == "explicit") {
				File.WriteAllText (Path.Combine (explicitWrapper, tool), "");
			}
			if (localSettings) {
				File.WriteAllText (Path.Combine (directory, "settings.gradle.kts"), "");
			}
			var project = new TaskItem ("build.gradle.kts");
			File.WriteAllText (Path.Combine (directory, project.ItemSpec), "");
			project.SetMetadata ("OutputPath", "obj/gradle");
			project.SetMetadata ("Configuration", "Release");
			var task = new PrepareAndroidGradleProjects {
				BuildEngine = new MockBuildEngine (Console.Out),
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
				Projects = [project],
				SdkWrapperDirectory = sdk,
				WrapperDirectory = source == "explicit" ? explicitWrapper : null,
				PluginVersion = "9.5.1",
				KotlinVersion = "2.4.21",
				RepositoryUrl = "https://example.invalid/maven",
			};
			Assert.IsTrue (task.Execute ());
			var preparedProjects = task.PreparedProjects;
			Assert.IsNotNull (preparedProjects);
			var prepared = preparedProjects.Single ();
			Assert.AreEqual (Path.Combine (source == "sdk" ? sdk : source == "local" ? directory : explicitWrapper, tool),
				prepared.GetMetadata ("_AndroidGradleWrapperPath"));
			string root = localSettings ? directory : Path.Combine (directory, "obj", "gradle", "root");
			Assert.AreEqual (root, prepared.GetMetadata ("_AndroidGradleProjectDirectory"));
			Assert.AreEqual (localSettings ? "assembleRelease" : "module:assembleRelease", prepared.GetMetadata ("_AndroidGradleAssembleTask"));
			// An empty build file in a synthetic root with no src/ does not start Gradle.
			Assert.AreEqual (localSettings ? "false" : "true", prepared.GetMetadata ("_AndroidGradleIsNoOp"));
			Assert.AreEqual (!localSettings, File.Exists (Path.Combine (directory, "obj", "gradle", ResolveAndroidGradleOutputs.ResultsFileName)));
			if (!localSettings) {
				string settings = File.ReadAllText (Path.Combine (root, "settings.gradle.kts"));
				Assert.Contains ("https://example.invalid/maven", settings);
				Assert.Contains (directory.Replace ('\\', '/'), settings);
				Assert.Contains ("buildFileName = \"build.gradle.kts\"", settings);
				Assert.Contains ("2.4.21", File.ReadAllText (Path.Combine (root, "build.gradle.kts")));
			}
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}

	[TestMethod]
	[DataRow ("// comment\nplugins {\n\tid(\"com.android.library\")\n}\n/* block\n comment */\nandroid {\n\tnamespace = \"a.b\"\n\tcompileSdk = 36\n}\ndependencies { }\n", false, true)]
	[DataRow ("plugins { id 'com.android.library' }\n", false, true)]
	[DataRow ("plugins { id(\"com.android.library\") }\n", true, false)]
	[DataRow ("plugins { id(\"com.android.library\") }\ndependencies { implementation(\"a:b:1\") }\n", false, false)]
	[DataRow ("plugins { id(\"com.android.library\") }\nandroid { defaultConfig { minSdk = 21 } }\n", false, false)]
	public void NoOpBuildFile (string text, bool source, bool expected)
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		try {
			Directory.CreateDirectory (directory);
			File.WriteAllText (Path.Combine (directory, OperatingSystem.IsWindows () ? "gradlew.bat" : "gradlew"), "");
			File.WriteAllText (Path.Combine (directory, "build.gradle.kts"), text);
			if (source) {
				Directory.CreateDirectory (Path.Combine (directory, "src", "main", "kotlin"));
				File.WriteAllText (Path.Combine (directory, "src", "main", "kotlin", "A.kt"), "class A");
			}
			var project = new TaskItem ("build.gradle.kts");
			project.SetMetadata ("OutputPath", "obj/gradle");
			project.SetMetadata ("Configuration", "Release");
			var task = new PrepareAndroidGradleProjects {
				BuildEngine = new MockBuildEngine (Console.Out),
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
				Projects = [project],
				SdkWrapperDirectory = directory,
				PluginVersion = "9.5.1",
				KotlinVersion = "2.4.21",
			};
			Assert.IsTrue (task.Execute ());
			var preparedProjects = task.PreparedProjects;
			Assert.IsNotNull (preparedProjects);
			Assert.AreEqual (expected ? "true" : "false", preparedProjects.Single ().GetMetadata ("_AndroidGradleIsNoOp"));
			Assert.Contains ($"_AndroidGradleIsNoOp={expected}", File.ReadAllText (Path.Combine (directory, "obj", "gradle", "gradle.inputs.cache")));
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}
}
