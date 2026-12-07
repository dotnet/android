using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;

using NUnit.Framework;

using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestFixture]
	public class BuildOrderTests : BaseTest
	{	
		[Test]
		public void APFBDependsOn ([Values (false, true)] bool isAppProject)
		{
			var setupTargets = new Import (() => "SetupBuild.targets") {
				TextContent = () =>@"
<Project>
  <PropertyGroup>
    <AndroidPrepareForBuildDependsOn>MyPrepareTarget;</AndroidPrepareForBuildDependsOn>
  </PropertyGroup>

  <Target Name=""MyPrepareTarget"" >
    <Message Text=""Running target: 'MyPrepareTarget'"" Importance=""high"" />
  </Target>
</Project>
"
			};

			XamarinAndroidCommonProject proj = isAppProject ?
				new XamarinAndroidApplicationProject {
					Imports = { setupTargets }
				}
				: new XamarinAndroidLibraryProject {
					Imports = { setupTargets }
				};

			using var builder = isAppProject ?
				CreateApkBuilder ()
				: CreateDllBuilder ();

			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			Assert.IsTrue (!builder.Output.IsTargetSkipped ("MyPrepareTarget"), "The 'MyPrepareTarget' target should run");
			StringAssertEx.Contains ("Running target: 'MyPrepareTarget'", builder.LastBuildOutput);
		}

		[Test]
		public void ComputeRunArgumentsIncludesDebuggerPortForwarding ()
		{
			var setupTargets = new Import (() => "SetupRun.targets") {
				TextContent = () => """
<Project>
  <PropertyGroup>
    <_AndroidComputeRunArgumentsDependsOn>NoOp</_AndroidComputeRunArgumentsDependsOn>
  </PropertyGroup>

  <Target Name="NoOp" />
  <Target Name="ReportRunArguments" AfterTargets="ComputeRunArguments">
    <Message Text="RunCommand=$(RunCommand)" Importance="high" />
    <Message Text="RunArguments=$(RunArguments)" Importance="high" />
  </Target>
</Project>
"""
			};
			var proj = new XamarinAndroidApplicationProject {
				Imports = { setupTargets },
			};
			proj.SetProperty ("AndroidLaunchActivity", "com.example.MainActivity");
			proj.SetProperty ("_AndroidPackage", "com.example");
			proj.SetProperty ("_AdbToolPath", "adb");
			proj.SetProperty ("AdbTarget", "-s emulator-5554");
			proj.SetProperty ("AndroidAttachDebugger", "true");
			proj.SetProperty ("AndroidSdbTargetPort", "12345");
			proj.SetProperty ("AndroidSdbHostPort", "54321");

			using var builder = CreateApkBuilder ();
			builder.Target = "ComputeRunArguments";
			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.Build (proj), "ComputeRunArguments should succeed.");
			StringAssertEx.Contains ("RunCommand=dotnet", builder.LastBuildOutput);
			StringAssertEx.Contains ("--activity \"com.example.MainActivity\"", builder.LastBuildOutput);
			StringAssertEx.Contains ("--adb-target \"-s emulator-5554\"", builder.LastBuildOutput);
			StringAssertEx.Contains ("--forward-port \"12345:54321\"", builder.LastBuildOutput);
			Assert.IsFalse (builder.LastBuildOutput.ContainsText ("--debugger-"), "RunArguments should use generic port forwarding.");

			proj.SetProperty ("WaitForExit", "false");
			Assert.IsTrue (builder.Build (proj), "ComputeRunArguments should succeed without waiting.");
			StringAssertEx.Contains ("RunCommand=dotnet", builder.LastBuildOutput);
			StringAssertEx.Contains ("--no-wait", builder.LastBuildOutput);
			StringAssertEx.Contains ("--no-wake-device", builder.LastBuildOutput);
			StringAssertEx.Contains ("--forward-port \"12345:54321\"", builder.LastBuildOutput);

			proj.SetProperty ("AndroidDebuggerServer", "false");
			Assert.IsTrue (builder.Build (proj), "ComputeRunArguments should succeed for a debugger client.");
			StringAssertEx.Contains ("RunCommand=dotnet", builder.LastBuildOutput);
			Assert.IsFalse (builder.LastBuildOutput.ContainsText ("--forward-port"), "A debugger client should connect without adb forwarding.");
		}

		[TestCase ("selected-serial", "true", false)]
		[TestCase ("selected-serial", "", true)]
		[TestCase ("", "", false)]
		public void DeviceBootIsLimitedToOuterBuilds (string device, string innerBuild, bool bootExpected)
		{
			var application = XDocument.Load (Path.Combine (XABuildPaths.TopDirectory, "src", "Xamarin.Android.Build.Tasks", "Microsoft.Android.Sdk", "targets", "Microsoft.Android.Sdk.Application.targets"));
			var boot = new XElement (application.Descendants ("Target").Single (target => (string) target.Attribute ("Name") == "_EnsureDeviceBooted"));

			// Replace device work with a trace; retain the shipped condition and hook.
			boot.RemoveNodes ();
			boot.Add (
				new XElement ("PropertyGroup", new XElement ("AdbTarget", "-s resolved-serial")),
				new XElement ("ItemGroup", new XElement ("DeviceBootTrace", new XAttribute ("Include", "Boot=$(Device)"))));

			var project = new XElement ("Project",
				new XElement ("PropertyGroup",
					new XElement ("Device", device),
					new XElement ("AdbTarget", "-s selected-serial"),
					new XElement ("RuntimeIdentifier", "android-arm64"),
					new XElement ("_ComputeFilesToPublishForRuntimeIdentifiers", innerBuild)),
				boot,
				new XElement ("Target", new XAttribute ("Name", "_GetPrimaryCpuAbi"),
					new XElement ("ItemGroup", new XElement ("DeviceBootTrace", new XAttribute ("Include", "ABI=$(AdbTarget)")))),
				new XElement ("Target", new XAttribute ("Name", "Build"),
					new XAttribute ("DependsOnTargets", "_GetPrimaryCpuAbi;_EnsureDeviceBooted")));

			using var reader = project.CreateReader ();
			using var collection = new ProjectCollection ();
			var root = ProjectRootElement.Create (reader, collection);
			root.FullPath = Path.Combine (Root, "DeviceBoot.proj");
			var instance = new ProjectInstance (root, globalProperties: null, toolsVersion: null, collection);
			Assert.IsTrue (instance.Build ("Build", []));
			string [] expected = bootExpected ? ["Boot=" + device, "ABI=-s resolved-serial"] : ["ABI=-s selected-serial"];
			CollectionAssert.AreEqual (expected, instance.GetItems ("DeviceBootTrace").Select (item => item.EvaluatedInclude),
				"Only outer builds with Device should check it, once, before the ABI query.");
		}

		[TestCase ("", false, false, true, true, false, false)]
		[TestCase ("", false, false, true, true, true, false)]
		[TestCase ("r8", false, false, true, true, false, true)]
		[TestCase ("r8", true, false, true, true, false, false)]
		[TestCase ("r8", false, true, true, true, false, false)]
		[TestCase ("r8", false, false, false, true, false, false)]
		[TestCase ("r8", false, false, false, true, true, true)]
		[TestCase ("r8", false, false, true, false, false, false)]
		public void MonoAndroidDexInputsAreOnlyUsedForPeerRules (string linkTool, bool legacy, bool nativeAot, bool config, bool acwMap, bool multiDex, bool expected)
		{
			var directory = Path.Combine (Path.GetTempPath (), "R8Inputs_" + Guid.NewGuid ().ToString ("N"));
			Directory.CreateDirectory (directory);
			try {
				var assembly = Path.Combine (directory, "Mono.Android.dll");
				File.WriteAllText (assembly, "assembly");
				var targets = Path.Combine (XABuildPaths.TopDirectory, "src", "Xamarin.Android.Build.Tasks", "Xamarin.Android.D8.targets");
				var project = new XElement ("Project",
					new XElement ("UsingTask",
						new XAttribute ("TaskName", "WriteLinesToFile"),
						new XAttribute ("AssemblyFile", typeof (Microsoft.Build.Tasks.WriteLinesToFile).Assembly.Location)),
					new XElement ("PropertyGroup",
						new XElement ("AndroidLinkTool", linkTool),
						new XElement ("_ProguardProjectConfiguration", config ? "proguard.cfg" : ""),
						new XElement ("_AcwMapFile", acwMap ? "acw-map.txt" : ""),
						new XElement ("AndroidEnableMultiDex", multiDex),
						new XElement ("_AndroidR8UseLegacyKeepRules", legacy),
						new XElement ("_UseTrimmableNativeAotProguardConfiguration", nativeAot),
						new XElement ("IntermediateOutputPath", directory + Path.DirectorySeparatorChar)),
					new XElement ("ItemGroup",
						new XElement ("_ResolvedFrameworkAssemblies", new XAttribute ("Include", assembly)),
						new XElement ("_ResolvedFrameworkAssemblies", new XAttribute ("Include", Path.Combine (directory, "Other.dll")))),
					new XElement ("Import", new XAttribute ("Project", targets)));

				using var reader = project.CreateReader ();
				using var collection = new ProjectCollection ();
				var root = ProjectRootElement.Create (reader, collection);
				root.FullPath = Path.Combine (directory, "Test.proj");
				var instance = new ProjectInstance (root, globalProperties: null, toolsVersion: null, collection);
				Assert.IsTrue (instance.Build ("_CompileToDalvikInputs", []));
				var assemblies = instance.GetItems ("_R8MonoAndroidAssembly").Select (item => item.EvaluatedInclude).ToArray ();
				string [] expectedAssemblies = expected ? [assembly] : [];
				CollectionAssert.AreEqual (expectedAssemblies, assemblies);

				var list = Path.Combine (directory, "R8MonoAndroidAssemblies.txt");
				Assert.AreEqual (expected, File.Exists (list));
				if (expected) {
					CollectionAssert.AreEqual (new [] { assembly }, File.ReadAllLines (list));
				}
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[Test]
		public void R8DexInputsTrackAssemblyChangesAndMembership ()
		{
			var directory = Path.Combine (Path.GetTempPath (), "R8Incremental_" + Guid.NewGuid ().ToString ("N"));
			Directory.CreateDirectory (directory);
			try {
				var targetsDirectory = Path.Combine (XABuildPaths.TopDirectory, "src", "Xamarin.Android.Build.Tasks");
				var d8 = XDocument.Load (Path.Combine (targetsDirectory, "Xamarin.Android.D8.targets"));
				var common = XDocument.Load (Path.Combine (targetsDirectory, "Xamarin.Android.Common.targets"));
				XNamespace ns = "http://schemas.microsoft.com/developer/msbuild/2003";
				var inputs = new XElement (d8.Descendants (ns + "Target").Single (target => (string) target.Attribute ("Name") == "_CompileToDalvikInputs"));
				var compile = new XElement (d8.Descendants (ns + "Target").Single (target => (string) target.Attribute ("Name") == "_CompileToDalvik"));
				foreach (var element in inputs.DescendantsAndSelf ().Concat (compile.DescendantsAndSelf ())) {
					element.Name = element.Name.LocalName;
				}
				compile.RemoveNodes ();
				var log = Path.Combine (directory, "runs.txt");
				compile.Add (
					new XElement ("WriteLinesToFile", new XAttribute ("File", log), new XAttribute ("Lines", "compiled"), new XAttribute ("Overwrite", "false")),
					new XElement ("Touch", new XAttribute ("Files", "$(_AndroidStampDirectory)_CompileToDalvik.stamp"), new XAttribute ("AlwaysCreate", "true")));

				var assembly = Path.Combine (directory, "Mono.Android.dll");
				var otherAssembly = Path.Combine (directory, "other", "Mono.Android.dll");
				var jar = Path.Combine (directory, "input.jar");
				Directory.CreateDirectory (Path.GetDirectoryName (otherAssembly));
				File.WriteAllText (assembly, "first");
				File.WriteAllText (otherAssembly, "second");
				File.WriteAllText (jar, "jar");
				var items = new XElement ("ItemGroup",
					new XElement ("_ResolvedFrameworkAssemblies", new XAttribute ("Include", assembly)),
					new XElement ("_JavaLibrariesToCompileForApp", new XAttribute ("Include", jar)));
				var inputProperty = common.Descendants ().Single (element => element.Name.LocalName == "_CompileToDalvikInputs" && element.Parent?.Name.LocalName == "PropertyGroup").Value;
				var dependsProperty = common.Descendants ().Single (element => element.Name.LocalName == "_CompileToDalvikDependsOnTargets" && element.Parent?.Name.LocalName == "PropertyGroup").Value;
				var linkTool = new XElement ("AndroidLinkTool", "r8");
				var project = new XElement ("Project",
					new XElement ("UsingTask", new XAttribute ("TaskName", "WriteLinesToFile"), new XAttribute ("AssemblyFile", typeof (Microsoft.Build.Tasks.WriteLinesToFile).Assembly.Location)),
					new XElement ("UsingTask", new XAttribute ("TaskName", "Touch"), new XAttribute ("AssemblyFile", typeof (Microsoft.Build.Tasks.Touch).Assembly.Location)),
					new XElement ("PropertyGroup",
						linkTool,
						new XElement ("_ProguardProjectConfiguration", "proguard.cfg"),
						new XElement ("_AcwMapFile", "acw-map.txt"),
						new XElement ("IntermediateOutputPath", directory + Path.DirectorySeparatorChar),
						new XElement ("_AndroidStampDirectory", directory + Path.DirectorySeparatorChar),
						new XElement ("_CompileToDalvikInputs", inputProperty),
						new XElement ("_CompileToDalvikDependsOnTargets", dependsProperty)),
					new XElement ("Target", new XAttribute ("Name", "_CompileJava")),
					new XElement ("Target", new XAttribute ("Name", "_CreateApplicationSharedLibraries")),
					new XElement ("Target", new XAttribute ("Name", "_GetLibraryImports")),
					new XElement ("Target", new XAttribute ("Name", "_SetProguardMappingFileProperty")),
					new XElement ("Target", new XAttribute ("Name", "_CalculateProguardConfigurationFiles")),
					items, inputs, compile);
				var list = Path.Combine (directory, "R8MonoAndroidAssemblies.txt");
				var stamp = Path.Combine (directory, "_CompileToDalvik.stamp");

				void Build (int expectedRuns)
				{
					using var reader = project.CreateReader ();
					using var collection = new ProjectCollection ();
					var root = ProjectRootElement.Create (reader, collection);
					root.FullPath = Path.Combine (directory, "Test.proj");
					var instance = new ProjectInstance (root, globalProperties: null, toolsVersion: null, collection);
					Assert.IsTrue (instance.Build ("_CompileToDalvik", []));
					Assert.AreEqual (expectedRuns, File.ReadAllLines (log).Length);
				}

				void AgeInputs ()
				{
					var now = DateTime.UtcNow;
					foreach (var path in new [] { assembly, otherAssembly, jar }) {
						File.SetLastWriteTimeUtc (path, now.AddMinutes (-4));
					}
					File.SetLastWriteTimeUtc (list, now.AddMinutes (-3));
					File.SetLastWriteTimeUtc (stamp, now.AddMinutes (-2));
				}

				Build (1);
				AgeInputs ();
				Build (1);
				items.Add (new XElement ("_ResolvedFrameworkAssemblies", new XAttribute ("Include", otherAssembly)));
				Build (2);
				AgeInputs ();
				items.Elements ("_ResolvedFrameworkAssemblies").Last ().Remove ();
				Build (3);
				AgeInputs ();
				File.Delete (list);
				Build (4);
				AgeInputs ();
				File.SetLastWriteTimeUtc (assembly, DateTime.UtcNow);
				Build (5);
				AgeInputs ();
				items.Elements ("_ResolvedFrameworkAssemblies").First ().Remove ();
				Build (6);
				AgeInputs ();
				Build (6);
				linkTool.Value = "";
				items.Add (new XElement ("_ResolvedFrameworkAssemblies", new XAttribute ("Include", assembly)));
				File.SetLastWriteTimeUtc (assembly, DateTime.UtcNow);
				Build (6);
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[Test]
		public void JavaLibraryDiscoveryCategorizesAndroidLibraries ()
		{
			var directory = Path.Combine (Path.GetTempPath (), "JavaLibraryDiscovery_" + Guid.NewGuid ().ToString ("N"));
			Directory.CreateDirectory (directory);
			try {
				var javac = XDocument.Load (Path.Combine (XABuildPaths.TopDirectory, "src", "Xamarin.Android.Build.Tasks", "MSBuild", "Xamarin", "Android", "Xamarin.Android.Javac.targets"));
				var available = XDocument.Load (Path.Combine (XABuildPaths.TopDirectory, "src", "Xamarin.Android.Build.Tasks", "MSBuild", "Xamarin", "Android", "Xamarin.Android.AvailableItems.targets"));
				XNamespace ns = "http://schemas.microsoft.com/developer/msbuild/2003";
				var discovery = new XElement (javac.Descendants (ns + "Target").Single (target => (string) target.Attribute ("Name") == "_DetermineJavaLibrariesToCompile"));
				var categorize = new XElement (available.Descendants ("Target").Single (target => (string) target.Attribute ("Name") == "_CategorizeAndroidLibraries"));
				foreach (var element in discovery.DescendantsAndSelf ()) {
					element.Name = element.Name.LocalName;
				}
				var jar = Path.Combine (directory, "example.jar");
				var platformJar = Path.Combine (directory, "mono.android.jar");
				File.WriteAllText (jar, "application jar");
				File.WriteAllText (platformJar, "platform jar");
				var project = new XElement ("Project",
					new XElement ("UsingTask",
						new XAttribute ("TaskName", "DetermineJavaLibrariesToCompile"),
						new XAttribute ("AssemblyFile", typeof (Xamarin.Android.Tasks.DetermineJavaLibrariesToCompile).Assembly.Location)),
					new XElement ("PropertyGroup",
						new XElement ("AndroidApplication", "true"),
						new XElement ("MonoPlatformJarPath", platformJar)),
					new XElement ("ItemGroup", new XElement ("AndroidLibrary", new XAttribute ("Include", jar))),
					categorize,
					new XElement ("Target", new XAttribute ("Name", "_CollectJavaSourceForBinding")),
					new XElement ("Target", new XAttribute ("Name", "_CompileBindingJava")),
					discovery);

				using var reader = project.CreateReader ();
				using var collection = new ProjectCollection ();
				var root = ProjectRootElement.Create (reader, collection);
				root.FullPath = Path.Combine (directory, "Test.proj");
				var instance = new ProjectInstance (root, globalProperties: null, toolsVersion: null, collection);
				Assert.IsTrue (instance.Build ("_DetermineJavaLibrariesToCompile", []));
				CollectionAssert.Contains (instance.GetItems ("_JavaLibrariesToCompileForApp").Select (item => item.EvaluatedInclude), jar);
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

	}
}
