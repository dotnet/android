using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.XPath;
using Xamarin.ProjectTools;
using System.Runtime.InteropServices;

namespace Xamarin.Android.Build.Tests
{
	public class DeviceTest: BaseTest
	{
		public const string GuestUserName = "guest1";

		// When running on CI we often see failures where the test fails to spot the "Displayed:" line
		// because time between when we start logging and when the application actually is launched
		// by the emulator is longer than the timeout we specify (usually 30s). Use this constant as the
		// default timeout for all the activity start monitoring calls, adjust per-test as necessary.
		//
		// Sometimes emulators, for whatever reason, launch the app after a delay of up to 100s and the
		// logcat is filled with time-consuming Java exceptions unrelated to our test. We need to account
		// for that. Most of the tests used 30s as the activity start timeout, so let's give the emulator
		// up to 2 minutes to gather all its ducks in the row + 30 "standard" seconds for our test app
		// to start.
		//
		// It is recommended that no test waiting for the "Displayed:" message waits shorter than this
		public const int ActivityStartTimeoutInSeconds = 150;

		protected static string DeviceAbi { get; private set; }

		protected static int DeviceSdkVersion { get; private set;}

		static string _shellEchoOutput = null;
		protected static bool IsDeviceAttached (bool refreshCachedValue = false)
		{
			if (string.IsNullOrEmpty (_shellEchoOutput) || refreshCachedValue) {
				// run this twice as sometimes the first time returns the
				// device as "offline".
				RunAdbCommand ("devices");
				var devices = RunAdbCommand ("devices");
				Console.Out.WriteLine ($"LOG adb devices: {devices}");
				_shellEchoOutput = RunAdbCommand ("shell echo OK", timeout: 15);
			}
			return _shellEchoOutput.Contains ("OK");
		}

		/// <summary>
		/// Checks if there is a device available
		/// * Defaults to Assert.Fail ()
		/// </summary>
		public static void AssertHasDevices (bool fail = true)
		{
			if (!IsDeviceAttached (refreshCachedValue: true)) {
				var message = "This test requires an attached device or emulator.";
				if (fail) {
					Assert.Fail (message);
				} else {
					Assert.Inconclusive (message);
				}
			}
		}

		/// <summary>
		/// Probes the Android package manager service the same way `bundletool build-apks
		/// --connected-device` (which runs `pm list features`) and `adb install` do. On CI the
		/// emulator's system_server sometimes wedges while `adb shell echo OK` still succeeds, so
		/// <see cref="IsDeviceAttached"/> reports the device as healthy even though every subsequent
		/// build/install fails deep inside a test with a cryptic
		/// "Failure calling service package: Broken pipe" (XABAS0000). Retries a few times so a
		/// momentary hiccup does not trigger an unnecessary emulator restart.
		/// </summary>
		protected static bool IsPackageManagerResponsive (out string diagnostic)
		{
			string output = "";
			for (int attempt = 0; attempt < 3; attempt++) {
				output = (RunAdbCommand ("shell pm list features", timeout: 30) ?? "").Trim ();
				bool broken = output.Contains ("Failure calling service", StringComparison.OrdinalIgnoreCase) ||
					output.Contains ("Broken pipe", StringComparison.OrdinalIgnoreCase) ||
					output.Contains ("Can't find service", StringComparison.OrdinalIgnoreCase);
				// A responsive package service always lists the framework's own features.
				if (!broken && output.Contains ("feature:", StringComparison.OrdinalIgnoreCase)) {
					diagnostic = output;
					return true;
				}
				WaitFor ((int) TimeSpan.FromSeconds (2).TotalMilliseconds);
			}
			diagnostic = output;
			return false;
		}

		/// <summary>
		/// Fails fast, with a clear reason, when the emulator's package manager service is
		/// unusable — instead of letting the app build/install fail cryptically later and
		/// reporting an emulator crash as N unrelated test failures. Attempts one emulator
		/// restart first; if the service is still broken the run is marked inconclusive
		/// (an infrastructure problem, not a product regression).
		/// </summary>
		protected static void AssertPackageManagerResponsive ()
		{
			if (IsPackageManagerResponsive (out _)) {
				return;
			}

			Console.Out.WriteLine ("Android package manager service is unresponsive; restarting the emulator.");
			RestartDevice ();
			AssertHasDevices ();

			if (!IsPackageManagerResponsive (out string diagnostic)) {
				Assert.Inconclusive (
					"Android package manager service is unresponsive even after restarting the emulator " +
					"(system_server likely crashed). Skipping so an emulator failure is not reported as a test failure. " +
					$"Last 'adb shell pm list features' output: {diagnostic}");
			}
		}

		// Classes can overlap under method-level parallelism, so only the first class to start
		// prepares the device and only the last one to finish cleans it up.
		static readonly object deviceClassesLock = new object ();
		static int activeDeviceClasses;

		[ClassInitialize (InheritanceBehavior.BeforeEachDerivedClass)]
		public static void DeviceSetup (TestContext context)
		{
			lock (deviceClassesLock) {
				if (activeDeviceClasses++ > 0)
					return;
				SetupDevice ();
			}
		}

		/// <summary>Prepares the device again, e.g. after <see cref="RestartDevice"/>, without counting another class.</summary>
		protected static void ResetupDevice ()
		{
			lock (deviceClassesLock) {
				IsDeviceAttached (refreshCachedValue: true);
				SetupDevice ();
			}
		}

		static void SetupDevice ()
		{
			if (IsDeviceAttached ()) {
				try {
					DeviceSdkVersion = GetSdkVersion ();
					if (DeviceSdkVersion != -1) {
						if (DeviceSdkVersion >= 21)
							DeviceAbi = RunAdbCommand ("shell getprop ro.product.cpu.abilist64").Trim ();

						if (string.IsNullOrEmpty (DeviceAbi))
							DeviceAbi = (RunAdbCommand ("shell getprop ro.product.cpu.abi") ?? RunAdbCommand ("shell getprop ro.product.cpu.abi2")) ?? "x86_64";

						if (DeviceAbi.Contains (",")) {
							DeviceAbi = DeviceAbi.Split (',')[0];
						}
					} else {
						Console.Out.WriteLine ($"LOG GetSdkVersion: {DeviceSdkVersion}");
						DeviceAbi = "x86_64";
					}
				} catch (Exception ex) {
					Console.Error.WriteLine ("Failed to determine whether there is Android target emulator or not: " + ex);
				}
				SetAdbLogcatBufferSize (128);
				CreateGuestUser (GuestUserName);
				return;
			}
			Console.Out.WriteLine ($"LOG DeviceSetup: No Device!!!!");
			DeviceAbi = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64-v8a" : "x86_64";
		}

		[ClassCleanup (InheritanceBehavior.BeforeEachDerivedClass)]
		public static void DeviceTearDown (TestContext context)
		{
			lock (deviceClassesLock) {
				if (--activeDeviceClasses > 0 || SkipsClassCleanup (context))
					return;
				TearDownDevice ();
			}
		}

		static void TearDownDevice ()
		{
			if (IsDeviceAttached ()) {
				// make sure we are not on a guest user anymore.
				SwitchUser ();
				DeleteGuestUser (GuestUserName);

				var packages = TestPackageNames.Values.ToArray ();
				TestPackageNames.Clear ();
				foreach (var package in packages) {
					RunAdbCommand ($"uninstall {package}");
				}
			}
		}

		[TestInitialize]
		public virtual void SetupTest ()
		{
			if (!IsDeviceAttached (refreshCachedValue: true)) {
				CaptureDeviceState (Root);
				// something went wrong with the emulator.
				// lets restart it.
				RestartDevice ();
				AssertHasDevices ();
			}

			// `adb shell echo OK` can succeed while the package manager service is wedged, so
			// verify it is responsive before a test wastes time building/installing an app that
			// would otherwise fail with a cryptic "Failure calling service package" error.
			AssertPackageManagerResponsive ();

			// We want to start with a clean logcat buffer for each test
			ClearAdbLogcat ();
		}

		[TestCleanup]
		public override void CleanupTest ()
		{
			if (TestContext.CurrentTestOutcome == UnitTestOutcome.Failed) {
				CaptureDeviceState (Root);
			}
			if (TestContext.CurrentTestOutcome == UnitTestOutcome.Failed && IsDeviceAttached () &&
					TestOutputDirectories.TryGetValue (TestId, out string outputDir)) {
				Directory.CreateDirectory (outputDir);
				string local = Path.Combine (outputDir, "screenshot.png");
				string deviceLog = Path.Combine (outputDir, "logcat-failed.log");
				string remote = "/data/local/tmp/screenshot.png";
				string localUi = Path.Combine (outputDir, "ui.xml");
				RunAdbCommand ($"shell screencap {remote}");

				// Give the app a chance to finish logging
				WaitFor (1000);
				var output = RunAdbCommand ($"logcat -d");
				File.WriteAllText (deviceLog, output);
				RunAdbCommand ($"pull {remote} \"{local}\"");
				RunAdbCommand ($"shell rm {remote}");
				if (File.Exists (local)) {
					TestContext.AddResultFile (local);
				} else {
					Console.WriteLine ($"{local} did not exist!");
				}
				var ui = GetUI (timeoutInSeconds: 0);
				ui.Save (localUi);
				if (File.Exists (localUi)) {
					TestContext.AddResultFile (localUi);
				} else {
					Console.WriteLine ($"{localUi} did not exist!");
				}
			}

			base.CleanupTest ();
		}

		// Best-effort device-state snapshot captured on test failure so that on-device
		// install/deploy failures can be classified from CI artifacts instead of guessed:
		// connectivity (adb devices/get-state), disk pressure (df, dumpsys diskstats),
		// storage-service readiness (dumpsys storaged - the StorageStatsManager NPE seen
		// during install-create), boot completion, and how many test apps have piled up.
		// See dotnet/android#11830.
		protected void CaptureDeviceState (string outputDir)
		{
			var sb = new StringBuilder ();
			sb.AppendLine (CultureInfo.InvariantCulture, $"Captured at {DateTime.UtcNow:O}; ADB_TARGET={Environment.GetEnvironmentVariable ("ADB_TARGET")}");
			if (!IsWindows) {
				var (code, output, error) = RunProcessWithExitCode ("/bin/ps", "-axo pid,ppid,stat,etime,comm", timeoutInSeconds: 5);
				output = string.Join ("\n", output?.Split ('\n').Where (line =>
					line.Contains ("emulator", StringComparison.OrdinalIgnoreCase) ||
					line.Contains ("qemu", StringComparison.OrdinalIgnoreCase) ||
					line.TrimEnd ().EndsWith ("/adb", StringComparison.Ordinal)) ?? []);
				sb.AppendLine (CultureInfo.InvariantCulture, $"===== host processes =====\nexitCode={code}\n{output}\n{error}");
			}
			string emulator = Path.Combine (AndroidSdkPath, "emulator", IsWindows ? "emulator.exe" : "emulator");
			if (File.Exists (emulator)) {
				var (code, output, error) = RunProcessWithExitCode (emulator, "-version", timeoutInSeconds: 5);
				sb.AppendLine (CultureInfo.InvariantCulture, $"===== emulator -version =====\nexitCode={code}\n{output}\n{error}");
			}
			// StartAndroidEmulator's supervisor records the emulator PID and its exit status here.
			if (Directory.Exists (XABuildPaths.TestAssemblyOutputDirectory)) {
				foreach (var processLog in Directory.EnumerateFiles (XABuildPaths.TestAssemblyOutputDirectory, "logcat-*.process.log")) {
					using var reader = new StreamReader (File.Open (processLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
					sb.AppendLine (CultureInfo.InvariantCulture, $"===== {Path.GetFileName (processLog)} =====\n{reader.ReadToEnd ()}");
				}
			}
			void AppendAdb (string title, string command)
			{
				sb.AppendLine (CultureInfo.InvariantCulture, $"===== {title} =====");
				var (code, output, error) = RunAdbCommandWithExitCode (command, timeout: 5);
				sb.AppendLine (CultureInfo.InvariantCulture, $"exitCode={code}\nstdout:\n{output}\nstderr:\n{error}");
				sb.AppendLine ();
			}
			AppendAdb ("adb devices -l", "devices -l");
			AppendAdb ("adb get-state", "get-state");
			// Skip device queries when it is gone, or each would wait for its timeout.
			bool attached = IsDeviceAttached (refreshCachedValue: true);
			if (!attached)
				sb.AppendLine ("No responsive device attached; skipping device queries.");
			foreach (var (title, command) in !attached ? [] : new [] {
					("getprop sys.boot_completed", "shell getprop sys.boot_completed"),
					("getprop dev.bootcomplete", "shell getprop dev.bootcomplete"),
					("getprop persist.sys.locale", "shell getprop persist.sys.locale"),
					("service list", "shell service list"),
					("emulated volumes", "shell sm list-volumes all"),
					("dumpsys mount", "shell dumpsys mount"),
					("dumpsys vold", "shell dumpsys vold"),
					("external storage services", "shell dumpsys activity services com.android.externalstorage"),
					("df /data", "shell df /data"),
					("df /storage/emulated/0", "shell df /storage/emulated/0"),
					("dumpsys diskstats", "shell dumpsys diskstats"),
					("dumpsys storaged", "shell dumpsys storaged"),
					("pm list packages -3", "shell pm list packages -3"),
					("recent logcat", "logcat -d -b all -t 2000"),
				}) {
				AppendAdb (title, command);
			}

			Directory.CreateDirectory (outputDir);
			string localState = Path.Combine (outputDir, $"device-state-{Guid.NewGuid ():N}.log");
			File.WriteAllText (localState, sb.ToString ());
			if (File.Exists (localState)) {
				TestContext.AddResultFile (localState);
			} else {
				Console.WriteLine ($"{localState} did not exist!");
			}
		}

		protected static int GetSdkVersion ()
		{
			var command = $"shell getprop ro.build.version.sdk";
			var result = RunAdbCommand (command);
			if (result.Contains ("*")) {
				// Run the command again, we likely got:
				// * daemon not running; starting now at tcp:5037
				// * daemon started successfully
				// adb.exe: device offline
				Console.WriteLine ($"Retrying:\n{command}\n{result}");
				result = RunAdbCommand (command);
			}
			if (!int.TryParse (result, out var sdkVersion)) {
				sdkVersion = -1;
			}
			return sdkVersion;
		}

		public static void RestartDevice (bool requireNewEmulator = false, string? avdName = null, int? emulatorPort = null)
		{
			Console.Out.WriteLine ($"Trying to restart Emulator");
			// shell out to msbuild and start the emulator again
			var dotnet = new DotNetCLI (Path.Combine (XABuildPaths.TopDirectory, "src", "Xamarin.Android.Build.Tasks", "Tests", "Xamarin.Android.Build.Tests", "Emulator.csproj"));
			dotnet.ProjectDirectory = XABuildPaths.TestAssemblyOutputDirectory;
			var parameters = new List<string> {
				"TestAvdForceCreation=false",
				$"Configuration={XABuildPaths.Configuration}",
				$"RequireNewEmulator={requireNewEmulator}",
			};
			if (!string.IsNullOrEmpty (avdName))
				parameters.Add ($"TestAvdName={avdName}");
			if (emulatorPort.HasValue)
				parameters.Add ($"_AdbEmulatorPort={emulatorPort.Value}");
			if (!dotnet.Build ("AcquireAndroidTarget", parameters: parameters.ToArray ())) {
				bool isTransient = dotnet.LastBuildOutput.Any (line =>
					line.Contains ("did not finish launching", StringComparison.OrdinalIgnoreCase) ||
					line.Contains ("Emulator failed to start", StringComparison.OrdinalIgnoreCase) ||
					line.Contains ("failed to exit within the timeout", StringComparison.OrdinalIgnoreCase));
				if (isTransient) {
					Assert.Inconclusive ("Failed to acquire emulator due to transient infrastructure issue.");
				}
				Assert.Fail ("Failed to acquire emulator.");
			}
			WaitFor ((int)TimeSpan.FromSeconds (5).TotalMilliseconds);
		}

		protected static void RunAdbInput (string command, params object [] args)
		{
			RunAdbCommand ($"shell {command} {string.Join (" ", args)}");
		}

		protected static string SetAdbLogcatBufferSize (int sizeInMeg)
		{
			return RunAdbCommand ($"logcat -G {sizeInMeg}M");
		}

		protected static string ClearAdbLogcat ()
		{
			return RunAdbCommand ("logcat -c");
		}

		protected static string ClearShellProp (string propName)
		{
			return RunAdbCommand ($"shell setprop {propName} \"''\"");
		}

		static string GetAdbStartActivityCommand (string activity, IReadOnlyDictionary<string, string>? extras)
		{
			string extraArguments = extras is null
				? ""
				: string.Join ("", extras.Select (extra => $" --es '{extra.Key.Replace ("'", "'\\''")}' '{extra.Value.Replace ("'", "'\\''")}'"));
			return $"shell am start -S -n '{activity.Replace ("'", "'\\''")}'{extraArguments}";
		}

		protected static string AdbStartActivity (string activity)
		{
			return RunAdbCommand (GetAdbStartActivityCommand (activity, extras: null));
		}

		protected static void RunProjectAndAssert (XamarinAndroidApplicationProject proj, ProjectBuilder builder, string logName = "run.log", Dictionary<string, string> environmentVariables = null, bool doNotCleanupOnUpdate = false, string [] parameters = null)
		{
			builder.BuildLogFile = logName;
			Assert.IsTrue (builder.RunTarget (proj, "Run", doNotCleanupOnUpdate: doNotCleanupOnUpdate, parameters: parameters, environmentVariables: environmentVariables), "Project should have run.");
		}

		protected static void StartActivityAndAssert (XamarinAndroidApplicationProject proj, IReadOnlyDictionary<string, string>? extras = null)
		{
			string activity = $"{proj.PackageName}/{proj.JavaPackageName}.MainActivity";
			var (exitCode, output, error) = RunAdbCommandWithExitCode (GetAdbStartActivityCommand (activity, extras));
			Assert.IsTrue (exitCode == 0 && output.Contains ("Starting: Intent { cmp="), $"Attempt to start activity failed with: {output}{error}");
		}

		protected TimeSpan ProfileFor (Func<bool> func, TimeSpan? timeout = null)
		{
			var stopwatch = new Stopwatch ();
			stopwatch.Start ();
			WaitFor (timeout ?? TimeSpan.FromMinutes (1), func);
			stopwatch.Stop ();
			return stopwatch.Elapsed;
		}

		protected static bool MonitorAdbLogcat (Func<string, bool> action, string logcatFilePath, int timeout = 15, Action? onMonitoringStarted = null)
		{
			string ext = Environment.OSVersion.Platform != PlatformID.Unix ? ".exe" : "";
			string adb = Path.Combine (AndroidSdkPath, "platform-tools", "adb" + ext);
			string adbTarget = Environment.GetEnvironmentVariable ("ADB_TARGET");
			var info = new ProcessStartInfo (adb, $"{adbTarget} logcat") {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
				WindowStyle = ProcessWindowStyle.Hidden,
			};

			bool didActionSucceed = false;
			using (var sw = File.CreateText (logcatFilePath)) {
				// Process already-buffered logcat lines first so startup messages emitted before
				// this monitor starts are still visible to tests.
				if (TryMatchLogcatOutput (RunAdbCommand ("logcat -d"), sw, action)) {
					sw.Flush ();
					return true;
				}

				using (var proc = Process.Start (info)) {
					try {
						onMonitoringStarted?.Invoke ();
						using var cts = new CancellationTokenSource (TimeSpan.FromSeconds (timeout));
						foreach (var line in proc.ReadAllLinesAsync (cts.Token).ToBlockingEnumerable ()) {
							sw.WriteLine (line.Content);
							if (action (line.Content)) {
								didActionSucceed = true;
								break;
							}
						}
					} catch (OperationCanceledException) {
					} finally {
						proc.Kill ();
						proc.WaitForExit ();
						sw.Flush ();
					}
					return didActionSucceed;
				}
			}
		}

		static bool TryMatchLogcatOutput (string output, TextWriter logcatOutput, Func<string, bool> action)
		{
			bool didActionSucceed = false;
			using (var sr = new StringReader (output ?? "")) {
				string line = sr.ReadLine ();
				while (line != null) {
					logcatOutput.WriteLine (line);
					if (action (line)) {
						didActionSucceed = true;
						break;
					}
					line = sr.ReadLine ();
				}
			}
			return didActionSucceed;
		}

		protected static bool WaitForDebuggerToStart (string logcatFilePath, int timeout = 120)
		{
			bool result = MonitorAdbLogcat ((line) => {
				return line.IndexOf ("Trying to initialize the debugger with options:", StringComparison.OrdinalIgnoreCase) > 0;
			}, logcatFilePath, timeout);
			return result;
		}

		static Regex regex = new Regex (@"\s*(\++)(?<seconds>\d+)s(?<milliseconds>\d+)ms", RegexOptions.Compiled | RegexOptions.ExplicitCapture);

		protected static bool WaitForPermissionActivity (string logcatFilePath, int timeout = 5)
		{
			string activityNamespace = "com.android.permissioncontroller";
			string activityName = "com.android.packageinstaller.permission.ui.ReviewPermissionsActivity";
			bool result = WaitForActivityToStart (activityNamespace, activityName, logcatFilePath, timeout);
			if (result)
				ClickButton ("", "com.android.permissioncontroller:id/continue_button", "CONTINUE");
			return result;
		}

		protected static void ClearBlockingDialogs ()
		{
			ClickButton ("", "android:id/aerr_wait", "Wait");
			WaitFor ((int)TimeSpan.FromSeconds (2).TotalMilliseconds);
		}

		protected static bool WaitForAppBuiltForOlderAndroidWarning (string packageName, string logcatFilePath, int timeout = 5)
		{
			bool result = MonitorAdbLogcat ((line) => {
				return line.Contains ($"ActivityTaskManager: Showing SDK deprecation warning for package {packageName}");
			}, logcatFilePath, timeout);
			if (result)
				ClickButton ("", "android:id/button1", "OK");
			return result;
		}

		protected static bool WaitForActivityToStart (string activityNamespace, string activityName, string logcatFilePath, int timeout = 120)
		{
			return WaitForActivityToStart (activityNamespace, activityName, logcatFilePath, out TimeSpan time, timeout);
		}

		protected static bool WaitForActivityToStart (string activityNamespace, string activityName, string logcatFilePath, out TimeSpan startupTime, int timeout = 120)
		{
			startupTime = TimeSpan.Zero;
			string capturedLine = string.Empty;
			bool result = MonitorAdbLogcat ((line) => {
				capturedLine = line;
				var idx1 = line.IndexOf ("ActivityManager: Displayed", StringComparison.OrdinalIgnoreCase);
				var idx2 = idx1 > 0 ? 0 : line.IndexOf ("ActivityTaskManager: Displayed", StringComparison.OrdinalIgnoreCase);
				return (idx1 > 0 || idx2 > 0) && line.Contains (activityNamespace) && line.Contains (activityName);
			}, logcatFilePath, timeout);
			var match = regex.Match (capturedLine);
			if (match.Success) {
				startupTime = new TimeSpan (0, 0, 0,
					int.Parse (match.Groups ["seconds"].Value, CultureInfo.InvariantCulture),
					int.Parse (match.Groups ["milliseconds"].Value, CultureInfo.InvariantCulture));
			}
			if (result)
				return true;

			string activityState = RunAdbCommand ("shell dumpsys activity activities", timeout: 10);
			result = IsActivityResumed (activityState, activityNamespace, activityName);
			string diagnostics = $"""

				===== Activity start detection: {(result ? "resumed" : "not detected")} =====
				===== dumpsys activity activities =====
				{activityState}
				===== pidof {activityNamespace} =====
				{RunAdbCommand ($"shell pidof {activityNamespace}", timeout: 5)}
				""";
			if (!result) {
				diagnostics += $"""
					===== dumpsys window windows =====
					{RunAdbCommand ("shell dumpsys window windows", timeout: 10)}
					""";
			}
			File.AppendAllText (logcatFilePath, diagnostics);
			Console.Out.WriteLine (diagnostics);
			return result;
		}

		static bool IsActivityResumed (string activityState, string activityNamespace, string activityName)
		{
			string componentPrefix = activityNamespace + "/";
			foreach (string line in activityState.Split ('\n')) {
				if (!line.Contains ("ResumedActivity", StringComparison.OrdinalIgnoreCase))
					continue;
				foreach (string field in line.Split (new [] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)) {
					if (!field.StartsWith (componentPrefix, StringComparison.OrdinalIgnoreCase))
						continue;
					string activity = field.Substring (componentPrefix.Length).TrimStart ('.');
					return activity.Equals (activityName, StringComparison.OrdinalIgnoreCase) ||
						activity.EndsWith ("." + activityName, StringComparison.OrdinalIgnoreCase);
				}
			}
			return false;
		}

		protected static XDocument GetUI (int timeoutInSeconds = 120)
		{
			var ui = RunAdbCommand ("exec-out uiautomator dump /dev/tty");
			int time = 0;
			while (ui.Contains ("ERROR:")) {
				ui = RunAdbCommand ("exec-out uiautomator dump /dev/tty");
				WaitFor (1);
				time += 1;
				if (time * 1000 > timeoutInSeconds)
					break;
			}
			ui = ui.Replace ("UI hierchary dumped to: /dev/tty", string.Empty).Trim ();
			try {
				return XDocument.Parse (ui);
			} catch {
				return XDocument.Parse ("<node />");
			}
		}

		protected static (int x, int y, int w, int h)? GetControlBounds (string packageName, string uiElement, string text, int timeoutInSeconds = 120)
		{
			var regex = new Regex (@"[(0-9)]\d*", RegexOptions.Compiled);
			var uiDoc = GetUI (timeoutInSeconds);
			var node = uiDoc.XPathSelectElement ($"//node[contains(@resource-id,'{uiElement}')]");
			if (node == null)
				node = uiDoc.XPathSelectElement ($"//node[contains(@content-desc,'{uiElement}')]");
			if (node == null)
				node = uiDoc.XPathSelectElement ($"//node[contains(@text,'{text}')]");
			if (node == null)
				return null;
			var bounds = node.Attribute ("bounds");
			var matches = regex.Matches (bounds.Value);
			int.TryParse (matches [0].Value, out int x);
			int.TryParse (matches [1].Value, out int y);
			int.TryParse (matches [2].Value, out int w);
			int.TryParse (matches [3].Value, out int h);
			return (x: x, y: y, w: w, h: h);
		}

		protected static bool ClickButton (string packageName, string buttonName, string buttonText, int timeoutInSeconds = 30)
		{
			var bounds = GetControlBounds (packageName, buttonName, buttonText, timeoutInSeconds);
			if (!bounds.HasValue)
				return false;
			RunAdbInput ("input tap", bounds.Value.x + ((bounds.Value.w - bounds.Value.x) / 2), bounds.Value.y + ((bounds.Value.h - bounds.Value.y) / 2));
			return true;
		}

		/// <summary>
		/// Returns the first device listed via `adb devices`
		///
		/// Output is:
		/// > adb devices
		/// List of devices attached
		/// 89RY0AEFA device
		/// </summary>
		/// <returns></returns>
		protected static string GetAttachedDeviceSerial ()
		{
			var (code, serial, error) = RunAdbCommandWithExitCode ("get-serialno");
			if (code != 0)
				Assert.Fail ($"Could not get the serial for the selected ADB target: {error}");
			return serial.Trim ();
		}

		protected static string [] GetOverrideDirectoryPaths (string packageName, string abi)
		{
			return new string [] {
				$"/data/data/{packageName}/files/.__override__/{abi}",
				$"/storage/emulated/0/Android/data/{packageName}/files/.__override__/{abi}",
				$"/mnt/shell/emulated/0/Android/data/{packageName}/files/.__override__/{abi}",
				$"/storage/sdcard/Android/data/{packageName}/files/.__override__/{abi}",
			};
		}

		protected static void CreateGuestUser (string username)
		{
			if (GetUserId (username) == -1)
				RunAdbCommand ($"shell pm create-user --guest {username}");
		}

		protected static void DeleteGuestUser (string username)
		{
			int userId = GetUserId (username);
			if (userId > 0)
				RunAdbCommand ($"shell pm remove-user --guest {userId}");
		}

		protected static int GetUserId (string username)
		{
			string output = RunAdbCommand ($"shell pm list users");
			if (string.IsNullOrEmpty (username))
				username = "Owner";
			Regex regex = new Regex ($@"UserInfo{{(?<userId>\d+):{username}", RegexOptions.Compiled);
			Console.WriteLine (output);
			var match = regex.Match (output);
			if (match.Success) {
				return int.Parse (match.Groups ["userId"].Value, CultureInfo.InvariantCulture);
			}
			return -1;
		}

		protected static bool SwitchUser (string username = "")
		{
			int userId = GetUserId (username);
			if (userId == -1)
				userId = 0;
			if (userId >= 0) {
				RunAdbCommand ($"shell am switch-user {userId}");
				return true;
			}
			return false;
		}
	}
}
