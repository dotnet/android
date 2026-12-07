using Mono.Cecil;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Xamarin.ProjectTools;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using System.IO.Compression;
using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[CombinatorialData]
		public void DotNetBuildBinding ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidLibraryProject () {
				IsRelease = isRelease,
				EnableDefaultItems = true,
			};
			proj.SetRuntime (runtime);

			// Both transform files should be applied
			proj.Sources.Add (new AndroidItem.TransformFile ("Transforms.xml") {
				TextContent = () =>
@"<metadata>
  <attr path=""/api/package[@name='com.xamarin.android.test.msbuildtest']"" name=""managedName"">FooBar</attr>
</metadata>",
			});
			proj.Sources.Add (new AndroidItem.TransformFile ("Transforms\\Metadata.xml") {
				TextContent = () =>
@"<metadata>
  <attr path=""/api/package[@managedName='FooBar']"" name=""managedName"">MSBuildTest</attr>
</metadata>",
			});
			proj.Sources.Add (new AndroidItem.AndroidLibrary ("javaclasses.jar") {
				BinaryContent = () => ResourceData.JavaSourceJarTestJar,
			});
			proj.OtherBuildItems.Add (new BuildItem ("JavaSourceJar", "javaclasses-sources.jar") {
				BinaryContent = () => ResourceData.JavaSourceJarTestSourcesJar,
			});
			proj.AndroidJavaSources.Add (new AndroidItem.AndroidJavaSource ("JavaSourceTestExtension.java") {
				Encoding = Encoding.ASCII,
				TextContent = () => ResourceData.JavaSourceTestExtension,
				Metadata = { { "Bind", "True"} },
			});
			var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "`dotnet build` should succeed");

			var assemblyPath = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, "UnnamedProject.dll");
			Assert.IsTrue (File.Exists (assemblyPath));
			using (var assembly = AssemblyDefinition.ReadAssembly (assemblyPath)) {
				var typeName = "MSBuildTest.JavaSourceJarTest";
				var type = assembly.MainModule.GetType (typeName);
				Assert.IsNotNull (type, $"{assemblyPath} should contain {typeName}");
				typeName = "MSBuildTest.JavaSourceTestExtension";
				type = assembly.MainModule.GetType (typeName);
				Assert.IsNotNull (type, $"{assemblyPath} should contain {typeName}");
			}
		}

		[TestMethod]
		public void UnmanagedCallersOnlyCallbacksUseDefaultTypeMap ()
		{
			var proj = new XamarinAndroidBindingProject {
				Jars = {
					new AndroidItem.AndroidLibrary ("javaclasses.jar") {
						BinaryContent = () => ResourceData.JavaSourceJarTestJar,
					},
				},
			};
			proj.SetProperty ("_AndroidEnableUnmanagedCallersOnlyCallbacks", "true");

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "The experimental callback format should work with the default trimmable typemap.");
		}

		[TestMethod]
		public void UnmanagedCallersOnlyCallbacksInvalidateGeneratedBindings ()
		{
			var proj = new XamarinAndroidBindingProject {
				Jars = {
					new AndroidItem.AndroidLibrary ("javaclasses.jar") {
						BinaryContent = () => ResourceData.JavaSourceJarTestJar,
					},
				},
			};

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj, parameters: ["_AndroidEnableUnmanagedCallersOnlyCallbacks=false"]),
				"Initial binding build should succeed.");
			Assert.IsTrue (builder.Build (proj,
				parameters: ["_AndroidEnableUnmanagedCallersOnlyCallbacks=false"],
				doNotCleanupOnUpdate: true,
				saveProject: false),
				"An unchanged callback format should preserve incremental generation.");
			builder.Output.AssertTargetIsSkipped ("GenerateBindings");
			Assert.IsTrue (builder.Build (proj,
				parameters: ["_AndroidEnableUnmanagedCallersOnlyCallbacks=true"],
				doNotCleanupOnUpdate: true,
				saveProject: false),
				"Changing the callback format should regenerate the binding.");
			builder.Output.AssertTargetIsNotSkipped ("GenerateBindings");
			Assert.IsTrue (builder.Build (proj,
				parameters: ["_AndroidEnableUnmanagedCallersOnlyCallbacks=true"],
				doNotCleanupOnUpdate: true,
				saveProject: false),
				"An unchanged enabled callback format should preserve incremental generation.");
			builder.Output.AssertTargetIsSkipped ("GenerateBindings");
			Assert.IsTrue (builder.Build (proj,
				parameters: ["_AndroidEnableUnmanagedCallersOnlyCallbacks=false"],
				doNotCleanupOnUpdate: true,
				saveProject: false),
				"Switching back to the legacy callback format should regenerate the binding.");
			builder.Output.AssertTargetIsNotSkipped ("GenerateBindings");
		}

		static IEnumerable<object[]> Get_ClassParseOptions ()
		{
			var ret = new List<object[]> ();

			foreach (AndroidRuntime runtime in new[] { AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT }) {
				AddTestData ("class-parse", runtime);
			}

			return ret;

			void AddTestData (string classParser, AndroidRuntime runtime)
			{
				ret.Add (new object[] {
					classParser,
					runtime,
				});
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_ClassParseOptions))]
		public void BindingLibraryIncremental (string classParser, AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var targets = new List<string> {
				"_ExportJarToXml",
				"GenerateBindings",
				"_ResolveLibraryProjectImports",
				"CoreCompile",
				"_CreateAar",
				"_ClearGeneratedManagedBindings",
			};

			var proj = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Jars.Add (new AndroidItem.AndroidLibrary ("Jars\\svg-android.jar") {
				WebContent = "https://storage.googleapis.com/google-code-archive-downloads/v2/code.google.com/svg-android/svg-android.jar"
			});
			proj.AndroidClassParser = classParser;
			using (var b = CreateDllBuilder ()) {
				b.Verbosity = LoggerVerbosity.Detailed;
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

				var assemblyPath = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.ProjectName}.dll");
				using (var assembly = AssemblyDefinition.ReadAssembly (assemblyPath)) {
					var typeName = "Com.Larvalabs.Svgandroid.SVG";
					var type = assembly.MainModule.GetType (typeName);
					Assert.IsNotNull (type, $"{assemblyPath} should contain {typeName}");
				}

				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "second build should succeed");
				foreach (var target in targets) {
					Assert.IsTrue (b.Output.IsTargetSkipped (target, defaultIfNotUsed: true), $"`{target}` should be skipped on second build!");
				}

				Assert.IsTrue (b.DesignTimeBuild (proj, target: "UpdateGeneratedFiles"), "DTB should have succeeded.");
				var cs_file = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, "generated", "src", "Com.Larvalabs.Svgandroid.SVGParser.cs");
				Assert.IsTrue (File.Exists (cs_file));
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "third build should succeed");
				foreach (var target in targets) {
					Assert.IsTrue (b.Output.IsTargetSkipped (target, defaultIfNotUsed: true), $"`{target}` should be skipped on second build!");
				}
				// Fast Update Check Build
				Assert.IsTrue (b.DesignTimeBuild (proj, target: "PrepareResources;_GenerateCompileInputs"), "DTB should have succeeded.");
				cs_file = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, "generated", "src", "Com.Larvalabs.Svgandroid.SVGParser.cs");
				Assert.IsTrue (File.Exists (cs_file));
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "forth build should succeed");
				foreach (var target in targets) {
					Assert.IsTrue (b.Output.IsTargetSkipped (target, defaultIfNotUsed: true), $"`{target}` should be skipped on second build!");
				}

			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_ClassParseOptions))]
		public void CleanBasicBindingLibrary (string classParser, AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Jars.Add (new AndroidItem.EmbeddedJar ("Jars\\svg-android.jar") {
				WebContent = "https://storage.googleapis.com/google-code-archive-downloads/v2/code.google.com/svg-android/svg-android.jar"
			});
			proj.AndroidClassParser = classParser;
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				b.BuildLogFile = "clean.log";
				Assert.IsTrue (b.Clean (proj), "Clean should have succeeded");
				var ignoreFiles = new string [] {
					"TemporaryGeneratedFile",
					"FileListAbsolute.txt",
					"assets.cache",
					"Resource.designer.cs",
					"_TelemetryProps",
				};
				var files = Directory.GetFiles (Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath), "*", SearchOption.AllDirectories)
					.Where (x => !ignoreFiles.Any (i => Path.GetFileName (x).Contains (i)));
				Assert.IsEmpty (files, $"{proj.IntermediateOutputPath} should have no files.");
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_ClassParseOptions))]
		public void BuildAarBindingLibraryStandalone (string classParser, AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
				OtherBuildItems = {
					new AndroidItem.AndroidAsset ("Assets\\asset1.txt") {
						TextContent = () => "Asset1",
						Encoding = Encoding.ASCII,
					},
				}
			};
			proj.SetRuntime (runtime);
			proj.Jars.Add (new AndroidItem.AndroidLibrary ("Jars\\material-menu-1.1.0.aar") {
				WebContent = $"{TestEnvironment.DotNetPublicMaven}/com/balysv/material-menu/1.1.0/material-menu-1.1.0.aar"
			});
			proj.AndroidClassParser = classParser;
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				Assert.IsTrue (File.Exists (Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, "material-menu-1.1.0.aar")));
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_ClassParseOptions))]
		public void BuildAarBindigLibraryWithNuGetPackageOfJar (string classParser, AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Jars.Add (new AndroidItem.LibraryProjectZip ("Jars\\android-crop-1.0.1.aar") {
				WebContent = $"{TestEnvironment.DotNetPublicMaven}/com/soundcloud/android/android-crop/1.0.1/android-crop-1.0.1.aar"
			});
			proj.MetadataXml = @"
				<metadata>
					<attr path=""/api/package[@name='com.soundcloud.android.crop']"" name='managedName'>AndroidCropBinding</attr>
					<attr path=""/api/package[@name='com.soundcloud.android.crop']/class[@name='MonitoredActivity']"" name='visibility'>public</attr>
					<attr path=""/api/package[@name='com.soundcloud.android.crop']/class[@name='ImageViewTouchBase']"" name='visibility'>public</attr>
					<attr path=""/api/package[@name='com.soundcloud.android.crop']/class[@name='RotateBitmap']"" name='visibility'>public</attr>
				</metadata>";
			proj.AndroidClassParser = classParser;
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_ClassParseOptions))]
		[DoNotParallelize]
		public void BuildLibraryZipBindingLibraryWithAarOfJar (string classParser, AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.AndroidClassParser = classParser;
			proj.Jars.Add (new AndroidItem.LibraryProjectZip ("Jars\\aFileChooserBinaries.zip") {
				TestResourceFileName = "aFileChooserBinaries.zip"
			});
			proj.MetadataXml = @"
				<metadata>
					<attr path=""/api/package[@name='com.ipaulpro.afilechooser']/class[@name='FileListAdapter']/method[@name='getItem' and count(parameter)=1 and parameter[1][@type='int']]"" name=""managedReturn"">Java.Lang.Object</attr>
					<attr path=""/api/package[@name='com.ipaulpro.afilechooser']/class[@name='FileLoader']/method[@name='loadInBackground' and count(parameter)=0]"" name=""managedName"">LoadInBackgroundImpl</attr>
				</metadata>";
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		[TestCategory ("Minor")]
		public void BindByteArrayInMethodParameter ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
				AndroidClassParser = "class-parse",
			};
			proj.SetRuntime (runtime);
			proj.Jars.Add (new AndroidItem.EmbeddedJar ("Jars\\svg-android.jar") {
				TestResourceFileName = "javaBindingIssue.jar"
			});
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void MergeAndroidManifest ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var path = Path.Combine ("temp", TestName);
			var binding = new XamarinAndroidBindingProject {
				ProjectName = "AdalBinding",
				IsRelease = isRelease,
			};
			binding.SetRuntime (runtime);
			binding.AndroidClassParser = "class-parse";
			binding.Jars.Add (new AndroidItem.LibraryProjectZip ("Jars\\adal-1.0.7.aar") {
				TestResourceFileName = "adal-1.0.7.aar"
			});
			binding.MetadataXml = @"
<metadata>
	<remove-node path=""/api/package/class[@visibility='']"" />
</metadata>";
			using (var bindingBuilder = CreateDllBuilder (Path.Combine (path, binding.ProjectName))) {
				bindingBuilder.Build (binding);
				var proj = new XamarinAndroidApplicationProject {
					ProjectName = "App",
					IsRelease = true,
				};
				proj.OtherBuildItems.Add (new BuildItem ("ProjectReference", $"..\\{binding.ProjectName}\\{binding.ProjectName}.csproj"));
				using (var b = CreateApkBuilder (Path.Combine (path, "App"))) {
					Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
					var manifest = File.ReadAllText (Path.Combine (Root, b.ProjectDirectory, "obj", "Release", "android", "AndroidManifest.xml"));
					Assert.IsTrue (manifest.Contains ("com.microsoft.aad.adal.AuthenticationActivity"), "manifest merge failure");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AnnotationSupport ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			// https://trello.com/c/a36dDVS6/37-support-for-annotations-zip
			var binding = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
			};
			binding.AndroidClassParser = "class-parse";
			binding.Jars.Add (new AndroidItem.LibraryProjectZip ("Jars\\mylibrary.aar") {
				TestResourceFileName = "mylibrary-debug.aar"
			});
			using (var bindingBuilder = CreateDllBuilder ()) {
				Assert.IsTrue (bindingBuilder.Build (binding), "binding build failed");
				var cs_file = Path.Combine (Root, bindingBuilder.ProjectDirectory, "obj", "Release", "generated", "src", "Com.Example.Atsushi.Mylibrary.AnnotSample.cs");
				Assert.IsTrue (File.Exists (cs_file));
				Assert.Contains ("IntDef", File.ReadAllText (cs_file));
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BindingCustomJavaApplicationClass ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var binding = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
				ProjectName = "Binding",
			};
			binding.SetRuntime (runtime);
			binding.AndroidClassParser = "class-parse";

			string path = Path.Combine ("temp", TestName);
			using (var bindingBuilder = CreateDllBuilder (Path.Combine (path, "MultiDexBinding"))) {
				string multidexJar = Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "android-support-multidex.jar");
				binding.Jars.Add (new AndroidItem.EmbeddedJar (() => multidexJar));
				bindingBuilder.Build (binding);
				var proj = new XamarinAndroidApplicationProject {
					IsRelease = isRelease,
				};
				proj.SetRuntime (runtime);
				proj.OtherBuildItems.Add (new BuildItem ("ProjectReference", $"..\\MultiDexBinding\\{binding.ProjectName}.csproj"));
				using (var b = CreateApkBuilder (Path.Combine (path, "App"))) {
					Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BindngFilterUnsupportedNativeAbiLibraries ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var binding = new XamarinAndroidBindingProject () {
				ProjectName = "Binding",
				IsRelease = isRelease,
			};
			binding.SetRuntime (runtime);
			binding.AndroidClassParser = "class-parse";
			binding.Jars.Add (new AndroidItem.LibraryProjectZip ("Jars\\mylibrary.aar") {
				TestResourceFileName = "card.io-5.3.0.aar"
			});
			var path = Path.Combine ("temp", TestName);
			using (var bindingBuilder = CreateDllBuilder (Path.Combine (path, binding.ProjectName))) {
				Assert.IsTrue (bindingBuilder.Build (binding), "binding build should have succeeded");
				var proj = new XamarinAndroidApplicationProject {
					IsRelease = isRelease,
					ProjectName = "App"
				};
				proj.SetRuntime (runtime);
				proj.OtherBuildItems.Add (new BuildItem ("ProjectReference", $"..\\{binding.ProjectName}\\{binding.ProjectName}.csproj"));
				using (var b = CreateApkBuilder (Path.Combine (path, proj.ProjectName))) {
					Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BindingCheckHiddenFiles ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var binding = new XamarinAndroidBindingProject {
				ProjectName = "Binding",
				IsRelease = isRelease,
			};
			binding.SetRuntime (runtime);
			binding.AndroidClassParser = "class-parse";
			binding.Jars.Add (new AndroidItem.LibraryProjectZip ("Jars\\mylibrary.aar") {
				TestResourceFileName = "mylibrary.aar"
			});
			binding.Jars.Add (new AndroidItem.EmbeddedJar ("Jars\\svg-android.jar") {
				TestResourceFileName = "javaBindingIssue.jar"
			});
			var path = Path.Combine ("temp", TestName);
			using (var bindingBuilder = CreateDllBuilder (Path.Combine (path, binding.ProjectName))) {
				Assert.IsTrue (bindingBuilder.Build (binding), "binding build should have succeeded");
				var proj = new XamarinAndroidApplicationProject {
					IsRelease = isRelease,
					ProjectName = "App",
				};
				proj.SetRuntime (runtime);
				proj.OtherBuildItems.Add (new BuildItem ("ProjectReference", $"..\\{binding.ProjectName}\\{binding.ProjectName}.csproj"));
				proj.AndroidManifest = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<manifest xmlns:android=""http://schemas.android.com/apk/res/android"" xmlns:tools=""http://schemas.android.com/tools"" android:versionCode=""1"" android:versionName=""1.0"" package=""{proj.PackageName}"">
	<uses-sdk />
	<application android:label=""{proj.ProjectName}"" tools:replace=""android:label"">
	</application>
</manifest>";
				using (var b = CreateApkBuilder (Path.Combine (path, proj.ProjectName))) {
					Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
					var assemblyMap = b.Output.GetIntermediaryPath (Path.Combine ("lp", "map.cache"));
					Assert.IsTrue (File.Exists (assemblyMap));
					var libraryProjects = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, "lp");
					var assemblyIdentityMap = b.Output.GetAssemblyMapCache ();
					var assemblyIdentityName = "mylibrary.aar";
					var assemblyIdentity = assemblyIdentityMap.IndexOf (assemblyIdentityName).ToString ();
					var dsStorePath = Path.Combine (libraryProjects, assemblyIdentity, "jl");
					Assert.IsTrue (Directory.Exists (dsStorePath));
					Assert.IsFalse (File.Exists (Path.Combine (dsStorePath, ".DS_Store")));
					Assert.IsFalse (Directory.Exists (Path.Combine (dsStorePath, "_MACOSX")));
					var svgJarDir = Path.Combine (libraryProjects, assemblyIdentityMap.IndexOf ($"{binding.ProjectName}.aar").ToString (), "jl", "libs");
					Assert.IsTrue (Directory.Exists (svgJarDir));
					var jarFiles = Directory.GetFiles (svgJarDir, "*.jar");
					Assert.AreEqual (1, jarFiles.Length, $"Expected 1 .jar file in {svgJarDir}");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BindingEmbeddedJar ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var binding = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
				Jars = {
					new AndroidItem.EmbeddedJar ("Jars\\svg-android.jar") {
						TestResourceFileName = "javaBindingIssue.jar"
					}
				},
			};
			binding.SetRuntime (runtime);
			binding.AndroidClassParser = "class-parse";

			string path = Path.Combine ("temp", TestName);
			using (var bindingBuilder = CreateDllBuilder (Path.Combine (path, "Binding"))) {
				Assert.IsTrue (bindingBuilder.Build (binding), "binding build should have succeeded");
				var proj = new XamarinAndroidApplicationProject () {
					IsRelease = isRelease,
					ProjectName = "App1",
					OtherBuildItems = {
						new BuildItem ("ProjectReference", "..\\Binding\\UnnamedProject.csproj")
					},
					Sources = {
						new BuildItem.Source ("MyClass.cs") { TextContent = ()=> @"
using System;
using Foo.Bar;

namespace Foo {
	public class MyClass : Java.Lang.Object, IUpdateListener {

		public MyClass ()
		{
			var sub = new Subscriber ();
		}

		public void OnUpdate (Java.Lang.Object p0)
		{
		}
	}
}
						"}
					}
				};
				proj.SetRuntime (runtime);
				using (var b = CreateApkBuilder (Path.Combine (path, "App"))) {
					Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AndroidLibraryPackMetadataIsPreservedInNuGet ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var binding = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
			};
			binding.SetRuntime (runtime);
			// Add a jar with Pack='false' - should not be included in AAR
			binding.OtherBuildItems.Add (new AndroidItem.AndroidLibrary ("Jars\\test-pack-false.jar") {
				BinaryContent = () => ResourceData.JavaSourceJarTestJar,
				MetadataValues = "Pack=false;Bind=false",
			});
			// Add a jar with Pack='true' (default) - should be included in AAR
			binding.OtherBuildItems.Add (new AndroidItem.AndroidLibrary ("Jars\\test-pack-true.jar") {
				BinaryContent = () => ResourceData.JavaSourceJarTestJar,
				MetadataValues = "Bind=false",
			});

			using (var bindingBuilder = CreateDllBuilder ()) {
				bindingBuilder.Target = "Pack";
				Assert.IsTrue (bindingBuilder.Build (binding), "`Pack` should succeed");

				var nupkgPath = Path.Combine (Root, bindingBuilder.ProjectDirectory, binding.OutputPath, "UnnamedProject.1.0.0.nupkg");
				Assert.IsTrue (File.Exists (nupkgPath));
				using (var nupkg = ZipFile.OpenRead (nupkgPath)) {
					var aarEntry = nupkg.Entries.Single (entry => entry.FullName.EndsWith ("/UnnamedProject.aar", StringComparison.Ordinal));
					using var aarStream = new MemoryStream ();
					using (var source = aarEntry.Open ())
						source.CopyTo (aarStream);
					aarStream.Position = 0;
					using var aar = new ZipArchive (aarStream, ZipArchiveMode.Read, leaveOpen: true);
					Assert.AreEqual (1, aar.Entries.Count (entry => entry.FullName.StartsWith ("libs/", StringComparison.Ordinal) && entry.FullName.EndsWith (".jar", StringComparison.Ordinal)),
						"The generated AAR should contain only the Bind='false', Pack='true' JAR.");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BindFalseAndroidLibraryResolvesGeneratorTypes (
			[CombinatorialValues (".jar", ".aar")] string extension,
			[CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var dependency = extension == ".aar" ? CreateAar (ResourceData.JavaSourceJarTestJar) : ResourceData.JavaSourceJarTestJar;
			var binding = new XamarinAndroidBindingProject {
				IsRelease = isRelease,
				AndroidClassParser = "class-parse",
				Sources = {
					new BuildItem.Source ("JavaSourceJarTest.cs") {
						TextContent = () => @"
namespace Com.Xamarin.Android.Test.Msbuildtest {
	[global::Android.Runtime.Register (""com/xamarin/android/test/msbuildtest/JavaSourceJarTest"", DoNotGenerateAcw = true)]
	public class JavaSourceJarTest : global::Java.Lang.Object {
	}
}
",
					},
				},
				AndroidJavaSources = {
					new AndroidItem.AndroidJavaSource ("UsesDependency.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => @"
package com.example;

import com.xamarin.android.test.msbuildtest.JavaSourceJarTest;

public class UsesDependency {
	public JavaSourceJarTest echo (JavaSourceJarTest value) {
		return value;
	}
}
",
						Metadata = { { "Bind", "true" } },
					},
				},
			};
			binding.SetRuntime (runtime);
			binding.OtherBuildItems.Add (new AndroidItem.AndroidLibrary ($"dependency{extension}") {
				BinaryContent = () => dependency,
				MetadataValues = "Bind=false",
			});
			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (binding), "Binding build should have succeeded.");
			var apiXml = builder.Output.GetIntermediaryPath ("api.xml");
			Assert.IsTrue (File.Exists (apiXml));
			var referenceApiXml = $"{apiXml}.reference.class-parse";
			Assert.IsTrue (File.Exists (referenceApiXml));
			File.Delete (referenceApiXml);
			Assert.IsTrue (builder.Build (binding, doNotCleanupOnUpdate: true, saveProject: false), "Missing reference API recovery build should have succeeded.");
			Assert.IsTrue (File.Exists (referenceApiXml));
			Assert.Contains ("com.xamarin.android.test.msbuildtest.JavaSourceJarTest", File.ReadAllText (apiXml),
				"Bind='false' dependency types should be available while resolving the generated API.");
			var generatedSourceDirectory = Path.Combine (Root, builder.ProjectDirectory, binding.IntermediateOutputPath, "generated", "src");
			var generatedSources = Directory.EnumerateFiles (generatedSourceDirectory, "*.cs", SearchOption.AllDirectories).ToArray ();
			Assert.IsTrue (generatedSources.Any (source => File.ReadAllText (source).Contains (" Echo (", StringComparison.Ordinal)),
				"Members that use Bind='false' dependency types should generate managed bindings.");
			Assert.IsFalse (generatedSources.Any (source => Path.GetFileName (source).Contains ("JavaSourceJarTest", StringComparison.Ordinal)),
				"Bind='false' dependency types should not generate managed bindings.");
		}

		static byte [] CreateAar (byte [] classesJar)
		{
			using var stream = new MemoryStream ();
			using (var aar = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				using var entryStream = aar.CreateEntry ("classes.jar").Open ();
				entryStream.Write (classesJar, 0, classesJar.Length);
			}
			return stream.ToArray ();
		}

		[TestMethod]
		[CombinatorialData]
		public void RemoveEventHandlerResolution ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var binding = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
				Jars = {
					new AndroidItem.LibraryProjectZip ("Jars\\ActionBarSherlock-4.3.1.zip") {
						WebContent = "https://raw.githubusercontent.com/dotnet/android-samples/1d6b56f205205f587f4fb496a7c7e6633048507e/ActionBarSherlock/ActionBarSherlock/Jars/ActionBarSherlock-4.3.1.zip"
					}
				},
				AndroidClassParser = "class-parse",
				MetadataXml = @"<metadata>
	<remove-node path=""/api/package[starts-with(@name, 'com.actionbarsherlock.internal')]"" />
	<attr path=""/api/package[@name='com.actionbarsherlock']"" name=""managedName"">Xamarin.ActionbarSherlockBinding</attr>
	<attr path=""/api/package[@name='com.actionbarsherlock.widget']"" name=""managedName"">Xamarin.ActionbarSherlockBinding.Widget</attr>
	<attr path=""/api/package[@name='com.actionbarsherlock.app']"" name=""managedName"">Xamarin.ActionbarSherlockBinding.App</attr>
	<attr path=""/api/package[@name='com.actionbarsherlock.view']"" name=""managedName"">Xamarin.ActionbarSherlockBinding.Views</attr>
</metadata>",
			};
			binding.SetRuntime (runtime);
			using (var bindingBuilder = CreateDllBuilder (Path.Combine ("temp", TestName, "Binding"))) {
				Assert.IsTrue (bindingBuilder.Build (binding), "binding build should have succeeded");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void JavaSourceJar ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var binding = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
				AndroidClassParser = "class-parse",
			};
			binding.SetRuntime (runtime);
			binding.SetProperty ("DocumentationFile", "UnnamedProject.xml");
			binding.SetProperty ("AndroidJavadocVerbosity", "full");
			using (var bindingBuilder = CreateDllBuilder ()) {
				binding.Jars.Add (new AndroidItem.EmbeddedJar ("javasourcejartest.jar") {
					BinaryContent = () => ResourceData.JavaSourceJarTestJar,
				});
				binding.OtherBuildItems.Add (new BuildItem ("None", "javadoc-copyright.xml") {
					BinaryContent = () => ResourceData.JavadocCopyright,
				});
				binding.OtherBuildItems.Add (new BuildItem ("JavaSourceJar", "javasourcejartest-sources.jar") {
					BinaryContent = () => ResourceData.JavaSourceJarTestSourcesJar,
					MetadataValues = "CopyrightFile=$(MSBuildThisFileDirectory)javadoc-copyright.xml;" +
						"UrlPrefix=https://developer.android.com/reference;" +
						"UrlStyle=developer.android.com/reference@2020-Nov;" +
						"DocRootUrl=https://developer.android.com",
				});
				Assert.IsTrue (bindingBuilder.Build (binding), "binding build should have succeeded");

				var path    = Path.Combine (Root, bindingBuilder.ProjectDirectory, binding.OutputPath, "UnnamedProject.xml");
				var xml     = File.ReadAllText (path);
				Assert.IsTrue (xml.Contains ("<param name=\"name\">name to display.</param>"), "param `name` documentation not imported!");
				Assert.IsTrue (xml.Contains ("Includes a https://developer.android.com/test.html element."), "{@docRoot} value was not replaced!");
				Assert.IsTrue (xml.Contains ("<a href=\"https://developer.android.com/reference/com/xamarin/android/test/msbuildtest/JavaSourceJarTest#greet(java.lang.String,%20java.util.Date)\" title=\"Reference documentation\">"), "Java documentation URL was not imported!");
				Assert.IsTrue (xml.Contains ("Java source documentation test notice."), "Copyright file was not imported!");
			}
		}

		[TestMethod]
		public void DocumentationFileGeneratedByDefault ()
		{
			var binding = new XamarinAndroidBindingProject ();
			using var builder = CreateDllBuilder ();

			Assert.IsTrue (builder.Build (binding), "binding build should have succeeded");

			var documentationPath = Path.Combine (Root, builder.ProjectDirectory, binding.OutputPath, $"{binding.ProjectName}.xml");
			Assert.IsTrue (File.Exists (documentationPath));
		}

		[TestMethod]
		[DataRow ("Build", "false", false)]
		[DataRow ("Pack", "false", false)]
		[DataRow ("Build", "false", true)]
		[DataRow ("Build", "", true)]
		public void DisableDocumentationFile (string target, string generateDocumentationFile, bool setInDirectoryBuildTargets)
		{
			var binding = new XamarinAndroidBindingProject ();
			if (setInDirectoryBuildTargets) {
				var directoryBuildTargets = binding.Imports.Single (import => import.Project () == "Directory.Build.targets");
				directoryBuildTargets.TextContent = () => $"""
					<Project>
					  <PropertyGroup>
					    <GenerateDocumentationFile>{generateDocumentationFile}</GenerateDocumentationFile>
					  </PropertyGroup>
					</Project>
					""";
			} else {
				binding.SetProperty ("GenerateDocumentationFile", generateDocumentationFile);
			}
			using var builder = CreateDllBuilder ();
			builder.Target = target;

			Assert.IsTrue (builder.Build (binding), $"binding {target} should have succeeded");

			var documentationPath = Path.Combine (Root, builder.ProjectDirectory, binding.OutputPath, $"{binding.ProjectName}.xml");
			Assert.IsFalse (File.Exists (documentationPath));

			if (target == "Pack") {
				var packagePath = Path.Combine (Root, builder.ProjectDirectory, binding.OutputPath, $"{binding.ProjectName}.1.0.0.nupkg");
				Assert.IsTrue (File.Exists (packagePath));
				using var package = ZipHelper.OpenZip (packagePath);
				Assert.IsFalse (
					package.Entries.Any (entry => entry.FullName.EndsWith ($"/{binding.ProjectName}.xml", StringComparison.OrdinalIgnoreCase)),
					$"{packagePath} should not contain an XML documentation file");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AppWithSingleJar ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				EnableDefaultItems = true,
				Sources = {
					new AndroidItem.AndroidLibrary ("Jars\\javaclasses.jar") {
						BinaryContent = () => ResourceData.JavaSourceJarTestJar,
					}
				}
			};
			proj.SetRuntime (runtime);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "first build should succeed");
			Assert.IsTrue (builder.DesignTimeBuild (proj), "Design time build should succeed.");
			Assert.IsFalse (builder.Output.IsTargetSkipped ("AddBindingsToCompile"), "AddBindingsToCompile should run.");

			var assemblyPath = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{proj.ProjectName}.dll");
			var typeName = "Com.Xamarin.Android.Test.Msbuildtest.JavaSourceJarTest";
			Assert.IsTrue (File.Exists (assemblyPath));
			using (var assembly = AssemblyDefinition.ReadAssembly (assemblyPath)) {
				Assert.IsNotNull (assembly.MainModule.GetType (typeName), $"{assemblyPath} should contain {typeName}");
			}

			// Remove the @(AndroidLibrary) & build again
			proj.Sources.RemoveAt (proj.Sources.Count - 1);
			Directory.Delete (Path.Combine (Root, builder.ProjectDirectory, "Jars"), recursive: true);
			Assert.IsTrue (builder.Build (proj), "second build should succeed");

			Assert.IsTrue (File.Exists (assemblyPath));
			using (var assembly = AssemblyDefinition.ReadAssembly (assemblyPath)) {
				Assert.IsNull (assembly.MainModule.GetType (typeName), $"{assemblyPath} should *not* contain {typeName}");
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_ClassParseOptions))]
		public void DesignTimeBuild (string classParser, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidBindingProject {
				IsRelease = isRelease,
				AndroidClassParser = classParser
			};
			proj.SetRuntime (runtime);
			proj.Jars.Add (new AndroidItem.LibraryProjectZip ("Jars\\material-menu-1.1.0.aar") {
				WebContent = $"{TestEnvironment.DotNetPublicMaven}/com/balysv/material-menu/1.1.0/material-menu-1.1.0.aar"
			});
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.DesignTimeBuild (proj), "design-time build should have succeeded.");

				var intermediate = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath);
				var api_xml = Path.Combine (intermediate, "api.xml");
				Assert.IsTrue (File.Exists (api_xml));
				var xml = XDocument.Load (api_xml);
				var element = xml.Element ("api");
				Assert.IsNotNull (element, "api.xml should contain an `api` element!");
				Assert.IsTrue (element.HasElements, "api.xml should contain elements!");

				var sourceFile = Path.Combine (intermediate, "generated", "src", "Com.Balysv.Material.Drawable.Menu.MaterialMenuView.cs");
				Assert.IsTrue (File.Exists (sourceFile), $"'{sourceFile}' should have been generated.");
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_ClassParseOptions))]
		public void NullableReferenceTypes (string classParser, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidBindingProject {
				IsRelease = isRelease,
				AndroidClassParser = classParser,
				Jars = {
					new AndroidItem.EmbeddedJar ("foo.jar") {
						BinaryContent = () => ResourceData.JavaSourceJarTestJar,
					}
				}
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("Nullable", "enable");
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

				var cs_file = b.Output.GetIntermediaryPath (
					Path.Combine ("generated", "src", "Com.Xamarin.Android.Test.Msbuildtest.JavaSourceJarTest.cs"));
				Assert.IsTrue (File.Exists (cs_file));
				Assert.Contains ("string? Greet", File.ReadAllText (cs_file));
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_ClassParseOptions))]
		public void BindDefaultInterfaceMethods (string classParser, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidBindingProject {
				IsRelease = true,
			};
			proj.SetRuntime (runtime);

			// The sources for the .jar is in the jar itself.
			string classesJarBase64 = @"
UEsDBBQACAgIANWk6UwAAAAAAAAAAAAAAAAJAAQATUVUQS1JTkYv/soAAAMAUEsHCAAAAAACAAAAAAA
AAFBLAwQUAAgICADVpOlMAAAAAAAAAAAAAAAAFAAAAE1FVEEtSU5GL01BTklGRVNULk1G803My0xLLS
7RDUstKs7Mz7NSMNQz4OVyLkpNLElN0XWqBAlY6BnEG5obKmj4FyUm56QqOOcXFeQXJZYA1WvycvFyA
QBQSwcIFGFrLUQAAABFAAAAUEsDBAoAAAgAAK2k6UwAAAAAAAAAAAAAAAAEAAAAY29tL1BLAwQKAAAI
AACtpOlMAAAAAAAAAAAAAAAADAAAAGNvbS94YW1hcmluL1BLAwQKAAAIAACwpOlMAAAAAAAAAAAAAAA
AEQAAAGNvbS94YW1hcmluL3Rlc3QvUEsDBBQACAgIAJmk6UwAAAAAAAAAAAAAAAAuAAAAY29tL3hhbW
FyaW4vdGVzdC9EZWZhdWx0SW50ZXJmYWNlTWV0aG9kcy5jbGFzc3WOvU7DMBSFjxsnKeWnXUE8QLrgh
ScAhBSJnwHE7qQ3JVUSC8dGFc/EwsrAA/BQiOuqLKnw8Pn4+LuWv38+vwCcY5biKMVUIKqMYWbzXEBe
mgUJTG/qju58W5B91EXDTbIkd6HtX3jj0G+DzPL5E28v3q8FJg/G25Ku6zB1ekWV9o3LO0e20iXdkns
2i/5spV+1QFaaVq11q23dKUe9U//4ArMwoRrdLdV9saLSJQICI4QVc4ogmTGfThBugFH0zuR/MpNNE7
x015NDL3C868VDL2XuYbL1joMTjI+BNpYC+/xcaA820uEvUEsHCIw1aijpAAAAhQEAAFBLAwQUAAgIC
ACYpOlMAAAAAAAAAAAAAAAAHAAAAERlZmF1bHRJbnRlcmZhY2VNZXRob2RzLmphdmF1zLEOwiAQBuCd
p7hRl0Zd2YyLgw9xwlGJFCocTWPTdxdSHarxxv///utR3bElUKFrRuwwWt8wJZZC9PnqrALrmaJBRXA
ig9nx+RNciG9BJzEJKKeXtnowIcBmCxNE4hw97CTMP6glPmJcuf1f91y5w7cbgtWQ3rCOBnSZymJhNX
nkPJYnUsziBVBLBwgzfz2miQAAAPUAAABQSwECFAAUAAgICADVpOlMAAAAAAIAAAAAAAAACQAEAAAAA
AAAAAAAAAAAAAAATUVUQS1JTkYv/soAAFBLAQIUABQACAgIANWk6UwUYWstRAAAAEUAAAAUAAAAAAAA
AAAAAAAAAD0AAABNRVRBLUlORi9NQU5JRkVTVC5NRlBLAQIKAAoAAAgAAK2k6UwAAAAAAAAAAAAAAAA
EAAAAAAAAAAAAAAAAAMMAAABjb20vUEsBAgoACgAACAAAraTpTAAAAAAAAAAAAAAAAAwAAAAAAAAAAA
AAAAAA5QAAAGNvbS94YW1hcmluL1BLAQIKAAoAAAgAALCk6UwAAAAAAAAAAAAAAAARAAAAAAAAAAAAA
AAAAA8BAABjb20veGFtYXJpbi90ZXN0L1BLAQIUABQACAgIAJmk6UyMNWoo6QAAAIUBAAAuAAAAAAAA
AAAAAAAAAD4BAABjb20veGFtYXJpbi90ZXN0L0RlZmF1bHRJbnRlcmZhY2VNZXRob2RzLmNsYXNzUEs
BAhQAFAAICAgAmKTpTDN/PaaJAAAA9QAAABwAAAAAAAAAAAAAAAAAgwIAAERlZmF1bHRJbnRlcmZhY2
VNZXRob2RzLmphdmFQSwUGAAAAAAcABwDOAQAAVgMAAAAA
";
			proj.Jars.Add (new AndroidItem.EmbeddedJar ("dim.jar") {
				BinaryContent = () => Convert.FromBase64String (classesJarBase64)
			});

			proj.AndroidClassParser = classParser;

			proj.SetProperty ("_EnableInterfaceMembers", "True");
			proj.SetProperty ("LangVersion", "preview");

			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

				string asmpath = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.ProjectName}.dll");
				Assert.IsTrue (File.Exists (asmpath), "assembly does not exist");

				var cs = b.Output.GetIntermediaryAsText (Path.Combine ("generated", "src", "Com.Xamarin.Test.IDefaultInterfaceMethods.cs"));
				Assert.IsTrue (cs.Contains ("int Quux ();"), "Quux not generated.");
				Assert.IsTrue (cs.Contains ("virtual int Foo ()"), "Foo not generated.");
				Assert.IsTrue (cs.Contains ("virtual int Bar {"), "Bar not generated.");
				Assert.IsTrue (cs.Contains ("set {"), "(Baz) setter not generated.");
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_ClassParseOptions))]
		public void NothingToBind (string classParser, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidBindingProject {
				IsRelease = isRelease,
				AndroidClassParser = classParser,
			};
			proj.SetRuntime (runtime);
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				b.AssertHasNoWarnings ();
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BindingWithAndroidJavaSource ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			var lib = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
				ProjectName = "BindingsProject",
				AndroidClassParser = "class-parse",
				Jars = {
					new AndroidItem.EmbeddedJar ("javasourcejartest.jar") {
						BinaryContent = () => ResourceData.JavaSourceJarTestJar,
					}
				},
				OtherBuildItems = {
					new AndroidItem.AndroidJavaSource ("JavaSourceTestExtension.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => ResourceData.JavaSourceTestExtension,
						Metadata = {
							{ "Bind", "True" },
						},
					},
					new AndroidItem.AndroidJavaSource ("JavaSourceTestInterface.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => ResourceData.JavaSourceTestInterface,
						Metadata = {
							{ "Bind", "True" },
						},
					},
				},

			};
			lib.SetRuntime (runtime);

			var app = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				ProjectName = "App",
				References = { new BuildItem.ProjectReference ($"..\\{lib.ProjectName}\\{lib.ProjectName}.csproj", lib.ProjectName, lib.ProjectGuid) }
			};
			app.SetRuntime (runtime);

			using (var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName), cleanupAfterSuccessfulBuild: false))
			using (var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName))) {
				libBuilder.Verbosity = LoggerVerbosity.Detailed;
				Assert.IsTrue (libBuilder.Build (lib), "Library build should have succeeded.");
				var generatedCode = Path.Combine (Root, libBuilder.ProjectDirectory, lib.IntermediateOutputPath,
					"generated", "src", "Com.Xamarin.Android.Test.Msbuildtest.JavaSourceTestExtension.cs");
				Assert.IsTrue (File.Exists (generatedCode), $"'{generatedCode}' should have been generated.");
				StringAssertEx.ContainsText (File.ReadAllLines (generatedCode), "public virtual string GreetWithQuestion (string name, global::Java.Util.Date date, string question)");
				var generatedIface = Path.Combine (Root, libBuilder.ProjectDirectory, lib.IntermediateOutputPath,
					"generated", "src", "Com.Xamarin.Android.Test.Msbuildtest.IJavaSourceTestInterface.cs");
				StringAssertEx.ContainsText (File.ReadAllLines (generatedIface), "string GreetWithQuestion (string name, global::Java.Util.Date date, string question);");
				Assert.IsTrue (libBuilder.Build (lib), "Library build should have succeeded.");
				Assert.IsTrue (libBuilder.Output.IsTargetSkipped ("_CompileBindingJava", defaultIfNotUsed: true), $"`_CompileBindingJava` should be skipped on second build!");
				Assert.IsTrue (libBuilder.Output.IsTargetSkipped ("_ClearGeneratedManagedBindings", defaultIfNotUsed: true), $"`_ClearGeneratedManagedBindings` should be skipped on second build!");
				Assert.IsTrue (File.Exists (generatedCode), $"'{generatedCode}' should have not be deleted on second build.");
				Assert.IsTrue (libBuilder.DesignTimeBuild (lib, target: "UpdateGeneratedFiles"), "DTB should have succeeded.");
				Assert.IsTrue (File.Exists (generatedCode), $"'{generatedCode}' should have not be deleted on DTB build.");
				Assert.IsTrue (appBuilder.Build (app), "App build should have succeeded.");
				appBuilder.Target = "SignAndroidPackage";
				Assert.IsTrue (appBuilder.Build (app), "App SignAndroidPackage should have succeeded.");
				var hash = Files.HashString (Path.Combine (lib.IntermediateOutputPath,
					"binding", "bin", $"{lib.ProjectName}.jar").Replace ("\\", "/"));
				var intermediate = Path.Combine (Root, appBuilder.ProjectDirectory, app.IntermediateOutputPath);
				var lpPath = Path.Combine ("1", "jl", "libs", $"{hash}.jar");
				var jar = Path.Combine (intermediate, "lp", lpPath);
				Assert.IsTrue (File.Exists (jar), $"'{jar}' should have been generated.");
				var dexFile = Path.Combine (intermediate, "android", "bin", "classes.dex");
				Assert.IsTrue (File.Exists (dexFile));
				string className = "Lcom/xamarin/android/test/msbuildtest/JavaSourceJarTest;";
				Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
				className = "Lcom/xamarin/android/test/msbuildtest/JavaSourceTestExtension;";
				Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
				Assert.IsTrue (appBuilder.Clean (app), "App clean should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void LibraryProjectZipWithLint ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var path = Path.Combine ("temp", TestName);
			var lib = new XamarinAndroidBindingProject () {
				IsRelease = isRelease,
				ProjectName = "BindingsProject",
				AndroidClassParser = "class-parse",
				Jars = {
					new AndroidItem.LibraryProjectZip ("fragment-1.2.2.aar") {
						WebContent = $"{TestEnvironment.DotNetPublicMaven}/androidx/fragment/fragment/1.2.2/fragment-1.2.2.aar"
					}
				},
				MetadataXml = @"<metadata><remove-node path=""/api/package[@name='androidx.fragment.app']/interface[@name='FragmentManager.OpGenerator']"" /></metadata>"
			};
			lib.SetRuntime (runtime);

			var app = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				ProjectName = "App",
				LinkTool = "r8",
				References = { new BuildItem.ProjectReference ($"..\\{lib.ProjectName}\\{lib.ProjectName}.csproj", lib.ProjectName, lib.ProjectGuid) }
			};
			app.SetRuntime (runtime);

			using var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName), cleanupAfterSuccessfulBuild: false);
			using var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName));
			Assert.IsTrue (libBuilder.Build (lib), "Library build should have succeeded.");
			Assert.IsTrue (appBuilder.Build (app), "App build should have succeeded.");
			StringAssertEx.DoesNotContain ("warning : Missing class: com.android.tools.lint.detector.api.Detector", appBuilder.LastBuildOutput, "Build output should contain no warnings about com.android.tools.lint.detector.api.Detector");
			var libraryProjects = Path.Combine (Root, appBuilder.ProjectDirectory, app.IntermediateOutputPath, "lp");
			Assert.IsFalse (Directory.EnumerateFiles (libraryProjects, "lint.jar", SearchOption.AllDirectories).Any (),
				"`lint.jar` should not be extracted!");
		}

		/// <summary>
		/// Tests two .aar files with r-classes.jar, repackaged.jar
		/// </summary>
		[TestMethod]
		[CombinatorialData]
		public void CheckDuplicateJavaLibraries ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			var lib1 = new XamarinAndroidBindingProject {
				IsRelease = isRelease,
				ProjectName = "Library1",
				AndroidClassParser = "class-parse",
				Jars = {
					// r-classes.jar
					new AndroidItem.LibraryProjectZip ("Library1.aar") {
						BinaryContent = () => ResourceData.Library1Aar
					},
					// repackaged.jar
					new AndroidItem.AndroidLibrary ("emoji2-1.4.0.aar") {
						MetadataValues = "Bind=false",
						WebContent = $"{TestEnvironment.DotNetPublicMaven}/androidx/emoji2/emoji2/1.4.0/emoji2-1.4.0.aar",
					},
				},
			};
			lib1.SetRuntime (runtime);

			var lib2 = new XamarinAndroidBindingProject {
				IsRelease = isRelease,
				ProjectName = "Library2",
				AndroidClassParser = "class-parse",
				Jars = {
					// r-classes.jar
					new AndroidItem.LibraryProjectZip ("Library2.aar") {
						BinaryContent = () => ResourceData.Library2Aar
					},
					// repackaged.jar
					new AndroidItem.AndroidLibrary ("connect-client-1.1.0-alpha07.aar") {
						MetadataValues = "Bind=false",
						WebContent = $"{TestEnvironment.DotNetPublicMaven}/androidx/health/connect/connect-client/1.1.0-alpha07/connect-client-1.1.0-alpha07.aar",
					},
				},
			};
			lib2.SetRuntime (runtime);

			var app = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				SupportedOSPlatformVersion = "30", // androidx.health requires minSdkVersion="30"
			};
			app.SetRuntime (runtime);
			app.AddReference (lib1);
			app.AddReference (lib2);

			using var lib1Builder = CreateDllBuilder (Path.Combine (path, lib1.ProjectName));
			using var lib2Builder = CreateDllBuilder (Path.Combine (path, lib2.ProjectName));
			using var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName));

			Assert.IsTrue (lib1Builder.Build (lib1), "Library1 build should have succeeded.");
			Assert.IsTrue (lib2Builder.Build (lib2), "Library2 build should have succeeded.");
			Assert.IsTrue (appBuilder.Build (app), "App build should have succeeded.");
		}

		[TestMethod]
		[DoNotParallelize] // All tests are accessing the same .pom file
		public void AndroidMavenLibrary ()
		{
			// Test that <AndroidMavenLibrary> downloads .jar from Maven and successfully binds it
			var item = new BuildItem ("AndroidMavenLibrary", "com.google.auto.value:auto-value-annotations");
			item.Metadata.Add ("Version", "1.10.4");
			item.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				IsRelease = true,
				Jars = { item }
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);

			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

				// Ensure the generated file exists
				var cs_file = b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Com.Google.Auto.Value.AutoValueAttribute.cs"));
				Assert.IsTrue (File.Exists (cs_file));
			}
		}

		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void AndroidMavenLibrary_KotlinValueClasses ()
		{
			// androidx.compose.ui:ui-unit has `@JvmInline value class Dp(val value: Float)`
			// and functions with mangled JVM names, such as `coerceAtLeast-YgX7TsA(FF)F`.
			// ui-text uses ui-unit's `TextUnit` value class from another binding assembly.
			var path = Path.Combine ("temp", TestName);
			var unit = new XamarinAndroidBindingProject {
				ProjectName = "UiUnit",
				Jars = { CreateMavenLibrary ("androidx.compose.ui:ui-unit-android") },
			};
			// The generated value-class helpers must compile under the new unsafe rules too, which need C# preview.
			unit.SetProperty ("MemorySafetyRulesVersion", "2");
			unit.SetProperty ("LangVersion", "preview");

			var text = new XamarinAndroidBindingProject {
				ProjectName = "UiText",
				Jars = { CreateMavenLibrary ("androidx.compose.ui:ui-text-android") },
				// Only bind TextIndent; the rest of ui-text needs unrelated metadata fixes.
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name!='androidx.compose.ui.text.style']" />
					  <remove-node path="/api/package[@name='androidx.compose.ui.text.style']/*[@name!='TextIndent']" />
					</metadata>
					""",
			};
			text.AddReference (unit);

			using var unitBuilder = CreateDllBuilder (Path.Combine (path, unit.ProjectName));
			using var textBuilder = CreateDllBuilder (Path.Combine (path, text.ProjectName));
			Assert.IsTrue (unitBuilder.Build (unit), "UiUnit build should have succeeded.");
			Assert.IsTrue (textBuilder.Build (text), "UiText build should have succeeded.");

			var dp = File.ReadAllText (unitBuilder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Compose.UI.Unit.Dp.cs")));
			Assert.Contains ("readonly partial struct Dp", dp);
			Assert.Contains ("[global::Android.Runtime.Register (\"androidx/compose/ui/unit/Dp\", DoNotGenerateAcw=true)]", dp);

			var dpKt = File.ReadAllText (unitBuilder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Compose.UI.Unit.DpKt.cs")));
			Assert.Contains ("Dp CoerceAtLeast (global::Androidx.Compose.UI.Unit.Dp obj, global::Androidx.Compose.UI.Unit.Dp minimumValue)", dpKt);
			Assert.Contains ("DpSize Lerp (global::Androidx.Compose.UI.Unit.DpSize start, global::Androidx.Compose.UI.Unit.DpSize stop, float fraction)", dpKt);

			// TextUnit comes from the UiUnit assembly.
			var textIndent = File.ReadAllText (textBuilder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Compose.UI.Text.Style.TextIndent.cs")));
			Assert.Contains ("global::Androidx.Compose.UI.Unit.TextUnit FirstLine", textIndent);

			static BuildItem CreateMavenLibrary (string artifact)
			{
				var item = new BuildItem ("AndroidMavenLibrary", artifact);
				item.Metadata.Add ("Version", "1.12.1");
				item.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
				item.Metadata.Add ("VerifyDependencies", "false");
				return item;
			}
		}

		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinSuspendFunctionsAsTasks ()
		{
			// kotlinx-coroutines-android has a real Kotlin `suspend` API: `suspend fun awaitFrame(): Long`.
			var library = new BuildItem ("AndroidMavenLibrary", "org.jetbrains.kotlinx:kotlinx-coroutines-android");
			library.Metadata.Add ("Version", "1.10.2");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core.Jvm", Version = "1.10.2.3" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Kotlinx.Coroutines.Android.HandlerDispatcherKt.cs")));
			Assert.Contains ("public static global::System.Threading.Tasks.Task<long> AwaitFrameAsync (global::System.Threading.CancellationToken cancellationToken = default)", code);

			// The binding references kotlinx.coroutines, so cancellation uses a `Job`.
			var helper = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "__KotlinCoroutines__.cs")));
			Assert.Contains ("JobKt.Job (null)", helper);
		}

		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinFlowsAsAsyncEnumerables ()
		{
			// datastore-core has a real Kotlin `Flow` property: `val data: Flow<T>` on `interface DataStore<T>`.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.datastore:datastore-core-android");
			library.Metadata.Add ("Version", "1.2.1");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core.Jvm", Version = "1.10.2.3" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Datastore.Core.IDataStore.cs")));
			Assert.Contains ("public static global::System.Collections.Generic.IAsyncEnumerable<global::Java.Lang.Object> DataAsAsyncEnumerable (this Androidx.Datastore.Core.IDataStore self, global::System.Threading.CancellationToken cancellationToken = default)", code);
		}

		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinFunctionTypesAsDelegates ()
		{
			// DataStore has `suspend fun DataStore<Preferences>.edit(transform: suspend (MutablePreferences) -> Unit): Preferences`.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.datastore:datastore-preferences-core");
			library.Metadata.Add ("Version", "1.0.0");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.DataStore.Core", Version = "1.0.0.2" },
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core.Jvm", Version = "1.10.2.3" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
				// The jar contains generated protobuf classes that do not bind.
				MetadataXml = """<metadata><remove-node path="/api/package[starts-with(@name, 'androidx.datastore.preferences') and @name != 'androidx.datastore.preferences.core']" /></metadata>""",
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							static class Usage
							{
								static global::System.Threading.Tasks.Task<Androidx.Datastore.Preferences.Core.Preferences> Clear (AndroidX.DataStore.Core.IDataStore store) =>
									Androidx.Datastore.Preferences.Core.PreferencesKt.EditAsync (store, preferences => preferences.Clear ());
							}
							""",
					},
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
		}

		[TestMethod]
		[DoNotParallelize] // All tests download androidx.core:core into the same Maven cache
		public void AndroidMavenLibrary_FailsDueToUnverifiedDependency ()
		{
			// Test that <AndroidMavenLibrary> triggers Java dependency verification
			// <AndroidMavenLibrary Include="androidx.core:core" Version="1.9.0" Repository="Google" />
			var item = new BuildItem ("AndroidMavenLibrary", "androidx.core:core");
			item.Metadata.Add ("Version", "1.9.0");
			item.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { item }
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);

			using (var b = CreateDllBuilder ()) {
				b.ThrowOnBuildFailure = false;
				Assert.IsFalse (b.Build (proj), "Build should have failed.");

				// Ensure an error was raised
				StringAssertEx.Contains ("error XA4242: Java dependency 'androidx.annotation:annotation:1.2.0' is not satisfied.", b.LastBuildOutput);
			}
		}

		[TestMethod]
		[DoNotParallelize] // All tests download androidx.core:core into the same Maven cache
		public void AndroidMavenLibrary_IgnoreDependencyVerification ()
		{
			// Test that <AndroidMavenLibrary VerifyDependencies="false"> ignores Java dependency verification
			// <AndroidMavenLibrary Include="androidx.core:core" Version="1.9.0" Repository="Google"  VerifyDependencies="false"/>
			var item = new BuildItem ("AndroidMavenLibrary", "androidx.core:core");
			item.Metadata.Add ("Version", "1.9.0");
			item.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			item.Metadata.Add ("VerifyDependencies", "false");
			item.Metadata.Add ("Bind", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { item }
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);

			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			}
		}

		[TestMethod]
		[DoNotParallelize] // All tests download androidx.core:core into the same Maven cache
		public void AndroidMavenLibrary_AllDependenciesAreVerified ()
		{
			// Test that <AndroidMavenLibrary> triggers Java dependency verification and that
			// all dependencies are verified via various supported mechanisms

			// <AndroidMavenLibrary Include="androidx.core:core" Version="1.9.0" Repository="Google" />
			var item = new BuildItem ("AndroidMavenLibrary", "androidx.core:core");
			item.Metadata.Add ("Version", "1.9.0");
			item.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			item.Metadata.Add ("Bind", "false");

			// Dependency fulfilled by <PackageReference>
			var annotations_nuget = new Package {
				Id = "Xamarin.AndroidX.Annotation",
				Version = "1.7.0.3"
			};

			// Dependency fulfilled by <AndroidMavenLibrary>
			var annotations_experimental_androidlib = new BuildItem ("AndroidMavenLibrary", "androidx.annotation:annotation-experimental");
			annotations_experimental_androidlib.Metadata.Add ("Version", "1.3.0");
			annotations_experimental_androidlib.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			annotations_experimental_androidlib.Metadata.Add ("Bind", "false");
			annotations_experimental_androidlib.Metadata.Add ("VerifyDependencies", "false");

			// Dependency fulfilled by <ProjectReference>
			var collection = new XamarinAndroidBindingProject ();

			// Dependencies ignored by <AndroidIgnoredJavaDependency>
			var concurrent = new BuildItem ("AndroidIgnoredJavaDependency", "androidx.concurrent:concurrent-futures:1.1.0");
			var lifecycle = new BuildItem ("AndroidIgnoredJavaDependency", "androidx.lifecycle:lifecycle-runtime:2.6.2");
			var parcelable = new BuildItem ("AndroidIgnoredJavaDependency", "androidx.versionedparcelable:versionedparcelable:1.2.0");

			var proj = new XamarinAndroidBindingProject {
				Jars = { item, annotations_experimental_androidlib },
				PackageReferences = { annotations_nuget },
				OtherBuildItems = { concurrent, lifecycle, parcelable },
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);

			proj.AddReference (collection);
			var collection_proj = proj.References.First ();
			collection_proj.Metadata.Add ("JavaArtifact", "androidx.collection:collection:1.3.0");

			using var a = CreateDllBuilder ();
			using var b = CreateDllBuilder ();
			a.ThrowOnBuildFailure = false;
			b.ThrowOnBuildFailure = false;

			Assert.IsTrue (a.Build (collection), "ProjectReference project build should have succeeded.");
			if (!b.Build (proj)) {
				if (b.LastBuildOutput.ContainsText ("404 (Not Found)")) {
					Assert.Inconclusive ("Test skipped due to transient Maven repository error (404 Not Found).");
				}
				Assert.Fail ("Build should have succeeded.");
			}
		}

		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinDefaultArgumentOverloads ()
		{
			// androidx.datastore:datastore-core-jvm has `class CorruptionException (message: String, cause: Throwable? = null)`.
			// The NuGet packages for its dependencies match version 1.2.1.
			var datastore = new BuildItem ("AndroidMavenLibrary", "androidx.datastore:datastore-core-jvm");
			datastore.Metadata.Add ("Version", "1.2.1");
			datastore.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { datastore },
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.Annotation.Jvm", Version = "1.10.0.1" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core", Version = "1.11.0.1" },
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var cs_file = b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Datastore.Core.CorruptionException.cs"));
			Assert.IsTrue (File.Exists (cs_file));
			var code = File.ReadAllText (cs_file);
			Assert.Contains ("public CorruptionException (string message) :", code);
			Assert.Contains ("(Ljava/lang/String;Ljava/lang/Throwable;ILkotlin/jvm/internal/DefaultConstructorMarker;)V", code);
		}

		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinExtensionMethods ()
		{
			// androidx.datastore:datastore-core-jvm has `suspend fun <T> StorageConnection<T>.readData(): T` in `StorageConnectionKt`.
			var datastore = new BuildItem ("AndroidMavenLibrary", "androidx.datastore:datastore-core-jvm");
			datastore.Metadata.Add ("Version", "1.2.1");
			datastore.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { datastore },
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.Annotation.Jvm", Version = "1.10.0.1" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core", Version = "1.11.0.1" },
				},
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							using Androidx.Datastore.Core;

							static class Usage
							{
								static Java.Lang.Object Read (IStorageConnection connection, Kotlin.Coroutines.IContinuation continuation) =>
									connection.ReadData (continuation);

								static System.Threading.Tasks.Task<Java.Lang.Object> ReadAsync (IStorageConnection connection) =>
									connection.ReadDataAsync ();
							}
							""",
					},
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var cs_file = b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Datastore.Core.StorageConnectionKt.cs"));
			Assert.IsTrue (File.Exists (cs_file));
			Assert.Contains ("public static partial class StorageConnectionKtExtensions", File.ReadAllText (cs_file));
		}

		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinCompanionMembers ()
		{
			// okio has `Timeout.Companion.minTimeout ()`.
			var okio = new BuildItem ("AndroidMavenLibrary", "com.squareup.okio:okio-jvm");
			okio.Metadata.Add ("Version", "3.18.2");
			okio.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			// Most of okio does not bind without more Metadata.xml fixes, so keep only `Timeout`.
			var proj = new XamarinAndroidBindingProject {
				Jars = { okio },
				PackageReferences = {
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name!='okio']" />
					  <remove-node path="/api/package[@name='okio']/*[@name!='Timeout' and @name!='Timeout.Companion']" />
					</metadata>
					""",
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var timeout = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Okio.Timeout.cs")));
			Assert.Contains ("public static long MinTimeout (long aNanos, long bNanos)", timeout);
		}

		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinDataClassDeconstruct ()
		{
			// androidx.paging:paging-common-jvm has `data class LoadStates (val refresh: LoadState, val prepend: LoadState, val append: LoadState)`
			// and the generic `data class PagingSource.LoadResult.Page<Key, Value> (val data: List<Value>, val prevKey: Key?, ...)`.
			var paging = new BuildItem ("AndroidMavenLibrary", "androidx.paging:paging-common-jvm");
			paging.Metadata.Add ("Version", "3.3.6");
			paging.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { paging },
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.Annotation.Jvm", Version = "1.10.0.1" },
					new Package { Id = "Xamarin.AndroidX.Arch.Core.Common", Version = "2.2.0.21" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core", Version = "1.11.0.1" },
				},
				// Remove types that do not compile in a raw binding; they are not data classes.
				MetadataXml = """
					<metadata>
						<remove-node path="/api/package[@name='androidx.paging']/*[@name='PagedList' or @name='ContiguousPagedList' or @name='ItemSnapshotList' or @name='PagingSourceFactory' or @name='InvalidatingPagingSourceFactory' or starts-with(@name, 'PagingSource.LoadParams.')]" />
					</metadata>
					""",
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Paging.LoadStates.cs")));
			Assert.Contains ("public void Deconstruct (out global::Androidx.Paging.LoadState refresh, out global::Androidx.Paging.LoadState prepend, out global::Androidx.Paging.LoadState append)", code);

			code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Paging.PagingSource.cs")));
			Assert.Contains ("public void Deconstruct (out global::System.Collections.IList data, out global::Java.Lang.Object prevKey, out global::Java.Lang.Object nextKey, out int itemsBefore, out int itemsAfter)", code);
		}
	}
}
