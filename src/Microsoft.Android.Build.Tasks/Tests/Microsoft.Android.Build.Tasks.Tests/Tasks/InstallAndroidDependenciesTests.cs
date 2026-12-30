using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Task = System.Threading.Tasks.Task;
using TaskItem = Microsoft.Build.Utilities.TaskItem;
using Xamarin.Installer.Build.Tasks;

namespace Xamarin.Android.Build.Tests;

[TestClass]
public class InstallAndroidDependenciesTests : BaseTest
{
	[TestMethod]
	[DataRow ("explicit")]
	[DataRow ("home")]
	[DataRow ("root")]
	[DataRow ("default")]
	public void InstallAndroidDependenciesResolvesSdkPath (string source)
	{
		var root = Directory.CreateTempSubdirectory ("android-sdk-path-").FullName;
		try {
			var cli = CreateCatalogCli (root, "");
			var project = Path.Combine (root, "install.proj");
			var explicitPath = Path.Combine (root, "explicit");
			var androidHome = Path.Combine (root, "android-home");
			var sdkRoot = Path.Combine (root, "sdk-root");
			var defaultPath = OperatingSystem.IsMacOS () ? Path.Combine (root, "Library", "Android", "sdk") : Path.Combine (root, "Android", "Sdk");
			var expected = source switch {
				"explicit" => explicitPath,
				"home" => androidHome,
				"root" => sdkRoot,
				_ => defaultPath,
			};
			new XDocument (
				new XElement ("Project",
					new XElement ("UsingTask",
						new XAttribute ("TaskName", "Xamarin.Installer.Build.Tasks.InstallAndroidDependencies"),
						new XAttribute ("AssemblyFile", typeof (InstallAndroidDependencies).Assembly.Location)),
					new XElement ("PropertyGroup",
						new XElement ("AndroidSdkDirectory", source == "explicit" ? explicitPath : "")),
					new XElement ("ItemGroup",
						new XElement ("AndroidDependency", new XAttribute ("Include", "platforms/android-37.0")),
						new XElement ("JavaDependency", new XAttribute ("Include", "jdk"))),
					new XElement ("Target", new XAttribute ("Name", "InstallAndroidDependencies"),
						new XElement ("InstallAndroidDependencies",
							new XAttribute ("Dependencies", "@(AndroidDependency)"),
							new XAttribute ("JavaDependencies", "@(JavaDependency)"),
							new XAttribute ("AndroidSdkPath", "$(AndroidSdkDirectory)"),
							new XAttribute ("InstallJavaDependencies", "false"),
							new XAttribute ("AcceptAndroidSDKLicenses", "true"),
							new XAttribute ("AndroidCliPath", cli)))))
				.Save (project);

			var start = new ProcessStartInfo (Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet") {
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
			};
			foreach (var argument in new [] { "msbuild", project, "-t:InstallAndroidDependencies", "-v:minimal", "-m", "-mt", "-nr:false", "-warnaserror:MSB4286,MSB4287,MSB4288" })
				start.ArgumentList.Add (argument);
			start.Environment ["HOME"] = root;
			start.Environment ["LOCALAPPDATA"] = root;
			start.Environment ["ANDROID_HOME"] = source is "explicit" or "home" ? androidHome : "";
			start.Environment ["ANDROID_SDK_ROOT"] = source is "explicit" or "home" or "root" ? sdkRoot : "";
			var result = NativeToolTestHelper.Capture (start, TimeSpan.FromMinutes (2));
			Assert.AreEqual (0, result.ExitCode, result.StandardOutput + result.StandardError);
			Assert.Contains ($"--sdk={expected}", File.ReadAllText (Path.Combine (root, "args.txt")));
		} finally {
			Directory.Delete (root, recursive: true);
		}
	}

	[TestMethod]
	public void InstallAndroidDependenciesPassesPackagesToAndroidCli ()
	{
		var root = Path.Combine (Root, "temp", TestName);
		Directory.CreateDirectory (root);
		var cli = CreateCatalogCli (root, """
			Available packages:
			  platform-tools  38.0.0  Android SDK Platform-Tools
			  platform-tools  37.0.10  Android SDK Platform-Tools
			  platform-tools  37.0.3  Android SDK Platform-Tools
			""");
		var task = CreateTask (root, cli);
		task.Dependencies = [
			new TaskItem ("build-tools/37.0.0", new Dictionary<string, string> { { "Version", "37.0.0" } }),
			new TaskItem ("platform-tools", new Dictionary<string, string> { { "Version", "37.0.3" } }),
			new TaskItem ("ndk-bundle", new Dictionary<string, string> { { "Version", "27.2.12479018" } }),
			new TaskItem ("platforms/android-37.0"),
			new TaskItem ("cmdline-tools/latest", new Dictionary<string, string> { { "Version", "latest" } }),
		];
		var errors = ((MockBuildEngine) task.BuildEngine).Errors;
		Assert.IsTrue (task.Execute (), string.Join (Environment.NewLine, errors.Select (e => e.Message)));

		var args = File.ReadAllText (Path.Combine (root, "args.txt")).Trim ();
		Assert.Contains ($"--no-metrics --sdk={Path.Combine (root, "sdk")} sdk install", args);
		Assert.EndsWith ("build-tools/37.0.0 platform-tools@37.0.10 ndk/27.2.12479018 platforms/android-37.0 cmdline-tools/latest", args);
		Assert.EndsWith ("sdk list --all --all-versions platform-tools",
			File.ReadAllText (Path.Combine (root, "list-args.txt")).Trim ());
	}

	[TestMethod]
	[DataRow ("37.0", "37.0.3", "37.0.3", null, null, DisplayName = "PlatformToolsLatestAlreadyInstalled")]
	[DataRow ("37.0", "37.0.1", "37.0.3", "platform-tools@37.0.3", null, DisplayName = "PlatformToolsRollsForwardWithinMajor")]
	[DataRow ("37.0", "38.0.0", "37.0.3", null, null, DisplayName = "PlatformToolsNewerMajorInstalled")]
	[DataRow ("37.0", "37.0.3-rc1", "37.0.3", "platform-tools@37.0.3", null, DisplayName = "PlatformToolsPreviewInstalled")]
	[DataRow ("37.0", null, null, null, "XA5310", DisplayName = "PlatformToolsNoCompatibleVersion")]
	[DataRow ("37.0", "37.0.3", null, null, "XA5310", DisplayName = "PlatformToolsInstalledButNotInCatalog")]
	[DataRow ("37.5", null, "37.0.3", null, "XA5310", DisplayName = "PlatformToolsNoSufficientVersion")]
	[DataRow ("38.0.0", null, "38.0.2", "platform-tools@38.0.2", null, DisplayName = "PlatformToolsRequestedMajor")]
	[DataRow ("", null, "37.0.3", "platform-tools", null, DisplayName = "PlatformToolsUnversionedNotInstalled")]
	[DataRow ("", "36.0.0", "37.0.3", null, null, DisplayName = "PlatformToolsUnversionedInstalled")]
	[DataRow ("latest", null, "37.0.3", null, "XA5311", DisplayName = "PlatformToolsMalformedVersion")]
	[DataRow ("37.0.3oops", null, "37.0.3", null, "XA5311", DisplayName = "PlatformToolsMalformedVersionSuffix")]
	[DataRow ("37.0.3...", null, "37.0.3", null, "XA5311", DisplayName = "PlatformToolsMalformedVersionTrailingDots")]
	public void PlatformToolsRollForward (string requested, string? installed, string? available, string? expectedInstall, string? expectedError)
	{
		var root = Path.Combine (Root, "temp", TestName);
		Directory.CreateDirectory (root);
		if (installed != null) {
			var directory = Path.Combine (root, "sdk", "platform-tools");
			Directory.CreateDirectory (directory);
			File.WriteAllText (Path.Combine (directory, "source.properties"), $"Pkg.Revision={installed}\n");
		}
		// The installed section is ignored: only versions available in the catalog can be selected.
		var catalog = $"""
			Installed packages:
			  platform-tools  {installed ?? "unknown"}  Android SDK Platform-Tools
			Available packages:
			  platform-tools  38.0.0  Android SDK Platform-Tools
			  platform-tools  {available ?? "37.1.0-rc1"}  Android SDK Platform-Tools
			""";
		var task = CreateTask (root, CreateCatalogCli (root, catalog));
		task.Dependencies = [new TaskItem ("platform-tools", new Dictionary<string, string> { { "Version", requested } })];
		var errors = ((MockBuildEngine) task.BuildEngine).Errors;
		Assert.AreEqual (expectedError == null, task.Execute (), string.Join (Environment.NewLine, errors.Select (e => e.Message)));
		if (expectedError != null) {
			var error = errors.Single ();
			Assert.AreEqual (expectedError, error.Code);
			if (expectedError == "XA5310")
				Assert.Contains ($"version {requested} or later in the supported {requested.Split ('.') [0]}.x", error.Message);
			else
				Assert.Contains ($"'{requested}'", error.Message);
		}
		var argsPath = Path.Combine (root, "args.txt");
		Assert.AreEqual (expectedInstall != null, File.Exists (argsPath));
		if (expectedInstall != null)
			Assert.EndsWith ($"sdk install {expectedInstall}", File.ReadAllText (argsPath).Trim ());
		// Unversioned or invalid requests never query the catalog.
		Assert.AreEqual (requested.Length > 0 && expectedError != "XA5311", File.Exists (Path.Combine (root, "list-args.txt")));
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void PlatformToolsCatalogSelectsLatestStableVersion (bool pipes)
	{
		var catalog = """
			Installed packages:
			  platform-tools | 37.9.0 | Android SDK Platform-Tools
			Available packages:
			  platform-tools | 38.0.0 | Android SDK Platform-Tools
			  platform-tools | 37.0.3 | Android SDK Platform-Tools
			  platform-tools | 37.2.0 | Android SDK Platform-Tools
			  platform-tools | 37.0.10 | Android SDK Platform-Tools
			  platform-tools | 37.3.0-rc1 | Android SDK Platform-Tools
			  platform-tools | invalid | Android SDK Platform-Tools
			  build-tools/37.4.0 | 37.4.0 | Android SDK Build-Tools
			""";
		if (!pipes)
			catalog = catalog.Replace (" | ", "  ");
		Assert.AreEqual ("37.2.0", InstallAndroidDependencies.SelectPlatformToolsVersion (catalog, new Version (37, 0)));
		Assert.AreEqual ("37.2.0", InstallAndroidDependencies.SelectPlatformToolsVersion (catalog, new Version (37, 2, 0)));
		Assert.IsNull (InstallAndroidDependencies.SelectPlatformToolsVersion (catalog, new Version (37, 2, 1)));
	}

	[TestMethod]
	public void PlatformToolsCatalogFailureStopsInstallation ()
	{
		var root = Path.Combine (Root, "temp", TestName);
		Directory.CreateDirectory (root);
		var cli = CreateCatalogCli (root, "Available packages:\n  platform-tools  37.0.3  Android SDK Platform-Tools", listExitCode: 7);
		var task = CreateTask (root, cli);
		task.Dependencies = [new TaskItem ("platform-tools", new Dictionary<string, string> { { "Version", "37.0" } })];
		Assert.IsFalse (task.Execute ());
		var error = ((MockBuildEngine) task.BuildEngine).Errors.Single ();
		Assert.AreEqual ("XA5309", error.Code);
		Assert.Contains ("failed with exit code 7", error.Message);
		Assert.Contains ("catalog failed", error.Message);
		Assert.Contains ("Available packages:", error.Message);
		Assert.IsFalse (File.Exists (Path.Combine (root, "args.txt")));
	}

	[TestMethod]
	[DataRow ("37.0.3", true, DisplayName = "PlatformToolsInstalledWithoutLicenses")]
	[DataRow ("37.0.1", false, DisplayName = "PlatformToolsUpgradeRequiresLicenses")]
	public void PlatformToolsLicenses (string installed, bool expectedSuccess)
	{
		var root = Path.Combine (Root, "temp", TestName);
		var directory = Path.Combine (root, "sdk", "platform-tools");
		Directory.CreateDirectory (directory);
		File.WriteAllText (Path.Combine (directory, "source.properties"), $"Pkg.Revision={installed}\n");
		var task = CreateTask (root, CreateCatalogCli (root, "Available packages:\n  platform-tools  37.0.3  Android SDK Platform-Tools"));
		task.AcceptAndroidSDKLicenses = false;
		task.Dependencies = [new TaskItem ("platform-tools", new Dictionary<string, string> { { "Version", "37.0" } })];
		var errors = ((MockBuildEngine) task.BuildEngine).Errors;
		Assert.AreEqual (expectedSuccess, task.Execute (), string.Join (Environment.NewLine, errors.Select (e => e.Message)));
		if (!expectedSuccess)
			Assert.Contains ("AcceptAndroidSDKLicenses", errors.Single ().Message);
		Assert.IsFalse (File.Exists (Path.Combine (root, "args.txt")));
	}

	[TestMethod]
	[DataRow (0)]
	[DataRow (5000)]
	public void AndroidCliFailureIncludesOutputTail (int paddingLength)
	{
		var root = Directory.CreateTempSubdirectory ("android-cli-").FullName;
		try {
			var padding = new string ('x', paddingLength);
			var script = $"echo discarded-prefix{padding}\necho stdout-tail\necho stderr-tail >&2\nexit 7\n";
			var task = CreateCliTask (root, script);
			Assert.IsFalse (task.Execute ());
			var engine = (MockBuildEngine) task.BuildEngine;
			var error = engine.Errors.Single (e => e.Code == "XA5308");
			Assert.Contains ("failed with exit code 7", error.Message);
			Assert.Contains ("stdout-tail", error.Message);
			if (paddingLength == 0)
				Assert.Contains ("stderr-tail", error.Message);
			else
				Assert.DoesNotContain ("discarded-prefix", error.Message);
		} finally {
			Directory.Delete (root, recursive: true);
		}
	}

	[TestMethod]
	[OSCondition (ConditionMode.Exclude, OperatingSystems.Windows)]
	public void CancelRunningAndroidCli ()
	{
		var root = Directory.CreateTempSubdirectory ("android-cli-").FullName;
		var task = CreateCliTask (root, "echo $$ > child.pid\nexec sleep 60\n");
		var execution = Task.Run (() => task.Execute ());
		try {
			var pidFile = Path.Combine (root, "child.pid");
			Assert.IsTrue (SpinWait.SpinUntil (() => File.Exists (pidFile) && new FileInfo (pidFile).Length > 0, TimeSpan.FromSeconds (10)),
				"The CLI did not signal readiness.");
			using var child = Process.GetProcessById (int.Parse (File.ReadAllText (pidFile).Trim (), CultureInfo.InvariantCulture));
			task.Cancel ();
			Assert.IsTrue (execution.Wait (TimeSpan.FromSeconds (10)), "Cancellation did not complete.");
			Assert.IsFalse (execution.Result);
			Assert.IsTrue (child.HasExited, "The CLI must exit before Execute () returns.");
			var engine = (MockBuildEngine) task.BuildEngine;
			Assert.IsTrue (engine.Errors.Any (e => e.Message.Contains ("timed out or was cancelled", StringComparison.Ordinal)));
		} finally {
			task.Cancel ();
			execution.GetAwaiter ().GetResult ();
			Directory.Delete (root, recursive: true);
		}
	}

	static InstallAndroidDependencies CreateCliTask (string root, string script)
	{
		var cli = Path.Combine (root, OperatingSystem.IsWindows () ? "android.cmd" : "android");
		File.WriteAllText (cli, OperatingSystem.IsWindows () ? "@echo off\r\n" + script.Replace ("\n", "\r\n") : "#!/bin/sh\n" + script);
		if (!OperatingSystem.IsWindows ())
			File.SetUnixFileMode (cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		var task = CreateTask (root, cli);
		task.Dependencies = [new TaskItem ("platform-tools")];
		return task;
	}

	static InstallAndroidDependencies CreateTask (string root, string cli) =>
		new InstallAndroidDependencies {
			BuildEngine = new MockBuildEngine (Console.Out, [], [], []),
			// Relative paths resolve against the project directory, not the process working directory.
			TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (root, new Dictionary<string, string> ()),
			AndroidSdkPath = "sdk",
			AcceptAndroidSDKLicenses = true,
			InstallJavaDependencies = false,
			AndroidCliPath = Path.GetFileName (cli),
			JavaDependencies = [],
		};

	static string CreateCatalogCli (string root, string catalog, int listExitCode = 0)
	{
		File.WriteAllText (Path.Combine (root, "catalog.txt"), catalog);
		string cli;
		if (OperatingSystem.IsWindows ()) {
			cli = Path.Combine (root, "android.cmd");
			File.WriteAllText (cli, $"""
				@echo off
				rem cmd.exe splits --sdk=PATH at '=', so search for the "list" token instead of using a fixed position.
				echo %* | findstr /c:" list " >nul
				if not errorlevel 1 (
				  echo %* > "%~dp0list-args.txt"
				  type "%~dp0catalog.txt"
				  echo catalog failed 1>&2
				  exit /b {listExitCode}
				)
				echo %* > "%~dp0args.txt"
				""" + "\r\n");
		} else {
			cli = Path.Combine (root, "android");
			File.WriteAllText (cli, $$"""
				#!/bin/sh
				case " $* " in
				*" list "*)
				  echo "$@" > "$(dirname "$0")/list-args.txt"
				  cat "$(dirname "$0")/catalog.txt"
				  echo "catalog failed" >&2
				  exit {{listExitCode}}
				  ;;
				esac
				echo "$@" > "$(dirname "$0")/args.txt"
				""" + "\n");
			File.SetUnixFileMode (cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
		return cli;
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	[OSCondition (ConditionMode.Exclude, OperatingSystems.Windows)]
	[UnsupportedOSPlatform ("windows")]
	public async Task InstallTarJdkPreservesExecutableAndSymlink (bool trailingSeparator)
	{
		var root = Directory.CreateTempSubdirectory ("jdk-extract-").FullName;
		try {
			var archivePath = Path.Combine (root, "jdk.tar.gz");
			var home = OperatingSystem.IsMacOS () ? "jdk/Contents/Home" : "jdk";
			var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
				UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
			using (var file = File.Create (archivePath))
			using (var gzip = new GZipStream (file, CompressionMode.Compress))
			using (var writer = new TarWriter (gzip))
			using (var contents = new MemoryStream (Encoding.UTF8.GetBytes ("#!/bin/sh\nexit 0\n"))) {
				writer.WriteEntry (new PaxTarEntry (TarEntryType.RegularFile, $"{home}/bin/java") {
					DataStream = contents,
					Mode = mode,
				});
				writer.WriteEntry (new PaxTarEntry (TarEntryType.SymbolicLink, $"{home}/bin/java-link") { LinkName = "java" });
			}
			var destination = Path.Combine (root, "installed");
			Directory.CreateDirectory (destination);
			File.WriteAllText (Path.Combine (destination, "old.txt"), "old installation");
			var installer = new JavaDependencyInstaller {
				JdkPath = new AbsolutePath (destination + (trailingSeparator ? Path.DirectorySeparatorChar.ToString () : "")),
			};
			await installer.InstallJdk (new Archive { DownloadedFilePath = archivePath }, CancellationToken.None);
			Assert.IsFalse (File.Exists (Path.Combine (destination, "old.txt")));
			var java = Path.Combine (destination, "bin", "java");
			Assert.AreEqual (mode, File.GetUnixFileMode (java));
			var link = Path.Combine (destination, "bin", "java-link");
			Assert.AreEqual ("java", new FileInfo (link).LinkTarget);
			Assert.AreEqual (File.ReadAllText (java), File.ReadAllText (link));
			var directories = Directory.GetDirectories (root);
			Assert.HasCount (1, directories, "Extraction staging must be removed.");
			Assert.AreEqual (destination, directories [0]);
		} finally {
			Directory.Delete (root, recursive: true);
		}
	}

	[TestMethod]
	public async Task UnknownJdkVersionIsNotValid ()
	{
		// aka.ms sends an unknown link to an HTML page on bing.com with status 200.
		using (var client = new HttpClient (new HtmlHandler ())) {
			var archive = await new JavaDependencyInstaller ().GetFirstValidJdkArchiveWithVersion (client, "21.0.99", CancellationToken.None);
			Assert.IsNull (archive);
		}
	}

	sealed class HtmlHandler : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync (HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult (new HttpResponseMessage (HttpStatusCode.OK) {
				Content = new StringContent ("<html></html>", Encoding.UTF8, "text/html"),
			});
	}
}
