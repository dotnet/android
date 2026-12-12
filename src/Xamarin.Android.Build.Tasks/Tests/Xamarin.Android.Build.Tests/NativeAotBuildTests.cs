using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

using ELFSharp.ELF;
using ELFSharp.ELF.Sections;
using Microsoft.Android.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	/// <summary>
	/// Build tests for NativeAOT and native runtime packaging.
	/// </summary>
	[TestClass]
	[TestCategory ("Node-2")]
	public class NativeAotBuildTests : BaseTest
	{
		static readonly string [] ArmEhabiPersonalitySymbols = [
			"__aeabi_unwind_cpp_pr0",
			"__aeabi_unwind_cpp_pr1",
			"__aeabi_unwind_cpp_pr2",
		];

		static readonly string [] CPlusPlusArchiveNames = [
			"libc++_static.a",
			"libc++abi.a",
			"libunwind.a", // Android NDK archive, unrelated to the removed bundled libunwind.
		];

		[TestMethod]
		[DataRow ("armeabi-v7a")]
		[DataRow ("arm64-v8a")]
		[DataRow ("x86_64")]
		public void BuildCoreClrWithPrebuiltRuntime (string abi)
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers ([abi]);
			using var builder = CreateApkBuilder ();
			string missingNdk = Path.Combine (Root, "missing-ndk-for-prebuilt-coreclr");
			Assert.IsFalse (Directory.Exists (missingNdk));
			Assert.IsTrue (builder.Build (proj, parameters: ["AndroidNdkDirectory=" + missingNdk]),
				$"CoreCLR app build should succeed for {abi} without the Android NDK.");
			string packagePath = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, proj.PackageName + "-Signed.apk");
			Assert.IsTrue (File.Exists (packagePath), "An NDK-free CoreCLR build must produce a signed package.");
			using var package = ZipHelper.OpenZip (packagePath);
			package.AssertContainsEntry (packagePath, $"lib/{abi}/libbinary_blobs.so");
		}

		[TestMethod]
		public void CoreClrAppBundleIncludesMatchingNativeDebugSymbols ()
		{
			const string abi = "arm64-v8a";
			const string metadata = $"BUNDLE-METADATA/com.android.tools.build.debugsymbols/{abi}";
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers ([abi]);
			proj.SetProperty ("AndroidPackageFormat", "aab");
			proj.Imports.Add (new Import ("SeedDebugSymbols.targets") {
				TextContent = () => $"""
					<Project>
					  <Target Name="SeedDebugSymbols" BeforeTargets="_BuildApkEmbed" Condition=" '$(AndroidPackageNativeDebugSymbols)' == 'true' ">
					    <ItemGroup>
					      <TestDebugSymbols Include="symbol-fixtures/*.dbg" />
					    </ItemGroup>
					    <Copy SourceFiles="@(TestDebugSymbols)" DestinationFolder="$(IntermediateOutputPath)native-debug-symbols/{abi}" />
					  </Target>
					</Project>
					""",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "The CoreCLR AAB build should succeed without symbols.");
			string bundle = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.aab");
			using (var archive = ZipHelper.OpenZip (bundle)) {
				foreach (string name in new [] { "libcoreclr.so", "libclrjit.so", "libmonodroid.so" })
					Assert.IsNull (archive.GetEntry ($"BUNDLE-METADATA/com.android.tools.build.debugsymbols/{abi}/{name}.dbg"),
						$"CoreCLR should omit '{name}.dbg' when AndroidPackageNativeDebugSymbols is blank.");
			}
			string fixtures = Path.Combine (Root, builder.ProjectDirectory, "symbol-fixtures");
			Directory.CreateDirectory (fixtures);

			string debugInfo = Path.Combine (fixtures, "debug-info");
			File.WriteAllBytes (debugInfo, [0]);
			string [] runtimeLibraries = ["libcoreclr.so", "libclrjit.so"];
			using (var archive = ZipHelper.OpenZip (bundle)) {
				foreach (string name in runtimeLibraries) {
					byte [] library = ZipHelper.ReadFileFromZip (archive, $"base/lib/{abi}/{name}");
					Assert.IsNotNull (library, $"The bundle must contain '{name}'.");
					// Use the bundled ELF's build ID to seed the cache without a symbol server.
					string input = Path.Combine (fixtures, name);
					File.WriteAllBytes (input, library);
					NativeToolTestHelper.Run ("llvm-objcopy", $"--add-section=.debug_info={debugInfo}", input, Path.Combine (fixtures, name + ".dbg"));
				}
			}

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false, parameters: ["AndroidPackageNativeDebugSymbols=true"]),
				"The CoreCLR AAB should build with the local symbol files.");
			string [] libraries = ["libmonodroid.so", .. runtimeLibraries];
			using (var archive = ZipHelper.OpenZip (bundle)) {
				foreach (string name in libraries) {
					Assert.AreSequenceEqual (
						GetBuildId (ZipHelper.ReadFileFromZip (archive, $"base/lib/{abi}/{name}"), name),
						GetBuildId (ZipHelper.ReadFileFromZip (archive, $"{metadata}/{name}.dbg"), name + ".dbg"),
						$"The debug symbols must match the bundled '{name}'.");
				}
			}

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false, parameters: ["AndroidPackageNativeDebugSymbols=false"]),
				"Disabling bundle symbol packaging should not prevent the build.");
			using (var archive = ZipHelper.OpenZip (bundle)) {
				foreach (string name in libraries)
					Assert.IsNull (archive.GetEntry ($"{metadata}/{name}.dbg"), $"Disabling symbol packaging must remove '{name}.dbg'.");
			}

			static byte [] GetBuildId (byte []? bytes, string entry)
			{
				Assert.IsNotNull (bytes, $"The bundle must contain '{entry}'.");
				using var stream = new MemoryStream (bytes);
				using IELF elf = ELFReader.Load (stream, shouldOwnStream: false);
				Assert.IsTrue (elf.TryGetSection (".note.gnu.build-id", out var section), $"'{entry}' must have a build ID.");
				var note = section as INoteSection;
				Assert.IsNotNull (note, $"'{entry}' must have a GNU build ID note.");
				Assert.IsNotEmpty (note.Description, $"'{entry}' must have a nonempty build ID.");
				return note.Description;
			}
		}

		[TestMethod]
		public void CleanRemovesCoreClrDebugSymbolCache ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "CoreCLR app build should succeed.");

			string symbolDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath, "native-debug-symbols");
			string cachedSymbol = Path.Combine (symbolDirectory, "arm64-v8a", "libcoreclr.so.dbg");
			Directory.CreateDirectory (Path.GetDirectoryName (cachedSymbol) ?? throw new InvalidOperationException ("Missing cache directory."));
			File.WriteAllText (cachedSymbol, "partial symbol cache");

			Assert.IsTrue (builder.Clean (proj), "Clean should succeed.");
			Assert.IsFalse (Directory.Exists (symbolDirectory), "Clean should remove the CoreCLR debug symbol cache.");
		}

		[TestMethod]
		[DataRow ("armeabi-v7a")]
		[DataRow ("arm64-v8a")]
		[DataRow ("x86_64")]
		public void BuildNativeAotWithoutCPlusPlusArchives (string abi)
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);
			proj.SetRuntimeIdentifiers ([abi]);
			proj.SetProperty ("DebugSymbols", "false");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), $"NativeAOT build should succeed for {abi} without libc++ or libunwind.");

			string intermediateDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			string [] responseFiles = Directory.GetFiles (intermediateDirectory, "ld.*.rsp", SearchOption.AllDirectories);
			Assert.IsNotEmpty (responseFiles, "Native linker response files should be generated.");
			foreach (string responseFile in responseFiles) {
				string response = File.ReadAllText (responseFile);
				Assert.Contains ("libnaot-android.release-static-release.a", response, responseFile);
				Assert.Contains ("nativeaot-bootstrap.o", response, responseFile);
				Assert.Contains ("--undefined=NativeAOT_InitializeEnvironment", response, responseFile);
				Assert.Contains ("-init=NativeAOT_InitializeEnvironment", response, responseFile);
				Assert.DoesNotContain ("jni_init_funcs.", response, responseFile);
				Assert.DoesNotContain ("environment.", response, responseFile);
				foreach (string archiveName in CPlusPlusArchiveNames) {
					Assert.DoesNotContain (archiveName, response, responseFile);
				}
			}
			if (abi == "armeabi-v7a") {
				AssertArmEhabiSymbolsPromoted (builder, proj);
			}
			string nativeObject = Path.Combine (intermediateDirectory, MonoAndroidHelper.AbiToRid (abi), "native", proj.ProjectName + ".o");
			string llvmNm = Path.Combine (GetNdkToolchainDirectory (), "bin", TestEnvironment.IsWindows ? "llvm-nm.exe" : "llvm-nm");
			var (exitCode, standardOutput, standardError) = RunProcessWithExitCode (llvmNm, $"--undefined-only \"{nativeObject}\"");
			Assert.AreEqual (0, exitCode, $"llvm-nm failed:{Environment.NewLine}{standardError}");
			Assert.Contains ("U AndroidCryptoNative_InitLibraryOnLoad", standardOutput.Split ('\n').Select (line => line.Trim ()).ToArray (),
				"The managed JNI_OnLoad must retain a direct crypto initializer reference even without application crypto calls.");
			string applicationLibrary = Directory.GetFiles (
				Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath), $"lib{proj.ProjectName}.so", SearchOption.AllDirectories).Single ();
			string dynamic = NativeToolTestHelper.Run ("llvm-readelf", "--dynamic", applicationLibrary);
			Assert.Contains ("(INIT)", dynamic, "The fixed environment hook must survive as DT_INIT.");
			Assert.Contains ("(INIT_ARRAY)", dynamic, "NativeAOT's initialization array must remain intact.");
			Assert.DoesNotContain ("libbinary_blobs.so", dynamic, "NativeAOT data must not introduce a dynamic library dependency.");
			Assert.DoesNotContain ("libnaot-android", dynamic, "The NativeAOT host must be linked statically.");
			using var elf = NativeToolTestHelper.ReadElf (applicationLibrary);
			var exports = elf.RootElement [0].GetProperty ("DynamicSymbols").EnumerateArray ()
				.Select (entry => entry.GetProperty ("Symbol").GetProperty ("Name").GetProperty ("Name").GetString ()).ToArray ();
			Assert.DoesNotContain ("dotnet_android_nativeaot_bootstrap", exports);
			Assert.DoesNotContain ("dotnet_android_nativeaot_bootstrap_size", exports);
			Assert.DoesNotContain ("dotnet_android_nativeaot_remapping_data", exports);
			Assert.DoesNotContain ("dotnet_android_nativeaot_remapping_data_size", exports);
			Assert.DoesNotContain ("NativeAOT_InitializeEnvironment", exports);
			string definitions = NativeToolTestHelper.Run ("llvm-nm", "--demangle", "--defined-only",
				Path.ChangeExtension (applicationLibrary, ".dbg.so"));
			Assert.Contains ("BinaryBlobLoader::read_uncompressed(", definitions);
			Assert.DoesNotContain ("BinaryBlobLoader::decode(", definitions,
				"The NativeAOT host must not retain the CoreCLR blob decompression path.");
			Assert.DoesNotContain ("BinaryBlobLoader::load(", definitions);
			Assert.DoesNotContain ("BinaryBlobLoader::load_optional(", definitions);
			Assert.DoesNotContain ("OSBridge::", definitions);
		}

		[TestMethod]
		public void PublishNativeAotAppBundleIncludesDebugSymbolsCustomConfiguration ()
		{
			var proj = new XamarinAndroidApplicationProject (releaseConfigurationName: "Store") {
				IsRelease = true,
				ProjectName = "テスト\u2002Me",
				RootNamespace = "Test.Me",
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);
			string [] abis = ["arm64-v8a", "x86_64"];
			proj.SetRuntimeIdentifiers (abis);
			proj.SetProperty ("AndroidPackageFormat", "aab");
			proj.SetProperty ("DebugSymbols", "false");
			// Keep separate native symbols in this unoptimized configuration.
			proj.AndroidEnableFastDeployment = false;

			using var builder = CreateDllBuilder ();
			builder.Save (proj);
			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Publish (parameters: [$"Configuration={proj.Configuration}", "AndroidPackageNativeDebugSymbols="]),
				"NativeAOT AAB publish should succeed with a blank symbol setting.");
			string bundle = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, "publish", $"{proj.PackageName}-Signed.aab");
			Assert.IsTrue (File.Exists (bundle));
			string extractedDirectory = Path.Combine (Root, builder.ProjectDirectory, "nativeaot-debug-symbols");
			Directory.CreateDirectory (extractedDirectory);
			using var archive = ZipHelper.OpenZip (bundle);
			foreach (string abi in abis) {
				string libraryEntryName = $"base/lib/{abi}/lib{proj.ProjectName}.so";
				string symbolsEntryName = $"BUNDLE-METADATA/com.android.tools.build.debugsymbols/{abi}/lib{proj.ProjectName}.so.dbg";
				string library = Path.Combine (extractedDirectory, $"{abi}.so");
				string symbols = Path.Combine (extractedDirectory, $"{abi}.dbg.so");
				ExtractEntry (libraryEntryName, library);
				ExtractEntry (symbolsEntryName, symbols);
				Assert.AreEqual (GetBuildId (library), GetBuildId (symbols),
					$"NativeAOT debug symbols for {abi} must match the bundled application library.");
			}

			void ExtractEntry (string entryName, string path)
			{
				var entry = archive.GetEntry (entryName);
				Assert.IsNotNull (entry, $"The bundle must contain '{entryName}'.");
				using var source = entry.Open ();
				using var destination = File.Create (path);
				source.CopyTo (destination);
			}

			static string GetBuildId (string path)
			{
				string output = NativeToolTestHelper.Run ("llvm-readelf", "--notes", path);
				string buildIdLine = output.Split ('\n').Single (line => line.Contains ("Build ID:", StringComparison.Ordinal));
				return buildIdLine.Substring (buildIdLine.IndexOf ("Build ID:", StringComparison.Ordinal) + "Build ID:".Length).Trim ();
			}
		}

		[TestMethod]
		public void NativeAotAppBundleOmitsStaleDebugSymbolsWhenIncludingDebugSymbols ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);
			const string abi = "arm64-v8a";
			proj.SetRuntimeIdentifiers ([abi]);
			proj.SetProperty ("AndroidPackageFormat", "aab");
			proj.SetProperty ("DebugSymbols", "false");
			var directoryBuildTargets = proj.Imports.Single (import => import.Project () == "Directory.Build.targets");
			var originalTargets = directoryBuildTargets.TextContent;
			directoryBuildTargets.TextContent = () => originalTargets ().Replace ("</Project>", """
				  <PropertyGroup Condition=" '$(SetNativeAotSymbolsFalse)' == 'true' ">
				    <AndroidPackageNativeDebugSymbols>false</AndroidPackageNativeDebugSymbols>
				  </PropertyGroup>
				</Project>
				""");

			using var builder = CreateApkBuilder ();
			proj.Touch ("MainActivity.cs");
			builder.Save (proj, doNotCleanupOnUpdate: true, saveProject: false);
			Assert.IsTrue (builder.Build (proj), "First NativeAOT AAB build should succeed.");
			string bundle = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.aab");
			string symbolsEntryName = $"BUNDLE-METADATA/com.android.tools.build.debugsymbols/{abi}/lib{proj.ProjectName}.so.dbg";
			Assert.IsTrue (File.Exists (bundle));
			using (var archive = ZipHelper.OpenZip (bundle))
				Assert.IsNotNull (archive.GetEntry (symbolsEntryName), "The stripped build must include separate debug symbols.");

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, parameters: ["SetNativeAotSymbolsFalse=true"]),
				"Disabling bundle symbol packaging in Directory.Build.targets should not prevent the build.");
			using (var archive = ZipHelper.OpenZip (bundle))
				Assert.IsNull (archive.GetEntry (symbolsEntryName), "Disabling bundle symbol packaging in Directory.Build.targets must remove the symbol entry from an existing bundle.");

			// $(AndroidIncludeDebugSymbols) is computed; this keeps Optimize=true so NativeAOT stays selected.
			proj.SetProperty ("DebugSymbols", "true");
			proj.SetProperty ("DebugType", "");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Second NativeAOT AAB build should succeed.");
			using (var archive = ZipHelper.OpenZip (bundle))
				Assert.IsNull (archive.GetEntry (symbolsEntryName), "Stale separate debug symbols must not be packaged once the library is unstripped.");
		}

		[TestMethod]
		public void NativeAotIncludesRuntimeHostConfigurationOptionsFromTargets ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			proj.Imports.Add (new Import ("RuntimeHostConfigurationOption.targets") {
				TextContent = () => """
					<Project>
					  <ItemGroup>
					    <RuntimeHostConfigurationOption Include="TestOverride" Value="Original" />
					    <RuntimeHostConfigurationOption Include="TestRid" Value="$(RuntimeIdentifier)" />
					  </ItemGroup>
					  <Target Name="_AddTestRuntimeHostConfigurationOption" BeforeTargets="CoreCompile">
					    <ItemGroup>
					      <RuntimeHostConfigurationOption Include="TestVar" Value="A" />
					      <RuntimeHostConfigurationOption Remove="TestOverride" />
					      <RuntimeHostConfigurationOption Include="TestOverride" Value="Updated" />
					      <RuntimeHostConfigurationOption Remove="Microsoft.Android.Runtime.RuntimeFeature.GCBridgeLogging" />
					      <RuntimeHostConfigurationOption Include="TestFeature" Value="true" Trim="true" />
					    </ItemGroup>
					  </Target>
					</Project>
					""",
			});

			using var builder = CreateApkBuilder ();
			var parameters = new [] { "BuildingInsideVisualStudio=true" };
			Assert.IsTrue (builder.RunTarget (proj, "Build", parameters: parameters), "Build should have succeeded.");
			Assert.IsTrue (builder.RunTarget (proj, "SignAndroidPackage", doNotCleanupOnUpdate: true, parameters: parameters, saveProject: false), "SignAndroidPackage should have succeeded.");
			builder.Output.AssertTargetIsSkipped ("IlcCompile", defaultIfNotUsed: true);

			string intermediateDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			string responseFile = Directory.GetFiles (intermediateDirectory, "*.ilc.rsp", SearchOption.AllDirectories).Single ();
			var responseFileLines = File.ReadAllLines (responseFile);
			Assert.Contains ("--runtimeknob:TestVar=A", responseFileLines);
			Assert.Contains ("--runtimeknob:TestOverride=Updated", responseFileLines);
			Assert.DoesNotContain ("--runtimeknob:TestOverride=Original", responseFileLines);
			Assert.Contains ("--runtimeknob:TestRid=android-arm64", responseFileLines);
			Assert.DoesNotContain ("--runtimeknob:Microsoft.Android.Runtime.RuntimeFeature.GCBridgeLogging=false", responseFileLines);
			Assert.DoesNotContain ("--feature:Microsoft.Android.Runtime.RuntimeFeature.GCBridgeLogging=false", responseFileLines);
			Assert.Contains ("--runtimeknob:TestFeature=true", responseFileLines);
			Assert.Contains ("--feature:TestFeature=true", responseFileLines);
		}

		[TestMethod]
		[DoNotParallelize]
		public void BootstrapUpdatesForCommandLineFlavorChanges ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				PackageName = "com.xamarin.bootstraprename",
				MainActivity = """
					[Activity (Name = "my.app.MainActivity", MainLauncher = true, Process = ":secondary")]
					public class MainActivity : Activity
					{
						protected override void OnCreate (Bundle? bundle)
						{
							base.OnCreate (bundle);
					#if BOOTSTRAP_FIRST
							Android.Util.Log.Info ("BootstrapFlavor", "first:" + System.Environment.GetEnvironmentVariable ("BOOTSTRAP_TEST"));
					#else
							Android.Util.Log.Info ("BootstrapFlavor", "second:" + System.Environment.GetEnvironmentVariable ("BOOTSTRAP_TEST"));
					#endif
						}
					}
					""",
				OtherBuildItems = {
					new BuildItem ("None", "first-environment.txt") {
						TextContent = () => "BOOTSTRAP_TEST=first\ndebug.dotnet.max_grefc=1234",
					},
					new BuildItem ("None", "second-environment.txt") {
						TextContent = () => "BOOTSTRAP_TEST=second\ndebug.dotnet.max_grefc=5678",
						Timestamp = new DateTimeOffset (2000, 1, 1, 0, 0, 0, TimeSpan.Zero),
					},
				},
			};
			proj.Imports.Add (new Import ("BootstrapEnvironment.targets") {
				TextContent = () => """
					<Project>
					  <ItemGroup>
					    <AndroidEnvironment Include="first-environment.txt" Condition=" '$(_BootstrapEnvironmentFlavor)' == 'first' or '$(_BootstrapEnvironmentFlavor)' == 'forward' " />
					    <AndroidEnvironment Include="second-environment.txt"
					        Condition=" '$(_BootstrapEnvironmentFlavor)' == 'second' or '$(_BootstrapEnvironmentFlavor)' == 'forward' or '$(_BootstrapEnvironmentFlavor)' == 'reverse' " />
					    <AndroidEnvironment Include="first-environment.txt" Condition=" '$(_BootstrapEnvironmentFlavor)' == 'reverse' " />
					  </ItemGroup>
					</Project>
					""",
			});
			proj.SetRuntime (AndroidRuntime.NativeAOT);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			proj.SetProperty ("AndroidPackageFormat", "apk");

			using var builder = CreateApkBuilder ();
			string [] firstParameters = ["AssemblyName=BootstrapOriginal", "_BootstrapEnvironmentFlavor=first", "DefineConstants=BOOTSTRAP_FIRST"];
			string [] renamedParameters = ["AssemblyName=BootstrapRenamed", "_BootstrapEnvironmentFlavor=reverse", "DefineConstants=BOOTSTRAP_SECOND"];
			builder.Save (proj);
			string projectDirectory = Path.Combine (Root, builder.ProjectDirectory);
			string intermediate = Path.Combine (projectDirectory, proj.IntermediateOutputPath);
			string legacySource = Path.Combine (intermediate, "android", "src", "net", "dot", "jni", "nativeaot", "NativeAotEnvironmentVars.java");
			Directory.CreateDirectory (Path.GetDirectoryName (legacySource));
			File.WriteAllText (legacySource, """
				package net.dot.jni.nativeaot;
				public class NativeAotEnvironmentVars {
					static String[] envNames = { "REMOVED_APP_SETTING" };
					static String[] envValues = { "obsolete-value" };
				}
				""");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, parameters: firstParameters));
			builder.AutomaticNuGetRestore = false;

			string sourceFile = Path.Combine (intermediate, "android", "src", "net", "dot", "jni", "nativeaot", "JavaInteropRuntime.java");
			string environmentObject = Path.Combine (intermediate, "android-arm64", "native", "data", "nativeaot-bootstrap.o");
			Assert.IsFalse (File.Exists (legacySource), "Upgrading an existing intermediate directory must remove obsolete Java environment data.");
			Assert.IsFalse (DexUtils.ContainsClass ("Lnet/dot/jni/nativeaot/NativeAotEnvironmentVars;",
				Path.Combine (intermediate, "android", "bin", "classes.dex"), AndroidSdkPath),
				"The obsolete environment class must not remain in the application's DEX.");
			string [] inputs = [
				Path.Combine (projectDirectory, proj.ProjectFilePath),
				Path.Combine (projectDirectory, "BootstrapEnvironment.targets"),
				Path.Combine (projectDirectory, "first-environment.txt"),
				Path.Combine (projectDirectory, "second-environment.txt"),
				Path.Combine (intermediate, "AndroidManifest.xml"),
				Path.Combine (intermediate, "build.props"),
				Path.GetFullPath (Path.Combine (intermediate, "..", "project.assets.json")),
			];
			var inputTimestamps = inputs.Select (File.GetLastWriteTimeUtc).ToArray ();
			Assert.Contains ("NativeLibraryHelper.loadLibrary(\"BootstrapOriginal\", applicationInfo);", File.ReadAllText (sourceFile));
			string nativeObject = Path.Combine (intermediate, "android-arm64", "native", "BootstrapOriginal.o");
			byte [] nativeObjectHash = SHA256.HashData (File.ReadAllBytes (nativeObject));
			DateTime bootstrapSourceTimestamp = File.GetLastWriteTimeUtc (sourceFile);
			Assert.IsLessThan (File.GetLastWriteTimeUtc (environmentObject), File.GetLastWriteTimeUtc (inputs [3]),
				"The alternate environment file must predate the bootstrap outputs.");

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false, parameters: [
				"AssemblyName=BootstrapOriginal", "_BootstrapEnvironmentFlavor=second", "DefineConstants=BOOTSTRAP_SECOND",
			]));
			Assert.AreNotSequenceEqual (nativeObjectHash, SHA256.HashData (File.ReadAllBytes (nativeObject)), "The managed build flavor must recompile.");
			Assert.AreSequenceEqual (inputTimestamps, inputs.Select (File.GetLastWriteTimeUtc).ToArray (), "Selecting a pre-existing environment file must not change the other bootstrap inputs.");
			Assert.AreEqual ("second", EnvironmentHelper.ReadNativeAotEnvironmentVariables (intermediate) ["BOOTSTRAP_TEST"]);
			Assert.AreEqual ("5678", EnvironmentHelper.ReadNativeAotEnvironmentVariables (intermediate, systemProperties: true) ["debug.dotnet.max_grefc"]);
			builder.Output.AssertTargetIsNotSkipped ("_AndroidGenerateNativeAotBootstrapObject");
			builder.Output.AssertTargetIsSkipped ("_AndroidGenerateNativeAotBootstrapSources", defaultIfNotUsed: true);
			Assert.AreEqual (bootstrapSourceTimestamp, File.GetLastWriteTimeUtc (sourceFile), "Unchanged library/provider selection must not rewrite Java.");
			DateTime nativeObjectTimestamp = File.GetLastWriteTimeUtc (nativeObject);

			foreach (var (flavor, expectedValue) in new [] { ("forward", "second"), ("reverse", "first") }) {
				Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false, parameters: [
					"AssemblyName=BootstrapOriginal", "_BootstrapEnvironmentFlavor=" + flavor, "DefineConstants=BOOTSTRAP_SECOND",
				]));
				Assert.AreEqual (expectedValue, EnvironmentHelper.ReadNativeAotEnvironmentVariables (intermediate) ["BOOTSTRAP_TEST"]);
				string expectedProperty = expectedValue == "first" ? "1234" : "5678";
				Assert.AreEqual (expectedProperty, EnvironmentHelper.ReadNativeAotEnvironmentVariables (intermediate, systemProperties: true) ["debug.dotnet.max_grefc"]);
				Assert.AreSequenceEqual (inputTimestamps, inputs.Select (File.GetLastWriteTimeUtc).ToArray (), "Reordering pre-existing files must update override precedence without changing their timestamps.");
				builder.Output.AssertTargetIsNotSkipped ("_AndroidGenerateNativeAotBootstrapObject");
				builder.Output.AssertTargetIsSkipped ("_AndroidGenerateNativeAotBootstrapSources", defaultIfNotUsed: true);
				Assert.AreEqual (bootstrapSourceTimestamp, File.GetLastWriteTimeUtc (sourceFile), "Environment order must not regenerate Java.");
				Assert.AreEqual (nativeObjectTimestamp, File.GetLastWriteTimeUtc (nativeObject), "Environment order must not recompile managed ILC output.");
				builder.Output.AssertTargetIsSkipped ("_CompileToDalvik", defaultIfNotUsed: true);
			}

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, parameters: renamedParameters, saveProject: false));
			Assert.Contains ("NativeLibraryHelper.loadLibrary(\"BootstrapRenamed\", applicationInfo);", File.ReadAllText (sourceFile));
			builder.Output.AssertTargetIsNotSkipped ("_AndroidGenerateNativeAotBootstrapSources");
			Assert.AreSequenceEqual (inputTimestamps, inputs.Select (File.GetLastWriteTimeUtc).ToArray (), "The manifest, environment and project must stay unchanged during the command-line AssemblyName change.");

			string packagePath = Path.Combine (projectDirectory, proj.OutputPath, proj.PackageName + "-Signed.apk");
			using (var package = ZipHelper.OpenZip (packagePath)) {
				Assert.IsNotNull (package);
				package.AssertContainsEntry (packagePath, "lib/arm64-v8a/libBootstrapRenamed.so");
				package.AssertDoesNotContainEntry (packagePath, "lib/arm64-v8a/libBootstrapOriginal.so");
			}

			string fingerprint = Path.Combine (intermediate, "nativeaot-bootstrap.inputs");
			Assert.IsTrue (File.Exists (fingerprint));
			DateTime fingerprintTimestamp = File.GetLastWriteTimeUtc (fingerprint);
			DateTime sourceTimestamp = File.GetLastWriteTimeUtc (sourceFile);
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, parameters: renamedParameters, saveProject: false));
			builder.Output.AssertTargetIsSkipped ("_AndroidGenerateNativeAotBootstrapSources");
			Assert.AreEqual (fingerprintTimestamp, File.GetLastWriteTimeUtc (fingerprint));
			Assert.AreEqual (sourceTimestamp, File.GetLastWriteTimeUtc (sourceFile));

			string deviceTarget = Environment.GetEnvironmentVariable ("ADB_TARGET");
			if (!string.IsNullOrEmpty (deviceTarget)) {
				string sourceManifest = Path.Combine (projectDirectory, "Properties", "AndroidManifest.xml");
				string packageName = (string)XDocument.Load (sourceManifest).Root?.Attribute ("package");
				Assert.AreEqual (proj.PackageName, packageName);
				Console.Out.WriteLine ($"Installing fixture package '{packageName}' from '{sourceManifest}' to '{deviceTarget}'.");
				string [] deviceParameters = [.. renamedParameters, "AdbTarget=" + deviceTarget];
				Assert.IsTrue (builder.Install (proj, doNotCleanupOnUpdate: true, parameters: deviceParameters, saveProject: false));
				try {
					RunAdbCommand ("logcat -c");
					Assert.IsTrue (builder.RunTarget (proj, "Run", doNotCleanupOnUpdate: true, parameters: deviceParameters, saveProject: false));
					string startupLog = "";
					WaitFor (TimeSpan.FromSeconds (30), () => {
						startupLog = RunAdbCommand ("logcat -d -s BootstrapFlavor:I");
						return startupLog.Contains ("second:first", StringComparison.Ordinal);
					}, intervalInMS: 250);
					Assert.Contains ("second:first", startupLog,
						"The renamed app and secondary-process provider must read the selected bootstrap environment.");
				} finally {
					Assert.IsTrue (builder.RunTarget (proj, "Uninstall", doNotCleanupOnUpdate: true, parameters: deviceParameters, saveProject: false));
				}
			}

			Assert.IsTrue (builder.RunTarget (proj, "Clean", doNotCleanupOnUpdate: true, parameters: renamedParameters, saveProject: false));
			Assert.IsFalse (File.Exists (fingerprint));
		}

		[TestMethod]
		public void RestoreNativeAot_AndroidArmRuntimePack ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);
			proj.SetRuntimeIdentifiers (["armeabi-v7a"]);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (
				builder.RunTarget (proj, "Restore"),
				"Restore should succeed for android-arm."
			);

			var intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			var assets = File.ReadAllText (Path.Combine (intermediate, "..", "project.assets.json"));
			Assert.Contains (
				"\"Microsoft.NETCore.App.Runtime.NativeAOT.android-arm\"",
				assets,
				"Restore should select the android-arm NativeAOT runtime pack."
			);
			Assert.DoesNotContain (
				"\"Microsoft.NETCore.App.Runtime.NativeAOT.linux-bionic-arm\"",
				assets,
				"Restore should not fall back to the linux-bionic-arm NativeAOT runtime pack."
			);
		}

		[TestMethod]
		public void RestoreNativeAot_UsesSdkRuntimePackVersion ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (
				builder.RunTarget (proj, "Restore", parameters: [
					"MicrosoftNETCoreAppRefPackageVersion=0.0.0",
				]),
				"Restore should use the .NET SDK's NativeAOT runtime pack version."
			);

			var intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			using var assets = JsonDocument.Parse (File.ReadAllText (Path.Combine (intermediate, "..", "project.assets.json")));
			var runtimePacks = assets.RootElement
				.GetProperty ("project")
				.GetProperty ("frameworks")
				.EnumerateObject ()
				.SelectMany (framework => framework.Value.GetProperty ("downloadDependencies").EnumerateArray ())
				.Where (dependency => dependency.GetProperty ("name").GetString ()?.StartsWith ("Microsoft.NETCore.App.Runtime.NativeAOT.", StringComparison.Ordinal) == true)
				.ToArray ();
			Assert.IsNotEmpty (
				runtimePacks,
				"Restore should select a NativeAOT runtime pack."
			);
			foreach (var runtimePack in runtimePacks) {
				Assert.StartsWith ("Microsoft.NETCore.App.Runtime.NativeAOT.android-", runtimePack.GetProperty ("name").GetString (),
					"Restore should not select a host NativeAOT runtime pack.");
				Assert.AreNotEqual (
					"[0.0.0, 0.0.0]",
					runtimePack.GetProperty ("version").GetString (),
					"Restore should ignore MicrosoftNETCoreAppRefPackageVersion and use the SDK-selected NativeAOT runtime pack version."
				);
			}
		}

		[TestMethod]
		public void BuildNativeAot_WithoutNdk ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			proj.SetProperty ("_SkipNdkResolution", "true");

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), "NativeAOT must require an NDK.");
			StringAssertEx.Contains ("error XA5104:", builder.LastBuildOutput, "A missing NDK should produce XA5104.");
		}

		[TestMethod]
		[DataRow ("apk", false)]
		[DataRow ("aab", true)]
		public void BuildCoreClrWithNativeLibraryStripping (string packageFormat, bool isRelease)
		{
			string fixture = GetInstalledNativeRuntimeFile ("libnet-android.debug.so");
			byte [] original = File.ReadAllBytes (fixture);
			byte [] wrapper = Encoding.UTF8.GetBytes ("#!/system/bin/sh\nexec \"$@\"\n");
			const string nativeLibrary = "native/arm64-v8a/libstrip-input.so";
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new AndroidItem.AndroidNativeLibrary (nativeLibrary) {
						BinaryContent = () => original,
					},
					new AndroidItem.AndroidNativeLibrary ("arm64-wrap.sh") {
						BinaryContent = () => wrapper,
						MetadataValues = "Link=lib\\arm64-v8a\\wrap.sh",
					},
				},
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			proj.SetProperty ("AndroidPackageFormat", packageFormat);
			proj.SetProperty ("AndroidStripNativeLibraries", "true");
			proj.SetProperty ("AndroidIncludeWrapSh", "true");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), $"The {proj.Configuration} {packageFormat} build should strip native libraries using the NDK.");

			string package = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.{packageFormat}");
			string archivePath = $"{(packageFormat == "aab" ? "base/" : "")}lib/arm64-v8a/libstrip-input.so";
			byte [] stripped = ZipHelper.ReadFileFromZip (package, archivePath);
			Assert.IsNotNull (stripped, "The stripped native input should be packaged.");
			Assert.IsLessThan (original.Length, stripped.Length, "The packaged native library should be smaller after stripping.");
			Assert.AreSequenceEqual (wrapper, ZipHelper.ReadFileFromZip (package, $"{(packageFormat == "aab" ? "base/" : "")}lib/arm64-v8a/wrap.sh"), "Linked wrapper scripts must be packaged unchanged.");
			using (var stream = new MemoryStream (stripped)) {
				using IELF elf = ELFReader.Load (stream, shouldOwnStream: false);
				Assert.AreEqual (FileType.SharedObject, elf.Type);
				Assert.AreEqual (Machine.AArch64, elf.Machine);
				Assert.IsFalse (elf.Sections.Any (section => section.Type == SectionType.SymbolTable || section.Name == ".debug_info"));
				var symbols = (ISymbolTable)elf.GetSection (".dynsym");
				Assert.Contains ("JNI_OnLoad", symbols.Entries.Select (symbol => symbol.Name).ToArray (), "Stripping must preserve dynamic exports.");
			}
			string intermediateDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			string strippedLibrary = Path.Combine (intermediateDirectory, "android-arm64", "stripped", "libstrip-input.so");
			Assert.IsTrue (File.Exists (strippedLibrary));

			builder.BuildLogFile = "stripping-disabled.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false, parameters: [
				"AndroidStripNativeLibraries=false",
				"_SkipNdkResolution=true",
			]), "Disabling stripping should not require the NDK.");
			Assert.AreSequenceEqual (original, ZipHelper.ReadFileFromZip (package, archivePath), "Toggling stripping off must repackage the original.");

			builder.BuildLogFile = "stripping-enabled.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false, parameters: [
				"AndroidStripNativeLibraries=true",
				"_SkipNdkResolution=false",
			]), "Re-enabling stripping should use the NDK on an incremental build.");
			Assert.AreSequenceEqual (stripped, ZipHelper.ReadFileFromZip (package, archivePath), "Toggling stripping on must repackage the stripped copy.");
			Assert.AreSequenceEqual (original, File.ReadAllBytes (Path.Combine (Root, builder.ProjectDirectory, nativeLibrary)), "Stripping must not modify project inputs.");
			Assert.AreSequenceEqual (original, File.ReadAllBytes (fixture), "Stripping must not modify the installed native runtime.");

			Assert.IsTrue (builder.Clean (proj), "Clean should remove intermediate stripped libraries.");
			Assert.IsFalse (File.Exists (strippedLibrary));
		}

		[TestMethod]
		public void BuildCoreClrWithNativeLibraryStripping_FailsForInvalidLibrary ()
		{
			var proj = new XamarinAndroidApplicationProject {
				OtherBuildItems = {
					new AndroidItem.AndroidNativeLibrary ("native/arm64-v8a/libinvalid.so") {
						BinaryContent = () => [1, 2, 3, 4],
					},
				},
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			proj.SetProperty ("AndroidStripNativeLibraries", "true");

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), "A failed strip must fail packaging rather than use the original file.");
			StringAssertEx.Contains ("error XA0142:", builder.LastBuildOutput, "The failed native tool should produce XA0142.");
			StringAssertEx.Contains ("llvm-strip", builder.LastBuildOutput, "The failure should identify the NDK strip command.");
		}

		static string GetNdkToolchainDirectory ()
		{
			string hostTag = TestEnvironment.IsWindows ? "windows-x86_64" :
				TestEnvironment.IsMacOS ? "darwin-x86_64" : "linux-x86_64";
			return Path.Combine (AndroidNdkPath, "toolchains", "llvm", "prebuilt", hostTag);
		}

		static string GetInstalledNativeRuntimeFile (string fileName)
		{
			string file = Path.Combine (TestEnvironment.DotNetPreviewAndroidSdkDirectory, "native", "CoreCLR", "android-arm64", fileName);
			Assert.IsTrue (File.Exists (file), $"{file} should exist.");
			return file;
		}

		void AssertArmEhabiSymbolsPromoted (ProjectBuilder builder, XamarinAndroidApplicationProject proj)
		{
			string nativeDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath, "android-arm", "native");
			string runtimeArchive = Path.Combine (nativeDirectory, "libRuntime.WorkstationGC.arm-ehabi.a");
			Assert.IsTrue (File.Exists (runtimeArchive));

			string [] linkerResponseFiles = Directory.GetFiles (nativeDirectory, "ld.*.rsp");
			Assert.AreEqual (1, linkerResponseFiles.Length, "One native linker response file should be generated.");
			string linkerResponse = File.ReadAllText (linkerResponseFiles [0]);
			Assert.Contains ("libRuntime.WorkstationGC.arm-ehabi.a", linkerResponse);
			foreach (string archiveName in CPlusPlusArchiveNames) {
				Assert.DoesNotContain (archiveName, linkerResponse);
			}

			string llvmNm = Path.Combine (GetNdkToolchainDirectory (), "bin", TestEnvironment.IsWindows ? "llvm-nm.exe" : "llvm-nm");
			var (exitCode, standardOutput, standardError) = RunProcessWithExitCode (llvmNm, $"--defined-only \"{runtimeArchive}\"");
			Assert.AreEqual (0, exitCode, $"llvm-nm failed:{Environment.NewLine}{standardError}");
			foreach (string symbol in ArmEhabiPersonalitySymbols) {
				Assert.Contains ($" W {symbol}", standardOutput, $"{symbol} should be a weak global symbol.");
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.NativeAOT, "android-arm")]
		[DataRow (AndroidRuntime.NativeAOT, "android-arm64")]
		[DataRow (AndroidRuntime.NativeAOT, "android-x64")]
		[DataRow (AndroidRuntime.CoreCLR, "android-arm")]
		[DataRow (AndroidRuntime.CoreCLR, "android-arm64")]
		[DataRow (AndroidRuntime.CoreCLR, "android-x64")]
		public void SdkPackageDoesNotContainCPlusPlusArchives (AndroidRuntime runtime, string rid)
		{
			string nativeDirectory = Path.Combine (TestEnvironment.DotNetPreviewAndroidSdkDirectory, "native");
			string [] files = Directory.GetFiles (Path.Combine (nativeDirectory, runtime.ToString (), rid))
				.Concat (Directory.GetFiles (Path.Combine (nativeDirectory, rid)))
				.Select (Path.GetFileName)
				.ToArray ();
			foreach (string archiveName in CPlusPlusArchiveNames) {
				Assert.DoesNotContain (archiveName, files);
			}
			if (runtime == AndroidRuntime.NativeAOT) {
				foreach (string configuration in new [] { "debug", "release" }) {
					Assert.Contains ($"libnaot-android.{configuration}-static-{configuration}.a", files);
					Assert.DoesNotContain ($"libnaot-android.{configuration}.so", files);
				}
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.NativeAOT)]
		[DataRow (AndroidRuntime.CoreCLR)]
		public void CopyRuntimePackRemovesStaleNativeLibraries (AndroidRuntime runtime)
		{
			string outputDirectory = Path.Combine (Root, TestName);
			if (Directory.Exists (outputDirectory)) {
				Directory.Delete (outputDirectory, recursive: true);
			}
			Directory.CreateDirectory (outputDirectory);

			Version apiLevel = XABuildConfig.AndroidLatestStableApiLevel;
			string apiLevelName = apiLevel.Minor == 0 ? $"{apiLevel.Major}" : $"{apiLevel.Major}.{apiLevel.Minor}";
			string packVersion = "1.0.0-test";
			string packsRoot = Path.Combine (outputDirectory, "packs");
			string runtimeOutputPath = Path.Combine (outputDirectory, "runtime-output");
			var runtimeDirectories = new [] {
				(Rid: "android-arm", ClangArch: "arm"),
				(Rid: "android-arm64", ClangArch: "aarch64"),
				(Rid: "android-x64", ClangArch: "x86_64"),
			}.Select (entry => (
				entry.Rid,
				entry.ClangArch,
				Native: Path.Combine (packsRoot, $"Microsoft.Android.Runtime.{runtime}.{apiLevelName}.{entry.Rid}",
					packVersion, "runtimes", entry.Rid, "native"),
				Output: Path.Combine (runtimeOutputPath, entry.Rid)
			)).ToArray ();
			string [] obsoleteSharedLibraries = runtime == AndroidRuntime.NativeAOT ? [
				"libnaot-android.debug.so",
				"libnaot-android.release.so",
			] : [];
			string [] retainedLibraries = runtime == AndroidRuntime.NativeAOT ? [
				"libnaot-android.debug-static-debug.a",
				"libnaot-android.release-static-release.a",
			] : ["libnet-android.release.so"];
			foreach (var directory in runtimeDirectories) {
				Directory.CreateDirectory (directory.Native);
				Directory.CreateDirectory (directory.Output);
				foreach (string archiveName in CPlusPlusArchiveNames) {
					File.Create (Path.Combine (directory.Native, archiveName)).Dispose ();
				}
				foreach (string libraryName in obsoleteSharedLibraries) {
					File.Create (Path.Combine (directory.Output, libraryName)).Dispose ();
					File.Create (Path.Combine (directory.Native, libraryName)).Dispose ();
				}
				foreach (string libraryName in retainedLibraries) {
					File.WriteAllText (Path.Combine (directory.Output, libraryName), $"{directory.Rid}/{libraryName}");
				}
			}

			string nativeProjectName = runtime == AndroidRuntime.NativeAOT ? "native-nativeaot.csproj" : "native-clr.csproj";
			string nativeProject = Path.Combine (XABuildPaths.TopDirectory, "src", "native", nativeProjectName);
			var dotnet = new DotNetCLI (nativeProject) {
				ProjectDirectory = outputDirectory,
				BuildLogFile = Path.Combine (outputDirectory, "build.log"),
				ProcessLogFile = Path.Combine (outputDirectory, "process.log"),
			};
			Assert.IsTrue (
				dotnet.Build (
					target: "_CopyToPackDirs",
					parameters: [
						$"Configuration={XABuildPaths.Configuration}",
						$"AndroidApiLevel={apiLevelName}",
						$"AndroidPackVersion={packVersion}",
						"AndroidSupportedTargetJitAbis=armeabi-v7a:arm64-v8a:x86_64",
						$"MicrosoftAndroidPacksRootDir={packsRoot}{Path.DirectorySeparatorChar}",
						$"OutputPath={runtimeOutputPath}{Path.DirectorySeparatorChar}",
					]
				),
				$"Copying the {runtime} runtime pack should succeed. See {dotnet.ProcessLogFile}."
			);

			foreach (var directory in runtimeDirectories) {
				foreach (string archiveName in CPlusPlusArchiveNames) {
					Assert.IsFalse (File.Exists (Path.Combine (directory.Native, archiveName)));
				}
				foreach (string libraryName in obsoleteSharedLibraries) {
					Assert.IsFalse (File.Exists (Path.Combine (directory.Output, libraryName)));
					Assert.IsFalse (File.Exists (Path.Combine (directory.Native, libraryName)));
				}
				foreach (string libraryName in retainedLibraries) {
					Assert.IsTrue (File.Exists (Path.Combine (directory.Output, libraryName)));
					Assert.IsTrue (File.Exists (Path.Combine (directory.Native, libraryName)));
					Assert.AreEqual ($"{directory.Rid}/{libraryName}", File.ReadAllText (Path.Combine (directory.Native, libraryName)));
				}
				Assert.IsTrue (File.Exists (Path.Combine (directory.Native, "libc.so")));
				Assert.IsTrue (File.Exists (Path.Combine (directory.Native, $"libclang_rt.builtins-{directory.ClangArch}-android.a")));
			}
		}

	}
}
