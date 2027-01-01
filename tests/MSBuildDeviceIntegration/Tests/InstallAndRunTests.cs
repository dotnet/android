using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.XPath;
using Microsoft.VisualStudio.TestPlatform.Utilities;
using Mono.Cecil;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Xamarin.Android.AssemblyStore;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[TestCategory ("UsesDevice")]
	public class InstallAndRunTests : DeviceTest
	{
		static ProjectBuilder builder;
		static XamarinAndroidApplicationProject proj;

		[TestCleanup]
		public void Teardown ()
		{
			builder?.Dispose ();
			builder = null;
			proj = null;
		}

		static IEnumerable<object[]> Get_DotNetRun_Data ()
		{
			var ret = new List<object[]> ();

			AddTestData (true, AndroidRuntime.CoreCLR);
			AddTestData (false, AndroidRuntime.CoreCLR);
			AddTestData (true, AndroidRuntime.NativeAOT);

			return ret;

			void AddTestData (bool isRelease, AndroidRuntime runtime)
			{
				ret.Add (new object[] {
					isRelease,
					runtime,
				});
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_DotNetRun_Data))]
		public void DotNetRun (bool isRelease, AndroidRuntime runtime)
		{
			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease
			};
			proj.SetRuntime (runtime);
			using var builder = CreateApkBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Build (), "`dotnet build` should succeed");
			Assert.IsTrue (dotnet.Run (), "`dotnet run --no-build` should succeed");

			bool didLaunch = WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds);
			Assert.IsTrue (didLaunch, "Activity should have started.");
		}

		[TestMethod]
		public void DotNetRunKeepsAppAarNativeLibrary ()
		{
			const string nativeLibrary = "libcardioDecider.so";
			string aarEntry = $"jni/{DeviceAbi}/{nativeLibrary}";
			string apkEntry = $"lib/{DeviceAbi}/{nativeLibrary}";
			byte [] aarBytes;
			using (var source = new ZipArchive (new MemoryStream (
				XamarinAndroidCommonProject.GetResourceContents ("Xamarin.ProjectTools.Resources.Tests.card.io-5.3.0.aar")), ZipArchiveMode.Read))
			using (var stream = new MemoryStream ()) {
				var sourceEntry = source.GetEntry (aarEntry);
				Assert.IsNotNull (sourceEntry, $"The test fixture should contain {aarEntry}.");
				using (var aar = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
					using (var manifest = new StreamWriter (aar.CreateEntry ("AndroidManifest.xml").Open ())) {
						manifest.Write ("""<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="com.example.nativefixture" />""");
					}
					using var input = sourceEntry.Open ();
					using var output = aar.CreateEntry (aarEntry).Open ();
					input.CopyTo (output);
				}
				aarBytes = stream.ToArray ();
			}

			var library = new XamarinAndroidLibraryProject {
				ProjectName = "Library",
			};
			library.Imports.Add (new Import ("TouchOutput.targets") {
				TextContent = () => """
					<Project>
					  <Target Name="TouchOutput" AfterTargets="CopyFilesToOutputDirectory">
					    <Touch Files="$(TargetPath)" />
					  </Target>
					</Project>
					""",
			});

			const string packageName = "dotnetrunnativeaar";
			var app = new XamarinAndroidApplicationProject (packageName: packageName) {
				ProjectName = "App",
			};
			app.SetRuntime (AndroidRuntime.CoreCLR);
			app.SetRuntimeIdentifiers ([DeviceAbi]);
			app.AddReference (library);
			app.OtherBuildItems.Add (new AndroidItem.AndroidLibrary ("native.aar") {
				BinaryContent = () => aarBytes,
				MetadataValues = "Bind=false",
			});

			var path = Path.Combine ("temp", TestName);
			using var libraryBuilder = CreateDllBuilder (Path.Combine (path, library.ProjectName));
			libraryBuilder.Save (library);
			using var builder = CreateApkBuilder (Path.Combine (path, app.ProjectName), packageName: packageName);
			builder.Save (app);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, app.ProjectFilePath));
			Assert.IsTrue (dotnet.Build (), "`dotnet build` should succeed.");
			string apkPath = Path.Combine (Root, builder.ProjectDirectory, app.OutputPath, $"{app.PackageName}-Signed.apk");
			using (var apk = ZipHelper.OpenZip (apkPath)) {
				apk.AssertContainsEntry (apkPath, apkEntry);
			}

			string stamp = Path.Combine (Root, builder.ProjectDirectory, app.IntermediateOutputPath, "stamp", "_ResolveLibraryProjectImports.stamp");
			string reference = Path.Combine (Root, libraryBuilder.ProjectDirectory, library.OutputPath, $"{library.ProjectName}.dll");
			Assert.IsTrue (File.Exists (stamp), "The library import stamp should exist.");
			Assert.IsTrue (File.Exists (reference), "The referenced library should exist.");
			// Ensure the reference is newer even on filesystems with coarse timestamps.
			File.SetLastWriteTimeUtc (stamp, File.GetLastWriteTimeUtc (reference).AddMinutes (-1));

			Assert.IsTrue (dotnet.Run (), "`dotnet run --no-build` should succeed.");
			using (var apk = ZipHelper.OpenZip (apkPath)) {
				apk.AssertContainsEntry (apkPath, apkEntry);
			}
		}

		[TestMethod]
		public void CoreCLRAssemblyNameWithNativeImageSuffix ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject (
				packageName: PackageUtils.MakePackageName (AndroidRuntime.CoreCLR, "nativeimagesuffix")) {
				IsRelease = true,
				ProjectName = "Real.ni",
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers ([DeviceAbi]);
			proj.SetDefaultTargetDevice ();
			proj.SetProperty ("PublishReadyToRun", "false");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Project should have installed.");
			StartActivityAndAssert (proj);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void TrimmableTypeMapGenericBindingAliases (bool reverseReferences)
		{
			const string success = "NON_GENERIC_BINDING_ACTIVATED";
			var proj = new XamarinAndroidApplicationProject (
				packageName: PackageUtils.MakePackageName (AndroidRuntime.CoreCLR, "genericalias"));
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers ([DeviceAbi]);
			proj.SetDefaultTargetDevice ();
			var caseDirectory = Path.Combine (XABuildPaths.TopDirectory, "tests", "TrimmingTests", "Cases", "GenericBindingAliases");
			var libraries = new [] { ("AGenericBinding", "GenericPeer.cs"), ("ZNonGenericBinding", "NonGenericPeer.cs") };
			foreach (var (name, source) in reverseReferences ? libraries.Reverse () : libraries) {
				var library = new XamarinAndroidLibraryProject { ProjectName = name };
				library.Sources.Add (new BuildItem.Source (source) {
					TextContent = () => File.ReadAllText (Path.Combine (caseDirectory, name, source)),
				});
				library.AndroidResources.Clear ();
				library.SetProperty ("AndroidGenerateResourceDesigner", "false");
				proj.AddReference (library);
				proj.OtherBuildItems.Add (new BuildItem ("TrimmerRootAssembly", library.ProjectName));
				using var libraryBuilder = CreateDllBuilder (Path.Combine ("temp", TestName, library.ProjectName));
				Assert.IsTrue (libraryBuilder.Build (library), $"{library.ProjectName} should build.");
			}
			proj.AndroidJavaSources.Add (new AndroidItem.AndroidJavaSource ("example/AliasPeer.java") {
				TextContent = () => "package example; public class AliasPeer {}",
				Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
				Metadata = { { "Bind", "False" } },
			});
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
				var runtime = Java.Interop.JniEnvironment.Runtime;
				var mappedType = runtime.TypeManager.GetType (new Java.Interop.JniTypeSignature ("example/AliasPeer"));
				var reference = new Java.Interop.JniObjectReference (
					Android.Runtime.JNIEnv.CreateInstance ("example/AliasPeer", "()V"), Java.Interop.JniObjectReferenceType.Local);
				using var peer = runtime.ValueManager.CreatePeer (
					ref reference, Java.Interop.JniObjectReferenceOptions.CopyAndDispose, targetType: null);
				using var genericPeer = Java.Lang.Object.GetObject<A.GenericPeer<Java.Lang.Object>> (
					Android.Runtime.JNIEnv.CreateInstance ("example/AliasPeer", "()V"), Android.Runtime.JniHandleOwnership.TransferLocalRef);
				if (mappedType != typeof (Z.NonGenericPeer) || peer?.GetType () != typeof (Z.NonGenericPeer) ||
						genericPeer?.GetType () != typeof (A.GenericPeer<Java.Lang.Object>)) {
					throw new InvalidOperationException ($"Wrong peers: {mappedType}, {peer?.GetType ()}, {genericPeer?.GetType ()}");
				}
				Android.Util.Log.Info ("GenericAliases", "NON_GENERIC_BINDING_ACTIVATED");
				""");

			using var builder = CreateApkBuilder (Path.Combine ("temp", TestName, "App"));
			Assert.IsTrue (builder.Install (proj), "The two-library alias app should install.");
			ClearAdbLogcat ();
			AdbStartActivity ($"{proj.PackageName}/{proj.JavaPackageName}.MainActivity");
			try {
				Assert.IsTrue (MonitorAdbLogcat (line => line.Contains (success, StringComparison.Ordinal),
					Path.Combine (Root, builder.ProjectDirectory, "generic-alias-logcat.log"),
					ActivityStartTimeoutInSeconds),
					"Untyped activation should use the non-generic binding and closed-generic activation should still work.");
			} finally {
				Assert.IsTrue (builder.Uninstall (proj), "The alias app should uninstall.");
			}
		}

		[TestMethod]
		[DataRow (true)]
		[DataRow (false)]
		public void CoreCLRAssemblyStoreConcurrentLoads (bool compressed)
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			const string success = "ASSEMBLY_STORE_CONCURRENT_LOADS_COMPLETED=16";
			var proj = new XamarinAndroidApplicationProject (
				packageName: PackageUtils.MakePackageName (AndroidRuntime.CoreCLR, "storeconcurrent")) {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers ([DeviceAbi]);
			proj.SetDefaultTargetDevice ();
			proj.SetProperty ("PublishReadyToRun", "false");
			proj.SetProperty ("TrimMode", "full");
			proj.SetProperty ("AndroidUseAssemblyStore", "true");
			proj.SetProperty ("AndroidEnableAssemblyCompression", compressed.ToString ());

			foreach (string name in new [] { "AssemblyStoreDeferredOne", "AssemblyStoreDeferredTwo" }) {
				var library = new XamarinAndroidLibraryProject {
					IsRelease = true,
					ProjectName = name,
				};
				library.AndroidResources.Clear ();
				library.SetProperty ("AndroidGenerateResourceDesigner", "false");
				library.Sources.Add (new BuildItem.Source ("LoadProbe.cs") {
					TextContent = () => "public class LoadProbe { public static int Value => 17; }",
				});
				proj.AddReference (library);
				proj.OtherBuildItems.Add (new BuildItem ("TrimmerRootAssembly", name));
				using var libraryBuilder = CreateDllBuilder (Path.Combine ("temp", TestName, name));
				Assert.IsTrue (libraryBuilder.Build (library), $"{name} should build.");
			}

			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
				var names = new [] { "AssemblyStoreDeferredOne", "AssemblyStoreDeferredTwo" };
				foreach (string name in names) {
					foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies ()) {
						if (assembly.GetName ().Name == name) {
							throw new System.InvalidOperationException ($"{name} was loaded before the concurrent first-load test.");
						}
					}
				}
				[System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage ("Trimming", "IL2026",
					Justification = "Both deferred fixture assemblies are preserved by TrimmerRootAssembly.")]
				[System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage ("Trimming", "IL2075",
					Justification = "TrimmerRootAssembly preserves LoadProbe.Value in both deferred fixture assemblies.")]
				static int GetProbeValue (System.Reflection.Assembly assembly)
				{
					var type = assembly.GetType ("LoadProbe") ?? throw new System.InvalidOperationException ("LoadProbe is missing.");
					var value = type.GetProperty ("Value") ?? throw new System.InvalidOperationException ("LoadProbe.Value is missing.");
					return (int)(value.GetValue (null) ?? throw new System.InvalidOperationException ("LoadProbe.Value returned null."));
				}
				using var start = new System.Threading.ManualResetEventSlim (false);
				var threads = new System.Threading.Thread [16];
				var errors = new System.Exception? [threads.Length];
				for (int i = 0; i < threads.Length; i++) {
					int index = i;
					threads [i] = new System.Threading.Thread (() => {
						try {
							start.Wait ();
							string name = names [index % names.Length];
							var assembly = System.Reflection.Assembly.Load (name);
							if (assembly.GetName ().Name != name) {
								throw new System.InvalidOperationException ($"Loaded the wrong assembly for {name}.");
							}
							if (GetProbeValue (assembly) != 17) {
								throw new System.InvalidOperationException ($"Code from {name} returned the wrong value.");
							}
						} catch (System.Exception error) {
							errors [index] = error;
						}
					});
					threads [i].Start ();
				}
				start.Set ();
				foreach (var thread in threads) {
					thread.Join ();
				}
				foreach (var error in errors) {
					if (error is not null) {
						throw new System.AggregateException ("Concurrent assembly loading failed.", error);
					}
				}
				Android.Util.Log.Info ("AssemblyStore", "ASSEMBLY_STORE_CONCURRENT_LOADS_COMPLETED=16");
				""");

			using var appBuilder = CreateApkBuilder (Path.Combine ("temp", TestName, proj.ProjectName));
			Assert.IsTrue (appBuilder.Install (proj), "The assembly-store app should install.");
			string apk = Path.Combine (Root, appBuilder.ProjectDirectory, proj.OutputPath,
				$"{proj.PackageName}-Signed.apk");
			var (stores, storeError) = AssemblyStoreExplorer.Open (apk);
			var store = (stores ?? throw new InvalidOperationException (storeError ?? "Could not read the packaged assembly store.")).Single ();
			var assemblies = store.Assemblies ?? throw new InvalidOperationException ("The packaged assembly store is empty.");
			var compressedIndices = new HashSet<uint> ();
			var compressedNames = new HashSet<string> (StringComparer.Ordinal);
			var uncompressedNames = new HashSet<string> (StringComparer.Ordinal);
			foreach (var assembly in assemblies) {
				if (assembly.Ignore || assembly.DataSize < 3 * sizeof (uint)) {
					continue;
				}
				using var image = store.ReadImageData (assembly) ?? throw new InvalidOperationException ($"Could not read {assembly.Name}.");
				using var reader = new BinaryReader (image);
				if (reader.ReadUInt32 () == 0x535A4158u) {
					Assert.IsTrue (compressedIndices.Add (reader.ReadUInt32 ()), "Packaged compression identities must be unique.");
					compressedNames.Add (assembly.Name);
				} else {
					uncompressedNames.Add (assembly.Name);
				}
			}
			Assert.ContainsAll (new [] { "AssemblyStoreDeferredOne.dll", "AssemblyStoreDeferredTwo.dll" },
				(compressed ? compressedNames : uncompressedNames).ToArray (),
				$"Both concurrent first-load fixtures must actually be {(compressed ? "compressed" : "uncompressed")} in the installed package.");
			if (compressed) {
				Assert.IsGreaterThan (store.AssemblyCount, compressedIndices.Max () + 1,
					"The installed package must exercise sparse pre-trim compression indices beyond its trimmed entry count.");
			}
			StartActivityAndAssert (proj);
			Assert.IsTrue (
				MonitorAdbLogcat (
					line => line.Contains (success, StringComparison.Ordinal),
					Path.Combine (Root, appBuilder.ProjectDirectory, "assembly-store-logcat.log"),
					ActivityStartTimeoutInSeconds),
				$"Concurrent first loads of {(compressed ? "compressed" : "uncompressed")} assemblies should complete.");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void UnicodeJavaIdentifierActivityActivates (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			const string javaName = "com.\u00e9xample.\u0394elta";
			var expectedLogcatOutput = new HashSet<string> (StringComparer.Ordinal) {
				"UNICODE_JCW_ACTIVATED=1",
				"UNICODE_CURRENCY_ACTIVATED",
				"UNICODE_CONNECTOR_ACTIVATED",
				"UNICODE_SUPPLEMENTARY_CLASS_NOT_FOUND",
			};
			var proj = new XamarinAndroidApplicationProject (
				packageName: PackageUtils.MakePackageName (runtime, "unicodeidentifier")) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new [] { DeviceAbi });
			proj.SetDefaultTargetDevice ();
			proj.MainActivity = proj.DefaultMainActivity
				.Replace (
					"[Android.Runtime.Register (\"${JAVA_PACKAGENAME}.MainActivity\"),",
					$"[Android.Runtime.Register (\"{javaName}\"),")
				.Replace (
					"//${FIELDS}",
					"""
					static int constructorInvocations;

					public MainActivity ()
					{
						constructorInvocations++;
					}
					""")
				.Replace (
					"//${AFTER_ONCREATE}",
					"""
					Android.Util.Log.Info ("UnicodeJavaIdentifiers", $"UNICODE_JCW_ACTIVATED={constructorInvocations}");
					var currencyHandle = Android.Runtime.JNIEnv.AllocObject (typeof (CurrencyIdentifierPeer));
					Android.Runtime.JNIEnv.FinishCreateInstance (currencyHandle, "()V"u8);
					using (var currency = Java.Lang.Object.GetObject<CurrencyIdentifierPeer> (
						currencyHandle, Android.Runtime.JniHandleOwnership.TransferLocalRef)) {
					}
					var connectorHandle = Android.Runtime.JNIEnv.AllocObject (typeof (ConnectorIdentifierPeer));
					Android.Runtime.JNIEnv.FinishCreateInstance (connectorHandle, "()V"u8);
					using (var connector = Java.Lang.Object.GetObject<ConnectorIdentifierPeer> (
						connectorHandle, Android.Runtime.JniHandleOwnership.TransferLocalRef)) {
					}
					try {
						var supplementaryClass = Java.Interop.JniEnvironment.Types.FindClass ("com/example/\U00010428Peer\U00010400");
						Java.Interop.JniObjectReference.Dispose (ref supplementaryClass);
						Android.Util.Log.Info ("UnicodeJavaIdentifiers", "UNICODE_SUPPLEMENTARY_UNEXPECTEDLY_LOADED");
					} catch (Java.Lang.ClassNotFoundException) {
						Android.Util.Log.Info ("UnicodeJavaIdentifiers", "UNICODE_SUPPLEMENTARY_CLASS_NOT_FOUND");
					}
					""");
			proj.Sources.Add (new BuildItem.Source ("JavaTypeIdentifierPeers.cs") {
				TextContent = () => """
					using Android.Runtime;

					namespace UnnamedProject;

					[Register ("com/example/\u00a2Peer")]
					public class CurrencyIdentifierPeer : Java.Lang.Object
					{
						public CurrencyIdentifierPeer ()
						{
							Android.Util.Log.Info ("UnicodeJavaIdentifiers", "UNICODE_CURRENCY_ACTIVATED");
						}
					}

					[Register ("com/example/\u203fPeer")]
					public class ConnectorIdentifierPeer : Java.Lang.Object
					{
						public ConnectorIdentifierPeer ()
						{
							Android.Util.Log.Info ("UnicodeJavaIdentifiers", "UNICODE_CONNECTOR_ACTIVATED");
						}
					}

					""",
			});
			proj.AndroidJavaSources.Add (new AndroidItem.AndroidJavaSource ("com\\example\\\U00010428Peer\U00010400.java") {
				Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
				TextContent = () => """
					package com.example;

					public class 𐐨Peer𐐀 {}
					""",
			});
			proj.OtherBuildItems.Add (new BuildItem ("ProguardConfiguration", "supplementary-name.pro") {
				TextContent = () => "-keep class com.example.𐐨Peer𐐀 { *; }",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), $"{runtime} should install.");
			var dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (
				DexUtils.ContainsClass ("Lcom/example/\U00010428Peer\U00010400;", dexFile, AndroidSdkPath),
				"The exact supplementary descriptor should be present in DEX before Android fails to load it.");

			ClearAdbLogcat ();
			AdbStartActivity ($"{proj.PackageName}/{javaName}");
			Assert.IsTrue (
				MonitorAdbLogcat (
					line => {
						expectedLogcatOutput.RemoveWhere (expected => line.Contains (expected, StringComparison.Ordinal));
						return expectedLogcatOutput.Count == 0;
					},
					Path.Combine (Root, builder.ProjectDirectory, "unicode-identifier-logcat.log"),
					ActivityStartTimeoutInSeconds
				),
				$"{runtime} should activate every supported Unicode peer. " +
					$"Missing: {string.Join (", ", expectedLogcatOutput)}"
			);
		}

		[TestMethod]
		[CombinatorialData]
		public void PublishReadyToRunPartial (bool isComposite)
		{
			const string logcatMessage = "R2R_PARTIAL_TEST_ONCREATE";

			var rid = MonoAndroidHelper.AbiToRid (DeviceAbi);
			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (AndroidRuntime.CoreCLR, $"r2rpartial{isComposite}")) {
				IsRelease = true, // Enables ReadyToRun by default
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty ("RuntimeIdentifier", rid);
			proj.SetProperty ("AndroidEnableAssemblyCompression", "false");
			proj.SetProperty ("PublishReadyToRunComposite", isComposite.ToString ());
			// "--partial" restricts crossgen2 to the methods in the profile, "--map" makes it
			// write a listing of everything it compiled.
			proj.SetProperty ("PublishReadyToRunCrossgen2ExtraArgs", "--partial;--map");
			proj.SetDefaultTargetDevice ();
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				$"Console.WriteLine (\"{logcatMessage}\");");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Project should have installed.");

			var assemblyName = proj.ProjectName;
			var intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);

			// _AndroidGenerateMibcProfile should have written a profile for the app assembly.
			var mibc = Directory.GetFiles (intermediate, $"{assemblyName}.mibc", SearchOption.AllDirectories);
			Assert.IsNotEmpty (mibc, $"{assemblyName}.mibc should have been generated!");

			var apk = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, rid, $"{proj.PackageName}-Signed.apk");
			Assert.IsTrue (File.Exists (apk));

			var helper = new ArchiveAssemblyHelper (apk, true);
			var apkEntry = $"assemblies/{DeviceAbi}/{assemblyName}.dll";
			Assert.IsTrue (helper.Exists (apkEntry), $"{assemblyName}.dll should exist in apk!");

			using (var stream = helper.ReadEntry (apkEntry, MonoAndroidHelper.AbiToTargetArch (DeviceAbi))) {
				Assert.IsNotNull (stream, $"{apkEntry} should be readable from the apk!");
				stream.Position = 0;
				using var peReader = new System.Reflection.PortableExecutable.PEReader (stream);
				Assert.IsTrue (peReader.PEHeaders.CorHeader.ManagedNativeHeaderDirectory.Size > 0,
					$"ReadyToRun image not found in {assemblyName}.dll! ManagedNativeHeaderDirectory should not be empty!");
			}

			// The crossgen2 map lists every method that made it into the R2R image.  Without the
			// generated profile, "--partial" would leave the app's own code out entirely.  The
			// file is named after the app assembly, or after the composite image in a composite
			// build.
			var maps = Directory.GetFiles (intermediate, "*.map", SearchOption.AllDirectories);
			Assert.IsNotEmpty (maps, "crossgen2 should have written a .map file!");
			// e.g. "0x000108C0 | 0x000100 | 0 | .text | UnnamedProject_UnnamedProject_MainActivity__OnCreate  (MethodWithGCInfo)"
			var symbol = $"{assemblyName}_{assemblyName}_MainActivity__OnCreate  (MethodWithGCInfo)";
			Assert.IsTrue (maps.Any (m => File.ReadAllText (m).Contains (symbol)),
				$"MainActivity.OnCreate() should be ReadyToRun compiled! Looked for '{symbol}' in: {string.Join (", ", maps)}");

			// A partially ReadyToRun compiled app must still start and run its managed code.
			RunProjectAndAssert (proj, builder, doNotCleanupOnUpdate: true);
			Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds), "Activity should have started.");
			Assert.IsTrue (MonitorAdbLogcat ((line) => line.Contains (logcatMessage),
				Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), 45),
				$"Output did not contain {logcatMessage}! MainActivity.OnCreate() should have run.");
			Assert.IsTrue (builder.Uninstall (proj), "Project should have uninstalled.");
		}

		[TestMethod]
		[CombinatorialData]
		public void TrimmableTypeMapInheritedVirtualOverrideUsesCorrectUco ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			const string expectedLogcatOutput = "UCO_OVERRIDE_REUSE_RESULTS 107:211:1:1:405:1:0";

			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime, "ucoverride")) {
				IsRelease = true,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new [] { DeviceAbi });
			proj.SetDefaultTargetDevice ();
			proj.Sources.Add (new BuildItem.Source ("UcoOverrideTypes.cs") {
				TextContent = () => @"using System;
using Android.Content;
using Android.Runtime;
using Android.Views;

namespace UnnamedProject
{
	[Register (""my/app/UcoOverrideBase"")]
	public abstract class UcoOverrideBase : View
	{
		public UcoOverrideBase (Context context) : base (context) { }

		protected UcoOverrideBase (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) { }

		[Register (""getSolidColor"", ""()I"", ""GetGetSolidColorHandler"")]
		public abstract override int SolidColor { get; }
	}

	[Register (""my/app/UcoOverrideOne"")]
	public class UcoOverrideOne : UcoOverrideBase
	{
		readonly int value;
		public static int Calls;

		public UcoOverrideOne (Context context, int value) : base (context)
		{
			this.value = value;
		}

		protected UcoOverrideOne (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) { }

		public override int SolidColor {
			get {
				Calls++;
				return value + 100;
			}
		}
	}

	[Register (""my/app/UcoOverrideTwo"")]
	public class UcoOverrideTwo : UcoOverrideBase
	{
		readonly int value;
		public static int Calls;

		public UcoOverrideTwo (Context context, int value) : base (context)
		{
			this.value = value;
		}

		protected UcoOverrideTwo (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) { }

		public override int SolidColor {
			get {
				Calls++;
				return value + 200;
			}
		}
	}

	[Register (""my/app/UcoOverrideHiddenBase"")]
	public class UcoOverrideHiddenBase : View
	{
		public static int Calls;

		public UcoOverrideHiddenBase (Context context) : base (context) { }

		protected UcoOverrideHiddenBase (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) { }

		[Register (""getSolidColor"", ""()I"", ""GetGetSolidColorHandler"")]
		public override int SolidColor {
			get {
				Calls++;
				return 300;
			}
		}
	}

	[Register (""my/app/UcoOverrideHiddenIntermediate"")]
	public class UcoOverrideHiddenIntermediate : UcoOverrideHiddenBase
	{
		public UcoOverrideHiddenIntermediate (Context context) : base (context) { }

		protected UcoOverrideHiddenIntermediate (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) { }

		// Deliberately hide the base virtual slot while reusing the same JNI signature.
		[Register (""getSolidColor"", ""()I"", ""GetGetSolidColorHandler"")]
		public new virtual int SolidColor {
			get {
				return 400;
			}
		}
	}

	[Register (""my/app/UcoOverrideHiddenLeaf"")]
	public class UcoOverrideHiddenLeaf : UcoOverrideHiddenIntermediate
	{
		readonly int value;
		public static new int Calls;

		public UcoOverrideHiddenLeaf (Context context, int value) : base (context)
		{
			this.value = value;
		}

		protected UcoOverrideHiddenLeaf (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) { }

		[Register (""getSolidColor"", ""()I"", ""GetGetSolidColorHandler"")]
		public override int SolidColor {
			get {
				Calls++;
				return value + 400;
			}
		}
	}
}
",
			});
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				@"var one = new UcoOverrideOne (this, 7);
var two = new UcoOverrideTwo (this, 11);
int oneResult = InvokeDoWork (one);
int twoResult = InvokeDoWork (two);
var leaf = new UcoOverrideHiddenLeaf (this, 5);
int leafResult = InvokeDoHiddenWork (leaf);
Console.WriteLine ($""# UCO_OVERRIDE_REUSE_RESULTS {oneResult}:{twoResult}:{UcoOverrideOne.Calls}:{UcoOverrideTwo.Calls}:{leafResult}:{UcoOverrideHiddenLeaf.Calls}:{UcoOverrideHiddenBase.Calls}"");
if (oneResult != 107 || twoResult != 211 || UcoOverrideOne.Calls != 1 || UcoOverrideTwo.Calls != 1 ||
		leafResult != 405 || UcoOverrideHiddenLeaf.Calls != 1 || UcoOverrideHiddenBase.Calls != 0) {
	throw new InvalidOperationException (""Unexpected UCO override dispatch result."");
}

static int InvokeDoWork (Java.Lang.Object instance)
{
	return InvokeIntMethod (instance, ""getSolidColor"");
}

static int InvokeDoHiddenWork (Java.Lang.Object instance)
{
	return InvokeIntMethod (instance, ""getSolidColor"");
}

static int InvokeIntMethod (Java.Lang.Object instance, string methodName)
{
	IntPtr klass = global::Android.Runtime.JNIEnv.GetObjectClass (instance.Handle);
	IntPtr method = global::Android.Runtime.JNIEnv.GetMethodID (klass, methodName, ""()I"");
	try {
		return global::Android.Runtime.JNIEnv.CallIntMethod (instance.Handle, method);
	} finally {
		global::Android.Runtime.JNIEnv.DeleteLocalRef (klass);
	}
}");
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Project should have installed.");
			RunProjectAndAssert (proj, builder, doNotCleanupOnUpdate: true);
			Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds), "Activity should have started.");
			Assert.IsTrue (MonitorAdbLogcat ((line) => line.Contains (expectedLogcatOutput),
				Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), 45), $"Output did not contain {expectedLogcatOutput}!");
			Assert.IsTrue (builder.Uninstall (proj), "Project should have uninstalled.");
		}

		[TestMethod]
		[DataRow ("", true)]
		[DataRow ("--no-wake-device", false)]
		public void DotNetRunWaitForExit (string extraArgs, bool shouldWakeDevice)
		{
			const string logcatMessage = "DOTNET_RUN_TEST_MESSAGE_12345";
			var proj = new XamarinAndroidApplicationProject ();

			// Enable verbose output from Microsoft.Android.Run for debugging
			proj.SetProperty ("_AndroidRunExtraArgs", $"--verbose {extraArgs}");

			// Add a Console.WriteLine that will appear in logcat
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				$"Console.WriteLine (\"{logcatMessage}\");");

			using var builder = CreateApkBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Build (), "`dotnet build` should succeed");

			// Start dotnet run with WaitForExit=true, which uses Microsoft.Android.Run
			using var process = dotnet.StartRun ();

			var output = new StringBuilder ();
			using var readerCts = new CancellationTokenSource ();
			var outputReceived = new ManualResetEventSlim (false);
			bool foundMessage = false;

			var reader = Task.Run (async () => {
				await foreach (var line in process.ReadAllLinesAsync (readerCts.Token)) {
					if (line.StandardError) {
						output.AppendLine ($"STDERR: {line.Content}");
					} else {
						output.AppendLine (line.Content);
						if (line.Content.Contains (logcatMessage)) {
							foundMessage = true;
							outputReceived.Set ();
						}
					}
				}
			});

			// Wait for the expected message or timeout
			bool messageFound = outputReceived.Wait (TimeSpan.FromSeconds (ActivityStartTimeoutInSeconds));

			// Kill the process (simulating Ctrl+C) and drain its output.
			process.StopAndDrainOutput (readerCts, reader);

			// Write the output to a log file for debugging
			string outputText = output.ToString ();
			string logPath = Path.Combine (Root, builder.ProjectDirectory, $"dotnet-run-output-wake-{shouldWakeDevice}.log");
			File.WriteAllText (logPath, outputText);
			TestContext.AddResultFile (logPath);

			if (shouldWakeDevice) {
				Assert.Contains ("shell input keyevent KEYCODE_WAKEUP; wm dismiss-keyguard; am start", outputText,
					$"`dotnet run` should wake the device and dismiss its keyguard in the same adb shell command used to start the app. See {logPath} for details.");
			} else {
				Assert.Contains ("shell am start", outputText,
					$"`dotnet run` should start the app without waking the device or dismissing its keyguard when --no-wake-device is specified. See {logPath} for details.");
				Assert.DoesNotContain ("KEYCODE_WAKEUP", outputText,
					$"`dotnet run` should not wake the device when --no-wake-device is specified. See {logPath} for details.");
				Assert.DoesNotContain ("dismiss-keyguard", outputText,
					$"`dotnet run` should not dismiss the keyguard when --no-wake-device is specified. See {logPath} for details.");
			}
			Assert.IsTrue (foundMessage, $"Expected message '{logcatMessage}' was not found in output. See {logPath} for details.");
		}

		[TestMethod]
		public void DotNetRunCtrlC ()
		{
			const string logcatMessage = "DOTNET_RUN_CTRLC_TEST_99999";
			var proj = new XamarinAndroidApplicationProject ();

			// Enable verbose output from Microsoft.Android.Run for debugging
			proj.SetProperty ("_AndroidRunExtraArgs", "--verbose");

			// Add a Console.WriteLine that will appear in logcat
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				$"Console.WriteLine (\"{logcatMessage}\");");

			using var builder = CreateApkBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Build (), "`dotnet build` should succeed");

			// Start dotnet run with WaitForExit=true, which uses Microsoft.Android.Run
			using var process = dotnet.StartRun ();

			var output = new StringBuilder ();
			using var readerCts = new CancellationTokenSource ();
			var appLaunched = new ManualResetEventSlim (false);

			var reader = Task.Run (async () => {
				await foreach (var line in process.ReadAllLinesAsync (readerCts.Token)) {
					if (line.StandardError) {
						output.AppendLine ($"STDERR: {line.Content}");
					} else {
						output.AppendLine (line.Content);
						if (line.Content.Contains (logcatMessage)) {
							appLaunched.Set ();
						}
					}
				}
			});

			// Wait for the app to start and produce logcat output
			bool launched = appLaunched.Wait (TimeSpan.FromSeconds (ActivityStartTimeoutInSeconds));

			string logPath = Path.Combine (Root, builder.ProjectDirectory, "dotnet-run-ctrlc-output.log");
			try {
				Assert.IsTrue (launched, $"Expected message '{logcatMessage}' was not found in output within {ActivityStartTimeoutInSeconds}s.");

				// Verify the app is running on the device
				var pidOutput = RunAdbCommand ($"shell pidof {proj.PackageName}").Trim ();
				Assert.IsTrue (!string.IsNullOrEmpty (pidOutput) && int.TryParse (pidOutput.Split (' ') [0], out _),
					$"App should be running on the device. pidof output: '{pidOutput}'");

				// Send Ctrl+C to the dotnet run process
				process.SendCtrlC ();

				// Wait for the process to exit gracefully
				bool exited = process.WaitForExit (30_000);
				Assert.IsTrue (exited, "dotnet run process should have exited after SIGINT");
				process.StopAndDrainOutput (readerCts, reader);
				Assert.AreEqual (130, process.ExitCode, "dotnet run process should report user cancellation after SIGINT");

				// Verify the output contains the "Stopping application..." message from Microsoft.Android.Run
				string outputText = output.ToString ();
				Assert.IsTrue (outputText.Contains ("Stopping application..."),
					$"Output should contain 'Stopping application...' from Microsoft.Android.Run's Ctrl+C handler");
				Assert.IsFalse (outputText.Contains ("Error: The operation was canceled."),
					"Cancellation should not be reported as an error");

				// Microsoft.Android.Run must not exit until force-stop has completed.
				pidOutput = RunAdbCommand ($"shell pidof {proj.PackageName}").Trim ();
				Assert.IsTrue (string.IsNullOrEmpty (pidOutput),
					$"App should not be running on the device after Ctrl+C. pidof output: '{pidOutput}'");
			} finally {
				// Ensure the process is stopped and its output reader has exited.
				process.StopAndDrainOutput (readerCts, reader);

				File.WriteAllText (logPath, output.ToString ());
				TestContext.AddResultFile (logPath);
			}
		}

		[TestMethod]
		public void DotNetRunWithDeviceParameter ()
		{
			const string logcatMessage = "DOTNET_RUN_DEVICE_TEST_67890";
			var proj = new XamarinAndroidApplicationProject ();

			// Enable verbose output from Microsoft.Android.Run for debugging
			proj.SetProperty ("_AndroidRunExtraArgs", "--verbose");

			// Add a Console.WriteLine that will appear in logcat
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				$"Console.WriteLine (\"{logcatMessage}\");");

			using var builder = CreateApkBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Build (), "`dotnet build` should succeed");

			// Get the attached device serial
			var serial = GetAttachedDeviceSerial ();

			// Start dotnet run with Device parameter, which should set $(AdbTarget)
			using var process = dotnet.StartRun (waitForExit: true, parameters: [$"/p:Device={serial}"]);

			var output = new StringBuilder ();
			using var readerCts = new CancellationTokenSource ();
			var outputReceived = new ManualResetEventSlim (false);
			bool foundMessage = false;
			bool foundAdbTarget = false;

			var reader = Task.Run (async () => {
				await foreach (var line in process.ReadAllLinesAsync (readerCts.Token)) {
					if (line.StandardError) {
						output.AppendLine ($"STDERR: {line.Content}");
						continue;
					}
					output.AppendLine (line.Content);
					// Check for the --adb-target argument in verbose output
					if (line.Content.Contains ($"Target: -s {serial}")) {
						foundAdbTarget = true;
					}
					if (line.Content.Contains (logcatMessage)) {
						foundMessage = true;
						outputReceived.Set ();
					}
				}
			});

			// Wait for the expected message or timeout
			bool messageFound = outputReceived.Wait (TimeSpan.FromSeconds (ActivityStartTimeoutInSeconds));

			// Kill the process (simulating Ctrl+C) and drain its output.
			process.StopAndDrainOutput (readerCts, reader);

			// Write the output to a log file for debugging
			string logPath = Path.Combine (Root, builder.ProjectDirectory, "dotnet-run-device-output.log");
			File.WriteAllText (logPath, output.ToString ());
			TestContext.AddResultFile (logPath);

			Assert.IsTrue (foundAdbTarget, $"Expected --adb-target argument with serial '{serial}' was not found in verbose output. See {logPath} for details.");
			Assert.IsTrue (foundMessage, $"Expected message '{logcatMessage}' was not found in output. See {logPath} for details.");
		}

		[TestMethod]
		[CombinatorialData]
		public void DotNetWatchHotReload ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			const string initialMessage = "DOTNET_WATCH_INITIAL_12345";
			const string hotReloadMessage = "DOTNET_WATCH_HOT_RELOAD_APPLIED";
			const string startupHookFailureMessage = "DOTNET_WATCH_STARTUP_HOOK_FAILED";

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime, "watchstartuphooks")) {
				AssemblyName = "WatchStartupHooks",
				EmbedAssembliesIntoApk = false,
			};
			proj.SetRuntime (runtime);

			proj.OtherBuildItems.Add (new BuildItem ("AndroidEnvironment", "env.txt") {
				TextContent = () => $"""
					HOTRELOAD_DELTA_CLIENT_LOG_MESSAGES=[HotReload]
					DOTNET_STARTUP_HOOKS={proj.AssemblyName}
					""",
			});
			proj.Sources.Add (new BuildItem.Source ("StartupHook.cs") {
				TextContent = () => """
					internal static class StartupHook
					{
						internal static bool Initialized { get; private set; }
						public static void Initialize () => Initialized = true;
					}
					""",
			});

			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				"""
				UnderTest.AppHelper.PrintMessage ();
				if (!global::StartupHook.Initialized) {
					System.Console.WriteLine ("DOTNET_WATCH_STARTUP_HOOK_FAILED");
					throw new System.InvalidOperationException ("The startup hook from AndroidEnvironment did not run.");
				}
				""");

			// Add a vanilla C# helper class (no Java interop) that we'll hot-reload,
			// and a MetadataUpdateHandler that logs when hot reload is applied.
			string appHelperBody = $"""Console.WriteLine ("{initialMessage}");""";
			proj.Sources.Add (new BuildItem.Source ("AppHelper.cs") {
				TextContent = () => GetAppHelperSource (appHelperBody, hotReloadMessage),
			});

			using var builder = CreateApkBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));

			// Start dotnet watch which will build, deploy, and watch for changes
			var serial = RunAdbCommand ("get-serialno").Trim ();
			using var process = dotnet.StartWatch (["--device", serial]);

			var output = new StringBuilder ();
			using var readerCts = new CancellationTokenSource ();
			var initialMessageEvent = new ManualResetEventSlim ();
			var startupHookFailureEvent = new ManualResetEventSlim ();
			var hotReloadAppliedEvent = new ManualResetEventSlim ();

			var reader = Task.Run (async () => {
				await foreach (var line in process.ReadAllLinesAsync (readerCts.Token)) {
					output.AppendLine (line.StandardError ? $"STDERR: {line.Content}" : line.Content);
					if (!line.StandardError && line.Content.Contains (initialMessage)) {
						initialMessageEvent.Set ();
					}
					if (line.Content.Contains (startupHookFailureMessage)) {
						startupHookFailureEvent.Set ();
						initialMessageEvent.Set ();
					}
					if (line.Content.Contains (hotReloadMessage)) {
						hotReloadAppliedEvent.Set ();
					}
				}
			});

			string logPath = Path.Combine (Root, builder.ProjectDirectory, "dotnet-watch-output.log");

			try {
				// Wait for the initial message to appear (app launched and running)
				Assert.IsTrue (initialMessageEvent.Wait (TimeSpan.FromMinutes (5)),
					$"Initial message '{initialMessage}' was not found in output. See {logPath} for details.");
				Assert.IsFalse (startupHookFailureEvent.IsSet, $"The startup hook from AndroidEnvironment did not run. See {logPath} for details.");

				builder.BuiltBefore = true; // dotnet watch will build, not builder.Build()
				// Watch may not be ready when the app launches. Retry the edit until it observes one.
				for (int attempt = 0; attempt < 24 && !hotReloadAppliedEvent.IsSet; attempt++) {
					appHelperBody = $"""
						Console.WriteLine ("{initialMessage}");
						Console.WriteLine ("MODIFIED_LINE_{attempt}");
						""";
					proj.Touch ("AppHelper.cs");
					builder.Save (proj, doNotCleanupOnUpdate: true, saveProject: false);
					hotReloadAppliedEvent.Wait (TimeSpan.FromSeconds (5));
				}

				// Wait for hot reload to apply (MetadataUpdateHandler fires Console.WriteLine)
				Assert.IsTrue (hotReloadAppliedEvent.IsSet,
					$"Hot reload message '{hotReloadMessage}' was not found in output. See {logPath} for details.");
			} finally {
				// Ensure the process is stopped and its output reader has exited.
				process.StopAndDrainOutput (readerCts, reader);

				// Write the output to a log file for debugging
				File.WriteAllText (logPath, output.ToString ());
				TestContext.AddResultFile (logPath);
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void DeployToDevice ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease
			};
			proj.SetRuntime (runtime);
			using var builder = CreateApkBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Build (), "`dotnet build` should succeed");

			// Pass the device serial as $(Device) — this is the `dotnet run` code path.
			// _EnsureDeviceBooted must be in DeployToDeviceDependsOnTargets (not just BeforeTargets)
			// because the .NET SDK invokes DeployToDevice via in-process ProjectInstance.Build()
			// where BeforeTargets hooks don't reliably fire.
			var serial = RunAdbCommand ("get-serialno").Trim ();
			Assert.IsTrue (dotnet.Build ("DeployToDevice", parameters: new [] { $"Device={serial}" }),
				"`dotnet build -t:DeployToDevice` should succeed");

			// Verify _EnsureDeviceBooted actually ran in the chain
			dotnet.AssertTargetIsNotSkipped ("_EnsureDeviceBooted");

			// Verify FastDev targets ran (Fast Deployment is always available now)
			dotnet.AssertTargetIsNotSkipped ("_Upload");
			dotnet.AssertTargetIsSkipped ("_DeployApk", defaultIfNotUsed: true);
			dotnet.AssertTargetIsSkipped ("_DeployAppBundle", defaultIfNotUsed: true);

			// Launch the app using adb
			ClearAdbLogcat ();
			var result = AdbStartActivity ($"{proj.PackageName}/{proj.JavaPackageName}.MainActivity");
			Assert.IsTrue (result.Contains ("Starting: Intent"), $"Activity should have launched. adb output:\n{result}");

			bool didLaunch = WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds);
			Assert.IsTrue (didLaunch, "Activity should have started.");
		}

		[TestMethod]
		[CombinatorialData]
		public void ActivityAliasRuns ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease
			};
			proj.SetRuntime (runtime);
			proj.AndroidManifest = proj.AndroidManifest.Replace ("</application>", @"
<activity-alias
			android:name="".MainActivityAlias""
			android:enabled=""true""
			android:icon=""@drawable/icon""
			android:targetActivity="".MainActivity""
			android:exported=""true"">
			<intent-filter>
				<action android:name=""android.intent.action.MAIN"" />
				<category android:name=""android.intent.category.LAUNCHER"" />
			</intent-filter>
		</activity-alias>
</application>");
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${ATTRIBUTES}",$"[Register(\"{proj.PackageName}.MainActivity\")]").Replace("MainLauncher = true", "MainLauncher = false");
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			RunProjectAndAssert (proj, builder);
			Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivityAlias",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds), "Activity MainActivityAlias should have started.");
		}

		// https://github.com/dotnet/android/issues/8982
		[TestMethod]
		public void RunAfterClearingAppData ()
		{
			var proj = new XamarinAndroidApplicationProject {
				EmbedAssembliesIntoApk = false,
			};
			using var builder = CreateApkBuilder ();
			RunProjectAndAssert (proj, builder, logName: "run1.log");
			Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat1.log"), ActivityStartTimeoutInSeconds), "Activity should have started.");

			// Same as "Clear storage" in the app settings: the app stays installed, but files/.__override__ is deleted.
			Assert.Contains ("Success", RunAdbCommand ($"shell pm clear {proj.PackageName}"));
			ClearAdbLogcat ();

			RunProjectAndAssert (proj, builder, logName: "run2.log", doNotCleanupOnUpdate: true);
			Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat2.log"), ActivityStartTimeoutInSeconds), "Activity should have started after clearing app data.");
		}

		// https://github.com/dotnet/android/issues/9334
		[TestMethod]
		[CombinatorialData]
		public void ApplicationOverridesContextMembers ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("MainApplication.cs") {
				TextContent = () => """
#nullable enable
using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Runtime;

public class ApplicationBase : Application
{
	public ApplicationBase (IntPtr handle, JniHandleOwnership transfer)
		: base (handle, transfer)
	{
	}
}

[Application]
public class MainApplication : ApplicationBase
{
	public MainApplication (IntPtr handle, JniHandleOwnership transfer)
		: base (handle, transfer)
	{
	}

	public override ApplicationInfo? ApplicationInfo => base.ApplicationInfo;
	// This property overrides the Java ContextWrapper.getBaseContext() method.
	public override Context? BaseContext => base.BaseContext;
	public override Java.IO.File? CacheDir => base.CacheDir;
	public override Java.IO.File? FilesDir => base.FilesDir;

	public override Intent? RegisterReceiver (BroadcastReceiver? receiver, IntentFilter? filter) =>
		base.RegisterReceiver (receiver, filter);
}
""",
			});
			builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			RunProjectAndAssert (proj, builder);
			Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds), "Activity should have started.");
		}

		[TestMethod]
		[CombinatorialData]
		public void NativeAssemblyCacheWithSatelliteAssemblies ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			var lib = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				ProjectName = "Localization",
				OtherBuildItems = {
					new BuildItem ("EmbeddedResource", "Foo.resx") {
						TextContent = () => InlineData.ResxWithContents ("<data name=\"CancelButton\"><value>Cancel</value></data>")
					},
				}
			};
			lib.SetRuntime (runtime);

			var languages = new string[] {"es", "de", "fr", "he", "it", "pl", "pt", "ru", "sl" };
			foreach (string lang in languages) {
				lib.OtherBuildItems.Add (
					new BuildItem ("EmbeddedResource", $"Foo.{lang}.resx") {
						TextContent = () => InlineData.ResxWithContents ($"<data name=\"CancelButton\"><value>{lang}</value></data>")
					}
				);
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.References.Add (new BuildItem.ProjectReference ($"..\\{lib.ProjectName}\\{lib.ProjectName}.csproj", lib.ProjectName, lib.ProjectGuid));

			using (var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName))) {
				builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName));
				Assert.IsTrue (libBuilder.Build (lib), "Library Build should have succeeded.");
				Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");

				var apk = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
				var helper = new ArchiveAssemblyHelper (apk);

				foreach (string lang in languages) {
					Assert.IsTrue (helper.Exists ($"assemblies/{lang}/{lib.ProjectName}.resources.dll"), $"Apk should contain satellite assembly for language '{lang}'!");
				}

				RunProjectAndAssert (proj, builder);
				Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
				                                     Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds), "Activity should have started.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void GlobalLayoutEvent_ShouldRegisterAndFire_OnActivityLaunch ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;

			string expectedLogcatOutput = "Bug 29730: GlobalLayout event handler called!";

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
				SupportedOSPlatformVersion = "24",
			};
			proj.SetRuntime (runtime);

			if (isRelease) {
				proj.SetRuntimeIdentifiers (new [] {"arm64-v8a", "x86_64"});
			}
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}",
$@"button.ViewTreeObserver.GlobalLayout += Button_ViewTreeObserver_GlobalLayout;
		}}
		void Button_ViewTreeObserver_GlobalLayout (object sender, EventArgs e)
		{{
			Android.Util.Log.Debug (""BugzillaTests"", ""{expectedLogcatOutput}"");
");
			builder = CreateApkBuilder (Path.Combine ("temp", $"Bug29730-{isRelease}"));
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			AdbStartActivity ($"{proj.PackageName}/{proj.JavaPackageName}.MainActivity");
			Assert.IsTrue (MonitorAdbLogcat ((line) => {
				return line.Contains (expectedLogcatOutput);
			}, Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), 60), $"Output did not contain {expectedLogcatOutput}!");
		}

		[TestMethod]
		public void TabLayoutOnTabSelectedListener2_ShouldFire_OnActivityLaunch ()
		{
			// The monitor checks buffered logcat before launching, so use a per-run marker.
			var expectedLogcatOutput = $"OnTabSelected called! {Guid.NewGuid ():N}";

			var proj = new XamarinAndroidApplicationProject {
				PackageReferences = {
					KnownPackages.XamarinGoogleAndroidMaterial,
				},
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers (new [] { DeviceAbi });
			proj.SetDefaultTargetDevice ();
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\styles.xml") {
				TextContent = () => "<resources><style name=\"AppTheme\" parent=\"Theme.MaterialComponents.DayNight.NoActionBar\" /></resources>",
			});
			proj.MainActivity = proj.DefaultMainActivity
				.Replace ("//${USINGS}", "using Google.Android.Material.Tabs;")
				.Replace ("MainLauncher = true", "MainLauncher = true, Theme = \"@style/AppTheme\"")
				.Replace ("public class MainActivity : Activity", "public class MainActivity : Activity, TabLayout.IOnTabSelectedListener2")
				.Replace ("//${AFTER_ONCREATE}",
"""
			var tabLayout = new TabLayout (this);
			tabLayout.AddOnTabSelectedListener (this);
			tabLayout.AddTab (tabLayout.NewTab (), true);
			SetContentView (tabLayout);
		}

		public void OnTabSelected (TabLayout.Tab tab)
		{
			Android.Util.Log.Info ("TabLayoutTest", "${EXPECTED_LOGCAT_OUTPUT}");
		}

		public void OnTabUnselected (TabLayout.Tab tab)
		{
		}

		public void OnTabReselected (TabLayout.Tab tab)
		{
""")
				.Replace ("${EXPECTED_LOGCAT_OUTPUT}", expectedLogcatOutput, StringComparison.Ordinal);

			builder = CreateApkBuilder (Path.Combine ("temp", "TabLayoutOnTabSelectedListener2"));
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			ClearAdbLogcat ();
			if (!MonitorAdbLogcat (line => line.Contains (expectedLogcatOutput, StringComparison.Ordinal),
				Path.Combine (Root, builder.ProjectDirectory, "tab-selected-logcat.log"), ActivityStartTimeoutInSeconds,
				onMonitoringStarted: () => RunProjectAndAssert (proj, builder, doNotCleanupOnUpdate: true))) {
				Assert.Fail ($"Output did not contain {expectedLogcatOutput}!\n{RunAdbCommand ("logcat -d -s TabLayoutTest:I AndroidRuntime:V *:F")}");
			}
			Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), ActivityStartTimeoutInSeconds), "Activity should have started.");
		}

		[TestMethod]
		[CombinatorialData]
		public void SubscribeToAppDomainUnhandledException ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new [] {"arm64-v8a", "x86_64"});
			proj.SetDefaultTargetDevice ();

			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}",
@"			AppDomain.CurrentDomain.UnhandledException += (sender, e) => {
				Console.WriteLine (""# Unhandled Exception: sender={0}; e.IsTerminating={1}; e.ExceptionObject={2}"",
					sender, e.IsTerminating, e.ExceptionObject);
			};
			throw new Exception (""CRASH"");
");
			builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			RunProjectAndAssert (proj, builder);

			string expectedLogcatOutput = "# Unhandled Exception: sender=; e.IsTerminating=True; e.ExceptionObject=System.Exception: CRASH";
			Assert.IsTrue (
				MonitorAdbLogcat (CreateLineChecker (expectedLogcatOutput),
					logcatFilePath: Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), timeout: 60),
				$"Output did not contain {expectedLogcatOutput}!");
		}

		[TestMethod]
		public void RuntimeConfigDevJsonIsApplied ()
		{
			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (AndroidRuntime.CoreCLR)) {
				IsRelease = false,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers (new [] {"arm64-v8a", "x86_64"});

			// The .NET SDK writes these two switches into `*.runtimeconfig.dev.json` for `Debug` builds and
			// nowhere else. `hostfxr` layers that file over `*.runtimeconfig.json` at startup, but .NET for
			// Android bakes the properties into the app at build time, so seeing them here proves the dev
			// file was picked up. Asking for `$(StartupHookSupport)` to be `false` also proves the dev file
			// wins over `*.runtimeconfig.json`.
			proj.SetProperty ("StartupHookSupport", "false");

			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}",
@"			AppContext.TryGetSwitch (""System.StartupHookProvider.IsSupported"", out bool startupHookProvider);
			AppContext.TryGetSwitch (""System.Reflection.Metadata.MetadataUpdater.IsSupported"", out bool metadataUpdater);
			Console.WriteLine (""# runtimeconfig.dev.json: StartupHookProvider={0}; MetadataUpdater={1}"",
				startupHookProvider, metadataUpdater);
");
			builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			RunProjectAndAssert (proj, builder);

			const string expectedLogcatOutput = "# runtimeconfig.dev.json: StartupHookProvider=True; MetadataUpdater=True";
			Assert.IsTrue (
				MonitorAdbLogcat (CreateLineChecker (expectedLogcatOutput),
					logcatFilePath: Path.Combine (Root, builder.ProjectDirectory, "runtimeconfig-logcat.log"), timeout: 60),
				$"Output did not contain {expectedLogcatOutput}!");
		}

		public static Func<string, bool> CreateLineChecker (string expectedLogcatOutput)
		{
			// On .NET 6, `adb logcat` output may be line-wrapped in unexpected ways.
			// https://github.com/dotnet/android/pull/6119#issuecomment-896246633
			// Try to see if *successive* lines match expected output
			var remaining   = expectedLogcatOutput;
			return line => {
				if (line.IndexOf (remaining, StringComparison.Ordinal) >= 0) {
					Reset ();
					return true;
				}
				int count   = Math.Min (line.Length, remaining.Length);
				for ( ; count > 0; count--) {
					var startMatch = remaining.Substring (0, count);
					if (line.IndexOf (startMatch, StringComparison.Ordinal) >= 0) {
						remaining = remaining.Substring (count);
						return false;
					}
				}
				Reset ();
				return false;
			};

			void Reset ()
			{
				remaining   = expectedLogcatOutput;
			}
		}

		static IEnumerable<object[]> Get_SmokeTestBuildAndRunWithSpecialCharacters_Data ()
		{
			var ret = new List<object[]> ();

			foreach (AndroidRuntime runtime in new[] { AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT }) {
				AddTestData ("テスト", runtime);
				AddTestData ("随机生成器", runtime);
				AddTestData ("中国", runtime);
			}

			return ret;

			void AddTestData (string testName, AndroidRuntime runtime)
			{
				ret.Add (new object[] {
					testName,
					runtime,
				});
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void UnhandledExceptionFromButtonClick ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new[] { DeviceAbi });

			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
				Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (sender, e) => {
					Android.Util.Log.Error ("UnhandledTest", $"UnhandledExceptionRaiser: {e.Exception}");
					e.Handled = true;
				};

				button!.Click += (sender, e) => {
					throw new Exception ("Unhandled exception test");
				};
			""");

			builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			AdbStartActivity ($"{proj.PackageName}/{proj.JavaPackageName}.MainActivity");
			Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), ActivityStartTimeoutInSeconds), "Activity should have started.");
			ClearAdbLogcat ();
			ClearBlockingDialogs ();
			ClickButton (proj.PackageName, "myButton", "MY BUTTON");

			string expectedRaiser = "UnhandledExceptionRaiser: System.Exception: Unhandled exception test";
			Assert.IsTrue (
				MonitorAdbLogcat (CreateLineChecker (expectedRaiser),
					logcatFilePath: Path.Combine (Root, builder.ProjectDirectory, "unhandled-logcat.log"), timeout: 60),
				$"Output did not contain {expectedRaiser}!");
		}

		[TestMethod]
		[CombinatorialData]
		public void NativeCrashProducesManagedStackTrace ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			// This test verifies that when a native crash (SIGSEGV) occurs, the .NET runtime
			// logs a managed stack trace in logcat BEFORE Android's signal handler takes over.
			// This is enabled by the System.Runtime.CrashReportBeforeSignalChaining config option.
			// See: https://github.com/dotnet/android/pull/11291
			// See: https://github.com/dotnet/runtime/pull/123735
			// See: https://github.com/dotnet/runtime/pull/123824
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("AllowUnsafeBlocks", "true");
			proj.SetRuntimeIdentifiers (new[] { DeviceAbi });

			proj.MainActivity = proj.DefaultMainActivity
				.Replace ("//${USINGS}", "using System.Runtime.InteropServices;")
				.Replace ("//${AFTER_ONCREATE}", """
						// Force a native crash (SIGSEGV) via P/Invoke to libc memset with a null pointer.
						// The .NET runtime's crash reporting should log the managed stack trace before
						// Android's signal handler aborts the process.
						CrashHelper.ForceNativeSegfault ();
				""")
				.Replace ("//${AFTER_MAINACTIVITY}", """
					static class CrashHelper
					{
						[DllImport ("libc", EntryPoint = "memset")]
						static extern unsafe void MemSet (void* ptr, int value, nuint count);

						public static unsafe void ForceNativeSegfault ()
						{
							MemSet (null, 0, (nuint)1);
						}
					}
				""");

			builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			ClearAdbLogcat ();
			AdbStartActivity ($"{proj.PackageName}/{proj.JavaPackageName}.MainActivity");

			// CoreCLR logs the managed stack trace via the DOTNET logcat tag when crash reporting
			// runs before signal chaining. The output includes:
			//   E DOTNET  : Got a SIGSEGV while executing native code. ...
			//   E DOTNET  :    at <namespace>.CrashHelper.ForceNativeSegfault()
			string logcatFile = Path.Combine (Root, builder.ProjectDirectory, "crash-logcat.log");
			bool foundSigsegv = false;
			bool foundManagedFrame = false;
			Assert.IsTrue (
				MonitorAdbLogcat (
					(line) => {
						if (line.Contains ("DOTNET") && line.Contains ("SIGSEGV")) {
							foundSigsegv = true;
						}
						if (line.Contains ("DOTNET") && line.Contains ("ForceNativeSegfault")) {
							foundManagedFrame = true;
						}
						return foundSigsegv && foundManagedFrame;
					},
					logcatFilePath: logcatFile,
					timeout: 30),
				"Crash reporting should have logged 'SIGSEGV' and a managed stack trace containing 'ForceNativeSegfault' via the DOTNET logcat tag. " +
				"Verify the System.Runtime.CrashReportBeforeSignalChaining config option is set and the runtime supports it.");
		}

		[TestMethod]
		[TestCategory ("UsesDevice")]
		[DynamicData (nameof (Get_SmokeTestBuildAndRunWithSpecialCharacters_Data))]
		public void SmokeTestBuildAndRunWithSpecialCharacters (string testName, AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			if (runtime == AndroidRuntime.NativeAOT) {
				// TODO: NativeAOT cannot load non-ASCII library names from split APKs.
				Assert.Inconclusive ("NativeAOT fails to load non-ASCII application libraries.");
			}

			var rootPath = Path.Combine (Root, "temp", TestName);
			var proj = new XamarinFormsAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				ProjectName = testName,
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new[] { DeviceAbi });
			proj.SetDefaultTargetDevice ();
			using (var builder = CreateApkBuilder (Path.Combine (rootPath, proj.ProjectName))){
				Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
				RunProjectAndAssert (proj, builder);
				Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
					Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), ActivityStartTimeoutInSeconds));
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void CustomLinkDescriptionPreserve (
		  [CombinatorialValues (AndroidLinkMode.SdkOnly, AndroidLinkMode.Full)] AndroidLinkMode linkMode,
		  [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime
		)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			if (linkMode == AndroidLinkMode.Full && runtime == AndroidRuntime.CoreCLR) {
				// TODO: SQLite's dynamic provider throws MissingMethodException (.ctor) with full trimming.
				Assert.Inconclusive ("SQLite's dynamic provider fails under CoreCLR full trimming.");
			}
			if (linkMode == AndroidLinkMode.Full && runtime == AndroidRuntime.NativeAOT) {
				// TODO: SQLite cannot see the TodoTask columns with NativeAOT full trimming.
				Assert.Inconclusive ("SQLite cannot find TodoTask columns under NativeAOT full trimming.");
			}

			var lib1 = new XamarinAndroidLibraryProject () {
				IsRelease = isRelease,
				ProjectName = "Library1",
				Sources = {
					new BuildItem.Source ("SomeClass.cs") {
						TextContent = () => "namespace Library1 { public class SomeClass { } }"
					},
					new BuildItem.Source ("LinkerClass.cs") {
						TextContent = () => @"
namespace Library1 {
	public class LinkerClass {
		[System.Diagnostics.CodeAnalysis.DynamicDependency (""DynamicDependencyTargetMethod()"", typeof(Library1.LinkerClass))]
		public LinkerClass () { }

		public bool IsPreserved { get { return true; } }

		public bool ThisMethodShouldBePreserved () { return true; }

		public void WasThisMethodPreserved (string arg1) { }

		public void DynamicDependencyTargetMethod () { }
	}
}",
					}, new BuildItem.Source ("LinkModeFullClass.cs") {
						TextContent = () => @"
namespace Library1 {
	public class LinkModeFullClass {
		public bool ThisMethodShouldNotBePreserved () { return true; }
	}
}",
					},
				}
			};
			lib1.SetRuntime (runtime);

			var lib2 = new DotNetStandard {
				IsRelease = isRelease,
				ProjectName = "LinkTestLib",
				Sdk = "Microsoft.NET.Sdk",
				TargetFramework = "netstandard2.0",
				PackageReferences = {
					new Package {
						Id = "sqlite-net-pcl",
						Version = "1.7.335",
					}
				},
				Sources = {
					new BuildItem.Source ("Bug21578.cs") {
						TextContent = () => getResource("Bug21578")
					},
					new BuildItem.Source ("Bug35195.cs") {
						TextContent = () => getResource("Bug35195")
					},
					new BuildItem.Source ("HttpClientTest.cs") {
						TextContent = () => getResource("HttpClientTest")
					},
					new BuildItem.Source ("LocalTestServers.cs") {
						TextContent = () => File.ReadAllText (Path.Combine (XABuildPaths.TopDirectory, "tests", "Mono.Android-Tests", "Mono.Android-Tests", "Xamarin.Android.Net", "LocalTestServers.cs"))
					},
				},
			};
			lib2.SetProperty ("LangVersion", "8.0");

			var proj = new XamarinFormsAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
				AndroidLinkModeRelease = linkMode,
				References = {
					new BuildItem ("ProjectReference", "..\\Library1\\Library1.csproj"),
					new BuildItem ("ProjectReference", "..\\LinkTestLib\\LinkTestLib.csproj"),
				},
				PackageReferences = {
					KnownPackages.AndroidXAppCompat,
					KnownPackages.XamarinGoogleAndroidMaterial,
				},
				Sources = {
					new BuildItem.Source ("MaterialTextChanged.cs") {
						TextContent = () => getResource ("MaterialTextChanged")
					},
				},
				OtherBuildItems = {
					new BuildItem ("LinkDescription", "linker.xml") {
						TextContent = () => linkMode == AndroidLinkMode.SdkOnly ? "<linker/>" : @"
<linker>
  <assembly fullname=""Library1"">
    <type fullname=""Library1.LinkerClass"">
      <method name="".ctor"" />
      <method name=""WasThisMethodPreserved"" />
      <method name=""get_IsPreserved"" />
    </type>
  </assembly>
  <assembly fullname=""LinkTestLib"">
    <type fullname=""LinkTestLib.TodoTask"" />
  </assembly>
</linker>
",
					},
					new BuildItem ("AndroidResource", "Resources\\xml\\network_security_config.xml") {
						TextContent = () => @"<?xml version=""1.0"" encoding=""utf-8""?>
<network-security-config>
  <domain-config cleartextTrafficPermitted=""true"">
    <domain>localhost</domain>
    <domain>127.0.0.1</domain>
  </domain-config>
</network-security-config>
",
					},
				},
			};
			proj.SetRuntime (runtime);

			// NOTE: workaround for netcoreapp3.0 dependency being included along with monoandroid8.0
			// See: https://www.nuget.org/packages/SQLitePCLRaw.bundle_green/2.0.3
			proj.PackageReferences.Add (new Package {
				Id = "SQLitePCLRaw.provider.dynamic_cdecl",
				Version = "2.0.3",
			});

			proj.AndroidManifest = proj.AndroidManifest.Replace ("<application ", "<application android:networkSecurityConfig=\"@xml/network_security_config\" ");
			proj.AndroidManifest = proj.AndroidManifest.Replace ("</manifest>", "<uses-permission android:name=\"android.permission.INTERNET\" /></manifest>");
			using (var sr = new StreamReader (typeof (InstallAndRunTests).Assembly.GetManifestResourceStream ("Xamarin.Android.Build.Tests.Resources.LinkDescTest.MainActivityReplacement.cs")))
				proj.MainActivity = sr.ReadToEnd ();

			// Set up library projects
			var rootPath = Path.Combine (Root, "temp", TestName);
			using (var lb1 = CreateDllBuilder (Path.Combine (rootPath, lib1.ProjectName)))
				Assert.IsTrue (lb1.Build (lib1), "First library build should have succeeded.");
			using (var lb2 = CreateDllBuilder (Path.Combine (rootPath, lib2.ProjectName)))
				Assert.IsTrue (lb2.Build (lib2), "Second library build should have succeeded.");

			builder = CreateApkBuilder (Path.Combine (rootPath, proj.ProjectName));
			Assert.IsTrue (builder.Install (proj), "First install should have succeeded.");
			RunProjectAndAssert (proj, builder);

			var logcatPath = Path.Combine (Root, builder.ProjectDirectory, "logcat.log");
			Assert.IsTrue (MonitorAdbLogcat ((line) => {
				return line.Contains ("All regression tests completed.");
			}, logcatPath, 90), "Linker test app did not run successfully.");

			var logcatOutput = File.ReadAllText (logcatPath);
			Assert.Contains ("[PASS]", logcatOutput);
			Assert.DoesNotContain ("[FAIL]", logcatOutput);
			if (linkMode == AndroidLinkMode.Full) {
				Assert.Contains ("[LINKALLPASS]", logcatOutput);
				Assert.DoesNotContain ("[LINKALLFAIL]", logcatOutput);
			}

			string getResource (string name)
			{
				using (var sr = new StreamReader (typeof (InstallAndRunTests).Assembly.GetManifestResourceStream ($"Xamarin.Android.Build.Tests.Resources.LinkDescTest.{name}.cs")))
					return sr.ReadToEnd ();
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void JsonDeserializationCreatesJavaHandle ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;
			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			// error SYSLIB0011: 'BinaryFormatter.Serialize(Stream, object)' is obsolete: 'BinaryFormatter serialization is obsolete and should not be used. See https://aka.ms/binaryformatter for more information.'
			proj.SetProperty ("NoWarn", "SYSLIB0011");

			if (isRelease) {
				proj.SetRuntimeIdentifiers (new[] { DeviceAbi });
			}

			proj.References.Add (new BuildItem.Reference ("System.Runtime.Serialization"));
			proj.References.Add (new BuildItem.Reference ("System.Runtime.Serialization.Json"));

			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}",
				@"TestJsonDeserializationCreatesJavaHandle();
		}

		void TestJsonDeserialization (Person p)
		{
			var stream      = new MemoryStream ();
			var serializer  = new DataContractJsonSerializer (typeof (Person));

			serializer.WriteObject (stream, p);

			stream.Position = 0;
			StreamReader sr = new StreamReader (stream);

			Console.WriteLine ($""JSON Person representation: {sr.ReadToEnd ()}"");
			//
			stream.Position = 0;
			Person p2 = (Person) serializer.ReadObject (stream);

			Console.WriteLine ($""JSON Person parsed: Name '{p2.Name}' Age '{p2.Age}' Handle '0x{p2.Handle:X}'"");

			if (p2.Name != ""John Smith"")
				throw new InvalidOperationException (""JSON deserialization of Name"");
			if (p2.Age != 900)
				throw new InvalidOperationException (""JSON deserialization of Age"");
			if (p2.Handle == IntPtr.Zero)
				throw new InvalidOperationException (""Failed to instantiate new Java instance for Person!"");

			Console.WriteLine ($""JSON Person deserialized OK"");
		}

		void TestJsonDeserializationCreatesJavaHandle ()
		{
			Person p = new Person () {
				Name = ""John Smith"",
				Age = 900,
			};

			TestJsonDeserialization (p);").Replace ("//${AFTER_MAINACTIVITY}", @"
	[DataContract]
	[Serializable]
	class Person : Java.Lang.Object {
		[DataMember]
		public string Name;

		[DataMember]
		public int Age;

		internal sealed class Binder : SerializationBinder
		{
			public override Type BindToType (string assemblyName, string typeName)
			{
				if (typeName == ""Person"")
					return typeof (Person);

				return null;
			}
		}
	}");

			string usings =
@"using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Formatters.Binary;
using System.Runtime.Serialization.Json;
";
			proj.MainActivity = usings + proj.MainActivity;

			builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			AdbStartActivity ($"{proj.PackageName}/{proj.JavaPackageName}.MainActivity");
			Assert.IsFalse (MonitorAdbLogcat ((line) => {
				return line.Contains ("TestJsonDeserializationCreatesJavaHandle");
			}, Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), 60), $"Output did contain TestJsonDeserializationCreatesJavaHandle!");
		}

		[TestMethod]
		[CombinatorialData]
		public void SingleProject_ApplicationId (bool testOnly, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetDefaultTargetDevice ();
			if (runtime == AndroidRuntime.CoreCLR)
				proj.SetProperty ("AndroidPackageFormat", "aab");
			proj.SetProperty ("ApplicationId", "com.i.should.get.overridden.by.the.manifest");
			if (testOnly)
				proj.AndroidManifest = proj.AndroidManifest.Replace ("<application", "<application android:testOnly=\"true\"");

			proj.SetRuntimeIdentifiers (new[] { DeviceAbi });
			builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_DeployAppBundle"), "The app bundle should be installed.");
			RunProjectAndAssert (proj, builder);

			var didStart = WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), ActivityStartTimeoutInSeconds);
			Assert.IsTrue (didStart, "Activity should have started.");
		}

		[TestMethod]
		[CombinatorialData]
		public void AppWithStyleableUsageRuns ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration, bool linkResources)
		{
			var (isRelease, runtime) = configuration;

			var rootPath = Path.Combine (Root, "temp", TestName);
			var lib = new XamarinAndroidLibraryProject () {
				IsRelease = isRelease,
				ProjectName = "Styleable.Library"
			};
			lib.SetRuntime (runtime);

			lib.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\styleables.xml") {
				TextContent = () => @"<?xml version='1.0' encoding='utf-8'?>
<resources>
	<declare-styleable name='MyLibraryView'>
		<attr name='MyBool' format='boolean' />
		<attr name='MyInt' format='integer' />
	</declare-styleable>
</resources>",
			});
			lib.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\layout\\librarylayout.xml") {
				TextContent = () => @"<?xml version='1.0' encoding='utf-8'?>
<Styleable.Library.MyLibraryLayout xmlns:app='http://schemas.android.com/apk/res-auto' app:MyBool='true' app:MyInt='128'/>
",
			});
			lib.Sources.Add (new BuildItem.Source ("MyLibraryLayout.cs") {
				TextContent = () => @"using System;

namespace Styleable.Library {
	public class MyLibraryLayout : Android.Widget.LinearLayout
	{

		public MyLibraryLayout (Android.Content.Context context, Android.Util.IAttributeSet attrs) : base (context, attrs)
		{
			Android.Content.Res.TypedArray a = context.Theme.ObtainStyledAttributes (attrs, Resource.Styleable.MyLibraryView, 0,0);
			try {
					bool b = a.GetBoolean (Resource.Styleable.MyLibraryView_MyBool, defValue: false);
					if (!b)
						throw new Exception (""MyBool was not true."");
					int i = a.GetInteger (Resource.Styleable.MyLibraryView_MyInt, defValue: -1);
					if (i != 128)
						throw new Exception (""MyInt was not 128."");
			}
			finally {
				a.Recycle();
			}
		}
	}
}"
			});

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.AddReference (lib);

			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\styleables.xml") {
				TextContent = () => @"<?xml version='1.0' encoding='utf-8'?>
<resources>
	<declare-styleable name='MyView'>
		<attr name='MyBool' format='boolean' />
		<attr name='MyInt' format='integer' />
	</declare-styleable>
</resources>",
			});
			proj.SetProperty ("AndroidLinkResources", linkResources ? "False" : "True");
			proj.LayoutMain = proj.LayoutMain.Replace ("<LinearLayout", "<UnnamedProject.MyLayout xmlns:app='http://schemas.android.com/apk/res-auto' app:MyBool='true' app:MyInt='128'")
				.Replace ("</LinearLayout>", "</UnnamedProject.MyLayout>");

			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_MAINACTIVITY}",
@"public class MyLayout : Android.Widget.LinearLayout
{

	public MyLayout (Android.Content.Context context, Android.Util.IAttributeSet attrs) : base (context, attrs)
	{
		Android.Content.Res.TypedArray a = context.Theme.ObtainStyledAttributes (attrs, Resource.Styleable.MyView, 0,0);
		try {
				bool b = a.GetBoolean (Resource.Styleable.MyView_MyBool, defValue: false);
				if (!b)
					throw new Exception (""MyBool was not true."");
				int i = a.GetInteger (Resource.Styleable.MyView_MyInt, defValue: -1);
				if (i != 128)
					throw new Exception (""MyInt was not 128."");
		}
		finally {
			a.Recycle();
		}
	}
}
");

			string[] abis = runtime switch {
				AndroidRuntime.CoreCLR => new string [] { "arm64-v8a", "x86_64" },
				AndroidRuntime.NativeAOT => new string [] { "arm64-v8a", "x86_64" },
				_ => throw new NotSupportedException ($"Unsupported runtime {runtime}")
			};

			proj.SetRuntimeIdentifiers (abis);
			var libBuilder = CreateDllBuilder (Path.Combine (rootPath, lib.ProjectName));
			Assert.IsTrue (libBuilder.Build (lib), "Library should have built succeeded.");
			builder = CreateApkBuilder (Path.Combine (rootPath, proj.ProjectName));

			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");

			RunProjectAndAssert (proj, builder);

			var didStart = WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), ActivityStartTimeoutInSeconds);
			Assert.IsTrue (didStart, "Activity should have started.");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void AppCompatJavaAliasCastsAndInflation (
			AndroidRuntime runtime)
		{
			const string expectedLogcatOutput = "APPCOMPAT_ALIAS_CASTS_PASS";

			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			const string packageSuffix = "appcompataliascasts";
			var packageName = PackageUtils.MakePackageName (runtime, packageSuffix);
			var proj = new XamarinAndroidApplicationProject (
				packageName: packageName) {
				IsRelease = true,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new [] { DeviceAbi });
			proj.SetDefaultTargetDevice ();
			proj.PackageReferences.Add (new Package {
				Id = "Xamarin.AndroidX.AppCompat",
				Version = "1.7.1.3",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\styles.xml") {
				TextContent = () => """
					<?xml version="1.0" encoding="utf-8"?>
					<resources>
						<style name="AppTheme" parent="Theme.AppCompat.Light.NoActionBar" />
					</resources>
					""",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\layout\\alias_casts.xml") {
				TextContent = () => """
					<?xml version="1.0" encoding="utf-8"?>
					<LinearLayout
						xmlns:android="http://schemas.android.com/apk/res/android"
						android:layout_width="match_parent"
						android:layout_height="match_parent"
						android:orientation="vertical">
						<androidx.appcompat.widget.Toolbar
							android:id="@+id/toolbar"
							android:layout_width="match_parent"
							android:layout_height="wrap_content" />
						<androidx.appcompat.widget.AppCompatImageButton
							android:id="@+id/image_button"
							android:layout_width="wrap_content"
							android:layout_height="wrap_content"
							android:src="@android:drawable/ic_menu_add" />
					</LinearLayout>
					""",
			});
			proj.MainActivity = """
				using System;

				using Android.App;
				using Android.Content;
				using Android.OS;
				using Android.Runtime;
				using Android.Util;
				using Android.Views;

				using AndroidX.AppCompat.App;
				using AndroidX.AppCompat.Widget;
				using AndroidX.Core.View;

				using Java.Interop;

				namespace UnnamedProject
				{
					[Activity (
						Label = "AppCompat alias casts",
						MainLauncher = true,
						Theme = "@style/AppTheme")]
					public class MainActivity : AppCompatActivity
					{
						public MainActivity ()
						{
						}

						protected MainActivity (IntPtr handle, JniHandleOwnership transfer)
							: base (handle, transfer)
						{
						}

						protected override void OnCreate (Bundle savedInstanceState)
						{
							base.OnCreate (savedInstanceState);
							SetContentView (Resource.Layout.alias_casts);

							VerifyInflatedViews ();
							VerifyManagedCreatedViews ();
							VerifyCallerDirectedGenericWrapper ();

							Log.Info ("JavaAliasCasts", "APPCOMPAT_ALIAS_CASTS_PASS");
						}

						void VerifyInflatedViews ()
						{
							const bool allowRegisteredAliasInflation = __ALLOW_REGISTERED_ALIAS_INFLATION__;

							var toolbarView = FindViewById (Resource.Id.toolbar);
							Require (toolbarView != null, "Inflated Toolbar was not found.");
							Require (
								toolbarView.GetType () == typeof (AndroidX.AppCompat.Widget.Toolbar),
								$"Expected most-derived Toolbar binding; {Describe (toolbarView)}.");

							var toolbar = JavaObjectExtensions.JavaCast<AndroidX.AppCompat.Widget.Toolbar> (toolbarView);
							var toolbarAs = JavaPeerableExtensions.JavaAs<AndroidX.AppCompat.Widget.Toolbar> (toolbarView);
							Require (ReferenceEquals (toolbarView, toolbar), "JavaCast<Toolbar> did not preserve the existing peer.");
							Require (ReferenceEquals (toolbarView, toolbarAs), "JavaAs<Toolbar> did not preserve the existing peer.");
							Require (
								ReferenceEquals (toolbarView, FindViewById (Resource.Id.toolbar)),
								"Repeated Toolbar lookup did not preserve peer identity.");

							var imageView = FindViewById (Resource.Id.image_button);
							Require (imageView != null, "Inflated AppCompatImageButton was not found.");
							Require (
								imageView.GetType () == typeof (AppCompatImageButton) ||
									(allowRegisteredAliasInflation && imageView.GetType () == typeof (AppCompatImageButtonAlias)),
								$"Expected the canonical AppCompatImageButton binding; {Describe (imageView)}.");
							Require (
								ReferenceEquals (imageView, FindViewById (Resource.Id.image_button)),
								"Repeated AppCompatImageButton lookup did not preserve peer identity.");

							using var untypedImage = new Java.Lang.Object (
								imageView.Handle,
								JniHandleOwnership.DoNotTransfer | JniHandleOwnership.DoNotRegister);
							var alias = JavaObjectExtensions.JavaCast<AppCompatImageButtonAlias> (untypedImage);
							try {
								using var aliasAs = JavaPeerableExtensions.JavaAs<AppCompatImageButtonAlias> (untypedImage);
								Require (alias != null, "JavaCast did not select the concrete AppCompatImageButton alias.");
								Require (aliasAs != null, "JavaAs did not select the concrete AppCompatImageButton alias.");
								Require (
									JNIEnv.IsSameObject (imageView.Handle, alias.Handle),
									"Concrete alias did not retain the inflated Java object.");
								Require (
									JNIEnv.IsSameObject (imageView.Handle, aliasAs.Handle),
									"Concrete alias JavaAs did not retain the inflated Java object.");
								if (imageView is AppCompatImageButtonAlias) {
									Require (ReferenceEquals (imageView, alias), "JavaCast did not preserve the inflated alias peer.");
								}
								Require (
									AppCompatImageButtonAlias.HandleConstructorCalls == 2,
									"Inflation and concrete alias casts did not use the expected handle constructors.");

								var tintable = JavaObjectExtensions.JavaCast<ITintableBackgroundView> (untypedImage);
								try {
									using var tintableAs = JavaPeerableExtensions.JavaAs<ITintableBackgroundView> (untypedImage);
									Require (tintable != null, "JavaCast did not resolve the AppCompat interface.");
									Require (tintableAs != null, "JavaAs did not resolve the AppCompat interface.");
									Require (
										JNIEnv.IsSameObject (imageView.Handle, tintable.Handle),
										"Interface cast did not retain the inflated Java object.");
									Require (
										JNIEnv.IsSameObject (imageView.Handle, tintableAs.PeerReference.Handle),
										"Interface JavaAs did not retain the inflated Java object.");
								} finally {
									if (tintable != null && !ReferenceEquals (tintable, imageView)) {
										tintable.Dispose ();
									}
								}
							} finally {
								if (alias != null && !ReferenceEquals (alias, imageView)) {
									alias.Dispose ();
								}
							}
						}

						void VerifyManagedCreatedViews ()
						{
							using var image = new AppCompatImageButton (this);
							using var untypedImage = new Java.Lang.Object (
								image.Handle,
								JniHandleOwnership.DoNotTransfer | JniHandleOwnership.DoNotRegister);
							var castImage = JavaObjectExtensions.JavaCast<AppCompatImageButton> (untypedImage);
							var imageAs = JavaPeerableExtensions.JavaAs<AppCompatImageButton> (image);
							Require (ReferenceEquals (image, castImage), "Managed-created JavaCast did not preserve peer identity.");
							Require (ReferenceEquals (image, imageAs), "Managed-created JavaAs did not preserve peer identity.");

							using var alias = new AppCompatImageButtonAlias (this);
							using var untypedAlias = new Java.Lang.Object (
								alias.Handle,
								JniHandleOwnership.DoNotTransfer | JniHandleOwnership.DoNotRegister);
							var castAlias = JavaObjectExtensions.JavaCast<AppCompatImageButtonAlias> (untypedAlias);
							var aliasAs = JavaPeerableExtensions.JavaAs<AppCompatImageButtonAlias> (alias);
							Require (ReferenceEquals (alias, castAlias), "Managed-created alias JavaCast did not preserve peer identity.");
							Require (ReferenceEquals (alias, aliasAs), "Managed-created alias JavaAs did not preserve peer identity.");
						}

						static void VerifyCallerDirectedGenericWrapper ()
						{
							using var list = new JavaList ();
							using var untyped = new Java.Lang.Object (
								list.Handle,
								JniHandleOwnership.DoNotTransfer | JniHandleOwnership.DoNotRegister);
							using var generic = JavaObjectExtensions.JavaCast<JavaList<string>> (untyped);
							using var genericAs = JavaPeerableExtensions.JavaAs<JavaList<string>> (untyped);
							Require (generic != null, "JavaCast did not create the caller-directed generic wrapper.");
							Require (genericAs != null, "JavaAs did not create the caller-directed generic wrapper.");
							Require (
								JNIEnv.IsSameObject (generic.Handle, genericAs.Handle),
								"Caller-directed generic wrappers did not retain the same Java object.");
							generic.Add ("alias");
							Require (genericAs [0] == "alias", "Caller-directed generic wrappers did not round trip their value.");
							Require (
								ReferenceEquals (generic, JavaPeerableExtensions.JavaAs<JavaList<string>> (generic)),
								"Generic JavaAs did not preserve the typed peer.");
						}

						static string Describe (Java.Lang.Object value)
						{
							return $"managed={value.GetType ().FullName}, java={JNIEnv.GetClassNameFromInstance (value.Handle)}";
						}

						static void Require (bool condition, string message)
						{
							if (!condition) {
								throw new InvalidOperationException (message);
							}
						}
					}

					[Register ("androidx/appcompat/widget/AppCompatImageButton", DoNotGenerateAcw = true)]
					public sealed class AppCompatImageButtonAlias : AppCompatImageButton
					{
						public static int HandleConstructorCalls;

						public AppCompatImageButtonAlias (Context context)
							: base (context)
						{
						}

						public AppCompatImageButtonAlias (Context context, IAttributeSet attrs)
							: base (context, attrs)
						{
						}

						public AppCompatImageButtonAlias (Context context, IAttributeSet attrs, int style)
							: base (context, attrs, style)
						{
						}

						public AppCompatImageButtonAlias (IntPtr handle, JniHandleOwnership transfer)
							: base (handle, transfer)
						{
							HandleConstructorCalls++;
						}
					}
				}
				""".Replace (
					"__ALLOW_REGISTERED_ALIAS_INFLATION__",
					"false");
			using var builder = CreateApkBuilder (packageName: packageName);
			Assert.AreEqual (proj.PackageName, TestPackageNames [packageName], "Teardown should track the installed package.");
			RunAdbCommand ($"uninstall {proj.PackageName}");
			try {
				Assert.IsTrue (builder.Install (proj), "Project should have installed.");
				ClearAdbLogcat ();
				RunProjectAndAssert (proj, builder, doNotCleanupOnUpdate: true);
				Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
					Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds), "Activity should have started.");
				Assert.IsTrue (MonitorAdbLogcat (line => line.Contains (expectedLogcatOutput),
					Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), 45), $"Output did not contain {expectedLogcatOutput}.");
			} finally {
				RunAdbCommand ($"shell am force-stop --user all {proj.PackageName}");
				RunAdbCommand ($"uninstall {proj.PackageName}");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void CheckXamarinFormsAppDeploysAndAButtonWorks ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			if (runtime == AndroidRuntime.NativeAOT) {
				// TODO: Xamarin.Forms startup cannot find the ResourcesProvider constructor under NativeAOT.
				Assert.Inconclusive ("NativeAOT Xamarin.Forms startup throws MissingMethodException.");
			}

			string packageName = PackageUtils.MakePackageName (runtime);
			var proj = new XamarinFormsAndroidApplicationProject (packageName: packageName) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new[] { DeviceAbi });
			proj.SetDefaultTargetDevice ();
			proj.SetProperty ("AndroidEnableLegacyCompatibilityAssemblyFixups", "true");
			var builder = CreateApkBuilder (packageName: packageName);

			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			builder.BuildLogFile = "install.log";
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");

			ClearAdbLogcat ();
			AdbStartActivity ($"{proj.PackageName}/{proj.JavaPackageName}.MainActivity");
			WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "startup-logcat.log"), ActivityStartTimeoutInSeconds);
			ClearAdbLogcat ();
			ClearBlockingDialogs ();
			ClickButton (proj.PackageName, "myXFButton", "CLICK ME");
			Assert.IsTrue (MonitorAdbLogcat ((line) => {
				return line.Contains ("Button was Clicked!");
			}, Path.Combine (Root, builder.ProjectDirectory, "button-logcat.log")), "Button Should have been Clicked.");
		}

		[TestMethod]
		[CombinatorialData]
		public void SkiaSharpCanvasBasedAppRuns (bool isRelease, bool addResource, [CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			var app = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime, "SkiaSharpCanvasTest")) {
				IsRelease = isRelease,
				PackageReferences = {
					KnownPackages.SkiaSharp,
					KnownPackages.SkiaSharp_Views,
					KnownPackages.AndroidXAppCompat,
					KnownPackages.AndroidXAppCompatResources,
				},
			};
			app.SetRuntime (runtime);
			app.SetProperty ("AndroidEnableLegacyCompatibilityAssemblyFixups", "true");
			app.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\styles.xml") {
				TextContent = () => @"<resources><style name='AppTheme' parent='Theme.AppCompat.Light.DarkActionBar'/></resources>",
			});
			// begin Remove these lines when the new fixed SkiaSharp is released.
			if (addResource) {
				app.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\attrs.xml") {
					TextContent = () => @"<resources><declare-styleable name='SKCanvasView'>
		<attr name='ignorePixelScaling' format='boolean'/>
	</declare-styleable></resources>",
				});
			}
			// end
			app.LayoutMain = app.LayoutMain.Replace ("<LinearLayout", @"<FrameLayout
	xmlns:android='http://schemas.android.com/apk/res/android'
	xmlns:app='http://schemas.android.com/apk/res-auto'
	android:layout_width='match_parent'
	android:layout_height='match_parent'>
	<SkiaSharp.Views.Android.SKCanvasView
		android:layout_width='match_parent'
		android:layout_height='match_parent'
		android:id='@+id/skiaView' />")
				.Replace ("</LinearLayout>", "</FrameLayout>");
			app.MainActivity = @"using Android.App;
using Android.OS;
using AndroidX.AppCompat.App;

using SkiaSharp;
using SkiaSharp.Views.Android;

namespace UnnamedProject
{
	[Activity(MainLauncher = true, Theme = ""@style/AppTheme"")]
	public class MainActivity : AppCompatActivity
	{
		private SKCanvasView skiaView;

		protected override void OnCreate(Bundle savedInstanceState)
		{
			base.OnCreate(savedInstanceState);

			SetContentView(Resource.Layout.Main);

			skiaView = FindViewById<SKCanvasView>(Resource.Id.skiaView);
		}

		protected override void OnResume()
		{
			base.OnResume();

			skiaView.PaintSurface += OnPaintSurface;
		}

		protected override void OnPause()
		{
			skiaView.PaintSurface -= OnPaintSurface;

			base.OnPause();
		}

		private void OnPaintSurface(object sender, SKPaintSurfaceEventArgs e)
		{
			// the the canvas and properties
			var canvas = e.Surface.Canvas;

			// make sure the canvas is blank
			canvas.Clear(SKColors.White);

			// draw some text
			var paint = new SKPaint
			{
				Color = SKColors.Black,
				IsAntialias = true,
				Style = SKPaintStyle.Fill,
				TextAlign = SKTextAlign.Center,
				TextSize = 24
			};
			var coord = new SKPoint(e.Info.Width / 2, (e.Info.Height + paint.TextSize) / 2);
			canvas.DrawText(""SkiaSharp"", coord, paint);
		}
	}
}
";
			using (var b = CreateApkBuilder (Path.Combine ("temp", TestName, app.ProjectName))) {
				b.BuildLogFile = "build1.log";
				b.ThrowOnBuildFailure = false;
				if (!addResource) {
					Assert.IsFalse (b.Build (app, doNotCleanupOnUpdate: true), $"Build of {app.ProjectName} should have failed.");
					Assert.IsTrue (b.LastBuildOutput.ContainsText ("XA8000"));
					Assert.IsTrue (b.LastBuildOutput.ContainsText ("@styleable/SKCanvasView"), "Expected '@styleable/SKCanvasView' in build output.");
					Assert.IsTrue (b.LastBuildOutput.ContainsText ("@styleable/SKCanvasView_ignorePixelScaling"), "Expected '@styleable/SKCanvasView_ignorePixelScaling' in build output.");
					return;
				}
				Assert.IsTrue (b.Build (app, doNotCleanupOnUpdate: true), $"Build of {app.ProjectName} should have succeeded.");
				b.BuildLogFile = "install1.log";
				Assert.IsTrue (b.Install (app, doNotCleanupOnUpdate: true), "Install should have suceeded.");
				AdbStartActivity ($"{app.PackageName}/{app.JavaPackageName}.MainActivity");
				WaitForPermissionActivity (Path.Combine (Root, b.ProjectDirectory, "permission-logcat.log"));
				ClearAdbLogcat ();
				WaitForActivityToStart (app.PackageName, "MainActivity",
					Path.Combine (Root, b.ProjectDirectory, "startup-logcat.log"), ActivityStartTimeoutInSeconds);
			}
		}


		[TestMethod]
		[CombinatorialData]
		public void CheckResouceIsOverridden ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var library = new XamarinAndroidLibraryProject () {
				IsRelease = isRelease,
				ProjectName = "Library1",
				AndroidResources = {
					new AndroidItem.AndroidResource (() => "Resources\\values\\strings2.xml") {
						TextContent = () => @"<?xml version=""1.0"" encoding=""utf-8""?>
<resources>
	<string name=""hello_me"">Click Me! One</string>
</resources>",
					},
				},
			};
			library.SetRuntime (runtime);
			var library2 = new XamarinAndroidLibraryProject () {
				IsRelease = isRelease,
				ProjectName = "Library2",
				AndroidResources = {
					new AndroidItem.AndroidResource (() => "Resources\\values\\strings2.xml") {
						TextContent = () => @"<?xml version=""1.0"" encoding=""utf-8""?>
<resources>
	<string name=""hello_me"">Click Me! Two</string>
</resources>",
					},
				},
			};
			library2.SetRuntime (runtime);
			var app = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime, "ResourceTest")) {
				IsRelease = isRelease,
				References = {
					new BuildItem.ProjectReference ("..\\Library1\\Library1.csproj"),
					new BuildItem.ProjectReference ("..\\Library2\\Library2.csproj"),
				},
			};
			app.SetRuntime (runtime);
			app.LayoutMain = app.LayoutMain.Replace ("@string/hello", "@string/hello_me");
			using (var l1 = CreateDllBuilder (Path.Combine ("temp", TestName, library.ProjectName)))
			using (var l2 = CreateDllBuilder (Path.Combine ("temp", TestName, library2.ProjectName)))
			using (var b = CreateApkBuilder (Path.Combine ("temp", TestName, app.ProjectName))) {
				b.ThrowOnBuildFailure = false;
				b.LatestTargetFrameworkVersion (out string apiLevel);
				app.SupportedOSPlatformVersion  = "24";
				app.AndroidManifest = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<manifest xmlns:android=""http://schemas.android.com/apk/res/android"" android:versionCode=""1"" android:versionName=""1.0"" package=""{app.PackageName}"">
	<uses-sdk android:targetSdkVersion=""{apiLevel}"" />
	<application android:label=""${{PROJECT_NAME}}"">
	</application >
</manifest> ";
				Assert.IsTrue (l1.Build (library, doNotCleanupOnUpdate: true), $"Build of {library.ProjectName} should have suceeded.");
				Assert.IsTrue (l2.Build (library2, doNotCleanupOnUpdate: true), $"Build of {library2.ProjectName} should have suceeded.");
				b.BuildLogFile = "build1.log";
				Assert.IsTrue (b.Build (app, doNotCleanupOnUpdate: true), $"Build of {app.ProjectName} should have suceeded.");
				b.BuildLogFile = "install1.log";
				Assert.IsTrue (b.Install (app, doNotCleanupOnUpdate: true), "Install should have suceeded.");
				AdbStartActivity ($"{app.PackageName}/{app.JavaPackageName}.MainActivity");
				WaitForPermissionActivity (Path.Combine (Root, b.ProjectDirectory, "permission-logcat.log"));
				WaitForActivityToStart (app.PackageName, "MainActivity",
					Path.Combine (Root, b.ProjectDirectory, "startup-logcat.log"), ActivityStartTimeoutInSeconds);
				ClearBlockingDialogs ();
				XDocument ui = GetUI ();
				XElement node = ui.XPathSelectElement ($"//node[contains(@resource-id,'myButton')]");
				Assert.IsNotNull (node , "Could not find `my-Button` in the user interface. Check the screenshot of the test failure.");
				Assert.AreEqual ("Click Me! One", node.Attribute ("text").Value, ignoreCase: true, "Text of Button myButton should have been \"Click Me! One\"");
				b.BuildLogFile = "clean.log";
				Assert.IsTrue (b.Clean (app, doNotCleanupOnUpdate: true), "Clean should have suceeded.");

				app = new XamarinAndroidApplicationProject () {
					PackageName = "Xamarin.ResourceTest",
					References = {
						new BuildItem.ProjectReference ("..\\Library1\\Library1.csproj"),
						new BuildItem.ProjectReference ("..\\Library2\\Library2.csproj"),
					},
				};

				library2.References.Add (new BuildItem.ProjectReference ("..\\Library1\\Library1.csproj"));
				app.LayoutMain = app.LayoutMain.Replace ("@string/hello", "@string/hello_me");
				b.LatestTargetFrameworkVersion (out apiLevel);
				app.SupportedOSPlatformVersion  = "24";
				app.AndroidManifest = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<manifest xmlns:android=""http://schemas.android.com/apk/res/android"" android:versionCode=""1"" android:versionName=""1.0"" package=""{app.PackageName}"">
	<uses-sdk android:targetSdkVersion=""{apiLevel}"" />
	<application android:label=""${{PROJECT_NAME}}"">
	</application >
</manifest> ";
				b.BuildLogFile = "build.log";
				Assert.IsTrue (b.Build (app, doNotCleanupOnUpdate: true), $"Build of {app.ProjectName} should have suceeded.");
				b.BuildLogFile = "install.log";
				Assert.IsTrue (b.Install (app, doNotCleanupOnUpdate: true), "Install should have suceeded.");
				AdbStartActivity ($"{app.PackageName}/{app.JavaPackageName}.MainActivity");
				WaitForPermissionActivity (Path.Combine (Root, b.ProjectDirectory, "permission-logcat.log"));
				WaitForActivityToStart (app.PackageName, "MainActivity",
					Path.Combine (Root, b.ProjectDirectory, "startup-logcat.log"), ActivityStartTimeoutInSeconds);
				ui = GetUI ();
				node = ui.XPathSelectElement ($"//node[contains(@resource-id,'myButton')]");
				Assert.AreEqual ("Click Me! One", node.Attribute ("text").Value, ignoreCase: true, "Text of Button myButton should have been \"Click Me! One\"");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void DotNetInstallAndRunPreviousSdk ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;
			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				TargetFramework = $"{XABuildConfig.PreviousDotNetTargetFramework}-android",
				IsRelease = isRelease,
				EnableDefaultItems = true,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers ([DeviceAbi]);
			proj.SetDefaultTargetDevice ();
			string [] parameters = [$"JavaSdkDirectory=\"{GetPreviousWorkloadJavaSdkPath ()}\""];
			// The .NET 11 crossgen2 does not support --targetos android (#11719).
			proj.SetProperty ("PublishReadyToRun", "false");
			const string started = "Previous SDK activity started.";
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", $"Console.WriteLine (\"{started}\");");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj, parameters: parameters), "`dotnet build` should succeed");
			RunProjectAndAssert (proj, builder, parameters: parameters);

			Assert.IsTrue (MonitorAdbLogcat (line => line.Contains (started),
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds),
				"MainActivity should have run managed code.");
		}

		static IEnumerable<TestDataRow<(bool isRelease, Version targetFramework, bool enablePreviewFeatures, string statements)>> GetDotNetInstallAndRunLatestAPILevelData ()
		{
			foreach (var isRelease in new [] { false, true }) {
				yield return CreateTestCase (
					isRelease,
					XABuildConfig.AndroidLatestStableApiLevel,
					false,
					"""
					// The value `ignore` is not used.
					#pragma warning disable 0219
						if (OperatingSystem.IsAndroidVersionAtLeast (37, 2)) {
							var ignore = global::Android.Manifest.Permission.BindContentSafetyService;
						}
					#pragma warning restore 0219
					"""
				);
				if (XABuildConfig.AndroidLatestUnstableApiLevel >= new Version (38, 0)) {
					yield return CreateTestCase (
						isRelease,
						XABuildConfig.AndroidLatestUnstableApiLevel,
						true,
						"""
						// The value `ignore` is not used.
						#pragma warning disable 0219
							if (OperatingSystem.IsAndroidVersionAtLeast (38, 0)) {
								var ignore = global::Android.Telecom.TelecomManager.ActionPhoneAccountChanged;
							}
						#pragma warning restore 0219
						"""
					);
				}
			}

			static TestDataRow<(bool isRelease, Version targetFramework, bool enablePreviewFeatures, string statements)> CreateTestCase (
				bool isRelease,
				Version targetFramework,
				bool enablePreviewFeatures,
				string statements)
			{
				return new ((isRelease, targetFramework, enablePreviewFeatures, statements)) {
					DisplayName = $"DotNetInstallAndRunLatestAPILevel_Release={isRelease}_tfm={targetFramework}",
				};
			}
		}

		[TestMethod]
		[DynamicData (nameof (GetDotNetInstallAndRunLatestAPILevelData))]
		public void DotNetInstallAndRunLatestAPILevel (bool isRelease, Version targetFramework, bool enablePreviewFeatures, string statements)
		{
			var apiLevel = targetFramework.ToString (targetFramework.Minor == 0 ? 1 : 2);
			var proj = new XamarinAndroidApplicationProject () {
				TargetFramework = $"{XABuildConfig.LatestDotNetTargetFramework}-android{apiLevel}",
				IsRelease = isRelease,
				ExtraNuGetConfigSources = {
					Path.Combine (XABuildPaths.BuildOutputDirectory, "nuget-unsigned"),
				}
			};

			if (enablePreviewFeatures) {
				proj.SetProperty ("EnablePreviewFeatures", "true");
			}

			proj.Imports.Add (CreateAndroidReferencePackageAssertion (proj.TargetFramework, apiLevel));

			proj.MainActivity = proj.DefaultMainActivity
				.Replace ("//${AFTER_ONCREATE}", statements);

			var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "`dotnet build` should succeed");
			builder.AssertHasNoWarnings ();

			RunProjectAndAssert (proj, builder);

			WaitForPermissionActivity (Path.Combine (Root, builder.ProjectDirectory, "permission-logcat.log"));
			bool didLaunch = WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds);
			Assert.IsTrue(didLaunch, "Activity should have started.");
		}

		[TestMethod]
		[CombinatorialData]
		public void DotNetInstallAndRunMinorAPILevels (
				bool isRelease,
				[CombinatorialValues ("net11.0-android37.1", "net11.0-android37.2")] string targetFramework,
				[CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var apiLevel = targetFramework.EndsWith ("37.1", StringComparison.Ordinal) ? "37.1" : "37.2";
			var apiMinorVersion = apiLevel == "37.1" ? "1" : "2";
			var permission = apiLevel == "37.1" ? "AccessHid" : "BindContentSafetyService";
			var enablePreviewFeatures = apiLevel == "37.2";
			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				TargetFramework = targetFramework,
				IsRelease = isRelease,
				ExtraNuGetConfigSources = {
					Path.Combine (XABuildPaths.BuildOutputDirectory, "nuget-unsigned"),
				}
			};
			proj.SetRuntime (runtime);
			proj.Imports.Add (CreateAndroidReferencePackageAssertion (targetFramework, apiLevel));

			if (enablePreviewFeatures) {
				proj.SetProperty ("EnablePreviewFeatures", "true");
			}

			// https://github.com/dotnet/android/issues/11719 - PublishReadyToRun
			// fails on Release+CoreCLR because crossgen2 does not yet accept
			// `--targetos android`. Skip R2R so the rest of the test runs.
			if (runtime == AndroidRuntime.CoreCLR) {
				proj.SetProperty ("PublishReadyToRun", "false");
			}

			proj.MainActivity = proj.DefaultMainActivity
				.Replace ("//${AFTER_ONCREATE}", """
					if (OperatingSystem.IsAndroidVersionAtLeast (37, ${ANDROID_API_MINOR_VERSION})) {
						Console.WriteLine ($"Android.Manifest.Permission.${ANDROID_PERMISSION}={(global::Android.Manifest.Permission.${ANDROID_PERMISSION})}");
					} else {
						Console.WriteLine ("Android.Manifest.Permission.${ANDROID_PERMISSION} not available");
					}
				""")
				.Replace ("${ANDROID_API_MINOR_VERSION}", apiMinorVersion)
				.Replace ("${ANDROID_PERMISSION}", permission);

			var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "`dotnet build` should succeed");
			if (!enablePreviewFeatures) {
				builder.AssertHasNoWarnings ();
			}
			RunProjectAndAssert (proj, builder);

			WaitForPermissionActivity (Path.Combine (Root, builder.ProjectDirectory, "permission-logcat.log"));
			bool didLaunch = WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds);
			Assert.IsTrue(didLaunch, "Activity should have started.");
		}

		static Import CreateAndroidReferencePackageAssertion (string targetFramework, string apiLevel)
		{
			// net11.0 uses the Microsoft.Android.Ref.[API] targeting pack; net12.0 uses the Microsoft.Android.net12.0.Ref.[API] NuGet
			string latest = XABuildConfig.LatestDotNetTargetFramework;
			string packageId = targetFramework.StartsWith (latest, StringComparison.Ordinal) ?
				$"Microsoft.Android.{latest}.Ref.{apiLevel}" :
				$"Microsoft.Android.Ref.{apiLevel}";
			return new Import (() => "Directory.Build.targets") {
				TextContent = () => $"""
<Project>
	<Target Name="_AssertAndroidReferencePackage" AfterTargets="ResolveAssemblyReferences">
		<ItemGroup>
			<_MonoAndroidReference Include="@(ReferencePath)" Condition=" '%(Filename)' == 'Mono.Android' " />
			<_ExpectedMonoAndroidReference Include="@(_MonoAndroidReference)" Condition=" $([System.String]::Copy('%(FullPath)').ToLowerInvariant().Contains('{packageId.ToLowerInvariant ()}')) " />
		</ItemGroup>
		<Error
			Condition=" '@(_ExpectedMonoAndroidReference)' == '' "
			Text="Expected Mono.Android from {packageId}, but selected '@(_MonoAndroidReference)'." />
	</Target>
</Project>
"""
			};
		}

		[TestMethod]
		[CombinatorialData]
		public void TypeAndMemberRemapping ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;

			// TODO: NativeAOT crashes with ClassNotFoundException: example.ViewHelper. The class is in the
			// input JAR but R8 removes it from the DEX; the CoreCLR Release build keeps it.
			if (runtime == AndroidRuntime.NativeAOT) {
				Assert.Inconclusive ("R8 removes the remapped example.ViewHelper class under NativeAOT.");
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
				EnableDefaultItems = true,
				OtherBuildItems = {
					new AndroidItem._AndroidRemapMembers ("RemapActivity.xml") {
						Encoding = Encoding.UTF8,
						TextContent = () => ResourceData.RemapActivityXml,
					},
					new AndroidItem.AndroidJavaSource ("RemapActivity.java") {
						Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
						TextContent = () => ResourceData.RemapActivityJava,
						Metadata = {
							{ "Bind", "True" },
						},
					},
				},
			};
			proj.SetRuntime (runtime);
			proj.MainActivity = proj.DefaultMainActivity.Replace (": Activity", ": global::Example.RemapActivity");
			var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "`dotnet build` should succeed");
			RunProjectAndAssert (proj, builder);
			var appStartupLogcatFile = Path.Combine (Root, builder.ProjectDirectory, "logcat.log");
			bool didLaunch = WaitForActivityToStart (proj.PackageName, "MainActivity", appStartupLogcatFile, ActivityStartTimeoutInSeconds);
			Assert.IsTrue (didLaunch, "MainActivity should have launched!");
			var logcatOutput = File.ReadAllText (appStartupLogcatFile);

			Assert.Contains (
					"RemapActivity.onMyCreate() invoked!",
					logcatOutput,
					"Activity.onCreate() wasn't remapped to RemapActivity.onMyCreate()!"
			);
			Assert.Contains (
					"ViewHelper.mySetOnClickListener() invoked!",
					logcatOutput,
					"View.setOnClickListener() wasn't remapped to ViewHelper.mySetOnClickListener()!"
			);
		}

		static IEnumerable<TestDataRow<(AndroidRuntime runtime, bool apiNative, bool useR8)>> GetInterfaceMethodDesugaringData ()
		{
			foreach (var useR8 in new [] { false, true }) {
				foreach (var apiNative in new [] { true, false }) {
					yield return CreateTestCase (
						AndroidRuntime.CoreCLR,
						apiNative,
						useR8);
				}
			}

			foreach (var apiNative in new [] { true, false }) {
				yield return CreateTestCase (
					AndroidRuntime.NativeAOT,
					apiNative,
					true);
			}

			static TestDataRow<(AndroidRuntime, bool, bool)> CreateTestCase (
				AndroidRuntime runtime,
				bool apiNative,
				bool useR8)
			{
				var apiName = apiNative ? "Native" : "Desugared";
				var dexToolName = useR8 ? "R8" : "D8";
				return new ((runtime, apiNative, useR8)) {
					DisplayName = $"InterfaceMethods_{runtime}_{apiName}_{dexToolName}",
				};
			}
		}

		[TestMethod]
		[DynamicData (nameof (GetInterfaceMethodDesugaringData))]
		public void InterfaceMethodsMatchDesugaring (
			AndroidRuntime runtime,
			bool apiNative,
			bool useR8)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var packageSuffix = $"interfacemethods_{apiNative}_{useR8}";
			var packageName = PackageUtils.MakePackageName (runtime, packageSuffix).ToLowerInvariant ();
			var proj = new XamarinAndroidApplicationProject (packageName: packageName) {
				IsRelease = true,
				OtherBuildItems = {
					new AndroidItem.AndroidJavaSource ("InterfaceMethods.java") {
						Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
						TextContent = () => ResourceData.InterfaceMethods,
						Metadata = {
							{ "Bind", "True" },
						},
					},
					new AndroidItem.AndroidJavaSource ("InterfaceMethodPeer.java") {
						Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
						TextContent = () => ResourceData.InterfaceMethodPeer,
						Metadata = {
							{ "Bind", "True" },
						},
					},
					new AndroidItem.AndroidJavaSource ("ConcreteInterfaceMethodPeer.java") {
						Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
						TextContent = () => ResourceData.ConcreteInterfaceMethodPeer,
						Metadata = {
							{ "Bind", "True" },
						},
					},
					// Binding this covariant bridge is a separate generator gap, so execute it through JNI.
					new AndroidItem.AndroidJavaSource ("InterfaceMethodBridgeInvoker.java") {
						Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
						TextContent = () => ResourceData.InterfaceMethodBridgeInvoker,
						Metadata = {
							{ "Bind", "False" },
						},
					},
					new AndroidItem.AndroidJavaSource ("CovariantInterfaceMethods.java") {
						Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
						TextContent = () => ResourceData.CovariantInterfaceMethods,
						Metadata = {
							{ "Bind", "False" },
						},
					},
				},
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new [] { DeviceAbi });
			proj.SetProperty ("AndroidLinkTool", useR8 ? "r8" : "");
			if (useR8) {
				// Keep the companion methods and names stable for the DEX and JNI assertions.
				// Shrinking remains enabled; the Java fixture supplies the required call sites.
				proj.OtherBuildItems.Add (new AndroidItem.ProguardConfiguration ("interface-methods.pro") {
					TextContent = () => """
						-dontoptimize
						-dontobfuscate
						""",
				});
			}
			proj.SetDefaultTargetDevice ();
			proj.SupportedOSPlatformVersion = "24";
			if (!apiNative) {
				// .NET 11 rejects minSdk < 24. Rewrite the validated manifest only for this fixture
				// so D8/R8 still emits the pre-API 24 companion-class form.
				proj.Imports.Add (new Import (() => "ForceInterfaceMethodDesugaring.targets") {
					TextContent = () => """
						<Project>
						  <Target Name="_ForceInterfaceMethodDesugaring" BeforeTargets="_CompileToDalvik">
						    <XmlPoke
						        XmlInputPath="$(IntermediateOutputPath)android\AndroidManifest.xml"
						        Query="/*[local-name()='manifest']/*[local-name()='uses-sdk']/@*[local-name()='minSdkVersion']"
						        Value="21"
						    />
						  </Target>
						</Project>
						""",
				});
			}
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				"""
					using var peer = new Example.InterfaceMethodPeer ();
					Example.IInterfaceMethods interfacePeer = peer;
					Example.IInterfaceMethods.INested nestedPeer = peer;
					using var concretePeer = new Example.ConcreteInterfaceMethodPeer ();
					using var bridgeType = new Java.Interop.JniType ("example/InterfaceMethodBridgeInvoker");
					var bridgeMethod = bridgeType.GetStaticMethod ("invokeCovariantBridge", "()Ljava/lang/String;");
					var bridgeResult = Java.Interop.JniEnvironment.StaticMethods.CallStaticObjectMethod (bridgeType.PeerReference, bridgeMethod);
					var bridgeValue = Java.Interop.JniEnvironment.Strings.ToString (
						ref bridgeResult, Java.Interop.JniObjectReferenceOptions.CopyAndDispose);
					Console.WriteLine (
						$"INTERFACE_METHOD_RESULTS " +
						$"{Example.IInterfaceMethods.StaticValue}:" +
						$"{interfacePeer.DefaultValue}:" +
						$"{concretePeer.DefaultValue}:" +
						$"{Example.IInterfaceMethods.INested.NestedStaticValue}:" +
						$"{nestedPeer.NestedDefaultValue}:" +
						$"{bridgeValue}");
				""");
			using var builder = CreateApkBuilder (packageName: packageName);
			bool testCompleted = false;
			try {
				CleanupInterfaceMethodPackage (proj.PackageName);
				Assert.IsTrue (builder.Build (proj), "`dotnet build` should succeed");

				var dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
				Assert.IsTrue (File.Exists (dexFile));
				AssertInterfaceMethodDexShape (dexFile, apiNative);

				RunProjectAndAssert (proj, builder);
				var appStartupLogcatFile = Path.Combine (Root, builder.ProjectDirectory, "logcat.log");
				bool didLaunch = WaitForActivityToStart (
					proj.PackageName,
					"MainActivity",
					appStartupLogcatFile,
					ActivityStartTimeoutInSeconds);
				Assert.IsTrue (didLaunch, "MainActivity should have launched!");
				var logcatOutput = File.ReadAllText (appStartupLogcatFile);

				Assert.Contains (
					"INTERFACE_METHOD_RESULTS 11:22:23:33:44:bridge:44",
					logcatOutput,
					"Managed and Java static, default, nested, and covariant bridge interface methods should all execute."
				);
				testCompleted = true;
			} finally {
				if (testCompleted) {
					CleanupInterfaceMethodPackage (proj.PackageName);
				} else {
					TryCleanupInterfaceMethodPackage (proj.PackageName);
				}
			}
		}

		static void CleanupInterfaceMethodPackage (string packageName)
		{
			RunAdbCommandWithExitCode (new [] { "shell", "am", "force-stop", packageName });
			RunAdbCommandWithExitCode (new [] { "uninstall", packageName });
			var (exitCode, standardOutput, standardError) = RunAdbCommandWithExitCode (new [] {
				"shell",
				"pm",
				"list",
				"packages",
				packageName,
			});
			Assert.AreEqual (0, exitCode, $"Failed to query installed packages: {standardError}");
			var installedPackages = standardOutput.Split (
				new [] { '\r', '\n' },
				StringSplitOptions.RemoveEmptyEntries);
			Assert.DoesNotContain (
				$"package:{packageName}",
				installedPackages,
				$"{packageName} should not remain installed.");
		}

		static void TryCleanupInterfaceMethodPackage (string packageName)
		{
			try {
				CleanupInterfaceMethodPackage (packageName);
			} catch (Exception ex) {
				Console.WriteLine ($"Final cleanup for '{packageName}' failed: {ex}");
			}
		}

		void AssertInterfaceMethodDexShape (string dexFile, bool apiNative)
		{
			const string interfaceClass = "Lexample/InterfaceMethods;";
			const string nestedInterfaceClass = "Lexample/InterfaceMethods$Nested;";
			const string covariantInterfaceClass = "Lexample/CovariantInterfaceMethods$Derived;";
			var dexDump = DexUtils.GetDexDump (dexFile, AndroidSdkPath);

			if (apiNative) {
				Assert.IsTrue (DexUtils.ContainsClassWithMethod (interfaceClass, "getStaticValue", "()I", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod (interfaceClass, "getDefaultValue", "()I", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod (nestedInterfaceClass, "getNestedStaticValue", "()I", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod (nestedInterfaceClass, "getNestedDefaultValue", "()I", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod (covariantInterfaceClass, "getCovariantValue",
					"()Ljava/lang/Object;", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod (covariantInterfaceClass, "getCovariantValue",
					"()Ljava/lang/String;", dexDump));
				Assert.IsFalse (DexUtils.ContainsClass ("Lexample/InterfaceMethods$-CC;", dexDump));
				Assert.IsFalse (DexUtils.ContainsClass ("Lexample/InterfaceMethods$Nested$-CC;", dexDump));
				Assert.IsFalse (DexUtils.ContainsClass ("Lexample/CovariantInterfaceMethods$Derived$-CC;", dexDump));
			} else {
				Assert.IsFalse (DexUtils.ContainsClassWithMethod (interfaceClass, "getStaticValue", "()I", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod ("Lexample/InterfaceMethods$-CC;", "getStaticValue",
					"()I", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod ("Lexample/InterfaceMethods$-CC;", "$default$getDefaultValue",
					"(Lexample/InterfaceMethods;)I", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod ("Lexample/InterfaceMethods$Nested$-CC;", "getNestedStaticValue",
					"()I", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod ("Lexample/InterfaceMethods$Nested$-CC;", "$default$getNestedDefaultValue",
					"(Lexample/InterfaceMethods$Nested;)I", dexDump));
				Assert.IsTrue (DexUtils.ContainsClassWithMethod ("Lexample/CovariantInterfaceMethods$Derived$-CC;",
					"$default$getCovariantValue",
					"(Lexample/CovariantInterfaceMethods$Derived;)Ljava/lang/Object;", dexDump));
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void FastDeployEnvironmentFiles (bool isRelease, bool embedAssembliesIntoApk, [CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			if (!isRelease && !embedAssembliesIntoApk) {
				Assert.Inconclusive ("Not a FastDev configuration");
			}

			if (embedAssembliesIntoApk) {
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				ProjectName = nameof (FastDeployEnvironmentFiles),
				RootNamespace = nameof (FastDeployEnvironmentFiles),
				IsRelease = isRelease,
				EmbedAssembliesIntoApk = embedAssembliesIntoApk,
				EnableDefaultItems = true,
				OtherBuildItems = {
					new BuildItem("AndroidEnvironment", "env.txt") {
						TextContent = () => @"Foo=Bar
Bar34=Foo55
Empty=
CUSTOM_ENVIRONMENT_VALUE=custom",
					}
				}
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("DiagnosticAddress", "127.0.0.1");
			proj.SetProperty ("DiagnosticPort", "9000");
			proj.SetProperty ("DiagnosticSuspend", "false");
			proj.SetProperty ("DiagnosticListenMode", "connect");
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", @"
		Console.WriteLine (""Foo="" + Environment.GetEnvironmentVariable(""Foo""));
		Console.WriteLine (""Bar34="" + Environment.GetEnvironmentVariable(""Bar34""));
		Console.WriteLine (""Empty="" + Environment.GetEnvironmentVariable(""Empty""));
		Console.WriteLine (""CUSTOM_ENVIRONMENT_VALUE="" + Environment.GetEnvironmentVariable(""CUSTOM_ENVIRONMENT_VALUE""));
		Console.WriteLine (""DOTNET_MODIFIABLE_ASSEMBLIES="" + Environment.GetEnvironmentVariable(""DOTNET_MODIFIABLE_ASSEMBLIES""));
		Console.WriteLine (""DOTNET_DiagnosticPorts="" + Environment.GetEnvironmentVariable(""DOTNET_DiagnosticPorts""));
		");
			var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "`dotnet build` should succeed");
			RunProjectAndAssert (proj, builder);

			WaitForPermissionActivity (Path.Combine (Root, builder.ProjectDirectory, "permission-logcat.log"));
			bool didLaunch = WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds);
			Assert.IsTrue(didLaunch, "Activity should have started.");
			var appStartupLogcatFile = Path.Combine (Root, builder.ProjectDirectory, "logcat.log");
			var logcatOutput = File.ReadAllText (appStartupLogcatFile);

			Assert.Contains (
					"Foo=Bar",
					logcatOutput,
					"The Environment variable \"Foo\" was not set to expected value \"Bar\"."
			);
			Assert.Contains (
					"Bar34=Foo55",
					logcatOutput,
					"The Environment variable \"Bar34\" was not set to expected value \"Foo55\"."
			);
			// NOTE: `Empty=` test case is to ensure a blank value doesn't cause a build error
			Assert.Contains (
					"Empty=",
					logcatOutput,
					"The Environment variable \"Empty\" was not set."
			);
			Assert.Contains (
					"CUSTOM_ENVIRONMENT_VALUE=custom",
					logcatOutput,
					"The environment variable \"CUSTOM_ENVIRONMENT_VALUE\" was not set to the expected value \"custom\"."
			);
			Assert.Contains (
					"DOTNET_DiagnosticPorts=127.0.0.1:9000,connect,nosuspend",
					logcatOutput,
					"The Environment variable \"DOTNET_DiagnosticPorts\" was not set to expected value \"127.0.0.1:9000,connect,nosuspend\"."
			);
			// NOTE: set when $(AndroidIncludeDebugSymbols) is true
			if (!isRelease) {
				Assert.Contains (
						"DOTNET_MODIFIABLE_ASSEMBLIES=Debug",
						logcatOutput,
						"The Environment variable \"DOTNET_MODIFIABLE_ASSEMBLIES\" was not set."
				);
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void CoreClrCrashReportUsesCacheDirectory (bool isRelease)
		{
			var proj = new XamarinAndroidApplicationProject {
				ProjectName = nameof (CoreClrCrashReportUsesCacheDirectory),
				RootNamespace = nameof (CoreClrCrashReportUsesCacheDirectory),
				IsRelease = isRelease,
				EnableDefaultItems = true,
				OtherBuildItems = {
					new BuildItem ("AndroidEnvironment", "env.txt") {
						TextContent = () => "DOTNET_EnableCrashReport=1",
					},
				},
			};
			if (isRelease) {
				// Release apps only need to be debuggable here so that run-as can retrieve the crash report.
				proj.AndroidManifest = proj.AndroidManifest.Replace ("<application ", "<application android:debuggable=\"true\" ");
				proj.SetRuntimeIdentifiers (new [] { DeviceAbi });
			}
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
		var crashReportRootPath = Environment.GetEnvironmentVariable ("DOTNET_CrashReportRootPath");
		var crashReportDirectory = crashReportRootPath == null
			? null
			: System.IO.Path.Combine (crashReportRootPath, ".dotnet", "crash-reports");
		Console.WriteLine ("DOTNET_CrashReportRootPath=" + crashReportRootPath);
		Console.WriteLine ("CacheDir=" + CacheDir.AbsolutePath);
		Console.WriteLine ("CrashReportDirectory=" + crashReportDirectory);
		Console.WriteLine ("#CRASH-REPORT-ROOT-PATH-VALID#" +
			(crashReportRootPath == CacheDir.AbsolutePath && System.IO.Directory.Exists (crashReportDirectory)));
		Console.WriteLine ("#CRASH-REPORT-FAILFAST#");
		Console.Out.Flush ();
		Environment.FailFast ("MSBuildDeviceIntegration crash report test");
		""");
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "App should have installed.");
			RunAdbCommand ($"shell run-as {proj.PackageName} rm -rf cache/.dotnet");
			RunProjectAndAssert (proj, builder);

			const string reportDirectory = "cache/.dotnet/crash-reports";
			string crashReportPath = "";
			WaitFor (
				TimeSpan.FromSeconds (ActivityStartTimeoutInSeconds),
				() => {
					var output = RunAdbCommand ($"shell run-as {proj.PackageName} find {reportDirectory} -type f -name '*.crashreport.json'").Trim ();
					crashReportPath = output
						.Split (new [] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
						.FirstOrDefault (path => path.EndsWith (".crashreport.json", StringComparison.Ordinal));
					return !string.IsNullOrEmpty (crashReportPath);
				},
				intervalInMS: 1000
			);
			Assert.IsNotEmpty (crashReportPath, $"CoreCLR did not create a crash report in {reportDirectory}.");

			var crashReportJson = RunAdbCommand ($"exec-out run-as {proj.PackageName} cat {crashReportPath}");
			var localCrashReport = Path.Combine (Root, builder.ProjectDirectory, "crashreport.json");
			File.WriteAllText (localCrashReport, crashReportJson);
			TestContext.AddResultFile (localCrashReport);

			using var crashReport = JsonDocument.Parse (File.ReadAllText (localCrashReport));
			Assert.AreEqual (JsonValueKind.Object, crashReport.RootElement.ValueKind, "CoreCLR crash report should contain a JSON object.");
		}

		[TestMethod]
		public void StackTraceContainsLineNumbers ()
		{
			// FastDev (Debug + assemblies on disk in .__override__) wires up
			// portable PDB lookup for runtime-rendered stack traces on CoreCLR
			// via the TPA list passed to coreclr_initialize.
			AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			if (IgnoreUnsupportedConfiguration (runtime, release: false)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				ProjectName = nameof (StackTraceContainsLineNumbers),
				RootNamespace = nameof (StackTraceContainsLineNumbers),
				IsRelease = false,
				EmbedAssembliesIntoApk = false,
				EnableDefaultItems = true,
			};
			proj.SetRuntime (runtime);
			var (logcatOutput, _) = AssertStackTraceContainsLineNumbers (proj);

			Assert.Contains ("FastDev: Found ", logcatOutput, "FastDev assembly discovery should be logged.");
			Assert.Contains ("Loading assemblies from disk is normal during Fast Deployment.", logcatOutput, "FastDev disk loading should be described as normal.");
			Assert.DoesNotContain ("not found in FastDev override directory", logcatOutput, "Deferring to CoreCLR's disk loader should not report missing FastDev assemblies.");
			Assert.DoesNotContain ("Assembly store not registered. Unable to look up assembly", logcatOutput, "A missing assembly store is normal with FastDev.");
		}

		[TestMethod]
		public void ReleaseStackTraceContainsLineNumbersWithEmbeddedPdb ()
		{
			// In Release, $(DebuggerSupport)=false makes ILLink default to
			// $(TrimmerRemoveSymbols)=true, which strips the embedded PDB.
			AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				ProjectName = nameof (ReleaseStackTraceContainsLineNumbersWithEmbeddedPdb),
				RootNamespace = nameof (ReleaseStackTraceContainsLineNumbersWithEmbeddedPdb),
				IsRelease = true,
				EnableDefaultItems = true,
				// With partial trimming, ILLink copies the app assembly and keeps its PDB.
				TrimModeRelease = TrimMode.Full,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers ([DeviceAbi]);
			var directoryBuildTargets = proj.Imports.Single (import => import.Project () == "Directory.Build.targets");
			var targetsContent = directoryBuildTargets.TextContent ();
			directoryBuildTargets.TextContent = () => targetsContent.Replace ("</Project>", """
				<PropertyGroup>
					<DebugType>embedded</DebugType>
				</PropertyGroup>
				</Project>
				""");

			var library = new XamarinAndroidLibraryProject {
				ProjectName = $"{nameof (ReleaseStackTraceContainsLineNumbersWithEmbeddedPdb)}.Library",
				RootNamespace = "StackTraceLibrary",
				IsRelease = true,
			};
			library.SetProperty ("DebugType", "embedded");
			byte [] libraryImports;
			using (var stream = new MemoryStream ()) {
				using (new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				}
				libraryImports = stream.ToArray ();
			}
			// Legacy library archives are stripped from assemblies after trimming.
			library.OtherBuildItems.Add (new BuildItem ("EmbeddedResource", "legacy.zip") {
				BinaryContent = () => libraryImports,
				MetadataValues = "LogicalName=__AndroidLibraryProjects__.zip",
			});
			library.Sources.Add (new BuildItem.Source ("StackTraceThrower.cs") {
				TextContent = () => """
					namespace StackTraceLibrary;

					public static class Thrower
					{
						[System.Runtime.CompilerServices.MethodImpl (System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
						public static void Throw () => throw new System.InvalidOperationException ("Stack trace test");
					}
					""",
			});
			proj.AddReference (library);

			using var libraryBuilder = CreateDllBuilder (Path.Combine ("temp", library.ProjectName));
			Assert.IsTrue (libraryBuilder.Build (library), "Library should build.");

			var (logcatOutput, stackTrace) = AssertStackTraceContainsLineNumbers (proj, """
				try {
					StackTraceLibrary.Thrower.Throw ();
				} catch (InvalidOperationException e) {
					Console.WriteLine (e.ToString ());
				}
				""");
			Assert.IsTrue (
				Regex.IsMatch (stackTrace, @"at\s+StackTraceLibrary\.Thrower\.Throw[^\r\n]*\sin\s+[^\r\n]*StackTraceThrower\.cs:line\s+\d+"),
				$"Expected StackTraceLibrary.Thrower frame to include file/line info. Logcat:\n{logcatOutput}"
			);
		}

		(string Logcat, string StackTrace) AssertStackTraceContainsLineNumbers (
			XamarinAndroidApplicationProject proj,
			string stackTraceCode = "Console.WriteLine (Environment.StackTrace);"
		)
		{
			proj.SetDefaultTargetDevice ();
			// Ignore markers from earlier app launches even if logcat clearing leaves buffered output.
			var markerId = Guid.NewGuid ().ToString ("N");
			var beginMarker = $"#STACKTRACE-BEGIN#{markerId}";
			var endMarker = $"#STACKTRACE-END#{markerId}";
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", $$"""
		Console.WriteLine ("{{beginMarker}}");
		{{stackTraceCode}}
		Console.WriteLine ("{{endMarker}}");
		""");
			using var builder = CreateApkBuilder (packageName: proj.PackageName.Substring ("com.xamarin.".Length));
			Assert.IsTrue (builder.Install (proj), "App should have installed.");
			RunProjectAndAssert (proj, builder);

			var appStartupLogcatFile = Path.Combine (Root, builder.ProjectDirectory, "stacktrace-logcat.log");
			bool didFinish = MonitorAdbLogcat (
				line => line.Contains (endMarker), appStartupLogcatFile, timeout: 60);
			var logcatOutput = File.ReadAllText (appStartupLogcatFile);
			if (!didFinish) {
				// Distinguish an app that never launched from one whose output is missing.
				var appPid = RunAdbCommand ($"shell pidof {proj.PackageName}").Trim ();
				Assert.Fail ($"Stack trace end marker not found in logcat. App process id: '{appPid}'. Logcat:\n{logcatOutput}");
			}

			Assert.Contains (beginMarker, logcatOutput, "Stack trace start marker not found in logcat");
			var start = logcatOutput.IndexOf (beginMarker, StringComparison.Ordinal);
			var end = logcatOutput.IndexOf (endMarker, start, StringComparison.Ordinal);
			Assert.IsTrue (end > start, "Stack trace end marker should follow the start marker.");
			var stackTrace = logcatOutput.Substring (start, end - start);

			var match = Regex.Match (
				stackTrace,
				@"at\s+\S*MainActivity\.OnCreate[^\r\n]*\sin\s+[^\r\n]*MainActivity\.cs:line\s+\d+"
			);
			Assert.IsTrue (
				match.Success,
				$"Expected MainActivity.OnCreate frame to include file/line info. Logcat:\n{logcatOutput}"
			);
			return (logcatOutput, stackTrace);
		}

		[TestMethod]
		public void DotNetRunEnvironmentVariables ()
		{
			var proj = new XamarinAndroidApplicationProject {
				ProjectName = nameof (DotNetRunEnvironmentVariables),
				RootNamespace = nameof (DotNetRunEnvironmentVariables),
				IsRelease = false,
				EnableDefaultItems = true,
			};
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", @"
		Console.WriteLine (""DOTNET_RUN_FOO="" + Environment.GetEnvironmentVariable(""DOTNET_RUN_FOO""));
		Console.WriteLine (""DOTNET_RUN_BAR="" + Environment.GetEnvironmentVariable(""DOTNET_RUN_BAR""));
		");
			using var builder = CreateApkBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			// `dotnet run` only finds DeployToDevice from the Microsoft.Android NuGet after restore: https://github.com/dotnet/sdk/issues/57403
			Assert.IsTrue (dotnet.Restore (), "`dotnet restore` should succeed");
			Assert.IsTrue (dotnet.Run (noBuild: false, parameters: new [] { "-e", "DOTNET_RUN_FOO=TestValue123", "-e", "DOTNET_RUN_BAR=AnotherValue456" }), "`dotnet run` should succeed");

			WaitForPermissionActivity (Path.Combine (Root, builder.ProjectDirectory, "permission-logcat.log"));
			bool didLaunch = WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds);
			Assert.IsTrue (didLaunch, "Activity should have started.");
			var appStartupLogcatFile = Path.Combine (Root, builder.ProjectDirectory, "logcat.log");
			var logcatOutput = File.ReadAllText (appStartupLogcatFile);

			Assert.Contains (
					"DOTNET_RUN_FOO=TestValue123",
					logcatOutput,
					"The Environment variable \"DOTNET_RUN_FOO\" was not set to expected value \"TestValue123\"."
			);
			Assert.Contains (
					"DOTNET_RUN_BAR=AnotherValue456",
					logcatOutput,
					"The Environment variable \"DOTNET_RUN_BAR\" was not set to expected value \"AnotherValue456\"."
			);
		}

		[TestMethod]
		[CombinatorialData]
		public void FixLegacyResourceDesignerStep ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;
			string previousTargetFramework = $"{XABuildConfig.PreviousDotNetTargetFramework}-android";

			// Don't call SetRuntime on library projects (at least until "previous" framework bumps to at least 10.0)
			var library1 = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				TargetFramework = previousTargetFramework,
				ProjectName = "Library1",
				AndroidResources = {
					new AndroidItem.AndroidResource (() => "Resources\\values\\strings2.xml") {
						TextContent = () => @"<?xml version=""1.0"" encoding=""utf-8""?>
<resources>
	<string name=""hello"">Hi!</string>
</resources>",
					},
				},
			};
			var library2 = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				TargetFramework = previousTargetFramework,
				ProjectName = "Library2",
				OtherBuildItems = {
					new BuildItem.Source("Foo.cs") {
						TextContent = () => "public class Foo { public static int Hello => Library1.Resource.String.hello; } ",
					}
				}
			};
			library2.AndroidResources.Clear ();
			library2.SetProperty ("AndroidGenerateResourceDesigner", "false"); // Disable Android Resource Designer generation
			library2.AddReference (library1);
			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
				ProjectName = "MyApp",
			};
			proj.SetRuntime (runtime);
			proj.AddReference (library2);
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", "Console.WriteLine(Foo.Hello);");

			using (var library1Builder = CreateDllBuilder (Path.Combine ("temp", TestName, library1.ProjectName)))
			using (var library2Builder = CreateDllBuilder (Path.Combine ("temp", TestName, library2.ProjectName))) {
				builder = CreateApkBuilder (Path.Combine ("temp", TestName, proj.ProjectName));
				Assert.IsTrue (library1Builder.Build (library1, doNotCleanupOnUpdate: true), $"Build of {library1.ProjectName} should have succeeded.");
				Assert.IsTrue (library2Builder.Build (library2, doNotCleanupOnUpdate: true), $"Build of {library2.ProjectName} should have succeeded.");
				Assert.IsTrue (builder.Build (proj), $"Build of {proj.ProjectName} should have succeeded.");

				RunProjectAndAssert (proj, builder);

				WaitForPermissionActivity (Path.Combine (Root, builder.ProjectDirectory, "permission-logcat.log"));
				bool didLaunch = WaitForActivityToStart (proj.PackageName, "MainActivity",
					Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds);
				Assert.IsTrue (didLaunch, "Activity should have started.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void GradleLibrary ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;

			// Keep the Java dependency local; the Android Gradle Plugin still comes from the feed.
			const string libraryModuleName = "Library";
			const string dependencyJar = "gson-2.7.jar";
			var successMarker = $"GradleLibrary-{Guid.NewGuid ():N}";
			var expectedLogcatOutput = $"{successMarker} Hello dotnet from Gradle dependency";
			var gradleTestProjectDir = Path.Combine (Root, "temp", "gradle", TestName);

			var libraryModule = new AndroidGradleModule (Path.Combine (gradleTestProjectDir, libraryModuleName)) {
				PackageName = "com.example.gradlelibrary",
			};
			libraryModule.BuildGradleFileContent = $$"""
plugins {
    id("com.android.library")
}
android {
    namespace = "{{libraryModule.PackageName}}"
    compileSdk = {{XABuildConfig.AndroidDefaultTargetDotnetApiLevel.Major}}
    defaultConfig {
        minSdk = {{XABuildConfig.AndroidMinimumDotNetApiLevel.Major}}
    }
}
dependencies {
    compileOnly(files("libs/{{dependencyJar}}"))
}
""";
			libraryModule.JavaSources.Add (new AndroidItem.AndroidJavaSource ("Greeter.java") {
				TextContent = () => $$"""
package {{libraryModule.PackageName}};
public class Greeter {
    public static String greet(android.content.Context context, String name) {
        com.google.gson.JsonObject value = new com.google.gson.JsonObject();
        value.addProperty("greeting", context.getString(R.string.gradle_dependency_greeting, name));
        return value.get("greeting").getAsString();
    }
}
""",
			});

			var gradleProject = new AndroidGradleProject (gradleTestProjectDir) {
				Modules = {
					libraryModule,
				},
			};
			gradleProject.Create ();

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem (BuildActions.None, Path.Combine (libraryModule.ModuleDirectory, "src", "main", "res", "values", "strings.xml")) {
						TextContent = () => """
<?xml version="1.0" encoding="utf-8"?>
<resources>
    <string name="gradle_dependency_greeting">Hello %1$s from Gradle dependency</string>
</resources>
""",
					},
					new AndroidItem.TransformFile ("Transforms\\Metadata.xml") {
						TextContent = () => $@"<metadata><attr path=""/api/package[@name='{libraryModule.PackageName}']"" name=""managedName"">GradleLibrary</attr></metadata>",
					},
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", libraryModuleName },
						},
					},
					// The bound library's runtime dependency is supplied separately, without bindings.
					new BuildItem (AndroidBuildActions.AndroidJavaLibrary, Path.Combine (libraryModule.ModuleDirectory, "libs", dependencyJar)) {
						TestResourceFileName = dependencyJar,
					},
				},
			};
			proj.SetRuntime (runtime);
			proj.SetDefaultTargetDevice ();
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", $$"""
Android.Util.Log.Info ("GradleLibrary", "{{successMarker}} " + GradleLibrary.Greeter.Greet (this, "dotnet"));
""");

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			if (!builder.Build (proj, environmentVariables: new Dictionary<string, string> {
				{ "GRADLE_OPTS", $"{Environment.GetEnvironmentVariable ("GRADLE_OPTS")} -Dorg.gradle.logging.level=info -Dorg.gradle.logging.stacktrace=all" },
			})) {
				// CI retries discard the first attempt's build.log, so keep the cause in the failure message.
				Assert.Fail ($"Build should have succeeded:{Environment.NewLine}{GetBuildFailureSummary (builder.LastBuildOutput)}");
			}
			ClearAdbLogcat ();
			Assert.IsTrue (MonitorAdbLogcat (line => line.Contains (expectedLogcatOutput),
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds,
				onMonitoringStarted: () => RunProjectAndAssert (proj, builder)), $"Output did not contain {expectedLogcatOutput}!");
		}

		static string GetBuildFailureSummary (IEnumerable<string> output)
		{
			const int gradleFailureLines = 20;
			var summary = new List<string> ();
			int gradleLinesRemaining = 0;
			foreach (var line in output) {
				if (line.Contains ("FAILURE:", StringComparison.Ordinal)) {
					gradleLinesRemaining = gradleFailureLines;
				}
				if (gradleLinesRemaining > 0) {
					gradleLinesRemaining--;
					summary.Add (line);
				} else if (line.Contains (": error ", StringComparison.Ordinal)) {
					summary.Add (line);
				}
			}
			return string.Join (Environment.NewLine, summary.Distinct ().Take (50));
		}

		[TestMethod]
		[CombinatorialData]
		public void NativeAOTCustomReleaseConfiguration (bool publish)
		{
			const string configuration = "AppStore";
			var proj = new XamarinAndroidApplicationProject (releaseConfigurationName: configuration) {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);
			var rid = MonoAndroidHelper.AbiToRid (DeviceAbi);
			proj.SetProperty ("RuntimeIdentifier", rid);
			proj.SetProperty (proj.ReleaseProperties, "Optimize", "true");
			proj.SetProperty (proj.ReleaseProperties, "DebugType", "None");

			using var builder = CreateApkBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			var arguments = new [] { "-c", configuration };
			var succeeded = publish
				? dotnet.Publish (runtimeIdentifier: rid, msbuildArguments: arguments)
				: dotnet.Build (runtimeIdentifier: rid, msbuildArguments: arguments);
			Assert.IsTrue (succeeded, $"`dotnet {(publish ? "publish" : "build")} -c {configuration}` should succeed");

			var outputDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, rid);
			if (publish) {
				outputDirectory = Path.Combine (outputDirectory, "publish");
			}
			var apk = Path.Combine (outputDirectory, $"{proj.PackageName}-Signed.apk");
			Assert.IsTrue (File.Exists (apk));
			Assert.EndsWith ("Success", RunAdbCommand ($"install -r \"{apk}\"").Trim (), "APK should install.");

			ClearAdbLogcat ();
			StartActivityAndAssert (proj);
			Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
				Path.Combine (Root, builder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds),
				"Activity should have started.");
		}

		[TestMethod]
		public void NativeAOTSample ()
		{
			string [] properties = [
				$"AndroidNdkDirectory={AndroidNdkPath}",
				"Configuration=Release",
				$"Device={GetAttachedDeviceSerial ()}",
			];
			var projectDirectory = Path.Combine (XABuildPaths.TopDirectory, "samples", "NativeAOT");
			try {
				var dotnet = new DotNetCLI (Path.Combine (projectDirectory, "NativeAOT.csproj"));
				Assert.IsTrue (dotnet.Build (target: "Run", parameters: properties), "`dotnet build -t:Run` should succeed");

				bool didLaunch = WaitForActivityToStart ("my", "MainActivity",
					Path.Combine (projectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds);
				Assert.IsTrue (didLaunch, "Activity should have started.");
			} catch {
				foreach (var file in Directory.GetFiles (projectDirectory, "*.log", SearchOption.AllDirectories)) {
					TestContext.AddResultFile (file);
				}
				foreach (var bl in Directory.GetFiles (projectDirectory, "*.binlog", SearchOption.AllDirectories)) {
					TestContext.AddResultFile (bl);
				}
				throw;
			}
		}

		[TestMethod]
		public void RunTargetRespectsAndroidDeviceUserId ()
		{
			var proj = new XamarinAndroidApplicationProject ();
			using var builder = CreateApkBuilder ();

			builder.BuildLogFile = "start-with-user.log";
			Assert.IsTrue (builder.RunTarget (proj, "Run", parameters: new [] { "AndroidDeviceUserId=0", "_AndroidRunExtraArgs=--verbose" }),
				"Run should have succeeded.");

			StringAssertEx.ContainsRegex (@"am start.*--user 0", builder.LastBuildOutput,
				"The 'am start' command should contain '--user 0' when AndroidDeviceUserId is set.");
			Assert.IsTrue (builder.LastBuildOutput.ContainsText ("--no-wait"),
				"The Run target should launch Microsoft.Android.Run without waiting for the app to exit.");
			Assert.IsFalse (builder.LastBuildOutput.ContainsText ("--no-wake-device"),
				"The Run target should wake the device before starting the app.");
			Assert.IsTrue (builder.LastBuildOutput.ContainsText ("KEYCODE_WAKEUP"),
				"The Run target should wake the device before starting the app.");
		}

		public enum MSTestPackageChannel
		{
			Stable,
			Nightly,
		}

		[TestMethod]
		[DataRow ("run", MSTestPackageChannel.Nightly)]
		[DataRow ("test", MSTestPackageChannel.Stable)]
		[DataRow ("test", MSTestPackageChannel.Nightly)]
		[DataRow ("list", MSTestPackageChannel.Stable)]
		[DataRow ("listFiltered", MSTestPackageChannel.Stable)]
		[DataRow ("listFilteredLegacy", MSTestPackageChannel.Stable)]
		public void DotNetNewAndroidTest (string mode, MSTestPackageChannel msTestPackageChannel)
		{
			var templateName = $"DotNetNewAndroidTest_{mode}_{msTestPackageChannel}";
			var projectDirectory = Path.Combine (Root, "temp", templateName);
			if (Directory.Exists (projectDirectory))
				Directory.Delete (projectDirectory, true);

			TestOutputDirectories [TestId] = projectDirectory;
			var dotnet = new DotNetCLI (Path.Combine (projectDirectory, $"{templateName}.csproj"));
			Assert.IsTrue (dotnet.New ("androidtest"), "`dotnet new androidtest` should succeed");

			var buildParameters = new List<string> ();

			if (msTestPackageChannel == MSTestPackageChannel.Nightly) {
				// Override the stable template version with the version used by our build.
				var msTestVersion = GetAssemblyMetadataValue ("MSTestPackageVersion");
				var csprojPath = Path.Combine (projectDirectory, $"{templateName}.csproj");
				var doc = XDocument.Load (csprojPath);
				var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
				var msTestRef = doc.Descendants (ns + "PackageReference")
					.FirstOrDefault (e => e.Attribute ("Include")?.Value == "MSTest");
				Assert.IsNotNull (msTestRef, "MSTest PackageReference should exist in the generated project");
				msTestRef.SetAttributeValue ("Version", msTestVersion);
				doc.Save (csprojPath);
				buildParameters.Add ("RestoreAdditionalProjectSources=https://pkgs.dev.azure.com/dnceng/public/_packaging/test-tools/nuget/v3/index.json");
			}

			if (mode == "listFilteredLegacy") {
				var instrumentationPath = Path.Combine (projectDirectory, "TestInstrumentation.cs");
				var instrumentation = File.ReadAllText (instrumentationPath);
				int probeStart = instrumentation.IndexOf ("            if (_filterProtocolProbe)", StringComparison.Ordinal);
				int probeEnd = probeStart < 0 ? -1 : instrumentation.IndexOf ("            var writeablePath", probeStart, StringComparison.Ordinal);
				Assert.IsTrue (probeStart >= 0 && probeEnd > probeStart, "The generated instrumentation should contain the filter protocol probe.");
				instrumentation = instrumentation.Remove (probeStart, probeEnd - probeStart)
					.Replace ("    bool _filterProtocolProbe;", "", StringComparison.Ordinal)
					.Replace ("        _filterProtocolProbe = arguments?.GetString(\"filter-protocol-probe\") == \"true\";", "", StringComparison.Ordinal);
				File.WriteAllText (instrumentationPath, instrumentation);
			}

			// Build and assert 0 warnings
			Assert.IsTrue (dotnet.Build (parameters: buildParameters.ToArray ()), "`dotnet build` should succeed");
			dotnet.AssertHasNoWarnings ();

			// Run based on mode
			var runParameters = buildParameters.Select (p => $"/p:{p}").ToList ();
			if (mode == "test")
				runParameters.Add ("--report-trx");
			else if (mode is "list" or "listFiltered" or "listFilteredLegacy")
				runParameters.Add ("--list-tests");
			runParameters.Add ($"/p:Device={GetAttachedDeviceSerial ()}");
			if (mode is "listFiltered" or "listFilteredLegacy")
				runParameters.AddRange (["--", "--filter", "\"FullyQualifiedName~TestMethod1 | FullyQualifiedName~TestMethod2\""]);

			using var process = mode == "run"
				? dotnet.StartRun (waitForExit: true, parameters: runParameters.ToArray ())
				: dotnet.StartTest (parameters: runParameters.ToArray ());

			var output = new StringBuilder ();
			bool completed = process.WaitForExitAndOutput (output, TimeSpan.FromMinutes (5));

			// Write the output to a log file for debugging
			string logPath = Path.Combine (projectDirectory, $"dotnet-{mode}-output.log");
			File.WriteAllText (logPath, output.ToString ());
			TestContext.AddResultFile (logPath);

			Assert.IsTrue (completed, $"`dotnet {mode}` did not complete in time. See {logPath} for details.");

			var outputText = output.ToString ();

			if (mode == "run") {
				// Parse INSTRUMENTATION_RESULT lines from output
				int passed = ParseInstrumentationResult (outputText, "passed");
				int failed = ParseInstrumentationResult (outputText, "failed");
				int skipped = ParseInstrumentationResult (outputText, "skipped");

				Assert.AreEqual (1, passed, $"Expected 1 passed test, got {passed}. See {logPath} for details.");
				Assert.AreEqual (1, failed, $"Expected 1 failed test, got {failed}. See {logPath} for details.");
				Assert.AreEqual (1, skipped, $"Expected 1 skipped test, got {skipped}. See {logPath} for details.");
				Assert.AreNotEqual (0, process.ExitCode, $"`dotnet run` should fail when one test fails. See {logPath} for details.");
			} else if (mode == "list") {
				Assert.AreEqual (0, process.ExitCode, $"`dotnet test --list-tests` should succeed. See {logPath} for details.");
				Assert.Contains ("Discovered 3 tests", outputText, $"Output should list 3 tests. See {logPath} for details.");
			} else if (mode == "listFiltered") {
				Assert.AreEqual (0, process.ExitCode, $"Filtered discovery should succeed. See {logPath} for details.");
				Assert.Contains ("Discovered 2 tests", outputText, $"Output should list 2 tests. See {logPath} for details.");
				Assert.Contains ("TestMethod1", outputText, $"Output should contain the matching test. See {logPath} for details.");
				Assert.Contains ("TestMethod2", outputText, $"Output should contain the second matching test. See {logPath} for details.");
				Assert.DoesNotContain ("TestMethod3", outputText, $"Filtered discovery should not list unmatched tests. See {logPath} for details.");
			} else if (mode == "listFilteredLegacy") {
				Assert.AreNotEqual (0, process.ExitCode, $"Filtered discovery should reject instrumentation without filter support. See {logPath} for details.");
				Assert.Contains ("does not support filtered tests", outputText, $"Output should explain how to update old instrumentation. See {logPath} for details.");
				Assert.DoesNotContain ("Discovered 3 tests", outputText, $"Legacy instrumentation must not run unfiltered discovery. See {logPath} for details.");
			} else {
				// dotnet test reports results via MTP protocol
				// Verify non-zero exit code (there is a failing test) and stable summary counts
				Assert.AreNotEqual (0, process.ExitCode, $"`dotnet {mode}` should fail when one test fails. See {logPath} for details.");
				Assert.Contains ("succeeded: 1", outputText, $"Output should report 1 passed test. See {logPath} for details.");
				Assert.Contains ("failed: 1", outputText, $"Output should report 1 failed test. See {logPath} for details.");
				Assert.Contains ("skipped: 1", outputText, $"Output should report 1 skipped test. See {logPath} for details.");

				// Verify that a TRX file was produced by --report-trx
				var trxFiles = Directory.GetFiles (projectDirectory, "*.trx", SearchOption.AllDirectories);
				Assert.IsTrue (trxFiles.Length > 0, $"Expected at least one .trx file in {projectDirectory}. See {logPath} for details.");

				TestContext.AddResultFile (trxFiles [0]);

				var trxDoc = XDocument.Load (trxFiles [0]);
				var trxNs = trxDoc.Root?.Name.Namespace ?? XNamespace.None;
				var resultSummary = trxDoc.Root?.Element (trxNs + "ResultSummary");
				Assert.IsNotNull (resultSummary, $"TRX file should contain a ResultSummary element. File: {trxFiles [0]}");

				if (msTestPackageChannel == MSTestPackageChannel.Stable) {
					// MSTest uses the same GUID for the TRX testId and MTP test UID.
					var uids = trxDoc.Root?.Element (trxNs + "Results")?.Elements (trxNs + "UnitTestResult")
						.Where (r => (string?) r.Attribute ("testName") is "TestMethod1" or "TestMethod3")
						.Select (r => r.Attribute ("testId")?.Value)
						.ToArray ();
					Assert.IsNotNull (uids, "The baseline TRX should contain test ids for TestMethod1 and TestMethod3.");
					Assert.AreEqual (2, uids.Length);

					using var filteredProcess = dotnet.StartTest (parameters: [.. runParameters, "--", "--filter-uid", .. uids, "--report-trx-filename", "filtered.trx"]);
					var filteredOutput = new StringBuilder ();
					Assert.IsTrue (filteredProcess.WaitForExitAndOutput (filteredOutput, TimeSpan.FromMinutes (5)), $"The filtered test run timed out: {filteredOutput}");
					Assert.AreEqual (0, filteredProcess.ExitCode, filteredOutput.ToString ());

					var filteredTrx = Directory.GetFiles (projectDirectory, "filtered.trx", SearchOption.AllDirectories).Single ();
					TestContext.AddResultFile (filteredTrx);
					var filteredResults = XDocument.Load (filteredTrx).Root?.Element (trxNs + "Results")?.Elements (trxNs + "UnitTestResult").ToArray ();
					Assert.IsNotNull (filteredResults, $"Filtered TRX should contain results. File: {filteredTrx}");
					Assert.AreEqual (2, filteredResults.Length, $"Both selected tests should be reported. File: {filteredTrx}");
					var filteredNames = filteredResults.Select (r => (string?) r.Attribute ("testName")).ToArray ();
					Assert.IsTrue (filteredNames.Contains ("TestMethod1") && filteredNames.Contains ("TestMethod3"), $"Only selected tests should run. See {filteredTrx}.");

					var testMethod1Uid = trxDoc.Root?.Element (trxNs + "Results")?.Elements (trxNs + "UnitTestResult")
						.Single (r => (string?) r.Attribute ("testName") == "TestMethod1").Attribute ("testId")?.Value;
					Assert.IsNotNull (testMethod1Uid, "The baseline TRX should contain a test id for TestMethod1.");
					using var colonFilterProcess = dotnet.StartTest (parameters: [.. runParameters, "--", $"--filter-uid:{testMethod1Uid}", "--report-trx-filename", "filtered-colon.trx"]);
					var colonFilterOutput = new StringBuilder ();
					Assert.IsTrue (colonFilterProcess.WaitForExitAndOutput (colonFilterOutput, TimeSpan.FromMinutes (5)), $"The colon-form filtered test run timed out: {colonFilterOutput}");
					Assert.AreEqual (0, colonFilterProcess.ExitCode, colonFilterOutput.ToString ());

					var colonFilteredTrx = Directory.GetFiles (projectDirectory, "filtered-colon.trx", SearchOption.AllDirectories).Single ();
					TestContext.AddResultFile (colonFilteredTrx);
					var colonFilteredResults = XDocument.Load (colonFilteredTrx).Root?.Element (trxNs + "Results")?.Elements (trxNs + "UnitTestResult").ToArray ();
					Assert.IsNotNull (colonFilteredResults, $"Colon-form filtered TRX should contain results. File: {colonFilteredTrx}");
					Assert.AreEqual (1, colonFilteredResults.Length, $"The colon-form UID filter should select one test. File: {colonFilteredTrx}");
					Assert.AreEqual ("TestMethod1", (string?) colonFilteredResults [0].Attribute ("testName"), $"The colon-form UID filter should select TestMethod1. See {colonFilteredTrx}.");
				}
			}
		}

		/// <summary>
		/// An app whose only entry point is an `Android.App.Instrumentation` subclass that
		/// runs BenchmarkDotNet in-process. There is no `<activity/>`, so `dotnet run` has to
		/// resolve `$(AndroidInstrumentation)` from the generated `AndroidManifest.xml`.
		/// </summary>
		const string BenchmarkDotNetInstrumentationSource = """
			using System;
			using System.IO;
			using System.Linq;
			using BenchmarkDotNet.Attributes;
			using BenchmarkDotNet.Columns;
			using BenchmarkDotNet.Configs;
			using BenchmarkDotNet.Jobs;
			using BenchmarkDotNet.Loggers;
			using BenchmarkDotNet.Running;
			using BenchmarkDotNet.Toolchains.InProcess.NoEmit;

			namespace ${ROOT_NAMESPACE}
			{
				public class SampleBenchmarks
				{
					[Benchmark]
					public int Sum ()
					{
						int total = 0;
						for (int i = 0; i < 1000; i++)
							total += i;
						return total;
					}
				}

				[Instrumentation (Name = "${JAVA_PACKAGENAME}.BenchmarkInstrumentation")]
				public class BenchmarkInstrumentation : Instrumentation
				{
					string? benchmarkArgs;
					string? greeting;

					protected BenchmarkInstrumentation (IntPtr handle, Android.Runtime.JniHandleOwnership ownership)
						: base (handle, ownership) { }

					public override void OnCreate (Bundle? arguments)
					{
						base.OnCreate (arguments);
						benchmarkArgs = arguments?.GetString ("args");
						greeting = arguments?.GetString ("greeting");
						Console.WriteLine ($"BENCHMARK_ARGS args={benchmarkArgs} greeting={greeting}");
						Start ();
					}

					public override void OnStart ()
					{
						base.OnStart ();
						var results = new Bundle ();
						try {
							var artifacts = Path.Combine (
								Application.Context.GetExternalFilesDir (null)?.AbsolutePath ?? Path.GetTempPath (),
								"BenchmarkDotNet.Artifacts");
							// BenchmarkDotNet cannot spawn child processes on Android, so run in-process.
							// Job.Dry keeps the run to a single iteration.
							var config = ManualConfig.CreateEmpty ()
								.AddJob (Job.Dry.WithToolchain (InProcessNoEmitToolchain.Instance))
								.AddLogger (ConsoleLogger.Default)
								.AddColumnProvider (DefaultColumnProviders.Instance)
								.WithArtifactsPath (artifacts)
								.WithOptions (ConfigOptions.DisableOptimizationsValidator);
							var summary = BenchmarkRunner.Run<SampleBenchmarks> (config);
							var successfulReports = summary.Reports.Count (report => report.Success);
							var criticalValidationErrors = summary.ValidationErrors.Count (error => error.IsCritical);
							Console.WriteLine (
								$"BENCHMARKS_COMPLETE benchmarks={summary.BenchmarksCases.Length} reports={summary.Reports.Length} " +
								$"successfulReports={successfulReports} criticalValidationErrors={criticalValidationErrors}");
							results.PutInt ("benchmarks", summary.BenchmarksCases.Length);
							results.PutInt ("reports", summary.Reports.Length);
							results.PutInt ("successfulReports", successfulReports);
							results.PutInt ("criticalValidationErrors", criticalValidationErrors);
							results.PutString ("args", benchmarkArgs ?? "<null>");
							results.PutString ("greeting", greeting ?? "<null>");
							Finish (Result.Ok, results);
						} catch (Exception ex) {
							Console.WriteLine ($"BENCHMARKS_FAILED {ex}");
							results.PutString ("error", ex.ToString ());
							Finish (Result.Canceled, results);
						}
					}
				}
			}
			""";

		[TestMethod]
		public void DotNetRunBenchmarkDotNet ()
		{
			var proj = new XamarinAndroidApplicationProject {
				ProjectName = nameof (DotNetRunBenchmarkDotNet),
				RootNamespace = nameof (DotNetRunBenchmarkDotNet),
				IsRelease = false,
			};
			proj.PackageReferences.Add (new Package { Id = "BenchmarkDotNet", Version = "0.15.8" });

			// Enable verbose output from Microsoft.Android.Run for debugging
			proj.SetProperty ("_AndroidRunExtraArgs", "--verbose");

			// Replace MainActivity.cs, so the app declares an <instrumentation> and no <activity>
			proj.MainActivity = BenchmarkDotNetInstrumentationSource;

			using var builder = CreateApkBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Build (), "`dotnet build` should succeed");

			// Arguments after `--` are forwarded to `am instrument` as extras:
			// `greeting=hello` becomes `-e greeting hello`, and `--custom-flag` is
			// collected into a single `-e args "..."` extra.
			using var process = dotnet.StartRun (waitForExit: true, parameters: new [] { "--", "greeting=hello", "--custom-flag" });

			var output = new StringBuilder ();
			bool completed = process.WaitForExitAndOutput (output, TimeSpan.FromMinutes (10));

			string logPath = Path.Combine (Root, builder.ProjectDirectory, "dotnet-run-benchmarkdotnet.log");
			File.WriteAllText (logPath, output.ToString ());
			TestContext.AddResultFile (logPath);

			Assert.IsTrue (completed, $"`dotnet run` did not complete in time. See {logPath} for details.");

			var outputText = output.ToString ();
			string instrumentationError = TryParseInstrumentationStringResult (outputText, "error") ?? "<not reported>";
			// App logcat events are best-effort diagnostics; instrumentation results are authoritative.
			bool hasArgumentsLog = outputText.Contains ("BENCHMARK_ARGS", StringComparison.Ordinal);
			bool hasCompletionLog = outputText.Contains ("BENCHMARKS_COMPLETE", StringComparison.Ordinal);

			Console.Out.WriteLine (
				$"BenchmarkDotNet process diagnostics: completed={completed}, exitCode={process.ExitCode}, " +
				$"error={instrumentationError}, argumentsLog={hasArgumentsLog}, completionLog={hasCompletionLog}");

			Assert.Contains ("INSTRUMENTATION_CODE: -1", outputText,
				$"The instrumentation should have finished with Result.Ok. Error: {instrumentationError}. See {logPath} for details.");
			Assert.AreEqual (0, process.ExitCode,
				$"`dotnet run` should succeed. Instrumentation error: {instrumentationError}. See {logPath} for details.");

			int benchmarks = ParseInstrumentationResult (outputText, "benchmarks");
			int reports = ParseInstrumentationResult (outputText, "reports");
			int successfulReports = ParseInstrumentationResult (outputText, "successfulReports");
			int criticalValidationErrors = ParseInstrumentationResult (outputText, "criticalValidationErrors");
			string benchmarkArgs = ParseInstrumentationStringResult (outputText, "args");
			string greeting = ParseInstrumentationStringResult (outputText, "greeting");

			Console.Out.WriteLine (
				$"BenchmarkDotNet results: benchmarks={benchmarks}, reports={reports}, " +
				$"successfulReports={successfulReports}, criticalValidationErrors={criticalValidationErrors}, " +
				$"args={benchmarkArgs}, greeting={greeting}");

			Assert.AreEqual ("--custom-flag", benchmarkArgs,
				$"The instrumentation should receive the custom argument passed after `--`. See {logPath} for details.");
			Assert.AreEqual ("hello", greeting,
				$"The instrumentation should receive the named argument passed after `--`. See {logPath} for details.");
			Assert.AreEqual (1, benchmarks, $"BenchmarkDotNet should discover 1 benchmark, got {benchmarks}. See {logPath} for details.");
			Assert.AreEqual (1, reports, $"BenchmarkDotNet should produce 1 report, got {reports}. See {logPath} for details.");
			Assert.AreEqual (1, successfulReports, $"BenchmarkDotNet should produce 1 successful report, got {successfulReports}. See {logPath} for details.");
			Assert.AreEqual (0, criticalValidationErrors,
				$"BenchmarkDotNet should have no critical validation errors, got {criticalValidationErrors}. See {logPath} for details.");
		}

		[TestMethod]
		[CombinatorialData]
		public void DotNetRunConsoleMain (
			[CombinatorialValues ("void", "int", "Task", "Task<int>")] string returnType, [CombinatorialValues (false, true)] bool hasArguments,
			[CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool returnsExitCode = returnType == "int" || returnType == "Task<int>";
			bool isAsync = returnType.StartsWith ("Task", StringComparison.Ordinal);
			string parameters = hasArguments ? "string[] args" : "";
			string arguments = hasArguments ? "args" : """new [] { "return", "42" }""";
			var proj = new DotNetStandard {
				ProjectName = "ConsoleMain",
				Sdk = "Microsoft.NET.Sdk",
				TargetFramework = $"{XABuildConfig.LatestDotNetTargetFramework}-android",
				IsRelease = runtime == AndroidRuntime.NativeAOT,
			};
			proj.SetProperty ("OutputType", "Exe");
			proj.PackageReferences.Add (KnownPackages.MicrosoftAndroid);
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers ([DeviceAbi]);
			proj.Sources.Add (new BuildItem.Source ("Program.cs") {
				TextContent = () => $$"""
					using System;
					using System.Globalization;
					using System.Runtime.CompilerServices;
					using System.Threading;
					using System.Threading.Tasks;

					class Program
					{
						public static {{(isAsync ? "async " : "")}}{{returnType}} Main ({{parameters}})
						{
							{{(isAsync ? "await Task.Delay (50).ConfigureAwait (false);" : "")}}
							{{(returnsExitCode ? "return " : "")}}Run ({{arguments}});
						}

						static int Run (string[] args)
						{
							Console.WriteLine ($"MAIN_STARTED {args [0]} {args [1]}");
							Console.WriteLine ($"DYNAMIC_CODE={RuntimeFeature.IsDynamicCodeSupported}");
							Console.Error.WriteLine ("CONSOLE_STDERR");
							int exitCode = int.Parse (args [1], CultureInfo.InvariantCulture);
							switch (args [0]) {
							case "return":
								break;
							case "exit-code":
								Environment.ExitCode = exitCode;
								exitCode = 0;
								break;
							case "exit":
								Environment.Exit (exitCode);
								break;
							case "throw":
								Environment.ExitCode = 99;
								throw new InvalidOperationException ("CONSOLE_MAIN_EXCEPTION");
							case "thread-throw":
								Environment.ExitCode = 99;
								var thread = new Thread (() => throw new InvalidOperationException ("CONSOLE_THREAD_EXCEPTION"));
								thread.Start ();
								thread.Join ();
								break;
							case "output":
								for (int i = 2; i < args.Length; i++)
									Console.WriteLine ($"ARG{i}={Convert.ToBase64String (System.Text.Encoding.UTF8.GetBytes (args [i]))}");
								Console.Write (new string ('x', 4095) + "\U0001F30D" + new string ('x', 1_000_000));
								Console.WriteLine ("END_LARGE_OUTPUT");
								Console.Write (new string ('\uD800', 175_000));
								Console.Write ('\uD83C');
								Console.Write ('\uDF0D');
								Console.WriteLine ("END_SURROGATE_STRING");
								for (int i = 0; i < 175_000; i++)
									Console.Write ('\uD800');
								Console.Write ('\uD83C');
								Console.Write ('\uDF0D');
								Console.WriteLine ("END_SURROGATE_CHARS");
								break;
							default:
								throw new ArgumentException ($"Unknown scenario: {args [0]}");
							}
							Console.WriteLine ("MAIN_COMPLETED");
							return exitCode;
						}
					}
					""",
			});

			// R8 interprets angle brackets in output paths as property references.
			using var builder = CreateApkBuilder (Path.Combine ("temp", TestName.Replace ("<", "").Replace (">", "")));
			builder.Save (proj);
			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Build (parameters: [$"Configuration={proj.Configuration}"]),
				$"`dotnet build` should succeed. See {dotnet.BuildLogFile}.");
			string serial = RunAdbCommand ("get-serialno").Trim ();
			var scenarios = new List<(string Mode, int Value, int ExitCode)> {
				("return", 42, returnsExitCode ? 42 : 0),
			};
			if (hasArguments) {
				scenarios.AddRange ([
					("return", 0, 0),
					("exit-code", 43, returnsExitCode ? 0 : 43),
					("exit", 45, 45),
					("exit", -1, IsWindows ? -1 : 255),
					("return", 256, returnsExitCode && IsWindows ? 256 : 0),
					("throw", 0, 134),
					("thread-throw", 0, 134),
				]);
				if ((returnType == "void" && runtime == AndroidRuntime.CoreCLR) ||
						(returnType == "Task<int>" && runtime == AndroidRuntime.NativeAOT))
					scenarios.Add (("output", 0, 0));
			}

			foreach (var scenario in scenarios) {
				string value = scenario.Value.ToString (CultureInfo.InvariantCulture);
				var runArgs = new List<string> { "--configuration", proj.Configuration, "--device", serial, "--", scenario.Mode, value };
				if (scenario.Mode == "output")
					runArgs.AddRange (["\"\"", "\"with spaces\"", "\"single' and \\\"double\\\"\"", "\"H\u00e9llo \U0001F30D\"", "--no-wait"]);
				using var process = dotnet.StartRun (parameters: runArgs.ToArray ());
				var output = new StringBuilder ();
				bool completed = process.WaitForExitAndOutput (output, TimeSpan.FromMinutes (3));
				string outputText = output.ToString ();
				string logPath = Path.Combine (Root, builder.ProjectDirectory, $"run-{scenario.Mode}-{value}.log");
				File.WriteAllText (logPath, outputText);

				Assert.IsTrue (completed, $"`dotnet run` did not complete in time. See {logPath}.");
				Assert.AreEqual (scenario.ExitCode, process.ExitCode,
					$"{returnType} Main, scenario {scenario.Mode} {value}: incorrect exit code. See {logPath}.");
				Assert.Contains ($"MAIN_STARTED {scenario.Mode} {value}", outputText);
				Assert.Contains ($"DYNAMIC_CODE={runtime == AndroidRuntime.CoreCLR}", outputText);
				Assert.Contains ("STDERR: CONSOLE_STDERR", outputText);
				if (scenario.Mode == "output") {
					string[] expectedArgs = ["", "with spaces", "single' and \"double\"", "H\u00e9llo \U0001F30D", "--no-wait"];
					for (int i = 0; i < expectedArgs.Length; i++)
						Assert.Contains ($"ARG{i + 2}={Convert.ToBase64String (Encoding.UTF8.GetBytes (expectedArgs [i]))}", outputText);
					Assert.Contains (new string ('x', 4095) + "\U0001F30D" + new string ('x', 1_000_000) + "END_LARGE_OUTPUT", outputText);
					Assert.IsTrue (outputText.Contains (new string ('\uFFFD', 175_000) + "\U0001F30D" + "END_SURROGATE_STRING", StringComparison.Ordinal),
						"A string of unpaired surrogates should be streamed without losing the following surrogate pair.");
					Assert.IsTrue (outputText.Contains (new string ('\uFFFD', 175_000) + "\U0001F30D" + "END_SURROGATE_CHARS", StringComparison.Ordinal),
						"Unpaired surrogate characters should be streamed without losing the following surrogate pair.");
				}
				if (scenario.Mode == "throw" || scenario.Mode == "thread-throw") {
					string message = scenario.Mode == "throw" ? "CONSOLE_MAIN_EXCEPTION" : "CONSOLE_THREAD_EXCEPTION";
					Assert.Contains ($"STDERR: Unhandled exception. System.InvalidOperationException: {message}", outputText);
					Assert.DoesNotContain ("TargetInvocationException", outputText);
					Assert.DoesNotContain ("MAIN_COMPLETED", outputText);
				} else if (scenario.Mode != "exit") {
					Assert.Contains ("MAIN_COMPLETED", outputText);
				}
				Console.Out.WriteLine ($"{returnType} Main, {runtime}, args={hasArguments}, {scenario.Mode} {value}: exit {process.ExitCode}");
			}
		}

		[TestMethod]
		public void DotNetRunFileBasedConsoleInstallAndEdit ()
		{
			string directory = Path.Combine ("temp", TestName);
			string absoluteDirectory = Path.Combine (Root, directory);
			string sourcePath = Path.Combine (absoluteDirectory, "AndroidConsole.cs");
			var dotnet = new DotNetCLI (sourcePath);
			Assert.IsTrue (dotnet.New ("android-console"), "`dotnet new android-console` should succeed.");
			dotnet.EnvironmentVariables ["Device"] = RunAdbCommand ("get-serialno").Trim ();

			string source = File.ReadAllText (sourcePath) + "\nConsole.WriteLine ($\"PACKAGE_ID={Android.App.Application.Context.PackageName}\");\n";
			var project = new DotNetStandard ();
			project.Sources.Add (new BuildItem.Source ("AndroidConsole.cs") { TextContent = () => source });
			using var builder = CreateApkBuilder (directory);
			builder.BuiltBefore = true;
			project.Touch ("AndroidConsole.cs");
			builder.Save (project, doNotCleanupOnUpdate: true, saveProject: false);

			string RunFile ()
			{
				using var process = dotnet.StartFileBasedRun ();
				var output = new StringBuilder ();
				bool completed = process.WaitForExitAndOutput (output, TimeSpan.FromMinutes (5));
				Assert.IsTrue (completed, $"`dotnet run --file` timed out: {output}");
				Assert.AreEqual (0, process.ExitCode, $"`dotnet run --file` failed: {output}");
				return output.ToString ();
			}

			string first = RunFile ();
			Assert.Contains ("Hello, Android!", first);
			string packageLine = first.Split ('\n').First (line => line.StartsWith ("PACKAGE_ID=", StringComparison.Ordinal));
			string package = packageLine.Substring ("PACKAGE_ID=".Length).Trim ();
			Assert.Contains ("Success", RunAdbCommand ($"uninstall {package}"));
			Assert.Contains ("Hello, Android!", RunFile ());

			source = source.Replace ("Hello, Android!", "Hello, edited Android!");
			project.Touch ("AndroidConsole.cs");
			builder.Save (project, doNotCleanupOnUpdate: true, saveProject: false);
			Assert.Contains ("Hello, edited Android!", RunFile ());
		}

		[TestMethod]
		public void DotNetRunConsoleBenchmarkDotNet ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true))
				return;

			var proj = new DotNetStandard {
				ProjectName = nameof (DotNetRunConsoleBenchmarkDotNet),
				Sdk = "Microsoft.NET.Sdk",
				TargetFramework = $"{XABuildConfig.LatestDotNetTargetFramework}-android",
				IsRelease = true,
			};
			proj.SetProperty ("OutputType", "Exe");
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers ([DeviceAbi]);
			proj.PackageReferences.Add (KnownPackages.MicrosoftAndroid);
			proj.PackageReferences.Add (new Package { Id = "BenchmarkDotNet", Version = "0.15.8" });
			proj.Sources.Add (new BuildItem.Source ("Program.cs") {
				TextContent = () => """
					using System.Linq;
					using BenchmarkDotNet.Attributes;
					using BenchmarkDotNet.Configs;
					using BenchmarkDotNet.Jobs;
					using BenchmarkDotNet.Running;
					using BenchmarkDotNet.Toolchains.InProcess.Emit;

					// Job.Dry runs the benchmark once; the default job's many iterations add ~70s on an emulator.
					var config = ManualConfig.Create (DefaultConfig.Instance)
						.AddJob (Job.Dry.WithToolchain (InProcessEmitToolchain.Instance));
					var summary = BenchmarkRunner.Run<SampleBenchmarks> (config);
					return summary.Reports.Length == 1 &&
						summary.Reports [0].Success &&
						!summary.ValidationErrors.Any (error => error.IsCritical) ? 0 : 1;

					public class SampleBenchmarks
					{
						[Benchmark]
						public int Sum ()
						{
							int total = 0;
							for (int i = 0; i < 1000; i++)
								total += i;
							return total;
						}
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.Save (proj);
			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Build (parameters: ["Configuration=Release"]), $"`dotnet build` should succeed. See {dotnet.BuildLogFile}.");
			using var process = dotnet.StartRun (parameters: [
				"--configuration", "Release", "--device", RunAdbCommand ("get-serialno").Trim (),
			]);
			var output = new StringBuilder ();
			bool completed = process.WaitForExitAndOutput (output, TimeSpan.FromMinutes (5));
			string logPath = Path.Combine (Root, builder.ProjectDirectory, "dotnet-run-console-benchmarkdotnet.log");
			File.WriteAllText (logPath, output.ToString ());

			Assert.IsTrue (completed, $"`dotnet run` did not complete in time. See {logPath}.");
			Assert.AreEqual (0, process.ExitCode, $"`dotnet run` should succeed. See {logPath}.");
			Assert.Contains ("| Sum", output.ToString (), $"The benchmark summary should reach stdout. See {logPath}.");
		}

		static int ParseInstrumentationResult (string output, string key)
		{
			var value = ParseInstrumentationStringResult (output, key);
			if (!int.TryParse (value, out int result)) {
				Assert.Fail ($"INSTRUMENTATION_RESULT key '{key}' has invalid integer value '{value}'.");
			}
			return result;
		}

		static string ParseInstrumentationStringResult (string output, string key)
		{
			var value = TryParseInstrumentationStringResult (output, key);
			if (value != null)
				return value;
			Assert.Fail ($"INSTRUMENTATION_RESULT key '{key}' was not found.");
			return "";
		}

		static string? TryParseInstrumentationStringResult (string output, string key)
		{
			// Parses lines like: INSTRUMENTATION_RESULT: key=value
			var prefix = $"INSTRUMENTATION_RESULT: {key}=";
			foreach (var rawLine in output.Split ('\n')) {
				var line = rawLine.Trim ();
				if (line.StartsWith (prefix, StringComparison.Ordinal)) {
					return line.Substring (prefix.Length).Trim ();
				}
			}
			return null;
		}

		static string GetAppHelperSource (string appHelperBody, string hotReloadMessage) => $$"""
			using System;

			[assembly: System.Reflection.Metadata.MetadataUpdateHandlerAttribute (typeof (UnderTest.HotReloadService))]

			namespace UnderTest
			{
				public static class AppHelper
				{
					public static void PrintMessage ()
					{
						{{appHelperBody}}
					}
				}

				public static class HotReloadService
				{
					internal static void ClearCache (Type[]? types) { }
					internal static void UpdateApplication (Type[]? types)
					{
						Console.WriteLine ("{{hotReloadMessage}}");
					}
				}
			}
			""";
	}
}
