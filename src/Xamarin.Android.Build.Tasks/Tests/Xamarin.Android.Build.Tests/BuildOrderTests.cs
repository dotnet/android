using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;

using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[DoNotParallelize]
	public class BuildOrderTests : BaseTest
	{	
		[TestMethod]
		public void PreBuildEventCanGenerateAndroidManifest ()
		{
			var preBuildTargets = new Import (() => "PreBuildEvent.targets") {
				TextContent = () => """
<Project>
  <Target Name="RecordBeforeBuild" BeforeTargets="BeforeBuild">
    <WriteLinesToFile File="$(ProjectDir)before-build.marker" Lines="BeforeBuild ran" Overwrite="true" />
  </Target>
  <Target Name="RecordBeforePrepareForBuild" BeforeTargets="PrepareForBuild">
    <WriteLinesToFile File="$(ProjectDir)prepare-for-build.marker" Lines="PrepareForBuild ran" Overwrite="true" />
  </Target>
  <Target Name="GenerateAndroidManifest">
    <Error Condition="!Exists('$(ProjectDir)before-build.marker')" Text="BeforeBuild must run before PreBuildEvent." />
    <Error Condition="!Exists('$(ProjectDir)prepare-for-build.marker')" Text="PrepareForBuild must run before PreBuildEvent." />
    <Copy SourceFiles="$(ProjectDir)Properties\AndroidManifest.xml" DestinationFiles="$(ProjectDir)GeneratedAndroidManifest.xml" />
  </Target>
</Project>
""",
			};
			var proj = new XamarinAndroidApplicationProject {
				Imports = { preBuildTargets },
			};
			proj.SetProperty ("AndroidManifest", "GeneratedAndroidManifest.xml");
			proj.SetProperty ("PreBuildEvent", MsBuildTargetCommand ("GenerateAndroidManifest"));

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should succeed when PreBuildEvent creates the configured manifest.");
			Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, "GeneratedAndroidManifest.xml")), "PreBuildEvent should create the configured manifest.");

			File.WriteAllText (Path.Combine (Root, builder.ProjectDirectory, "GeneratedAndroidManifest.xml"), "<manifest");
			proj.SetProperty ("AndroidPackageFormat", "aab");
			Assert.IsTrue (builder.Build (proj), "PreBuildEvent should replace a stale manifest before validation, even when cleanup runs.");
		}

		[TestMethod]
		public void PreBuildEventGeneratedSourceSurvivesIntermediateCleanup ()
		{
			var preBuildTargets = new Import (() => "PreBuildEvent.targets") {
				TextContent = () => """
<Project>
  <Target Name="GeneratePreBuildSource">
    <MakeDir Directories="$(IntermediateOutputPath)android" />
    <WriteLinesToFile File="$(IntermediateOutputPath)android\PreBuildGenerated.cs" Lines="public class PreBuildGenerated { }" Overwrite="true" />
  </Target>
  <Target Name="IncludePreBuildSource" BeforeTargets="CoreCompile">
    <ItemGroup>
      <Compile Include="$(IntermediateOutputPath)android\PreBuildGenerated.cs" />
    </ItemGroup>
  </Target>
</Project>
""",
			};
			var proj = new XamarinAndroidApplicationProject {
				Imports = { preBuildTargets },
			};
			proj.SetProperty ("PreBuildEvent", MsBuildTargetCommand ("GeneratePreBuildSource"));

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should succeed.");

			proj.SetProperty ("AndroidPackageFormat", "aab");
			Assert.IsTrue (builder.Build (proj), "Build should succeed when an incremental property change triggers intermediate cleanup.");
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_CleanIntermediateIfNeeded"), "The property change should trigger intermediate cleanup.");
			Assert.IsTrue (File.Exists (builder.Output.GetIntermediaryPath (Path.Combine ("android", "PreBuildGenerated.cs"))), "PreBuildEvent should regenerate its source after cleanup.");
		}

		[TestMethod]
		[CombinatorialData]
		public void APFBDependsOn ([CombinatorialValues (false, true)] bool isAppProject)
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

		[TestMethod]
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

			proj.SetProperty ("WaitForExit", "true");
			proj.SetProperty ("_AndroidRunTarget", "true");
			Assert.IsTrue (builder.Build (proj), "ComputeRunArguments should succeed for the Run target.");
			StringAssertEx.Contains ("--no-wait", builder.LastBuildOutput);
			Assert.IsFalse (builder.LastBuildOutput.ContainsText ("--no-wake-device"), "The Run target should wake the device.");
			StringAssertEx.Contains ("--forward-port \"12345:54321\"", builder.LastBuildOutput);

			proj.SetProperty ("AndroidDebuggerServer", "false");
			Assert.IsTrue (builder.Build (proj), "ComputeRunArguments should succeed for a debugger client.");
			StringAssertEx.Contains ("RunCommand=dotnet", builder.LastBuildOutput);
			Assert.IsFalse (builder.LastBuildOutput.ContainsText ("--forward-port"), "A debugger client should connect without adb forwarding.");
		}

		[TestMethod]
		[DataRow ("selected-serial", "true", false)]
		[DataRow ("selected-serial", "", true)]
		[DataRow ("", "", false)]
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
			Assert.AreSequenceEqual (expected, instance.GetItems ("DeviceBootTrace").Select (item => item.EvaluatedInclude).ToArray (), "Only outer builds with Device should check it, once, before the ABI query.");
		}

		static string MsBuildTargetCommand (string target) =>
			$"dotnet msbuild \"$(MSBuildProjectFullPath)\" -target:{target} -nologo -v:q";
	}
}
