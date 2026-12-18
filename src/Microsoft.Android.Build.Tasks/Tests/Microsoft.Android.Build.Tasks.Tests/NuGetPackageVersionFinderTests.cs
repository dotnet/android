#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Android.Tasks;

namespace Xamarin.Android.Build.Tests;

[TestClass]
[DoNotParallelize]
public class NuGetPackageVersionFinderTests : BaseTest
{
	const string PackageName = "Xamarin.Google.Material.Core";
	const string PackagePath = "xamarin.google.material.core/1.0.0";
	const string NuspecFile = "xamarin.google.material.core.nuspec";

	string TestDirectory => Path.Combine (Root, "temp", TestName);

	[TestMethod]
	public void PackageVersionsUseNuGetSemantics ()
	{
		var cache = Path.Combine (TestDirectory, "packages");
		CreateNuspec (cache);

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification { BuildEngine = engine };
		var assets = CreateAssets ("1.0.0", [cache]);
		var finder = NuGetPackageVersionFinder.Create (WriteAssets (assets.ToJsonString ()), task.Log)
			?? throw new InvalidOperationException ("Could not read assets file.");

		var artifacts = finder.GetArtifactsInNugetPackage (PackageName.ToUpperInvariant (), "1.0", task.Log);

		Assert.AreEqual (1, artifacts.Count);
		Assert.AreEqual ("com.google.android:material-core:1.0", artifacts [0].VersionedArtifactString);
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	public void TargetFrameworkAliasIncludesOnlyPackagesWithSelectedAssets ()
	{
		var cache = Path.Combine (TestDirectory, "packages");
		CreateNuspec (cache);
		CreateNuspec (cache, "2.0.0", "2.0");
		CreateNuspec (cache, "3.0.0", "3.0");
		CreateNuspec (cache, "4.0.0", "4.0");
		var assets = CreateAssets ("1.0.0", [cache]);
		var libraries = assets ["libraries"]?.AsObject ()
			?? throw new InvalidOperationException ("Missing libraries.");
		foreach (string version in new [] { "2.0.0", "3.0.0", "4.0.0" }) {
			libraries [$"{PackageName}/{version}"] = new JsonObject {
				["type"] = "package",
				["path"] = $"{PackageName.ToLowerInvariant ()}/{version}",
				["files"] = new JsonArray (NuspecFile),
			};
		}
		assets ["targets"] = new JsonObject {
			["net12.0-android37.0"] = new JsonObject {
				[$"{PackageName}/1.0.0"] = new JsonObject {
					["type"] = "package",
					["compile"] = new JsonObject {
						["lib/net10.0/material.dll"] = new JsonObject (),
					},
					["runtime"] = new JsonObject {
						["lib/net10.0/material.dll"] = new JsonObject (),
					},
				},
				[$"{PackageName}/2.0.0"] = new JsonObject {
					["type"] = "package",
					["compile"] = new JsonObject {
						["lib/net8.0/_._"] = new JsonObject (),
					},
					["runtime"] = new JsonObject {
						["lib/net8.0/_._"] = new JsonObject (),
					},
				},
				[$"{PackageName}/3.0.0"] = new JsonObject {
					["type"] = "package",
					["compile"] = new JsonObject {
						["ref/net8.0/material.dll"] = new JsonObject (),
					},
				},
				[$"{PackageName}/4.0.0"] = new JsonObject {
					["type"] = "package",
					["buildTransitive"] = new JsonObject {
						["buildTransitive/net8.0-android/material.targets"] = new JsonObject (),
					},
				},
			},
		};
		assets ["project"] = new JsonObject {
			["frameworks"] = new JsonObject {
				["net12.0-android37.0"] = new JsonObject {
					["targetAlias"] = "net12.0-android",
				},
			},
		};

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification { BuildEngine = engine };
		var finder = NuGetPackageVersionFinder.Create (WriteAssets (assets.ToJsonString ()), task.Log)
			?? throw new InvalidOperationException ("Could not read assets file.");
		var artifacts = finder.GetArtifactsInTargetFramework ("net12.0-android", null, task.Log)
			?? throw new InvalidOperationException ("Could not find the aliased target framework.");

		Assert.AreSequenceEqual (new [] {
			"com.google.android:material-core:1.0",
			"com.google.android:material-core:4.0",
		}, artifacts.Select (artifact => artifact.VersionedArtifactString).ToArray ());
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	public void PackageReferenceJavaArtifactOverridesNuspecForGradle ()
	{
		var cache = Path.Combine (TestDirectory, "packages");
		CreateNuspec (cache);
		var assets = CreateAssets ("1.0.0", [cache]);
		assets ["targets"] = new JsonObject {
			["net12.0-android37.0"] = new JsonObject {
				[$"{PackageName}/1.0.0"] = new JsonObject {
					["type"] = "package",
					["runtime"] = new JsonObject {
						["lib/net10.0/material.dll"] = new JsonObject (),
					},
				},
			},
		};
		var package = new TaskItem (PackageName);
		package.SetMetadata ("JavaArtifact", "com.google.android:material-core:2.0");

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification { BuildEngine = engine };
		var finder = NuGetPackageVersionFinder.Create (WriteAssets (assets.ToJsonString ()), task.Log)
			?? throw new InvalidOperationException ("Could not read assets file.");
		var artifacts = finder.GetArtifactsInTargetFramework ("net12.0-android37.0", [package], task.Log)
			?? throw new InvalidOperationException ("Could not find the target framework.");

		Assert.AreEqual ("com.google.android:material-core:2.0", artifacts.Single ().VersionedArtifactString);
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	[DataRow ("1.0")]
	[DataRow ("")]
	public void DependencyFulfilledByPackageNuspec (string version)
	{
		var missingCache = Path.Combine (TestDirectory, "missing-packages");
		var cache = Path.Combine (TestDirectory, "packages");
		CreateNuspec (cache, metadataNamespace: "http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd");
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.BuildTemporary ();

		var library = new TaskItem ("material.jar");
		library.SetMetadata ("Manifest", pom.FilePath);
		var package = new TaskItem (PackageName);
		package.SetMetadata ("Version", version);

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [library],
			PackageReferences = [package],
			ProjectAssetsLockFile = WriteAssets (CreateAssets ("1.0.0", [missingCache, cache]).ToJsonString ()),
		};

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	public void AmbiguousCentralPackageVersionLogsRestoreError ()
	{
		var assets = CreateAssets ("1.0.0", []);
		var libraries = assets ["libraries"]?.AsObject ()
			?? throw new InvalidOperationException ("Missing libraries.");
		libraries [$"{PackageName}/2.0.0"] = new JsonObject {
			["type"] = "package",
			["path"] = "xamarin.google.material.core/2.0.0",
			["files"] = new JsonArray (NuspecFile),
		};

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification { BuildEngine = engine };
		var finder = NuGetPackageVersionFinder.Create (WriteAssets (assets.ToJsonString ()), task.Log)
			?? throw new InvalidOperationException ("Could not read assets file.");

		Assert.IsEmpty (finder.GetArtifactsInNugetPackage (PackageName, "", task.Log));
		Assert.AreSequenceEqual (new [] { "XA4248" }, engine.Errors.Select (error => error.Code).ToArray ());
	}

	[TestMethod]
	public void CentralPackageReferenceJavaArtifactOverridesNuspec ()
	{
		var cache = Path.Combine (TestDirectory, "packages");
		CreateNuspec (cache);
		using var pom = new PomBuilder ("com.google.android", "material", "2.0")
			.WithDependency ("com.google.android", "material-core", "2.0")
			.BuildTemporary ();
		var library = new TaskItem ("material.jar");
		library.SetMetadata ("Manifest", pom.FilePath);
		var package = new TaskItem (PackageName);
		package.SetMetadata ("JavaArtifact", "com.google.android:material-core:2.0");

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [library],
			PackageReferences = [package],
			ProjectAssetsLockFile = WriteAssets (CreateAssets ("1.0.0", [cache]).ToJsonString ()),
		};

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void CentralPackageReferencePreservesMissingDependencyError (bool suggestPackage)
	{
		var cache = Path.Combine (TestDirectory, "packages");
		CreateNuspec (cache);
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.WithDependency ("com.google.android", "missing", "1.0")
			.BuildTemporary ();
		var library = new TaskItem ("material.jar");
		library.SetMetadata ("Manifest", pom.FilePath);
		using var packageMap = new TemporaryFile ("""
			{"Packages":[{"JavaId":"com.google.android:missing","NuGetId":"Xamarin.Google.Missing"}]}
			""");

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [library],
			PackageReferences = [new TaskItem (PackageName)],
			ProjectAssetsLockFile = WriteAssets (CreateAssets ("1.0.0", [cache]).ToJsonString ()),
			MicrosoftPackagesFile = suggestPackage ? packageMap.FilePath : null,
		};

		Assert.IsFalse (task.RunTask ());
		Assert.AreSequenceEqual (new [] { suggestPackage ? "XA4242" : "XA4241" }, engine.Errors.Select (error => error.Code).ToArray ());
		var message = engine.Errors [0].Message;
		Assert.IsNotNull (message);
		Assert.Contains ("com.google.android:missing:1.0", message);
		if (suggestPackage)
			Assert.Contains ("Xamarin.Google.Missing", message);
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void ShortTaskNameResolvesWithNuGetMetadata (bool multithreaded)
	{
		var dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		VerifyNuGetMetadata (dotnet, "Core", multithreaded);
	}

	[TestMethod]
	[OSCondition (OperatingSystems.Windows)]
	public void ShortTaskNameResolvesWithNuGetMetadataInFullMSBuild ()
	{
		var vswhere = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.ProgramFilesX86),
			"Microsoft Visual Studio", "Installer", "vswhere.exe");
		RequireFullMSBuild (File.Exists (vswhere), "Visual Studio Installer is required to locate .NET Framework MSBuild.");
		// The .NET 12 SDK used by these tests requires MSBuild 18.7 or later.
		var vs = NativeAotBootstrapTestTools.Run (vswhere, "-latest", "-prerelease", "-products", "*",
			"-version", "[18.7,)", "-requires", "Microsoft.Component.MSBuild", "-property", "installationPath");
		Assert.AreEqual (0, vs.ExitCode, vs.Output + vs.Error);
		var installation = vs.Output.Trim ();
		RequireFullMSBuild (installation.Length > 0, "Visual Studio 2026 or Build Tools with MSBuild 18.7 or later is required.");
		var bin = Path.Combine (installation, "MSBuild", "Current", "Bin");
		var architecture = RuntimeInformation.ProcessArchitecture switch {
			Architecture.X64 => "amd64",
			Architecture.Arm64 => "arm64",
			_ => "",
		};
		var msbuild = Path.Combine (bin, architecture, "MSBuild.exe");
		if (!File.Exists (msbuild))
			msbuild = Path.Combine (bin, "MSBuild.exe");
		Assert.IsTrue (File.Exists (msbuild), "Could not locate .NET Framework MSBuild.");
		VerifyNuGetMetadata (msbuild, "Full", multithreaded: false);
	}

	static void RequireFullMSBuild (bool available, string message)
	{
		if (!available)
			Assert.Inconclusive (message);
	}

	void VerifyNuGetMetadata (string executable, string runtime, bool multithreaded)
	{
		var fixture = Path.Combine (AppContext.BaseDirectory, "Resources", "JavaDependencyVerification");
		var taskAssembly = typeof (NuGetPackageVersionFinderTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute> ()
			.Single (attribute => attribute.Key == "AndroidTaskAssembly").Value
			?? throw new InvalidOperationException ("Missing task assembly path.");
		var targets = Path.Combine (NativeAotBootstrapTestTools.FindRepositoryRoot (), "src", "Xamarin.Android.Build.Tasks",
			"MSBuild", "Xamarin", "Android", "Xamarin.Android.Bindings.JavaDependencyVerification.targets");
		Assert.IsTrue (File.Exists (taskAssembly));
		var taskDirectory = Path.GetDirectoryName (taskAssembly) ?? throw new InvalidOperationException ("The task assembly directory is missing.");
		Assert.IsTrue (File.Exists (Path.Combine (taskDirectory, "Java.Interop.Tools.Maven.dll")));
		Assert.IsTrue (File.Exists (Path.Combine (taskDirectory, "NuGet.Versioning.dll")));
		var cache = Path.Combine (TestDirectory, "packages");
		CreateNuspec (cache);

		foreach (var name in new [] { "first", "second" }) {
			var directory = Path.Combine (TestDirectory, name);
			Directory.CreateDirectory (directory);
			File.Copy (Path.Combine (fixture, "Binding.proj"), Path.Combine (directory, "Binding.proj"));
			File.WriteAllText (Path.Combine (directory, "material.pom"), new PomBuilder ("com.google.android", "material", "1.0")
				.WithDependency ("com.google.android", "material-core", "1.0").Build ());
			File.WriteAllText (Path.Combine (directory, "project.assets.json"), CreateAssets ("1.0.0", [cache]).ToJsonString ());
		}
		var project = Path.Combine (TestDirectory, "Build.proj");
		File.Copy (Path.Combine (fixture, "Build.proj"), project);
		string [] arguments = [
			project, "-m:2", "-nr:false", "-v:diagnostic",
			"-p:_MicrosoftAndroidBuildTasksAssembly=" + taskAssembly,
			"-p:JavaDependencyVerificationTargets=" + targets,
			"-p:ExpectedMSBuildRuntimeType=" + runtime,
			"-p:ImportDirectoryBuildProps=false",
			"-p:ImportDirectoryBuildTargets=false",
		];
		if (runtime == "Core")
			arguments = ["msbuild", .. arguments];
		if (multithreaded)
			arguments = [.. arguments, "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288"];
		var startInfo = new ProcessStartInfo (executable) {
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		foreach (var argument in arguments)
			startInfo.ArgumentList.Add (argument);
		if (runtime == "Full") {
			var dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ??
				Path.GetFullPath (Path.Combine (RuntimeEnvironment.GetRuntimeDirectory (), "..", "..", "..", "dotnet.exe"));
			Assert.IsTrue (File.Exists (dotnet), "A .NET host is required to run the task.");
			var dotnetRoot = Path.GetDirectoryName (dotnet) ?? throw new InvalidOperationException ("The .NET host directory is missing.");
			startInfo.Environment ["DOTNET_HOST_PATH"] = dotnet;
			startInfo.Environment ["DOTNET_ROOT"] = dotnetRoot;
			startInfo.Environment ["DOTNET_ROOT_" + RuntimeInformation.ProcessArchitecture.ToString ().ToUpperInvariant ()] = dotnetRoot;
			startInfo.Environment ["DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR"] = dotnetRoot;
		}
		var result = NativeToolTestHelper.Capture (startInfo, TimeSpan.FromMinutes (2));
		var output = result.StandardOutput + result.StandardError;

		Assert.AreEqual (0, result.ExitCode, output);
		foreach (var name in new [] { "first", "second" })
			Assert.Contains ($"Verified {Path.Combine (TestDirectory, name)} with {runtime} MSBuild", output);
		Assert.Contains ($"Using \"JavaDependencyVerification\" task from assembly \"{taskAssembly}\"", output);
		Assert.Contains ("Found Java dependency 'com.google.android:material-core' version '1.0' from PackageReference", output);
	}

	[TestMethod]
	public void MalformedAssetsAreLogged ()
	{
		var engine = new MockBuildEngine (Console.Out, [], [], []);
		var task = new JavaDependencyVerification { BuildEngine = engine };

		Assert.IsNull (NuGetPackageVersionFinder.Create (WriteAssets ("not JSON"), task.Log));
		Assert.ContainsSingle (message => message.Message?.StartsWith ("Could not parse NuGet lock file.", StringComparison.Ordinal) == true, engine.Messages);
		Assert.IsEmpty (engine.Errors);
	}

	string WriteAssets (string json)
	{
		Directory.CreateDirectory (TestDirectory);
		var path = Path.Combine (TestDirectory, "project.assets.json");
		File.WriteAllText (path, json);
		return path;
	}

	static JsonObject CreateAssets (string version, string [] packageFolders)
	{
		var folders = new JsonObject ();
		foreach (var folder in packageFolders)
			folders [folder] = new JsonObject ();

		return new JsonObject {
			["version"] = 3,
			["libraries"] = new JsonObject {
				[$"{PackageName}/{version}"] = new JsonObject {
					["type"] = "package",
					["path"] = PackagePath,
					["files"] = new JsonArray ("lib/net10.0/material.dll", NuspecFile),
				},
				["BindingProject/1.0.0"] = new JsonObject {
					["type"] = "project",
					["path"] = "../BindingProject.csproj",
					["msbuildProject"] = "../BindingProject.csproj",
				},
			},
			["packageFolders"] = folders,
		};
	}

	static void CreateNuspec (string cache, string packageVersion = "1.0.0", string artifactVersion = "1.0", string packageNamespace = "", string metadataNamespace = "")
	{
		var packagePath = $"{PackageName.ToLowerInvariant ()}/{packageVersion}";
		var nuspecFile = $"{PackageName.ToLowerInvariant ()}.nuspec";
		var directory = Path.Combine (cache, packagePath);
		Directory.CreateDirectory (directory);
		File.WriteAllText (Path.Combine (directory, nuspecFile), $"""
			<package xmlns="{packageNamespace}">
				<metadata xmlns="{metadataNamespace}">
					<id>{PackageName}</id>
					<version>{packageVersion}</version>
					<Tags>artifact_versioned=com.google.android:material-core:{artifactVersion}</Tags>
				</metadata>
			</package>
			""");
	}
}
