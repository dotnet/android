using Microsoft.Build.Framework;
using Microsoft.Build.Logging;
using Mono.Cecil;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;
using Microsoft.Android.Build.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class IncrementalBuildTest : BaseTest
	{
		static string HashFile (string path) => Files.HashFile (TaskEnvironment.Fallback.GetAbsolutePath (path));

		[TestMethod]
		public void AaptRulesRemainInR8ConfigurationAfterIncrementalBuild ()
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				Imports = {
					CreateAaptRulesImport (),
				},
			};
			proj.SetRuntime (runtime);
			proj.SetProperty (proj.ReleaseProperties, KnownProperties.AndroidLinkTool, "r8");
			proj.SetProperty (proj.ReleaseProperties, "TrimMode", "full");
			var javaSource = "public class Extra { }";
			proj.OtherBuildItems.Add (new AndroidItem.AndroidJavaSource ("Extra.java") {
				TextContent = () => javaSource,
				Encoding = Encoding.ASCII,
				MetadataValues = "Bind=False",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Initial build should succeed.");
			var rulesFile = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath, "aapt_rules.txt");
			Assert.IsTrue (File.Exists (rulesFile));
			Assert.IsTrue (builder.LastBuildOutput.Any (line => line.Contains ("AaptRulesInR8Configuration=") && line.Contains ("aapt_rules.txt")),
				"The initial R8 configuration should contain the merged AAPT2 rules.");

			javaSource = "public class Extra { public static final int Value = 1; }";
			proj.Touch ("Extra.java");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Incremental build should succeed.");
			builder.Output.AssertTargetIsSkipped ("_CreateBaseApk");
			builder.Output.AssertTargetIsNotSkipped ("_CompileJava");
			builder.Output.AssertTargetIsNotSkipped ("_CompileToDalvik");
			Assert.IsTrue (builder.LastBuildOutput.Any (line => line.Contains ("AaptRulesInR8Configuration=") && line.Contains ("aapt_rules.txt")),
				"The incremental R8 configuration should still contain the merged AAPT2 rules.");
			Assert.IsTrue (File.Exists (rulesFile), "IncrementalClean should preserve the merged AAPT2 rules.");

			javaSource = "public class Extra { public static final int Value = 2; }";
			proj.Touch ("Extra.java");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Subsequent incremental build should succeed.");
			builder.Output.AssertTargetIsSkipped ("_CreateBaseApk");
			builder.Output.AssertTargetIsNotSkipped ("_CompileToDalvik");
			Assert.IsTrue (builder.LastBuildOutput.Any (line => line.Contains ("AaptRulesInR8Configuration=") && line.Contains ("aapt_rules.txt")),
				"Subsequent R8 builds should still receive the merged AAPT2 rules.");
		}

		[TestMethod]
		public void AarConsumerRulesRemainInR8ConfigurationAfterAppProjectTimestampChange ()
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				OtherBuildItems = {
					new AndroidItem.AndroidAarLibrary ("consumer-rules.aar") {
						BinaryContent = CreateAarWithProguardRules,
					},
					new AndroidItem.AndroidJavaSource ("Extra.java") {
						TextContent = () => "public class Extra { }",
						Encoding = Encoding.ASCII,
						MetadataValues = "Bind=False",
					},
				},
			};
			proj.SetRuntime (runtime);
			proj.SetProperty (proj.ReleaseProperties, KnownProperties.AndroidLinkTool, "r8");
			proj.SetProperty (proj.ReleaseProperties, "TrimMode", "full");

			using var builder = CreateApkBuilder ();
			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.Build (proj), "Initial build should succeed.");

			var cacheFile = builder.Output.GetIntermediaryPath ("libraryprojectimports.cache");
			var projectFile = Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath);
			File.SetLastWriteTimeUtc (projectFile, DateTime.UtcNow.AddMinutes (2));

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false),
				"Build after touching the project file should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("_ResolveLibraryProjectImports");
			var rules = ReadCache (cacheFile).ProguardConfigFiles ?? [];
			Assert.AreEqual (1, rules.Length, "The AAR consumer rule should remain in the imports cache.");
			var proguardFile = Path.GetFullPath (rules [0].ItemSpec);
			Assert.IsTrue (File.Exists (proguardFile));

			// Force a subsequent R8 invocation to verify the rule recovered from the cache is passed through.
			proj.Touch ("Extra.java");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false),
				"Build after the timestamp-only project-file change should succeed.");
			Assert.IsTrue (HasR8ProguardConfigInput (builder.LastBuildOutput, proguardFile),
				$"R8 should receive '{proguardFile}' through --pg-conf after touching the project file.");
		}

		static byte [] CreateAarWithProguardRules ()
		{
			using var stream = new MemoryStream ();
			using (var aar = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				using var entry = aar.CreateEntry ("proguard.txt").Open ();
				using var writer = new StreamWriter (entry);
				writer.WriteLine ("-keep class java.lang.String { *; }");
			}
			return stream.ToArray ();
		}

		static bool HasR8ProguardConfigInput (IEnumerable<string> buildOutput, string proguardFile)
		{
			var lines = buildOutput.Select (line => line.Trim ()).ToArray ();
			for (int i = 0; i < lines.Length - 1; i++) {
				if (lines [i].EndsWith ("--pg-conf", StringComparison.Ordinal) &&
					lines [i + 1].EndsWith (proguardFile, StringComparison.OrdinalIgnoreCase)) {
					return true;
				}
			}
			return false;
		}

		[TestMethod]
		[CombinatorialData]
		public void AaptRulesAreRegeneratedAfterDeletion (bool updateJavaSource)
		{
			var path = Path.Combine ("temp", TestName);
			var library = new XamarinAndroidBindingProject {
				IsRelease = true,
				ProjectName = "JavaLibrary",
				OtherBuildItems = {
					new AndroidItem.AndroidJavaSource ("KeptActivity.java") {
						TextContent = () => """
							package example;
							public class KeptActivity extends android.app.Activity { }
							""",
						Encoding = Encoding.ASCII,
						MetadataValues = "Bind=True",
					},
					new AndroidItem.AndroidJavaSource ("KeptView.java") {
						TextContent = () => """
							package example;
							public class KeptView extends android.widget.Button {
								public KeptView (android.content.Context context, android.util.AttributeSet attributes) {
									super (context, attributes);
								}
							}
							""",
						Encoding = Encoding.ASCII,
						MetadataValues = "Bind=True",
					},
				},
			};
			library.SetRuntime (AndroidRuntime.CoreCLR);
			using var libraryBuilder = CreateDllBuilder (Path.Combine (path, library.ProjectName));
			Assert.IsTrue (libraryBuilder.Build (library), "The Java library build should succeed.");
			var libraryJar = libraryBuilder.Output.GetIntermediaryPath (Path.Combine ("binding", "bin", $"{library.ProjectName}.jar"));
			Assert.IsTrue (File.Exists (libraryJar));

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				Imports = {
					CreateAaptRulesImport (),
				},
				LayoutMain = """
					<example.KeptView xmlns:android="http://schemas.android.com/apk/res/android"
					    android:id="@+id/myButton"
					    android:layout_width="match_parent"
					    android:layout_height="match_parent" />
					""",
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty (proj.ReleaseProperties, KnownProperties.AndroidLinkTool, "r8");
			proj.SetProperty (proj.ReleaseProperties, "TrimMode", "full");
			proj.AndroidManifest = proj.AndroidManifest.Replace ("</application>",
				"""<activity android:name="example.KeptActivity" android:exported="false" /></application>""");
			// Include only the JAR so generated keeps for managed peers or app-authored Java cannot root these types.
			proj.OtherBuildItems.Add (new AndroidItem.AndroidLibrary ("JavaLibrary.jar") {
				BinaryContent = () => File.ReadAllBytes (libraryJar),
				MetadataValues = "Bind=False",
			});
			var javaSource = "public class Extra { }";
			proj.OtherBuildItems.Add (new AndroidItem.AndroidJavaSource ("Extra.java") {
				TextContent = () => javaSource,
				Encoding = Encoding.ASCII,
				MetadataValues = "Bind=False",
			});

			using var builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName));
			builder.BuildLogFile = "initial-build.log";
			Assert.IsTrue (builder.Build (proj), "Initial build should succeed.");
			var rulesFile = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath, "aapt_rules.txt");
			var packagedResources = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "packaged_resources"));
			AssertRulesAndJavaMembers ();

			builder.BuildLogFile = "unchanged-build.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "An unchanged build should succeed.");
			builder.Output.AssertTargetIsSkipped ("_CreateBaseApk");
			builder.Output.AssertTargetIsSkipped ("_CompileToDalvik");
			File.Delete (rulesFile);

			if (updateJavaSource) {
				javaSource = "public class Extra { public static final int Value = 1; }";
				proj.Touch ("Extra.java");
			}
			builder.BuildLogFile = "recovery-build.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "The damaged incremental build should succeed.");
			Assert.IsTrue (File.Exists (rulesFile), "Missing AAPT2 rules should be regenerated even when resources have not changed.");
			builder.Output.AssertTargetIsNotSkipped ("_PrepareCreateBaseApk");
			builder.Output.AssertTargetIsNotSkipped ("_CreateBaseApk");
			builder.Output.AssertTargetIsNotSkipped ("_CompileToDalvik");
			AssertRulesAndJavaMembers ();

			var repairedRulesTimestamp = File.GetLastWriteTimeUtc (rulesFile);
			var repairedResourcesTimestamp = File.GetLastWriteTimeUtc (packagedResources);
			builder.BuildLogFile = "recovered-no-change-build.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "An unchanged build after recovery should succeed.");
			builder.Output.AssertTargetIsSkipped ("_PrepareCreateBaseApk");
			builder.Output.AssertTargetIsSkipped ("_CreateBaseApk");
			builder.Output.AssertTargetIsSkipped ("_CompileJava");
			builder.Output.AssertTargetIsSkipped ("_CompileToDalvik");
			Assert.AreEqual (repairedRulesTimestamp, File.GetLastWriteTimeUtc (rulesFile), "Recovery should not repeatedly regenerate keep rules.");
			Assert.AreEqual (repairedResourcesTimestamp, File.GetLastWriteTimeUtc (packagedResources), "Recovery should not repeatedly relink resources.");

			File.Delete (rulesFile);
			foreach (var parameter in new [] { "AndroidLinkTool=", "AndroidApplication=false", "DesignTimeBuild=true" }) {
				builder.BuildLogFile = $"excluded-{parameter.Split ('=') [0]}.log";
				Assert.IsTrue (builder.RunTarget (proj, "_CreateBaseApkInputs", doNotCleanupOnUpdate: true, parameters: [parameter], saveProject: false),
					$"Collecting inputs with {parameter} should succeed.");
				Assert.IsTrue (File.Exists (packagedResources), $"{parameter} should not invalidate packaged resources.");
				Assert.AreEqual (repairedResourcesTimestamp, File.GetLastWriteTimeUtc (packagedResources),
					$"{parameter} should not touch packaged resources.");
				Assert.IsFalse (File.Exists (rulesFile), $"{parameter} should not regenerate keep rules.");
			}

			void AssertRulesAndJavaMembers ()
			{
				Assert.IsTrue (File.Exists (rulesFile));
				var rules = File.ReadAllText (rulesFile);
				Assert.Contains ("example.KeptActivity", rules, "AAPT2 should keep the manifest-only activity.");
				Assert.Contains ("example.KeptView", rules, "AAPT2 should keep the layout-only view.");
				Assert.IsTrue (builder.LastBuildOutput.Any (line => line.Contains ("AaptRulesInR8Configuration=") && line.Contains ("aapt_rules.txt")),
					"R8 should receive the merged AAPT2 rules.");
				var dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
				var dexDump = DexUtils.GetDexDump (dexFile, AndroidSdkPath);
				Assert.IsTrue (DexUtils.ContainsClass ("Lexample/KeptActivity;", dexDump), "R8 should preserve the manifest-only activity.");
				Assert.IsTrue (DexUtils.ContainsClassWithMethod ("Lexample/KeptView;", "<init>", "(Landroid/content/Context;Landroid/util/AttributeSet;)V", dexDump),
					"R8 should preserve the layout-only view and its inflation constructor.");
			}
		}

		static Import CreateAaptRulesImport ()
		{
			return new Import (() => "CheckAaptRules.targets") {
				TextContent = () => """
					<Project>
					  <Target Name="_ReportAaptRulesInR8Configuration" AfterTargets="_CalculateProguardConfigurationFiles">
					    <Message Importance="high" Text="AaptRulesInR8Configuration=@(_ProguardConfiguration->WithMetadataValue('Filename', 'aapt_rules'))" />
					  </Target>
					</Project>
					""",
			};
		}

		[TestMethod]
		[CombinatorialData]
		public void BasicApplicationRepetitiveBuild ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);

			using var builder = CreateApkBuilder ();
			builder.BuildLogFile = "initial-build.log";
			Assert.IsTrue (builder.Build (proj), "Initial build should succeed.");
			string outputDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath);
			string [] packageFormats = isRelease ? ["aab", "apk"] : ["apk"];
			var packages = packageFormats.Select (format => Path.Combine (outputDirectory, $"{proj.PackageName}-Signed.{format}")).ToArray ();
			var originalResourceTables = packages.Select (ReadPackagedResourceTable).ToArray ();
			AssertUnchangedBuild ("unchanged-build.log");

			var item = proj.AndroidResources.First (x => x.Include () == "Resources\\values\\Strings.xml");
			// R8 removes unused strings from the bundle; change the string referenced by Main.axml.
			item.TextContent = () => proj.StringsXml.Replace ("Hello World, Click Me!", "Hello from the resource rebuild check");
			proj.Touch ("Resources\\values\\Strings.xml");
			builder.BuildLogFile = "resource-change-build.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Build after a resource change should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("_Sign");
			for (int i = 0; i < packages.Length; i++) {
				var updatedResourceTable = ReadPackagedResourceTable (packages [i]);
				Assert.IsFalse (originalResourceTables [i].SequenceEqual (updatedResourceTable),
					$"Changing resources should update the packaged resource table in {packages [i]}.");
			}
			AssertUnchangedBuild ("unchanged-after-resource-change-build.log");

			byte [] ReadPackagedResourceTable (string package)
			{
				using var archive = ZipFile.OpenRead (package);
				string entryName = Path.GetExtension (package) == ".aab" ? "base/resources.pb" : "resources.arsc";
				var entry = archive.GetEntry (entryName) ?? throw new InvalidOperationException ($"Missing {entryName} in {package}.");
				using var stream = entry.Open ();
				using var contents = new MemoryStream ();
				stream.CopyTo (contents);
				return contents.ToArray ();
			}

			void AssertUnchangedBuild (string logFile)
			{
				var hashes = packages.Select (HashFile).ToArray ();
				var writeTimes = packages.Select (File.GetLastWriteTimeUtc).ToArray ();
				builder.BuildLogFile = logFile;
				Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Unchanged build should succeed.");
				foreach (var target in new [] { "CoreCompile", "_CompileJava", "_CompileToDalvik", "_Sign" }) {
					builder.Output.AssertTargetIsSkipped (target);
				}
				if (runtime == AndroidRuntime.NativeAOT) {
					builder.Output.AssertTargetIsSkipped ("IlcCompile");
				} else {
					builder.Output.AssertTargetIsSkipped ("_GeneratePackageManagerJava");
					builder.Output.AssertTargetIsSkipped ("_AndroidGenerateCoreClrBootstrap");
				}
				var binlog = Path.ChangeExtension (Path.Combine (Root, builder.ProjectDirectory, builder.BuildLogFile), ".binlog");
				Assert.IsTrue (File.Exists (binlog), $"Build log '{binlog}' should exist.");
				var tasks = new HashSet<string> ();
				var replay = new BinaryLogReplayEventSource ();
				replay.TaskStarted += (_, task) => tasks.Add (task.TaskName);
				replay.Replay (binlog);
				foreach (var task in new [] { "Csc", "Aapt2Compile", "Aapt2Link", "D8", "R8", "GenerateTrimmableTypeMap",
					"BuildArchive", "BuildAppBundle", "AndroidApkSigner", "AndroidSignPackage" }) {
					Assert.IsFalse (tasks.Contains (task), $"An unchanged build should not execute {task}.");
				}
				Assert.AreSequenceEqual (hashes, packages.Select (HashFile).ToArray (), "An unchanged build should preserve package contents.");
				Assert.AreSequenceEqual (writeTimes, packages.Select (File.GetLastWriteTimeUtc).ToArray (), "An unchanged build should not rewrite packages.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BasicApplicationRepetitiveReleaseBuild ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject () { IsRelease = isRelease };
			proj.SetRuntime (runtime);
			string compilationTarget = runtime == AndroidRuntime.NativeAOT ? "IlcCompile" : KnownTargets.LinkAssembliesShrink;
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build failed");
				string outputDirectory = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath);
				string [] packages = [
					Path.Combine (outputDirectory, $"{proj.PackageName}-Signed.aab"),
					Path.Combine (outputDirectory, $"{proj.PackageName}-Signed.apk"),
				];
				var packageHashes = packages.Select (HashFile).ToArray ();
				var packageWriteTimes = packages.Select (File.GetLastWriteTimeUtc).ToArray ();

				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "second build failed");
				b.Output.AssertTargetIsSkipped ("CoreCompile");
				b.Output.AssertTargetIsSkipped ("_Sign");
				b.Output.AssertTargetIsSkipped (compilationTarget);
				Assert.AreSequenceEqual (packageHashes, packages.Select (HashFile).ToArray (), "An unchanged build should preserve package contents.");
				Assert.AreSequenceEqual (packageWriteTimes, packages.Select (File.GetLastWriteTimeUtc).ToArray (), "An unchanged build should not rewrite packages.");

				// A timestamp-only touch can produce identical binaries and legitimately skip signing.
				proj.MainActivity = proj.DefaultMainActivity.Replace ("count = 1;", "count = 2;");
				proj.Touch ("MainActivity.cs");
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "third build failed");
				b.Output.AssertTargetIsNotSkipped ("CoreCompile");
				b.Output.AssertTargetIsNotSkipped (compilationTarget);
				b.Output.AssertTargetIsNotSkipped ("_Sign");
				if (runtime == AndroidRuntime.CoreCLR) {
					b.Output.AssertTargetIsPartiallyBuilt ("_CompressAssemblies");
				}
				for (int i = 0; i < packages.Length; i++) {
					Assert.AreNotEqual (packageHashes [i], HashFile (packages [i]), $"Changing reachable code should update {packages [i]}.");
				}
				packageHashes = packages.Select (HashFile).ToArray ();
				packageWriteTimes = packages.Select (File.GetLastWriteTimeUtc).ToArray ();

				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "fourth build failed");
				b.Output.AssertTargetIsSkipped ("CoreCompile");
				b.Output.AssertTargetIsSkipped (compilationTarget);
				b.Output.AssertTargetIsSkipped ("_Sign");
				Assert.AreSequenceEqual (packageHashes, packages.Select (HashFile).ToArray (), "An unchanged build after a code change should preserve package contents.");
				Assert.AreSequenceEqual (packageWriteTimes, packages.Select (File.GetLastWriteTimeUtc).ToArray (), "An unchanged build after a code change should not rewrite packages.");
			}
		}

		[TestMethod]
		public void JniRemappingCountsSurviveIncrementalBuild ()
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new AndroidItem._AndroidRemapMembers ("Remap.xml") {
						Encoding = Encoding.UTF8,
						TextContent = () => """
<replacements>
  <replace-type from="android/app/Activity" to="example/RemapActivity" />
  <replace-method
      source-type="example/RemapActivity"
      source-method-name="onCreate"
      target-type="example/RemapActivity"
      target-method-name="onMyCreate"
      target-method-instance-to-static="false" />
</replacements>
""",
					},
				},
			};
			proj.SetRuntime (runtime);
			proj.MainActivity = proj.DefaultMainActivity;

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build failed");
				AssertJniRemappingCounts (proj, b, expectedTypeCount: 1, expectedMethodCount: 1);
				var remapSourceTimestamps = GetJniRemappingBlobTimestamps (proj, b);

				proj.MainActivity += Environment.NewLine + "// Force an incremental C# rebuild.";
				proj.Touch ("MainActivity.cs");
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "second build failed");
				AssertJniRemappingCounts (proj, b, expectedTypeCount: 1, expectedMethodCount: 1);
				AssertJniRemappingBlobTimestamps (remapSourceTimestamps);
			}
		}

		void AssertJniRemappingCounts (XamarinAndroidApplicationProject proj, ProjectBuilder builder, uint expectedTypeCount, uint expectedMethodCount)
		{
			string objDirPath = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			foreach (string abi in proj.GetRuntimeIdentifiersAsAbis ()) {
				string remapPath = Path.Combine (objDirPath, "binary-blobs", abi, "libbinary_blobs.so");
				Assert.IsTrue (File.Exists (remapPath));
				byte [] elf = File.ReadAllBytes (remapPath);
				Assert.IsTrue (elf.AsSpan (0, 4).SequenceEqual (new byte [] { 0x7f, (byte)'E', (byte)'L', (byte)'F' }));
				int envelope = elf.AsSpan ().IndexOf (new byte [] { 0x42, 0x4c, 0x42, 0x42 });
				Assert.IsGreaterThanOrEqualTo (0, envelope, $"Missing remapping payload for {abi}.");
				Assert.IsGreaterThanOrEqualTo (envelope + 16 + 56, elf.Length);
				Assert.AreEqual (0, BinaryPrimitives.ReadUInt16LittleEndian (elf.AsSpan (envelope + 6, 2)), "The default table should be uncompressed.");
				Assert.AreEqual (expectedTypeCount, BinaryPrimitives.ReadUInt32LittleEndian (elf.AsSpan (envelope + 16, 4)));
				Assert.AreEqual (expectedMethodCount, BinaryPrimitives.ReadUInt32LittleEndian (elf.AsSpan (envelope + 24, 4)));
			}
		}

		[TestMethod]
		public void UnchangedCoreClrBootstrapDoesNotRegenerateOnNextBuild ()
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifier ("arm64-v8a");
			proj.MainActivity = proj.DefaultMainActivity;

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Initial build should succeed.");
			string intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			string bootstrap = Directory.GetFiles (intermediate, "coreclr-bootstrap.bin", SearchOption.AllDirectories).Single ();
			byte [] contents = File.ReadAllBytes (bootstrap);
			DateTime timestamp = File.GetLastWriteTimeUtc (bootstrap);

			proj.MainActivity = proj.MainActivity.Replace ("clicks", "CLICKS");
			proj.Touch ("MainActivity.cs");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Changed assembly should rebuild.");
			builder.Output.AssertTargetIsNotSkipped ("_AndroidGenerateCoreClrBootstrap");
			builder.Output.AssertTargetIsSkipped ("_GeneratePackageManagerJava");
			Assert.AreSequenceEqual (contents, File.ReadAllBytes (bootstrap));
			Assert.AreEqual (timestamp, File.GetLastWriteTimeUtc (bootstrap), "Unchanged XCFG must retain its timestamp.");

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "No-op build should succeed.");
			builder.Output.AssertTargetIsSkipped ("_AndroidGenerateCoreClrBootstrap");
			builder.Output.AssertTargetIsSkipped ("_GeneratePackageManagerJava");

			File.Delete (bootstrap);
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Missing bootstrap must be regenerated.");
			builder.Output.AssertTargetIsNotSkipped ("_AndroidGenerateCoreClrBootstrap");
			builder.Output.AssertTargetIsSkipped ("_GeneratePackageManagerJava");
			Assert.AreSequenceEqual (contents, File.ReadAllBytes (bootstrap));

			string stamp = Directory.GetFiles (intermediate, "_AndroidGenerateCoreClrBootstrap.stamp", SearchOption.AllDirectories).Single ();
			File.Delete (stamp);
			Assert.IsTrue (builder.Build (proj), "A deleted bootstrap stamp must be recovered.");
			builder.Output.AssertTargetIsNotSkipped ("_AndroidGenerateCoreClrBootstrap");
			builder.Output.AssertTargetIsSkipped ("_GeneratePackageManagerJava");

			File.Delete (bootstrap);
			Directory.CreateDirectory (bootstrap);
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), "A failed bootstrap write must fail the build.");
			Assert.IsFalse (File.Exists (stamp), "Failure must invalidate the previous bootstrap stamp.");
			Directory.Delete (bootstrap);
			builder.ThrowOnBuildFailure = true;
			Assert.IsTrue (builder.Build (proj), "Generation must recover after a failed write.");
			Assert.AreSequenceEqual (contents, File.ReadAllBytes (bootstrap));
			Assert.IsTrue (builder.Clean (proj));
			Assert.IsFalse (File.Exists (bootstrap));
			Assert.IsFalse (File.Exists (stamp));
		}

		[TestMethod]
		public void CoreClrBootstrapInputsAreIndependentOfJavaResources ()
		{
			string environment = "BOOTSTRAP_INPUT=first";
			var runtimeOption = new BuildItem ("RuntimeHostConfigurationOption", "Bootstrap.Feature") {
				Metadata = { { "Value", "first-feature" } },
			};
			var proj = new XamarinAndroidApplicationProject {
				OtherBuildItems = {
					new AndroidItem.AndroidEnvironment ("bootstrap.env") { TextContent = () => environment },
					runtimeOption,
				},
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifier ("arm64-v8a");
			proj.SetProperty ("EmbedAssembliesIntoApk", "true");
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj));
			string intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			string bootstrap = Directory.GetFiles (intermediate, "coreclr-bootstrap.bin", SearchOption.AllDirectories).Single ();
			byte [] contents = File.ReadAllBytes (bootstrap);
			void AssertBinaryChange ()
			{
				Assert.IsTrue (builder.Build (proj));
				builder.Output.AssertTargetIsNotSkipped ("_AndroidGenerateCoreClrBootstrap");
				builder.Output.AssertTargetIsSkipped ("_GeneratePackageManagerJava");
				byte [] changed = File.ReadAllBytes (bootstrap);
				Assert.AreNotSequenceEqual (contents, changed);
				contents = changed;
			}

			environment = "BOOTSTRAP_INPUT=second";
			proj.Touch ("bootstrap.env");
			AssertBinaryChange ();
			Assert.AreEqual ("second", EnvironmentHelper.ReadCoreClrBootstrap (intermediate).EnvironmentVariables ["BOOTSTRAP_INPUT"]);
			runtimeOption.Metadata ["Value"] = "second-feature";
			AssertBinaryChange ();
			Assert.Contains ("second-feature", Encoding.UTF8.GetString (contents));
			var library = new AndroidItem.AndroidNativeLibrary ("native/arm64-v8a/libbootstrap.so") {
				BinaryContent = () => File.ReadAllBytes (Path.Combine (XABuildPaths.TestAssemblyOutputDirectory, "android-arm64", "libtest-jni-library.so")),
			};
			proj.OtherBuildItems.Add (library);
			AssertBinaryChange ();
			Assert.IsTrue (EnvironmentHelper.ReadCoreClrBootstrap (intermediate).Preloads.Entries.Any (entry => entry.LibraryName == "libbootstrap.so"));
			proj.SetProperty ("AndroidIgnoreAllJniPreload", "true");
			AssertBinaryChange ();
			Assert.IsFalse (EnvironmentHelper.ReadCoreClrBootstrap (intermediate).Preloads.Entries.Any (entry => entry.LibraryName == "libbootstrap.so"));
			proj.OtherBuildItems.Remove (library);
			AssertBinaryChange ();
			Assert.IsTrue (builder.Build (proj));
			builder.Output.AssertTargetIsSkipped ("_AndroidGenerateCoreClrBootstrap");
			builder.Output.AssertTargetIsSkipped ("_GeneratePackageManagerJava");
			proj.SetProperty ("AssemblyName", "RenamedBootstrapApp");
			Assert.IsTrue (builder.Build (proj));
			builder.Output.AssertTargetIsNotSkipped ("_GeneratePackageManagerJava");
			Assert.Contains ("RenamedBootstrapApp.dll", File.ReadAllText (
				Directory.GetFiles (intermediate, "MonoPackageManager_Resources.java", SearchOption.AllDirectories).Single ()));
		}

		[TestMethod]
		public void NoChangeBuildKeepsDynamicJniRegistrationDisabled ()
		{
			var proj = new XamarinAndroidApplicationProject {
				OtherBuildItems = {
					new AndroidItem._AndroidRemapMembers ("Remap.xml") {
						Encoding = Encoding.UTF8,
						TextContent = () => """
<replacements>
  <replace-type from="android/app/Activity" to="example/RemapActivity" />
</replacements>
""",
					},
				},
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers (new [] { "arm64-v8a" });

			using (var builder = CreateApkBuilder ()) {
				Assert.IsTrue (builder.Build (proj), "first build should have succeeded.");
				AssertDynamicJniRegistrationDisabled (proj, builder);

				Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "second build should have succeeded.");
				builder.Output.AssertTargetIsSkipped ("_GenerateJavaStubs");
				builder.Output.AssertTargetIsSkipped ("_GeneratePackageManagerJava");
				builder.Output.AssertTargetIsSkipped ("_AndroidGenerateCoreClrBootstrap");
				AssertDynamicJniRegistrationDisabled (proj, builder);
			}
		}

		void AssertDynamicJniRegistrationDisabled (XamarinAndroidApplicationProject proj, ProjectBuilder builder)
		{
			string objDirPath = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			EnvironmentHelper.ReadCoreClrBootstrap (objDirPath);
			Assert.IsEmpty (Directory.GetFiles (Path.Combine (objDirPath, "android"), "*.ll"),
				"Dynamic registration should not depend on generated LLVM sources.");
		}

		Dictionary<string, DateTime> GetJniRemappingBlobTimestamps (XamarinAndroidApplicationProject proj, ProjectBuilder builder)
		{
			string objDirPath = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath, "binary-blobs");
			var timestamps = new Dictionary<string, DateTime> (StringComparer.Ordinal);
			foreach (string abi in proj.GetRuntimeIdentifiersAsAbis ()) {
				string path = Path.Combine (objDirPath, abi, "libbinary_blobs.so");
				Assert.IsTrue (File.Exists (path));
				timestamps.Add (path, File.GetLastWriteTimeUtc (path));
			}
			return timestamps;
		}

		void AssertJniRemappingBlobTimestamps (Dictionary<string, DateTime> expectedTimestamps)
		{
			foreach (var expectedTimestamp in expectedTimestamps) {
				Assert.AreEqual (
					expectedTimestamp.Value,
					File.GetLastWriteTimeUtc (expectedTimestamp.Key),
					$"{expectedTimestamp.Key} should not be touched when regenerated with unchanged contents."
				);
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void CheckNothingIsDeletedByIncrementalClean (bool enableMultiDex, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			var proj = new XamarinAndroidApplicationProject () {
				ProjectName = "App1",
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			if (enableMultiDex)
				proj.SetProperty ("AndroidEnableMultiDex", "True");
			using (var b = CreateApkBuilder (path)) {
				//To be sure we are at a clean state
				var projectDir = Path.Combine (Root, b.ProjectDirectory);
				if (Directory.Exists (projectDir))
					Directory.Delete (projectDir, true);

				Assert.IsTrue (b.Build (proj), "First should have succeeded" );
				var intermediate = Path.Combine (projectDir, proj.IntermediateOutputPath);
				var output = Path.Combine (projectDir, proj.OutputPath);
				var fileWrites = Path.Combine (intermediate, $"{proj.ProjectName}.csproj.FileListAbsolute.txt");
				Assert.IsTrue (File.Exists (fileWrites));
				var expected = File.ReadAllText (fileWrites);
				var files = Directory.EnumerateFiles (intermediate, "*", SearchOption.AllDirectories).ToList ();
				files.AddRange (Directory.EnumerateFiles (output, "*", SearchOption.AllDirectories));

				//Touch a few files, do an incremental build
				var filesToTouch = new [] {
 					Path.Combine (intermediate, "build.props"),
 					Path.Combine (intermediate, $"{proj.ProjectName}.pdb"),
 				};
				foreach (var file in filesToTouch) {
					Assert.IsTrue (File.Exists (file));
					File.SetLastWriteTimeUtc (file, DateTime.UtcNow);
				}
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Second should have succeeded");
				b.Output.AssertTargetIsNotSkipped ("_CleanMonoAndroidIntermediateDir");
				var stampFiles = Path.Combine (intermediate, "stamp", "_ResolveLibraryProjectImports.stamp");
				Assert.IsTrue (File.Exists (stampFiles), $"{stampFiles} should exist!");
				var libraryProjectImports = Path.Combine (intermediate, "libraryprojectimports.cache");
				Assert.IsTrue (File.Exists (libraryProjectImports), $"{libraryProjectImports} should exist!");

				//No changes
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Third should have succeeded");
				Assert.IsFalse (b.Output.IsTargetSkipped ("IncrementalClean"), "`IncrementalClean` should have run!");
				foreach (var file in files) {
					Assert.IsTrue (File.Exists (file), $"{file} should not have been deleted!" );
				}
				Assert.IsTrue (File.Exists (fileWrites));
				var actual = File.ReadAllText (fileWrites);
				Assert.AreEqual (expected, actual, $"`{fileWrites}` has changes!");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void CheckResourceDirectoryDoesNotGetHosed ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			// do a release build
			// Change one of the build properties.
			// do another build. it should NOT hose the resource directory.
			var proj = new XamarinAndroidApplicationProject () {
				ProjectName = "App1",
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue(b.Build (proj), "First should have succeeded");
				Assert.IsFalse (
					b.Output.IsTargetSkipped ("_GenerateAndroidResourceDir"),
					"the _GenerateAndroidResourceDir target should not be skipped");
				File.SetLastWriteTimeUtc (Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, "build.props"),
					DateTime.UtcNow);
				Assert.IsTrue(b.Build (proj), "Second should have succeeded");
				Assert.IsFalse (
					b.Output.IsTargetSkipped ("_GenerateAndroidResourceDir"),
					"the _GenerateAndroidResourceDir target should not be skipped");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void IncrementalCleanDuringClean ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject () {
				ProjectName = "App1",
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				b.Target = "Compile";
				Assert.IsTrue(b.Build (proj), "DesignTime Build should have succeeded");
				var designTimeDesigner = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, "designtime", "_Microsoft.Android.Resource.Designer.dll");
				Assert.IsTrue (File.Exists (designTimeDesigner), $"{designTimeDesigner} should have been created.");
				b.Target = "Build";
				Assert.IsTrue(b.Build (proj), "Build should have succeeded");
				Assert.IsTrue (File.Exists (designTimeDesigner), $"{designTimeDesigner} should still exist after Build.");
				b.Target = "Clean";
				Assert.IsTrue(b.Build (proj), "Clean should have succeeded");
				Assert.IsTrue (File.Exists (designTimeDesigner), $"{designTimeDesigner} should still exist after Clean.");
				b.Target = "Compile";
				Assert.IsTrue(b.Build (proj), "Build should have succeeded");
				Assert.IsTrue (File.Exists (designTimeDesigner), $"{designTimeDesigner} should still exist after Compile.");
				b.Target = "Build";
				Assert.IsTrue(b.Build (proj), "Build should have succeeded");
				Assert.IsTrue (File.Exists (designTimeDesigner), $"{designTimeDesigner} should still exist after second Build.");
				Assert.IsTrue(b.Build (proj), "Build should have succeeded");
				Assert.IsTrue (File.Exists (designTimeDesigner), $"{designTimeDesigner} should still exist after third Build.");
				b.Target = "Compile";
				Assert.IsTrue(b.Build (proj), "Build should have succeeded");
				Assert.IsTrue (File.Exists (designTimeDesigner), $"{designTimeDesigner} should still exist after second Compile.");
				b.Target = "Clean";
				Assert.IsTrue(b.Build (proj), "Clean should have succeeded");
				Assert.IsTrue (File.Exists (designTimeDesigner), $"{designTimeDesigner} should still exist after second Clean.");
				b.Target = "ReBuild";
				Assert.IsTrue(b.Build (proj), "ReBuild should have succeeded");
				Assert.IsTrue (File.Exists (designTimeDesigner), $"{designTimeDesigner} should still exist after ReBuild.");
			}

		}

		static IEnumerable<TestDataRow<AndroidRuntime>> Get_LibraryIncrementalBuildData ()
		{
			foreach (AndroidRuntime runtime in new [] { AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT }) {
				yield return new (runtime) {
					TestCategories = runtime == AndroidRuntime.CoreCLR ? ["NightlyOnly"] : [],
				};
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_LibraryIncrementalBuildData))]
		public void LibraryIncrementalBuild (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var lib = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				ProjectName = "Lib",
				Sources = {
					new BuildItem.Source ("Class1.cs") {
						TextContent = () => "public class Class1 { }",
					}
				},
			};
			lib.SetRuntime (runtime);
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (lib), "first build should have succeeded.");
				var aarPath = Path.Combine (Root, b.ProjectDirectory, lib.OutputPath, $"{lib.ProjectName}.aar");
				Assert.IsTrue (File.Exists (aarPath));
				lib.Touch ("Class1.cs");
				Assert.IsTrue (b.Build (lib), "second build should have succeeded.");
				Assert.IsTrue (File.Exists (aarPath));
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AllProjectsHaveSameOutputDirectory ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var testPath = Path.Combine ("temp", TestName);
			var sb = new SolutionBuilder ("AllProjectsHaveSameOutputDirectory.sln") {
				SolutionPath = Path.Combine (Root, testPath),
			};

			var app1 = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				ProjectName = "App1",
				PackageName = "com.companyname.App1",
				OutputPath = Path.Combine ("..","bin","Debug"),
			};
			app1.SetRuntime (runtime);
			sb.Projects.Add (app1);
			var app2 = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				ProjectName = "App2",
				PackageName = "com.companyname.App2",
				OutputPath = Path.Combine ("..","bin","Debug"),
			};
			app2.SetRuntime (runtime);
			sb.Projects.Add (app2);
			var parameters = isRelease ? new [] { "Configuration=Release" } : [];
			Assert.IsTrue (sb.Build (parameters), "Build of solution should have succeeded");
			Assert.IsTrue (sb.ReBuild (parameters), "ReBuild of solution should have succeeded");
			sb.Dispose ();
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildSolutionWithMultipleProjectsInParallel ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var testPath = Path.Combine ("temp", TestName);
			var sb = new SolutionBuilder("BuildSolutionWithMultipleProjects.sln") {
				SolutionPath = Path.Combine (Root, testPath),
				MaxCpuCount = 4,
			};

			for (int i=1; i <= 4; i++) {
				var app1 = new XamarinAndroidApplicationProject () {
					ProjectName = $"App{i}",
					PackageName = $"com.companyname.App{i}",
					IsRelease = isRelease,
				};

				app1.SetRuntime (runtime);
				sb.Projects.Add (app1);
			}
			sb.BuildingInsideVisualStudio = false;
			var parameters = runtime == AndroidRuntime.NativeAOT ? new [] { "Configuration=Release" } : [];
			Assert.IsTrue (sb.Build (parameters), "Build of solution should have succeeded");
			Assert.IsTrue (sb.ReBuild (parameters), "ReBuild of solution should have succeeded");
			sb.Dispose ();
		}

		[TestMethod]
		[CombinatorialData]
		public void JavacTaskDoesNotRunOnSecondBuild ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var app = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				ProjectName = "App",
				OtherBuildItems = {
					new AndroidItem.AndroidJavaSource ("TestMe.java") {
						TextContent = () => @"package com.android.test;
public class TestMe {
	public TestMe createTestMe () {
		return new TestMe ();
	}
}",
						Encoding = Encoding.ASCII,
						MetadataValues = "Bind=False",
					}
				},
			};
			app.SetRuntime (runtime);

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (app), "First build should have succeeded");
				Assert.IsFalse (
					b.Output.IsTargetSkipped ("_CompileJava"),
					"the _CompileJava target should not be skipped");
				Assert.IsFalse (
					b.Output.IsTargetSkipped ("_BuildApkEmbed"),
					"the _BuildApkEmbed target should not be skipped");
				var expectedOutput = Path.Combine (Root, b.ProjectDirectory, app.IntermediateOutputPath, "android", "bin", "classes",
					"com", "android", "test", "TestMe.class");
				Assert.IsTrue (File.Exists (expectedOutput), string.Format (CultureInfo.InvariantCulture, "{0} should exist.", expectedOutput));
				Assert.IsTrue (b.Build (app), "Second build should have succeeded");
				Assert.IsTrue (
					b.Output.IsTargetSkipped ("_CompileJava"),
					"the _CompileJava target should be skipped");
				Assert.IsTrue (
					b.Output.IsTargetSkipped ("_BuildApkEmbed"),
					"the _BuildApkEmbed target should be skipped");
				Assert.IsTrue (File.Exists (expectedOutput), string.Format (CultureInfo.InvariantCulture, "{0} should exist.", expectedOutput));
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void ResolveNativeLibrariesInManagedReferences ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			string abi = runtime switch {
				AndroidRuntime.CoreCLR => "arm64-v8a",
				AndroidRuntime.NativeAOT => "arm64-v8a",
				_ => throw new NotSupportedException ($"Unsupported runtime '{runtime}'")
			};

			var lib = new XamarinAndroidLibraryProject () {
				ProjectName = "Lib",
				IsRelease = isRelease,
				ProjectGuid = Guid.NewGuid ().ToString (),
				OtherBuildItems = {
					new BuildItem (AndroidBuildActions.EmbeddedNativeLibrary, $"libs/{abi}/libfoo.so") {
						TextContent = () => string.Empty,
						Encoding = Encoding.ASCII,
					}
				},
				Sources = {
					new BuildItem.Source ("Class1.cs") {
						TextContent= () => @"
using System;
namespace Lib
{
	public class Class1
	{
		public Class1 ()
		{
		}
	}
}"
					},
				},
			};
			lib.SetRuntime (runtime);
			var so = lib.OtherBuildItems.First (x => x.Include () == $"libs/{abi}/libfoo.so");

			var lib2 = new XamarinAndroidLibraryProject () {
				ProjectName = "Lib2",
				ProjectGuid = Guid.NewGuid ().ToString (),
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem (AndroidBuildActions.EmbeddedNativeLibrary, $"libs/{abi}/libfoo2.so") {
						TextContent = () => string.Empty,
						Encoding = Encoding.ASCII,
					},
					new BuildItem.ProjectReference (@"..\Lib\Lib.csproj", "Lib", lib.ProjectGuid) {
					}
				},
				Sources = {
					new BuildItem.Source ("Class2.cs") {
						TextContent= () => @"
using System;
namespace Lib2
{
	public class Class2
	{
		public Class2 ()
		{
			var c = new Lib.Class1 ();
		}
	}
}"
					},
				},
			};
			lib2.SetRuntime (runtime);
			var path = Path.Combine (Root, "temp", TestName);
			using (var libbuilder = CreateDllBuilder (Path.Combine (path, "Lib"))) {

				Assert.IsTrue (libbuilder.Build (lib), "lib 1st. build failed");

				using (var libbuilder2 = CreateDllBuilder (Path.Combine (path, "Lib2"))) {

					Assert.IsTrue (libbuilder2.Build (lib2), "lib 1st. build failed");

					var app = new XamarinAndroidApplicationProject () { ProjectName = "App",
						IsRelease = isRelease,
						OtherBuildItems = {
							new BuildItem.ProjectReference (@"..\Lib2\Lib2.csproj", "Lib2", lib2.ProjectGuid),
						}
					};
					app.SetRuntime (runtime);

					app.SetRuntimeIdentifier (abi);

					using (var builder = CreateApkBuilder (Path.Combine (path, "App"))) {
						Assert.IsTrue (builder.Build (app), "app 1st. build failed");

						// TODO: appending of the RID to the output path should probably be fixed in the project class instead of here (and elsewhere)
						string apkFile = Path.Combine (Root, builder.ProjectDirectory, app.OutputPath);
						if (runtime == AndroidRuntime.CoreCLR || runtime == AndroidRuntime.NativeAOT) {
							apkFile = Path.Combine (apkFile, MonoAndroidHelper.AbiToRid (abi));
						}
						apkFile = Path.Combine (apkFile, app.PackageName + "-Signed.apk");

						var libfoo = ZipHelper.ReadFileFromZip (apkFile, $"lib/{abi}/libfoo.so");
						Assert.IsNotNull (libfoo, "libfoo.so should exist in the .apk");

						so.TextContent = () => "newValue";
						so.Timestamp = DateTimeOffset.UtcNow;
						Assert.IsTrue (libbuilder.Build (lib), "lib 2nd. build failed");
						Assert.IsTrue (libbuilder2.Build (lib2), "lib 2nd. build failed");
						Assert.IsTrue (builder.Build (app), "app 2nd. build failed");

						Assert.IsNotNull (libfoo, "libfoo.so should exist in the .apk");

						libfoo = ZipHelper.ReadFileFromZip (apkFile, $"lib/{abi}/libfoo.so");
						Assert.AreEqual (so.TextContent ().Length, libfoo.Length, "compressed size mismatch");
						var libfoo2 = ZipHelper.ReadFileFromZip (apkFile, $"lib/{abi}/libfoo2.so");
						Assert.IsNotNull (libfoo2, "libfoo2.so should exist in the .apk");
						Directory.Delete (path, recursive: true);
					}
				}
			}
		}

		//https://github.com/dotnet/android/issues/2247
		[TestMethod]
		[CombinatorialData]
		public void AppProjectTargetsDoNotBreak ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			var targets = new List<(string target, bool ignoreOnNAOT)> {
				("_GeneratePackageManagerJava", true),
				("_AndroidGenerateCoreClrBootstrap", true),
				("_ResolveLibraryProjectImports", false),
				("_CleanIntermediateIfNeeded", false),
			};

			var proj = new XamarinFormsAndroidApplicationProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem.NoActionResource ("UnnamedProject.dll.config") {
						TextContent = () => "<?xml version='1.0' ?><configuration/>",
						Metadata = {
							{ "CopyToOutputDirectory", "PreserveNewest"},
						}
					}
				}
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (["x86_64"]);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should succeed");
				foreach (var target in targets) {
					Assert.IsFalse (b.Output.IsTargetSkipped (target.target), $"`{target}` should *not* be skipped!");
				}

				var output = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath);
				var intermediate = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath);
				var filesToTouch = new List<string> {
					Path.Combine (intermediate, "..", "project.assets.json"),
					Path.Combine (intermediate, "build.props"),
					Path.Combine (intermediate, $"{proj.ProjectName}.dll"),
					Path.Combine (intermediate, $"{proj.ProjectName}.pdb"),
					Path.Combine (output, $"{proj.ProjectName}.dll.config"),
				};

				foreach (string abi in proj.GetRuntimeIdentifiersAsAbis ()) {
					if (runtime != AndroidRuntime.NativeAOT) {
						filesToTouch.Add (Path.Combine (intermediate, "android", "assets", abi, $"{proj.ProjectName}.dll"));
					} else {
						filesToTouch.Add (Path.Combine (intermediate, MonoAndroidHelper.AbiToRid (abi), "linked", $"{proj.ProjectName}.dll"));
					}
				}

				foreach (var file in filesToTouch) {
					Assert.IsTrue (File.Exists (file));
					File.SetLastWriteTimeUtc (file, DateTime.UtcNow);
				}

				//NOTE: second build, targets will run because inputs changed
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "second build should succeed");
				foreach (var target in targets) {
					b.Output.AssertTargetIsNotSkipped (target.target);
				}

				//NOTE: third build, targets should certainly *not* run! there are no changes
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "third build should succeed");
				foreach (var target in targets) {
					if (runtime == AndroidRuntime.NativeAOT && target.ignoreOnNAOT) {
						continue;
					}

					b.Output.AssertTargetIsSkipped (target.target);
				}
				b.Output.AssertTargetIsSkipped ("CoreCompile");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void LibraryProjectTargetsDoNotBreak ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var targets = new [] {
				"_CreateAar",
			};

			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				Sources = {
					new BuildItem.Source ("Class1.cs") {
						TextContent= () => "public class Class1 { }"
					},
				},
				OtherBuildItems = {
					new AndroidItem.EmbeddedNativeLibrary ("foo\\armeabi-v7a\\libtest.so") {
						BinaryContent = () => new byte [10],
						MetadataValues = "Link=libs\\armeabi-v7a\\libtest.so",
					},
					new AndroidItem.EmbeddedNativeLibrary ("foo\\x86\\libtest.so") {
						BinaryContent = () => new byte [10],
						MetadataValues = "Link=libs\\x86\\libtest.so",
					},
					new AndroidItem.AndroidAsset ("Assets\\foo.txt") {
						TextContent =  () => "bar",
					},
				},
			};
			proj.SetRuntime (runtime);
			using (var b = CreateDllBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should succeed");
				foreach (var target in targets) {
					Assert.IsFalse (b.Output.IsTargetSkipped (target), $"`{target}` should *not* be skipped!");
				}

				WaitFor (1000);
				proj.Touch ("foo\\armeabi-v7a\\libtest.so");
				proj.Touch ("Assets\\foo.txt");

				//NOTE: second build, targets will run because inputs changed
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "second build should succeed");
				foreach (var target in targets) {
					Assert.IsFalse (b.Output.IsTargetSkipped (target), $"`{target}` should *not* be skipped on second build!");
				}

				//NOTE: third build, targets should certainly *not* run! there are no changes
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "third build should succeed");
				foreach (var target in targets) {
					Assert.IsTrue (b.Output.IsTargetSkipped (target), $"`{target}` should be skipped on third build!");
				}
			}
		}

		[TestMethod]
		public void CreateAarRunsOnceWithGeneratePackageOnBuild ()
		{
			// https://github.com/dotnet/android/issues/11514
			// `_CreateAar` was being invoked twice for a single library build when
			// `GeneratePackageOnBuild=true`: once via `BuildDependsOn`, and again via
			// NuGet pack's per-TFM dispatch which entered the project at
			// `_GetFrameworkAssemblyReferences`. That target transitively pulled in
			// `UpdateAndroidResources` -> `_UpdateAndroidResources` -> `_CreateAar`
			// via `_UpdateAndroidResourcesDependsOn`. The second invocation can race
			// the first writer when parallel builds (-m) consumers concurrently read
			// the .aar via `Files.HashFile`, producing `XARLP7024`.
			var proj = new XamarinAndroidLibraryProject ();
			proj.SetProperty ("GeneratePackageOnBuild", "true");
			using (var b = CreateDllBuilder ()) {
				b.Verbosity = LoggerVerbosity.Detailed;
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				// MSBuild emits "Building target X completely" only when the target
				// actually runs (not when it is entered then skipped due to empty
				// Inputs/Outputs). Counting that message gives us the number of real
				// `_CreateAar` executions, which is what races on disk in #11514.
				int count = b.LastBuildOutput.Count (l => l.Contains ("Building target \"_CreateAar\""));
				Assert.AreEqual (1, count,
					$"`_CreateAar` should only execute once per build of a library project; was {count}.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void ManifestMergerIncremental ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ManifestMerger = "manifestmerger.jar"
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should succeed");
				b.Output.AssertTargetIsNotSkipped ("_ManifestMerger");

				// Change .csproj & build again
				proj.SetProperty ("Foo", "Bar");
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true), "second build should succeed");
				b.Output.AssertTargetIsNotSkipped ("_ManifestMerger");

				// Build with no changes
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true), "third build should succeed");
				b.Output.AssertTargetIsSkipped ("_ManifestMerger");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void ReleaseProjectReferenceDoesNotRebuildWithoutChanges (bool bindingLibrary)
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			XamarinAndroidProject library = bindingLibrary ? new XamarinAndroidBindingProject () : new XamarinAndroidLibraryProject ();
			library.ProjectName = "Library";
			library.IsRelease = true;
			library.SetRuntime (runtime);
			if (bindingLibrary) {
				library.OtherBuildItems.Add (new AndroidItem.AndroidLibrary ("tiny.aar") {
					BinaryContent = () => {
						using var stream = new MemoryStream ();
						using (var aar = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
							using var entry = aar.CreateEntry ("classes.jar").Open ();
							entry.Write (ResourceData.JavaSourceJarTestJar);
						}
						return stream.ToArray ();
					},
				});
			}

			var app = new XamarinAndroidApplicationProject {
				ProjectName = "App",
				IsRelease = true,
			};
			app.SetRuntime (runtime);
			app.SetRuntimeIdentifier ("arm64-v8a");
			app.SetProperty (KnownProperties.AndroidLinkTool, "r8");
			app.SetProperty ("AndroidPackageFormat", "apk");
			app.SetProperty ("PublishReadyToRun", "false");
			app.AddReference (library);

			using var libraryBuilder = CreateDllBuilder (Path.Combine (path, library.ProjectName));
			libraryBuilder.Save (library);
			using var builder = CreateApkBuilder (Path.Combine (path, app.ProjectName));
			builder.BuildingInsideVisualStudio = false;
			builder.Target = "Build";
			builder.Verbosity = LoggerVerbosity.Diagnostic;
			builder.BuildLogFile = "build-1.log";
			Assert.IsTrue (builder.Build (app), "The initial app build should succeed.");

			var libraryIntermediate = Path.Combine (Root, libraryBuilder.ProjectDirectory, library.IntermediateOutputPath);
			var libraryAssembly = Path.Combine (libraryIntermediate, $"{library.ProjectName}.dll");
			var compileCache = Path.Combine (libraryIntermediate, $"{library.ProjectFilePath}.CoreCompileInputs.cache");
			Assert.IsTrue (File.Exists (libraryAssembly));
			Assert.IsTrue (File.Exists (compileCache));
			if (bindingLibrary) {
				Assert.IsNotEmpty (Directory.GetFiles (Path.Combine (libraryIntermediate, "generated", "src"), "*.cs"),
					"The AAR should produce binding sources.");
			}
			var assemblyTimestamp = File.GetLastWriteTimeUtc (libraryAssembly);
			var compileCacheTimestamp = File.GetLastWriteTimeUtc (compileCache);

			for (int build = 2; build <= 3; build++) {
				builder.BuildLogFile = $"build-{build}.log";
				Assert.IsTrue (builder.Build (app, doNotCleanupOnUpdate: true, saveProject: false),
					$"Unchanged build {build} should succeed.");
				Assert.AreEqual (assemblyTimestamp, File.GetLastWriteTimeUtc (libraryAssembly),
					$"Unchanged build {build} should not recompile the library.");
				Assert.AreEqual (compileCacheTimestamp, File.GetLastWriteTimeUtc (compileCache),
					$"Unchanged build {build} should not rewrite the library's compile-input cache.");
				Assert.IsFalse (builder.LastBuildOutput.Any (line => line.Contains ("Task \"ResolveLibraryProjectImports\"")),
					$"Unchanged build {build} should not resolve library imports again.");
				builder.Output.AssertTargetIsSkipped ("_BuildApkEmbed");
			}
		}

		[TestMethod]
		public void AndroidDefineConstantsAreOrderIndependent ()
		{
			var path = Path.Combine ("temp", TestName);
			var lib = new XamarinAndroidLibraryProject {
				ProjectName = "Library",
			};
			lib.Imports.Add (new Import ("DefineConstants.targets") {
				TextContent = () => """
<Project>
  <Target Name="_AddTestDefineConstant">
    <PropertyGroup>
      <DefineConstants>$(DefineConstants);TEST_DEFINE</DefineConstants>
    </PropertyGroup>
  </Target>
  <Target Name="_WriteTestDefineConstants">
    <WriteLinesToFile File="$(IntermediateOutputPath)define-constants.txt" Lines="$(DefineConstants)" Overwrite="true" />
  </Target>
</Project>
"""
			});

			using (var builder = CreateDllBuilder (Path.Combine (path, lib.ProjectName))) {
				builder.Target = "_ResolveMonoAndroidSdks,_AddTestDefineConstant,Compile,_WriteTestDefineConstants";
				Assert.IsTrue (builder.Build (lib), "first library build should have succeeded.");
				var firstDefineConstants = builder.Output.GetIntermediaryAsText ("define-constants.txt");

				builder.Target = "_AddTestDefineConstant,_ResolveMonoAndroidSdks,Compile,_WriteTestDefineConstants";
				Assert.IsTrue (builder.Build (lib, doNotCleanupOnUpdate: true, saveProject: false), "second library build should have succeeded.");
				Assert.AreEqual (firstDefineConstants, builder.Output.GetIntermediaryAsText ("define-constants.txt"),
					"DefineConstants should not depend on target execution order.");
				var defines = firstDefineConstants.Split (new [] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
				Assert.IsLessThan (Array.IndexOf (defines, "NET"), Array.IndexOf (defines, "__ANDROID__"),
					"Android define constants should retain their historical position before the .NET implicit constants.");
				Assert.IsFalse (builder.LastBuildOutput.Any (line => line.Contains ("Building target \"CoreCompile\" completely.")),
					"CoreCompile should not run when define constants are reordered.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void ProduceReferenceAssembly ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			if (runtime == AndroidRuntime.NativeAOT) {
				// Fails on NativeAOT with:
				// Microsoft.NET.Sdk.FrameworkReferenceResolution.targets(120,5): error NETSDK1207: Ahead-of-time compilation is not supported for the target framework.
				Assert.Inconclusive ("NativeAOT doesn't support producing reference assemblies.");
			}

			var path = Path.Combine ("temp", TestName);
			var app = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "MyApp",
				//NOTE: so _BuildApkEmbed runs in commercial tests
				EmbedAssembliesIntoApk = true,
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "public class Foo : Bar { }"
					},
				}
			};

			app.SetRuntime (runtime);

			int count = 0;
			var lib = new DotNetStandard {
				IsRelease = isRelease,
				ProjectName = "MyLibrary",
				Sdk = "Microsoft.NET.Sdk",
				TargetFramework = "netstandard2.0",
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => "public class Bar { public Bar () { System.Console.WriteLine (" + count++ + "); } }"
					},
				}
			};
			lib.SetRuntime (runtime);
			lib.SetProperty ("ProduceReferenceAssembly", "True");
			app.References.Add (new BuildItem.ProjectReference ($"..\\{lib.ProjectName}\\{lib.ProjectName}.csproj", lib.ProjectName, lib.ProjectGuid));

			using (var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName), false))
			using (var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName))) {
				Assert.IsTrue (libBuilder.Build (lib), "first library build should have succeeded.");
				Assert.IsTrue (appBuilder.Build (app), "first app build should have succeeded.");

				lib.Touch ("Bar.cs");

				Assert.IsTrue (libBuilder.Build (lib, doNotCleanupOnUpdate: true, saveProject: false), "second library build should have succeeded.");
				Assert.IsTrue (appBuilder.Build (app, doNotCleanupOnUpdate: true, saveProject: false), "second app build should have succeeded.");

				appBuilder.Output.AssertTargetIsSkipped ("CoreCompile");
				appBuilder.Output.AssertTargetIsSkipped ("_BuildLibraryImportsCache");
				appBuilder.Output.AssertTargetIsSkipped ("_ResolveLibraryProjectImports");
				appBuilder.Output.AssertTargetIsSkipped ("_CompileJava");

				appBuilder.Output.AssertTargetIsPartiallyBuilt (KnownTargets.LinkAssembliesNoShrink);

				appBuilder.Output.AssertTargetIsNotSkipped ("_BuildApkEmbed");
				appBuilder.Output.AssertTargetIsNotSkipped ("_CopyPackage");
				appBuilder.Output.AssertTargetIsNotSkipped ("_Sign");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void TransitiveDependencyProduceReferenceAssembly ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var path = Path.Combine (Root, "temp", TestName);
			var app = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "App",
				Sources = {
					new BuildItem.Source ("Class1.cs") {
						TextContent = () => "public class Class1 : Library1.Class1 { }"
					},
				}
			};
			app.SetRuntime (runtime);
			var lib1 = new DotNetStandard {
				IsRelease = isRelease,
				ProjectName = "Library1",
				Sdk = "Microsoft.NET.Sdk",
				TargetFramework = "netstandard2.0",
				Sources = {
					new BuildItem.Source ("Class1.cs") {
						TextContent = () => "namespace Library1 { public class Class1 { } }"
					},
					new BuildItem.Source ("Class2.cs") {
						TextContent = () => "namespace Library1 { public class Class2 : Library2.Class1 { } }"
					}
				}
			};
			if (runtime != AndroidRuntime.NativeAOT) { // NativeAOT cannot build reference assemblies
				lib1.SetRuntime (runtime);
			}
			lib1.SetProperty ("ProduceReferenceAssembly", "True");
			var lib2 = new DotNetStandard {
				IsRelease = isRelease,
				ProjectName = "Library2",
				Sdk = "Microsoft.NET.Sdk",
				TargetFramework = "netstandard2.0",
				Sources = {
					new BuildItem.Source ("Class1.cs") {
						TextContent = () => "namespace Library2 { public class Class1 { } }"
					},
				}
			};
			if (runtime != AndroidRuntime.NativeAOT) { // NativeAOT cannot build netstandard libraries
				lib2.SetRuntime (runtime);
			}
			lib2.SetProperty ("ProduceReferenceAssembly", "True");
			lib1.OtherBuildItems.Add (new BuildItem.ProjectReference ($"..\\{lib2.ProjectName}\\{lib2.ProjectName}.csproj", lib2.ProjectName, lib2.ProjectGuid));
			app.References.Add (new BuildItem.ProjectReference ($"..\\{lib1.ProjectName}\\{lib1.ProjectName}.csproj", lib1.ProjectName, lib1.ProjectGuid));

			using (var lib2Builder = CreateDllBuilder (Path.Combine (path, lib2.ProjectName), cleanupAfterSuccessfulBuild: false))
			using (var lib1Builder = CreateDllBuilder (Path.Combine (path, lib1.ProjectName), cleanupAfterSuccessfulBuild: false))
			using (var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName))) {
				Assert.IsTrue (lib2Builder.Build (lib2), "first Library2 build should have succeeded.");
				Assert.IsTrue (lib1Builder.Build (lib1), "first Library1 build should have succeeded.");
				Assert.IsTrue (appBuilder.Build (app), "first app build should have succeeded.");

				lib2.Sources.Add (new BuildItem.Source ("Class2.cs") {
					TextContent = () => "namespace Library2 { public class Class2 { } }"
				});

				Assert.IsTrue (lib2Builder.Build (lib2, doNotCleanupOnUpdate: true), "second Library2 build should have succeeded.");
				Assert.IsTrue (lib1Builder.Build (lib1, doNotCleanupOnUpdate: true, saveProject: false), "second Library1 build should have succeeded.");
				appBuilder.Target = "SignAndroidPackage";
				Assert.IsTrue (appBuilder.Build (app, doNotCleanupOnUpdate: true, saveProject: false), "app SignAndroidPackage build should have succeeded.");

				var lib2Output = Path.Combine (path, lib2.ProjectName, "bin", isRelease ? "Release" : "Debug", "netstandard2.0", $"{lib2.ProjectName}.dll");

				if (runtime != AndroidRuntime.NativeAOT) { // NativeAOT doesn't produce per-abi assets
					// Architecture-independent assemblies can share one staged copy across ABIs.
					var assets = Path.Combine (path, app.ProjectName, app.IntermediateOutputPath, "android", "assets");
					var stagedAssemblies = Directory.GetFiles (assets, $"{lib2.ProjectName}.dll", SearchOption.AllDirectories);
					Assert.IsNotEmpty (stagedAssemblies, "Library2 should be staged for packaging.");
					foreach (string stagedAssembly in stagedAssemblies) {
						Assert.AreSequenceEqual (File.ReadAllBytes (lib2Output), File.ReadAllBytes (stagedAssembly), "The staged Library2 should contain the updated implementation.");
					}
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void LinkAssembliesNoShrink ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			var proj = new XamarinFormsAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "build should have succeeded.");

				// Touch an assembly to a timestamp older than build.props
				foreach (string abi in proj.GetRuntimeIdentifiersAsAbis ()) {
					string formsViewGroupRelPath = runtime switch {
						AndroidRuntime.NativeAOT => Path.Combine (MonoAndroidHelper.AbiToRid (abi), "linked"),
						_ => Path.Combine ("android", "assets", abi)
					};
					var formsViewGroup = b.Output.GetIntermediaryPath (Path.Combine (formsViewGroupRelPath, "FormsViewGroup.dll"));
					File.SetLastWriteTimeUtc (formsViewGroup, new DateTime (1970, 1, 1));
				}
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true), "build should have succeeded.");
				b.Output.AssertTargetIsNotSkipped (KnownTargets.LinkAssembliesNoShrink);

				// No changes
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true), "build should have succeeded.");
				b.Output.AssertTargetIsSkipped (KnownTargets.LinkAssembliesNoShrink);
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void CSProjUserFileChanges ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			var selectedDevice = "foo";
			var csproj_user_file = $"{proj.ProjectName}.csproj.user";
			proj.Sources.Add (new BuildItem.NoActionResource (csproj_user_file) {
				TextContent = () => $"<Project><PropertyGroup><SelectedDevice>{selectedDevice}</SelectedDevice></PropertyGroup></Project>"
			});
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");

				// Simulates a different device/emulator selection in the IDE
				selectedDevice = "bar";
				proj.Touch (csproj_user_file);

				Assert.IsTrue (b.Build (proj), "second build should have succeeded.");
				b.Output.AssertTargetIsSkipped ("_CompileJava");
				b.Output.AssertTargetIsSkipped ("_CompileToDalvik");
				b.Output.AssertTargetIsSkipped ("_Sign");
			}
		}

		[TestMethod]
		[CombinatorialData]
		[DoNotParallelize] // /restore can fail on Mac in parallel
		public void ConvertCustomView ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var path = Path.Combine ("temp", TestName);
			var app = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "MyApp",
				//NOTE: so _BuildApkEmbed runs in commercial tests
				EmbedAssembliesIntoApk = true,
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "public class Foo : Bar { }"
					},
					new BuildItem.Source ("CustomTextView.cs") {
						TextContent = () =>
							@"using Android.Widget;
							using Android.Content;
							using Android.Util;
							namespace MyApp
							{
								public class CustomTextView : TextView
								{
									public CustomTextView(Context context, IAttributeSet attributes) : base(context, attributes)
									{
									}
								}
							}"
					}
				}
			};
			app.SetRuntime (runtime);
			// Use a custom view
			app.LayoutMain = app.LayoutMain.Replace ("</LinearLayout>", "<MyApp.CustomTextView android:id=\"@+id/myText\" android:text=\"à请\" /></LinearLayout>");

			int count = 0;
			var lib = new DotNetStandard {
				IsRelease = isRelease,
				ProjectName = "MyLibrary",
				Sdk = "Microsoft.NET.Sdk",
				TargetFramework = "netstandard2.0",
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => "public class Bar { public Bar () { System.Console.WriteLine (" + count++ + "); } }"
					},
				}
			};
			if (runtime != AndroidRuntime.NativeAOT) { // netstandard doesn't support AOT
				lib.SetRuntime (runtime);
			}
			//NOTE: this test is checking when $(ProduceReferenceAssembly) is False
			lib.SetProperty ("ProduceReferenceAssembly", "False");
			app.References.Add (new BuildItem.ProjectReference ($"..\\{lib.ProjectName}\\{lib.ProjectName}.csproj", lib.ProjectName, lib.ProjectGuid));

			using (var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName), false))
			using (var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName))) {
				appBuilder.Verbosity = LoggerVerbosity.Detailed;
				libBuilder.BuildLogFile = "build.log";
				Assert.IsTrue (libBuilder.Build (lib), "first library build should have succeeded.");
				appBuilder.BuildLogFile = "build.log";
				Assert.IsTrue (appBuilder.Build (app), "first app build should have succeeded.");

				var aapt2TargetsShouldRun = new [] {
					"_FixupCustomViewsForAapt2",
					"_CompileResources"
				};
				foreach (var target in aapt2TargetsShouldRun) {
					Assert.IsFalse (appBuilder.Output.IsTargetSkipped (target), $"{target} should run!");
				}

				lib.Touch ("Bar.cs");

				libBuilder.BuildLogFile = "build2.log";
				Assert.IsTrue (libBuilder.Build (lib, doNotCleanupOnUpdate: true, saveProject: false), "second library build should have succeeded.");
				appBuilder.BuildLogFile = "build2.log";
				Assert.IsTrue (appBuilder.Build (app, doNotCleanupOnUpdate: true, saveProject: false), "second app build should have succeeded.");

				var targetsShouldSkip = new [] {
					"_BuildLibraryImportsCache",
					"_ResolveLibraryProjectImports",
					"_ConvertCustomView",
				};
				foreach (var target in targetsShouldSkip) {
					Assert.IsTrue (appBuilder.Output.IsTargetSkipped (target), $"`{target}` should be skipped!");
				}

				var targetsShouldRun = new [] {
					//MyLibrary.dll changed and $(ProduceReferenceAssembly)=False
					"CoreCompile",
					"_GenerateJavaStubs",
					"_BuildApkEmbed",
					"_CopyPackage",
					"_Sign",
				};
				foreach (var target in targetsShouldRun) {
					Assert.IsFalse (appBuilder.Output.IsTargetSkipped (target), $"`{target}` should *not* be skipped!");
				}

				var aapt2TargetsShouldBeSkipped = new [] {
					"_FixupCustomViewsForAapt2",
					"_CompileResources"
				};
				foreach (var target in aapt2TargetsShouldBeSkipped) {
					Assert.IsTrue (appBuilder.Output.IsTargetSkipped (target, defaultIfNotUsed: true), $"{target} should be skipped!");
				}
			}
		}

		[TestMethod]
		public void ResolveLibraryProjectImports ()
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			var proj = new XamarinFormsAndroidApplicationProject ();
			proj.SetRuntime (runtime);

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");
				var intermediate = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath);
				var cacheFile = Path.Combine (intermediate, "libraryprojectimports.cache");
				Assert.IsTrue (File.Exists (cacheFile));
				var expected = ReadCache (cacheFile);
				Assert.AreNotEqual (0, expected.Jars.Length,
					$"{nameof (expected.Jars)} should not be empty");
				Assert.AreNotEqual (0, expected.ResolvedResourceDirectories.Length,
					$"{nameof (expected.ResolvedResourceDirectories)} should not be empty");
				Assert.AreNotEqual (0, expected.ResolvedResourceDirectoryStamps.Length,
					$"{nameof (expected.ResolvedResourceDirectoryStamps)} should not be empty");

				// Delete the stamp file; this triggers <ResolveLibraryProjectImports/> to re-run.
				// However, the task will skip everything, since the hashes of each assembly will be the same.
				var stamp = Path.Combine (intermediate, "stamp", "_ResolveLibraryProjectImports.stamp");
				Assert.IsTrue (File.Exists (stamp));
				File.Delete (stamp);

				b.BuildLogFile = "build2.log";
				Assert.IsTrue (b.Build (proj), "second build should have succeeded.");
				b.Output.AssertTargetIsNotSkipped ("_ResolveLibraryProjectImports");
				Assert.IsTrue (File.Exists (cacheFile));
				var actual = ReadCache (cacheFile);
				Assert.AreSequenceEqual (actual.Jars.Select (j => j.ItemSpec).OrderBy (j => j).ToArray (), expected.Jars.Select (j => j.ItemSpec).OrderBy (j => j).ToArray ());
				Assert.AreSequenceEqual (actual.ResolvedResourceDirectories.Select (j => j.ItemSpec).OrderBy (j => j).ToArray (), expected.ResolvedResourceDirectories.Select (j => j.ItemSpec).OrderBy (j => j).ToArray ());

				// Add a new AAR file to the project
				var aar = new AndroidItem.AndroidAarLibrary ("Jars\\android-crop-1.0.1.aar") {
					WebContent = $"{TestEnvironment.DotNetPublicMaven}/com/soundcloud/android/android-crop/1.0.1/android-crop-1.0.1.aar"
				};
				proj.OtherBuildItems.Add (aar);

				b.BuildLogFile = "build3.log";
				Assert.IsTrue (b.Build (proj), "third build should have succeeded.");
				Assert.IsTrue (File.Exists (cacheFile));
				actual = ReadCache (cacheFile);
				Assert.AreEqual (expected.Jars.Length + 1, actual.Jars.Length,
					$"{nameof (expected.Jars)} should have one more item");
				Assert.AreEqual (expected.ResolvedResourceDirectories.Length + 1, actual.ResolvedResourceDirectories.Length,
					$"{nameof (expected.ResolvedResourceDirectories)} should have one more item");
				Assert.AreEqual (expected.ResolvedResourceDirectoryStamps.Length + 1, actual.ResolvedResourceDirectoryStamps.Length,
					$"{nameof (expected.ResolvedResourceDirectoryStamps)} should have one more item");
				foreach (var s in actual.ResolvedResourceDirectoryStamps) {
					Assert.IsTrue (File.Exists (s.ItemSpec));
				}

				// Build with no changes, checking we are skipping targets appropriately
				b.BuildLogFile = "build4.log";
				Assert.IsTrue (b.Build (proj), "fourth build should have succeeded.");
				Assert.IsTrue (File.Exists (cacheFile));
				var targets = new List<string> {
					"_UpdateAndroidResgen",
					"_CompileJava",
					"_CreateBaseApk",
					"_ConvertResourcesCases",
				};
				foreach (var targetName in targets) {
					Assert.IsTrue (b.Output.IsTargetSkipped (targetName), $"`{targetName}` should be skipped!");
				}

				var filesToTouch = new [] {
 					Path.Combine (intermediate, "build.props"),
 					Path.Combine (intermediate, $"{proj.ProjectName}.pdb"),
 				};
				foreach (var file in filesToTouch) {
					Assert.IsTrue (File.Exists (file));
					File.SetLastWriteTimeUtc (file, DateTime.UtcNow);
				}

				b.BuildLogFile = "build5.log";
				Assert.IsTrue (b.Build (proj), "fifth build should have succeeded.");
				b.Output.AssertTargetIsNotSkipped ("_CleanMonoAndroidIntermediateDir");
				b.Output.AssertTargetIsNotSkipped ("_ResolveLibraryProjectImports");
				Assert.IsTrue (File.Exists (cacheFile));
				Assert.IsTrue (File.Exists (stamp));
			}
		}

		ReadLibraryProjectImportsCache ReadCache (string cacheFile)
		{
			var task = new ReadLibraryProjectImportsCache {
				BuildEngine = new MockBuildEngine (new StringWriter ()),
				CacheFile = cacheFile,
			};
			Assert.IsTrue (task.Execute (), $"{nameof (ReadLibraryProjectImportsCache)} should have succeeded.");
			return task;
		}

		[TestMethod]
		[CombinatorialData]
		public void AddNewAndroidResourceOnSecondBuild ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var xml = new AndroidItem.AndroidResource (@"Resources\values\emptyvalues.xml") {
				TextContent = () => "<?xml version=\"1.0\" encoding=\"utf-8\" ?><resources></resources>"
			};

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				var projectFile = Path.Combine (Root, b.ProjectDirectory, proj.ProjectFilePath);
				b.ThrowOnBuildFailure = false;
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				b.Output.AssertTargetIsNotSkipped ("_GenerateAndroidResourceDir");
				proj.OtherBuildItems.Add (xml);
				b.Save (proj, doNotCleanupOnUpdate: true);
				var modified = File.GetLastWriteTimeUtc (Path.Combine (Root, b.ProjectDirectory, "Resources","layout","Main.axml"));
				File.SetLastWriteTimeUtc (Path.Combine (Root, b.ProjectDirectory, "Resources","values", "emptyvalues.xml"), modified);
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				b.Output.AssertTargetIsNotSkipped ("_GenerateAndroidResourceDir");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void InvalidAndroidResource ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var invalidXml = new AndroidItem.AndroidResource (@"Resources\values\ids.xml") {
				TextContent = () => "<?xml version=\"1.0\" encoding=\"utf-8\" ?><resources><item/></resources>"
			};

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				var projectFile = Path.Combine (Root, b.ProjectDirectory, proj.ProjectFilePath);
				b.ThrowOnBuildFailure = false;
				proj.OtherBuildItems.Add (invalidXml);
				Assert.IsFalse (b.Build (proj), "Build should *not* have succeeded.");

				b.ThrowOnBuildFailure = true;
				proj.OtherBuildItems.Remove (invalidXml);

				//HACK: for random test failure
				b.Save (proj, doNotCleanupOnUpdate: true);
				File.SetLastWriteTimeUtc (projectFile, DateTime.UtcNow.AddMinutes (1));

				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

				b.ThrowOnBuildFailure = false;
				proj.OtherBuildItems.Add (invalidXml);

				//HACK: for random test failure
				b.Save (proj, doNotCleanupOnUpdate: true);
				File.SetLastWriteTimeUtc (projectFile, DateTime.UtcNow.AddMinutes (1));

				Assert.IsFalse (b.Build (proj), "Build should *not* have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void CasingOnJavaLangObject ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var className = "Foo";
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				Sources = {
					new BuildItem ("Compile", "Foo.cs") {
						TextContent = () => {
							return $"public class {className} : Java.Lang.Object {{ }}";
						}
					},
				}
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");
				className = "fOO";
				proj.Touch ("Foo.cs");
				Assert.IsTrue (b.Build (proj), "second build should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void GenerateJavaStubsAndAssembly ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;
			var targets = new [] {
				"_GenerateJavaStubs",
				runtime == AndroidRuntime.NativeAOT ? "_AndroidGenerateNativeAotBootstrapObject" : "_AndroidGenerateCoreClrBootstrap",
			};
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);

			string abi = runtime switch {
				AndroidRuntime.CoreCLR => "arm64-v8a",
				AndroidRuntime.NativeAOT => "arm64-v8a",
				_ => throw new NotSupportedException ($"Unsupported runtime '{runtime}'")
			};
			proj.SetRuntimeIdentifier (abi);

			proj.OtherBuildItems.Add (new AndroidItem.AndroidEnvironment ("Foo.txt") {
				TextContent = () => "Foo=Bar",
			});
			proj.MainActivity = proj.DefaultMainActivity;
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");
				foreach (var target in targets) {
					Assert.IsFalse (b.Output.IsTargetSkipped (target), $"`{target}` should *not* be skipped!");
				}
				AssertAssemblyFilesInFileWrites (proj, b, abi, runtime);

				// Change C# file and AndroidEvironment file
				proj.MainActivity += Environment.NewLine + "// comment";
				proj.Touch ("MainActivity.cs");
				proj.Touch ("Foo.txt");
				Assert.IsTrue (b.Build (proj), "second build should have succeeded.");
				foreach (var target in targets) {
					Assert.IsFalse (b.Output.IsTargetSkipped (target), $"`{target}` should *not* be skipped!");
				}
				AssertAssemblyFilesInFileWrites (proj, b, abi, runtime);

				// No changes
				Assert.IsTrue (b.Build (proj), "third build should have succeeded.");
				foreach (var target in targets) {
					Assert.IsTrue (b.Output.IsTargetSkipped (target), $"`{target}` should be skipped!");
				}
				AssertAssemblyFilesInFileWrites (proj, b, abi, runtime);

				if (!isRelease && runtime == AndroidRuntime.CoreCLR) {
					string projectDirectory = Path.Combine (Root, b.ProjectDirectory);
					string intermediate = Path.Combine (projectDirectory, proj.IntermediateOutputPath, MonoAndroidHelper.AbiToRid (abi));
					string typemap = Path.Combine (intermediate, "typemap", $"_{proj.ProjectName}.TypeMap.dll");
					Assert.IsTrue (File.Exists (typemap), "The managed application type map should be generated.");
					string apk = Directory.GetFiles (Path.Combine (projectDirectory, proj.OutputPath), "*-Signed.apk", SearchOption.AllDirectories).Single ();
					DateTime apkWriteTime = File.GetLastWriteTimeUtc (apk);
					string apkHash = HashFile (apk);

					// Change managed code without changing any Java type mappings.
					proj.MainActivity = proj.MainActivity.Replace ("clicks", "CLICKS");
					proj.Touch ("MainActivity.cs");
					Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "fourth build should have succeeded.");

					b.Output.AssertTargetIsNotSkipped ("CoreCompile");
					b.Output.AssertTargetIsSkipped ("_BuildApkFastDev");
					b.Output.AssertTargetIsSkipped ("_Sign");
					Assert.AreEqual (apkWriteTime, File.GetLastWriteTimeUtc (apk), $"{apk} should not be rewritten for an incremental C# change.");
					Assert.AreEqual (apkHash, HashFile (apk), $"{apk} contents should not change.");
				}
			}
		}

		void AssertAssemblyFilesInFileWrites (XamarinAndroidApplicationProject proj, ProjectBuilder b, string abi, AndroidRuntime runtime)
		{
			var intermediate = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath);
			if (runtime == AndroidRuntime.CoreCLR || runtime == AndroidRuntime.NativeAOT) {
				intermediate = Path.Combine (intermediate, MonoAndroidHelper.AbiToRid (abi));
			}

			var lines = File.ReadAllLines (Path.Combine (intermediate, $"{proj.ProjectName}.csproj.FileListAbsolute.txt"));
			var typeMapAssembly = Path.Combine (intermediate, "typemap", "_Microsoft.Android.TypeMaps.dll");
			Assert.Contains (typeMapAssembly, lines, "The managed type map assembly should be in FileWrites.");
			Assert.IsTrue (File.Exists (typeMapAssembly));
		}

#pragma warning disable 414
#pragma warning restore 414

		[TestMethod]
		[CombinatorialData]
		public void DeterministicBuilds (bool deterministic, [CombinatorialValues (false, true)] bool isRelease)
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				Deterministic = deterministic,
				//NOTE: so _BuildApkEmbed runs in commercial tests
				EmbedAssembliesIntoApk = true,
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");
				var output = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.ProjectName}.dll");
				Assert.IsTrue (File.Exists (output));
				string expectedHash = HashFile (output);
				Guid expectedMvid;
				using (var assembly = AssemblyDefinition.ReadAssembly (output)) {
					expectedMvid = assembly.MainModule.Mvid;
				}

				proj.Touch ("MainActivity.cs");
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true), "second build should have succeeded.");
				Assert.IsTrue (File.Exists (output));
				using (var assembly = AssemblyDefinition.ReadAssembly (output)) {
					if (deterministic) {
						Assert.AreEqual (expectedMvid, assembly.MainModule.Mvid, "Mvid should match");
						Assert.AreEqual (expectedHash, HashFile (output), "hash should match");
					} else {
						Assert.AreNotEqual (expectedMvid, assembly.MainModule.Mvid, "Mvid should *not* match");
						Assert.AreNotEqual (expectedHash, HashFile (output), "hash should *not* match");
					}
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void DesignTimeBuild ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				b.BuildLogFile = "dtb1.log";
				Assert.IsTrue (b.DesignTimeBuild (proj), "first dtb should have succeeded.");
				var target = "_GenerateResourceDesignerAssembly";
				Assert.IsFalse (b.Output.IsTargetSkipped (target), $"`{target}` should not have been skipped.");
				var importsTarget = "_ResolveLibraryProjectImports";
				Assert.IsTrue (b.Output.IsTargetSkipped (importsTarget, defaultIfNotUsed: true), $"`{importsTarget}` should have been skipped.");
				// DesignTimeBuild=true lowercased
				var parameters = new [] { "DesignTimeBuild=true" };
				b.BuildLogFile = "compile.log";
				Assert.IsTrue (b.RunTarget (proj, "Compile", doNotCleanupOnUpdate: true, parameters: parameters), "second dtb should have succeeded.");
				Assert.IsTrue (b.Output.IsTargetSkipped (target, defaultIfNotUsed: true), $"`{target}` should have been skipped.");
				Assert.IsTrue (b.Output.IsTargetSkipped (importsTarget, defaultIfNotUsed: true), $"`{importsTarget}` should have been skipped.");
				b.BuildLogFile = "updategeneratedfiles.log";
				Assert.IsTrue (b.RunTarget (proj, "UpdateGeneratedFiles", doNotCleanupOnUpdate: true, parameters: parameters), "UpdateGeneratedFiles should have succeeded.");
				Assert.IsTrue (b.Output.IsTargetSkipped (target, defaultIfNotUsed: true), $"`{target}` should have been skipped.");
				Assert.IsTrue (b.Output.IsTargetSkipped (importsTarget, defaultIfNotUsed: true), $"`{importsTarget}` should have been skipped.");
				b.BuildLogFile = "build.log";
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "full build should have succeeded.");
				Assert.IsFalse (b.Output.IsTargetSkipped (target), $"`{target}` should not have been skipped.");
				Assert.IsFalse (b.Output.IsTargetSkipped (importsTarget), $"`{importsTarget}` should not have been skipped.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void DesignTimeBuildSignAndroidPackage ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				EnableDefaultItems = true,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("AndroidUseDesignerAssembly", "true");
			var builder = CreateApkBuilder ();
			var parameters = new [] { "BuildingInsideVisualStudio=true"};
			builder.Verbosity = LoggerVerbosity.Detailed;
			builder.BuildLogFile = "update.log";
			Assert.IsTrue (builder.RunTarget (proj, "Compile", parameters: parameters), $"{proj.ProjectName} should succeed");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateResourceCaseMap", occurrence: 1);
			builder.Output.AssertTargetIsNotSkipped ("_GenerateRtxt");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateResourceDesignerIntermediateClass");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateResourceDesignerAssembly", occurrence: 1);
			parameters = new [] { "BuildingInsideVisualStudio=true" };
			builder.BuildLogFile = "build1.log";
			Assert.IsTrue (builder.RunTarget (proj, "SignAndroidPackage", parameters: parameters), $"{proj.ProjectName} should succeed");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateResourceCaseMap", occurrence: 2);
			builder.Output.AssertTargetIsSkipped ("_GenerateRtxt", defaultIfNotUsed: true);
			builder.Output.AssertTargetIsNotSkipped ("_GenerateResourceDesignerIntermediateClass");
			builder.Output.AssertTargetIsSkipped ("_GenerateResourceDesignerAssembly", defaultIfNotUsed: true);
			builder.BuildLogFile = "build2.log";
			Assert.IsTrue (builder.RunTarget (proj, "SignAndroidPackage", parameters: parameters), $"{proj.ProjectName} should succeed 2");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateResourceCaseMap", occurrence: 3);
			builder.Output.AssertTargetIsSkipped ("_GenerateRtxt", defaultIfNotUsed: true);
			builder.Output.AssertTargetIsSkipped ("_GenerateResourceDesignerIntermediateClass", defaultIfNotUsed: true);
			builder.Output.AssertTargetIsSkipped ("_GenerateResourceDesignerAssembly", defaultIfNotUsed: true);
		}

		[TestMethod]
		[CombinatorialData]
		public void ChangePackageNamingPolicy ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("Bar.cs") {
				TextContent = () => "namespace Foo { class Bar : Java.Lang.Object { } }"
			});
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", "System.GC.KeepAlive (new Foo.Bar ());");
			proj.SetProperty ("AndroidPackageNamingPolicy", "Crc64");
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");
				var dexFile = b.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
				var javaFile = Directory.GetFiles (b.Output.GetIntermediaryPath (Path.Combine ("typemap", "java")), "Bar.java", SearchOption.AllDirectories).Single ();
				var packageName = Path.GetFileName (Path.GetDirectoryName (javaFile));
				Assert.StartsWith ("scrc64", packageName, "Crc64 should use the trimmable type map's package hash.");
				var className = $"L{packageName}/Bar;";
				Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");

				proj.SetProperty ("AndroidPackageNamingPolicy", "LowercaseCrc64");
				Assert.IsTrue (b.Build (proj), "second build should have succeeded.");
				Assert.IsFalse (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should *not* include `{className}`!");
				className = "Lcrc64dca3aed1e0ff8a1a/Bar;";
				Assert.IsTrue (DexUtils.ContainsClass (className, dexFile, AndroidSdkPath), $"`{dexFile}` should include `{className}`!");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void MissingProjectReference ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var path = Path.Combine ("temp", TestName);

			var bar = "public class Bar { }";
			var lib = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				ProjectName = "MyLibrary",
				Sources = {
					new BuildItem.Source ("Bar.cs") {
						TextContent = () => bar
					},
				}
			};
			lib.SetRuntime (runtime);
			var app = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				ProjectName = "MyApp",
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "public class Foo : Bar { }"
					},
				}
			};
			app.SetRuntime (runtime);
			var reference = $"..\\{lib.ProjectName}\\{lib.ProjectName}.csproj";
			app.References.Add (new BuildItem.ProjectReference (reference, lib.ProjectName, lib.ProjectGuid));

			using (var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName)))
			using (var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName))) {
				libBuilder.ThrowOnBuildFailure =
					appBuilder.ThrowOnBuildFailure = false;

				// Build app before library is built
				Assert.IsFalse (appBuilder.Build (app), "app build should have failed.");
				Assert.IsTrue (StringAssertEx.ContainsText (appBuilder.LastBuildOutput, "warning MSB9008"), "Should receive MSB9008");
				Assert.IsTrue (StringAssertEx.ContainsText (appBuilder.LastBuildOutput, " 1 Warning(s)"), "Should receive 1 Warning");
				Assert.IsTrue (StringAssertEx.ContainsText (appBuilder.LastBuildOutput, "error CS0246"), "Should receive CS0246");
				Assert.IsTrue (StringAssertEx.ContainsText (appBuilder.LastBuildOutput, " 1 Error(s)"), "Should receive 1 Error");

				// Successful build
				Assert.IsTrue (libBuilder.Build (lib), "lib build should have succeeded.");
				Assert.IsTrue (appBuilder.Build (app), "app build should have succeeded.");

				// Create compiler error in library, the app will still be able to build
				bar += "}";
				lib.Touch ("Bar.cs");
				Assert.IsFalse (libBuilder.Build (lib), "lib build should have failed.");
				Assert.IsTrue (appBuilder.Build (app), "app build should have succeeded.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AaptError ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				Sources = {
					new BuildItem.Source ("TestActivity.cs") {
						TextContent = () => @"using Android.App; [Activity(Theme = ""@style/DoesNotExist"")] class TestActivity : Activity { }"
					}
				}
			};
			proj.SetRuntime (runtime);
			using (var builder = CreateApkBuilder ()) {
				builder.ThrowOnBuildFailure = false;
				Assert.IsFalse (builder.Build (proj), "Build should *not* have succeeded on the first build.");
				Assert.IsFalse (builder.Build (proj), "Build should *not* have succeeded on the second build.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AndroidResourceChange ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			using (var builder = CreateApkBuilder ()) {
				Assert.IsTrue (builder.Build (proj), "first build should succeed");
				var rules = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath, "aapt_rules.txt");
				var rulesTimestamp = File.GetLastWriteTimeUtc (rules);

				// AndroidResource change
				proj.LayoutMain += $"{Environment.NewLine}<!--comment-->";
				proj.Touch ("Resources\\layout\\Main.axml");
				builder.BuildLogFile = "build2.log";
				Assert.IsTrue (builder.Build (proj), "second build should succeed");

				builder.Output.AssertTargetIsSkipped ("_ResolveLibraryProjectImports");

				builder.Output.AssertTargetIsSkipped ("_GenerateJavaStubs");
				builder.Output.AssertTargetIsSkipped ("_CompileJava");
				builder.Output.AssertTargetIsSkipped ("_CompileToDalvik");
				if (runtime == AndroidRuntime.NativeAOT) {
					Assert.AreEqual (rulesTimestamp, File.GetLastWriteTimeUtc (rules), "Unchanged AAPT rules should retain their timestamp.");
				}

				builder.BuildLogFile = "build3.log";
				Assert.IsTrue (builder.Build (proj), "no-op build should succeed");
				builder.Output.AssertTargetIsSkipped ("_CreateBaseApk");
				builder.Output.AssertTargetIsSkipped ("_CompileToDalvik");

				if (runtime == AndroidRuntime.NativeAOT) {
					File.Delete (rules);
					builder.BuildLogFile = "build4.log";
					Assert.IsTrue (builder.Build (proj), "missing AAPT rules should be regenerated");
					Assert.IsTrue (File.Exists (rules), "AAPT rules should exist after recovery.");
					builder.Output.AssertTargetIsNotSkipped ("_CreateBaseApk");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AndroidAssetChange ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var text = "Foo";
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.OtherBuildItems.Add (new AndroidItem.AndroidAsset ("Assets\\Foo.txt") {
				TextContent = () => text
			});
			using (var b = CreateApkBuilder ()) {
				var apk = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
				Assert.IsTrue (b.Build (proj), "first build should succeed");
				AssertAssetContents (apk);

				// AndroidAsset change
				text = "Bar";
				proj.Touch ("Assets\\Foo.txt");
				Assert.IsTrue (b.Build (proj), "second build should succeed");

				AssertAssetContents (apk);
			}

			void AssertAssetContents (string apk)
			{
				Assert.IsTrue (File.Exists (apk));
				using (var zip = ZipHelper.OpenZip (apk)) {
					var entry = zip.GetEntry ("assets/Foo.txt");
					Assert.IsNotNull (entry, "Foo.txt should exist in apk!");
					if (entry == null)
						return;
					using (var stream = entry.Open ())
					using (var reader = new StreamReader (stream)) {
						Assert.AreEqual (text, reader.ReadToEnd ());
					}
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void AndroidAssetMissing ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new AndroidItem.AndroidAsset ("Assets\\foo\\bar.txt") {
						TextContent = () => "bar",
					},
				}
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should succeed");

				var apk = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
				Assert.IsTrue (File.Exists (apk));
				using (var zip = ZipHelper.OpenZip (apk)) {
					Assert.IsNotNull (zip.GetEntry ("assets/foo/bar.txt"), "bar.txt should exist in apk!");
				}

				// Touch $(MSBuildProjectFile)
				var projectFile = Path.Combine (Root, b.ProjectDirectory, proj.ProjectFilePath);
				File.SetLastWriteTimeUtc (projectFile, DateTime.UtcNow.AddMinutes (1));

				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true), "second build should succeed");
				Assert.IsTrue (File.Exists (apk));
				using (var zip = ZipHelper.OpenZip (apk)) {
					Assert.IsNotNull (zip.GetEntry ("assets/foo/bar.txt"), "bar.txt should exist in apk!");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void ChangeSupportedAbis ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);

			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");
				var apk = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
				AssertApkAbis (apk, expected: "arm64-v8a", unexpected: "x86_64");

				proj.SetRuntimeIdentifiers (["x86_64"]);
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true), "second build should have succeeded.");
				AssertApkAbis (apk, expected: "x86_64", unexpected: "arm64-v8a");
			}

			static void AssertApkAbis (string apk, string expected, string unexpected)
			{
				Assert.IsTrue (File.Exists (apk), $"{apk} should exist");
				using var zip = ZipHelper.OpenZip (apk);
				Assert.IsTrue (zip.Entries.Any (e => e.FullName.StartsWith ($"lib/{expected}/", StringComparison.Ordinal)), $"{apk} should contain lib/{expected}/");
				Assert.IsFalse (zip.Entries.Any (e => e.FullName.StartsWith ($"lib/{unexpected}/", StringComparison.Ordinal)), $"{apk} should not contain lib/{unexpected}/");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildPropsBreaksConvertResourcesCasesOnSecondBuild ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				AndroidResources = {
					new AndroidItem.AndroidResource (() => "Resources\\drawable\\IMALLCAPS.png") {
						BinaryContent = () => XamarinAndroidApplicationProject.icon_binary_mdpi,
					},
					new AndroidItem.AndroidResource ("Resources\\layout\\test.axml") {
						TextContent = () => {
							return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<ImageView xmlns:android=\"http://schemas.android.com/apk/res/android\" android:src=\"@drawable/IMALLCAPS\" />";
						}
					}
				}
			};
			proj.SetRuntime (runtime);
			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");
				var assemblyPath = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, "UnnamedProject.dll");
				var apkPath = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
				var firstAssemblyWrite = new FileInfo (assemblyPath).LastWriteTime;
				var firstApkWrite = new FileInfo (apkPath).LastWriteTime;

				// Invalidate build.props with newer timestamp, by updating a @(_PropertyCacheItems) property
				proj.SetProperty ("AndroidLinkMode", "SdkOnly");
				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true), "second build should have succeeded.");
				var secondAssemblyWrite = new FileInfo (assemblyPath).LastWriteTime;
				var secondApkWrite = new FileInfo (apkPath).LastWriteTime;
				Assert.IsTrue (secondAssemblyWrite > firstAssemblyWrite,
					$"Assembly write time was not updated on partially incremental build. Before: {firstAssemblyWrite}. After: {secondAssemblyWrite}.");

				Assert.IsTrue (secondApkWrite > firstApkWrite,
					$"Apk write time was not updated on partially incremental build. Before: {firstApkWrite}. After: {secondApkWrite}.");
			}
		}

		#nullable enable
		[TestMethod]
		public void SigningKeyChangesInvalidateSignedApk ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifier ("android-arm64");
			proj.SetProperty ("AndroidPackageFormats", "apk");
			proj.SetProperty ("AndroidKeyStore", "true");
			proj.SetProperty ("AndroidSigningKeyPass", "android");
			proj.SetProperty ("AndroidSigningStorePass", "android");

			using var builder = CreateApkBuilder (Path.Combine ("temp", TestName, "App"));
			var keyDirectory = Path.Combine (Root, "temp", TestName, "keystores");
			Directory.CreateDirectory (keyDirectory);
			var firstStore = Path.Combine (keyDirectory, "first.keystore");
			var secondStore = Path.Combine (keyDirectory, "second.keystore");
			File.Delete (firstStore);
			File.Delete (secondStore);
			ResourceData.GenerateKeystore (firstStore, keyAlias: "first");
			ResourceData.GenerateKeystore (secondStore, keyAlias: "first");
			ResourceData.GenerateKeystore (secondStore, keyAlias: "second");

			BuildWithKey (firstStore, "first", initialBuild: true);
			BuildWithKey (firstStore, "first");
			builder.Output.AssertTargetIsSkipped ("_Sign");
			BuildWithKey (secondStore, "first");
			builder.Output.AssertTargetIsNotSkipped ("_Sign");
			BuildWithKey (secondStore, "second");
			builder.Output.AssertTargetIsNotSkipped ("_Sign");
			BuildWithKey (secondStore, "second");
			builder.Output.AssertTargetIsSkipped ("_Sign");

			void BuildWithKey (string store, string alias, bool initialBuild = false)
			{
				Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: initialBuild,
					parameters: [$"AndroidSigningKeyStore={store}", $"AndroidSigningKeyAlias={alias}"]),
					$"Build failed for keystore '{store}' and alias '{alias}'.");
			}
		}
		#nullable restore

		[TestMethod]
		public void UniversalApkFromBundleIsIncremental ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			proj.SetProperty ("AndroidPackageFormats", "aab;apk");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_CreateUniversalApkFromBundle");

			var outputDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath);
			var signedApk = Directory.GetFiles (outputDirectory, "*-Signed.apk", SearchOption.AllDirectories).Single ();
			var firstWriteTime = File.GetLastWriteTimeUtc (signedApk);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "No-op build should have succeeded.");
			builder.Output.AssertTargetIsSkipped ("_CreateUniversalApkFromBundle");
			Assert.AreEqual (firstWriteTime, File.GetLastWriteTimeUtc (signedApk), "No-op builds should preserve the signed APK timestamp.");

			Assert.IsTrue (
				builder.Build (proj, parameters: new [] { "AndroidBundleToolExtraArgs=--overwrite" }, doNotCleanupOnUpdate: true, saveProject: false),
				"Changing bundletool arguments should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_CreateUniversalApkFromBundle");

			Assert.IsTrue (
				builder.Build (proj, parameters: new [] { "AndroidBundleToolExtraArgs=" }, doNotCleanupOnUpdate: true, saveProject: false),
				"Clearing bundletool arguments should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_CreateUniversalApkFromBundle");

			Assert.IsTrue (
				builder.Build (proj, parameters: new [] { "AndroidBundleToolExtraArgs=" }, doNotCleanupOnUpdate: true, saveProject: false),
				"No-op build after clearing bundletool arguments should have succeeded.");
			builder.Output.AssertTargetIsSkipped ("_CreateUniversalApkFromBundle");
		}

		[TestMethod]
		[CombinatorialData]
		public void PostTrimmingPipelineIsSkippedOnSecondBuild ([CombinatorialValues ("arm64-v8a", "x86_64")] string abi)
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifier (abi);
			proj.SetProperty ("PublishTrimmed", "true");
			proj.SetProperty ("AndroidAddKeepAlives", "true");

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should succeed");
				b.Output.AssertTargetIsNotSkipped ("_PostTrimmingPipeline");
				var linkedAssembly = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, MonoAndroidHelper.AbiToRid (abi), "linked", $"{proj.ProjectName}.dll");
				Assert.IsTrue (File.Exists (linkedAssembly), "The post-trimming pipeline should operate on the linked application assembly.");
				var assemblyHash = HashFile (linkedAssembly);
				var assemblyWriteTime = File.GetLastWriteTimeUtc (linkedAssembly);

				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "second build should succeed");
				b.Output.AssertTargetIsSkipped ("_PostTrimmingPipeline");
				Assert.AreEqual (assemblyHash, HashFile (linkedAssembly), "A no-change build should preserve the linked assembly.");
				Assert.AreEqual (assemblyWriteTime, File.GetLastWriteTimeUtc (linkedAssembly), "A no-change build should not rewrite the linked assembly.");

				foreach (string keepAlives in new [] { "false", "true" }) {
					var parameters = new [] { $"AndroidAddKeepAlives={keepAlives}" };
					Assert.IsTrue (b.Build (proj, parameters: parameters, doNotCleanupOnUpdate: true, saveProject: false),
						"Changing a cached Android property should succeed without changing the project or assemblies.");
					b.Output.AssertTargetIsNotSkipped ("_AndroidInvalidateLinkerCache");
					b.Output.AssertTargetIsNotSkipped ("_RunILLink");

					Assert.IsTrue (b.Build (proj, parameters: parameters, doNotCleanupOnUpdate: true, saveProject: false),
						"An unchanged build after a property change should succeed.");
					b.Output.AssertTargetIsSkipped ("_AndroidInvalidateLinkerCache");
					b.Output.AssertTargetIsSkipped ("_RunILLink");
				}
			}
		}
	}
}
