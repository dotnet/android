using System;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class AndroidDotnetToolTests : BaseTest
	{
		MockBuildEngine engine;
		List<BuildErrorEventArgs> errors;
		List<BuildWarningEventArgs> warnings;
		List<BuildMessageEventArgs> messages;

		[TestInitialize]
		public void Setup ()
		{
			engine = new MockBuildEngine (Console.Out,
				errors: errors = new List<BuildErrorEventArgs> (),
				warnings: warnings = new List<BuildWarningEventArgs> (),
				messages: messages = new List<BuildMessageEventArgs> ());
		}

		[TestMethod]
		public void ShouldUseFullToolPath ()
		{
			var dotnetDir = TestEnvironment.DotNetPreviewDirectory;
			var dotnetPath = Path.Combine (dotnetDir, (TestEnvironment.IsWindows ? "dotnet.exe" : "dotnet"));
			var classParseTask = new ClassParseTestTask {
				BuildEngine = engine,
				NetCoreRoot = dotnetDir,
				ToolPath = TestEnvironment.AndroidMSBuildDirectory,
				ToolExe = "class-parse.dll",
			};

			Assert.IsTrue (classParseTask.Execute (), "Task should have succeeded.");
			Assert.IsTrue (messages.Any (m => m.Message.StartsWith (dotnetPath)), "Task did not use expected tool path.");
		}

		[TestMethod]
		public void ClassParseWritesReferenceArguments ()
		{
			var outputDirectory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (outputDirectory);
			TestOutputDirectories [TestId] = outputDirectory;
			var output = Path.Combine (outputDirectory, "api.xml");
			var referenceOutput = Path.Combine (outputDirectory, "reference-api.xml");
			var sourceJar = Path.Combine (outputDirectory, "source.jar");
			var referenceJar = Path.Combine (outputDirectory, "reference.jar");
			var task = new ClassParseArgumentsTestTask {
				BuildEngine = engine,
				OutputFile = output,
				ReferenceOutputFile = referenceOutput,
				ReferenceJars = [new TaskItem (referenceJar)],
				SourceJars = [new TaskItem (sourceJar)],
			};

			task.GenerateArguments ();

			var responseFile = File.ReadAllLines (Path.Combine (outputDirectory, "class-parse.rsp"));
			Assert.Contains ($"--reference-output=\"{referenceOutput}\"", responseFile);
			Assert.Contains ($"--reference=\"{referenceJar}\"", responseFile);
			Assert.Contains ($"\"{sourceJar}\"", responseFile);
		}

		[TestMethod]
		public void ConsoleRunnerStopsAdbWhenOutputIsInvalid ()
		{
			if (OperatingSystem.IsWindows ())
				Assert.Inconclusive ("The fake adb is a Unix shell executable.");

			var outputDirectory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (outputDirectory);
			TestOutputDirectories [TestId] = outputDirectory;
			string adb = Path.Combine (outputDirectory, "adb");
			string pidFile = Path.Combine (outputDirectory, "adb.pid");
			File.Delete (pidFile);
			File.WriteAllText (adb, """
				#!/bin/sh
				echo "$$" > "$ADB_PID_FILE"
				echo 'INSTRUMENTATION_STATUS: stdout-b64=not-valid-base64!'
				exec sleep 60
				""");
			if (!OperatingSystem.IsWindows ())
				File.SetUnixFileMode (adb, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

			var startInfo = new ProcessStartInfo (Path.Combine (TestEnvironment.DotNetPreviewDirectory, "dotnet")) {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				ArgumentList = {
					Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "Microsoft.Android.Run.dll"),
					"--adb", adb, "--package", "test", "--instrument", "test", "--console",
				},
			};
			startInfo.Environment ["ADB_PID_FILE"] = pidFile;
			var result = Process.RunAndCaptureText (startInfo, TimeSpan.FromSeconds (15));
			bool stillRunning = false;
			if (File.Exists (pidFile)) {
				int pid = int.Parse (File.ReadAllText (pidFile), CultureInfo.InvariantCulture);
				try {
					using var process = Process.GetProcessById (pid);
					stillRunning = !process.HasExited;
					if (stillRunning) {
						process.Kill ();
						process.WaitForExit ();
					}
				} catch (ArgumentException) {
				}
			}
			Assert.IsFalse (result.ExitStatus.Canceled, "The runner should not hang on invalid output.");
			Assert.AreNotEqual (0, result.ExitStatus.ExitCode);
			Assert.Contains ("Base-64", result.StandardError);
			Assert.IsTrue (File.Exists (pidFile), "The fake adb should have started.");
			Assert.IsFalse (stillRunning, "The runner must terminate adb when processing its output fails.");
		}

		[TestMethod]
		public void ConsoleRunnerDoesNotInheritUnrelatedHandles ()
		{
			if (OperatingSystem.IsWindows ())
				Assert.Inconclusive ("The fake adb is a Unix shell executable.");

			var outputDirectory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (outputDirectory);
			TestOutputDirectories [TestId] = outputDirectory;
			string adb = Path.Combine (outputDirectory, "adb");
			string sentinel = Path.Combine (outputDirectory, "sentinel");
			File.WriteAllText (sentinel, "sentinel");
			File.WriteAllText (adb, """
				#!/bin/sh
				if [ "$(cat "/dev/fd/$PROBE_FD" 2>/dev/null)" = sentinel ]; then
					echo 'INSTRUMENTATION_STATUS: stdout-b64=aW5oZXJpdGVkCg=='
				else
					echo 'INSTRUMENTATION_STATUS: stdout-b64=Y2xvc2VkCg=='
				fi
				echo 'INSTRUMENTATION_RESULT: exitCode=0'
				""");
			if (!OperatingSystem.IsWindows ())
				File.SetUnixFileMode (adb, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

			using var stream = File.OpenRead (sentinel);
			var handle = stream.SafeFileHandle;
			ProcessStartInfo CreateStartInfo (string fileName) {
				var startInfo = new ProcessStartInfo (fileName) {
					RedirectStandardOutput = true,
					RedirectStandardError = true,
					InheritedHandles = [handle],
				};
				startInfo.Environment ["PROBE_FD"] = handle.DangerousGetHandle ().ToInt64 ().ToString (CultureInfo.InvariantCulture);
				return startInfo;
			}

			var control = Process.RunAndCaptureText (CreateStartInfo (adb), TimeSpan.FromSeconds (15));
			Assert.AreEqual (0, control.ExitStatus.ExitCode);
			Assert.Contains ("stdout-b64=aW5oZXJpdGVkCg==", control.StandardOutput, control.StandardError);
			stream.Seek (0, SeekOrigin.Begin);

			var runner = CreateStartInfo (Path.Combine (TestEnvironment.DotNetPreviewDirectory, "dotnet"));
			runner.ArgumentList.Add (Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "Microsoft.Android.Run.dll"));
			foreach (var arg in new [] { "--adb", adb, "--package", "test", "--instrument", "test", "--console" })
				runner.ArgumentList.Add (arg);
			var result = Process.RunAndCaptureText (runner, TimeSpan.FromSeconds (15));
			Assert.IsFalse (result.ExitStatus.Canceled);
			Assert.AreEqual (0, result.ExitStatus.ExitCode, result.StandardError);
			Assert.AreEqual ("closed\n", result.StandardOutput);
		}

		[TestMethod]
		public void ConsoleRunnerRejectsNoWait ()
		{
			var startInfo = new ProcessStartInfo (Path.Combine (TestEnvironment.DotNetPreviewDirectory, "dotnet")) {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				ArgumentList = {
					Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "Microsoft.Android.Run.dll"),
					"--package", "test", "--instrument", "test", "--console", "--no-wait",
				},
			};
			var result = Process.RunAndCaptureText (startInfo, TimeSpan.FromSeconds (15));
			Assert.AreNotEqual (0, result.ExitStatus.ExitCode);
			Assert.Contains ("--console cannot be used with --no-wait", result.StandardError);
		}

		[TestMethod]
		[DataRow ("INSTRUMENTATION_CODE: 0", "The instrumentation reported failure")]
		[DataRow ("INSTRUMENTATION_CODE: -1", "The application did not report an exit code")]
		[DataRow ("", "The instrumentation did not complete")]
		public void ConsoleRunnerReportsMissingExitCode (string terminalCode, string expected)
		{
			if (OperatingSystem.IsWindows ())
				Assert.Inconclusive ("The fake adb is a Unix shell executable.");
			var outputDirectory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (outputDirectory);
			TestOutputDirectories [TestId] = outputDirectory;
			string adb = Path.Combine (outputDirectory, "adb");
			File.WriteAllText (adb, $"#!/bin/sh\necho '{terminalCode}'\n");
			if (!OperatingSystem.IsWindows ())
				File.SetUnixFileMode (adb, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			var startInfo = new ProcessStartInfo (Path.Combine (TestEnvironment.DotNetPreviewDirectory, "dotnet")) {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				ArgumentList = {
					Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "Microsoft.Android.Run.dll"),
					"--adb", adb, "--package", "test", "--instrument", "test", "--console",
				},
			};
			var result = Process.RunAndCaptureText (startInfo, TimeSpan.FromSeconds (15));
			Assert.AreNotEqual (0, result.ExitStatus.ExitCode);
			Assert.Contains (expected, result.StandardError);
			if (terminalCode.Length > 0)
				Assert.Contains (terminalCode, result.StandardError);
		}

		[TestMethod]
		public void ConsoleRunnerEncodesArguments ()
		{
			if (OperatingSystem.IsWindows ())
				Assert.Inconclusive ("The fake adb is a Unix shell executable.");
			var outputDirectory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (outputDirectory);
			TestOutputDirectories [TestId] = outputDirectory;
			string adb = Path.Combine (outputDirectory, "adb");
			string argumentsFile = Path.Combine (outputDirectory, "arguments");
			File.WriteAllText (adb, """
				#!/bin/sh
				printf '%s\n' "$@" > "$ADB_ARGUMENTS_FILE"
				echo 'INSTRUMENTATION_RESULT: exitCode=0'
				""");
			if (!OperatingSystem.IsWindows ())
				File.SetUnixFileMode (adb, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			string[] args = ["", "with spaces", "single' and \"double\"", "Héllo 🌍", "--no-wait"];
			var startInfo = new ProcessStartInfo (Path.Combine (TestEnvironment.DotNetPreviewDirectory, "dotnet")) {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				ArgumentList = {
					Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "Microsoft.Android.Run.dll"),
					"--adb", adb, "--package", "test", "--instrument", "test", "--console", "--",
				},
			};
			foreach (var arg in args)
				startInfo.ArgumentList.Add (arg);
			startInfo.Environment ["ADB_ARGUMENTS_FILE"] = argumentsFile;
			var result = Process.RunAndCaptureText (startInfo, TimeSpan.FromSeconds (15));
			Assert.AreEqual (0, result.ExitStatus.ExitCode, result.StandardError);
			var expected = new List<string> { "shell", "am", "instrument", "-w", "-r", "-e", "argc", args.Length.ToString (CultureInfo.InvariantCulture) };
			for (int i = 0; i < args.Length; i++)
				expected.AddRange (["-e", $"arg{i}", $"'{Convert.ToBase64String (Encoding.UTF8.GetBytes (args [i]))}'"]);
			expected.Add ("test/test");
			Assert.AreSequenceEqual (expected, File.ReadAllLines (argumentsFile));
		}
	}

	public class ClassParseTestTask : AndroidDotnetToolTask
	{
		public override string TaskPrefix => "TEST";
		protected override string GenerateCommandLineCommands ()
		{
			return GetCommandLineBuilder ().ToString ();
		}
	}

	public class ClassParseArgumentsTestTask : ClassParse
	{
		public string GenerateArguments ()
		{
			return GenerateCommandLineCommands ();
		}
	}
}
