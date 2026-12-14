using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Microsoft.Build.Framework;
using Microsoft.Android.Build.Tasks;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class AndroidDependenciesTests : BaseTest
	{
		[TestMethod]
		[CombinatorialData]
		[DoNotParallelize] // Do not run environment modifying tests in parallel.
		public void InstallAndroidDependenciesTest ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var oldSdkPath = Environment.GetEnvironmentVariable ("TEST_ANDROID_SDK_PATH");
			var oldJdkPath = Environment.GetEnvironmentVariable ("TEST_ANDROID_JDK_PATH");

			try {
				string sdkPath = Path.Combine (Root, "temp", TestName, "android-sdk");
				string jdkPath = Path.Combine (Root, "temp", TestName, "android-jdk");
				Environment.SetEnvironmentVariable ("TEST_ANDROID_SDK_PATH", sdkPath);
				Environment.SetEnvironmentVariable ("TEST_ANDROID_JDK_PATH", jdkPath);

				var proj = new XamarinAndroidApplicationProject {
					IsRelease = isRelease,
				};
				proj.SetRuntime (runtime);
				var buildArgs = new List<string> {
					"AcceptAndroidSDKLicenses=true",
					// Saving the project can delete these directories, so never let the build fall back to a shared SDK/JDK.
					$"AndroidSdkDirectory=\"{sdkPath}\"",
					$"JavaSdkDirectory=\"{jdkPath}\"",

					// This integration test downloads the SDK, JDK and (for NativeAOT) NDK from scratch.
					"AndroidDependencyInstallationTimeout=30",
				};

				using (var b = CreateApkBuilder ()) {
					b.Verbosity = LoggerVerbosity.Detailed;
					b.CleanupAfterSuccessfulBuild = false;
					b.ThrowOnBuildFailure = false;
					string defaultTarget = b.Target;
					b.Target = "InstallAndroidDependencies";
					b.BuildLogFile = "install-deps.log";

					if (runtime == AndroidRuntime.NativeAOT) {
						Directory.CreateDirectory (sdkPath);
						Directory.CreateDirectory (jdkPath);
						var timeoutArgs = buildArgs
							.Where (arg => !arg.StartsWith ("AndroidDependencyInstallationTimeout=", StringComparison.Ordinal))
							.Concat (["AndroidDependencyInstallationTimeout=0"])
							.ToArray ();
						Assert.IsFalse (b.Build (proj, parameters: timeoutArgs), "A timed-out dependency installation must not report success.");
						Assert.IsTrue (b.LastBuildOutput.ContainsText ("timed out or was cancelled"),
							"Timeout must be diagnosed before callers try to use missing installed files.");
					}

					// InstallAndroidDependencies downloads the Android SDK and JDK over the network, which
					// can fail intermittently in CI. Retry a few times before giving up, starting from a
					// clean SDK/JDK directory each attempt so a partial download does not affect the next.
					// See https://github.com/dotnet/android/issues/11973 and https://github.com/dotnet/android/issues/13644
					const int maxInstallAttempts = 3;
					bool installSucceeded = false;
					var networkFailures = new List<string> ();
					for (int attempt = 1; attempt <= maxInstallAttempts; attempt++) {
						foreach (var path in new [] { sdkPath, jdkPath }) {
							if (Directory.Exists (path))
								Directory.Delete (path, recursive: true);
							Directory.CreateDirectory (path);
						}

						b.BuildLogFile = $"install-deps-{attempt}.log";
						if (b.Build (proj, parameters: buildArgs.ToArray ())) {
							installSucceeded = true;
							break;
						}

						Console.WriteLine ($"InstallAndroidDependencies attempt {attempt} of {maxInstallAttempts} failed. Please check the task output in '{b.BuildLogFile}'.");
						var networkFailure = FindTransientNetworkFailure (b.LastBuildOutput);
						if (networkFailure != null)
							networkFailures.Add ($"{b.BuildLogFile}: {networkFailure}");
						if (attempt < maxInstallAttempts)
							Thread.Sleep (TimeSpan.FromSeconds (10));
					}
					if (!installSucceeded && networkFailures.Count == maxInstallAttempts) {
						Assert.Inconclusive ($"InstallAndroidDependencies could not download its dependencies in {maxInstallAttempts} attempts because of transient network failures:\n{string.Join ("\n", networkFailures)}");
					}
					Assert.IsTrue (installSucceeded, $"InstallAndroidDependencies should have succeeded within {maxInstallAttempts} attempts. Please check the task output in 'install-deps-*.log'.");
					string installLog = b.BuildLogFile;

					string commandLineToolsVersion = GetExpectedCommandLineToolsVersion ();
					Assert.IsTrue (File.Exists (Path.Combine (sdkPath, "cmdline-tools", commandLineToolsVersion, "source.properties")));

					// When a package is not installed, a warning is present in the build output:
					//    The Android CLI did not install Android SDK package `platform-tools` into `...`.
					var depFailedMessage = "The Android CLI did not install Android SDK package";
					if (b.LastBuildOutput.ContainsText (depFailedMessage)) {
						var sb = new StringBuilder ();
						foreach (var line in b.LastBuildOutput) {
							if (line.Contains (depFailedMessage)) {
								sb.AppendLine (line);
							}
						}
						Assert.Fail ($"A required dependency was not installed, warnings are listed below. Please check the task output in '{installLog}'.\n{sb.ToString ()}");
					}

					b.Target = defaultTarget;
					b.BuildLogFile = "build.log";
					Assert.IsTrue (b.Build (proj, true, parameters: buildArgs.ToArray ()), "build should have succeeded.");
					Assert.IsTrue ( b.LastBuildOutput.ContainsText ($"Output Property: _AndroidSdkDirectory={sdkPath}"),
						$"_AndroidSdkDirectory was not set to new SDK path `{sdkPath}`. Please check the task output in '{installLog}'");
					Assert.IsTrue (b.LastBuildOutput.ContainsText ($"Output Property: _JavaSdkDirectory={jdkPath}"),
						$"_JavaSdkDirectory was not set to new JDK path `{jdkPath}`. Please check the task output in '{installLog}'");
					Assert.IsTrue (b.LastBuildOutput.ContainsText ($"JavaPlatformJarPath={sdkPath}"),
						$"JavaPlatformJarPath did not contain new SDK path `{sdkPath}`. Please check the task output in '{installLog}'");
				}
			} finally {
				Environment.SetEnvironmentVariable ("TEST_ANDROID_SDK_PATH", oldSdkPath);
				Environment.SetEnvironmentVariable ("TEST_ANDROID_JDK_PATH", oldJdkPath);
			}
		}

		// Match only the HTTP transport failures that InstallAndroidDependencies reports as errors, e.g.
		//   error XAIAD7000: System.Net.Http.HttpRequestException: nodename nor servname provided, or not known (aka.ms:443)
		//   error XAIAD7024: System.Net.Http.HttpIOException: The response ended prematurely, ...
		// HTTP status code failures (for example 404) indicate a broken URL rather than a transient outage.
		static string? FindTransientNetworkFailure (IEnumerable<string> output)
		{
			foreach (var line in output) {
				var match = Regex.Match (line, @"error XAIAD\d+: System\.Net\.Http\.(HttpRequestException|HttpIOException): (?<message>[^\[]*)");
				if (!match.Success)
					continue;
				string message = match.Groups ["message"].Value.Trim ();
				if (message.StartsWith ("Response status code does not indicate success", StringComparison.Ordinal))
					return null;
				return match.Value.Trim ();
			}
			return null;
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR, false, false, false)]
		[DataRow (AndroidRuntime.CoreCLR, false, true, true)]
		[DataRow (AndroidRuntime.NativeAOT, true, false, true)]
		[DataRow (AndroidRuntime.NativeAOT, false, false, false)]
		[DataRow (AndroidRuntime.NativeAOT, false, true, true)]
		public void NdkDependencyUsesEffectiveRuntime (AndroidRuntime runtime, bool isRelease, bool stripNativeLibraries, bool ndkRequired)
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (runtime);
			// PublishAot remains true in Debug, but the effective runtime is CoreCLR.
			proj.IsRelease = isRelease;
			proj.SetProperty ("AndroidStripNativeLibraries", stripNativeLibraries.ToString ());
			proj.SetProperty ("_SkipNdkResolution", "true");
			using (var builder = CreateApkBuilder ()) {
				builder.Verbosity = LoggerVerbosity.Detailed;
				builder.Target = "GetAndroidDependencies";
				Assert.IsTrue (builder.Build (proj), "Dependency discovery should succeed without an installed NDK.");
				IEnumerable<string> taskOutput = builder.LastBuildOutput
					.Select (x => x.Trim ())
					.SkipWhile (x => !x.StartsWith ("Task \"CalculateProjectDependencies\"", StringComparison.Ordinal))
					.SkipWhile (x => !x.StartsWith ("Output Item(s):", StringComparison.Ordinal))
					.TakeWhile (x => !x.StartsWith ("Done executing task \"CalculateProjectDependencies\"", StringComparison.Ordinal))
					.ToArray ();
				Assert.IsNotEmpty (taskOutput, "CalculateProjectDependencies should log its output items.");
				if (ndkRequired) {
					StringAssertEx.Contains ("ndk-bundle", taskOutput, "NativeAOT and optional native library stripping require the NDK.");
				} else {
					StringAssertEx.DoesNotContain ("ndk-bundle", taskOutput, "Ordinary CoreCLR builds should not require the NDK.");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void GetDependencyWhenBuildToolsAreMissingTest ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var apis = new ApiInfo [] {
			};
			var path = Path.Combine ("temp", TestName);
			var androidSdkPath = CreateFauxAndroidSdkDirectory (Path.Combine (path, "android-sdk"),
					null, apis);
			var referencesPath = CreateFauxReferencesDirectory (Path.Combine (path, "xbuild-frameworks"), apis);
			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				TargetSdkVersion = "26",
			};
			proj.SetRuntime (runtime);
			var parameters = new string [] {
				$"TargetFrameworkRootPath={referencesPath}",
				$"AndroidSdkDirectory={androidSdkPath}",
			};
			string buildToolsVersion = GetExpectedBuildToolsVersion ();
			using (var builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName), cleanupAfterSuccessfulBuild: false, cleanupOnDispose: false)) {
				builder.Verbosity = LoggerVerbosity.Detailed;
				builder.ThrowOnBuildFailure = false;
				builder.Target = "GetAndroidDependencies";
				Assert.IsTrue (builder.Build (proj, parameters: parameters),
					string.Format ("First Build should have succeeded"));
				var apiLevel = XABuildConfig.AndroidDefaultTargetDotnetApiLevel;
				StringAssertEx.Contains (
						anyOf: new [] { $"platforms/android-{apiLevel}", $"platforms/android-{apiLevel.Major}" },
						collection: builder.LastBuildOutput,
						message: $"platforms/android-{apiLevel} should be a dependency.");
				StringAssertEx.Contains ($"build-tools/{buildToolsVersion}", builder.LastBuildOutput, $"build-tools/{buildToolsVersion} should be a dependency.");
				StringAssertEx.Contains ("platform-tools", builder.LastBuildOutput, "platform-tools should be a dependency.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void GetDependencyWhenSDKIsMissingTest (bool createSdkDirectory, bool installJavaDeps, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var apis = new ApiInfo [] {
			};
			var path = Path.Combine ("temp", TestName);
			var androidSdkPath = Path.Combine (path, "android-sdk");
			if (createSdkDirectory)
				Directory.CreateDirectory (androidSdkPath);
			else if (Directory.Exists (androidSdkPath))
				Directory.Delete (androidSdkPath, recursive: true);
			var referencesPath = CreateFauxReferencesDirectory (Path.Combine (path, "xbuild-frameworks"), apis);
			var proj = new XamarinAndroidApplicationProject () {
				IsRelease = isRelease,
				TargetSdkVersion = "26",
			};
			var requestedJdkVersion = "17.0.8.1";
			var parameters = new string [] {
				$"TargetFrameworkRootPath={referencesPath}",
				$"AndroidSdkDirectory={androidSdkPath}",
				$"JavaSdkVersion={requestedJdkVersion}",
				$"AndroidInstallJavaDependencies={installJavaDeps}",
			};

			string buildToolsVersion = GetExpectedBuildToolsVersion ();
			using (var builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName), cleanupAfterSuccessfulBuild: false, cleanupOnDispose: false)) {
				builder.Verbosity = LoggerVerbosity.Detailed;
				builder.ThrowOnBuildFailure = false;
				builder.Target = "GetAndroidDependencies";
				Assert.IsTrue (builder.Build (proj, parameters: parameters),
					string.Format ("First Build should have succeeded"));
				var apiLevel = XABuildConfig.AndroidDefaultTargetDotnetApiLevel;
				StringAssertEx.Contains (
						anyOf: new [] { $"platforms/android-{apiLevel}", $"platforms/android-{apiLevel.Major}" },
						collection: builder.LastBuildOutput,
						message: $"platforms/android-{apiLevel} should be a dependency.");
				StringAssertEx.Contains ($"build-tools/{buildToolsVersion}", builder.LastBuildOutput, $"build-tools/{buildToolsVersion} should be a dependency.");
				StringAssertEx.Contains ("platform-tools", builder.LastBuildOutput, "platform-tools should be a dependency.");
				if (installJavaDeps)
					StringAssertEx.ContainsRegex ($@"JavaDependency=\s*jdk\s*Version={requestedJdkVersion}", builder.LastBuildOutput, $"jdk {requestedJdkVersion} should be a dependency.");
				else
					StringAssertEx.DoesNotContainRegex ($@"JavaDependency=\s*jdk\s*Version={requestedJdkVersion}", builder.LastBuildOutput, $"jdk {requestedJdkVersion} should not be a dependency.");
			}
		}

		static readonly XNamespace MSBuildXmlns = "http://schemas.microsoft.com/developer/msbuild/2003";

		static string GetExpectedCommandLineToolsVersion ()
		{
			string propsPath = Path.Combine (XABuildPaths.TopDirectory, "src", "Xamarin.Installer.Build.Tasks", "Xamarin.Installer.Common.props");
			var doc = XDocument.Load (propsPath);
			string version = doc.Descendants (MSBuildXmlns + "AndroidCommandLineToolsVersion").FirstOrDefault ()?.Value?.Trim () ?? "";
			Assert.IsFalse (string.IsNullOrEmpty (version), $"AndroidCommandLineToolsVersion was not found in '{propsPath}'.");
			return version;
		}

		static string GetExpectedBuildToolsVersion ()
		{
			return XABuildConfig.AndroidSdkBuildToolsVersion;
		}
	}
}
