using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.Android.Tasks.JniRemapping;
using Microsoft.Build.Logging.StructuredLogger;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[TestCategory ("UsesDevice")]
	public class R8RuntimeRemappingTests : DeviceTest
	{
		[TestMethod]
		public void CoreClrLargeBootstrapStartsInDebug ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: false)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				EnableDefaultItems = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers ([DeviceAbi]);
			proj.SetDefaultTargetDevice ();
			proj.OtherBuildItems.Add (new BuildItem ("AndroidEnvironment", "bootstrap-env.txt") {
				TextContent = () => "CORECLR_BOOTSTRAP_ENV=from-binary-blob",
			});
			for (int i = 0; i < 5000; i++) {
				proj.OtherBuildItems.Add (new BuildItem ("RuntimeHostConfigurationOption", $"Test.Bootstrap.{i:D4}") {
					Metadata = { { "Value", new string ('v', 16) + i } },
				});
			}
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
				if (System.AppContext.GetData ("Test.Bootstrap.0000") is not string first ||
						first != "vvvvvvvvvvvvvvvv0" ||
						System.AppContext.GetData ("Test.Bootstrap.4999") is not string last ||
						last != "vvvvvvvvvvvvvvvv4999" ||
						System.Environment.GetEnvironmentVariable ("CORECLR_BOOTSTRAP_ENV") != "from-binary-blob" ||
						System.String.IsNullOrEmpty (System.AppContext.BaseDirectory))
					throw new System.InvalidOperationException ("CoreCLR bootstrap properties were not applied.");
				System.Console.WriteLine ("CORECLR_LARGE_BOOTSTRAP_SUCCESS");
				""");
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Install (proj), "The application with 5000 bootstrap properties should install.");
			var intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			byte [] bootstrap = File.ReadAllBytes (Directory.GetFiles (intermediate, "coreclr-bootstrap.bin",
				SearchOption.AllDirectories).Single ());
			Assert.IsGreaterThan (64 * 1024, bootstrap.Length);
			Assert.IsGreaterThanOrEqualTo (5003u, BitConverter.ToUInt32 (bootstrap, 20),
				"The application should retain all 5000 custom properties and three runtime-owned properties.");
			ClearAdbLogcat ();
			RunProjectAndAssert (proj, builder, doNotCleanupOnUpdate: true);
			Assert.IsTrue (MonitorAdbLogcat (
				line => line.Contains ("CORECLR_LARGE_BOOTSTRAP_SUCCESS", StringComparison.Ordinal),
				Path.Combine (Root, builder.ProjectDirectory, "coreclr-large-bootstrap.log"), timeout: 30));
		}

		void AssertR8Invocations (ProjectBuilder builder, int expected, AndroidRuntime runtime, bool obfuscationEnabled = true)
		{
			var binlog = Path.Combine (Root, builder.ProjectDirectory, $"{Path.GetFileNameWithoutExtension (builder.BuildLogFile)}.binlog");
			var build = BinaryLog.ReadBuild (binlog);
			var tasks = build.FindChildrenRecursive<Microsoft.Build.Logging.StructuredLogger.Task> ().ToList ();
			var r8 = tasks.Where (t => t.Name == "R8").ToList ();
			Assert.AreEqual (expected, r8.Count, $"Unexpected R8 invocation count in {binlog}.");
			if (expected != 1 || !obfuscationEnabled) {
				return;
			}
			string trimTargetName = runtime == AndroidRuntime.NativeAOT ? "IlcCompile" : "_RunILLink";
			var trimmingTargets = build.FindChildrenRecursive<Target> (t => t.Name == trimTargetName).ToList ();
			Assert.IsNotEmpty (trimmingTargets, $"Expected the {trimTargetName} target before R8.");
			foreach (var trimming in trimmingTargets) {
				Assert.IsLessThanOrEqualTo (r8 [0].StartTime, trimming.EndTime, "R8 must run after managed trimming/ILC.");
			}
			var blobTasks = runtime == AndroidRuntime.NativeAOT
				? build.FindChildrenRecursive<Target> (t => t.Name == "_AndroidGenerateNativeAotR8BinaryBlobs")
					.SelectMany (t => t.FindChildrenRecursive<Microsoft.Build.Logging.StructuredLogger.Task> ())
					.Where (t => t.Name == "GenerateNativeAotDataObject").ToList ()
				: tasks.Where (t => t.Name == "GenerateJniRemappingBinaryBlobs").ToList ();
			Assert.IsNotEmpty (blobTasks, "Expected binary-blob generation after R8.");
			foreach (var blob in blobTasks) {
				Assert.IsGreaterThanOrEqualTo (r8 [0].EndTime, blob.StartTime, "Binary blobs must consume the final R8 mapping.");
			}
		}

		void AssertDataOnlyNativeWork (ProjectBuilder builder, AndroidRuntime runtime)
		{
			var binlog = Path.Combine (Root, builder.ProjectDirectory, $"{Path.GetFileNameWithoutExtension (builder.BuildLogFile)}.binlog");
			var build = BinaryLog.ReadBuild (binlog);
			var links = build.FindChildrenRecursive<Microsoft.Build.Logging.StructuredLogger.Task> (t =>
				t.Name == "LinkNativeAotSharedLibrary" || t.Name == "LinkNativeRuntime").ToList ();
			Assert.AreEqual (runtime == AndroidRuntime.NativeAOT ? 1 : 0, links.Count,
				"Data-only updates relink the NativeAOT app but not CoreCLR.");
			Assert.IsEmpty (build.FindChildrenRecursive<Microsoft.Build.Logging.StructuredLogger.Task> (t => t.Name == "IlcCompile"),
				"Updating static data must not recompile managed ILC output.");
		}

		[TestMethod]
		public void NativeAotEmptyExplicitRemappingRuns ()
		{
			const AndroidRuntime runtime = AndroidRuntime.NativeAOT;
			const bool release = true;
			if (IgnoreUnsupportedConfiguration (runtime, release))
				return;
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = release,
				OtherBuildItems = {
					new BuildItem ("_AndroidRemapMembers", "empty-remap.xml") { TextContent = () => "<replacements />" },
				},
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new [] { DeviceAbi });
			proj.SetDefaultTargetDevice ();
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}",
				"""Console.WriteLine ("EMPTY_REMAP_SUCCESS");""");
			using var builder = CreateApkBuilder ();
			builder.Save (proj);
			string sourceManifest = Path.Combine (Root, builder.ProjectDirectory, "Properties", "AndroidManifest.xml");
			string? package = (string?)XDocument.Load (sourceManifest).Root?.Attribute ("package");
			Assert.AreEqual (proj.PackageName, package);
			Console.Out.WriteLine ($"Installing fixture package '{package}' from '{sourceManifest}' to '{Environment.GetEnvironmentVariable ("ADB_TARGET")}'.");
			Assert.IsTrue (builder.Install (proj));
			try {
				var intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
				Assert.IsEmpty (Directory.GetFiles (intermediate, "libbinary_blobs.so", SearchOption.AllDirectories));
				Assert.AreEqual ("false",
					File.ReadAllText (Directory.GetFiles (intermediate, "remapping-data.stamp", SearchOption.AllDirectories).Single ()));
				ClearAdbLogcat ();
				RunProjectAndAssert (proj, builder, doNotCleanupOnUpdate: true);
				Assert.IsTrue (MonitorAdbLogcat (line => line.Contains ("EMPTY_REMAP_SUCCESS", StringComparison.Ordinal),
					Path.Combine (Root, builder.ProjectDirectory, "empty-remap.log"), timeout: 30));
			} finally {
				Assert.IsTrue (builder.Uninstall (proj));
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR, false)]
		[DataRow (AndroidRuntime.CoreCLR, true)]
		[DataRow (AndroidRuntime.NativeAOT, false)]
		[DataRow (AndroidRuntime.NativeAOT, true)]
		public void ObfuscatedMembersRun (AndroidRuntime runtime, bool compress)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime, "r8remapping")) {
				IsRelease = true,
				EnableDefaultItems = true,
				OtherBuildItems = {
					new AndroidItem.AndroidJavaSource ("RuntimePeer.java") {
						Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
						Metadata = {
							{ "Bind", "True" },
						},
						TextContent = () => """
							package example;

							public class RuntimePeer {
								public int value = 7;
								public static int staticValue = 11;
								public RuntimePeer () {}
								public RuntimePeer echo (RuntimePeer other) { return other; }
								public static RuntimePeer create () { return new RuntimePeer (); }
								public static Object createHidden () { return new HiddenPeer (); }
								public int add (int amount) { return value + amount; }
								public int add (String text) { return value + text.length (); }
								public int unusedMethod () { return -1; }
								public NestedPeer createNested () { return new NestedPeer (); }

								public static class NestedPeer {
									public int answer () { return 42; }
								}
							}

							class HiddenPeer extends RuntimePeer {
								public int hiddenValue = 23;
								public HiddenPeer () {}
								public int hiddenAdd () { return hiddenValue + 2; }
							}

							class ReflectionPeer {}
							""",
					},
				},
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new [] { DeviceAbi });
			proj.SetDefaultTargetDevice ();
			if (runtime == AndroidRuntime.NativeAOT) {
				proj.OtherBuildItems.Add (new BuildItem ("AndroidEnvironment", "nativeaot-bootstrap-env.txt") {
					TextContent = () => "DOTNET_GCHeapHardLimit=4000000\nNATIVEAOT_UTF8=caf\u00e9-\ud83d\ude80\n",
				});
			}
			proj.SetProperty ("AndroidLinkTool", "r8");
			proj.SetProperty ("AllowUnsafeBlocks", "true");
			proj.SetProperty ("TrimMode", "full");
			proj.SetProperty ("AndroidR8ObfuscationMode", "runtime-remapping");
			if (compress)
				proj.SetProperty ("_AndroidR8CompressBinaryBlobs", "true");
			proj.SetProperty ("AndroidCreateProguardMappingFile", "false");
			proj.SetProperty ("ProguardConfigFiles", "r8-custom.pro");
			const string reflectionRules = "-keep class example.ReflectionPeer { *; }";
			string extraRules = reflectionRules;
			proj.OtherBuildItems.Add (new BuildItem ("None", "r8-custom.pro") {
				TextContent = () => extraRules,
			});
			proj.Sources.Add (new BuildItem.Source ("HiddenPeerBinding.cs") {
				TextContent = () => """
					using System;
					using System.Diagnostics.CodeAnalysis;
					using Android.Runtime;
					using Java.Interop;

					[Register ("example/HiddenPeer", DoNotGenerateAcw = true)]
					public class HiddenPeerBinding : Example.RuntimePeer
					{
						static readonly JniPeerMembers _members = new XAPeerMembers ("example/HiddenPeer", typeof (HiddenPeerBinding));
						public override JniPeerMembers JniPeerMembers => _members;
						protected override IntPtr ThresholdClass => _members.JniPeerType.PeerReference.Handle;
						protected override Type ThresholdType => _members.ManagedPeerType;

						public HiddenPeerBinding () {}
						public HiddenPeerBinding (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) {}

						[Register ("hiddenValue")]
						public int HiddenValue {
							get => _members.InstanceFields.GetInt32Value ("hiddenValue.I", this);
							set => _members.InstanceFields.SetValue ("hiddenValue.I", this, value);
						}

						[Register ("hiddenAdd", "()I", "")]
						public unsafe int HiddenAdd () => _members.InstanceMethods.InvokeVirtualInt32Method ("hiddenAdd.()I", this, null);

						[DynamicDependency (DynamicallyAccessedMemberTypes.PublicConstructors, typeof (HiddenPeerBinding))]
						public static Type GetBindingType () => typeof (HiddenPeerBinding);
					}
					""",
			});
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
				using var peer = new Example.RuntimePeer ();
				peer.Value = 13;
				Example.RuntimePeer.StaticValue = 17;
				using var created = Example.RuntimePeer.Create ();
				var echoed = peer.Echo (created);
				using var hidden = Example.RuntimePeer.CreateHidden ();
				using var nested = peer.CreateNested ();
				using var constructedHidden = new HiddenPeerBinding ();
				using var reflectionClass = Java.Lang.Class.ForName ("example.ReflectionPeer");
				IntPtr reflectionHandle = Android.Runtime.JNIEnv.FindClass ("example/ReflectionPeer");
				Android.Runtime.JNIEnv.DeleteGlobalRef (reflectionHandle);
				var boundHidden = (HiddenPeerBinding) hidden;
				boundHidden.HiddenValue = 29;
				if (peer.Add (2) != 15 || peer.Add ("abc") != 16 ||
						Example.RuntimePeer.StaticValue != 17 || echoed.Value != 7 ||
						boundHidden.HiddenAdd () != 31 || constructedHidden.HiddenValue != 23 ||
						boundHidden.Add (1) != 8 ||
						nested is null || nested.Answer () != 42 ||
						nested.GetType () != typeof (Example.RuntimePeer.NestedPeer) ||
						echoed.GetType () != typeof (Example.RuntimePeer) ||
						hidden.GetType () != HiddenPeerBinding.GetBindingType ())
					throw new InvalidOperationException ("Obfuscated JNI lookup returned an incorrect value or managed type.");
				Console.WriteLine ("R8_RUNTIME_REMAP_SUCCESS");
				""");
			if (runtime == AndroidRuntime.NativeAOT) {
				proj.MainActivity = proj.MainActivity.Replace ("""Console.WriteLine ("R8_RUNTIME_REMAP_SUCCESS");""", """
					using (var compressed = new System.IO.MemoryStream ()) {
						byte [] bytes = System.Text.Encoding.UTF8.GetBytes ("managed-compression");
						using (var writer = new System.IO.Compression.GZipStream (compressed,
								System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
							writer.Write (bytes, 0, bytes.Length);
						compressed.Position = 0;
						using var reader = new System.IO.Compression.GZipStream (compressed, System.IO.Compression.CompressionMode.Decompress);
						using var decoded = new System.IO.MemoryStream ();
						reader.CopyTo (decoded);
						if (System.Text.Encoding.UTF8.GetString (decoded.ToArray ()) != "managed-compression")
							throw new System.InvalidOperationException ("Managed BCL compression must remain available on NativeAOT.");
					}
					if (System.GC.GetGCMemoryInfo ().TotalAvailableMemoryBytes != 67108864 ||
							System.Environment.GetEnvironmentVariable ("NATIVEAOT_UTF8") != "caf\u00e9-\ud83d\ude80")
						throw new System.InvalidOperationException ("NativeAOT bootstrap was not applied before runtime initialization.");
					Console.WriteLine ("R8_RUNTIME_REMAP_SUCCESS");
					""");
			}

			using var builder = CreateApkBuilder ();
			builder.Save (proj);
			string sourceManifest = Path.Combine (Root, builder.ProjectDirectory, "Properties", "AndroidManifest.xml");
			string? package = (string?)XDocument.Load (sourceManifest).Root?.Attribute ("package");
			Assert.AreEqual (proj.PackageName, package);
			Console.Out.WriteLine ($"Installing fixture package '{package}' from '{sourceManifest}' to '{Environment.GetEnvironmentVariable ("ADB_TARGET")}'.");
			void AssertAppRuns (string logFile)
			{
				ClearAdbLogcat ();
				RunProjectAndAssert (proj, builder, doNotCleanupOnUpdate: true);
				Assert.IsTrue (MonitorAdbLogcat (
					line => line.Contains ("R8_RUNTIME_REMAP_SUCCESS", StringComparison.Ordinal),
					Path.Combine (Root, builder.ProjectDirectory, logFile),
					timeout: 30), "Constructors, overloads, fields, and peer return values should work.");
			}
			Assert.IsTrue (builder.Install (proj), "Obfuscated app should build and install.");
			try {
				AssertR8Invocations (builder, 1, runtime);
				var intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
				string blobTarget = runtime == AndroidRuntime.NativeAOT
					? "_AndroidGenerateNativeAotR8BinaryBlobs" : "_AndroidGenerateR8BinaryBlobs";
				var remapFiles = Directory.GetFiles (intermediate, "r8-jni-remap.xml", SearchOption.AllDirectories);
				Assert.IsNotEmpty (remapFiles, "A compact runtime remapping file should be generated.");
				var elements = remapFiles.SelectMany (file => XDocument.Load (file).Root.Elements ()).ToList ();
				Assert.IsTrue (elements.Any (e => e.Name == "replace-method" &&
					(string) e.Attribute ("source-method-name") == "add" &&
					(string) e.Attribute ("source-method-signature") == "(I)I" &&
					(string) e.Attribute ("target-method-name") != "add"), "The exercised methods must really be obfuscated.");
				foreach (var name in new [] { "value", "staticValue", "hiddenValue" }) {
					Assert.IsFalse (elements.Any (e =>
						e.Name == "replace-field" &&
						(string) e.Attribute ("source-field-name") == name &&
						(string) e.Attribute ("target-field-name") != name),
						$"{runtime} must preserve the exercised field '{name}' to avoid inherited lookup collisions.");
				}
				Assert.Contains ("-keepclassmembernames class * { <fields>; }",
					File.ReadAllText (Path.Combine (intermediate, "proguard", "proguard_xamarin.cfg")),
					$"{runtime} runtime-remapping must preserve field names to avoid inherited lookup collisions.");
				foreach (string name in new [] { "example/RuntimePeer", "example/RuntimePeer$NestedPeer" }) {
					Assert.IsTrue (elements.Any (e => e.Name == "replace-type" &&
						(string) e.Attribute ("from") == name &&
						(string) e.Attribute ("to") is string target && target != name),
						$"Managed-to-Java binding must exercise renamed public class '{name}'.");
				}
				Assert.IsTrue (elements.Any (e => e.Name == "replace-type" &&
					(string) e.Attribute ("from") == "example/HiddenPeer" &&
					(string) e.Attribute ("to") != "example/HiddenPeer"), "Java-to-managed activation must exercise a genuinely renamed class.");
				var hiddenType = (string) elements.First (e => e.Name == "replace-type" &&
					(string) e.Attribute ("from") == "example/HiddenPeer").Attribute ("to");
				Assert.IsTrue (elements.Any (e => e.Name == "replace-method" &&
					(string) e.Attribute ("source-type") == hiddenType &&
					(string) e.Attribute ("source-method-name") == "hiddenAdd" &&
					(string) e.Attribute ("target-method-name") != "hiddenAdd"), "Method lookups must use the renamed owner.");
				Assert.IsFalse (elements.Any (e => (string) e.Attribute ("source-method-name") == "unusedMethod"),
					"An unused method on a retained type must not occupy the runtime table.");
				var binaryBlob = Directory.GetFiles (intermediate,
					runtime == AndroidRuntime.CoreCLR ? "libbinary_blobs.so" : "remapping-data.o", SearchOption.AllDirectories).Single ();
				byte [] data = File.ReadAllBytes (binaryBlob);
				int envelope = data.AsSpan ().IndexOf (new byte [] { 0x42, 0x4c, 0x42, 0x42 });
				Assert.IsGreaterThanOrEqualTo (0, envelope, "The ELF must contain the remapping payload.");
				Assert.AreEqual (runtime == AndroidRuntime.CoreCLR && compress ? 1 : 0, BitConverter.ToUInt16 (data, envelope + 6),
					"NativeAOT must ignore the private compression opt-in and read its linked data directly.");
				if (runtime == AndroidRuntime.NativeAOT) {
					byte [] bootstrap = File.ReadAllBytes (Directory.GetFiles (intermediate, "nativeaot-bootstrap.o", SearchOption.AllDirectories).Single ());
					int bootstrapEnvelope = bootstrap.AsSpan ().IndexOf (new byte [] { 0x42, 0x4c, 0x42, 0x42 });
					Assert.IsGreaterThanOrEqualTo (0, bootstrapEnvelope);
					Assert.AreEqual (0, BitConverter.ToUInt16 (bootstrap, bootstrapEnvelope + 6),
						"NativeAOT bootstrap configuration must remain raw even when the CoreCLR compression opt-in is set.");
				}

				AssertAppRuns ("r8-runtime-remap.log");

				var aaptRules = Path.Combine (intermediate, "aapt_rules.txt");
				string? originalAaptRules = null;
				if (runtime == AndroidRuntime.NativeAOT) {
					Assert.IsTrue (File.Exists (aaptRules));
					originalAaptRules = File.ReadAllText (aaptRules);
				}
				var blobTimestamp = File.GetLastWriteTimeUtc (binaryBlob);
				Assert.IsTrue (builder.Build (proj), "A no-op build should succeed.");
				AssertR8Invocations (builder, 0, runtime);
				Assert.IsTrue (builder.Output.IsTargetSkipped ("_CompileToDalvik"));
				Assert.IsTrue (builder.Output.IsTargetSkipped (blobTarget));
				Assert.AreEqual (blobTimestamp, File.GetLastWriteTimeUtc (binaryBlob), "A no-op build must not rewrite the data library.");

				if (runtime == AndroidRuntime.NativeAOT) {
					Assert.IsTrue (builder.Output.IsTargetSkipped ("_AndroidGenerateNativeAotR8Remapping"));
					Assert.IsTrue (builder.Output.IsTargetSkipped ("_AndroidGenerateNativeAotR8BinaryBlobs"));
					Assert.IsTrue (builder.Output.IsTargetSkipped ("_AndroidLinkNativeAotSharedLibrary"));
					Assert.IsTrue (File.Exists (aaptRules), "IncrementalClean must retain AAPT keep rules.");
					Assert.AreEqual (originalAaptRules, File.ReadAllText (aaptRules));

					File.Delete (aaptRules);
					Assert.IsTrue (builder.Build (proj), "Missing resource keep rules should be regenerated.");
					AssertR8Invocations (builder, 1, runtime);
					Assert.IsTrue (File.Exists (aaptRules));
					Assert.AreEqual (originalAaptRules, File.ReadAllText (aaptRules));
					Assert.IsFalse (builder.Output.IsTargetSkipped ("_CreateBaseApk"));
				}

				string? ilcObject = runtime == AndroidRuntime.NativeAOT
					? Directory.GetFiles (intermediate, $"{proj.ProjectName}.o", SearchOption.AllDirectories).Single () : null;
				var ilcTimestamp = ilcObject == null ? default : File.GetLastWriteTimeUtc (ilcObject);
				File.Delete (binaryBlob);
				Assert.IsTrue (builder.Build (proj), "A missing binary-blob library should be regenerated.");
				AssertR8Invocations (builder, 0, runtime);
				Assert.IsTrue (File.Exists (binaryBlob));
				CollectionAssert.AreEqual (data, File.ReadAllBytes (binaryBlob), "Recovery must reproduce the same remapping payload.");
				Assert.IsFalse (builder.Output.IsTargetSkipped (blobTarget));
				AssertDataOnlyNativeWork (builder, runtime);
				if (ilcObject != null)
					Assert.AreEqual (ilcTimestamp, File.GetLastWriteTimeUtc (ilcObject), "Recovering the data library must not recompile IL.");

				var finalMapping = Path.Combine (intermediate, "r8-jni-final-mapping.txt");
				Assert.IsTrue (File.Exists (finalMapping));
				File.Delete (finalMapping);
				Assert.IsTrue (builder.Build (proj), "A missing final mapping must rerun R8, not reuse stale tables.");
				AssertR8Invocations (builder, 1, runtime);
				Assert.IsTrue (File.Exists (finalMapping));
				Assert.IsTrue (File.Exists (binaryBlob));
				Assert.IsFalse (builder.Output.IsTargetSkipped (blobTarget));
				AssertDataOnlyNativeWork (builder, runtime);
				CollectionAssert.AreEqual (data, File.ReadAllBytes (binaryBlob));

				extraRules = reflectionRules + "\n-keepclassmembernames class example.RuntimePeer { public int add(int); }";
				proj.Touch ("r8-custom.pro");
				Assert.IsTrue (builder.Install (proj), "Changed R8 rules must update the binary blobs.");
				AssertR8Invocations (builder, 1, runtime);
				CollectionAssert.AreNotEqual (data, File.ReadAllBytes (binaryBlob), "Changed member mappings must change the payload.");
				var changedElements = Directory.GetFiles (intermediate, "r8-jni-remap.xml", SearchOption.AllDirectories)
					.SelectMany (file => XDocument.Load (file).Root.Elements ()).ToList ();
				var changedMapping = R8Mapping.Load (finalMapping);
				Assert.IsTrue (changedMapping.TryGetRenamedMethod ("example/RuntimePeer", "add", ["int"], "int", out string keptMethod));
				Assert.AreEqual ("add", keptMethod, "The changed rule should preserve the int overload's name.");
				Assert.IsFalse (changedElements.Any (e => e.Name == "replace-method" &&
					(string) e.Attribute ("source-method-name") == "add" &&
					(string) e.Attribute ("source-method-signature") == "(I)I" &&
					(string) e.Attribute ("target-method-name") != "add"),
					"The changed rule should not rename the int overload.");
				Assert.IsTrue (changedElements.Any (e => e.Name == "replace-method" &&
					(string) e.Attribute ("source-method-name") == "add" &&
					(string) e.Attribute ("source-method-signature") == "(Ljava/lang/String;)I" &&
					(string) e.Attribute ("target-method-name") != "add"),
					"The other exercised overload should remain remapped.");
				AssertAppRuns ("r8-changed-rules.log");

				proj.SetProperty ("AndroidR8ObfuscationMode", "disabled");
				Assert.IsTrue (builder.Install (proj), "Disabling obfuscation should rebuild and install the baseline.");
				AssertR8Invocations (builder, 1, runtime, obfuscationEnabled: false);
				Assert.Contains ("-dontobfuscate", File.ReadAllText (Path.Combine (intermediate, "proguard", "proguard_xamarin.cfg")));
				using (var apk = ZipFile.OpenRead (Path.Combine (Root, builder.ProjectDirectory,
					proj.OutputPath, $"{proj.PackageName}-Signed.apk"))) {
					Assert.AreEqual (runtime == AndroidRuntime.CoreCLR,
						apk.GetEntry ($"lib/{DeviceAbi}/libbinary_blobs.so") != null,
						"Disabling obfuscation must leave CoreCLR's bootstrap library, but remove NativeAOT's remapping-only library.");
				}
				AssertAppRuns ("r8-disabled.log");
			} finally {
				builder.BuildLogFile = "uninstall.log";
				Assert.IsTrue (builder.Uninstall (proj), "Obfuscated app should uninstall.");
			}
		}
	}
}
