using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Mono.Cecil;
using NUnit.Framework;
using Xamarin.ProjectTools;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;

namespace Xamarin.Android.Build.Tests
{
	public class BuildWithLibraryTests : BaseTest
	{
		static readonly object [] DotNetBuildLibrarySource = new object [] {
			new object [] {
				/* isRelease */           false,
				/* duplicateAar */        false,
				/* useDesignerAssembly */ false,
			},
			new object [] {
				/* isRelease */           false,
				/* duplicateAar */        true,
				/* useDesignerAssembly */ false,
			},
			new object [] {
				/* isRelease */           true,
				/* duplicateAar */        false,
				/* useDesignerAssembly */ false,
			},
			new object [] {
				/* isRelease */           false,
				/* duplicateAar */        false,
				/* useDesignerAssembly */ true,
			},
			new object [] {
				/* isRelease */           false,
				/* duplicateAar */        true,
				/* useDesignerAssembly */ true,
			},
			new object [] {
				/* isRelease */           true,
				/* duplicateAar */        false,
				/* useDesignerAssembly */ true,
			},
		};

		static IEnumerable<object> Get_DotNetBuildLibraryParams ()
		{
			var source = new List<object[]> ();
			foreach (object[] args in DotNetBuildLibrarySource) {
				foreach (AndroidRuntime runtime in new[] { AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT }) {
					source.Add (new object[] {
						args[0],
						args[1],
						args[2],
						runtime,
					});
				}
			}

			return source;
		}

		[Test]
		[TestCaseSource (nameof (Get_DotNetBuildLibraryParams))]
		public void DotNetBuildLibrary (bool isRelease, bool duplicateAar, bool useDesignerAssembly, AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			if (runtime == AndroidRuntime.NativeAOT) {
				// TODO: fix NativeAOT build to include all the environment variables
				Assert.Ignore ("NativeAOT doesn't export the MY_ENVIRONMENT_VAR variable");
			}

			var path = Path.Combine ("temp", TestName);
			var env_var = "MY_ENVIRONMENT_VAR";
			var env_val = "MY_VALUE";

			// Setup dependencies App A -> Lib B -> Lib C

			var libC = new XamarinAndroidLibraryProject {
				ProjectName = "LibraryC",
				IsRelease = isRelease,
				EnableDefaultItems = true,
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => "public class Bar { }",
					},
					new AndroidItem.AndroidResource (() => "Resources\\drawable\\IMALLCAPS.png") {
						BinaryContent = () => XamarinAndroidApplicationProject.icon_binary_mdpi,
					},
					new AndroidItem.ProguardConfiguration ("proguard.txt") {
						TextContent = () => "# LibraryC",
					},
				}
			};
			libC.SetRuntime (runtime);
			libC.OtherBuildItems.Add (new AndroidItem.AndroidAsset ("Assets\\bar\\bar.txt") {
				BinaryContent = () => Array.Empty<byte> (),
			});
			libC.OtherBuildItems.Add (new BuildItem ("None", "AndroidManifest.xml") {
				TextContent = () => @"<?xml version='1.0' encoding='utf-8'?>
<manifest xmlns:android='http://schemas.android.com/apk/res/android' package='com.microsoft.libc'>
  <queries>
    <package android:name='com.companyname.someappid' />
  </queries>
</manifest>",
			});
			libC.SetProperty ("AndroidUseDesignerAssembly", useDesignerAssembly.ToString ());
			var activity = libC.Sources.FirstOrDefault (s => s.Include () == "MainActivity.cs");
			if (activity != null)
				libC.Sources.Remove (activity);
			var libCBuilder = CreateDllBuilder (Path.Combine (path, libC.ProjectName));
			Assert.IsTrue (libCBuilder.Build (libC), $"{libC.ProjectName} should succeed");

			var aarPath = Path.Combine (Root, libCBuilder.ProjectDirectory, libC.OutputPath, $"{libC.ProjectName}.aar");
			FileAssert.Exists (aarPath);
			using (var aar = ZipHelper.OpenZip (aarPath)) {
				aar.AssertContainsEntry (aarPath, "assets/bar/bar.txt");
				aar.AssertEntryEquals (aarPath, "proguard.txt", "# LibraryC");
				aar.AssertContainsEntry (aarPath, "AndroidManifest.xml");
			}

			var libB = new XamarinAndroidLibraryProject {
				ProjectName = "LibraryB",
				IsRelease = isRelease,
				EnableDefaultItems = true,
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () =>
@"public class Foo : Bar
{
	public Foo ()
	{
		int x = LibraryB.Resource.Drawable.IMALLCAPS;
	}
}",
					},
					new AndroidItem.AndroidResource ("Resources\\layout\\test.axml") {
						TextContent = () => {
							return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<ImageView xmlns:android=\"http://schemas.android.com/apk/res/android\" android:src=\"@drawable/IMALLCAPS\" />";
						}
					},
					new AndroidItem.AndroidAsset ("Assets\\foo\\foo.txt") {
						BinaryContent = () => Array.Empty<byte> (),
					},
					new AndroidItem.AndroidResource ("Resources\\layout\\MyLayout.axml") {
						TextContent = () => "<?xml version=\"1.0\" encoding=\"utf-8\" ?><LinearLayout xmlns:android=\"http://schemas.android.com/apk/res/android\" />"
					},
					new AndroidItem.AndroidResource ("Resources\\raw\\bar.txt") {
						BinaryContent = () => Array.Empty<byte> (),
					},
					new AndroidItem.AndroidLibrary ("sub\\directory\\foo.jar") {
						BinaryContent = () => ResourceData.JavaSourceJarTestJar,
					},
					new AndroidItem.AndroidLibrary ("sub\\directory\\bar.aar") {
						WebContent = $"{TestEnvironment.DotNetPublicMaven}/com/balysv/material-menu/1.1.0/material-menu-1.1.0.aar",
					},
					new AndroidItem.AndroidLibrary ("sub\\directory\\baz.aar") {
						WebContent = $"{TestEnvironment.DotNetPublicMaven}/com/soundcloud/android/android-crop/1.0.1/android-crop-1.0.1.aar",
						MetadataValues = "Bind=false",
					},
					new AndroidItem.AndroidJavaSource ("JavaSourceTestExtension.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => ResourceData.JavaSourceTestExtension,
					},
					new AndroidItem.ProguardConfiguration ("proguard.txt") {
						TextContent = () => "# LibraryB",
					},
				}
			};
			libB.SetRuntime (runtime);
			libB.OtherBuildItems.Add (new AndroidItem.AndroidEnvironment ("env.txt") {
				TextContent = () => $"{env_var}={env_val}",
			});
			libB.OtherBuildItems.Add (new AndroidItem.AndroidEnvironment ("sub\\directory\\env.txt") {
				TextContent = () => $"{env_var}={env_val}",
			});
			libB.OtherBuildItems.Add (new AndroidItem.AndroidLibrary ("sub\\directory\\arm64-v8a\\libfoo.so") {
				BinaryContent = () => Array.Empty<byte> (),
			});
			libB.OtherBuildItems.Add (new AndroidItem.AndroidLibrary (default (Func<string>)) {
				Update = () => "sub\\directory\\baz.aar",
				MetadataValues = "Bind=false",
			});
			libB.OtherBuildItems.Add (new AndroidItem.AndroidNativeLibrary (default (Func<string>)) {
				Update = () => "libfoo.so",
				MetadataValues = "Link=x86_64\\libfoo.so",
				BinaryContent = () => Array.Empty<byte> (),
			});
			libB.AddReference (libC);
			libB.SetProperty ("AndroidUseDesignerAssembly", useDesignerAssembly.ToString ());

			activity = libB.Sources.FirstOrDefault (s => s.Include () == "MainActivity.cs");
			if (activity != null)
				libB.Sources.Remove (activity);
			var libBBuilder = CreateDllBuilder (Path.Combine (path, libB.ProjectName));
			Assert.IsTrue (libBBuilder.Build (libB), $"{libB.ProjectName} should succeed");

			var projectJarHash = Files.HashString (Path.Combine (libB.IntermediateOutputPath,
					"binding", "bin", $"{libB.ProjectName}.jar").Replace ("\\", "/"));

			// Check .aar file for class library
			var libBOutputPath = Path.Combine (Root, libBBuilder.ProjectDirectory, libB.OutputPath);
			aarPath = Path.Combine (libBOutputPath, $"{libB.ProjectName}.aar");
			FileAssert.Exists (aarPath);
			FileAssert.Exists (Path.Combine (libBOutputPath, "bar.aar"));
			FileAssert.Exists (Path.Combine (libBOutputPath, "baz.aar"));
			using (var aar = ZipHelper.OpenZip (aarPath)) {
				aar.AssertContainsEntry (aarPath, "assets/foo/foo.txt");
				aar.AssertContainsEntry (aarPath, "res/layout/mylayout.xml");
				aar.AssertContainsEntry (aarPath, "res/raw/bar.txt");
				aar.AssertContainsEntry (aarPath, ".net/__res_name_case_map.txt");
				int envCount = aar.Entries.Count (e => e.FullName.StartsWith (".net/env/", StringComparison.Ordinal) && e.FullName.EndsWith (".env", StringComparison.Ordinal));
				Assert.AreEqual (2, envCount, $"{aarPath} should contain 2 .env files under .net/env/");
				int jarCount = aar.Entries.Count (e => e.FullName.StartsWith ("libs/", StringComparison.Ordinal) && e.FullName.EndsWith (".jar", StringComparison.Ordinal));
				Assert.AreEqual (2, jarCount, $"{aarPath} should contain 2 .jar files under libs/");
				aar.AssertContainsEntry (aarPath, $"libs/{projectJarHash}.jar");
				aar.AssertContainsEntry (aarPath, "jni/arm64-v8a/libfoo.so");
				aar.AssertContainsEntry (aarPath, "jni/x86_64/libfoo.so");
				// proguard.txt from Library C should not flow to Library B and "double"
				aar.AssertEntryEquals (aarPath, "proguard.txt", "# LibraryB");
			}

			// Check EmbeddedResource files do not exist
			var assemblyPath = Path.Combine (Root, libBBuilder.ProjectDirectory, libB.OutputPath, $"{libB.ProjectName}.dll");
			FileAssert.Exists (assemblyPath);
			using (var assembly = AssemblyDefinition.ReadAssembly (assemblyPath)) {
				Assert.AreEqual (0, assembly.MainModule.Resources.Count);
			}

			var appA = new XamarinAndroidApplicationProject {
				ProjectName = "AppA",
				IsRelease = isRelease,
				EnableDefaultItems = true,
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => "public class Bar : Foo { }",
					}
				}
			};
			appA.SetRuntime (runtime);
			appA.AddReference (libB);
			if (duplicateAar) {
				// Test a duplicate @(AndroidLibrary) item with the same path of LibraryB.aar
				appA.OtherBuildItems.Add (new AndroidItem.AndroidLibrary (aarPath));
			}
			appA.SetProperty ("AndroidUseDesignerAssembly", useDesignerAssembly.ToString ());
			var appBuilder = CreateApkBuilder (Path.Combine (path, appA.ProjectName));
			Assert.IsTrue (appBuilder.Build (appA), $"{appA.ProjectName} should succeed");

			// Check .apk/.aab for assets, res, and native libraries
			var apkPath = Path.Combine (Root, appBuilder.ProjectDirectory, appA.OutputPath, $"{appA.PackageName}-Signed.apk");
			FileAssert.Exists (apkPath);
			using (var apk = ZipHelper.OpenZip (apkPath)) {
				apk.AssertContainsEntry (apkPath, "assets/foo/foo.txt");
				apk.AssertContainsEntry (apkPath, "assets/bar/bar.txt");
				apk.AssertContainsEntry (aarPath, "res/layout/mylayout.xml");
				apk.AssertContainsEntry (apkPath, "res/raw/bar.txt");
				apk.AssertContainsEntry (apkPath, "lib/arm64-v8a/libfoo.so");
				apk.AssertContainsEntry (apkPath, "lib/x86_64/libfoo.so");
			}

			// Check classes.dex contains foo.jar
			var intermediate = Path.Combine (Root, appBuilder.ProjectDirectory, appA.IntermediateOutputPath);
			var dexFile = Path.Combine (intermediate, "android", "bin", "classes.dex");
			FileAssert.Exists (dexFile);
			var proguardFiles = Directory.GetFiles (Path.Combine (intermediate, "lp"), "proguard.txt", SearchOption.AllDirectories);
			Assert.AreEqual (2, proguardFiles.Length, "There should be only two proguard.txt files.");
			string className = "Lcom/xamarin/android/test/msbuildtest/JavaSourceJarTest;";
			Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
			className = "Lcom/xamarin/android/test/msbuildtest/JavaSourceTestExtension;";
			Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
			className = "Lcom/balysv/material/drawable/menu/MaterialMenu;"; // from material-menu-1.1.0.aar
			Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
			className = "Lcom/soundcloud/android/crop/Crop;"; // from android-crop-1.0.1.aar
			Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");

			// Check AndroidManifest
			var androidManifest = Path.Combine (intermediate, "android", "AndroidManifest.xml");
			FileAssert.Exists (androidManifest);
			var doc = XDocument.Load (androidManifest);
			Assert.IsNotNull(doc.Element ("manifest")?.Element ("queries")?.Element ("package"), $"There should be 1 package in the queries in {androidManifest}.");
			// Check environment variable
			if (isRelease) {
				string envFilesDir;
				if (runtime == AndroidRuntime.NativeAOT) {
					envFilesDir = Path.Combine (intermediate, "android-x64");
				} else {
					envFilesDir = intermediate;
				}

				var environmentFiles = EnvironmentHelper.GatherEnvironmentFiles (envFilesDir, "x86_64", required: true);
				var environmentVariables = EnvironmentHelper.ReadEnvironmentVariables (environmentFiles, runtime);
				Assert.IsTrue (environmentVariables.TryGetValue (env_var, out string actual), $"Environment should contain {env_var}");
				Assert.AreEqual (env_val, actual, $"{env_var} should be {env_val}");
			}

			// Check Resource.designer.cs
			if (!useDesignerAssembly) {
				var resource_designer_cs = Path.Combine (intermediate, "Resource.designer.cs");
				FileAssert.Exists (resource_designer_cs);
				var resource_designer_text = File.ReadAllText (resource_designer_cs);
				StringAssert.Contains ("public const int MyLayout", resource_designer_text);
				StringAssert.Contains ("global::LibraryB.Resource.Drawable.IMALLCAPS = global::AppA.Resource.Drawable.IMALLCAPS", resource_designer_text);
			}
		}

		[Test]
		public void ProjectDependencies ([Values] bool projectReference, [Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			if (IgnoreOnNativeAot (runtime, "the trimmable typemap trims Java Callable Wrappers for library types that are never instantiated, so the unused LibraryB JCWs are intentionally absent from classes.dex.")) {
				return;
			}

			// Setup dependencies App A -> Lib B -> Lib C
			var path = Path.Combine ("temp", TestName);

			var libB = new XamarinAndroidLibraryProject () {
				ProjectName = "LibraryB",
				IsRelease = isRelease,
			};
			libB.SetRuntime (runtime);
			libB.Sources.Clear ();
			libB.Sources.Add (new BuildItem.Source ("Foo.cs") {
				TextContent = () => "public class Foo : Bar { }",
			});

			var libC = new XamarinAndroidLibraryProject () {
				ProjectName = "LibraryC",
				IsRelease = isRelease,
				AppendTargetFrameworkToOutputPath = true,
			};
			libC.SetRuntime (runtime);
			libC.Sources.Clear ();
			libC.Sources.Add (new BuildItem.Source ("Bar.cs") {
				TextContent = () => "public class Bar : Java.Lang.Object { }",
			});
			libC.Sources.Add (new BuildItem ("EmbeddedResource", "Foo.resx") {
				TextContent = () => InlineData.ResxWithContents ("<data name=\"CancelButton\"><value>Cancel</value></data>")
			});
			libC.Sources.Add (new BuildItem ("EmbeddedResource", "Foo.es.resx") {
				TextContent = () => InlineData.ResxWithContents ("<data name=\"CancelButton\"><value>Cancelar</value></data>")
			});

			// Add a @(Reference) or @(ProjectReference)
			if (projectReference) {
				libB.AddReference (libC);
			} else {
				libB.OtherBuildItems.Add (new BuildItem.Reference ($@"..\{libC.ProjectName}\bin\Release\{libC.TargetFramework}\{libC.ProjectName}.dll"));
			}

			// Build libraries
			var libCBuilder = CreateDllBuilder (Path.Combine (path, libC.ProjectName));
			Assert.IsTrue (libCBuilder.Build (libC), $"{libC.ProjectName} should succeed");
			var libBBuilder = CreateDllBuilder (Path.Combine (path, libB.ProjectName));
			Assert.IsTrue (libBBuilder.Build (libB), $"{libB.ProjectName} should succeed");

			var appA = new XamarinAndroidApplicationProject {
				ProjectName = "AppA",
				IsRelease = isRelease,
				Sources = {
					new BuildItem.Source ("Baz.cs") {
						TextContent = () => "public class Baz : Foo { }",
					},
					new BuildItem ("EmbeddedResource", "Foo.resx") {
						TextContent = () => InlineData.ResxWithContents ("<data name=\"CancelButton\"><value>Cancel</value></data>")
					},
					new BuildItem ("EmbeddedResource", "Foo.es.resx") {
						TextContent = () => InlineData.ResxWithContents ("<data name=\"CancelButton\"><value>Cancelar</value></data>")
					},
				}
			};
			appA.SetRuntime (runtime);
			appA.AddReference (libB);
			if (!projectReference) {
				// @(ProjectReference) implicits adds this reference. For `class Baz : Foo : Bar`:
				appA.OtherBuildItems.Add (new BuildItem.Reference ($@"..\{libC.ProjectName}\bin\Release\{libC.TargetFramework}\{libC.ProjectName}.dll"));
			}
			var appBuilder = CreateApkBuilder (Path.Combine (path, appA.ProjectName));
			Assert.IsTrue (appBuilder.Build (appA), $"{appA.ProjectName} should succeed");

			if (runtime != AndroidRuntime.NativeAOT) { // NativeAOT doesn't package assemblies
				var apkPath = Path.Combine (Root, appBuilder.ProjectDirectory, appA.OutputPath, $"{appA.PackageName}-Signed.apk");
				FileAssert.Exists (apkPath);
				var helper = new ArchiveAssemblyHelper (apkPath);
				helper.AssertContainsEntry ($"assemblies/{appA.ProjectName}.dll");
				helper.AssertContainsEntry ($"assemblies/{libB.ProjectName}.dll");
				helper.AssertContainsEntry ($"assemblies/{libC.ProjectName}.dll");
				helper.AssertContainsEntry ($"assemblies/es/{appA.ProjectName}.resources.dll");
				helper.AssertContainsEntry ($"assemblies/es/{libC.ProjectName}.resources.dll");
			}

			var intermediate = Path.Combine (Root, appBuilder.ProjectDirectory, appA.IntermediateOutputPath);
			var dexFile = Path.Combine (intermediate, "android", "bin", "classes.dex");
			FileAssert.Exists (dexFile);

			// NOTE: the crc hashes here might change one day, but if we used [Android.Runtime.Register("")]
			// LibraryB.dll would have a reference to Mono.Android.dll, which invalidates the test.
			string className = "Lcrc6414a4b78410c343a2/Bar;";
			Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
			className = "Lcrc646d2d82b4d8b39bd8/Foo;";
			Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
		}

		[Test]
		[NonParallelizable]
		public void BuildWithNativeLibraries ([Values] bool isRelease, [Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var dll = new XamarinAndroidLibraryProject () {
				ProjectName = "Library1",
				IsRelease = isRelease,
				OtherBuildItems = {
					new AndroidItem.EmbeddedNativeLibrary ("foo\\arm64-v8a\\libtest.so") {
						BinaryContent = () => new byte[10],
						MetadataValues = "Link=libs\\arm64-v8a\\libtest.so",
					},
					new AndroidItem.EmbeddedNativeLibrary ("foo\\x86_64\\libtest.so") {
						BinaryContent = () => new byte[10],
						MetadataValues = "Link=libs\\x86_64\\libtest.so",
					},
					new AndroidItem.AndroidNativeLibrary ("arm64-v8a\\libRSSupport.so") {
						BinaryContent = () => new byte[10],
					},
				},
			};
			dll.SetRuntime (runtime);
			var dll2 = new XamarinAndroidLibraryProject () {
				ProjectName = "Library2",
				IsRelease = isRelease,
				References = {
					new BuildItem ("ProjectReference","..\\Library1\\Library1.csproj"),
				},
				OtherBuildItems = {
					new AndroidItem.EmbeddedNativeLibrary ("foo\\arm64-v8a\\libtest1.so") {
						BinaryContent = () => new byte[10],
						MetadataValues = "Link=libs\\arm64-v8a\\libtest1.so",
					},
					new AndroidItem.EmbeddedNativeLibrary ("foo\\x86_64\\libtest1.so") {
						BinaryContent = () => new byte[10],
						MetadataValues = "Link=libs\\x86_64\\libtest1.so",
					},
				},
			};
			dll2.SetRuntime (runtime);
			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				References = {
					new BuildItem ("ProjectReference","..\\Library1\\Library1.csproj"),
					new BuildItem ("ProjectReference","..\\Library2\\Library2.csproj"),
				},
				OtherBuildItems = {
					new AndroidItem.AndroidNativeLibrary ("arm64-v8a\\libRSSupport.so") {
						BinaryContent = () => new byte[10],
					},
				}
			};
			proj.SetRuntime (runtime);
			var path = Path.Combine (Root, "temp", TestName);
			using (var b1 = CreateDllBuilder (Path.Combine (path, dll2.ProjectName))) {
				Assert.IsTrue (b1.Build (dll2), "Build should have succeeded.");
				using (var b = CreateDllBuilder (Path.Combine (path, dll.ProjectName))) {
					Assert.IsTrue (b.Build (dll), "Build should have succeeded.");
					using (var builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName))) {
						Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
						var apk = Path.Combine (Root, builder.ProjectDirectory,
							proj.OutputPath, $"{proj.PackageName}-Signed.apk");
						FileAssert.Exists (apk);
						Assert.IsTrue (StringAssertEx.ContainsText (builder.LastBuildOutput, "warning XA4301: APK already contains the item lib/arm64-v8a/libRSSupport.so; ignoring."),
							"warning about skipping libRSSupport.so should have been raised");
						using (var zipFile = ZipHelper.OpenZip (apk)) {
							var data = ZipHelper.ReadFileFromZip (zipFile, "lib/x86_64/libtest.so");
							Assert.IsNotNull (data, "libtest.so for x86_64 should exist in the apk.");
							data = ZipHelper.ReadFileFromZip (zipFile, "lib/arm64-v8a/libtest.so");
							Assert.IsNotNull (data, "libtest.so for arm64-v8a should exist in the apk.");
							data = ZipHelper.ReadFileFromZip (zipFile, "lib/x86_64/libtest1.so");
							Assert.IsNotNull (data, "libtest1.so for x86_64 should exist in the apk.");
							data = ZipHelper.ReadFileFromZip (zipFile, "lib/arm64-v8a/libtest1.so");
							Assert.IsNotNull (data, "libtest1.so for arm64-v8a should exist in the apk.");
							data = ZipHelper.ReadFileFromZip (zipFile, "lib/arm64-v8a/libRSSupport.so");
							Assert.IsNotNull (data, "libRSSupport.so for arm64-v8a should exist in the apk.");

							if (runtime != AndroidRuntime.NativeAOT) {
								// NativeAOT doesn't package any PAL libraries, they are linked into the application .so
								data = ZipHelper.ReadFileFromZip (zipFile, "lib/x86_64/libSystem.Native.so");
								Assert.IsNotNull (data, "libSystem.Native.so for x86_64 should exist in the apk.");
								data = ZipHelper.ReadFileFromZip (zipFile, "lib/arm64-v8a/libSystem.Native.so");
								Assert.IsNotNull (data, "libSystem.Native.so for arm64-v8a should exist in the apk.");
							} else {
								// Instead, with NativeAOT, we check for presence of the app .so
								data = ZipHelper.ReadFileFromZip (zipFile, $"lib/x86_64/lib{proj.ProjectName}.so");
								Assert.IsNotNull (data, $"lib{proj.ProjectName}.so for x86_64 should exist in the apk.");
								data = ZipHelper.ReadFileFromZip (zipFile, $"lib/arm64-v8a/lib{proj.ProjectName}.so");
								Assert.IsNotNull (data, $"lib{proj.ProjectName}.so for arm64-v8a should exist in the apk.");
							}
						}
					}
				}
			}
		}

		[Test]
		public void BuildWithNativeLibraryUnknownAbi ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				OtherBuildItems = {
					new AndroidItem.AndroidNativeLibrary ("not-a-real-abi\\libtest.so") {
						BinaryContent = () => new byte[10],
					},
				}
			};
			proj.SetRuntime (runtime);

			var supportedAbis = runtime switch {
				AndroidRuntime.MonoVM    => new [] {"armeabi-v7a", "x86"},
				AndroidRuntime.CoreCLR   => new [] {"arm64-v8a", "x86_64"},
				AndroidRuntime.NativeAOT => new [] {"arm64-v8a", "x86_64"},
				_                        => throw new NotSupportedException ($"Unsupported runtime '{runtime}'")
			};
			proj.SetRuntimeIdentifiers (supportedAbis);

			using (var builder = CreateApkBuilder ()) {
				builder.ThrowOnBuildFailure = false;
				Assert.IsFalse (builder.Build (proj), "Build should have failed.");
				Assert.IsTrue (StringAssertEx.ContainsText (builder.LastBuildOutput, $"error XA4301: Cannot determine ABI of native library 'not-a-real-abi{Path.DirectorySeparatorChar}libtest.so'. Move this file to a directory with a valid Android ABI name such as 'libs/armeabi-v7a/'."),
					"error about libtest.so should have been raised");
			}
		}

		[Test]
		public void BuildWithExternalJavaLibrary ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			var binding = new XamarinAndroidBindingProject {
				IsRelease = isRelease,
				ProjectName = "BuildWithExternalJavaLibraryBinding",
				AndroidClassParser = "class-parse",
			};
			binding.SetRuntime (runtime);
			using (var bbuilder = CreateDllBuilder (Path.Combine (path, "BuildWithExternalJavaLibraryBinding"))) {
				string multidex_jar = Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "android-support-multidex.jar");
				binding.Jars.Add (new AndroidItem.InputJar (() => multidex_jar));

				Assert.IsTrue (bbuilder.Build (binding), "Binding build should succeed.");
				var proj = new XamarinAndroidApplicationProject {
					IsRelease = isRelease,
					References = { new BuildItem ("ProjectReference", "..\\BuildWithExternalJavaLibraryBinding\\BuildWithExternalJavaLibraryBinding.csproj"), },
					OtherBuildItems = { new BuildItem ("AndroidExternalJavaLibrary", multidex_jar) },
					Sources = {
						new BuildItem ("Compile", "Foo.cs") {
							TextContent = () => "public class Foo { public void X () { new Android.Support.Multidex.MultiDexApplication (); } }"
						}
					},
				};
				proj.SetRuntime (runtime);
				using (var builder = CreateApkBuilder (Path.Combine (path, "BuildWithExternalJavaLibrary"))) {
					Assert.IsTrue (builder.Build (proj), "App build should succeed");
				}
			}
		}

		[Test]
		public void AndroidLibraryProjectsZipWithOddPaths ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Imports.Add (new Import ("foo.props") {
				TextContent = () => $@"
					<Project>
					  <PropertyGroup>
						<IntermediateOutputPath>$(MSBuildThisFileDirectory)../{TestName}/obj/$(Configuration)/foo/</IntermediateOutputPath>
					  </PropertyGroup>
					</Project>"
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\foo.xml") {
				TextContent = () => @"<?xml version=""1.0"" encoding=""utf-8""?><resources><string name=""foo"">bar</string></resources>",
			});
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

				var zipFile = Path.Combine (Root, b.ProjectDirectory, b.Output.OutputPath, $"{proj.ProjectName}.aar");
				FileAssert.Exists (zipFile);
				using (var zip = ZipHelper.OpenZip (zipFile)) {
					Assert.IsNotNull (zip.GetEntry ("res/values/foo.xml"), $"{zipFile} should contain a res/values/foo.xml entry");
				}
			}
		}

		[TestCase ("llvm-ir", AndroidRuntime.CoreCLR)]
		[TestCase ("trimmable", AndroidRuntime.CoreCLR)]
		[TestCase ("trimmable", AndroidRuntime.NativeAOT)]
		public void DuplicateJCWNames (string typemapImplementation, AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var source1 = """
				namespace Library1;

				[Android.Runtime.Register ("examplelib.DuplicatePeer")]
				public class FirstPeer : Java.Lang.Object
				{
					public FirstPeer (int value)
					{
					}
				}
				""";
			var source2 = """
				namespace Library2;

				[Android.Runtime.Register ("examplelib.DuplicatePeer")]
				public class SecondPeer : Java.Lang.Object
				{
					public SecondPeer (string value)
					{
					}
				}
				""";
			var library1 = new XamarinAndroidLibraryProject () {
				IsRelease = isRelease,
				ProjectName = "Library1",
				Sources = {
					new BuildItem.Source ("FirstPeer.cs") {
						TextContent = () => source1
					}
				}
			};
			library1.SetRuntime (runtime);
			var library2 = new XamarinAndroidLibraryProject () {
				IsRelease = isRelease,
				ProjectName = "Library2",
				Sources = {
					new BuildItem.Source ("SecondPeer.cs") {
						TextContent = () => source2
					}
				}
			};
			library2.SetRuntime (runtime);
			var app = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "App1",
				References = {
					new BuildItem ("ProjectReference", "..\\Library1\\Library1.csproj"),
					new BuildItem ("ProjectReference", "..\\Library2\\Library2.csproj")
				},
			};
			app.SetRuntime (runtime);
			app.SetProperty ("AndroidTypeMapImplementation", typemapImplementation);
			var projectPath = Path.Combine ("temp", $"{TestName}_{Guid.NewGuid ():N}");
			using var lib1b = CreateDllBuilder (Path.Combine (projectPath, library1.ProjectName), cleanupAfterSuccessfulBuild: false);
			using var lib2b = CreateDllBuilder (Path.Combine (projectPath, library2.ProjectName), cleanupAfterSuccessfulBuild: false);

			Assert.IsTrue (lib1b.Build (library1), "Build of Library1 should have succeeded");
			Assert.IsTrue (lib2b.Build (library2), "Build of Library2 should have succeeded");

			using var appb = CreateApkBuilder (Path.Combine (projectPath, app.ProjectName), cleanupAfterSuccessfulBuild: false);
			appb.ThrowOnBuildFailure = false;
			Assert.IsFalse (appb.Build (app), "Build of App1 should have failed");
var errors = appb.LastBuildOutput.Where (x => x.Contains ("error XA4215")).ToList ();
Assert.IsNotEmpty (errors, "Error should be XA4215");
			StringAssertEx.Contains ("examplelib.DuplicatePeer", errors, "Error should mention the conflicting Java type name");
			StringAssertEx.Contains ("Library1.FirstPeer", errors, "Error should mention the first conflicting managed type");
			StringAssertEx.Contains ("Library2.SecondPeer", errors, "Error should mention the second conflicting managed type");
			Assert.IsFalse (appb.LastBuildOutput.Any (x => x.Contains ("warning XA4214")),
				"Distinct managed type names should not produce XA4214.");

			var acwMapFile = appb.Output.GetIntermediaryPath ("acw-map.txt");
			if (typemapImplementation == "llvm-ir") {
				var javaFile = appb.Output.GetIntermediaryPath (Path.Combine ("android", "src", "examplelib", "DuplicatePeer.java"));
				FileAssert.Exists (javaFile, "llvm-ir generates JCW sources before XA4215 is detected.");
				FileAssert.DoesNotExist (acwMapFile, "llvm-ir should not write an ambiguous acw-map.");
			} else {
				var typemapDirectory = appb.Output.GetIntermediaryPath ("typemap");
				var javaFile = Path.Combine (typemapDirectory, "java", "examplelib", "DuplicatePeer.java");
				FileAssert.DoesNotExist (javaFile, "A failed trimmable typemap build should not write an ambiguous JCW source.");
				FileAssert.DoesNotExist (acwMapFile, "A failed trimmable typemap build should not write an ambiguous acw-map.");
				if (Directory.Exists (typemapDirectory)) {
					Assert.IsEmpty (Directory.GetFiles (typemapDirectory, "*.dll"),
						"A failed trimmable typemap build should not write typemap assemblies.");
				}
			}
		}

		[Test]
		public void DuplicateManagedNames ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			// TODO: NativeAOT should warn about the duplicate types
			if (runtime == AndroidRuntime.NativeAOT) {
				Assert.Ignore ("NativeAOT doesn't warn about the duplicate managed types");
			}

			var source = @"public class EmptyClass : Java.Lang.Object { }";
			var library1 = new XamarinAndroidLibraryProject () {
				IsRelease = isRelease,
				ProjectName = "Library1",
				Sources = {
					new BuildItem.Source ("EmptyClass.cs") {
						TextContent = () => source
					}
				}
			};
			library1.SetRuntime (runtime);
			var library2 = new XamarinAndroidLibraryProject () {
				IsRelease = isRelease,
				ProjectName = "Library2",
				Sources = {
					new BuildItem.Source ("EmptyClass.cs") {
						TextContent = () => source
					}
				}
			};
			library2.SetRuntime (runtime);
			var app = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "App1",
				References = {
					new BuildItem ("ProjectReference", "..\\Library1\\Library1.csproj"),
					new BuildItem ("ProjectReference", "..\\Library2\\Library2.csproj")
				},
			};
			app.SetRuntime (runtime);
			var projectPath = Path.Combine ("temp", TestName);
			using var lib1b = CreateDllBuilder (Path.Combine (projectPath, library1.ProjectName), cleanupAfterSuccessfulBuild: false);
			using var lib2b = CreateDllBuilder (Path.Combine (projectPath, library2.ProjectName), cleanupAfterSuccessfulBuild: false);

			Assert.IsTrue (lib1b.Build (library1), "Build of Library1 should have succeeded");
			Assert.IsTrue (lib2b.Build (library2), "Build of Library2 should have succeeded");

			using var appb = CreateApkBuilder (Path.Combine (projectPath, app.ProjectName));
			appb.ThrowOnBuildFailure = false;
			Assert.IsTrue (appb.Build (app), "Build of App1 should have succeeded");
			IEnumerable<string> warnings = appb.LastBuildOutput.Where (x => x.Contains ("warning XA4214"));
			Assert.NotNull (warnings, "Warning should be XA4214");
			StringAssertEx.Contains ("EmptyClass", warnings, "Warning should mention the conflicting type name");
			StringAssertEx.Contains ("Library1", warnings, "Warning should mention all of the assemblies with conflicts");
			StringAssertEx.Contains ("Library2", warnings, "Warning should mention all of the assemblies with conflicts");
		}

		[Test]
		public void LibraryProjectsShouldSkipGetPrimaryCpuAbi ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			const string target = "_GetPrimaryCpuAbi";
			var proj = new XamarinAndroidLibraryProject ();
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				Assert.IsTrue (b.Output.IsTargetSkipped (target, defaultIfNotUsed: true), $"`{target}` should be skipped!");
			}
		}

		[Test]
		public void LayoutOnlyViewFromClassLibrarySurvivesTrimming ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var lib = new XamarinAndroidLibraryProject {
				IsRelease = true,
				ProjectName = "ViewLibrary",
			};
			lib.SetProperty ("IsTrimmable", "true");
			lib.Sources.Add (new BuildItem.Source ("Views.cs") {
				TextContent = () => """
					using Android.Content;
					using Android.Util;
					using Android.Runtime;
					using Android.Views;
					using Java.Interop;

					namespace ViewLibrary;

					[AttributeUsage (AttributeTargets.Class)]
					public sealed class CustomJniNameAttribute : Attribute, IJniNameProviderAttribute
					{
						public CustomJniNameAttribute (string name) => Name = name;
						public string Name { get; }
					}

					public class LayoutOnlyView : View
					{
						public LayoutOnlyView (Context context, IAttributeSet attributes) : base (context, attributes) { }
					}

					public class ViewElementOnlyView : View
					{
						public ViewElementOnlyView (Context context, IAttributeSet attributes) : base (context, attributes) { }
					}

					[CustomJniName ("com/example/CustomAttributeNamedView")]
					public class CustomAttributeNamedView : View
					{
						public CustomAttributeNamedView (Context context, IAttributeSet attributes) : base (context, attributes) { }
					}

					public class UnusedView : View
					{
						public UnusedView (Context context, IAttributeSet attributes) : base (context, attributes) { }
					}

					[Register ("com/example/RegisteredLayoutOnlyView")]
					public class RegisteredLayoutOnlyView : View
					{
						public RegisteredLayoutOnlyView (Context context, IAttributeSet attributes) : base (context, attributes) { }
					}

					public class CompatLayoutOnlyView : View
					{
						public CompatLayoutOnlyView (Context context, IAttributeSet attributes) : base (context, attributes) { }
					}

					public class Outer
					{
						public class NestedLayoutOnlyView : View
						{
							public NestedLayoutOnlyView (Context context, IAttributeSet attributes) : base (context, attributes) { }
						}
					}

					[Register ("com/example/JavaOnlyView", DoNotGenerateAcw = true)]
					public class JavaOnlyView : View
					{
						public JavaOnlyView (Context context, IAttributeSet attributes) : base (context, attributes) { }
					}

					[Android.App.Activity (Name = "com.example.HostActivity", ConfigurationChanges = Android.Content.PM.ConfigChanges.Orientation)]
					public class HostActivity : Android.App.Activity
					{
						public class NestedView : View
						{
							public NestedView (Context context, IAttributeSet attributes) : base (context, attributes) { }
						}
					}
					""",
			});

			// Fragments do not need a direct reference to Java.Lang.Object or IAttributeSet.
			var fragmentLib = new XamarinAndroidLibraryProject {
				IsRelease = true,
				ProjectName = "FragmentLibrary",
			};
			fragmentLib.SetProperty ("IsTrimmable", "true");
			fragmentLib.Sources.Add (new BuildItem.Source ("Fragments.cs") {
				TextContent = () => """
					namespace FragmentLibrary;

					public class LayoutOnlyFragment : Android.App.Fragment
					{
					}

					public class Outer
					{
						public class NestedFragment : Android.App.Fragment
						{
						}
					}
					""",
			});

			var shadowFragmentLib = new XamarinAndroidLibraryProject {
				IsRelease = true,
				ProjectName = "ShadowFragmentLibrary",
			};
			shadowFragmentLib.SetProperty ("IsTrimmable", "true");
			shadowFragmentLib.Sources.Add (new BuildItem.Source ("Fragments.cs") {
				TextContent = () => """
					namespace FragmentLibrary;

					public class Outer
					{
						public class NestedFragment : Android.App.Fragment
						{
						}
					}
					""",
			});

			// Default items let the test delete a layout without changing the project file.
			var app = new XamarinAndroidApplicationProject {
				IsRelease = true,
				EnableDefaultItems = true,
			};
			app.SetRuntime (AndroidRuntime.CoreCLR);
			app.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			app.SetProperty ("AndroidPackageFormat", "apk");
			app.SetProperty ("AndroidTypeMapImplementation", "llvm-ir");
			app.SetProperty ("PublishReadyToRun", "false");
			app.References.Add (new BuildItem.ProjectReference ($"..\\{lib.ProjectName}\\{lib.ProjectName}.csproj", lib.ProjectName, lib.ProjectGuid));
			app.References.Add (new BuildItem.ProjectReference ($"..\\{fragmentLib.ProjectName}\\{fragmentLib.ProjectName}.csproj", fragmentLib.ProjectName, fragmentLib.ProjectGuid));
			app.References.Add (new BuildItem.ProjectReference ($"..\\{shadowFragmentLib.ProjectName}\\{shadowFragmentLib.ProjectName}.csproj", shadowFragmentLib.ProjectName, shadowFragmentLib.ProjectGuid));
			var fragmentLayout = new AndroidItem.AndroidResource ("Resources\\layout\\fragments.xml") {
				TextContent = () => """
					<?xml version="1.0" encoding="utf-8"?>
					<LinearLayout xmlns:android="http://schemas.android.com/apk/res/android"
						android:layout_width="match_parent"
						android:layout_height="match_parent">
						<fragment
							class="FragmentLibrary.LayoutOnlyFragment"
							android:layout_width="match_parent"
							android:layout_height="wrap_content" />
						<fragment
							android:name="FragmentLibrary.Outer+NestedFragment, FragmentLibrary"
							android:layout_width="match_parent"
							android:layout_height="wrap_content" />
					</LinearLayout>
					""",
			};
			app.AndroidResources.Add (fragmentLayout);
			var layoutWithoutViews = app.LayoutMain;

			var path = Path.Combine ("temp", TestName);
			using var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName));
			using var fragmentLibBuilder = CreateDllBuilder (Path.Combine (path, fragmentLib.ProjectName));
			using var shadowFragmentLibBuilder = CreateDllBuilder (Path.Combine (path, shadowFragmentLib.ProjectName));
			using var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName));
			Assert.IsTrue (libBuilder.Build (lib), "View library build should have succeeded.");
			Assert.IsTrue (fragmentLibBuilder.Build (fragmentLib), "Fragment library build should have succeeded.");
			Assert.IsTrue (shadowFragmentLibBuilder.Build (shadowFragmentLib), "Shadow fragment library build should have succeeded.");
			Assert.IsTrue (appBuilder.Build (app), "App build without layout-only views should have succeeded.");

			var viewLibPath = appBuilder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "linked", $"{lib.ProjectName}.dll"));
			var fragmentLibPath = appBuilder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "linked", $"{fragmentLib.ProjectName}.dll"));
			var shadowFragmentLibPath = appBuilder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "linked", $"{shadowFragmentLib.ProjectName}.dll"));
			Assert.IsFalse (File.Exists (viewLibPath), "The view library should be trimmed when layout XML names none of its types.");
			FileAssert.Exists (fragmentLibPath, "The fragment library referenced only by layout XML should survive trimming.");
			Assert.IsFalse (File.Exists (shadowFragmentLibPath), "The assembly-qualified fragment reference should not preserve the same-named type from another assembly.");
			Assert.IsFalse (appBuilder.Output.IsTargetSkipped ("_RunILLink"), "The linker should run on the initial build.");
			using (var assembly = AssemblyDefinition.ReadAssembly (fragmentLibPath)) {
				AssertHasConstructor (assembly, "FragmentLibrary.LayoutOnlyFragment");
				AssertHasConstructor (assembly, "FragmentLibrary.Outer/NestedFragment");
			}

			app.LayoutMain = layoutWithoutViews.Replace ("</LinearLayout>", """
				<ViewLibrary.LayoutOnlyView
					android:layout_width="match_parent"
					android:layout_height="wrap_content" />
				<com.example.RegisteredLayoutOnlyView
					android:layout_width="match_parent"
					android:layout_height="wrap_content" />
				<viewlibrary.CompatLayoutOnlyView
					android:layout_width="match_parent"
					android:layout_height="wrap_content" />
				<view
					class="ViewLibrary.ViewElementOnlyView"
					android:layout_width="match_parent"
					android:layout_height="wrap_content" />
				<com.example.CustomAttributeNamedView
					android:layout_width="match_parent"
					android:layout_height="wrap_content" />
				<ViewLibrary.Outer.NestedLayoutOnlyView
					android:layout_width="match_parent"
					android:layout_height="wrap_content" />
				<com.example.JavaOnlyView
					android:layout_width="match_parent"
					android:layout_height="wrap_content" />
				<com.example.HostActivity_NestedView
					android:layout_width="match_parent"
					android:layout_height="wrap_content" />
				</LinearLayout>
				""");
			app.Touch ("Resources\\layout\\Main.axml");
			appBuilder.Save (app, doNotCleanupOnUpdate: true, saveProject: false);
			Assert.IsTrue (appBuilder.Build (app, doNotCleanupOnUpdate: true, saveProject: false), "App build after adding layout-only views should have succeeded.");
			Assert.IsFalse (appBuilder.Output.IsTargetSkipped ("_RunILLink"), "The linker should run after only the layout XML changes.");

			FileAssert.Exists (viewLibPath, "The view library referenced only by layout XML should survive trimming.");
			using (var assembly = AssemblyDefinition.ReadAssembly (viewLibPath)) {
				string [] attributeSetConstructor = ["Android.Content.Context", "Android.Util.IAttributeSet"];
				AssertHasConstructor (assembly, "ViewLibrary.LayoutOnlyView", attributeSetConstructor);
				AssertHasConstructor (assembly, "ViewLibrary.ViewElementOnlyView", attributeSetConstructor);
				AssertHasConstructor (assembly, "ViewLibrary.CustomAttributeNamedView", attributeSetConstructor);
				AssertHasConstructor (assembly, "ViewLibrary.RegisteredLayoutOnlyView", attributeSetConstructor);
				AssertHasConstructor (assembly, "ViewLibrary.CompatLayoutOnlyView", attributeSetConstructor);
				AssertHasConstructor (assembly, "ViewLibrary.Outer/NestedLayoutOnlyView", attributeSetConstructor);
				AssertHasConstructor (assembly, "ViewLibrary.HostActivity/NestedView", attributeSetConstructor);
				Assert.IsNull (assembly.MainModule.GetType ("ViewLibrary.JavaOnlyView"), "A view that does not generate a Java peer should still be trimmed.");
				Assert.IsNull (assembly.MainModule.GetType ("ViewLibrary.UnusedView"), "An unused view should still be trimmed.");
			}
			var javaDirectory = appBuilder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "android", "src"));
			Assert.IsNotEmpty (Directory.GetFiles (javaDirectory, "LayoutOnlyView.java", SearchOption.AllDirectories));
			Assert.IsNotEmpty (Directory.GetFiles (javaDirectory, "RegisteredLayoutOnlyView.java", SearchOption.AllDirectories));
			Assert.IsNotEmpty (Directory.GetFiles (javaDirectory, "LayoutOnlyFragment.java", SearchOption.AllDirectories));

			Assert.IsTrue (appBuilder.Build (app, doNotCleanupOnUpdate: true, saveProject: false), "Unchanged app build should have succeeded.");
			appBuilder.Output.AssertTargetIsSkipped ("_RunILLink");

			fragmentLayout.Deleted = true;
			appBuilder.Save (app, doNotCleanupOnUpdate: true, saveProject: false);
			Assert.IsTrue (appBuilder.Build (app, doNotCleanupOnUpdate: true, saveProject: false), "App build after deleting the fragment layout should have succeeded.");
			Assert.IsFalse (File.Exists (fragmentLibPath), "The fragment library should be trimmed after its only layout is deleted.");
			FileAssert.Exists (viewLibPath, "The view library should survive while layout XML still names its views.");

			app.LayoutMain = layoutWithoutViews;
			app.Touch ("Resources\\layout\\Main.axml");
			appBuilder.Save (app, doNotCleanupOnUpdate: true, saveProject: false);
			Assert.IsTrue (appBuilder.Build (app, doNotCleanupOnUpdate: true, saveProject: false), "App build after removing layout-only views should have succeeded.");
			Assert.IsFalse (appBuilder.Output.IsTargetSkipped ("_RunILLink"), "The linker should run after layout-only views are removed.");
			Assert.IsFalse (File.Exists (viewLibPath), "The view library should be trimmed when layout XML no longer names its views.");

			static void AssertHasConstructor (AssemblyDefinition assembly, string typeName, params string [] parameterTypes)
			{
				var type = assembly.MainModule.GetType (typeName);
				Assert.IsNotNull (type, $"`{typeName}` should survive trimming.");
				Assert.IsTrue (type.Methods.Any (m => m.IsConstructor && !m.IsStatic &&
					m.Parameters.Select (p => p.ParameterType.FullName).SequenceEqual (parameterTypes)),
					$"The `{typeName}` constructor used by layout inflation should survive trimming.");
			}
		}

		[Test]
		public void AllResourcesInClassLibrary ([Values] bool useDesignerAssembly, [Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var path = Path.Combine ("temp", TestName);

			// Create a "library" with all the application stuff in it
			var lib = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "MyLibrary",
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => "public class Bar { }"
					},
				}
			};
			lib.SetRuntime (runtime);
			lib.SetProperty ("AndroidApplication", "False");
			lib.SetProperty ("AndroidUseDesignerAssembly", useDesignerAssembly.ToString ());
			lib.RemoveProperty ("OutputType");
			lib.AndroidManifest = lib.AndroidManifest.
				Replace ("application android:label=\"${PROJECT_NAME}\"", "application android:label=\"com.test.foo\" ");

			// Create an "app" that is basically empty and references the library
			var app = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				ProjectName = "MyApp",
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "public class Foo : Bar { }"
					},
				},
				OtherBuildItems = {
					new BuildItem ("None", "Properties\\AndroidManifest.xml") {
						TextContent = () => lib.AndroidManifest,
					},
				}
			};
			app.SetRuntime (runtime);
			app.SetProperty ("AndroidUseDesignerAssembly", useDesignerAssembly.ToString ());
			app.AndroidResources.Clear (); // No Resources
			app.SetProperty (KnownProperties.OutputType, "Exe");
			app.References.Add (new BuildItem.ProjectReference ($"..\\{lib.ProjectName}\\{lib.ProjectName}.csproj", lib.ProjectName, lib.ProjectGuid));

			using var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName));
			using var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName));
			Assert.IsTrue (libBuilder.Build (lib), "library build should have succeeded.");
			Assert.IsTrue (appBuilder.Build (app), "app build should have succeeded.");

			var r_txt = Path.Combine (Root, appBuilder.ProjectDirectory, app.IntermediateOutputPath, "R.txt");
			FileAssert.Exists (r_txt);

			var resource_designer_cs = GetResourceDesignerPath (appBuilder, app);
			FileAssert.Exists (resource_designer_cs);
			var contents = GetResourceDesignerText (app, resource_designer_cs);
			Assert.AreNotEqual ("", contents);
		}

		[Test]
		[NonParallelizable] // fails on NuGet restore
		/// <summary>
		/// Reference https://bugzilla.xamarin.com/show_bug.cgi?id=29568
		/// </summary>
		public void BuildLibraryWhichUsesResources ([Values] bool isRelease, [Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidLibraryProject { IsRelease = isRelease };
			proj.SetRuntime (runtime);
			proj.PackageReferences.Add (KnownPackages.AndroidXAppCompat);
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\Styles.xml") {
				TextContent = () => @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
<resources>
	<style name=""AppTheme"" parent=""Theme.AppCompat.Light.NoActionBar"" />
</resources>"
			});
			proj.SetProperty ("AndroidResgenClass", "Resource");
			proj.SetProperty ("AndroidResgenFile", () => "Resources\\Resource.designer" + proj.Language.DefaultExtension);
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			}
		}

		[Test]
		public void AndroidXClassLibraryNoResources ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.AndroidResources.Clear ();
			proj.PackageReferences.Add (KnownPackages.AndroidXLegacySupportV4);
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			}
		}

		[Test]
		public void CheckContentBuildAction ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var metadata = "CopyToOutputDirectory=PreserveNewest";
			var path = Path.Combine ("temp", TestName);

			var lib = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				ProjectName = "Library1",
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => "public class Bar { }"
					},
				},
				OtherBuildItems = {
					new BuildItem.Content ("TestContent.txt") {
						TextContent = () => "Test Content from Library",
						MetadataValues = metadata,
					},
					new BuildItem.Content ("TestContent2.txt") {
						TextContent = () => "Content excluded from check",
						MetadataValues = "ExcludeFromContentCheck=true",
					}
				}
			};
			lib.SetRuntime (runtime);

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "App",
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "public class Foo : Bar { }"
					},
				},
				References = {
					new BuildItem ("ProjectReference", "..\\Library1\\Library1.csproj"),
				}
			};
			proj.SetRuntime (runtime);

			using var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName));
			using var appBuilder = CreateApkBuilder (Path.Combine (path, proj.ProjectName));
			Assert.IsTrue (libBuilder.Build (lib), "library should have built successfully");
			StringAssertEx.Contains ("TestContent.txt : warning XA0101: @(Content) build action is not supported", libBuilder.LastBuildOutput,
				"Build Output did not contain 'TestContent.txt : warning XA0101'.");

			proj.AndroidResources.Add (new BuildItem.Content ("TestContent.txt") {
				TextContent = () => "Test Content",
				MetadataValues = metadata,
			});
			proj.AndroidResources.Add (new BuildItem.Content ("TestContent1.txt") {
				TextContent = () => "Test Content 1",
				MetadataValues = metadata,
			});
			Assert.IsTrue (appBuilder.Build (proj), "app should have built successfully");
			StringAssertEx.Contains ("TestContent.txt : warning XA0101: @(Content) build action is not supported", appBuilder.LastBuildOutput,
				"Build Output did not contain 'TestContent.txt : warning XA0101'.");
			StringAssertEx.Contains ("TestContent1.txt : warning XA0101: @(Content) build action is not supported", appBuilder.LastBuildOutput,
				"Build Output did not contain 'TestContent1.txt : warning XA0101'.");
			// Ensure items excluded from check do not produce warnings.
			StringAssertEx.DoesNotContain ("TestContent2.txt : warning XA0101", libBuilder.LastBuildOutput,
				"Build Output contains 'TestContent2.txt : warning XA0101'.");
		}

		[TestCase (0, "normal")]
		[TestCase (2, "error")]
		[TestCase (2, "suppress")]
		public void ContentWarnings (int count, string mode)
		{
			var proj = new XamarinAndroidApplicationProject ();
			var files = Enumerable.Range (0, count).Select (i => $"content{i}.txt").ToArray ();
			foreach (string file in files) {
				proj.OtherBuildItems.Add (new BuildItem.Content (file) { TextContent = () => "Test content" });
			}
			if (mode == "error") {
				proj.SetProperty ("WarningsAsErrors", "XA0101");
			} else if (mode == "suppress") {
				proj.SetProperty ("NoWarn", "XA0101");
			}
			using var builder = CreateApkBuilder ();
			builder.Target = "_CheckForContent";
			builder.Verbosity = LoggerVerbosity.Detailed;
			builder.ThrowOnBuildFailure = false;
			Assert.AreEqual (mode != "error", builder.Build (proj));
			builder.AssertHasSomeWarnings (mode == "normal" ? (uint) count : 0);
			StringAssertEx.Contains ($" {(mode == "error" ? count : 0)} Error(s)", builder.LastBuildOutput);
			if (mode == "suppress") {
				StringAssertEx.DoesNotContain (": warning XA0101:", builder.LastBuildOutput);
				StringAssertEx.DoesNotContain (": error XA0101:", builder.LastBuildOutput);
				StringAssertEx.Contains ("@(Content) build action is not supported", builder.LastBuildOutput);
			} else {
				foreach (string file in files) {
					StringAssertEx.Contains ($"{file} : {(mode == "error" ? "error" : "warning")} XA0101: @(Content) build action is not supported", builder.LastBuildOutput);
				}
			}
			if (count == 0) {
				StringAssertEx.DoesNotContain ("Task \"AndroidWarning\"", builder.LastBuildOutput);
			}
		}

		[Test]
		public void ContentBuildActionForRazor ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var lib = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				Sdk = "Microsoft.NET.Sdk.Razor",
				EnableDefaultItems = true,
				PackageReferences = {
					new Package { Id = "Microsoft.AspNetCore.Components.Web", Version = "9.0.0" },
				},
				Sources = {
					new BuildItem.Content ("_Imports.razor") {
						TextContent = () => """
							@using System.Net.Http
							@using System.Net.Http.Json
							@using Microsoft.AspNetCore.Components.Forms
							@using Microsoft.AspNetCore.Components.Routing
							@using Microsoft.AspNetCore.Components.Web
							@using static Microsoft.AspNetCore.Components.Web.RenderMode
							@using Microsoft.AspNetCore.Components.Web.Virtualization
							@using Microsoft.JSInterop
						""",
					},
					new BuildItem.Content ("Pages/Hello.razor") {
						TextContent = () => """
							@page "/counter"
							<PageTitle>Counter</PageTitle>
							<h1>Counter</h1>
							<p role="status">Current count: @currentCount</p>
							<button class="btn btn-primary" @onclick="IncrementCount">Click me</button>
							@code {
								private int currentCount = 0;

								private void IncrementCount()
								{
									currentCount++;
								}
							}
						""",
					},
					new BuildItem.Content ("wwwroot/favicon.png") {
						BinaryContent = () => XamarinAndroidApplicationProject.icon_binary_mdpi,
					}
				}
			};
			lib.SetRuntime (runtime);
			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (lib), "library should have built successfully");
			b.AssertHasNoWarnings ();
		}

		// Combination of class libraries that triggered the problem:
		// error APT2144: invalid file path 'obj/Release/net8.0-android/lp/86.stamp'.
		[Test]
		public void ClassLibraryAarDependencies ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			var material = new Package { Id = "Xamarin.Google.Android.Material", Version = "1.9.0.1" };
			var libraryA = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				ProjectName = "LibraryA",
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => "public class Bar { }",
					},
				},
				PackageReferences = { material },
			};
			libraryA.SetRuntime (runtime);

			using var builderA = CreateDllBuilder (Path.Combine (path, libraryA.ProjectName));
			Assert.IsTrue (builderA.Build (libraryA), "Build should have succeeded.");

			var libraryB = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				ProjectName = "LibraryB",
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "public class Foo : Bar { }",
					}
				},
				PackageReferences = { material },
			};
			libraryB.SetRuntime (runtime);
			libraryB.AddReference (libraryA);
			using var builderB = CreateDllBuilder (Path.Combine (path, libraryB.ProjectName));
			Assert.IsTrue (builderB.Build (libraryB), "Build should have succeeded.");
		}

		[Test]
		public void DotNetLibraryAarChanges ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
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
			proj.Sources.Add (new AndroidItem.AndroidResource ("Resources\\raw\\foo.txt") {
				TextContent = () => "foo",
			});
			proj.Sources.Add (new AndroidItem.AndroidResource ("Resources\\raw\\bar.txt") {
				TextContent = () => "bar",
			});

			var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "first build should succeed");
			var aarPath = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{proj.ProjectName}.aar");
			FileAssert.Exists (aarPath);
			using (var aar = ZipHelper.OpenZip (aarPath)) {
				aar.AssertEntryContents (aarPath, "res/raw/foo.txt", contents: "foo");
				aar.AssertEntryContents (aarPath, "res/raw/bar.txt", contents: "bar");
			}

			// Change res/raw/bar.txt contents
			WaitFor (1000);
			var bar_txt = Path.Combine (Root, builder.ProjectDirectory, "Resources", "raw", "bar.txt");
			File.WriteAllText (bar_txt, contents: "baz");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "second build should succeed");
			FileAssert.Exists (aarPath);
			using (var aar = ZipHelper.OpenZip (aarPath)) {
				aar.AssertEntryContents (aarPath, "res/raw/foo.txt", contents: "foo");
				aar.AssertEntryContents (aarPath, "res/raw/bar.txt", contents: "baz");
			}

			// Delete res/raw/bar.txt
			File.Delete (bar_txt);
			proj.Sources.Remove (proj.Sources.Last ());
			Assert.IsTrue (builder.Build (proj), "third build should succeed");
			FileAssert.Exists (aarPath);
			using (var aar = ZipHelper.OpenZip (aarPath)) {
				aar.AssertEntryContents (aarPath, "res/raw/foo.txt", contents: "foo");
				aar.AssertDoesNotContainEntry (aarPath, "res/raw/bar.txt");
			}
		}

		/// <summary>
		/// Regression test for https://github.com/dotnet/android/issues/10858
		///
		/// When a solution has the structure:
		///   App (net11.0-android) → CoreLib (net11.0) → MultiTfmLib (net11.0;net11.0-android)
		///
		/// And MultiTfmLib contains Java-interop types (e.g. BroadcastReceiver) that only
		/// exist in the net11.0-android TFM, the build tasks must load the Android-TFM assembly
		/// and generate JCWs for those types. Previously, the net11.0 (non-Android) assembly
		/// could be loaded instead, causing FindJavaObjectsStep to report "Found 0 Java types"
		/// and producing empty .jlo.xml files.
		/// </summary>
		[Test]
		public void MultiTfmTransitiveReference ([Values (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: false)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			var dotnetVersion = XABuildConfig.LatestDotNetTargetFramework;

			// 1. Multi-TFM library (net11.0 + net11.0-android) with a BroadcastReceiver
			var multiTfmLib = new DotNetStandard {
				ProjectName = "MultiTfmLib",
				Sdk = "Microsoft.NET.Sdk",
				Sources = {
					new BuildItem.Source ("MyReceiver.cs") {
						TextContent = () =>
@"#if ANDROID
using Android.Content;

namespace MultiTfmLib
{
	public class MyReceiver : BroadcastReceiver
	{
		public override void OnReceive (Context? context, Intent? intent) { }
	}
}
#endif
"
					},
					new BuildItem.Source ("SharedClass.cs") {
						TextContent = () =>
@"namespace MultiTfmLib
{
	public class SharedClass
	{
		public string Name => ""Hello"";
	}
}
"
					},
				},
			};
			multiTfmLib.TargetFrameworks = $"{dotnetVersion};{dotnetVersion}-android";
			multiTfmLib.SetProperty ("Nullable", "enable");
			multiTfmLib.SetProperty ("AndroidGenerateResourceDesigner", "false");
			multiTfmLib.SetProperty ("SupportedOSPlatformVersion", "24",
				"$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'android'");
			if (runtime != AndroidRuntime.NativeAOT) {
				multiTfmLib.SetRuntime (runtime);
			}

			// 2. Non-Android library (net11.0 only) referencing the multi-TFM library
			var coreLib = new DotNetStandard {
				ProjectName = "CoreLib",
				Sdk = "Microsoft.NET.Sdk",
				Sources = {
					new BuildItem.Source ("CoreClass.cs") {
						TextContent = () =>
@"namespace CoreLib
{
	public class CoreClass
	{
		public MultiTfmLib.SharedClass Shared => new ();
	}
}
"
					},
				},
			};
			coreLib.TargetFramework = dotnetVersion;
			coreLib.AddReference (multiTfmLib);

			// 3. Android app that references CoreLib (NOT MultiTfmLib directly)
			var app = new XamarinAndroidApplicationProject {
				ProjectName = "MyApp",
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () =>
@"public class Usage
{
	public CoreLib.CoreClass Core => new ();
}
"
					},
				},
			};
			app.SetRuntime (runtime);
			app.AddReference (coreLib);

			using var multiTfmBuilder = CreateDllBuilder (Path.Combine (path, multiTfmLib.ProjectName));
			Assert.IsTrue (multiTfmBuilder.Build (multiTfmLib), $"{multiTfmLib.ProjectName} should build");

			using var coreBuilder = CreateDllBuilder (Path.Combine (path, coreLib.ProjectName));
			Assert.IsTrue (coreBuilder.Build (coreLib), $"{coreLib.ProjectName} should build");

			using var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName));
			Assert.IsTrue (appBuilder.Build (app), $"{app.ProjectName} should build");

			// Verify: MultiTfmLib.jlo.xml should NOT be empty (i.e. the assembly was scanned as an Android assembly)
			var jloXml = appBuilder.Output.GetIntermediaryPath (
				Path.Combine ("android", "assets", "arm64-v8a", "MultiTfmLib.jlo.xml"));
			FileAssert.Exists (jloXml);

			var jloXmlInfo = new FileInfo (jloXml);
			Assert.IsTrue (jloXmlInfo.Length > 0,
				"MultiTfmLib.jlo.xml should not be empty — the Android-TFM assembly was not loaded (wrong TFM loaded instead)");

			var jloContent = File.ReadAllText (jloXml);
			Assert.IsTrue (jloContent.Contains ("MyReceiver"),
				$"MultiTfmLib.jlo.xml should contain the MyReceiver JCW type, but got: {jloContent}");
		}

	}
}
