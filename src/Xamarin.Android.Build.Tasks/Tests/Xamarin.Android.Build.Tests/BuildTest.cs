using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using Microsoft.Build.Framework;
using Mono.Cecil;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Xamarin.ProjectTools;
using Microsoft.Android.Build.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public partial class BuildTest : BaseTest
	{
		[TestMethod]
		[TestCategory ("SmokeTests")]
		[DynamicData (nameof (DotNetBuildSource))]
		[DoNotParallelize] // On MacOS, parallel /restore causes issues
		public void DotNetBuild (string runtimeIdentifiers, bool isRelease, bool usesAssemblyStore, AndroidRuntime runtime)
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "Test Me",
				RootNamespace = "Test.Me",
				EnableDefaultItems = true,
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.AppCompat", Version = "1.7.1.3" },
					// Using * here, so we explicitly get the latest stable packages
					new Package { Id = "Microsoft.AspNetCore.Components.WebView", Version = "*" },
					new Package { Id = "Microsoft.Extensions.FileProviders.Embedded", Version = "*" },
					new Package { Id = "Microsoft.JSInterop", Version = "*" },
				},
				Sources = {
					new BuildItem ("EmbeddedResource", "Resource.resx") {
						TextContent = () => InlineData.ResxWithContents ("<data name=\"CancelButton\"><value>Cancel</value></data>"),
					},
					new BuildItem ("EmbeddedResource", "Resource.es.resx") {
						TextContent = () => InlineData.ResxWithContents ("<data name=\"CancelButton\"><value>Cancelar</value></data>")
					},
					new BuildItem ("EmbeddedResource", "Resource.de-DE.resx") {
						TextContent = () => InlineData.ResxWithContents ("<data name=\"CancelButton\"><value>Abbrechen</value></data>")
					},
					new AndroidItem.TransformFile ("Transforms.xml") {
						// Remove two methods that introduced warnings:
						// Com.Balysv.Material.Drawable.Menu.MaterialMenuView.cs(214,30): warning CS0114: 'MaterialMenuView.OnRestoreInstanceState(IParcelable)' hides inherited member 'View.OnRestoreInstanceState(IParcelable?)'. To make the current member override that implementation, add the override keyword. Otherwise add the new keyword.
						// Com.Balysv.Material.Drawable.Menu.MaterialMenuView.cs(244,56): warning CS0114: 'MaterialMenuView.OnSaveInstanceState()' hides inherited member 'View.OnSaveInstanceState()'. To make the current member override that implementation, add the override keyword. Otherwise add the new keyword.
						TextContent = () => "<metadata><remove-node path=\"/api/package[@name='com.balysv.material.drawable.menu']/class[@name='MaterialMenuView']/method[@name='onRestoreInstanceState']\" /><remove-node path=\"/api/package[@name='com.balysv.material.drawable.menu']/class[@name='MaterialMenuView']/method[@name='onSaveInstanceState']\" /></metadata>",
					},
					new AndroidItem.AndroidLibrary ("material-menu-1.1.0.aar") {
						WebContent = $"{TestEnvironment.DotNetPublicMaven}/com/balysv/material-menu/1.1.0/material-menu-1.1.0.aar"
					},
				}
			};
			proj.SetRuntime (runtime);
			proj.MainActivity = proj.DefaultMainActivity.Replace (": Activity", ": AndroidX.AppCompat.App.AppCompatActivity")
				.Replace ("//${AFTER_ONCREATE}", @"button.Text = Resource.CancelButton;");
			proj.SetProperty ("AndroidUseAssemblyStore", usesAssemblyStore.ToString ());
			proj.OtherBuildItems.Add (new AndroidItem.InputJar ("javaclasses.jar") {
				BinaryContent = () => ResourceData.JavaSourceJarTestJar,
			});
			proj.OtherBuildItems.Add (new BuildItem ("JavaSourceJar", "javaclasses-sources.jar") {
				BinaryContent = () => ResourceData.JavaSourceJarTestSourcesJar,
			});
			proj.OtherBuildItems.Add (new BuildItem ("EmbeddedResource", default (Func<string>)) {
						Update = () =>  "Resource.resx",
						TextContent = () => InlineData.ResxWithContents ("<data name=\"CancelButton\"><value>Cancel</value></data>"),
						Metadata = {
							{ "Generator", "ResXFileCodeGenerator" },
							{ "LastGenOutput", "Resource.designer.cs" }
						},
			});
			proj.OtherBuildItems.Add (new BuildItem ("Compile", default (Func<string>)) {
						TextContent = () => InlineData.DesignerWithContents (proj.RootNamespace ?? proj.ProjectName, "Resource", "public partial", new string[] {"CancelButton"}),
						Update = () =>  "Resource.designer.cs",
						Metadata = {
							{ "DependentUpon", "Resource.resx" },
						},
					});
			proj.AndroidJavaSources.Add (new AndroidItem.AndroidJavaSource ("JavaSourceTestExtension.java") {
				Encoding = Encoding.ASCII,
				TextContent = () => ResourceData.JavaSourceTestExtension,
				Metadata = { { "Bind", "True"} },
			});
			if (!runtimeIdentifiers.Contains (";")) {
				proj.SetProperty (KnownProperties.RuntimeIdentifier, runtimeIdentifiers);
			} else {
				proj.SetProperty (KnownProperties.RuntimeIdentifiers, runtimeIdentifiers);
			}

			var builder = CreateApkBuilder ();
			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.Build (proj), "`dotnet build` should succeed");
			// TODO: NativeAOT has trimmer warnings: https://github.com/dotnet/android/issues/9784
			if (runtime != AndroidRuntime.NativeAOT) {
				builder.AssertHasNoWarnings ();
			}

			var outputPath = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath);
			var intermediateOutputPath = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			if (!runtimeIdentifiers.Contains (";")) {
				outputPath = Path.Combine (outputPath, runtimeIdentifiers);
				intermediateOutputPath = Path.Combine (intermediateOutputPath, runtimeIdentifiers);
			}

			var files = Directory.EnumerateFileSystemEntries (outputPath)
				.Select (Path.GetFileName)
				.OrderBy (f => f, StringComparer.OrdinalIgnoreCase)
				.ToArray ();
			var expectedFiles = new List<string> {
				$"{proj.PackageName}-Signed.apk",
				"de-DE",
				"es",
				$"{proj.ProjectName}.dll",
				$"{proj.ProjectName}.pdb",
				$"{proj.ProjectName}.runtimeconfig.json",
				$"{proj.ProjectName}.xml",
			};
			// NOTE: a native subdirectory exists for NativeAOT
			if (runtime == AndroidRuntime.NativeAOT) {
				expectedFiles.Add ("native");
			}
			if (isRelease) {
				expectedFiles.Add ($"{proj.PackageName}.aab");
				expectedFiles.Add ($"{proj.PackageName}-Signed.aab");
				if (runtime == AndroidRuntime.NativeAOT) {
					expectedFiles.Add ("mapping.txt");
				}
			} else {
				expectedFiles.Add ($"{proj.PackageName}.apk");
				expectedFiles.Add ($"{proj.PackageName}-Signed.apk.idsig");
				// The .NET SDK emits this in Debug to enable Hot Reload switches
				expectedFiles.Add ($"{proj.ProjectName}.runtimeconfig.dev.json");
			}

			expectedFiles.Sort(StringComparer.OrdinalIgnoreCase);

			Assert.AreSequenceEqual (expectedFiles, files, SequenceOrder.InAnyOrder, $"Expected: {string.Join (";", expectedFiles)}\n   Found: {string.Join (";", files)}");

			var assemblyPath = Path.Combine (outputPath, $"{proj.ProjectName}.dll");
			Assert.IsTrue (File.Exists (assemblyPath));
			using (var assembly = AssemblyDefinition.ReadAssembly (assemblyPath)) {
				var typeName = "Com.Xamarin.Android.Test.Msbuildtest.JavaSourceJarTest";
				Assert.IsNotNull (assembly.MainModule.GetType (typeName), $"{assemblyPath} should contain {typeName}");
				typeName = "Com.Balysv.Material.Drawable.Menu.MaterialMenuView";
				Assert.IsNotNull (assembly.MainModule.GetType (typeName), $"{assemblyPath} should contain {typeName}");
				typeName = "Com.Xamarin.Android.Test.Msbuildtest.JavaSourceTestExtension";
				Assert.IsNotNull (assembly.MainModule.GetType (typeName), $"{assemblyPath} should contain {typeName}");
			}

			var rids = runtimeIdentifiers.Split (';');

			// Check AndroidManifest.xml
			var manifestPath = Path.Combine (intermediateOutputPath, "android", "AndroidManifest.xml");
			Assert.IsTrue (File.Exists (manifestPath));
			var manifest = XDocument.Load (manifestPath);
			XNamespace ns = "http://schemas.android.com/apk/res/android";
			var uses_sdk = manifest.Root.Element ("uses-sdk");
			Assert.AreEqual ("24", uses_sdk.Attribute (ns + "minSdkVersion").Value);
			Assert.AreEqual (XABuildConfig.AndroidDefaultTargetDotnetApiLevel.Major.ToString (CultureInfo.InvariantCulture),
				uses_sdk.Attribute (ns + "targetSdkVersion").Value);

			bool expectEmbeddedAssembies = isRelease;
			var apkPath = Path.Combine (outputPath, $"{proj.PackageName}-Signed.apk");
			Assert.IsTrue (File.Exists (apkPath));
			var helper = new ArchiveAssemblyHelper (apkPath, usesAssemblyStore, rids);
			if (runtime != AndroidRuntime.NativeAOT) {
				helper.AssertContainsEntry ($"assemblies/{proj.ProjectName}.dll", shouldContainEntry: expectEmbeddedAssembies);
				helper.AssertContainsEntry ($"assemblies/{proj.ProjectName}.pdb", shouldContainEntry: false);
				helper.AssertContainsEntry ($"assemblies/Mono.Android.dll",        shouldContainEntry: expectEmbeddedAssembies);
				helper.AssertContainsEntry ($"assemblies/es/{proj.ProjectName}.resources.dll", shouldContainEntry: expectEmbeddedAssembies);
				helper.AssertContainsEntry ($"assemblies/de-DE/{proj.ProjectName}.resources.dll", shouldContainEntry: expectEmbeddedAssembies);
			}
			foreach (var abi in rids.Select (AndroidRidAbiHelper.RuntimeIdentifierToAbi)) {
				if (runtime == AndroidRuntime.CoreCLR) {
					helper.AssertContainsEntry ($"lib/{abi}/libcoreclr.so");
				} else if (runtime == AndroidRuntime.NativeAOT) {
					helper.AssertContainsEntry ($"lib/{abi}/lib{proj.ProjectName}.so");
					continue; // NOTE: NativeAOT will not include the other files below
				}
				helper.AssertContainsEntry ($"lib/{abi}/libmonodroid.so");
				if (rids.Length > 1) {
					helper.AssertContainsEntry ($"assemblies/{abi}/System.Private.CoreLib.dll",        shouldContainEntry: expectEmbeddedAssembies);
				} else {
					helper.AssertContainsEntry ("assemblies/System.Private.CoreLib.dll",        shouldContainEntry: expectEmbeddedAssembies);
				}
			}

			if (isRelease) {
				builder.Output.AssertTargetIsNotSkipped ("ILLink");
				builder.Output.AssertTargetIsSkipped ("_LinkAssembliesNoShrink", defaultIfNotUsed: true);
			} else {
				builder.Output.AssertTargetIsSkipped ("ILLink", defaultIfNotUsed: true);
				builder.Output.AssertTargetIsNotSkipped ("_LinkAssembliesNoShrink");
			}
		}

		[TestMethod]
		// target, isRelease, packageFormat, withExtensionHook, perAbi
		[DataRow ("GetApplicationArtifacts", false, "apk", false, false)]
		[DataRow ("Publish",                 false, "apk", false, false)]
		[DataRow ("GetApplicationArtifacts", true,  "aab", false, false)]
		[DataRow ("GetApplicationArtifacts", false, "apk", true,  false)]
		[DataRow ("Publish",                 false, "apk", true,  false)]
		[DataRow ("GetApplicationArtifacts", true,  "apk", false, true)]
		public void DotNetBuildReturnsApplicationArtifacts (string target, bool isRelease, string packageFormat, bool withExtensionHook, bool perAbi)
		{
			const string applicationTitle = "Application Artifact Test";
			const string applicationDisplayVersion = "3.2.1";
			const string applicationVersion = "321";
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				EnableDefaultItems = true,
			};
			proj.SetProperty ("AndroidPackageFormat", packageFormat);
			proj.SetProperty ("ApplicationId", proj.PackageName);
			proj.SetProperty ("ApplicationTitle", applicationTitle);
			proj.SetProperty ("ApplicationDisplayVersion", applicationDisplayVersion);
			proj.SetProperty ("ApplicationVersion", applicationVersion);
			proj.AndroidManifest = proj.AndroidManifest
				.Replace ("package=\"${PACKAGENAME}\"", "")
				.Replace ("android:label=\"${PROJECT_NAME}\"", "")
				.Replace ("android:versionName=\"1.0\"", "")
				.Replace ("android:versionCode=\"1\"", "");
			if (packageFormat == "aab") {
				// Disable fast deployment for AABs to avoid XA0119.
				proj.EmbedAssembliesIntoApk = true;
			}
			if (perAbi) {
				proj.SetProperty (proj.ReleaseProperties, KnownProperties.AndroidCreatePackagePerAbi, true);
				proj.SetRuntimeIdentifiers (AndroidTargetArch.Arm64, AndroidTargetArch.X86_64);
				proj.Imports.Add (new Import (() => "ApplicationArtifactPerAbi.targets") {
					TextContent = () => """
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <Target Name="_CreateApplicationArtifactTestPerAbiFiles" BeforeTargets="_CollectApplicationArtifacts">
    <Touch
        Files="@(_BuildTargetAbis->'$(OutDir)$(_AndroidPackage)-%(Identity).apk');@(_BuildTargetAbis->'$(OutDir)$(_AndroidPackage)-%(Identity)-Signed.apk')"
        AlwaysCreate="true" />
  </Target>
</Project>
"""
				});
			}
			if (withExtensionHook) {
				// Validate that $(GetApplicationArtifactsDependsOn) runs *after* _CollectApplicationArtifacts,
				// so MAUI-style extension targets can enrich the items the platform already produced.
				// If the order regresses, `Update` will have nothing to update and the metadata won't appear.
				proj.Imports.Add (new Import (() => "ApplicationArtifacts.targets") {
					TextContent = () => """
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <PropertyGroup>
    <GetApplicationArtifactsDependsOn>$(GetApplicationArtifactsDependsOn);_AddExtensionArtifactMetadata</GetApplicationArtifactsDependsOn>
  </PropertyGroup>
  <Target Name="_AddExtensionArtifactMetadata">
    <Error Condition=" '@(ApplicationArtifact)' == '' " Text="Expected ApplicationArtifact items before extension metadata augmentation." />
    <ItemGroup>
      <ApplicationArtifact
          Update="@(ApplicationArtifact)"
          ApplicationTitle="Extended Application Title"
          ApplicationName="Extended Application Name"
          MauiArtifact="true" />
    </ItemGroup>
  </Target>
</Project>
"""
				});
			}

			using var builder = CreateDllBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath)) {
				Verbosity = "minimal",
			};
			var msbuildArgs = new List<string> { $"-getTargetResult:{target}" };
			if (isRelease) {
				msbuildArgs.Add ("-c:Release");
			}
			Assert.IsTrue (
				dotnet.Build (target: target, msbuildArguments: msbuildArgs.ToArray ()),
				$"`dotnet build -t:{target} -getTargetResult:{target}` should succeed");

			var items = ReadApplicationArtifactTargetResultItems (dotnet.ProcessLogFile, target);
			var expectedApplicationTitle = withExtensionHook ? "Extended Application Title" : applicationTitle;
			var expectedApplicationName = withExtensionHook ? "Extended Application Name" : applicationTitle;
			var expectedMauiArtifact = withExtensionHook ? "true" : "";

			if (packageFormat == "aab") {
				// AAB produces: unsigned aab + signed aab + signed universal APK from the bundle.
				Assert.AreEqual (3, items.Count, $"Actual items:{Environment.NewLine}{FormatApplicationArtifactTargetResultItems (items)}");
				AssertApplicationArtifactTargetResultItem (items, $"{proj.PackageName}.aab", "aab", "false", proj.PackageName, "", expectedApplicationTitle, expectedApplicationName, applicationDisplayVersion, applicationVersion, expectedMauiArtifact);
				AssertApplicationArtifactTargetResultItem (items, $"{proj.PackageName}-Signed.aab", "aab", "true", proj.PackageName, "", expectedApplicationTitle, expectedApplicationName, applicationDisplayVersion, applicationVersion, expectedMauiArtifact);
				AssertApplicationArtifactTargetResultItem (items, $"{proj.PackageName}-Signed.apk", "apk", "true", proj.PackageName, "", expectedApplicationTitle, expectedApplicationName, applicationDisplayVersion, applicationVersion, expectedMauiArtifact);
			} else {
				Assert.AreEqual (perAbi ? 6 : 2, items.Count, $"Actual items:{Environment.NewLine}{FormatApplicationArtifactTargetResultItems (items)}");
				AssertApplicationArtifactTargetResultItem (items, $"{proj.PackageName}.apk", "apk", "false", proj.PackageName, "", expectedApplicationTitle, expectedApplicationName, applicationDisplayVersion, applicationVersion, expectedMauiArtifact);
				AssertApplicationArtifactTargetResultItem (items, $"{proj.PackageName}-Signed.apk", "apk", "true", proj.PackageName, "", expectedApplicationTitle, expectedApplicationName, applicationDisplayVersion, applicationVersion, expectedMauiArtifact);
				if (perAbi) {
					foreach (var abi in new [] { "arm64-v8a", "x86_64" }) {
						AssertApplicationArtifactTargetResultItem (items, $"{proj.PackageName}-{abi}.apk", "apk", "false", proj.PackageName, abi, expectedApplicationTitle, expectedApplicationName, applicationDisplayVersion, applicationVersion, expectedMauiArtifact);
						AssertApplicationArtifactTargetResultItem (items, $"{proj.PackageName}-{abi}-Signed.apk", "apk", "true", proj.PackageName, abi, expectedApplicationTitle, expectedApplicationName, applicationDisplayVersion, applicationVersion, expectedMauiArtifact);
					}
				}
			}
		}

		[TestMethod]
		public void PublishWithoutBuildWithCustomDirectories ()
		{
			const string outputDir = "Build Output";
			const string publishDir = "Publish Output";
			var proj = new XamarinAndroidApplicationProject { EnableDefaultItems = true };
			proj.SetProperty ("AndroidPackageFormats", "apk");

			using var builder = CreateDllBuilder ();
			builder.Save (proj);
			var projectDirectory = Path.Combine (Root, builder.ProjectDirectory);
			var dotnet = new DotNetCLI (Path.Combine (projectDirectory, proj.ProjectFilePath));
			var outDirArgument = $"-p:OutDir=\"{outputDir}\"";
			Assert.IsTrue (dotnet.Restore (), "Restore should generate the assets file before publishing.");
			Assert.IsFalse (dotnet.Publish (msbuildArguments: ["--no-build", "-c", "Debug", "-p:OutDir=\"Missing Output\"", $"-p:PublishDir=\"{publishDir}\""]));
			Assert.Contains ("error XA1053: No Android application packages were found", File.ReadAllText (dotnet.BuildLogFile));

			Assert.IsTrue (dotnet.Build (msbuildArguments: ["-c", "Debug", outDirArgument]), "Build should produce the APKs.");
			Assert.IsTrue (dotnet.Publish (msbuildArguments: ["--no-build", "-c", "Debug", outDirArgument, $"-p:PublishDir=\"{publishDir}\""]),
				"Publish should copy the existing APKs without building again.");

			string [] expectedApks = [$"{proj.PackageName}.apk", $"{proj.PackageName}-Signed.apk"];
			Assert.AreEqual (expectedApks.Length, Directory.GetFiles (Path.Combine (projectDirectory, publishDir), "*.apk").Length);
			foreach (var apk in expectedApks) {
				var builtApk = File.ReadAllBytes (Path.Combine (projectDirectory, outputDir, apk));
				var publishedApk = File.ReadAllBytes (Path.Combine (projectDirectory, publishDir, apk));
				Assert.IsTrue (builtApk.AsSpan ().SequenceEqual (publishedApk), $"Published APK differs from build output: {apk}");
			}

			Assert.IsFalse (dotnet.Publish (msbuildArguments: ["--no-build", "-c", "Debug", outDirArgument, "-p:AndroidPackageFormats=aab", $"-p:PublishDir=\"{publishDir}\""]));
			Assert.Contains ("error XA1053: No Android application packages were found", File.ReadAllText (dotnet.BuildLogFile));
		}

		[TestMethod]
		[DataRow ("GetApplicationArtifacts", true,  "Manifest Application")]
		[DataRow ("GetApplicationArtifacts", true,  "@string/app_name")]
		[DataRow ("Publish",                 false, "@string/app_name")]
		public void ApplicationArtifactsUseFinalManifestMetadata (string target, bool generateApplicationManifest, string applicationLabel)
		{
			const string packageName = "com.example.manifestmetadata";
			const string versionName = "9.8.7";
			const string versionCode = "987";
			var proj = new XamarinAndroidApplicationProject {
				EnableDefaultItems = true,
			};
			proj.SetProperty ("GenerateApplicationManifest", generateApplicationManifest.ToString ());
			proj.SetProperty ("ApplicationId", "com.example.property");
			proj.SetProperty ("ApplicationTitle", "Property Application");
			proj.SetProperty ("ApplicationDisplayVersion", "1.2.3");
			proj.SetProperty ("ApplicationVersion", "123");
			proj.AndroidManifest = proj.AndroidManifest
				.Replace ("package=\"${PACKAGENAME}\"", $"package=\"{packageName}\"")
				.Replace ("android:label=\"${PROJECT_NAME}\"", $"android:label=\"{applicationLabel}\"")
				.Replace ("android:versionName=\"1.0\"", $"android:versionName=\"{versionName}\"")
				.Replace ("android:versionCode=\"1\"", $"android:versionCode=\"{versionCode}\"");

			using var builder = CreateDllBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath)) {
				Verbosity = "minimal",
			};
			Assert.IsTrue (
				dotnet.Build (target: target, msbuildArguments: new [] { $"-getTargetResult:{target}" }),
				$"`dotnet build -t:{target} -getTargetResult:{target}` should succeed");

			var items = ReadApplicationArtifactTargetResultItems (dotnet.ProcessLogFile, target);
			Assert.AreEqual (2, items.Count, $"Actual items:{Environment.NewLine}{FormatApplicationArtifactTargetResultItems (items)}");
			AssertApplicationArtifactTargetResultItem (items, $"{packageName}.apk", "apk", "false", packageName, "", applicationLabel, applicationLabel, versionName, versionCode, "");
			AssertApplicationArtifactTargetResultItem (items, $"{packageName}-Signed.apk", "apk", "true", packageName, "", applicationLabel, applicationLabel, versionName, versionCode, "");
		}

		static List<Dictionary<string, string>> ReadApplicationArtifactTargetResultItems (string processLogFile, string target)
		{
			var output = File.ReadAllText (processLogFile);
			var jsonStart = output.IndexOf ('{');
			var jsonEnd = output.LastIndexOf ('}');
			Assert.IsGreaterThanOrEqualTo (0, jsonStart, $"Could not find JSON target result in {processLogFile}.{Environment.NewLine}{output}");
			Assert.IsGreaterThan (jsonStart, jsonEnd, $"Could not find complete JSON target result in {processLogFile}.{Environment.NewLine}{output}");

			using var document = JsonDocument.Parse (output.Substring (jsonStart, jsonEnd - jsonStart + 1));
			var targetResult = document.RootElement
				.GetProperty ("TargetResults")
				.GetProperty (target);
			Assert.AreEqual ("Success", targetResult.GetProperty ("Result").GetString (), $"Target {target} should succeed.");

			var items = new List<Dictionary<string, string>> ();
			foreach (var item in targetResult.GetProperty ("Items").EnumerateArray ()) {
				var metadata = new Dictionary<string, string> (StringComparer.Ordinal);
				foreach (var property in item.EnumerateObject ()) {
					metadata.Add (property.Name, property.Value.GetString () ?? "");
				}
				items.Add (metadata);
			}
			return items;
		}

		static void AssertApplicationArtifactTargetResultItem (List<Dictionary<string, string>> items, string fileName, string packageFormat, string signed, string applicationId, string abi, string applicationTitle, string applicationName, string applicationDisplayVersion, string applicationVersion, string mauiArtifact)
		{
			var matches = items.Where (item =>
				GetTargetResultMetadata (item, "Filename") + GetTargetResultMetadata (item, "Extension") == fileName &&
				GetTargetResultMetadata (item, "PackageFormat") == packageFormat &&
				GetTargetResultMetadata (item, "Signed") == signed &&
				GetTargetResultMetadata (item, "PackageId") == applicationId &&
				GetTargetResultMetadata (item, "Abi") == abi &&
				GetTargetResultMetadata (item, "ApplicationId") == applicationId &&
				GetTargetResultMetadata (item, "ApplicationTitle") == applicationTitle &&
				GetTargetResultMetadata (item, "ApplicationName") == applicationName &&
				GetTargetResultMetadata (item, "ApplicationDisplayVersion") == applicationDisplayVersion &&
				GetTargetResultMetadata (item, "ApplicationVersion") == applicationVersion &&
				GetTargetResultMetadata (item, "MauiArtifact") == mauiArtifact).ToList ();
			Assert.AreEqual (1, matches.Count, $"Expected application artifact item '{fileName}|{packageFormat}|{signed}|{applicationId}|{abi}|{applicationTitle}|{applicationName}|{applicationDisplayVersion}|{applicationVersion}|{mauiArtifact}'. Actual items:{Environment.NewLine}{FormatApplicationArtifactTargetResultItems (items)}");
			var identity = GetTargetResultMetadata (matches [0], "Identity");
			Assert.IsTrue (Path.IsPathRooted (identity), $"Expected application artifact item '{fileName}' to use a full path, but was '{identity}'.");
			Assert.AreEqual (GetTargetResultMetadata (matches [0], "FullPath"), identity, $"Expected application artifact item '{fileName}' identity to match its FullPath.");
		}

		static string GetTargetResultMetadata (Dictionary<string, string> item, string name)
		{
			return item.TryGetValue (name, out var value) ? value : "";
		}

		static string FormatApplicationArtifactTargetResultItems (List<Dictionary<string, string>> items)
		{
			return string.Join (Environment.NewLine, items.Select (item =>
				$"{GetTargetResultMetadata (item, "Identity")}|{GetTargetResultMetadata (item, "Filename")}{GetTargetResultMetadata (item, "Extension")}|{GetTargetResultMetadata (item, "PackageFormat")}|{GetTargetResultMetadata (item, "Signed")}|{GetTargetResultMetadata (item, "PackageId")}|{GetTargetResultMetadata (item, "Abi")}|{GetTargetResultMetadata (item, "ApplicationId")}|{GetTargetResultMetadata (item, "ApplicationTitle")}|{GetTargetResultMetadata (item, "ApplicationName")}|{GetTargetResultMetadata (item, "ApplicationDisplayVersion")}|{GetTargetResultMetadata (item, "ApplicationVersion")}|{GetTargetResultMetadata (item, "MauiArtifact")}"));
		}


		[TestMethod]
		[CombinatorialData]
		public void CheckAssemblyCounts ([CombinatorialValues (true, false)] bool isRelease,
				                 [CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			var proj = new XamarinFormsAndroidApplicationProject {
				IsRelease = isRelease,
				EmbedAssembliesIntoApk = true,
			};
			proj.SetRuntime (runtime);

			var targetArches = new [] { AndroidTargetArch.Arm64, AndroidTargetArch.X86_64 };
			proj.SetRuntimeIdentifiers (targetArches);
			proj.SetProperty (proj.ActiveConfigurationProperties, "AndroidUseAssemblyStore", "True");

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				string objPath = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath);

				EnvironmentHelper.ApplicationConfig app_config = EnvironmentHelper.ReadCoreClrBootstrap (objPath).Config;

				string apk = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
				var helper = new ArchiveAssemblyHelper (apk, useAssemblyStores: true);
				uint numberOfAssembliesInApk = app_config.number_of_assemblies_in_apk;

				foreach (AndroidTargetArch arch in targetArches) {
					Assert.AreEqual (
						(int) numberOfAssembliesInApk,
						helper.GetNumberOfAssemblies (arch: arch),
						$"Assembly count must be equal between ApplicationConfig and the archive contents for architecture {arch} (ABI: {MonoAndroidHelper.ArchToAbi (arch)})"
					);
				}

				// Debug assembly stores change on every code change, so they use fast deflate (ZIP flag bits 1 and 2).
				var entries = ReadZipEntryMetadata (apk);
				foreach (AndroidTargetArch arch in targetArches) {
					string entryName = $"lib/{MonoAndroidHelper.ArchToAbi (arch)}/libassembly-store.so";
					Assert.IsTrue (entries.TryGetValue (entryName, out var entry), $"The package must contain '{entryName}'.");
					Assert.AreEqual ((ushort) 8, entry.CompressionMethod, $"Unexpected compression method for '{entryName}'.");
					Assert.AreEqual (isRelease ? 0 : 0x6, entry.Flags & 0x6, $"Unexpected compression flags for '{entryName}'.");
				}
			}
		}

		static Dictionary<string, (ushort Flags, ushort CompressionMethod)> ReadZipEntryMetadata (string path)
		{
			const int EndOfCentralDirectorySize = 22;
			var entries = new Dictionary<string, (ushort Flags, ushort CompressionMethod)> (StringComparer.Ordinal);
			using var stream = File.OpenRead (path);
			using var reader = new BinaryReader (stream);
			stream.Seek (-EndOfCentralDirectorySize, SeekOrigin.End);
			Assert.AreEqual (0x06054b50u, reader.ReadUInt32 (), "The package must not have a ZIP comment.");
			stream.Seek (6, SeekOrigin.Current);
			ushort count = reader.ReadUInt16 ();
			stream.Seek (4, SeekOrigin.Current);
			stream.Seek (reader.ReadUInt32 (), SeekOrigin.Begin);
			for (int i = 0; i < count; i++) {
				Assert.AreEqual (0x02014b50u, reader.ReadUInt32 (), "Invalid ZIP central directory header.");
				stream.Seek (4, SeekOrigin.Current);
				ushort entryFlags = reader.ReadUInt16 ();
				ushort compressionMethod = reader.ReadUInt16 ();
				stream.Seek (16, SeekOrigin.Current);
				ushort nameLength = reader.ReadUInt16 ();
				ushort extraLength = reader.ReadUInt16 ();
				ushort commentLength = reader.ReadUInt16 ();
				stream.Seek (12, SeekOrigin.Current);
				string name = Encoding.UTF8.GetString (reader.ReadBytes (nameLength));
				stream.Seek (extraLength + commentLength, SeekOrigin.Current);
				entries [name] = (entryFlags, compressionMethod);
			}
			return entries;
		}

		[TestMethod]
		[TestCategory ("NightlyOnly")]
		[DataRow (false, AndroidRuntime.NativeAOT)]
		[DataRow (true, AndroidRuntime.CoreCLR)]
		[DataRow (true, AndroidRuntime.NativeAOT)]
		public void SmokeTestBuildWithSpecialCharacters (bool forms, AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var testName = "テスト";

			var rootPath = Path.Combine (Root, "temp", TestName);
			var proj = forms ?
				new XamarinFormsAndroidApplicationProject () :
				new XamarinAndroidApplicationProject ();
			proj.SetRuntime (runtime);
			proj.ProjectName = testName;
			proj.IsRelease = true;

			using (var builder = CreateApkBuilder (Path.Combine (rootPath, proj.ProjectName))){
				Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			}
		}

		public static string GetLinkedPath (ProjectBuilder builder, bool isRelease, string filename)
		{
			return isRelease ?
				builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "linked", filename)) :
				builder.Output.GetIntermediaryPath (Path.Combine ("android", "assets", filename));
		}

		[TestMethod]
		[CombinatorialData]
		public void CheckItemMetadata ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				Imports = {
					new Import (() => "My.Test.target") {
						TextContent = () => @"<Project xmlns=""http://schemas.microsoft.com/developer/msbuild/2003"">
	<Target Name=""CustomTarget"" AfterTargets=""UpdateAndroidAssets"" BeforeTargets=""UpdateAndroidInterfaceProxies"" >
		<Message Text=""Foo""/>
		<Message Text=""@(_AndroidAssetsDest->'%(CustomData)')"" />
	</Target>
	<Target Name=""CustomTarget2"" AfterTargets=""UpdateAndroidResources"" >
		<Message Text=""@(_AndroidResourceDest->'%(CustomData)')"" />
	</Target>
</Project>
						"
					},
				},
				OtherBuildItems = {
					new AndroidItem.AndroidAsset (() => "Assets\\foo.txt") {
						TextContent = () => "Foo",
						MetadataValues = "CustomData=AssetMetaDataOK"
					},
				}
			};
			proj.SetRuntime (runtime);

			var mainAxml = proj.AndroidResources.First (x => x.Include () == "Resources\\layout\\Main.axml");
			mainAxml.MetadataValues = "CustomData=ResourceMetaDataOK";

			using (var builder = CreateApkBuilder ()) {
				builder.Verbosity = LoggerVerbosity.Detailed;
				builder.Build (proj);
				StringAssertEx.Contains ("AssetMetaDataOK", builder.LastBuildOutput, "Metadata was not copied for AndroidAsset");
				StringAssertEx.Contains ("ResourceMetaDataOK", builder.LastBuildOutput, "Metadata was not copied for AndroidResource");
			}
		}

		// Context https://bugzilla.xamarin.com/show_bug.cgi?id=29706
		[TestMethod]
		[CombinatorialData]
		public void CheckLogicalNamePathSeperators ([CombinatorialValues (false, true)] bool isRelease, [CombinatorialValues (false, true)] bool useDesignerAssembly)
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;

			var illegalSeperator = IsWindows ? "/" : @"\";
			var dll = new XamarinAndroidLibraryProject () {
				ProjectName = "Library1",
				IsRelease = isRelease,
				AndroidResources = {
					new AndroidItem.AndroidResource (() => "Resources\\Test\\Test2.png") {
						BinaryContent = () => XamarinAndroidApplicationProject.icon_binary_mdpi,
						MetadataValues = string.Format (CultureInfo.InvariantCulture, "LogicalName=drawable{0}foo2.png", illegalSeperator)
					},
				},
			};
			dll.SetRuntime (runtime);

			var proj = new XamarinAndroidApplicationProject () {
				ProjectName = "Application1",
				IsRelease = isRelease,
				AndroidResources = {
					new AndroidItem.AndroidResource (() => "Resources\\Test\\Test.png") {
						BinaryContent = () => XamarinAndroidApplicationProject.icon_binary_mdpi,
						MetadataValues = string.Format (CultureInfo.InvariantCulture, "LogicalName=drawable{0}foo.png", illegalSeperator)
					},
				},
				References = {
					new BuildItem ("ProjectReference","..\\Library1\\Library1.csproj"),
				},
			};
			proj.SetRuntime (runtime);

			if (!useDesignerAssembly)
				dll.SetProperty ("AndroidUseDesignerAssembly", useDesignerAssembly.ToString ());
			proj.SetProperty ("AndroidUseDesignerAssembly", useDesignerAssembly.ToString ());
			var path = Path.Combine ("temp", TestName);
			using (var b = CreateDllBuilder (Path.Combine (path, dll.ProjectName))) {
				Assert.IsTrue (b.Build (dll), "Build should have succeeded.");
				using (var builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName), isRelease)) {
					Assert.IsTrue (builder.Build (proj), "Build should have succeeded");
					string resource_designer_cs = GetResourceDesignerPath (builder, proj);
					var contents = GetResourceDesignerText (proj, resource_designer_cs);
					Assert.Contains ("public const int foo =", contents);
					Assert.Contains ("public const int foo2 =", contents);
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void ApplicationJavaClassProperties ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (runtime);
			proj.SetProperty ("AndroidApplicationJavaClass", "android.test.mock.MockApplication");
			var builder = CreateApkBuilder ();
			builder.Build (proj);
			var appsrc = File.ReadAllText (Path.Combine (Root, builder.ProjectDirectory, "obj", "Debug", "android", "AndroidManifest.xml"));
			Assert.IsTrue (appsrc.Contains ("android.test.mock.MockApplication"), "app class");
			builder.Dispose ();
		}

		[TestMethod]
		[CombinatorialData]
		public void ApplicationIdPlaceholder ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (runtime);
			proj.AndroidManifest = proj.AndroidManifest.Replace ("</application>", "<provider android:name='${applicationId}' android:authorities='example' /></application>");
			using (var builder = CreateApkBuilder ()) {
				builder.Build (proj);
				var manifest = XDocument.Load (Path.Combine (Root, builder.ProjectDirectory, "obj", "Debug", "android", "AndroidManifest.xml"));
				var namespaceResolver = new XmlNamespaceManager (new NameTable ());
				namespaceResolver.AddNamespace ("android", "http://schemas.android.com/apk/res/android");
				var element = manifest.XPathSelectElement ($"/manifest/application/provider[@android:name='{proj.PackageName}']", namespaceResolver);
				Assert.IsNotNull (element, "placeholder not replaced");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AarContentExtraction ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var aar = new AndroidItem.AndroidAarLibrary ("Jars\\android-crop-1.0.1.aar") {
				// https://mvnrepository.com/artifact/com.soundcloud.android/android-crop/1.0.1
				WebContent = $"{TestEnvironment.DotNetPublicMaven}/com/soundcloud/android/android-crop/1.0.1/android-crop-1.0.1.aar"
			};
			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				OtherBuildItems = {
					aar,
					new AndroidItem.AndroidAarLibrary ("fragment-1.2.2.aar") {
						WebContent = $"{TestEnvironment.DotNetPublicMaven}/androidx/fragment/fragment/1.2.2/fragment-1.2.2.aar"
					}
				},
			};
			proj.SetRuntime (runtime);

			using (var builder = CreateApkBuilder ()) {
				Assert.IsTrue (builder.Build (proj), "Build should have succeeded");
				var cache = builder.Output.GetIntermediaryPath ("libraryprojectimports.cache");
				Assert.IsTrue (File.Exists (cache), $"{cache} should exist.");
				var assemblyIdentityMap = builder.Output.GetAssemblyMapCache ();
				var libraryProjects = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath, "lp");
				var assemblyIdentityIndex = assemblyIdentityMap.FindIndex (entry => Path.GetFileName (entry) == "android-crop-1.0.1.aar");
				Assert.IsTrue (File.Exists (Path.Combine (libraryProjects, assemblyIdentityIndex.ToString (CultureInfo.InvariantCulture), "jl", "classes.jar")),
					"classes.jar was not extracted from the aar.");
				Assert.IsTrue (builder.Build (proj), "Build should have succeeded");
				Assert.IsTrue (builder.Output.IsTargetSkipped ("_ResolveLibraryProjectImports"),
					"_ResolveLibraryProjectImports should not have run.");

				var doc = XDocument.Load (cache);
				var expectedCount = doc.Elements ("Paths").Elements ("ResolvedResourceDirectories").Count ();

				aar.Timestamp = DateTimeOffset.UtcNow.Add (TimeSpan.FromMinutes (2));
				Assert.IsTrue (builder.Build (proj), "Build should have succeeded");
				Assert.IsFalse (builder.Output.IsTargetSkipped ("_ResolveLibraryProjectImports"),
					"_ResolveLibraryProjectImports should have run.");

				doc = XDocument.Load (cache);
				var count = doc.Elements ("Paths").Elements ("ResolvedResourceDirectories").Count ();
				Assert.AreEqual (expectedCount, count, "The same number of resource directories should have been resolved.");

				//NOTE: the designer requires the paths to be full paths
				foreach (var paths in doc.Elements ("Paths")) {
					foreach (var element in paths.Elements ("Path")) {
						var path = element.Value;
						if (!string.IsNullOrEmpty (path)) {
							Assert.IsTrue (path == Path.GetFullPath (path), $"`{path}` is not a full path!");
						}
					}
				}
				Assert.IsFalse (Directory.EnumerateFiles (libraryProjects, "lint.jar", SearchOption.AllDirectories).Any (),
					"`lint.jar` should not be extracted!");
			}
		}

#pragma warning disable 414
		public static object [] [] GeneratorValidateEventNameArgs = new object [] [] {
			new object [] { false, true, string.Empty, string.Empty },
			new object [] { false, false, "<attr path=\"/api/package/class[@name='Test']/method[@name='setOn123Listener']\" name='eventName'>OneTwoThree</attr>", string.Empty },
			new object [] { true, true, string.Empty, "String s" },
		};
#pragma warning restore 414

		[TestMethod]
		[DynamicData (nameof (GeneratorValidateEventNameArgs))]
		public void GeneratorValidateEventName (bool failureExpected, bool warningExpected, string metadataFixup, string methodArgs)
		{
			// This test uses the default runtime. It checks generator output, independent on the runtime, so there's no need to repeat it across all the runtimes
			string java = @"
package com.xamarin.testing;

public class Test
{
	public void setOnAbcListener (OnAbcListener listener)
	{
	}

	public void setOn123Listener (On123Listener listener)
	{
	}

	public interface OnAbcListener
	{
		public void onAbc ();
	}

	public interface On123Listener
	{
		public void onAbc (%%ARGS%%);
	}
}
".Replace ("%%ARGS%%", methodArgs);
			var path = Path.Combine (Root, "temp", $"GeneratorValidateEventName{failureExpected}{warningExpected}");
			var javaDir = Path.Combine (path, "java", "com", "xamarin", "testing");
			if (Directory.Exists (javaDir))
				Directory.Delete (javaDir, true);
			Directory.CreateDirectory (javaDir);
			var proj = new XamarinAndroidBindingProject () {
				AndroidClassParser = "class-parse",
			};
			proj.MetadataXml = "<metadata>" + metadataFixup + "</metadata>";
			proj.Jars.Add (new AndroidItem.EmbeddedJar (Path.Combine ("java", "test.jar")) {
				BinaryContent = new JarContentBuilder () {
					BaseDirectory = Path.Combine (path, "java"),
					JarFileName = "test.jar",
					JavaSourceFileName = Path.Combine ("com", "xamarin", "testing", "Test.java"),
					JavaSourceText = java
				}.Build
			});
			using (var builder = CreateDllBuilder (path, false, false)) {
				bool result = false;
				try {
					result = builder.Build (proj);
					Assert.AreEqual (warningExpected, builder.LastBuildOutput.ContainsText ("warning BG8504"), "warning BG8504 is expected: " + warningExpected);
				} catch (FailedBuildException) {
					if (!failureExpected)
						throw;
				}
				Assert.AreEqual (failureExpected, !result, "Should build fail?");
			}
		}

#pragma warning disable 414
		public static object [] [] GeneratorValidateMultiMethodEventNameArgs = new object [] [] {
			new object [] { false, "BG8505", string.Empty, string.Empty },
			new object [] { false, null, "<attr path=\"/api/package/interface[@name='Test.OnFooListener']/method[@name='on123']\" name='eventName'>One23</attr>", string.Empty },
			new object [] { false, null, @"
					<attr path=""/api/package/interface[@name='Test.OnFooListener']/method[@name='on123']"" name='eventName'>One23</attr>
					<attr path=""/api/package/interface[@name='Test.OnFooListener']/method[@name='on123']"" name='argsType'>OneTwoThreeEventArgs</attr>
				", "String s" },
			new object [] { true, "BG8504", string.Empty, "String s" },
		};
#pragma warning restore 414

		[TestMethod]
		[DynamicData (nameof (GeneratorValidateMultiMethodEventNameArgs))]
		public void GeneratorValidateMultiMethodEventName (bool failureExpected, string expectedWarning, string metadataFixup, string methodArgs)
		{
			// This test uses the default runtime. It checks generator output, independent on the runtime, so there's no need to repeat it across all the runtimes
			string java = @"
package com.xamarin.testing;

public class Test
{
	public void setOnFooListener (OnFooListener listener)
	{
	}

	public interface OnFooListener
	{
		public void onAbc ();
		public void on123 (%%ARGS%%);
	}
}
".Replace ("%%ARGS%%", methodArgs);
			var path = Path.Combine (Root, "temp", $"GeneratorValidateMultiMethodEventName{failureExpected}{expectedWarning}{methodArgs}");
			var javaDir = Path.Combine (path, "java", "com", "xamarin", "testing");
			if (Directory.Exists (javaDir))
				Directory.Delete (javaDir, true);
			Directory.CreateDirectory (javaDir);
			var proj = new XamarinAndroidBindingProject () {
				AndroidClassParser = "class-parse",
			};
			proj.MetadataXml = "<metadata>" + metadataFixup + "</metadata>";
			proj.Jars.Add (new AndroidItem.EmbeddedJar (Path.Combine ("java", "test.jar")) {
				BinaryContent = new JarContentBuilder () {
					BaseDirectory = Path.Combine (path, "java"),
					JarFileName = "test.jar",
					JavaSourceFileName = Path.Combine ("com", "xamarin", "testing", "Test.java"),
					JavaSourceText = java
				}.Build
			});
			using (var builder = CreateDllBuilder (path, false, false)) {
				try {
					builder.Build (proj);
					if (failureExpected)
						Assert.Fail ("Build should fail.");
					if (expectedWarning == null)
						Assert.IsFalse (builder.LastBuildOutput.ContainsText ("warning BG850"), "warning BG850* is NOT expected");
					else
						Assert.IsTrue (builder.LastBuildOutput.ContainsText ("warning " + expectedWarning), "warning " + expectedWarning + " is expected.");
				} catch (FailedBuildException) {
					if (!failureExpected)
						throw;
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildApplicationWithSpacesInPath ([CombinatorialValues (true, false)] bool enableMultiDex, [CombinatorialValues ("", "r8")] string linkTool, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var folderName = Path.Combine (Root, "temp", TestName);
			var lib = new XamarinAndroidLibraryProject {
				IsRelease = true,
				ProjectName = "Library1"
			};
			lib.SetRuntime (runtime);

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				LinkTool = linkTool,
				References = { new BuildItem ("ProjectReference", $"..\\{TestName}Library1\\Library1.csproj") },
			};
			proj.SetRuntime (runtime);
			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaLibrary", "Hello (World).jar") { BinaryContent = () => Convert.FromBase64String (@"
UEsDBBQACAgIAMl8lUsAAAAAAAAAAAAAAAAJAAQATUVUQS1JTkYv/soAAAMAUEsHCAAAAAACAAAAA
AAAAFBLAwQUAAgICADJfJVLAAAAAAAAAAAAAAAAFAAAAE1FVEEtSU5GL01BTklGRVNULk1G803My0
xLLS7RDUstKs7Mz7NSMNQz4OVyLkpNLElN0XWqBAlY6BnEG5oaKWj4FyUm56QqOOcXFeQXJZYA1Wv
ycvFyAQBQSwcIbrokAkQAAABFAAAAUEsDBBQACAgIAIJ8lUsAAAAAAAAAAAAAAAASAAAAc2FtcGxl
L0hlbGxvLmNsYXNzO/Vv1z4GBgYTBkEuBhYGXg4GPnYGfnYGAUYGNpvMvMwSO0YGZg3NMEYGFuf8l
FRGBn6fzLxUv9LcpNSikMSkHKAIa3l+UU4KI4OIhqZPVmJZon5OYl66fnBJUWZeujUjA1dwfmlRcq
pbJkgtl0dqTk6+HkgZDwMrAxvQFrCIIiMDT3FibkFOqj6Yz8gggDDKPykrNbmEQZGBGehCEGBiYAR
pBpLsQJ4skGYE0qxa2xkYNwIZjAwcQJINIggkORm4oEqloUqZhZg2oClkB5LcYLN5AFBLBwjQMrpO
0wAAABMBAABQSwECFAAUAAgICADJfJVLAAAAAAIAAAAAAAAACQAEAAAAAAAAAAAAAAAAAAAATUVUQ
S1JTkYv/soAAFBLAQIUABQACAgIAMl8lUtuuiQCRAAAAEUAAAAUAAAAAAAAAAAAAAAAAD0AAABNRV
RBLUlORi9NQU5JRkVTVC5NRlBLAQIUABQACAgIAIJ8lUvQMrpO0wAAABMBAAASAAAAAAAAAAAAAAA
AAMMAAABzYW1wbGUvSGVsbG8uY2xhc3NQSwUGAAAAAAMAAwC9AAAA1gEAAAAA") });
			if (enableMultiDex)
				proj.SetProperty ("AndroidEnableMultiDex", "True");

			using (var libb = CreateDllBuilder (Path.Combine ("temp", $"{folderName}Library1")))
			using (var b = CreateApkBuilder (Path.Combine ("temp", folderName))) {
				libb.Build (lib);
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				Assert.IsFalse (b.LastBuildOutput.ContainsText ("Duplicate zip entry"), "Should not get warning about [META-INF/MANIFEST.MF]");

				var className = runtime switch {
					AndroidRuntime.NativeAOT => "Lnet/dot/jni/nativeaot/NativeAotRuntimeProvider;",
					_ => "Lmono/MonoRuntimeProvider;"
				};
				var dexFile = b.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
				Assert.IsTrue (File.Exists (dexFile));
				Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
			}
		}

		//This test validates the _CleanIntermediateIfNeeded target
		[TestMethod]
		[CombinatorialData]
		public void BuildAfterUpgradingNuget ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.MainActivity = proj.DefaultMainActivity.Replace ("public class MainActivity : Activity", "public class MainActivity : AndroidX.AppCompat.App.AppCompatActivity");

			proj.PackageReferences.Add (new Package {
				Id = "Xamarin.AndroidX.AppCompat",
				Version = "1.6.1.5",
			});

			using (var b = CreateApkBuilder ()) {
				//[TearDown] will still delete if test outcome successful, I need logs if assertions fail but build passes
				b.CleanupAfterSuccessfulBuild =
					b.CleanupOnDispose = false;
				b.Verbosity = LoggerVerbosity.Detailed;
				var projectDir = Path.Combine (Root, b.ProjectDirectory);
				if (Directory.Exists (projectDir))
					Directory.Delete (projectDir, true);
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");
				Assert.IsFalse (b.Output.IsTargetSkipped ("_CleanIntermediateIfNeeded"), "`_CleanIntermediateIfNeeded` should have run for the first build!");

				var nugetStamp = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, "stamp", "_CleanIntermediateIfNeeded.stamp");
				Assert.IsTrue (File.Exists (nugetStamp), "`_CleanIntermediateIfNeeded` did not create stamp file!");
				string build_props = b.Output.GetIntermediaryPath ("build.props");
				Assert.IsTrue (File.Exists (build_props), "build.props should exist after first build.");

				proj.PackageReferences.Remove (proj.PackageReferences.Single (p => p.Id == "Xamarin.AndroidX.AppCompat"));
				//NOTE: this should be newer than specified above
				proj.PackageReferences.Add (KnownPackages.AndroidXAppCompat);
				b.Save (proj, doNotCleanupOnUpdate: true);
				Assert.IsTrue (b.Build (proj), "second build should have succeeded.");
				Assert.IsFalse (b.Output.IsTargetSkipped ("_CleanIntermediateIfNeeded"), "`_CleanIntermediateIfNeeded` should have run for the second build!");
				Assert.IsTrue (File.Exists (nugetStamp), "`_CleanIntermediateIfNeeded` did not create stamp file!");
				Assert.IsTrue (StringAssertEx.ContainsText (b.LastBuildOutput, "Refreshing Xamarin.AndroidX.AppCompat.dll"), "`ResolveLibraryProjectImports` should not skip `Xamarin.AndroidX.AppCompat.dll`!");
				Assert.IsTrue (File.Exists (build_props), "build.props should exist after second build.");

				proj.MainActivity = proj.MainActivity.Replace ("clicks", "CLICKS");
				proj.Touch ("MainActivity.cs");
				Assert.IsTrue (b.Build (proj), "third build should have succeeded.");
				Assert.IsTrue (b.Output.IsTargetSkipped ("_CleanIntermediateIfNeeded"), "A build with no changes to NuGets should *not* trigger `_CleanIntermediateIfNeeded`!");
				Assert.IsTrue (File.Exists (build_props), "build.props should exist after third build.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		[TestCategory ("SmokeTests")]
		public void BuildInDesignTimeMode (
				[CombinatorialValues (false, true)]
				bool buildingInsideVisualStudio,
				[CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)]
				AndroidRuntime runtime
			)
		{
			var path = Path.Combine (Root, "temp", $"BuildInDesignTimeMode_{buildingInsideVisualStudio}_{runtime}");
			var parameters = new [] { "DesignTimeBuild=true", $"BuildingInsideVisualStudio={buildingInsideVisualStudio}" };
			var lib = new XamarinAndroidLibraryProject () {
				ProjectName = "Lib1",
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "public class Foo { }"
					},
				},
				AndroidResources = {
					new AndroidItem.AndroidResource (() => "Resources\\drawable\\foo.png") {
						BinaryContent = () => XamarinAndroidApplicationProject.icon_binary_mdpi,
					},
				},
			};
			lib.SetRuntime (runtime);

			var proj = new XamarinAndroidApplicationProject () {
				ProjectName = "App1",
				IsRelease = true,
				References = {
					new BuildItem.ProjectReference (@"..\Lib1\Lib1.csproj", lib.ProjectName, lib.ProjectGuid),
				},
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => "public class Bar : Foo { }"
					},
				},
			};
			proj.SetRuntime (runtime);
			using (var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName)))
			using (var builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName))) {
				Assert.IsTrue (libBuilder.DesignTimeBuild (lib, parameters: parameters), "Library design-time build should have succeeded.");
				builder.Target = "UpdateAndroidResources";
				Assert.IsTrue (builder.Build (proj, parameters: parameters), "First design-time build should have succeeded.");
				builder.Output.AssertTargetIsNotSkipped ("_CreatePropertiesCache");
				builder.Output.AssertTargetIsNotSkipped ("_GenerateRtxt");
				builder.Output.AssertTargetIsSkipped ("_UpdateAndroidResgen", defaultIfNotUsed: true);
				Assert.IsTrue (builder.Build (proj, parameters: parameters), "Second design-time build should have succeeded.");
				builder.Output.AssertTargetIsNotSkipped ("_CreatePropertiesCache");
				builder.Output.AssertTargetIsSkipped ("_GenerateRtxt");
				var intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
				var rTxtFile = Path.Combine (intermediate, "designtime", "R.txt");
				Assert.IsTrue (File.Exists (rTxtFile), $"'{rTxtFile}' should exist.");
				rTxtFile = Path.Combine (intermediate, "R.txt");
				Assert.IsFalse (File.Exists (rTxtFile), $"'{rTxtFile}' should not exist.");
				Assert.IsTrue (builder.Build (proj, parameters: parameters), "Third design-time build should have succeeded.");
				builder.Output.AssertTargetIsNotSkipped ("_CreatePropertiesCache");
				builder.Output.AssertTargetIsSkipped ("_GenerateRtxt");
				Assert.IsTrue (builder.Clean (proj), "Clean Should have succeeded");
				builder.Target = "_CleanDesignTimeIntermediateDir";
				Assert.IsTrue (builder.Build (proj), "_CleanDesignTimeIntermediateDir should have succeeded");
				rTxtFile = Path.Combine (intermediate, "designtime", "R.txt");
				Assert.IsFalse (File.Exists (rTxtFile), $"'{rTxtFile}' should not exist.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void IfAndroidJarDoesNotExistThrowXA5207 ([CombinatorialValues (true, false)] bool buildingInsideVisualStudio)
		{
			// This test runs on the default runtime, it's testing a runtime-agnostic feature.
			var path = Path.Combine ("temp", TestName);
			var AndroidSdkDirectory = CreateFauxAndroidSdkDirectory (Path.Combine (path, "android-sdk"), "24.0.1", new ApiInfo [] { new ApiInfo { Id = "30" } });
			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = true,
			};

			using (var builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName), false, false)) {
				builder.ThrowOnBuildFailure = false;
				builder.BuildingInsideVisualStudio = buildingInsideVisualStudio;
				Assert.IsTrue (builder.DesignTimeBuild (proj), "DesignTime build should succeed.");
				Assert.IsFalse (builder.LastBuildOutput.ContainsText ("error XA5207:"), "XA5207 should not have been raised.");
				builder.Target = "AndroidPrepareForBuild";
				Assert.IsFalse (builder.Build (proj, parameters: new string [] {
					$"AndroidSdkBuildToolsVersion=24.0.1",
					$"AndroidSdkDirectory={AndroidSdkDirectory}",
				}), "Build should have failed");
				Assert.IsTrue (builder.LastBuildOutput.ContainsText ("error XA5207:"), "XA5207 should have been raised.");
				Assert.IsTrue (builder.LastBuildOutput.ContainsText ($"Could not find android.jar for API level {proj.TargetSdkVersion}"), "XA5207 should have had a good error message.");
				if (buildingInsideVisualStudio)
					Assert.IsTrue (builder.LastBuildOutput.ContainsText ($"Either install it in the Android SDK Manager"), "XA5207 should have an error message for Visual Studio.");
				else
				    Assert.IsTrue (builder.LastBuildOutput.ContainsText ($"You can install the missing API level by running"), "XA5207 should have an error message for the command line.");
			}
			Directory.Delete (AndroidSdkDirectory, recursive: true);
		}

		[TestMethod]
		public void MinorApiLevelFallbackThrowsXA5207 ()
		{
			var stableApiLevel = XABuildConfig.AndroidLatestStableApiLevel;
			if (stableApiLevel.Minor == 0) {
				Assert.Inconclusive ("This test requires a minor API level as the stable target.");
			}
			// Verifies that when targeting a minor API level (like 36.1), we don't fall back to the major version (36)
			// if the minor version platform is not installed. See: https://github.com/dotnet/android/issues/10720
			var path = Path.Combine ("temp", TestName);
			// Create a fake SDK with only the major platform.
			var AndroidSdkDirectory = CreateFauxAndroidSdkDirectory (Path.Combine (path, "android-sdk"), $"{stableApiLevel.Major}.0.0", [
				new ApiInfo { Id = $"{stableApiLevel.Major}" },
				new ApiInfo { Id = $"{stableApiLevel.Major}.0" },
			]);
			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = true,
				TargetFramework = $"{XABuildConfig.LatestDotNetTargetFramework}-android{stableApiLevel}",
				ExtraNuGetConfigSources = {
					Path.Combine (XABuildPaths.BuildOutputDirectory, "nuget-unsigned"),
				},
			};

			using (var builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName), false, false)) {
				builder.ThrowOnBuildFailure = false;
				Assert.IsFalse (builder.Build (proj, parameters: [
					$"AndroidSdkBuildToolsVersion={stableApiLevel.Major}.0.0",
					$"AndroidSdkDirectory={AndroidSdkDirectory}",
				]), $"Build should have failed because android-{stableApiLevel} is not installed");
				Assert.IsTrue (builder.LastBuildOutput.ContainsText ("error XA5207:"), "XA5207 should have been raised.");
				Assert.IsTrue (builder.LastBuildOutput.ContainsText ($"{stableApiLevel}"), "Error message should mention the API level.");
			}
			Directory.Delete (AndroidSdkDirectory, recursive: true);
		}

		[TestMethod]
		public void BuildWithDeviceLockedStateListener ()
		{
			var stableApiLevel = XABuildConfig.AndroidLatestStableApiLevel;

			// Verifies that implementing DeviceLockedStateListener (introduced in API 36.1) builds successfully.
			// This is a regression test for https://github.com/dotnet/android/issues/10720
			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = true,
				TargetFramework = $"{XABuildConfig.LatestDotNetTargetFramework}-android{stableApiLevel}",
				ExtraNuGetConfigSources = {
					Path.Combine (XABuildPaths.BuildOutputDirectory, "nuget-unsigned"),
				},
				Sources = {
					new BuildItem.Source ("DeviceLockedStateListenerImpl.cs") {
						TextContent = () => @"
using Android.App;

namespace UnnamedProject
{
	public class DeviceLockedStateListenerImpl : Java.Lang.Object, KeyguardManager.IDeviceLockedStateListener
	{
		public void OnDeviceLockedStateChanged (bool isDeviceLocked)
		{
		}
	}
}
",
					},
				},
			};

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded");
		}

		[TestMethod]
		[CombinatorialData]
		public void InvalidTargetPlatformVersion ([CombinatorialValues ("android33", "android37.0", "android37.1", "android99.0")] string platformVersion)
		{
			// This test runs on the default runtime, it's testing a runtime-agnostic feature.
			var project = new XamarinAndroidApplicationProject {
				TargetFramework = $"{XABuildConfig.LatestDotNetTargetFramework}-{platformVersion}",
			};
			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (project), "build should fail");

			Assert.IsTrue (builder.LastBuildOutput.ContainsText ("error NETSDK1140:"), "NETSDK1140 should have been raised.");
		}

		[TestMethod]
		[CombinatorialData]
		public void XA4212 ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem ("Compile", "MyBadJavaObject.cs") { TextContent = () => @"
using System;
using Android.Runtime;
namespace UnnamedProject {
    public class MyBadJavaObject : IJavaObject
    {
        public IntPtr Handle {
			get {return IntPtr.Zero;}
        }

        public void Dispose ()
        {
        }
    }
}" });
			using (var builder = CreateApkBuilder ()) {
				builder.ThrowOnBuildFailure = false;
				Assert.IsFalse (builder.Build (proj), "Build should have failed with XA4212.");
				StringAssertEx.Contains ($"error : XA4", builder.LastBuildOutput, "Error should be XA4212");
				StringAssertEx.Contains ($"Type `UnnamedProject.MyBadJavaObject` implements `Android.Runtime.IJavaObject`", builder.LastBuildOutput, "Error should mention MyBadJavaObject");
				Assert.IsTrue (builder.Build (proj, parameters: new [] { "AndroidErrorOnCustomJavaObject=False" }), "Build should have succeeded.");
				StringAssertEx.Contains ($"warning : XA4", builder.LastBuildOutput, "warning XA4212");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void Desugar ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration, [CombinatorialValues ("", "r8")] string linkTool)
		{
			var (isRelease, runtime) = configuration;

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				// desugar is on by default with r8
				LinkTool = linkTool,
			};
			proj.SetRuntime (runtime);

			//Add a BroadcastReceiver
			proj.Sources.Add (new BuildItem.Source ("MyReceiver.cs") {
				TextContent = () => @"
using Android.Content;

[BroadcastReceiver(Process = "":remote"", Name = ""foo.MyReceiver"")]
public class MyReceiver : BroadcastReceiver
{
    public override void OnReceive(Context context, Intent intent) { }
}",
			});

			//Okhttp and Okio
			//https://github.com/square/okhttp
			//https://github.com/square/okio
			if (!string.IsNullOrEmpty (linkTool)) {
				//NOTE: these are just enough rules to get it to build, not optimal
				var rules = new List<string> {
					"-dontwarn com.google.devtools.build.android.desugar.**",
					"-dontwarn javax.annotation.**",
					"-dontwarn org.codehaus.mojo.animal_sniffer.*",
				};
				//FIXME: We aren't de-BOM'ing proguard files?
				var bytes = Files.UTF8withoutBOM.GetBytes (string.Join (Environment.NewLine, rules));
				proj.OtherBuildItems.Add (new BuildItem ("ProguardConfiguration", "okhttp3.pro") {
					BinaryContent = () => bytes,
				});
			}
			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaLibrary", "okio-1.13.0.jar") {
				TestResourceFileName = "okio-1.13.0.jar"
			});
			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaLibrary", "okhttp-3.8.0.jar") {
				TestResourceFileName = "okhttp-3.8.0.jar"
			});
			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaLibrary", "retrofit-2.3.0.jar") {
				TestResourceFileName = "retrofit-2.3.0.jar"
			});
			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaLibrary", "converter-gson-2.3.0.jar") {
				TestResourceFileName = "converter-gson-2.3.0.jar"
			});
			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaLibrary", "gson-2.7.jar") {
				TestResourceFileName = "gson-2.7.jar"
			});
			/* The source is simple:
			 *
				public class Lambda
				{
				    public void foo()
				    {
				        Runnable r = () -> System.out.println("whee");
					r.run();
				    }
				}
			 *
			 * We wanted to use AndroidJavaSource to simply compile it, but with
			 * android.jar as bootclasspath, it is impossible to compile lambdas.
			 * Therefore we compiled it without android.jar (javac Lambda.java)
			 * and then manually archived it (jar cvf Lambda.jar Lambda.class).
			 */

			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaLibrary", "Lambda.jar") { BinaryContent = () => Convert.FromBase64String (@"
UEsDBBQACAgIAECRZ0sAAAAAAAAAAAAAAAAJAAQATUVUQS1JTkYv/soAAAMAUEsHCAAAAAACAAAA
AAAAAFBLAwQUAAgICABBkWdLAAAAAAAAAAAAAAAAFAAAAE1FVEEtSU5GL01BTklGRVNULk1G803M
y0xLLS7RDUstKs7Mz7NSMNQz4OVyLkpNLElN0XWqBAlY6BnEGxobKmj4FyUm56QqOOcXFeQXJZYA
1WvycvFyAQBQSwcIUQoqTEQAAABFAAAAUEsDBBQACAgIACWRZ0sAAAAAAAAAAAAAAAAMAAAATGFt
YmRhLmNsYXNznVNdTxNBFD1DaafdLrQWip+gxaJdEIrfDzU+2MRIUoVYwvu0HWBhO9PszmL6s/RB
Iw/+AONvMt7pEotWiXEf5sz9OOfeuTvz9fvpFwCP8NRBFpdKtF/I4zKu5HAV17K47uAGFjmWOG4y
ZJ75yjfPGVI1b49huql7kqHQ8pV8E/c7MtwVnYA8qX2tGdxA9Ds9USWjusngtHUcduVL32bkW6PY
xpE4ES5ycBiKL7Q2kQnF4LU0h7oXFTK4VYRDUHGxjNscVYsOx4qLO7hLDbw7lJKj5sLDKrWXiJKU
la0HQh3UtztHsmscrOGeA451ai6MFcNCzWuNs97GStnWGwylSe8vgu1hZGSfZHRsGMqJiK/rO6Gv
TNuEUvRJZe4PbgY+sFZA5cu1c9Up7KuDhrfHseGijocuZu1ElscpvjrRx7KeHJDmI/ZF1+hwSJPs
jy2Ox3YKWh/HA5r/llIybAYiimTE8O18yTO9ZNKvhOoFMqomxMZkZ38j7g4H8v+CScmLud5ktCmC
oO0b2eB4wrDyT+dhWLo4DxW6GFnYLwVmLyOtebIWCRlhevUT2Hva0ExpzYycNjTzM3WdcIpw5tRC
a+0zUgxjyiwpkw5RM2TzomN/8Bm1MiICuQ+YLqU/IvN7pTSRC4RTKOIBoSVu0pO9T0/UPliX7DnK
mUcZ8z8AUEsHCLuHtAn+AQAA0QMAAFBLAQIUABQACAgIAECRZ0sAAAAAAgAAAAAAAAAJAAQAAAAA
AAAAAAAAAAAAAABNRVRBLUlORi/+ygAAUEsBAhQAFAAICAgAQZFnS1EKKkxEAAAARQAAABQAAAAA
AAAAAAAAAAAAPQAAAE1FVEEtSU5GL01BTklGRVNULk1GUEsBAhQAFAAICAgAJZFnS7uHtAn+AQAA
0QMAAAwAAAAAAAAAAAAAAAAAwwAAAExhbWJkYS5jbGFzc1BLBQYAAAAAAwADALcAAAD7AgAAAAA=
				") });
			using (var builder = CreateApkBuilder ()) {
				Assert.IsTrue (builder.Build (proj), "Build should have succeeded");
				Assert.IsFalse (builder.LastBuildOutput.ContainsText ("Duplicate zip entry"), "Should not get warning about [META-INF/MANIFEST.MF]");

				var className = runtime switch {
					AndroidRuntime.NativeAOT => "Lnet/dot/jni/nativeaot/NativeAotRuntimeProvider;",
					_ => "Lmono/MonoRuntimeProvider;"
				};
				var dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
				Assert.IsTrue (File.Exists (dexFile));
				Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
				className = runtime switch {
					AndroidRuntime.NativeAOT => "Lnet/dot/jni/nativeaot/NativeAotRuntimeProvider_1;",
					_ => "Lmono/MonoRuntimeProvider_1;"
				};
				Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
			}
		}

		//See: https://developer.android.com/about/versions/marshmallow/android-6.0-changes#behavior-apache-http-client
		[TestMethod]
		[CombinatorialData]
		public void MissingOrgApacheHttpClient ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				Sources = {
					new BuildItem.Source ("ApacheHttpClient.cs") {
						BinaryContent = () => ResourceData.ApacheHttpClient_cs,
					},
				},
			};
			proj.SetRuntime (runtime);
			proj.AndroidManifest = proj.AndroidManifest.Replace ("</application>",
				"<uses-library android:name=\"org.apache.http.legacy\" android:required=\"false\" /></application>");
			proj.SetProperty ("AndroidEnableMultiDex", "True");

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded");
			}
		}

		//NOTE: tests type forwarders in Mono.Android.dll to System.Drawing.Common.dll
		[TestMethod]
		[CombinatorialData]
		public void SystemDrawingCommon ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "class Foo { System.Drawing.Color bar; }"
					}
				},
				PackageReferences = {
					KnownPackages.Acr_UserDialogs,
				}
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			}
		}

		//NOTE: Referencing only Microsoft.Extensions.Http, surfaced a bug in <ResolveAssemblies/>
		[TestMethod]
		[CombinatorialData]
		public void MicrosoftExtensionsHttp ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			// The goal is to create a project with only this <PackageReference/>
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				PackageReferences = {
					KnownPackages.Microsoft_Extensions_Http,
				}
			};
			proj.SetRuntime (runtime);
			proj.References.Clear ();
			proj.Sources.Clear ();
			// We have to add a custom Target to remove Java.Interop and System.Runtime
			proj.Imports.Add (new Import ("foo.targets") {
				TextContent = () => @"<?xml version=""1.0"" encoding=""utf-16""?>
<Project ToolsVersion=""4.0"" xmlns=""http://schemas.microsoft.com/developer/msbuild/2003"">
	<Target Name=""_Foo"" BeforeTargets=""_ResolveAssemblies"">
		<ItemGroup>
			<_Remove Include=""@(_ReferencePath)"" Condition=""'%(FileName)' == 'Java.Interop' Or '%(FileName)' == 'System.Runtime'"" />
			<_ReferencePath Remove=""@(_Remove)"" />
		</ItemGroup>
	</Target>
</Project>"
			});
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			}
		}

		static IEnumerable<TestDataRow<(bool enabled, bool isRelease, bool globalProperty, AndroidRuntime runtime)>> Get_AndroidEnableFastDeploymentData ()
		{
			foreach (bool enabled in new [] { true, false }) {
				foreach (bool isRelease in new [] { true, false }) {
					foreach (bool globalProperty in new [] { true, false }) {
						yield return new ((enabled, isRelease, globalProperty, AndroidRuntime.CoreCLR)) {
							TestCategories = globalProperty ? ["NightlyOnly"] : [],
						};
					}
				}
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_AndroidEnableFastDeploymentData))]
		public void AndroidEnableFastDeployment (
			bool enabled,
			bool isRelease,
			bool globalProperty,
			AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			if (!globalProperty) {
				proj.AndroidEnableFastDeployment = enabled;
			}
			using (var b = CreateApkBuilder ()) {
				var parameters = globalProperty ? new [] { $"{KnownProperties.AndroidEnableFastDeployment}={enabled}" } : null;
				Assert.IsTrue (b.Build (proj, parameters: parameters), "Build should have succeeded.");

				var apk = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
				Assert.IsTrue (File.Exists (apk));
				var helper = new ArchiveAssemblyHelper (apk);
				using var assembly = helper.ReadEntry ($"assemblies/{proj.ProjectName}.dll");
				Assert.AreEqual (!enabled, assembly != null, $"{proj.ProjectName}.dll should {(!enabled ? "" : "not ")}be embedded in {apk}.");
			}
		}

		[TestMethod]
		[TestCategory ("NightlyOnly")]
		[CombinatorialData]
		public void BuildOutsideVisualStudio ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			var lib = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				ProjectName = "Library1",
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "public class Foo { }",
					}
				},
			};
			lib.SetRuntime (runtime);

			var proj = new XamarinFormsAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "App1",
				References = { new BuildItem ("ProjectReference", "..\\Library1\\Library1.csproj") },
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => "public class Bar : Foo { }",
					}
				},
			};
			proj.SetRuntime (runtime);

			using (var libb = CreateDllBuilder (Path.Combine (path, lib.ProjectName)))
			using (var appb = CreateApkBuilder (Path.Combine (path, proj.ProjectName))) {
				libb.BuildingInsideVisualStudio =
					appb.BuildingInsideVisualStudio = false;
				appb.Target = "SignAndroidPackage";
				//Save, but don't build
				libb.Save (lib);
				Assert.IsTrue (appb.Build (proj), "build should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void RemoveOldMonoPackageManager ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			// TODO: fix the test for NativeAOT. It currently fails on the assertion that MonoPackageManager_Resources.java exists
			bool isRelease = false; //runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				b.ThrowOnBuildFailure = false;
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				var targets = new [] {
					"_CleanIntermediateIfNeeded",
					"_GeneratePackageManagerJava",
					"_CompileJava",
				};
				var intermediate = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath);
				var oldMonoPackageManager = Path.Combine (intermediate, "android", "src", "mono", "MonoPackageManager.java");
				var notifyTimeZoneChanges = Path.Combine (intermediate, "android", "src", "net", "dot", "android", "NotifyTimeZoneChanges.java");
				Directory.CreateDirectory (Path.GetDirectoryName (notifyTimeZoneChanges));
				File.WriteAllText (oldMonoPackageManager, @"package mono;
public class MonoPackageManager { }
class MonoPackageManager_Resources { }");
				File.WriteAllText (notifyTimeZoneChanges, @"package net.dot.android;
public class ApplicationRegistration { }");
				var oldMonoPackageManagerClass = Path.Combine (intermediate, "android", "bin", "classes" , "mono", "MonoPackageManager.class");
				File.WriteAllText (oldMonoPackageManagerClass, "");
				// Change $(AndroidNETSdkVersion) to trigger _CleanIntermediateIfNeeded
				Assert.IsTrue (b.Build (proj, parameters: new [] { "AndroidNETSdkVersion=99.99" }, doNotCleanupOnUpdate: true), "Build should have succeeded.");
				foreach (var target in targets) {
					Assert.IsFalse (b.Output.IsTargetSkipped (target), $"`{target}` should *not* be skipped.");
				}
				// Old files that should *not* exist
				Assert.IsFalse (File.Exists (oldMonoPackageManager));
				Assert.IsFalse (File.Exists (oldMonoPackageManagerClass));
				Assert.IsFalse (File.Exists (notifyTimeZoneChanges));
				// New files that should exist
				var monoPackageManager_Resources = Path.Combine (intermediate, "android", "src", "mono", "MonoPackageManager_Resources.java");
				var monoPackageManager_ResourcesClass = Path.Combine (intermediate, "android", "bin", "classes", "mono", "MonoPackageManager_Resources.class");
				Assert.IsTrue (File.Exists (monoPackageManager_Resources));
				Assert.IsTrue (File.Exists (monoPackageManager_ResourcesClass));
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void CompilerErrorShouldNotRunLinkAssemblies ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("SyntaxError.cs") {
				TextContent = () => "class SyntaxError {"
			});
			using (var b = CreateApkBuilder ()) {
				b.ThrowOnBuildFailure = false;
				Assert.IsFalse (b.Build (proj), "Build should have failed.");
				Assert.IsFalse (StringAssertEx.ContainsText (b.LastBuildOutput, "The \"LinkAssemblies\" task failed unexpectedly"), "The LinkAssemblies MSBuild task should not run!");
			}
		}

		/// <summary>
		/// This assembly weirdly has no [assembly: System.Runtime.Versioning.TargetFrameworkAttribute()], at all...
		/// </summary>
		[TestMethod]
		[CombinatorialData]
		public void AssemblyWithMissingTargetFramework ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			// TODO: fix the test for NativeAOT. It currently fails on the assertion that CircleImageView.java exists
			bool isRelease = false; // runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinFormsAndroidApplicationProject {
				IsRelease = isRelease,
				AndroidResources = {
					new AndroidItem.AndroidResource ("Resources\\layout\\test.axml") {
						TextContent = () =>
@"<?xml version=""1.0"" encoding=""utf-8""?>
<ScrollView
    xmlns:android=""http://schemas.android.com/apk/res/android""
    xmlns:local=""http://schemas.android.com/apk/res-auto"">
    <refractored.controls.CircleImageView local:civ_border_width=""0dp"" />
</ScrollView>"
					}
				}
			};
			proj.SetRuntime (runtime);
			proj.PackageReferences.Add (KnownPackages.CircleImageView);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "build should have succeeded.");

				// We should have a java stub
				var javaStubDir = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, "typemap", "java");
				var files = Directory.GetFiles (javaStubDir, "CircleImageView.java", SearchOption.AllDirectories);
				Assert.IsNotEmpty (files, $"{javaStubDir} should contain CircleImageView.java!");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void WorkManager ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinFormsAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("MyWorker.cs") {
				TextContent = () =>
@"using System;
using Android.Content;
using AndroidX.Work;

public class MyWorker : Worker
{
	public MyWorker (Context c, WorkerParameters p) : base (c, p) { }

	public override Result DoWork () => Result.InvokeSuccess ();
}
"
			});
			proj.PackageReferences.Add (KnownPackages.AndroidXWorkRuntime);
			proj.PackageReferences.Add (KnownPackages.AndroidXLifecycleLiveData);
			// Xamarin.Forms 5.0.0.2622 transitively pulls old Xamarin.AndroidX.Fragment (1.5.5) and
			// Xamarin.Google.Android.Material (1.4.0.2) that were compiled before the AndroidX.Collection
			// KMP split and carry dangling type references to AndroidX.Collection.SimpleArrayMap in the now
			// type-less Xamarin.AndroidX.Collection facade. NativeAOT/ILC resolves those references eagerly
			// while building vtables and fails to load the type. Reference a current Material (which depends
			// on Fragment 1.6.2.1) so both resolve to Xamarin.AndroidX.Collection.Jvm.
			proj.PackageReferences.Add (KnownPackages.XamarinGoogleAndroidMaterial);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void NuGetizer3000 ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.PackageReferences.Add (KnownPackages.NuGet_Build_Packaging);
			using (var b = CreateApkBuilder ()) {
				b.Target = "GetPackageContents";
				Assert.IsTrue (b.Build (proj), $"{b.Target} should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void NetworkSecurityConfig ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem ("Compile", "CustomApp.cs") { TextContent = () => @"
using System;
using Android.App;
using Android.Runtime;

namespace UnnamedProject
{
	[Application(Name = ""com.xamarin.android.CustomApp"", NetworkSecurityConfig = ""@xml/network_security_config"")]
	public class CustomApp : Application
	{
		public CustomApp(IntPtr handle, JniHandleOwnership ownerShip) : base(handle, ownerShip) { }
	}
}" });
			proj.AndroidResources.Add (new AndroidItem.AndroidResource (@"Resources\xml\network_security_config.xml") {
				TextContent = () =>
@"<?xml version=""1.0"" encoding=""utf-8""?>
<network-security-config>
    <domain-config>
        <domain includeSubdomains=""true"">example.com</domain>
        <trust-anchors>
            <certificates src=""@raw/my_ca""/>
        </trust-anchors>
    </domain-config>
</network-security-config>"
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource (@"Resources\raw\my_ca") {
				BinaryContent = () => Array.Empty<byte> (), // doesn't have to be real, just *exist*
			});

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

				var manifest = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, "android", "AndroidManifest.xml");
				Assert.IsTrue (File.Exists (manifest));
				var contents = File.ReadAllText (manifest);
				Assert.Contains ("android:networkSecurityConfig=\"@xml/network_security_config\"", contents);
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AbiNameInIntermediateOutputPath ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			string config = isRelease ? "Release" : "Debug";
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.PackageReferences.Add (KnownPackages.Akavache);
			proj.OutputPath = Path.Combine ("bin", "x86", config);
			proj.IntermediateOutputPath = Path.Combine ("obj", "x86", config);
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", "var task = Akavache.BlobCache.LocalMachine.GetAllKeys();");
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				Assert.IsFalse (StringAssertEx.ContainsText (b.LastBuildOutput, Path.Combine ("armeabi", "libe_sqlite3.so")), "Build should not use `armeabi`.");
			}
		}

		static IEnumerable<object[]> Get_EnvironmentVariablesData ()
		{
			var ret = new List<object[]> ();

			foreach (AndroidRuntime runtime in new[] { AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT }) {
				AddTestData ("Crc64", "", runtime, runtime == AndroidRuntime.CoreCLR, enableDiagnostics: false, androidEnableProfiler: "");
				AddTestData ("LowercaseCrc64", "", runtime, enableCrashReport: false, enableDiagnostics: false, androidEnableProfiler: "");
				AddTestData ("", "127.0.0.1:9000,suspend,connect", runtime, enableCrashReport: false, enableDiagnostics: false, androidEnableProfiler: "");
				AddTestData ("", "", runtime, enableCrashReport: false, enableDiagnostics: true, androidEnableProfiler: "");
				AddTestData ("", "", runtime, enableCrashReport: false, enableDiagnostics: false, androidEnableProfiler: "true");
				AddTestData ("", "", runtime, enableCrashReport: false, enableDiagnostics: true, androidEnableProfiler: "false");
			}

			return ret;

			void AddTestData (string packageNamingPolicy, string diagnosticConfiguration, AndroidRuntime runtime, bool enableCrashReport, bool enableDiagnostics, string androidEnableProfiler)
			{
				ret.Add (new object[] {
					packageNamingPolicy,
					diagnosticConfiguration,
					runtime,
					enableCrashReport,
					enableDiagnostics,
					androidEnableProfiler,
				});
			}
		}

		[TestMethod]
		[TestCategory ("NightlyOnly")]
		[DynamicData (nameof (Get_EnvironmentVariablesData))]
		public void EnvironmentVariables (string packageNamingPolicy, string diagnosticConfiguration, AndroidRuntime runtime, bool enableCrashReport, bool enableDiagnostics, string androidEnableProfiler)
		{
			// NativeAOT does not support debug builds, but environment file creation and contents are relevant to NativeAOT too.
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("EnableCrashReport", enableCrashReport.ToString ());
			proj.SetProperty ("EnableDiagnostics", enableDiagnostics.ToString ());
			if (!string.IsNullOrEmpty (androidEnableProfiler))
				proj.SetProperty ("AndroidEnableProfiler", androidEnableProfiler);
			if (!string.IsNullOrEmpty (packageNamingPolicy))
				proj.SetProperty ("AndroidPackageNamingPolicy", packageNamingPolicy);
			if (!string.IsNullOrEmpty (diagnosticConfiguration))
				proj.SetProperty ("DiagnosticConfiguration", diagnosticConfiguration);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "build should have succeeded.");
				var environment = b.Output.GetIntermediaryPath (Path.Combine ("__environment__.txt"));
				Assert.IsTrue (File.Exists (environment));
				var values = new List<string> ();
				if (!isRelease)
					values.Add ("DOTNET_MODIFIABLE_ASSEMBLIES=Debug");
				if (!string.IsNullOrEmpty (diagnosticConfiguration))
					values.Add ($"DOTNET_DiagnosticPorts={diagnosticConfiguration}");
				else if (androidEnableProfiler == "true" || (enableDiagnostics && androidEnableProfiler != "false"))
					values.Add ("DOTNET_DiagnosticPorts=127.0.0.1:9000,connect,nosuspend");
				if (enableCrashReport)
					values.Add ("DOTNET_EnableCrashReport=1");
				// Newer .NET SDKs also pin a build-owned Hot Reload public key.
				var publicKeyFile = b.Output.GetIntermediaryPath ("HotReload/websocket-key.public.json");
				if (File.Exists (publicKeyFile)) {
					using var document = JsonDocument.Parse (File.ReadAllText (publicKeyFile));
					var publicKey = document.RootElement.GetProperty ("publicKey").GetString ();
					Assert.IsNotEmpty (publicKey, "The generated Hot Reload public key should not be empty.");
					values.Add ($"DOTNET_WATCH_HOTRELOAD_WEBSOCKET_KEY={publicKey}");
				}
				Assert.AreEqual (string.Join (Environment.NewLine, values), File.ReadAllText (environment).Trim ());
			}
		}

		[TestMethod]
		[DataRow ("apk", AndroidRuntime.CoreCLR)]
		[DataRow ("aab", AndroidRuntime.CoreCLR)]
		[DataRow ("apk", AndroidRuntime.NativeAOT)]
		public void KotlinServiceLoader (string packageFormat, AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("AndroidPackageFormat", packageFormat);
			if (packageFormat == "aab")
				// Disable fast deployment for aabs because it is not currently compatible and so gives an XA0119 build error.
				proj.EmbedAssembliesIntoApk = true;
			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaLibrary", "kotlinx-coroutines-android-1.3.2.jar") {
				WebContent = $"{TestEnvironment.DotNetPublicMaven}/org/jetbrains/kotlinx/kotlinx-coroutines-android/1.3.2/kotlinx-coroutines-android-1.3.2.jar"
			});
			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaLibrary", "gson-2.7.jar") {
				WebContent = $"{TestEnvironment.DotNetPublicMaven}/com/google/code/gson/gson/2.7/gson-2.7.jar"
			});
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "build should have succeeded.");
				var archive = Path.Combine (Root, b.ProjectDirectory,
					proj.OutputPath, $"{proj.PackageName}.{packageFormat}");
				var prefix = packageFormat == "apk" ? "" : "base/root/";
				var expectedFiles = new [] {
					prefix + "META-INF/maven/com.google.code.gson/gson/pom.xml",
					prefix + "META-INF/services/kotlinx.coroutines.internal.MainDispatcherFactory",
					prefix + "META-INF/services/kotlinx.coroutines.CoroutineExceptionHandler",
				};
				var manifest = prefix + "META-INF/MANIFEST.MF";
				using (var zip = ZipHelper.OpenZip (archive)) {
					Assert.IsNull (zip.GetEntry (manifest), $"{manifest} should *not* exist in {archive}");
					foreach (var expected in expectedFiles) {
						Assert.IsNotNull (zip.GetEntry (expected), $"{expected} should exist in {archive}");
					}
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void XA1018 ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("AndroidManifest", "DoesNotExist");
			using (var builder = CreateApkBuilder ()) {
				builder.ThrowOnBuildFailure = false;
				Assert.IsFalse (builder.Build (proj), "Build should have failed.");
				string error = builder.LastBuildOutput
						.SkipWhile (x => !x.StartsWith ("Build FAILED.", StringComparison.Ordinal))
						.FirstOrDefault (x => x.Contains ("error XA1018:"));
				Assert.IsNotNull (error, "Build should have failed with XA1018.");
				Assert.Contains ("DoesNotExist", error, "Error should include the name of the nonexistent file");
			}
		}

		[TestMethod]
		public void AbsoluteAndroidManifestPath ()
		{
			var proj = new XamarinAndroidApplicationProject ();
			using var builder = CreateApkBuilder ();
			var manifest = Path.Combine (Root, builder.ProjectDirectory, "Properties", "AndroidManifest.xml");
			proj.SetProperty ("AndroidManifest", manifest);
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			Assert.IsTrue (builder.RunTarget (proj, "GetAndroidDependencies", doNotCleanupOnUpdate: true), "GetAndroidDependencies should have succeeded.");
		}

		[TestMethod]
		[CombinatorialData]
		public void XA4313 ([CombinatorialValues ("OpenTK-1.0", "Xamarin.Android.NUnitLite")] string reference, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				References = {
					new BuildItem.Reference (reference)
				},
			};
			proj.SetRuntime (runtime);
			using (var builder = CreateApkBuilder ()) {
				builder.ThrowOnBuildFailure = false;
				Assert.IsFalse (builder.Build (proj), $"Build should have failed.");
				string error = builder.LastBuildOutput
						.SkipWhile (x => !x.StartsWith ($"Build FAILED.", StringComparison.Ordinal))
						.FirstOrDefault (x => x.Contains ("error XA4313"));
				Assert.IsNotNull (error, $"Build should have failed with XA4313.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void OpenTKNugetWorks ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.PackageReferences.Add (KnownPackages.Xamarin_Legacy_OpenTK);
			using (var builder = CreateApkBuilder ()) {
				builder.ThrowOnBuildFailure = false;
				Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void NUnitLiteNugetWorks ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.PackageReferences.Add (KnownPackages.Xamarin_Legacy_NUnitLite);
			using (var builder = CreateApkBuilder ()) {
				builder.ThrowOnBuildFailure = false;
				Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			}
		}

		static IEnumerable<object[]> Get_XA1027XA1028Data ()
		{
			var ret = new List<object[]> ();

			foreach (AndroidRuntime runtime in new[] { AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT }) {
				AddTestData (
					linkTool: "r8",
					enableProguard: null,
					androidEnableProguard: "true",
					expectedBuildResult: true,
					expectedWarning: "0 Warning(s)",
					runtime
				);

				AddTestData (
					linkTool: "proguard",
					enableProguard: null,
					androidEnableProguard: "true",
					expectedBuildResult: false,
					expectedWarning: "0 Warning(s)",
					runtime
				);

				AddTestData (
					linkTool: null,
					enableProguard: null,
					androidEnableProguard: null,
					expectedBuildResult: true,
					expectedWarning: "0 Warning(s)",
					runtime
				);

				AddTestData (
					linkTool: null,
					enableProguard: "true",
					androidEnableProguard: null,
					expectedBuildResult: false,
					expectedWarning: "warning XA1027:",
					runtime
				);

				AddTestData (
					linkTool: null,
					enableProguard: null,
					androidEnableProguard: "true",
					expectedBuildResult: false,
					expectedWarning: "warning XA1028:",
					runtime
				);
			}

			return ret;

			void AddTestData (string linkTool, string enableProguard, string androidEnableProguard, bool expectedBuildResult, string expectedWarning, AndroidRuntime runtime)
			{
				ret.Add (new object[] {
					linkTool,
					enableProguard,
					androidEnableProguard,
					expectedBuildResult,
					expectedWarning,
					runtime
				});
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_XA1027XA1028Data))]
		public void XA1027XA1028 (string linkTool, string enableProguard, string androidEnableProguard, bool expectedBuildResult, string expectedWarning, AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				LinkTool = linkTool,
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("EnableProguard", enableProguard);
			proj.SetProperty ("AndroidEnableProguard", androidEnableProguard);
			using (var builder = CreateApkBuilder ()) {
				builder.Target = "_CheckNonIdealConfigurations";
				builder.ThrowOnBuildFailure = expectedBuildResult;
				builder.Build (proj);
				Assert.IsNotNull(
					builder.LastBuildOutput
						.SkipWhile (x => !x.StartsWith (expectedBuildResult ? "Build succeeded." : "Build FAILED.", StringComparison.Ordinal))
						.FirstOrDefault (x => x.Contains (expectedWarning)),
					$"Build output should contain '{expectedWarning}'.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void XA4310 ([CombinatorialValues ("apk", "aab")] string packageFormat, [CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			const bool isRelease = true;

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("AndroidKeyStore", "true");
			proj.SetProperty ("AndroidSigningKeyStore", "DoesNotExist");
			proj.SetProperty ("AndroidSigningStorePass", "android");
			proj.SetProperty ("AndroidSigningKeyAlias", "mykey");
			proj.SetProperty ("AndroidSigningKeyPass", "android");
			proj.SetProperty ("AndroidPackageFormat", packageFormat);
			using (var builder = CreateApkBuilder ()) {
				builder.ThrowOnBuildFailure = false;
				Assert.IsFalse (builder.Build (proj), "Build should have failed with XA4310.");

				StringAssertEx.Contains ("error XA4310", builder.LastBuildOutput, "Error should be XA4310");
				StringAssertEx.Contains ("`DoesNotExist`", builder.LastBuildOutput, "Error should include the name of the nonexistent file");

				builder.AssertHasNoWarnings ();
			}
		}

		[TestMethod]
		public void AndroidLintHasNoNewIssues ()
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetProperty ("AndroidLintEnabled", "true");
			using var b = CreateApkBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			StringAssertEx.Contains ("warning XA0108", b.LastBuildOutput, "Output should contain an XA0108 warning.");

			// The build no longer runs lint, so run the Android SDK lint tool on the generated files.
			var lint = AndroidSdkInfo.GetCommandLineToolsPaths (AndroidSdkResolver.GetAndroidSdkPath (), "")
				.Select (p => Path.Combine (p, "bin", IsWindows ? "lint.bat" : "lint"))
				.FirstOrDefault (File.Exists);
			Assert.IsNotNull (lint, "lint should be installed in the Android SDK cmdline-tools.");
			var intermediate = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath);
			// Known issues in the generated files and the test project.
			var disabled = string.Join (",", [
				"CustomX509TrustManager",
				"HardcodedDebugMode",
				"MissingApplicationIcon",
				"RedundantLabel",
				"UnusedResources",
			]);
			var args = $"--quiet --exitcode -Werror --disable {disabled} " +
				$"--resources \"{Path.Combine (intermediate, "res")}\" " +
				$"--sources \"{Path.Combine (intermediate, "android", "src")}\" " +
				$"--sources \"{Path.Combine (intermediate, "typemap", "java")}\" " +
				$"\"{Path.Combine (intermediate, "android")}\"";
			var (code, stdOutput, stdError) = RunProcessWithExitCode (lint, args, timeoutInSeconds: 600,
				environment: new Dictionary<string, string> { ["JAVA_HOME"] = AndroidSdkResolver.GetJavaSdkPath () });
			Assert.AreEqual (0, code, $"lint should not report new issues: {stdOutput}{stdError}");
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildApplicationWithJavaSourceUsingAndroidX ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				AndroidJavaSources = {
					new BuildItem (AndroidBuildActions.AndroidJavaSource, "ToolbarEx.java") {
						TextContent = () => @"package com.unnamedproject.unnamedproject;
import android.content.Context;
import androidx.appcompat.widget.Toolbar;
public class ToolbarEx {
	public static Toolbar GetToolbar (Context context) {
		return new Toolbar (context);
	}
}
",
						Encoding = Encoding.ASCII
					},
				}
			};
			proj.SetRuntime (runtime);
			proj.PackageReferences.Add (KnownPackages.AndroidXAppCompat);
			using (var b = CreateApkBuilder ()) {
				b.ThrowOnBuildFailure = false;
				Assert.IsTrue (b.Build (proj), "Build should have succeeded");

				Assert.IsTrue (b.Clean (proj), "Clean should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildApplicationCheckThatAddStaticResourcesTargetDoesNotRerun ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				b.ThrowOnBuildFailure = false;
				Assert.IsTrue (b.Build (proj), "Build should not have failed");
				Assert.IsFalse (
					b.Output.IsTargetSkipped ("_AddStaticResources"),
					"The _AddStaticResources should have been run");
				Assert.IsTrue (b.Build (proj), "Build should not have failed");
				Assert.IsTrue (
					b.Output.IsTargetSkipped ("_AddStaticResources"),
					"The _AddStaticResources should NOT have been run");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void CheckJavaError ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.AndroidJavaSources.Add (new BuildItem (AndroidBuildActions.AndroidJavaSource, "TestMe.java") {
				TextContent = () => "public classo TestMe { }",
				Encoding = Encoding.ASCII
			});
			proj.AndroidJavaSources.Add (new BuildItem (AndroidBuildActions.AndroidJavaSource, "TestMe2.java") {
				TextContent = () => "public class TestMe2 {" +
					"public vod Test ()" +
					"}",
				Encoding = Encoding.ASCII
			});
			using (var b = CreateApkBuilder ()) {
				b.ThrowOnBuildFailure = false;
				Assert.IsFalse (b.Build (proj), "Build should have failed.");
				var ext = b.IsUnix ? "" : ".exe";
				var text = $"TestMe.java(1,8): javac{ext} error JAVAC0000:  error: class, interface, or enum expected";
				Assert.IsTrue (StringAssertEx.ContainsText (b.LastBuildOutput, text), "TestMe.java(1,8) expected");
				var expectedErrors = new [] {
					$"TestMe2.java(1,41): javac{ext} error JAVAC0000:  error: ';' expected",
					$"TestMe2.java(1,41): javac{ext} error JAVAC0000:  error: '{{' or ';' expected",
				};
				Assert.IsTrue (expectedErrors.Any (error => StringAssertEx.ContainsText (b.LastBuildOutput, error)), "TestMe2.java(1,41) expected");
				Assert.IsTrue (b.Clean (proj), "Clean should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		/// <summary>
		/// Based on issue raised in
		/// https://bugzilla.xamarin.com/show_bug.cgi?id=28721
		/// </summary>
		public void DuplicateValuesInResourceCaseMap ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\layout\\test.axml") {
				TextContent = () => {
					return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<LinearLayout xmlns:android=\"http://schemas.android.com/apk/res/android\"\n    android:orientation=\"vertical\"\n    android:layout_width=\"fill_parent\"\n    android:layout_height=\"fill_parent\"\n    />";
				}
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\layout\\test.axml") {
				MetadataValues = "Link=Resources\\layout-xhdpi\\test.axml"
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\layout\\test.axml") {
				MetadataValues = "Link=Resources\\layout-xhdpi\\Test.axml"
			});
			using (var b = CreateApkBuilder ()) {
				b.ThrowOnBuildFailure = false;
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				Assert.IsTrue (b.Clean (proj), "Clean should have succeeded.");
			}
		}

		[TestMethod]
		[DataRow (true, AndroidRuntime.CoreCLR)]
		[DataRow (false, AndroidRuntime.CoreCLR)]
		[DataRow (true, AndroidRuntime.NativeAOT)]
		public void SimilarAndroidXAssemblyNames (bool publishTrimmed, AndroidRuntime runtime)
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.CustomView", Version = "1.1.0.17" },
					new Package { Id = "Xamarin.AndroidX.CustomView.PoolingContainer", Version = "1.0.0.4" },
				}
			};
			proj.SetRuntime (runtime);
			proj.SetProperty (KnownProperties.PublishTrimmed, publishTrimmed.ToString());
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", "AndroidX.CustomView.PoolingContainer.PoolingContainer.IsPoolingContainer (null);");
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
		}

		[TestMethod]
		public void FixAbstractMethodsOnReadyToRunAssembly ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.CustomView", Version = "1.1.0.17" },
					new Package { Id = "Xamarin.AndroidX.CustomView.PoolingContainer", Version = "1.0.0.4" },
				}
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty (KnownProperties.PublishTrimmed, false.ToString ());
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", "AndroidX.CustomView.PoolingContainer.PoolingContainer.IsPoolingContainer (null);");
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			StringAssertEx.Contains ("warning XA0119: ReadyToRun has been disabled because trimming is disabled.", builder.LastBuildOutput);
		}

		[TestMethod]
		[CombinatorialData]
		public void IncrementalBuildDifferentDevice ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				UseSdkDefaultRuntimeIdentifiers = true,
				Imports = {
					new Import (() => "MockPrimaryCpuAbi.targets") {
						TextContent = () =>
"""
<Project>
	<!-- This target "mocks" what _GetPrimaryCpuAbi does -->
	<Target Name="_MockPrimaryCpuAbi" BeforeTargets="_CreatePropertiesCache">
		<PropertyGroup>
			<RuntimeIdentifier>$(_SingleRID)</RuntimeIdentifier>
			<RuntimeIdentifiers></RuntimeIdentifiers>
			<AndroidSupportedAbis>$(_SingleABI)</AndroidSupportedAbis>
		</PropertyGroup>
	</Target>
</Project>
"""
					},
				},
			};
			proj.SetRuntime (runtime);
			using var builder = CreateApkBuilder ();
			builder.Target = "Build";
			builder.BuildingInsideVisualStudio = false;
			Assert.IsTrue (builder.Build (proj, parameters: [ "_SingleRID=android-arm64", "_SingleABI=arm64-v8a" ]),
				"first build should have succeeded.");
			Assert.IsTrue (builder.Build (proj, parameters: [ "_SingleRID=android-x64", "_SingleABI=x86_64" ], doNotCleanupOnUpdate: true),
				"second build should have succeeded.");
		}

		[TestMethod]
		[CombinatorialData]
		public void SystemIOHashing ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				PackageReferences = {
					new Package { Id = "System.IO.Hashing", Version = "11.0.0-rc.1.26413.103" }
				},
			};
			proj.SetRuntime (runtime);
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"base.OnCreate (bundle);",
				"""
				base.OnCreate (bundle);
				
				// Crc32ParameterSet was added in System.IO.Hashing 11.0.
				var crc32 = new System.IO.Hashing.Crc32 (System.IO.Hashing.Crc32ParameterSet.Crc32C);
				var data = System.Text.Encoding.UTF8.GetBytes ("Hello World");
				crc32.Append (data);
				var hash = crc32.GetCurrentHash ();
				Console.WriteLine ($"CRC32 Hash: {BitConverter.ToString (hash)}");
				"""
			);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "build should have succeeded.");
		}

		[TestMethod]
		public void CustomView_NoPackage ()
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.Sources.Add (new BuildItem ("Compile", "CustomView.cs") { TextContent = () => @"
using Android.Content;
using Android.Runtime;
using Android.Views;

namespace UnnamedProject
{
	// Register attribute without package prefix should cause XA4238
	[Register(""CustomView"")]
	public class CustomView : View
	{
		public CustomView (Context context) : base (context) { }
	}
}" });
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
		}

		[TestMethod]
		public void TrimmerRootAssemblyWithoutRootMode ()
		{
			// Verifies that user-defined TrimmerRootAssembly items without RootMode metadata
			// don't cause MSB4096 error in _FixRootAssembly target
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};

			// Add TrimmerRootAssembly items without RootMode metadata
			proj.OtherBuildItems.Add (new BuildItem ("TrimmerRootAssembly", "Mono.Android"));
			proj.OtherBuildItems.Add (new BuildItem ("TrimmerRootAssembly", "System.Runtime"));

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
		}
	}
}
