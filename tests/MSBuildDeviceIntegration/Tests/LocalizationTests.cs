using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;
using Humanizer;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;

namespace Xamarin.Android.Build.Tests
{
#nullable enable
	[TestClass]
	[TestCategory ("UsesDevice")]
	[NoClassCleanup]
	public class NativeAotSatelliteAssemblyTests : DeviceTest
	{
		[TestMethod]
		public void LoadsReferencedProjectSatelliteAssembly ()
		{
			const AndroidRuntime runtime = AndroidRuntime.NativeAOT;
			var path = Path.Combine ("temp", TestName);
			var library = new DotNetStandard {
				ProjectName = "Localization",
				Sdk = "Microsoft.NET.Sdk",
				TargetFramework = XABuildConfig.LatestDotNetTargetFramework,
				IsRelease = true,
				Sources = {
					new BuildItem.Source ("Texts.cs") {
						TextContent = () => """
							#nullable enable
							using System.Globalization;
							using System.Resources;

							namespace Localization;

							public static class Texts
							{
								public static string? Hello (string culture) =>
									new ResourceManager ("Localization.Strings", typeof (Texts).Assembly)
										.GetString ("Hello", CultureInfo.GetCultureInfo (culture));
							}
							""",
					},
				},
				OtherBuildItems = {
					new BuildItem ("EmbeddedResource", "Strings.resx") {
						TextContent = () => InlineData.ResxWithContents ("""<data name="Hello"><value>Hello</value></data>"""),
					},
					new BuildItem ("EmbeddedResource", "Strings.nl.resx") {
						TextContent = () => InlineData.ResxWithContents ("""<data name="Hello"><value>Hallo</value></data>"""),
					},
				},
			};
			using var libraryBuilder = CreateDllBuilder (Path.Combine (path, library.ProjectName));
			Assert.IsTrue (libraryBuilder.Build (library), "The localization library should build.");

			var app = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime, "satelliteresources")) {
				ProjectName = "SatelliteApp",
				RootNamespace = "SatelliteApp",
				IsRelease = true,
				OtherBuildItems = {
					new BuildItem ("EmbeddedResource", "Strings.resx") {
						TextContent = () => InlineData.ResxWithContents ("""<data name="Hello"><value>App hello</value></data>"""),
					},
					new BuildItem ("EmbeddedResource", "Strings.nl.resx") {
						TextContent = () => InlineData.ResxWithContents ("""<data name="Hello"><value>App hallo</value></data>"""),
					},
				},
			};
			app.SetRuntime (runtime);
			app.SetRuntimeIdentifiers ([DeviceAbi]);
			app.SetDefaultTargetDevice ();
			app.AddReference (library);
			string marker = $"satellites-{Guid.NewGuid ():N}: ";
			app.MainActivity = app.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", $$"""
				var culture = new global::System.Globalization.CultureInfo ("nl-NL");
				var appHello = new global::System.Resources.ResourceManager ("SatelliteApp.Strings", typeof (MainActivity).Assembly).GetString ("Hello", culture);
				Android.Util.Log.Info ("SatelliteResources", "{{marker}}" + appHello + "|" + Localization.Texts.Hello (culture.Name));
				""");

			using var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName));
			Assert.IsTrue (appBuilder.Install (app), "The NativeAOT app should install.");
			try {
				string actual = "";
				Assert.IsTrue (MonitorAdbLogcat (line => {
					int index = line.IndexOf (marker, StringComparison.Ordinal);
					if (index < 0) {
						return false;
					}
					actual = line [(index + marker.Length)..];
					return true;
				}, Path.Combine (Root, appBuilder.ProjectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds,
					onMonitoringStarted: () => StartActivityAndAssert (app)), "The app did not log the localized resource.");
				Assert.AreEqual ("App hallo|Hallo", actual, "The app and referenced-project lookups should both use their nl satellites.");
			} finally {
				appBuilder.BuildLogFile = "uninstall.log";
				Assert.IsTrue (appBuilder.Uninstall (app), "The NativeAOT app should uninstall.");
			}
		}
	}
#nullable restore

	[TestClass]
	[NoClassCleanup]
	public class LocalizationCoreCLRTests : LocalizationTests
	{
		public LocalizationCoreCLRTests () : base (AndroidRuntime.CoreCLR) { }
	}

	[TestClass]
	[NoClassCleanup]
	public class LocalizationNativeAOTTests : LocalizationTests
	{
		public LocalizationNativeAOTTests () : base (AndroidRuntime.NativeAOT) { }
	}

	[TestCategory ("Localization")]
	[DoNotParallelize]
	public abstract class LocalizationTests : DeviceTest
	{
		static readonly Dictionary<AndroidRuntime, (ProjectBuilder builder, XamarinAndroidApplicationProject proj)> preparedApps = new ();
		static readonly HashSet<AndroidRuntime> installedRuntimes = new ();
		// Cache build failures, but let each test recover from a device failure.
		static readonly Dictionary<AndroidRuntime, ExceptionDispatchInfo> setupFailures = new ();

		ProjectBuilder builder;
		XamarinAndroidApplicationProject proj;
		string localeFileSuffix;
		readonly AndroidRuntime runtime;
		readonly bool isRelease;

		protected LocalizationTests (AndroidRuntime runtime)
		{
			this.runtime = runtime;
			isRelease = runtime == AndroidRuntime.NativeAOT;
		}

		void BeforeAllTests ()
		{
			proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime, "LocalizationTests")) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetDefaultTargetDevice ();

			proj.PackageReferences.Add (new Package {
				Id = "Humanizer",
				Version = "2.14.1",
			});
			var source = proj.DefaultMainActivity
				.Replace ("//${USINGS}", @"using Humanizer;
using System.Globalization;");
			source = source.Replace ("//${AFTER_ONCREATE}", @"button.Text = $""Strings.SomeString={Strings.SomeString}"";
			Console.WriteLine ($""LocaleNative={Java.Util.Locale.Default.Language}-{Java.Util.Locale.Default.Country}"");
			Console.WriteLine ($""CurrentCulture={System.Globalization.CultureInfo.CurrentCulture.Name}"");
			Console.WriteLine ($""Strings.SomeString={Strings.SomeString}"");
			Console.WriteLine ($""Humanizer={DateTime.UtcNow.AddHours(-30).Humanize()}"");
");
			proj.MainActivity = source;
			InlineData.AddCultureResourcesToProject (proj, "Strings", "SomeString");
			InlineData.AddCultureResourceDesignerToProject (proj, proj.RootNamespace ?? proj.ProjectName, "Strings", "SomeString");

			builder = CreateApkBuilder (Path.Combine ("temp", $"LocalizationTests{runtime}"));
			builder.BuildLogFile = "onetimesetup-build.log";
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
		}

		[TestInitialize]
		public override void SetupTest ()
		{
			deviceRecoveries = 0;
			if (setupFailures.TryGetValue (runtime, out var failure))
				failure.Throw ();
			if (preparedApps.TryGetValue (runtime, out var app)) {
				(builder, proj) = app;
			} else {
				try {
					BeforeAllTests ();
				} catch (Exception ex) {
					setupFailures [runtime] = ExceptionDispatchInfo.Capture (ex);
					throw;
				}
				preparedApps [runtime] = (builder, proj);
			}

			var localeParam = TestContext.TestData? [0] as string;
			if (!string.IsNullOrEmpty (localeParam)) {
				localeFileSuffix = localeParam.Replace ("/", "-");
			}
		}

		/// <summary>
		/// Calling BaseTest.CleanupTest() will cause our shared test directory to be deleted after any test passes
		/// This can be problematic for cases that run dozens or hundreds of tests with the same root (CheckTimeZoneInfoIsCorrect, CheckLocalizationIsCorrect)
		/// </summary>
		[TestCleanup]
		public override void CleanupTest ()
		{
			if (TestContext.CurrentTestOutcome == UnitTestOutcome.Failed)
				CaptureDeviceState (Root);
			// MSTest also runs cleanup after a failed [TestInitialize], before the app was built.
			if (builder is null)
				return;
			string output = Path.Combine (Root, builder.ProjectDirectory);
			if (TestContext.CurrentTestOutcome == UnitTestOutcome.Failed && Directory.Exists (output)) {
				foreach (var setupFile in Directory.GetFiles (output, $"*onetimesetup*log", SearchOption.AllDirectories)) {
					TestContext.AddResultFile (setupFile);
				}
				foreach (var testFile in Directory.GetFiles (output, $"*{localeFileSuffix}*log", SearchOption.AllDirectories)) {
					TestContext.AddResultFile (testFile);
				}
			}
		}

		/// <summary>
		/// CheckLocalizationIsCorrect changes the device-wide locale; restore the default so later suites on the same device are unaffected.
		/// </summary>
		[ClassCleanup (InheritanceBehavior.BeforeEachDerivedClass)]
		public static void RestoreDeviceLocale ()
		{
			if (!IsDeviceAttached ())
				return;
			ClearAdbLogcat ();
			RunAdbCommand ("shell \"su root setprop persist.sys.locale en-US;su root stop;sleep 5;su root start;\"");
			var logcatFile = Path.Combine (XABuildPaths.TestOutputDirectory, "restore-locale-logcat.log");
			if (!MonitorAdbLogcat (l => l.Contains ("ActivityManager: Finished processing BOOT_COMPLETED"), logcatFile, timeout: 60))
				Console.Out.WriteLine ($"{nameof (RestoreDeviceLocale)}: waiting for boot to complete failed or timed out.");
		}



		const int LOCALIZATION_NODE_COUNT = 15;
		const int LOCALIZATION_RETRY_COUNT = 3;

		static List<string> GetLocalizationTestInfo ()
		{
			var tests = new List<string> ();
			var ignore = new string [] {
				"he-IL", // maps to wi-IL on Android.
				"id-ID", // maps to in-ID on Android
			};
			foreach (CultureInfo ci in CultureInfo.GetCultures(CultureTypes.SpecificCultures)) {
				if (ci.Name.Length > 5) {
					Console.WriteLine ($"Skipping {ci.Name} Localization Test");
					continue;
				}
				if (ignore.Contains (ci.Name)) {
					Console.WriteLine ($"Ignoring {ci.Name} Localization Test");
					continue;
				}
				tests.Add (ci.Name);
			}
			return tests;
		}

		static object [] GetLocalizationTestCases (int node)
		{
			var tests = GetLocalizationTestInfo ();
			return tests.Where (p => tests.IndexOf (p) % LOCALIZATION_NODE_COUNT == node).ToArray ();
		}

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 0 })]
		public void CheckLocalizationIsCorrectNode1 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 1 })]
		public void CheckLocalizationIsCorrectNode2 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 2 })]
		public void CheckLocalizationIsCorrectNode3 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 3 })]
		public void CheckLocalizationIsCorrectNode4 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 4 })]
		public void CheckLocalizationIsCorrectNode5 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 5 })]
		public void CheckLocalizationIsCorrectNode6 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 6 })]
		public void CheckLocalizationIsCorrectNode7 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 7 })]
		public void CheckLocalizationIsCorrectNode8 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 8 })]
		public void CheckLocalizationIsCorrectNode9 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 9 })]
		public void CheckLocalizationIsCorrectNode10 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 10 })]
		public void CheckLocalizationIsCorrectNode11 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 11 })]
		public void CheckLocalizationIsCorrectNode12 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 12 })]
		public void CheckLocalizationIsCorrectNode13 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 13 })]
		public void CheckLocalizationIsCorrectNode14 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestCases), new object [] { 14 })]
		public void CheckLocalizationIsCorrectNode15 (string locale) => CheckLocalizationIsCorrect (locale);

		[TestMethod]
		[Retry (LOCALIZATION_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetLocalizationTestInfo))]
		public void CheckLocalizationIsCorrectWithSlicer (string locale) => CheckLocalizationIsCorrect (locale);


		// Per test, so one unrecoverable test does not fail every remaining test in the slice.
		const int MaxDeviceRecoveries = 2;
		// Match the port used by AcquireAndroidTarget in TestApks.targets.
		const string HarnessEmulatorSerial = "emulator-5570";
		int deviceRecoveries;

		void EnsureDeviceReady ()
		{
			while (!IsDeviceReady (out string state))
				RecoverDevice (state);

			string debuggable = RunAdbCommand ("shell getprop ro.debuggable").Trim ();
			if (debuggable != "1") {
				Assert.Fail ("LocalizationTests need to use `su root` and this device does not support that feature. Try using an emulator.");
			}
		}

		bool IsDeviceReady (out string state)
		{
			if (!IsDeviceAttached (refreshCachedValue: true)) {
				state = "The device is not attached.";
				return false;
			}
			if (!WaitForFrameworkReady (TimeSpan.FromSeconds (30), previousSystemServerPid: null, out state)) {
				state = $"The Android framework is not ready: {state}";
				return false;
			}
			if (!IsPackageManagerResponsive (out string diagnostic)) {
				state = $"The Android package manager is not responsive: {diagnostic}";
				return false;
			}
			state = "";
			return true;
		}

		/// <summary>
		/// `su root stop`/`start` can lose the emulator or leave system_server waiting forever for
		/// SurfaceFlinger; restarting the framework again cannot recover the boot-time HALs.
		/// Reboot the guest instead, and relaunch the emulator if that does not help.
		/// </summary>
		void RecoverDevice (string reason)
		{
			deviceRecoveries++;
			Console.Out.WriteLine ($"*** Recovering device ({deviceRecoveries}/{MaxDeviceRecoveries}): {reason}");
			if (deviceRecoveries > MaxDeviceRecoveries) {
				Assert.Fail ($"Giving up after {MaxDeviceRecoveries} device recoveries. {reason}");
			}

			string state;
			if (TryGetBootId (out var bootId)) {
				var (code, output, error) = RunAdbCommandWithExitCode ("reboot", timeout: 60);
				if (code == 0) {
					if (WaitForFrameworkReady (TimeSpan.FromSeconds (180), previousSystemServerPid: null, out state, previousBootId: bootId)) {
						if (IsPackageManagerResponsive (out string diagnostic))
							return;
						Console.Out.WriteLine ($"*** The Android package manager did not recover after reboot: {diagnostic}");
					} else {
						Console.Out.WriteLine ($"*** The device did not recover after a reboot: {state}");
					}
				} else {
					Console.Out.WriteLine ($"*** adb reboot failed ({code}): {output}{error}");
				}
			} else {
				Console.Out.WriteLine ("*** Could not read the device's boot ID before rebooting.");
			}

			if (!TryGetEmulatorTarget (out string serial, out string avdName, out int emulatorPort))
				Assert.Fail ($"Cannot identify the selected emulator to relaunch. Recovery reason: {reason}");
			if (string.IsNullOrEmpty (Environment.GetEnvironmentVariable ("ADB_TARGET")) &&
				string.IsNullOrEmpty (Environment.GetEnvironmentVariable ("ANDROID_SERIAL"))) {
				bool otherDeviceListed = GetListedDevices ().Any (listedSerial => listedSerial != serial);
				Assert.IsFalse (otherDeviceListed, $"Cannot relaunch {serial} while other devices are attached without an explicit target. Recovery reason: {reason}");
			}

			// An `offline` or hung emulator still owns its AVD, so RestartDevice could not launch a new instance.
			// `emu kill` uses the emulator console, which works even when adbd is not responding.
			RunAdbCommand ("emu kill", timeout: 60);
			bool emulatorStopped = false;
			WaitFor (TimeSpan.FromSeconds (60), () => emulatorStopped = !GetListedDevices ().Contains (serial), intervalInMS: 1000);
			Assert.IsTrue (emulatorStopped, $"{serial} is still listed after emu kill. Recovery reason: {reason}");

			RestartDevice (requireNewEmulator: true, avdName: avdName, emulatorPort: emulatorPort);
			Assert.IsTrue (GetListedDevices ().Contains (serial), $"{serial} was not restarted. Recovery reason: {reason}");
			Assert.IsTrue (WaitForFrameworkReady (TimeSpan.FromSeconds (180), previousSystemServerPid: null, out state),
				$"The Android framework did not start after restarting the emulator: {state}. Recovery reason: {reason}");
		}

		static bool TryGetEmulatorTarget (out string serial, out string avdName, out int emulatorPort)
		{
			serial = "";
			avdName = "";
			emulatorPort = 0;
			string? adbTarget = Environment.GetEnvironmentVariable ("ADB_TARGET");
			string? androidSerial = Environment.GetEnvironmentVariable ("ANDROID_SERIAL");
			if (!string.IsNullOrWhiteSpace (adbTarget)) {
				var targetParts = adbTarget.Split (new [] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
				for (int i = 0; i + 1 < targetParts.Length; i++) {
					if (targetParts [i] == "-s") {
						serial = targetParts [i + 1];
						break;
					}
				}
			}
			if (serial.Length == 0 && !string.IsNullOrWhiteSpace (androidSerial))
				serial = androidSerial;
			if (serial.Length == 0) {
				var (code, output, _) = RunAdbCommandWithExitCode ("get-serialno", timeout: 15);
				if (code == 0)
					serial = output.Trim ();
			}
			if (serial.Length == 0 && !IsDeviceAttached (refreshCachedValue: true))
				serial = HarnessEmulatorSerial;
			if (!serial.StartsWith ("emulator-", StringComparison.Ordinal) ||
				!int.TryParse (serial.Substring ("emulator-".Length), out emulatorPort)) {
				return false;
			}

			var (avdCode, avdOutput, _) = RunAdbCommandWithExitCode ("emu avd name", timeout: 15);
			if (avdCode == 0) {
				avdName = avdOutput.Split ('\n').Select (line => line.Trim ()).FirstOrDefault (line => line.Length > 0 && line != "OK") ?? "";
			}
			return avdName.Length > 0 || serial == HarnessEmulatorSerial;
		}

		static bool TryGetBootId (out Guid bootId)
		{
			var (code, output, _) = RunAdbCommandWithExitCode ("shell su root cat /proc/sys/kernel/random/boot_id", timeout: 15);
			return Guid.TryParse (output, out bootId) && code == 0;
		}

		static IEnumerable<string> GetListedDevices ()
		{
			string ext = Environment.OSVersion.Platform != PlatformID.Unix ? ".exe" : "";
			string adb = Path.Combine (AndroidSdkPath, "platform-tools", "adb" + ext);
			var (code, output, error) = RunProcessWithExitCode (adb, "devices", timeoutInSeconds: 15);
			Assert.IsTrue (code == 0, $"Could not list devices ({code}): {output}{error}");
			return output.Split ('\n').Where (line => line.Contains ('\t')).Select (line => line.Split ('\t', 2) [0]);
		}

		static string GetSystemServerPid () => RunAdbCommand ("shell pidof system_server", timeout: 15).Trim ();

		static bool WaitForServicesStopped (TimeSpan timeout)
		{
			// `audioserver` is not stopped by `stop` on API 29 images.
			var services = new [] { "netd", "surfaceflinger", "zygote", "zygote_secondary" };
			var watch = Stopwatch.StartNew ();
			while (true) {
				bool allStopped = true;
				foreach (var service in services) {
					var remaining = timeout - watch.Elapsed;
					if (remaining <= TimeSpan.Zero)
						return false;
					int commandTimeout = Math.Max (1, (int) Math.Ceiling (remaining.TotalSeconds));
					var result = RunAdbCommandWithExitCode ($"shell getprop init.svc.{service}", timeout: commandTimeout);
					if (result.code != 0 || (result.stdOutput.Trim () != "" && result.stdOutput.Trim () != "stopped")) {
						allStopped = false;
						break;
					}
				}
				if (allStopped)
					return true;
				var remainingTime = timeout - watch.Elapsed;
				if (remainingTime <= TimeSpan.Zero)
					return false;
				Thread.Sleep (remainingTime < TimeSpan.FromSeconds (1) ? remainingTime : TimeSpan.FromSeconds (1));
			}
		}

		/// <summary>
		/// When <paramref name="previousSystemServerPid"/> is set, also requires a new system_server that has
		/// logged its own "Finished processing BOOT_COMPLETED", so a line from the previous boot can't match.
		/// </summary>
		static bool WaitForFrameworkReady (TimeSpan timeout, string? previousSystemServerPid, out string state, Guid? previousBootId = null)
		{
			var watch = Stopwatch.StartNew ();
			while (true) {
				if (previousBootId is Guid bootId && (!TryGetBootId (out var currentBootId) || currentBootId == bootId)) {
					state = $"No new boot confirmed (previous boot ID: {bootId})";
				} else if (IsFrameworkReady (previousSystemServerPid, out state)) {
					return true;
				}
				if (watch.Elapsed >= timeout) {
					return false;
				}
				Thread.Sleep (1000);
			}
		}

		static bool IsFrameworkReady (string? previousSystemServerPid, out string state)
		{
			string bootCompleted = RunAdbCommand ("shell getprop sys.boot_completed", timeout: 15).Trim ();
			string pid = GetSystemServerPid ();
			string activity = RunAdbCommand ("shell service check activity", timeout: 15).Trim ();
			string package = RunAdbCommand ("shell service check package", timeout: 15).Trim ();
			state = $"sys.boot_completed='{bootCompleted}', system_server pid='{pid}', '{activity}', '{package}'";
			if (bootCompleted != "1" || pid.Length == 0 || !activity.EndsWith (": found", StringComparison.Ordinal) || !package.EndsWith (": found", StringComparison.Ordinal)) {
				return false;
			}
			if (previousSystemServerPid is null) {
				return true;
			}
			if (pid == previousSystemServerPid) {
				state += ", system_server has not restarted";
				return false;
			}
			string logcat = RunAdbCommand ("logcat -d -v threadtime -s ActivityManager:I", timeout: 15);
			foreach (var line in logcat.Split ('\n')) {
				var fields = line.Split ((char[]) null, 4, StringSplitOptions.RemoveEmptyEntries);
				if (fields.Length == 4 && fields [2] == pid && line.Contains ("Finished processing BOOT_COMPLETED", StringComparison.Ordinal)) {
					return true;
				}
			}
			state += ", BOOT_COMPLETED not processed by the new system_server";
			return false;
		}

		public void CheckLocalizationIsCorrect (string locale)
		{
			EnsureDeviceReady ();

			var appStartupLogcatFile = Path.Combine (Root, builder.ProjectDirectory, $"startup-logcat-{locale.Replace ("/", "-")}.log");
			string deviceLocale = RunAdbCommand ("shell getprop persist.sys.locale")?.Trim ();
			Console.Out.WriteLine ($"test value:{locale}, prop value:{deviceLocale}");

			for (int attempt = 0; attempt < 5; attempt++) {
				Console.Out.WriteLine ($"{nameof(CheckLocalizationIsCorrect)}: Setting Locale to {locale}, attempt {attempt}...");
				ClearAdbLogcat ();
				var rebootLogcatFile = Path.Combine (Root, builder.ProjectDirectory, $"reboot{attempt}-logcat-{locale.Replace ("/", "-")}.log");
				string systemServerPid = GetSystemServerPid ();

				// https://developer.android.com/guide/topics/resources/localization#changing-the-emulator-locale-from-the-adb-shell
				RunAdbCommand ($"shell su root setprop persist.sys.locale {locale}");
				bool servicesStopped = false;
				try {
					var stopResult = RunAdbCommandWithExitCode ("shell su root stop");
					if (stopResult.code == 0)
						servicesStopped = WaitForServicesStopped (TimeSpan.FromSeconds (30));
					// `stop` does not reset sys.boot_completed, so clear it to wait for the new boot.
					RunAdbCommand ("shell su root setprop sys.boot_completed 0");
				} finally {
					RunAdbCommand ("shell su root start");
				}

				bool frameworkReady = false;
				string frameworkState = "Android services did not stop before restarting";
				if (servicesStopped) {
					frameworkReady = WaitForFrameworkReady (TimeSpan.FromSeconds (90), systemServerPid, out frameworkState);
				}
				File.WriteAllText (rebootLogcatFile, RunAdbCommand ("logcat -d -v threadtime"));
				if (!frameworkReady) {
					// persist.sys.locale survives the reboot, so the recovered device uses the new locale.
					RecoverDevice ($"The Android framework did not restart after changing the locale to {locale}: {frameworkState}");
				}
				deviceLocale = RunAdbCommand ("shell getprop persist.sys.locale")?.Trim ();
				if (deviceLocale == locale) {
					break;
				}
			}

			Assert.AreEqual (locale, deviceLocale, $"The command to set the device locale to {locale} failed. Current device locale is {deviceLocale}");

			// Install the app built during fixture setup on the first test, so a stale APK from an earlier run
			// is never tested, and reinstall it later if it went missing (for example after a recovery).
			var packageOutput = RunAdbCommand ($"shell pm list packages {proj.PackageName}").Trim ();
			var expectedPackageOutput = $"package:{proj.PackageName}";
			if (!installedRuntimes.Contains (runtime) || packageOutput != expectedPackageOutput) {
				builder.BuildLogFile = $"setup-install-{localeFileSuffix}.log";
				Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
				installedRuntimes.Add (runtime);
			}

			RunAdbCommand ($"shell am force-stop --user all {proj.PackageName}");
			RunAdbCommand ($"shell am kill --user all {proj.PackageName}");
			ClearAdbLogcat ();
			StartActivityAndAssert (proj);

			string logcatSearchString = "Strings.SomeString=";
			string expectedLogcatOutput = $"{logcatSearchString}{locale}";
			string logLine = string.Empty;

			Assert.IsTrue (MonitorAdbLogcat ((line) => {
				if (line.Contains (logcatSearchString)) {
					logLine = line;
					return true;
				}
				return false;
			}, appStartupLogcatFile, 45), $"App output did not contain '{logcatSearchString}'");
			Assert.IsTrue (logLine.Contains (expectedLogcatOutput), $"Line '{logLine}' did not contain '{expectedLogcatOutput}'");

			string humanizerLogCatFile = Path.Combine (Root, builder.ProjectDirectory, $"humanizer-logcat-{locale.Replace ("/", "-")}.log");
			var culture = new CultureInfo (locale);
			expectedLogcatOutput = DateTime.UtcNow.AddHours(-30).Humanize(culture: culture);
			logcatSearchString = "Humanizer=";
			Assert.IsTrue (MonitorAdbLogcat ((line) => {
				if (line.Contains (logcatSearchString)) {
					logLine = line;
					return true;
				}
				return false;
			}, humanizerLogCatFile, timeout:45), $"App output did not contain '{logcatSearchString}'");
			Assert.IsTrue (logLine.Contains (expectedLogcatOutput), $"Line '{logLine}' did not contain '{expectedLogcatOutput}'");
		}
	}
}
