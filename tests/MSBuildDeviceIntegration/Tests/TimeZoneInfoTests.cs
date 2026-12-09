using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[NoClassCleanup]
	public class TimeZoneInfoCoreCLRTests : TimeZoneInfoTests
	{
		public TimeZoneInfoCoreCLRTests () : base (AndroidRuntime.CoreCLR) { }
	}

	[TestClass]
	[NoClassCleanup]
	public class TimeZoneInfoNativeAOTTests : TimeZoneInfoTests
	{
		public TimeZoneInfoNativeAOTTests () : base (AndroidRuntime.NativeAOT) { }
	}

	[TestCategory ("TimeZoneInfo")]
	[DoNotParallelize]
	public abstract class TimeZoneInfoTests : DeviceTest
	{
		static readonly Dictionary<AndroidRuntime, (ProjectBuilder builder, XamarinAndroidApplicationProject proj)> installedApps = new ();
		// Like NUnit's [OneTimeSetUp], a failed setup fails the remaining rows without retrying the install.
		static readonly Dictionary<AndroidRuntime, ExceptionDispatchInfo> setupFailures = new ();

		ProjectBuilder builder;
		XamarinAndroidApplicationProject proj;
		string tzFileSuffix;
		readonly AndroidRuntime runtime;
		readonly bool isRelease;

		protected TimeZoneInfoTests (AndroidRuntime runtime)
		{
			this.runtime = runtime;
			isRelease = runtime == AndroidRuntime.NativeAOT;
		}

		void BeforeAllTests ()
		{
			AssertHasDevices ();

			string debuggable = RunAdbCommand ("shell getprop ro.debuggable");
			if (debuggable != "1") {
				Assert.Fail ("TimeZoneInfoTests need to use `su root` and this device does not support that feature. Try using an emulator.");
			}
			// Disable auto timezone
			RunAdbCommand ("shell settings put global auto_time_zone 0");

			proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime, "TimeZoneInfoTests")) {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetDefaultTargetDevice ();
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", @"button.Text = $""TimeZoneInfo={TimeZoneInfo.Local.Id}"";
			Console.WriteLine ($""TimeZoneInfoNative={Java.Util.TimeZone.Default.ID}"");
			Console.WriteLine ($""TimeZoneInfoTests.TimeZoneInfo={TimeZoneInfo.Local.Id}; StartupId={Intent?.GetStringExtra (""startupId"")}"");
");

			builder = CreateApkBuilder (Path.Combine ("temp", $"TimeZoneInfoTests{runtime}"));
			builder.BuildLogFile = "onetimesetup-install.log";
			Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
		}

		[TestInitialize]
		public override void SetupTest ()
		{
			if (setupFailures.TryGetValue (runtime, out var failure))
				failure.Throw ();
			if (installedApps.TryGetValue (runtime, out var app)) {
				(builder, proj) = app;
			} else {
				try {
					BeforeAllTests ();
				} catch (Exception ex) {
					setupFailures [runtime] = ExceptionDispatchInfo.Capture (ex);
					throw;
				}
				installedApps [runtime] = (builder, proj);
			}

			var tzParam = TestContext.TestData? [0] as string;
			if (!string.IsNullOrEmpty (tzParam)) {
				tzFileSuffix = tzParam.Replace ("/", "-");
			}
		}

		/// <summary>
		/// Calling BaseTest.CleanupTest() will cause our shared test directory to be deleted after any test passes
		/// This can be problematic for cases that run dozens or hundreds of tests with the same root (CheckTimeZoneInfoIsCorrect, CheckLocalizationIsCorrect)
		/// </summary>
		[TestCleanup]
		public override void CleanupTest ()
		{
			// MSTest also runs cleanup after a failed [TestInitialize], before the app was built.
			if (builder is null)
				return;
			string output = Path.Combine (Root, builder.ProjectDirectory);
			if (TestContext.CurrentTestOutcome == UnitTestOutcome.Failed && Directory.Exists (output)) {
				foreach (var setupFile in Directory.GetFiles (output, $"*onetimesetup*log", SearchOption.AllDirectories)) {
					TestContext.AddResultFile (setupFile);
				}
				foreach (var testFile in Directory.GetFiles (output, $"*{tzFileSuffix}*log", SearchOption.AllDirectories)) {
					TestContext.AddResultFile (testFile);
				}
			}
		}



		const int TIMEZONE_NODE_COUNT = 15;
		const int TIMEZONE_RETRY_COUNT = 3;

		static List<string> GetTimeZoneTestInfo ()
		{
			var tests = new List<string> ();
			var ignore = new string [] {
				"Asia/Qostanay",
				"US/Pacific-New"
			};

			foreach (var tz in NodaTime.DateTimeZoneProviders.Tzdb.Ids) {
				if (ignore.Contains (tz)) {
					Console.WriteLine ($"Ignoring {tz} TimeZone Test");
					continue;
				}
				tests.Add (tz);
			}
			return tests;
		}

		static object [] GetTimeZoneTestCases (int node)
		{
			var tests = GetTimeZoneTestInfo ();
			return tests.Where (p => tests.IndexOf (p) % TIMEZONE_NODE_COUNT == node).ToArray ();
		}

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 0 })]
		public void CheckTimeZoneInfoIsCorrectNode1 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 1 })]
		public void CheckTimeZoneInfoIsCorrectNode2 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 2 })]
		public void CheckTimeZoneInfoIsCorrectNode3 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 3 })]
		public void CheckTimeZoneInfoIsCorrectNode4 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 4 })]
		public void CheckTimeZoneInfoIsCorrectNode5 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 5 })]
		public void CheckTimeZoneInfoIsCorrectNode6 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 6 })]
		public void CheckTimeZoneInfoIsCorrectNode7 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 7 })]
		public void CheckTimeZoneInfoIsCorrectNode8 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 8 })]
		public void CheckTimeZoneInfoIsCorrectNode9 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 9 })]
		public void CheckTimeZoneInfoIsCorrectNode10 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 10 })]
		public void CheckTimeZoneInfoIsCorrectNode11 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 11 })]
		public void CheckTimeZoneInfoIsCorrectNode12 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 12 })]
		public void CheckTimeZoneInfoIsCorrectNode13 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 13 })]
		public void CheckTimeZoneInfoIsCorrectNode14 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestCases), new object [] { 14 })]
		public void CheckTimeZoneInfoIsCorrectNode15 (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);

		[TestMethod]
		[Retry (TIMEZONE_RETRY_COUNT - 1)]
		[DynamicData (nameof (GetTimeZoneTestInfo))]
		public void CheckTimeZoneInfoIsCorrectWithSlicer (string timeZone) => CheckTimeZoneInfoIsCorrect (timeZone);


		public void CheckTimeZoneInfoIsCorrect (string timeZone)
		{
			AssertHasDevices ();

			// Attempt to reinstall the app that was installed during fixture setup if it is missing
			var packageOutput = RunAdbCommand ($"shell pm list packages {proj.PackageName}").Trim ();
			var expectedPackageOutput = $"package:{proj.PackageName}";
			if (packageOutput != expectedPackageOutput) {
				builder.BuildLogFile = $"setup-install-{tzFileSuffix}.log";
				Assert.IsTrue (builder.Install (proj), "Install should have succeeded.");
			}

			RunAdbCommand ($"shell am force-stop --user all {proj.PackageName}");
			RunAdbCommand ($"shell am kill --user all {proj.PackageName}");

			var appStartupLogcatFile = Path.Combine (Root, builder.ProjectDirectory, $"startup-logcat-{timeZone.Replace ("/", "-")}.log");
			RunAdbCommand ($"shell su root setprop persist.sys.timezone \"America/New_York\"");
			string deviceTz = RunAdbCommand ("shell getprop persist.sys.timezone")?.Trim ();
			Console.Out.WriteLine ($"test value:{timeZone}, prop value:{deviceTz}");

			for (int attempt = 0; attempt < 5; attempt++) {
				Console.Out.WriteLine ($"{nameof (CheckTimeZoneInfoIsCorrect)}: Setting TimeZone to {timeZone}, attempt {attempt}...");
				ClearAdbLogcat ();
				RunAdbCommand ($"shell su root setprop persist.sys.timezone \"{timeZone}\"");
				deviceTz = RunAdbCommand ("shell getprop persist.sys.timezone")?.Trim ();
				if (deviceTz == timeZone) {
					break;
				}
			}

			Assert.AreEqual (timeZone, deviceTz, $"The command to set the device timezone to {timeZone} failed. Current device timezone is {deviceTz}");
			ClearAdbLogcat ();
			string startupId = Guid.NewGuid ().ToString ("N");
			var (exitCode, output, error) = RunAdbCommandWithExitCode ($"shell am start -S -n \"{proj.PackageName}/{proj.JavaPackageName}.MainActivity\" --es startupId {startupId}");
			Assert.IsTrue (exitCode == 0 && output.Contains ("Starting: Intent { cmp="), $"Attempt to start activity failed with: {output}{error}");

			const string logcatSearchString = "TimeZoneInfoTests.TimeZoneInfo=";
			string startupMarker = $"; StartupId={startupId}";
			string expectedLogcatOutput = $"{logcatSearchString}{timeZone}{startupMarker}";
			string logLine = string.Empty;

			Assert.IsTrue (MonitorAdbLogcat ((line) => {
				// The buffered log can still contain startup output from a previous launch.
				if (line.Contains (logcatSearchString, StringComparison.Ordinal) && line.EndsWith (startupMarker, StringComparison.Ordinal)) {
					logLine = line;
					return true;
				}
				return false;
			}, appStartupLogcatFile, 45), $"App output did not contain '{logcatSearchString}'");

			Assert.IsTrue (logLine.Contains (expectedLogcatOutput), $"Line '{logLine}' did not contain '{expectedLogcatOutput}'");
		}
	}
}
