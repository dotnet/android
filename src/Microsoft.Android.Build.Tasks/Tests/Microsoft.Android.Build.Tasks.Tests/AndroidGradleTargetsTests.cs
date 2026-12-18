using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
	[DataRow ("library", "1.0", false, false, "")]
	[DataRow ("library", "1.0", true, true, "XAGRDL1004")]
	[DataRow ("library", "1.1", true, true, "XAGRDL1004")]
	[DataRow ("library", "1.0", false, true, "")]
	[DataRow ("reference", "1.0", true, true, "XAGRDL1004")]
	[DataRow ("package", "1.0", false, true, "XAGRDL1004")]
	[DataRow ("library", "0.9", true, false, "XAGRDL1003")]
	[DataRow ("maven", "1.1", false, false, "")]
	[DataRow ("maven", "0.9", false, false, "XAGRDL1003")]
	[DataRow ("unpacked", "1.1", false, true, "")]
	public void ResolveGradleDependencies (string existingKind, string existingVersion, bool existingBind, bool bind, string diagnostic)
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		try {
			Directory.CreateDirectory (directory);
			string jar = Path.Combine (directory, "dependency.jar");
			string existingJar = Path.Combine (directory, "existing.jar");
			File.WriteAllText (jar, "");
			File.WriteAllText (existingJar, "");
			string results = Path.Combine (directory, ResolveAndroidGradleOutputs.ResultsFileName);
			File.WriteAllText (results, JsonSerializer.Serialize (new {
				schemaVersion = 1,
				outputs = new [] { new { path = jar, kind = "jar", origin = "dependency", bind, javaArtifact = "example:dependency:1.0" } },
			}));
			var project = new TaskItem ("build.gradle.kts");
			project.SetMetadata ("OutputPath", directory);
			// Dependency-only consumers must still resolve dependencies.
			project.SetMetadata ("CreateAndroidLibrary", "false");
			bool isLibrary = existingKind is "library" or "unpacked";
			var existing = new TaskItem (isLibrary ? existingJar : existingKind == "maven" ? "example:dependency" : "Example.Binding");
			existing.SetMetadata ("JavaArtifact", $"example:dependency:{existingVersion}");
			existing.SetMetadata ("Version", existingVersion);
			existing.SetMetadata ("Bind", existingBind ? "true" : "false");
			existing.SetMetadata ("Pack", existingKind == "unpacked" ? "false" : "true");
			var engine = new MockBuildEngine (Console.Out, [], [], []);
			var task = new ResolveAndroidGradleOutputs {
				BuildEngine = engine,
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
				Projects = [project],
				ExistingAndroidLibraries = isLibrary ? [existing] : [],
				AndroidMavenLibraries = existingKind == "maven" ? [existing] : [],
				References = existingKind == "reference" ? [existing] : [],
				PackageReferences = existingKind == "package" ? [existing] : [],
				PackTargetsPath = Path.Combine (directory, "Example.Binding.targets"),
				PackDirectory = "buildTransitive/net12.0-android",
			};
			Assert.AreEqual (diagnostic != "XAGRDL1003", task.RunTask ());
			Assert.AreEqual (diagnostic == "XAGRDL1003" ? 1 : 0, engine.Errors.Count);
			Assert.AreEqual (diagnostic == "XAGRDL1004" ? 1 : 0, engine.Warnings.Count);
			if (engine.Errors.Count != 0) {
				Assert.AreEqual (diagnostic, engine.Errors.Single ().Code);
			}
			if (engine.Warnings.Count != 0) {
				Assert.AreEqual (diagnostic, engine.Warnings.Single ().Code);
			}
			bool promoted = isLibrary && !existingBind && bind && diagnostic.Length == 0;
			var libraries = task.AndroidLibraries;
			Assert.IsNotNull (libraries);
			Assert.AreEqual (promoted ? 1 : 0, libraries.Length);
			if (promoted) {
				Assert.AreEqual (existingJar, libraries.Single ().ItemSpec);
				Assert.AreEqual ("true", libraries.Single ().GetMetadata ("Bind"));
				Assert.AreEqual (existing.GetMetadata ("Pack"), libraries.Single ().GetMetadata ("Pack"));
				Assert.AreEqual (existing, task.RemovedAndroidLibraries?.Single ());
			}
			if (diagnostic != "XAGRDL1003") {
				var packageFiles = task.PackageFiles;
				Assert.IsNotNull (packageFiles);
				Assert.HasCount (2, packageFiles);
				Assert.IsTrue (packageFiles.All (p => p.GetMetadata ("PackagePath").StartsWith ("buildTransitive/net12.0-android/", StringComparison.Ordinal)));
				string script = File.ReadAllText (packageFiles.Single (p => p.ItemSpec.EndsWith (".kts", StringComparison.Ordinal)).ItemSpec);
				if (existingKind is "maven" or "unpacked" or "reference") {
					Assert.Contains ($"implementation(\"example:dependency:{existingVersion}\")", script);
				} else {
					Assert.DoesNotContain ("example:dependency:", script, "A packaged Java payload must not be restored a second time.");
				}
				Assert.IsTrue (script.Split ('\n').Where (line => line.Contains ("implementation(", StringComparison.Ordinal))
					.All (line => line.Contains ("isTransitive = false", StringComparison.Ordinal)),
					"Each flattened dependency must keep Gradle from resolving its transitive dependencies again.");
				Assert.DoesNotContain (directory, script);
				var packedTargets = XDocument.Load (packageFiles.Single (p => p.ItemSpec.EndsWith (".targets", StringComparison.Ordinal)).ItemSpec);
				var packedProject = packedTargets.Descendants ("AndroidGradleProject").First ();
				Assert.AreEqual ("false", (string) packedProject.Attribute ("CreateAndroidLibrary"));
				Assert.AreEqual ("true", (string) packedProject.Attribute ("ResolveDependencies"));
				if (packedTargets.Descendants ("_AndroidGradleProvidedArtifact").SingleOrDefault () is XElement supplied) {
					var reference = new TaskItem ((string) supplied.Attribute ("Include") ?? "");
					reference.SetMetadata ("JavaArtifact", (string) supplied.Attribute ("JavaArtifact") ?? "");
					reference.SetMetadata ("NuGetPackageId", (string) supplied.Attribute ("NuGetPackageId") ?? "");
					reference.SetMetadata ("_AndroidGradleBindingOnly", (string) supplied.Element ("_AndroidGradleBindingOnly") ?? "");
					var consumer = new ResolveAndroidGradleOutputs {
						BuildEngine = engine, TaskEnvironment = task.TaskEnvironment, Projects = [project], References = [reference],
					};
					Assert.IsTrue (consumer.RunTask ());
					Assert.HasCount (existingKind is "unpacked" or "reference" ? 1 : 0, consumer.AndroidLibraries ?? [],
						"Restore Java only when the package did not include its payload.");
				}
			}

			task.ValidateOnly = true;
			int messages = engine.Messages.Count;
			Assert.IsTrue (task.RunTask ());
			Assert.IsNull (task.AndroidLibraries);
			Assert.IsNull (task.PackageFiles);
			Assert.AreEqual (messages, engine.Messages.Count);
			File.Delete (jar);
			Assert.IsTrue (task.RunTask ());
			Assert.IsFalse (File.Exists (results));
			Assert.AreEqual (messages, engine.Messages.Count);
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void SharedGradleDependenciesPreserveBindingIdentityInPackages (bool reverse)
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		try {
			Directory.CreateDirectory (directory);
			string jar = Path.Combine (directory, "dependency.jar");
			File.WriteAllText (jar, "");
			var projects = new List<ITaskItem> ();
			foreach (bool bind in new [] { false, true }) {
				string output = Path.Combine (directory, bind ? "api" : "implementation");
				Directory.CreateDirectory (output);
				File.WriteAllText (Path.Combine (output, ResolveAndroidGradleOutputs.ResultsFileName), JsonSerializer.Serialize (new {
					schemaVersion = 1,
					outputs = new [] { new { path = jar, kind = "jar", origin = "dependency", bind, javaArtifact = bind ? "example:dependency:1.0" : "example:dependency:1.1" } },
				}));
				var project = new TaskItem (Path.Combine (output, "build.gradle.kts"));
				project.SetMetadata ("OutputPath", output);
				project.SetMetadata ("CreateAndroidLibrary", "false");
				projects.Add (project);
			}
			if (reverse) {
				projects.Reverse ();
			}
			var engine = new MockBuildEngine (Console.Out, [], [], []);
			var task = new ResolveAndroidGradleOutputs {
				BuildEngine = engine,
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
				Projects = projects.ToArray (),
				PackTargetsPath = Path.Combine (directory, "Example.Binding.targets"),
				PackageId = "Example.Binding",
			};
			Assert.IsTrue (task.RunTask ());
			var libraries = task.AndroidLibraries;
			Assert.IsNotNull (libraries);
			Assert.HasCount (1, libraries);
			Assert.AreEqual ("true", libraries.Single ().GetMetadata ("Bind"));
			Assert.AreEqual ("false", libraries.Single ().GetMetadata ("Pack"));
			Assert.AreEqual ("example:dependency", libraries.Single ().GetMetadata ("JavaArtifact"));
			Assert.AreEqual ("1.1", libraries.Single ().GetMetadata ("JavaVersion"));
			Assert.IsEmpty (engine.Warnings);
			var packageFiles = task.PackageFiles;
			Assert.IsNotNull (packageFiles);
			string gradleScript = File.ReadAllText (packageFiles.Single (p => p.ItemSpec.EndsWith (".kts", StringComparison.Ordinal)).ItemSpec);
			Assert.Contains ("implementation(\"example:dependency:1.1\")", gradleScript);
			Assert.DoesNotContain ("example:dependency:1.0", gradleScript);
			var targets = XDocument.Load (packageFiles.Single (p => p.ItemSpec.EndsWith (".targets", StringComparison.Ordinal)).ItemSpec);
			var artifact = targets.Descendants ("_AndroidGradleProvidedArtifact").Single ();
			var reference = new TaskItem ((string) artifact.Attribute ("Include") ?? "");
			reference.SetMetadata ("JavaArtifact", (string) artifact.Attribute ("JavaArtifact") ?? "");
			reference.SetMetadata ("NuGetPackageId", (string) artifact.Attribute ("NuGetPackageId") ?? "");
			reference.SetMetadata ("_AndroidGradleBindingOnly", (string) artifact.Element ("_AndroidGradleBindingOnly") ?? "");
			Assert.AreEqual ("Example.Binding", reference.GetMetadata ("NuGetPackageId"));

			// A repeated resolution must not interpret its own output as another binding.
			task.ExistingAndroidLibraries = libraries;
			Assert.IsTrue (task.RunTask ());
			Assert.HasCount (1, task.AndroidLibraries ?? []);
			Assert.HasCount (1, task.RemovedAndroidLibraries ?? []);
			Assert.IsEmpty (engine.Warnings);

			// An app's api dependency reuses the binding advertised by the package.
			task.ExistingAndroidLibraries = [];
			task.References = [reference];
			task.PackTargetsPath = null;
			Assert.IsTrue (task.RunTask ());
			Assert.HasCount (1, task.AndroidLibraries ?? []);
			Assert.AreEqual ("false", task.AndroidLibraries?.Single ().GetMetadata ("Bind"));
			Assert.AreEqual ("XAGRDL1004", engine.Warnings.Single ().Code);

			var nugetLibrary = new TaskItem (jar);
			nugetLibrary.SetMetadata ("JavaArtifact", "example:dependency:1.1");
			nugetLibrary.SetMetadata ("NuGetPackageId", "Existing.Binding");
			nugetLibrary.SetMetadata ("Pack", "false");
			task.ExistingAndroidLibraries = [nugetLibrary];
			Assert.IsTrue (task.RunTask ());
			Assert.IsEmpty (task.AndroidLibraries ?? [], "An existing NuGet Java payload takes priority over a binding-only package marker.");
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}

	[TestMethod]
	[DataRow (false, 0)]
	[DataRow (true, 1)]
	public void GradleProjectReferencePayloadWinsOverOlderDependency (bool bind, int expectedWarnings)
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		try {
			Directory.CreateDirectory (directory);
			string gradleJar = Path.Combine (directory, "gradle.jar");
			string projectReferenceJar = Path.Combine (directory, "project-reference.jar");
			File.WriteAllText (gradleJar, "");
			File.WriteAllText (projectReferenceJar, "");
			string output = Path.Combine (directory, "output");
			Directory.CreateDirectory (output);
			File.WriteAllText (Path.Combine (output, ResolveAndroidGradleOutputs.ResultsFileName), JsonSerializer.Serialize (new {
				schemaVersion = 1,
				outputs = new [] { new { path = gradleJar, kind = "jar", origin = "dependency", bind, javaArtifact = "example:dependency:1.0" } },
			}));
			var project = new TaskItem ("build.gradle.kts");
			project.SetMetadata ("OutputPath", output);
			var existing = new TaskItem (projectReferenceJar);
			existing.SetMetadata ("JavaArtifact", "example:dependency:1.1");
			existing.SetMetadata ("Bind", "false");
			existing.SetMetadata ("Pack", "false");
			existing.SetMetadata ("_AndroidGradleDependency", "ProjectReference");
			existing.SetMetadata ("_AndroidGradleBindingOnly", "true");
			var sibling = new TaskItem (existing) { ItemSpec = gradleJar };
			sibling.SetMetadata ("JavaArtifact", "example:dependency:1.0");
			var nuget = new TaskItem ("Example.Binding");
			nuget.SetMetadata ("JavaArtifact", "example:dependency:1.2");
			nuget.SetMetadata ("NuGetPackageId", "Example.Binding");
			var engine = new MockBuildEngine (Console.Out, [], [], []);
			string targetsPath = Path.Combine (directory, "Example.Pack.targets");
			var task = new ResolveAndroidGradleOutputs {
				BuildEngine = engine,
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
				Projects = [project],
				ProjectReferenceLibraries = [sibling, existing],
				PackTargetsPath = targetsPath,
			};

			Assert.IsTrue (task.RunTask ());
			var resolved = (task.AndroidLibraries ?? []).Single ();
			Assert.AreEqual (projectReferenceJar, resolved.ItemSpec);
			Assert.AreEqual ("false", resolved.GetMetadata ("Bind"), "Do not regenerate the project reference's bindings.");
			Assert.IsEmpty (engine.Errors);
			Assert.AreEqual (expectedWarnings, engine.Warnings.Count);
			string script = Path.ChangeExtension (targetsPath, ".gradle.kts");
			Assert.Contains ("implementation(\"example:dependency:1.0\")", File.ReadAllText (script));
			Assert.IsEmpty (XDocument.Load (targetsPath).Descendants ("_AndroidGradleProvidedArtifact"),
				"The package must not claim ownership of the project reference's payload or binding.");

			task.Projects = [];
			Assert.IsTrue (task.RunTask ());
			Assert.AreEqual (projectReferenceJar, (task.AndroidLibraries ?? []).Single ().ItemSpec,
				"A consumer with no Gradle project must select a single payload across its project references.");

			task.References = [nuget];
			Assert.IsTrue (task.RunTask ());
			Assert.IsEmpty (task.AndroidLibraries ?? [], "Do not forward a second payload when NuGet provides it.");
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}

	[TestMethod]
	public void PackDoesNotRepublishGradleDependenciesFromNuGet ()
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		try {
			Directory.CreateDirectory (directory);
			var projects = new List<ITaskItem> ();
			foreach (bool fromPackage in new [] { false, true }) {
				string name = fromPackage ? "inherited" : "local";
				string output = Path.Combine (directory, name);
				Directory.CreateDirectory (output);
				string jar = Path.Combine (output, $"{name}.jar");
				File.WriteAllText (jar, "");
				File.WriteAllText (Path.Combine (output, ResolveAndroidGradleOutputs.ResultsFileName), JsonSerializer.Serialize (new {
					schemaVersion = 1,
					customRepositories = fromPackage,
					outputs = new [] { new { path = jar, kind = "jar", origin = "dependency", bind = false, javaArtifact = $"example:{name}:1.0" } },
				}));
				var project = new TaskItem (Path.Combine (output, "build.gradle.kts"));
				project.SetMetadata ("OutputPath", output);
				if (fromPackage) {
					project.SetMetadata ("_AndroidGradlePackage", "upstream");
				}
				projects.Add (project);
			}
			string targetsPath = Path.Combine (directory, "Example.Pack.targets");
			var task = new ResolveAndroidGradleOutputs {
				BuildEngine = new MockBuildEngine (Console.Out, [], [], []),
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
				Projects = projects.ToArray (),
				PackTargetsPath = targetsPath,
			};

			Assert.IsTrue (task.RunTask ());
			Assert.HasCount (2, task.AndroidLibraries ?? []);
			string script = File.ReadAllText (Path.ChangeExtension (targetsPath, ".gradle.kts"));
			Assert.Contains ("example:local:1.0", script);
			Assert.DoesNotContain ("example:inherited:1.0", script);
			Assert.IsFalse (task.PackageRestoreUsesCustomRepositories);
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}

	[TestMethod]
	public void MergeAndValidateGradleDependencyManifest ()
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		try {
			string output = Path.Combine (directory, "outputs");
			Directory.CreateDirectory (output);
			string aar = Path.Combine (output, "library.aar");
			string jar = Path.Combine (directory, "dependency.jar");
			File.WriteAllText (aar, "");
			File.WriteAllText (jar, "");
			var environment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ());
			string manifest = Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName);
			string results = Path.Combine (directory, ResolveAndroidGradleOutputs.ResultsFileName);
			File.WriteAllText (manifest, JsonSerializer.Serialize (new {
				schemaVersion = 1,
				outputs = new [] { new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:dependency:1.0" } },
			}));
			ResolveAndroidGradleOutputs.Write (results, directory, environment);
			using (var document = JsonDocument.Parse (File.ReadAllText (results))) {
				var outputs = document.RootElement.GetProperty ("outputs").EnumerateArray ().ToArray ();
				Assert.AreEqual (2, outputs.Length);
				Assert.AreEqual ("project", outputs [0].GetProperty ("origin").GetString ());
				Assert.AreEqual ("dependency", outputs [1].GetProperty ("origin").GetString ());
			}
			var manifestContent = System.Text.Json.Nodes.JsonNode.Parse (File.ReadAllText (manifest)) ??
				throw new InvalidDataException ("Missing dependency manifest.");
			manifestContent ["includeProjectOutputs"] = false;
			File.WriteAllText (manifest, manifestContent.ToJsonString ());
			ResolveAndroidGradleOutputs.Write (results, directory, environment);
			using (var document = JsonDocument.Parse (File.ReadAllText (results))) {
				Assert.AreEqual (jar, document.RootElement.GetProperty ("outputs").EnumerateArray ().Single ().GetProperty ("path").GetString (),
					"Source-less restore must not reuse a stale project AAR.");
			}
			File.Delete (jar);
			Assert.ThrowsExactly<InvalidDataException> (() => ResolveAndroidGradleOutputs.Write (results, directory, environment));
			File.WriteAllText (manifest, "{}");
			Assert.ThrowsExactly<InvalidDataException> (() => ResolveAndroidGradleOutputs.Write (results, directory, environment));
			File.Delete (manifest);
			ResolveAndroidGradleOutputs.Write (results, directory, environment);
			ResolveAndroidGradleOutputs.WriteFiles (results, [aar], environment);
			// Old schemaVersion 1 entries did not have origin, bind, or javaArtifact.
			File.WriteAllText (results, JsonSerializer.Serialize (new {
				schemaVersion = 1,
				outputs = new [] { new { path = aar, kind = "aar" } },
			}));
			var project = new TaskItem ("build.gradle.kts");
			project.SetMetadata ("OutputPath", directory);
			project.SetMetadata ("CreateAndroidLibrary", "true");
			var task = new ResolveAndroidGradleOutputs { BuildEngine = new MockBuildEngine (Console.Out), TaskEnvironment = environment, Projects = [project] };
			Assert.IsTrue (task.RunTask ());
			Assert.AreEqual (aar, task.AndroidLibraries?.Single ().ItemSpec);
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}

	[TestMethod]
	[DataRow ("", false)]
	[DataRow ("feature$HOME", false)]
	[DataRow ("", true)]
	public void CleanThenBuildPassesLiteralPathsAndResolvedSdkEnvironment (string moduleName, bool synthetic)
	{
		string directory = Path.Combine (Root, "temp", synthetic ? "gradle-catalog" : TestName, "gradle $HOME `echo x` %PATH% apostrophe's");
		string gradleProject = Path.Combine (directory, "lib");
		string sdk = Path.Combine (directory, "sdk");
		string jdk = Path.Combine (directory, "jdk");
		string stamps = Path.Combine (directory, "stamp");
		foreach (string d in new [] { gradleProject, sdk, jdk, stamps }) {
			Directory.CreateDirectory (d);
		}
		string log = Path.Combine (directory, "invocations.log");
		if (File.Exists (log)) {
			File.Delete (log);
		}
		string buildGradle = Path.Combine (gradleProject, "build.gradle.kts");
		// A non-empty build file, so that the synthetic root does not take the no-op path.
		File.WriteAllText (buildGradle, synthetic ? "android { defaultConfig { minSdk = 21 } }" : "");
		string settingsFile = Path.Combine (gradleProject, "settings.gradle.kts");
		if (synthetic) {
			File.Delete (settingsFile);
		} else {
			File.WriteAllText (settingsFile, "");
		}
		string initScript = Path.Combine (directory, "init.gradle.kts");
		if (File.Exists (initScript)) {
			File.Delete (initScript);
		}
		string wrapper = Path.Combine (gradleProject, OperatingSystem.IsWindows () ? "gradlew.bat" : "gradlew");
		File.WriteAllText (wrapper, OperatingSystem.IsWindows () ? """
			@echo off
			>> "%~dp0..\invocations.log" echo ANDROID_HOME=%ANDROID_HOME%
			>> "%~dp0..\invocations.log" echo JAVA_HOME=%JAVA_HOME%
			>> "%~dp0..\invocations.log" echo ARGS=%*
			>> "%~dp0..\invocations.log" echo END

			""" : """
			#!/bin/sh
			{
				printf 'ANDROID_HOME=%s\n' "$ANDROID_HOME"
				printf 'JAVA_HOME=%s\n' "$JAVA_HOME"
				for arg in "$@"; do
					printf 'ARG=%s\n' "$arg"
				done
				printf 'END\n'
			} >> "$(dirname "$0")/../invocations.log"

			""");
		if (!OperatingSystem.IsWindows ()) {
			File.SetUnixFileMode (wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		string targets = Path.Combine (NativeAotBootstrapTestTools.FindRepositoryRoot (), "src", "Xamarin.Android.Build.Tasks",
			"MSBuild", "Xamarin", "Android", "Microsoft.Android.Sdk.Bindings.Gradle.targets");
		string initTemplate = Path.Combine (NativeAotBootstrapTestTools.FindRepositoryRoot (), "src", "Xamarin.Android.Build.Tasks",
			"Resources", "net.android.init.gradle.kts");
		string intermediate = Path.Combine (directory, "obj") + Path.DirectorySeparatorChar;
		string project = Path.Combine (directory, "gradle.proj");
		string packages = Path.Combine (directory, "packages");
		string nuspec = Path.Combine (packages, "example", "1.0", "example.nuspec");
		Directory.CreateDirectory (Path.GetDirectoryName (nuspec) ?? throw new InvalidOperationException ());
		WriteNuspec ("1.0");
		File.WriteAllText (Path.Combine (directory, "project.assets.json"), $$"""
			{
			  "targets": {
			    "net12.0-android37.0": {
			      "Example/1.0": {
			        "type": "package",
			        "runtime": { "lib/net8.0/example.dll": {} }
			      }
			    },
			    "net11.0": { "Example/2.0": { "type": "package" } }
			  },
			  "libraries": {
			    "Example/1.0": { "path": "example/1.0", "files": [ "example.nuspec" ] },
			    "Example/2.0": { "path": "example/2.0", "files": [ "example.nuspec" ] }
			  },
			  "packageFolders": { {{JsonSerializer.Serialize (packages)}}: {} }
			}
			""");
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
					new XElement ("ProjectAssetsFile", "$(MSBuildProjectDirectory)/project.assets.json"),
					new XElement ("TargetFramework", "net12.0-android37.0"),
					new XElement ("IntermediateOutputPath", "obj/"),
					new XElement ("BaseIntermediateOutputPath", "obj/"),
					new XElement ("OutputPath", "bin/"),
					new XElement ("BaseOutputPath", "bin/"),
					new XElement ("_AndroidStampDirectory", "$(MSBuildProjectDirectory)/stamp/"),
					new XElement ("_AGPInitScriptPath", "$(MSBuildProjectDirectory)/init.gradle.kts")),
				new XElement ("ItemGroup",
					new XElement ("AndroidGradleProject", new XAttribute ("Include", "lib/build.gradle.kts"),
						new XElement ("ModuleName", moduleName))),
				new XElement ("Import", new XAttribute ("Project", targets)),
				new XElement ("PropertyGroup", new XElement ("_AGPInitScriptTemplate", initTemplate)),
				new XElement ("Target", new XAttribute ("Name", "_SetupMSBuildAllProjects")),
				new XElement ("Target", new XAttribute ("Name", "_MavenRestore")),
				new XElement ("Target", new XAttribute ("Name", "ResolvePackageAssets")),
				// Mirrors AndroidPrepareForBuild, which resolves the SDK/JDK only during Build.
				new XElement ("Target", new XAttribute ("Name", "AndroidPrepareForBuild"),
					new XElement ("PropertyGroup",
						new XElement ("AndroidSdkDirectory", "$(MSBuildProjectDirectory)/sdk"),
						new XElement ("JavaSdkDirectory", "$(MSBuildProjectDirectory)/jdk"))),
				new XElement ("Target", new XAttribute ("Name", "Clean"), new XAttribute ("DependsOnTargets", "_CleanAndroidGradleProjects")),
				new XElement ("Target", new XAttribute ("Name", "Build"), new XAttribute ("DependsOnTargets", "_BuildAndroidGradleProjects"))))
			.Save (project);

		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		var result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Clean;Build", "-p:RootNamespace=Initial.Namespace",
			"-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);

		Assert.IsTrue (File.Exists (log), "The wrapper path must reach the shell literally.\n" + result.Output);
		var invocations = File.ReadAllText (log).Replace ("\r\n", "\n").Split ("END\n", StringSplitOptions.RemoveEmptyEntries)
			.Select (i => i.Split ('\n', StringSplitOptions.RemoveEmptyEntries))
			.ToArray ();
		Assert.AreEqual (1, invocations.Length, File.ReadAllText (log));

		// Nothing changed: Gradle must not run again.
		result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Build", "-p:RootNamespace=Initial.Namespace", "-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		Assert.Contains ("Skipping target \"_RunAndroidGradleProjects\"", result.Output);

		AssertInvocation (invocations [0], "assembleRelease");
		Assert.Contains ($"ANDROID_HOME={sdk}".Replace ('\\', '/'), invocations [0].Select (l => l.Replace ('\\', '/')), "assemble must see the SDK resolved after Clean ran.");
		Assert.Contains ($"JAVA_HOME={jdk}".Replace ('\\', '/'), invocations [0].Select (l => l.Replace ('\\', '/')), "assemble must see the JDK resolved after Clean ran.");

		var changed = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Build", "-p:RootNamespace=Changed.Namespace",
			"-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
		Assert.AreEqual (0, changed.ExitCode, changed.Output + changed.Error);
		AssertInvocationCount (2);
		var dependencyFile = Directory.GetFiles (intermediate, "nuget-dependencies.txt", SearchOption.AllDirectories).Single ();
		Assert.AreEqual ("com.example:dependency:1.0", File.ReadAllText (dependencyFile));

		if (synthetic) {
			RunBuild (2);
			string catalogDirectory = Path.Combine (gradleProject, "gradle");
			Directory.CreateDirectory (catalogDirectory);
			string catalog = Path.Combine (catalogDirectory, "libs.versions.toml");
			File.WriteAllText (catalog, "[versions]");
			File.SetLastWriteTimeUtc (catalog, DateTime.UtcNow.AddDays (-1));
			RunBuild (3);
			File.Delete (catalog);
			RunBuild (4);
			string generatedRoot = Directory.GetDirectories (Path.Combine (intermediate, "gradle"), "Release-*").Single ();
			File.Delete (Path.Combine (generatedRoot, "root", "settings.gradle.kts"));
			RunBuild (5);
			// Gradle packages all files in the source sets, not only code.
			string drawable = Path.Combine (gradleProject, "src", "main", "res", "drawable");
			Directory.CreateDirectory (drawable);
			File.WriteAllBytes (Path.Combine (drawable, "logo.png"), [0x89, 0x50, 0x4E, 0x47]);
			RunBuild (6);
		}

		WriteNuspec ("2.0");
		RunBuild (synthetic ? 7 : 3);
		Assert.AreEqual ("com.example:dependency:2.0", File.ReadAllText (dependencyFile));
		// Deleting the last coordinate must also invalidate Gradle's previous result.
		WriteNuspec ("");
		RunBuild (synthetic ? 8 : 4);
		Assert.AreEqual ("", File.ReadAllText (dependencyFile));
		RunBuild (synthetic ? 8 : 4);

		void WriteNuspec (string version)
		{
			File.WriteAllText (nuspec, $"<package><metadata><tags>{(version.Length == 0 ? "" : $"artifact_versioned=com.example:dependency:{version}")}</tags></metadata></package>");
		}

		void RunBuild (int expected)
		{
			var build = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Build", "-p:RootNamespace=Changed.Namespace",
				"-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
			Assert.AreEqual (0, build.ExitCode, build.Output + build.Error);
			AssertInvocationCount (expected);
		}

		void AssertInvocationCount (int expected)
		{
			string [] actual = File.ReadAllText (log).Replace ("\r\n", "\n").Split ("END\n", StringSplitOptions.RemoveEmptyEntries);
			Assert.AreEqual (expected, actual.Length, File.ReadAllText (log));
		}

		void AssertInvocation (string [] lines, string task)
		{
			if (moduleName.Length != 0) {
				task = $"{moduleName}:{task}";
			}
			var args = OperatingSystem.IsWindows () ?
				System.Text.RegularExpressions.Regex.Matches (lines.Single (l => l.StartsWith ("ARGS=", StringComparison.Ordinal)), "\"([^\"]*)\"")
					.Select (m => m.Groups [1].Value).ToArray () :
				lines.Where (l => l.StartsWith ("ARG=", StringComparison.Ordinal)).Select (l => l.Substring (4)).ToArray ();
			if (synthetic) {
				Assert.StartsWith ("module-", args [0]);
				Assert.EndsWith (":assembleRelease", args [0]);
				Assert.Contains ("-PnetAndroidSyntheticModule=" + args [0].Split (':') [0], args);
			} else {
				Assert.AreEqual (task, args [0], string.Join ("\n", lines));
			}
			Assert.Contains ("--project-cache-dir", args);
			Assert.Contains ("--console=plain", args);
			Assert.Contains ("--no-daemon", args);
			Assert.Contains ("--init-script", args);
			Assert.IsTrue (args.Any (a => a.StartsWith ("-PnetAndroidNuGetDependencies=", StringComparison.Ordinal) && a.EndsWith ("nuget-dependencies.txt", StringComparison.Ordinal)));
			Assert.IsTrue (args.Any (a => a.Replace ('\\', '/') == initScript.Replace ('\\', '/')), string.Join ("\n", args));
			string buildDir = args.Single (a => a.StartsWith ("-PnetAndroidBuildDirOverride=", StringComparison.Ordinal));
			Assert.StartsWith ($"-PnetAndroidBuildDirOverride={Path.Combine (intermediate, "gradle", moduleName + "Release-")}", buildDir);
		}
	}

	[TestMethod]
	public void AutoImportPreservesExplicitItemsAndTracksCustomSourceSets ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		string defaultLibrary = Path.Combine (directory, "src", "main", "jniLibs", "arm64-v8a", "libdefault.so");
		string explicitLibrary = Path.Combine (directory, "src", "vendor", "arm64-v8a", "libvendor.so");
		string libraryOutsideGradleSources = Path.Combine (directory, "libs", "arm64-v8a", "libapp.so");
		string customSourceSetResource = Path.Combine (directory, "native-res", "values", "strings.xml");
		string gradleAsset = Path.Combine (directory, "src", "main", "assets", "defaults.props");
		string dotnetResource = Path.Combine (directory, "Resources", "values", "strings.xml");
		Directory.CreateDirectory (Path.Combine (directory, "src", "main", "jniLibs", "arm64-v8a"));
		Directory.CreateDirectory (Path.Combine (directory, "src", "vendor", "arm64-v8a"));
		Directory.CreateDirectory (Path.Combine (directory, "libs", "arm64-v8a"));
		Directory.CreateDirectory (Path.Combine (directory, "native-res", "values"));
		Directory.CreateDirectory (Path.Combine (directory, "src", "main", "assets"));
		Directory.CreateDirectory (Path.Combine (directory, "Resources", "values"));
		File.WriteAllBytes (defaultLibrary, []);
		File.WriteAllBytes (explicitLibrary, []);
		File.WriteAllBytes (libraryOutsideGradleSources, []);
		File.WriteAllText (customSourceSetResource, "<resources />");
		File.WriteAllText (gradleAsset, "Gradle asset");
		File.WriteAllText (dotnetResource, "<resources />");
		File.WriteAllText (Path.Combine (directory, "Directory.Build.props"), "<Project />");
		File.WriteAllText (Path.Combine (directory, "build.binlog"), "");
		File.WriteAllText (Path.Combine (directory, "build.log"), "");
		File.WriteAllText (Path.Combine (directory, "project.rsp"), "");
		File.WriteAllText (Path.Combine (directory, "build.gradle.kts"), "");

		string repository = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		string autoImportTemplate = Path.Combine (repository, "src", "Xamarin.Android.Build.Tasks",
			"Microsoft.Android.Sdk", "Sdk", "AutoImport.in.props");
		string autoImport = Path.Combine (directory, "AutoImport.props");
		File.WriteAllText (autoImport, File.ReadAllText (autoImportTemplate).Replace ("@DOTNET_TARGET_FRAMEWORK_VERSION@", "12.0"));
		string gradleTargets = Path.Combine (repository, "src", "Xamarin.Android.Build.Tasks",
			"MSBuild", "Xamarin", "Android", "Microsoft.Android.Sdk.Bindings.Gradle.targets");
		string project = Path.Combine (directory, "gradle.proj");
		new XDocument (
			new XElement ("Project",
				new XElement ("PropertyGroup",
					new XElement ("TargetPlatformIdentifier", "android"),
					new XElement ("TargetFrameworkVersion", "12.0"),
					new XElement ("EnableDefaultAndroidItems", "true"),
					new XElement ("EnableDefaultAndroidGradleItems", "true"),
					new XElement ("DefaultItemExcludes", "obj\\**;bin\\**"),
					new XElement ("DefaultExcludesInProjectFolder", ""),
					new XElement ("IntermediateOutputPath", "obj\\")),
				new XElement ("Import", new XAttribute ("Project", autoImport)),
				new XElement ("ItemGroup",
					new XElement ("AndroidNativeLibrary", new XAttribute ("Include", "src\\vendor\\arm64-v8a\\libvendor.so"))),
				new XElement ("Import", new XAttribute ("Project", gradleTargets))))
			.Save (project);

		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		var result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project,
			"-t:_RemoveAndroidGradleDefaultItems", "-getItem:AndroidNativeLibrary", "-v:quiet", "-nr:false");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		using var document = JsonDocument.Parse (result.Output);
		var items = document.RootElement.GetProperty ("Items").GetProperty ("AndroidNativeLibrary");
		var identities = items.EnumerateArray ()
			.Select (item => item.GetProperty ("Identity").GetString ()?.Replace ('\\', '/'))
			.ToArray ();
		Assert.AreEqual (2, identities.Length, result.Output);
		Assert.Contains ("src/vendor/arm64-v8a/libvendor.so", identities);
		Assert.Contains ("libs/arm64-v8a/libapp.so", identities);

		result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project,
			"-t:_GetBuildAndroidGradleProjectsInputs", "-getItem:_GradleInputs", "-p:DesignTimeBuild=true", "-v:quiet", "-nr:false");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		using var inputDocument = JsonDocument.Parse (result.Output);
		var inputs = inputDocument.RootElement.GetProperty ("Items").GetProperty ("_GradleInputs")
			.EnumerateArray ()
			.Select (item => item.GetProperty ("Identity").GetString ()?.Replace ('\\', '/'))
			.ToArray ();
		Assert.IsTrue (inputs.Any (input => input?.EndsWith ("/native-res/values/strings.xml", StringComparison.Ordinal) == true), result.Output);
		Assert.IsTrue (inputs.Any (input => input?.EndsWith ("/src/main/assets/defaults.props", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/Resources/values/strings.xml", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/Directory.Build.props", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/build.binlog", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/build.log", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/project.rsp", StringComparison.Ordinal) == true), result.Output);
	}

	[TestMethod]
	[DataRow ("sdk", false, """plugins { id("com.android.library") }""", true, true)]
	[DataRow ("sdk", false, """
		// plugins { id("com.android.library") version "8.5.0" }
		plugins { id("com.android.library") }
		""", true, true)]
	[DataRow ("sdk", false, """plugins { alias(libs.plugins.android.library) }""", false, true)]
	[DataRow ("sdk", false, """plugins { alias(libs.plugins.kotlin.android) }""", true, false)]
	[DataRow ("local", false, """plugins { id("com.android.application") version "8.5.0" }""", false, true)]
	[DataRow ("explicit", false, """plugins { kotlin("android") version "2.1.0" }""", true, false)]
	[DataRow ("sdk", true, """plugins { id("com.android.library") version "8.5.0" }""", false, true)]
	public void PrepareWrapperAndRoot (string source, bool localSettings, string pluginScript, bool includeAgp, bool includeKotlin)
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
			string gradleProperties = Path.Combine (directory, "gradle.properties");
			File.WriteAllText (gradleProperties, "org.gradle.jvmargs=-Xmx2g");
			var project = new TaskItem ("build.gradle.kts");
			File.WriteAllText (Path.Combine (directory, project.ItemSpec), pluginScript);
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
			string syntheticModule = prepared.GetMetadata ("_AndroidGradleSyntheticModule");
			Assert.AreEqual (localSettings ? "assembleRelease" : $"{syntheticModule}:assembleRelease", prepared.GetMetadata ("_AndroidGradleAssembleTask"));
			if (!localSettings) {
				Assert.StartsWith ("module-", syntheticModule);
				string settings = File.ReadAllText (Path.Combine (root, "settings.gradle.kts"));
				Assert.Contains ("https://example.invalid/maven", settings);
				Assert.Contains (directory.Replace ('\\', '/'), settings);
				Assert.Contains ("buildFileName = \"build.gradle.kts\"", settings);
				Assert.Contains ("id(\"com.android.library\") version \"9.5.1\"", settings);
				Assert.Contains ("id(\"com.android.application\") version \"9.5.1\"", settings);
				Assert.Contains ("id(\"org.jetbrains.kotlin.android\") version \"2.4.21\"", settings);
				Assert.Contains ("id(\"org.jetbrains.kotlin.jvm\") version \"2.4.21\"", settings);
				if (source == "sdk" && includeAgp && includeKotlin) {
					string catalogDirectory = Path.Combine (directory, "gradle");
					Directory.CreateDirectory (catalogDirectory);
					string catalog = Path.Combine (catalogDirectory, "libs.versions.toml");
					File.WriteAllText (catalog, "[versions]");
					Assert.IsTrue (task.Execute ());
					settings = File.ReadAllText (Path.Combine (root, "settings.gradle.kts"));
					Assert.Contains (catalog.Replace ('\\', '/'), settings);
					File.Delete (catalog);
					Assert.IsTrue (task.Execute ());
					settings = File.ReadAllText (Path.Combine (root, "settings.gradle.kts"));
					Assert.IsFalse (settings.Contains ("versionCatalogs", StringComparison.Ordinal));
				}
				string rootBuild = Path.Combine (root, "build.gradle.kts");
				string rootBuildContents = File.ReadAllText (rootBuild);
				if (includeAgp) {
					Assert.Contains ("id(\"com.android.library\") version \"9.5.1\" apply false", rootBuildContents);
				} else {
					Assert.IsFalse (rootBuildContents.Contains ("com.android.library", StringComparison.Ordinal));
				}
				if (includeKotlin) {
					Assert.Contains ("kotlin(\"jvm\") version \"2.4.21\" apply false", rootBuildContents);
				} else {
					Assert.IsFalse (rootBuildContents.Contains ("kotlin(\"jvm\")", StringComparison.Ordinal));
				}
				Assert.AreEqual (File.ReadAllText (gradleProperties), File.ReadAllText (Path.Combine (root, "gradle.properties")));
				File.Delete (gradleProperties);
				Assert.IsTrue (task.Execute ());
				Assert.AreEqual ("", File.ReadAllText (Path.Combine (root, "gradle.properties")));
				if (includeAgp) {
					File.WriteAllText (Path.Combine (directory, project.ItemSpec), """plugins { id("com.android.library") version "8.5.0" }""");
					Assert.IsTrue (task.Execute ());
					rootBuildContents = File.ReadAllText (rootBuild);
					Assert.IsFalse (rootBuildContents.Contains ("com.android.library", StringComparison.Ordinal), "A user-selected AGP version must clear the prior SDK version.");
					Assert.Contains ("kotlin(\"jvm\") version \"2.4.21\" apply false", rootBuildContents, "A user-selected AGP version must not remove the Kotlin version.");
				}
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
