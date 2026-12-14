using Microsoft.Build.Framework;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xamarin.Android.Build;
using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;
using TaskItem = Microsoft.Build.Utilities.TaskItem;

namespace Xamarin.Android.Build.Tests
{
	[TestCategory ("Node-2")]
	[TestClass, DoNotParallelize]
	public partial class DebuggingTasksTests : BaseTest
	{
		[TestMethod]
		[DataRow ("apk")]
		[DataRow ("aab")]
		public void PackageUploadInputs (string packageFormat)
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetProperty ("AndroidPackageFormat", packageFormat);
			proj.SetProperty ("ApkFileSigned", "application-Signed.apk");
			proj.SetProperty ("_ApkSetIntermediate", "application.apks");
			proj.Imports.Add (new Import (() => "UploadInputs.targets") {
				TextContent = () => """
					<Project>
					  <Target Name="WriteUploadInputs" DependsOnTargets="_GetUploadInputs">
					    <WriteLinesToFile File="upload-inputs.txt" Lines="@(_UploadInputs)" Overwrite="true" />
					  </Target>
					</Project>
					""",
			});
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.RunTarget (proj, "WriteUploadInputs"), "Collecting upload inputs should succeed without a device.");
			var inputs = File.ReadAllLines (Path.Combine (Root, builder.ProjectDirectory, "upload-inputs.txt")).Select (i => i.Replace ('\\', '/')).ToArray ();
			Assert.AreSequenceEqual (
				packageFormat == "aab" ? new [] { "application.apks", "obj/Debug/appbundle-install.flag" } : new [] { "application-Signed.apk" }, inputs, "Upload inputs should only name files produced for the selected package format.");
		}

		[TestMethod]
		[DataRow ("AdbTarget", "-s second-device")]
		[DataRow ("AndroidDeviceUserId", "10")]
		[DataRow ("AndroidPackageFormat", "apk")]
		[DataRow ("Configuration", "Release")]
		[DataRow ("_AndroidFastDeployAppFileTransferMode", "Copy")]
		[DataRow ("AndroidInstallModules", "base")]
		public void DeploymentConfigurationInvalidation (string setting, string value)
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetProperty ("AndroidPackageFormat", "aab");
			proj.SetProperty ("_AndroidPackage", "com.xamarin.configuration");
			proj.Imports.Add (new Import (() => "DeploymentConfiguration.targets") {
				TextContent = () => """
					<Project>
					  <Target Name="SetDeploymentTestPaths" BeforeTargets="_CheckForConfigurationChange">
					    <PropertyGroup>
					      <_UploadFlag>upload.flag</_UploadFlag>
					      <_ConfigurationCacheDirectory>deployment-cache\</_ConfigurationCacheDirectory>
					    </PropertyGroup>
					  </Target>
					  <Target Name="CheckDeploymentConfiguration" DependsOnTargets="_CheckForConfigurationChange">
					    <WriteLinesToFile File="configuration-changed.txt" Lines="$(_FastDeploymentConfigurationChanged)" Overwrite="true" />
					    <Error Condition=" '$(_FastDeploymentConfigurationChanged)' == 'true' and Exists('$(_UploadFlag)') " Text="Stale upload state was not removed." />
					    <MakeDir Directories="$(_ConfigurationCacheDirectory)" />
					    <WriteLinesToFile File="$(_ConfigurationCacheDirectory)$(_AndroidPackage).flag" Lines="@(_ConfigurationCacheItems)" Overwrite="true" />
					    <Touch Files="$(_UploadFlag)" AlwaysCreate="true" />
					  </Target>
					</Project>
					""",
			});
			using var builder = CreateApkBuilder ();
			bool CheckConfiguration (string logFile)
			{
				builder.BuildLogFile = logFile;
				Assert.IsTrue (builder.RunTarget (proj, "CheckDeploymentConfiguration", doNotCleanupOnUpdate: true));
				return File.ReadAllText (Path.Combine (Root, builder.ProjectDirectory, "configuration-changed.txt")).Trim () == "true";
			}
			Assert.IsTrue (CheckConfiguration ("first.log"), "The first deployment should invalidate cached state.");
			Assert.IsFalse (CheckConfiguration ("unchanged.log"), "An unchanged deployment should retain cached state.");
			if (setting == "AndroidInstallModules")
				proj.OtherBuildItems.Add (new BuildItem (setting, value));
			else if (setting == "Configuration")
				proj.IsRelease = true;
			else
				proj.SetProperty (setting, value);
			Assert.IsTrue (CheckConfiguration ("changed.log"), $"Changing {setting} should invalidate cached state.");
			Assert.IsFalse (CheckConfiguration ("changed-unchanged.log"), "The new deployment configuration should be cached.");
		}

		[TestMethod]
		[DataRow ("arm64-v8a", "arm64-v8a,armeabi-v7a,armeabi", "android-arm", "armeabi-v7a", "android-arm")]
		[DataRow ("arm64-v8a", "arm64-v8a,armeabi-v7a", "android-arm;android-arm64", "arm64-v8a", "android-arm64")]
		[DataRow ("arm64-v8a", "arm64-v8a,armeabi-v7a", "android-x64;android-arm", "armeabi-v7a", "android-arm")]
		[DataRow ("arm64-v8a", "arm64-v8a", "android-arm", "arm64-v8a", null)]
		[DataRow ("armeabi-v7a", "armeabi-v7a,armeabi", "android-arm", "armeabi-v7a", "android-arm")]
		[DataRow ("x86_64", "x86_64,x86", "android-x86", "x86", "android-x86")]
		[DataRow ("x86_64", "x86_64,x86", "android-x86;android-x64", "x86_64", "android-x64")]
		[DataRow ("x86_64", "x86_64,arm64-v8a,armeabi-v7a", "android-arm;android-arm64", "arm64-v8a", "android-arm64")]
		[DataRow ("arm64-v8a", "armeabi-v7a,arm64-v8a", "android-arm;android-arm64", "arm64-v8a", "android-arm64")]
		[DataRow ("arm64-v8a", "arm64-v8a, armeabi-v7a ", "android-arm", "armeabi-v7a", "android-arm")]
		[DataRow ("arm64-v8a", "", "android-arm64", "arm64-v8a", "android-arm64")]
		[DataRow ("arm64-v8a", "arm64-v8a,armeabi-v7a", null, "arm64-v8a", null)]
		[DataRow ("arm64-v8a", "arm64-v8a,armeabi-v7a", "", "arm64-v8a", null)]
		[DataRow (null, "", "invalid", null, null)]
		public void SelectRuntimeIdentifier (string deviceAbi, string supportedAbis, string runtimeIdentifiers, string expectedAbi, string expectedRid)
		{
			var task = new GetPrimaryCpuAbi {
				BuildEngine = new MockBuildEngine (Console.Out),
				ResultingAbi = deviceAbi,
				RuntimeIdentifiers = runtimeIdentifiers?.Split (';'),
			};

			task.SelectRuntimeIdentifier (supportedAbis.Split (','));

			Assert.AreEqual (expectedAbi, task.ResultingAbi);
			Assert.AreEqual (expectedRid, task.RuntimeIdentifier);
		}

		[TestMethod]
		[DataRow (null, "arm64-v8a", "armeabi-v7a", "arm64-v8a,armeabi-v7a")]
		[DataRow ("", "arm64-v8a", "armeabi-v7a", "arm64-v8a,armeabi-v7a")]
		[DataRow (" , ", "arm64-v8a", "armeabi-v7a", "arm64-v8a,armeabi-v7a")]
		[DataRow ("", null, "armeabi-v7a", "armeabi-v7a")]
		[DataRow ("", "arm64-v8a", null, "arm64-v8a")]
		[DataRow ("", null, null, "")]
		[DataRow ("", " ", "", "")]
		[DataRow ("arm64-v8a", "arm64-v8a", "armeabi-v7a", "arm64-v8a")]
		public void GetSupportedAbis (string reportedAbis, string primaryAbi, string secondaryAbi, string expectedAbis)
		{
			var supportedAbis = GetPrimaryCpuAbi.GetSupportedAbis (reportedAbis?.Split (',') ?? [], primaryAbi, secondaryAbi);

			Assert.AreSequenceEqual (expectedAbis.Split (',', StringSplitOptions.RemoveEmptyEntries), supportedAbis);
		}

		[TestMethod]
		[DataRow ("arm64-v8a", "android-arm", "armeabi-v7a")]
		[DataRow ("arm64-v8a", "android-arm64", "arm64-v8a")]
		[DataRow (null, "android-arm", "armeabi-v7a")]
		[DataRow ("", "android-arm64", "arm64-v8a")]
		public void SelectRuntimeIdentifierFromDeviceCache (string deviceAbi, string runtimeIdentifier, string expectedAbi)
		{
			var doc = DeviceCache.Update (null, "device", deviceAbi, 36, "model:TestDevice", ["arm64-v8a", "armeabi-v7a"]);
			doc = XDocument.Parse (doc.ToString ());
			Assert.IsTrue (DeviceCache.TryGet (doc, "device", "model:TestDevice", out var abi, out var sdkVersion, out var supportedAbis));
			Assert.AreEqual (deviceAbi, abi);
			Assert.AreEqual (36, sdkVersion);
			Assert.AreSequenceEqual (new [] { "arm64-v8a", "armeabi-v7a" }, supportedAbis);

			var task = new GetPrimaryCpuAbi {
				BuildEngine = new MockBuildEngine (Console.Out),
				ResultingAbi = abi,
				RuntimeIdentifiers = [runtimeIdentifier],
			};
			task.SelectRuntimeIdentifier (supportedAbis);

			Assert.AreEqual (expectedAbi, task.ResultingAbi);
			Assert.AreEqual (runtimeIdentifier, task.RuntimeIdentifier);
			Assert.AreEqual (deviceAbi, doc.Root?.Element ("Device")?.Element ("ResultingAbi")?.Value,
				"The cache must retain the device ABI, not the app ABI.");
		}

		[TestMethod]
		[DataRow (null, "")]
		[DataRow ("", " , ")]
		public void DeviceCacheWithoutAnyAbiIsRefreshed (string deviceAbi, string supportedAbis)
		{
			var doc = DeviceCache.Update (null, "device", deviceAbi, 36, "model:TestDevice", supportedAbis.Split (','));

			Assert.IsFalse (DeviceCache.TryGet (doc, "device", "model:TestDevice", out _, out _, out _));
		}

		[TestMethod]
		public void DeviceCacheWithoutSupportedAbisIsRefreshed ()
		{
			var doc = XDocument.Parse (
				"""
				<Devices>
				  <Device id="device">
				    <ResultingAbi>arm64-v8a</ResultingAbi>
				    <SdkVersion>36</SdkVersion>
				    <LongOutput>model:TestDevice</LongOutput>
				  </Device>
				</Devices>
				""");

			Assert.IsFalse (DeviceCache.TryGet (doc, "device", "model:TestDevice", out _, out _, out _));
		}

		[TestMethod]
		public void DeviceCacheWithNoAdditionalAbisIsValid ()
		{
			var doc = DeviceCache.Update (null, "device", "armeabi-v7a", 19, "model:TestDevice", []);

			Assert.IsTrue (DeviceCache.TryGet (doc, "device", "model:TestDevice", out var abi, out _, out var supportedAbis));
			Assert.AreEqual ("armeabi-v7a", abi);
			Assert.IsEmpty (supportedAbis);
		}

		[TestMethod]
		public void GetPrimaryCpuAbiHonorsAdbTargetArchitecture ()
		{
			var messages = new List<BuildMessageEventArgs> ();
			var task = new GetPrimaryCpuAbi {
				BuildEngine = new MockBuildEngine (Console.Out, messages: messages),
				AdbTargetArchitecture = "armeabi-v7a",
				RuntimeIdentifiers = ["android-arm64", "android-arm"],
			};

			Assert.IsTrue (task.Execute ());
			Assert.AreEqual ("armeabi-v7a", task.ResultingAbi);
			Assert.AreEqual ("android-arm", task.RuntimeIdentifier);
			Assert.IsTrue (messages.Any (m => m.Message == "Using $(AdbTargetArchitecture): armeabi-v7a"));
			Assert.IsFalse (messages.Any (m => m.Message.StartsWith ("  ResultingAbi:", StringComparison.Ordinal) ||
				m.Message.StartsWith ("  RuntimeIdentifier:", StringComparison.Ordinal) ||
				m.Message.StartsWith ("  SdkVersion:", StringComparison.Ordinal)));
		}

		[TestMethod]
		public void GetPrimaryCpuAbiCancellationIsNotLoggedAsTaskFailure ()
		{
			var errors = new List<BuildErrorEventArgs> ();
			var task = new GetPrimaryCpuAbi {
				BuildEngine = new MockBuildEngine (Console.Out, errors),
			};
			task.Cancel ();

			Assert.IsTrue (task.Execute ());
			Assert.IsEmpty (errors);
		}

		[TestMethod]
		[DataRow (null, "physical")]
		[DataRow ("-s physical", "physical")]
		[DataRow ("-d", "physical")]
		[DataRow ("-e", "emulator-5554")]
		public void AndroidHelperSelectsDevice (string target, string expected)
		{
			var devices = new [] {
				new Xamarin.Android.Tools.AdbDeviceInfo { Serial = "physical", Type = Xamarin.Android.Tools.AdbDeviceType.Device },
				new Xamarin.Android.Tools.AdbDeviceInfo { Serial = "emulator-5554", Type = Xamarin.Android.Tools.AdbDeviceType.Emulator },
			};
			Assert.AreEqual (expected, AndroidHelper.SelectDevice (devices, target)?.Serial);
			Assert.IsNull (AndroidHelper.SelectDevice (devices, "-s missing"));
			Assert.IsNull (AndroidHelper.SelectDevice (devices, "invalid"));
		}

		[TestMethod]
		public void BuilderDoesNotWaitForInheritedRedirectedOutput ()
		{
			if (!IsWindows)
				Assert.Inconclusive ("This test reproduces a Windows child process inheriting redirected output.");

			string childPidFile = Path.Combine (Path.GetTempPath (), $"inherited-pipes-{Guid.NewGuid ():N}.pid");
			string quotedChildPidFile = childPidFile.Replace ("'", "''");
			var psi = new ProcessStartInfo (Environment.GetEnvironmentVariable ("ComSpec") ?? "cmd.exe",
				$"/c start \"\" /b powershell -NoProfile -Command \"[IO.File]::WriteAllText('{quotedChildPidFile}', [string]$PID); [Console]::WriteLine('CHILD_PID=' + $PID); Start-Sleep -Seconds 300\"") {
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
			};
			using var process = new Process { StartInfo = psi };
			var outputDone = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			var errorDone = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			var childPid = new TaskCompletionSource<int> (TaskCreationOptions.RunContinuationsAsynchronously);
			process.OutputDataReceived += (_, e) => {
				if (e.Data == null)
					outputDone.TrySetResult (true);
				else if (e.Data.StartsWith ("CHILD_PID=", StringComparison.Ordinal) && int.TryParse (e.Data.Substring ("CHILD_PID=".Length), out var pid))
					childPid.TrySetResult (pid);
			};
			process.ErrorDataReceived += (_, e) => {
				if (e.Data == null)
					errorDone.TrySetResult (true);
			};
			Process? child = null;
			bool processStarted = false;
			try {
				processStarted = process.Start ();
				Assert.IsTrue (processStarted);
				process.BeginOutputReadLine ();
				process.BeginErrorReadLine ();
				Assert.IsTrue (childPid.Task.Wait (TimeSpan.FromSeconds (30)), "The pipe-holding child should start.");
				child = Process.GetProcessById (childPid.Task.Result);
				Assert.IsTrue (process.WaitForExit (30000), "The parent process should exit.");
				var drain = Task.Run (() => Builder.WaitForRedirectedOutput (outputDone.Task, errorDone.Task));
				Assert.IsTrue (drain.Wait (TimeSpan.FromSeconds (30)), "Inherited handles must not block output draining indefinitely.");
				Assert.IsFalse (drain.Result);
				Assert.IsFalse (child.HasExited, "The child must still be holding the inherited handles.");
				Assert.IsFalse (outputDone.Task.IsCompleted && errorDone.Task.IsCompleted, "At least one redirected pipe must still be open.");
			} finally {
				if (child is null && childPid.Task.IsCompletedSuccessfully) {
					try {
						child = Process.GetProcessById (childPid.Task.Result);
					} catch (ArgumentException) {
					}
				}
				if (child is null && File.Exists (childPidFile)) {
					if (int.TryParse (File.ReadAllText (childPidFile), out int pid)) {
						try {
							child = Process.GetProcessById (pid);
						} catch (ArgumentException) {
						}
					}
				}
				if (child is not null) {
					using (child) {
						if (!child.HasExited)
							child.Kill ();
						Assert.IsTrue (child.WaitForExit (30000), "The pipe-holding child should exit.");
					}
				} else if (processStarted && !process.HasExited) {
					process.Kill (entireProcessTree: true);
					Assert.IsTrue (process.WaitForExit (30000), "The process tree should exit.");
				}
				if (File.Exists (childPidFile))
					File.Delete (childPidFile);
			}
			Assert.IsTrue (outputDone.Task.Wait (TimeSpan.FromSeconds (30)));
			Assert.IsTrue (errorDone.Task.Wait (TimeSpan.FromSeconds (30)));
		}

	}

}
