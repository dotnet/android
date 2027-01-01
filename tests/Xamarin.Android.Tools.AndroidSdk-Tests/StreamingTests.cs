#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Tools.Tests;

[TestClass]
[DoNotParallelize]
public class StreamingTests
{
	string directory = "";
	DirectoryInfo? pipeDirectory;
	TextWriter previousError = Console.Error;
	StringWriter error = new ();

	[TestInitialize]
	public void SetUp ()
	{
		directory = Path.Combine (Path.GetTempPath (), "android-streaming-" + Guid.NewGuid ().ToString ("N"));
		Directory.CreateDirectory (directory);
		previousError = Console.Error;
		error = new StringWriter ();
		Console.SetError (TextWriter.Synchronized (error));
	}

	[TestCleanup]
	public void TearDown ()
	{
		Console.SetError (previousError);
		error.Dispose ();
		pipeDirectory?.Delete (recursive: true);
		Directory.Delete (directory, recursive: true);
	}

	static InstrumentationStatus Status (string kind, string test, string? outcome = null)
	{
		var values = new Dictionary<string, string> { ["event"] = kind, ["test"] = test };
		if (outcome != null)
			values ["outcome"] = outcome;
		return new () { Values = values };
	}

	[TestMethod]
	public void PartialResultsPreserveObservedOutcomesAndAllUnfinishedTests ()
	{
		var state = new StreamingState ();
		foreach (var outcome in new [] { "passed", "failed", "skipped", "unexpected" }) {
			state.Observe (Status ("start", "Tests." + outcome));
			state.Observe (Status ("finish", "Tests." + outcome, outcome));
		}
		state.Observe (Status ("start", "Tests.ActiveOne"));
		state.Observe (Status ("start", "Tests.ActiveTwo"));
		state.Observe (Status ("finish", "Tests.ActiveOne")); // Missing outcome is not a completion.
		state.Observe (Status ("other", "Tests.Ignored", "passed"));
		state.WritePartialResults ();
		Assert.Contains ("passed=1, failed=1, skipped=1, unknown=1", error.ToString ());
		foreach (var outcome in new [] { "passed", "failed", "skipped", "unexpected" })
			Assert.Contains ($"[{outcome}] Tests.{outcome}", error.ToString ());
		Assert.Contains ("[unfinished] Tests.ActiveOne", error.ToString ());
		Assert.Contains ("[unfinished] Tests.ActiveTwo", error.ToString ());
		Assert.Contains ("not necessarily the cause", error.ToString ());
		Assert.IsEmpty (state.ReportedFinal, "Observation must not depend on MTP publication.");
	}

	[TestMethod]
	public void ParserObservesCompleteBlocksImmediatelyButNeverInventsACompletion ()
	{
		var state = new StreamingState ();
		var parser = new StatusStreamParser (state.Observe, new StringBuilder (), verbose: false);
		parser.OnLine ("INSTRUMENTATION_STATUS: event=start");
		parser.OnLine ("INSTRUMENTATION_STATUS: test=Tests.One");
		parser.OnLine ("INSTRUMENTATION_STATUS_CODE: 1");
		Assert.IsTrue (state.HasUnfinishedTests, "Observed before the instrumentation process exits.");
		parser.OnLine ("INSTRUMENTATION_STATUS: event=finish");
		parser.OnLine ("INSTRUMENTATION_STATUS: test=Tests.One");
		parser.OnLine ("INSTRUMENTATION_STATUS: outcome=passed");
		parser.Complete ();
		state.WritePartialResults ();
		Assert.Contains ("passed=0", error.ToString ());
		Assert.Contains ("[unfinished] Tests.One", error.ToString ());
	}

	const string Progress = """
		INSTRUMENTATION_STATUS: event=start
		INSTRUMENTATION_STATUS: test=Tests.One
		INSTRUMENTATION_STATUS: class=Tests
		INSTRUMENTATION_STATUS_CODE: 1
		INSTRUMENTATION_STATUS: event=finish
		INSTRUMENTATION_STATUS: test=Tests.One
		INSTRUMENTATION_STATUS: class=Tests
		INSTRUMENTATION_STATUS: outcome=passed
		INSTRUMENTATION_STATUS: duration-ms=1500.25
		INSTRUMENTATION_STATUS_CODE: 0
		INSTRUMENTATION_STATUS: event=start
		INSTRUMENTATION_STATUS: test=Tests.Two
		INSTRUMENTATION_STATUS: class=Tests
		INSTRUMENTATION_STATUS_CODE: 1
		""";

	[TestMethod]
	[DataRow (false, false)]
	[DataRow (false, true)]
	[DataRow (true, false)]
	[DataRow (true, true)]
	public async Task AdapterPreservesNormalTrxAndPrintsPartialResultsWithoutTrx (bool crash, bool reportFailure)
	{
		string transcript = Progress + (crash ? "\nINSTRUMENTATION_RESULT: shortMsg=Process crashed.\nINSTRUMENTATION_CODE: 0" : """

			INSTRUMENTATION_STATUS: event=finish
			INSTRUMENTATION_STATUS: test=Tests.Two
			INSTRUMENTATION_STATUS: class=Tests
			INSTRUMENTATION_STATUS: outcome=passed
			INSTRUMENTATION_STATUS: duration-ms=1e14
			INSTRUMENTATION_STATUS_CODE: 0
			INSTRUMENTATION_RESULT: passed=2
			INSTRUMENTATION_RESULT: failed=0
			INSTRUMENTATION_RESULT: skipped=0
			INSTRUMENTATION_RESULT: resultsPath=/device/results.trx
			INSTRUMENTATION_CODE: -1
			""");
		if (reportFailure)
			Directory.CreateDirectory (Path.Combine (directory, "results.trx"));
		var (exitCode, output) = await RunAndroidTestsAsync (transcript);
		if (reportFailure) {
			Assert.AreNotEqual (0, exitCode, output);
			Assert.Contains ("results.trx' is denied", output);
			Assert.IsFalse (File.Exists (Path.Combine (directory, "results.trx")));
		} else {
			Assert.AreEqual (!crash, exitCode == 0, output);
			var trx = XDocument.Load (Path.Combine (directory, "results.trx"));
			XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
			var results = trx.Descendants (ns + "UnitTestResult").ToArray ();
			Assert.HasCount (2, results);
			var preceding = results.Single (e => e.Attribute ("testName")?.Value == "Tests.One");
			var last = results.Single (e => e.Attribute ("testName")?.Value == "Tests.Two");
			Assert.AreEqual ("Passed", preceding.Attribute ("outcome")?.Value);
			Assert.AreEqual (TimeSpan.FromMilliseconds (1500.25), TimeSpan.Parse (preceding.Attribute ("duration")?.Value ?? ""));
			Assert.AreEqual (crash ? "Failed" : "Passed", last.Attribute ("outcome")?.Value);
			if (crash) {
				var message = last.Element (ns + "Output")?.Element (ns + "ErrorInfo")?.Element (ns + "Message")?.Value;
				Assert.AreEqual ("This was the last observed active test, not necessarily the cause of the incomplete run.\nThe test process crashed: Process crashed.", message);
			}
		}
		if (crash) {
			Assert.Contains ("Incomplete test run", output);
			Assert.Contains ("passed=1, failed=0, skipped=0, unknown=0", output);
			Assert.Contains ("[passed] Tests.One", output);
			Assert.Contains ("[unfinished] Tests.Two", output);
		} else {
			Assert.DoesNotContain ("Incomplete test run", output);
			Assert.DoesNotContain ("[unfinished]", output);
		}
	}

	[TestMethod]
	[DataRow ("", 0)]
	[DataRow ("error: device offline", 1)]
	[DataRow (Progress, 0)]
	public async Task MissingBundleOrTransportFailureIsNotLabeledACrash (string transcript, int adbExitCode)
	{
		var (exitCode, output) = await RunAndroidTestsAsync (transcript, adbExitCode: adbExitCode);
		Assert.AreNotEqual (0, exitCode, output);
		if (adbExitCode == 0 && transcript.Length == 0)
			Assert.Contains ("Instrumentation did not report a resultsPath in the bundle.", output);
		Assert.Contains ("Incomplete test run", output);
		Assert.Contains (transcript == Progress ? "passed=1" : "passed=0", output);
		Assert.DoesNotContain ("process crashed", output);
		Assert.DoesNotContain ("native crash", output);
	}

	[TestMethod]
	public async Task ProcessStartupExceptionStillPrintsPartialSummary ()
	{
		var (exitCode, output) = await RunAndroidTestsAsync ("", executableAdb: false);
		Assert.AreNotEqual (0, exitCode, output);
		Assert.Contains ("An error occurred trying to start process", output);
		Assert.Contains ("Incomplete test run", output);
		Assert.Contains ("passed=0", output);
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public async Task UnfinishedTestIsSavedAsFailedEvenWhenAdbExitsSuccessfully (bool finalBundle)
	{
		string transcript = """
			INSTRUMENTATION_STATUS: event=start
			INSTRUMENTATION_STATUS: test=Tests.One
			INSTRUMENTATION_STATUS: class=Tests
			INSTRUMENTATION_STATUS_CODE: 1
			""" + (finalBundle ? "\nINSTRUMENTATION_RESULT: resultsPath=/device/results.trx\nINSTRUMENTATION_CODE: -1" : "");
		var (exitCode, output) = await RunAndroidTestsAsync (transcript);
		Assert.AreNotEqual (0, exitCode, output);
		XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
		var result = XDocument.Load (Path.Combine (directory, "results.trx")).Descendants (ns + "UnitTestResult").Single ();
		Assert.AreEqual ("Tests.One", result.Attribute ("testName")?.Value);
		Assert.AreEqual ("Failed", result.Attribute ("outcome")?.Value);
		Assert.AreEqual ("This was the last observed active test, not necessarily the cause of the incomplete run.\nThe test run ended before all tests completed.", result.Element (ns + "Output")?.Element (ns + "ErrorInfo")?.Element (ns + "Message")?.Value);
		Assert.Contains ("passed=0", output);
		Assert.Contains ("[unfinished] Tests.One", output);
		Assert.DoesNotContain ("process crashed", output);
		Assert.DoesNotContain ("native crash", output);
	}

	[TestMethod]
	public async Task CancellationAfterProgressPreservesPartialResults ()
	{
		var stopwatch = Stopwatch.StartNew ();
		var (exitCode, output) = await RunAndroidTestsAsync (Progress, interruptAfterTranscript: true);
		Assert.AreEqual (130, exitCode, output);
		Assert.IsLessThan (TimeSpan.FromSeconds (25), stopwatch.Elapsed, "Ctrl+C must stop the still-running adb invocation.");
		Assert.Contains ("Incomplete test run", output);
		Assert.Contains ("passed=1, failed=0, skipped=0, unknown=0", output);
		Assert.Contains ("[passed] Tests.One", output);
		Assert.Contains ("[unfinished] Tests.Two", output);
	}

	[TestMethod]
	[DataRow ("INSTRUMENTATION_CODE: -1", true)]
	[DataRow ("", false)]
	public async Task ListTestsReportsDiscoveredTests (string resultCode, bool finished)
	{
		var (exitCode, output) = await RunAndroidTestsAsync ($"""
			INSTRUMENTATION_STATUS: event=discovered
			INSTRUMENTATION_STATUS: test=Tests.One
			INSTRUMENTATION_STATUS_CODE: 0
			{resultCode}
			""", listTests: true, stderr: "* daemon started successfully");
		if (finished) {
			// MTP returns exit code 8 when zero tests are discovered.
			Assert.AreEqual (0, exitCode, output);
			Assert.Contains ("Tests.One", output);
		} else {
			Assert.AreNotEqual (0, exitCode, output);
			Assert.Contains ("Instrumentation did not finish", output);
		}
	}

	[TestMethod]
	[DataRow (false, false)]
	[DataRow (true, false)]
	[DataRow (false, true)]
	public async Task InstrumentationWithoutStreamingReportsResultsFromTrx (bool failPull, bool omitPullOutput)
	{
		// The previous androidtest template does not stream results, so the host pulls its TRX file.
		var (exitCode, output) = await RunAndroidTestsAsync ("""
			INSTRUMENTATION_RESULT: passed=1
			INSTRUMENTATION_RESULT: failed=1
			INSTRUMENTATION_RESULT: resultsPath=/device/device.trx
			INSTRUMENTATION_CODE: -1
			""", deviceTrx: """
			<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
			  <TestDefinitions>
			    <UnitTest id="1" name="One"><TestMethod className="Tests" /></UnitTest>
			    <UnitTest id="2" name="Two"><TestMethod className="Tests" /></UnitTest>
			  </TestDefinitions>
			  <Results>
			    <UnitTestResult testId="1" testName="One" outcome="Passed" />
			    <UnitTestResult testId="2" testName="Two" outcome="Failed" />
			  </Results>
			</TestRun>
			""", failPull: failPull, omitPullOutput: omitPullOutput);
		Assert.AreNotEqual (0, exitCode, output);
		var pulledPath = Path.Combine (directory, "pulled-path");
		Assert.IsTrue (File.Exists (pulledPath), output);
		var localTrxPath = File.ReadAllText (pulledPath);
		Assert.IsFalse (File.Exists (localTrxPath));
		if (failPull || omitPullOutput) {
			Assert.Contains ("Failed to pull TRX file", output);
			return;
		}
		XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
		var results = XDocument.Load (Path.Combine (directory, "results.trx")).Descendants (ns + "UnitTestResult")
			.ToDictionary (e => e.Attribute ("testName")?.Value ?? "", e => e.Attribute ("outcome")?.Value);
		Assert.AreSequenceEqual (new Dictionary<string, string?> { ["One"] = "Passed", ["Two"] = "Failed" }, results, SequenceOrder.InAnyOrder);
	}

	[TestMethod]
	[DataRow (0, 0)]
	[DataRow (1, 1)]
	public async Task DotNetRunFailsOnlyWhenTestsFailed (int failedTests, int expectedExitCode)
	{
		// A complete run finishes with Activity.RESULT_OK (-1), with or without failed tests.
		var (exitCode, output) = await RunAndroidTestsAsync ($"""
			INSTRUMENTATION_RESULT: passed=1
			INSTRUMENTATION_RESULT: failed={failedTests}
			INSTRUMENTATION_CODE: -1
			""", dotnetRun: true);
		Assert.AreEqual (expectedExitCode, exitCode, output);
	}

	static readonly string MicrosoftAndroidRunPath = typeof (StreamingTests).Assembly
		.GetCustomAttributes<AssemblyMetadataAttribute> ()
		.Single (a => a.Key == "MicrosoftAndroidRunPath").Value ?? throw new InvalidOperationException ("Missing MicrosoftAndroidRunPath metadata.");

	// Runs the built Microsoft.Android.Run under 'dotnet test' or as 'dotnet run' starts it, the same way Android test
	// projects run, with a fake adb that replays an 'am instrument -w -r' transcript.
	async Task<(int ExitCode, string Output)> RunAndroidTestsAsync (string transcript, int adbExitCode = 0, bool executableAdb = true, bool interruptAfterTranscript = false,
		bool listTests = false, string? deviceTrx = null, string stderr = "", bool failPull = false, bool omitPullOutput = false, bool dotnetRun = false)
	{
		if (OperatingSystem.IsWindows ())
			Assert.Inconclusive ("The fake adb is a Unix shell executable.");
		string adb = Path.Combine (directory, "fake-adb");
		var pull = deviceTrx == null ? "" : $"if [ \"$1\" = pull ]; then\nprintf '%s' \"$3\" > \"$PULLED_TRX_PATH\"\nif [ \"$OMIT_PULL_OUTPUT\" != 1 ]; then\ncat > \"$3\" <<'TRX'\n{deviceTrx}\nTRX\nfi\nexit {(failPull ? 1 : 0)}\nfi\n";
		var stderrLine = stderr.Length == 0 ? "" : $"echo '{stderr}' >&2\n";
		// After Ctrl+C, Microsoft.Android.Run runs other adb commands to stop the app; only 'am instrument' replays the transcript.
		var ending = interruptAfterTranscript ? "kill -INT $PPID\nexec sleep 30" : $"exit {adbExitCode}";
		File.WriteAllText (adb, $"#!/bin/sh\n{pull}case \"$*\" in *instrument*) ;; *) exit 0 ;; esac\n{stderrLine}cat <<'TRANSCRIPT'\n{transcript}\nTRANSCRIPT\n{ending}\n");
		if (executableAdb && !OperatingSystem.IsWindows ())
			File.SetUnixFileMode (adb, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		File.WriteAllText (Path.Combine (directory, "global.json"), """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");

		var psi = new ProcessStartInfo (Path.GetFullPath (Path.Combine (RuntimeEnvironment.GetRuntimeDirectory (), "..", "..", "..", "dotnet"))) {
			WorkingDirectory = directory,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		if (OperatingSystem.IsMacOS ()) {
			// Keep the test socket under macOS's path limit even when TMPDIR is long.
			pipeDirectory ??= Directory.CreateDirectory ($"/tmp/xa-{Guid.NewGuid ():N}",
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			psi.Environment ["TESTINGPLATFORM_PIPE_DIRECTORY"] = pipeDirectory.FullName;
		}
		if (deviceTrx != null) {
			psi.Environment ["TMPDIR"] = directory;
			psi.Environment ["PULLED_TRX_PATH"] = Path.Combine (directory, "pulled-path");
			psi.Environment ["OMIT_PULL_OUTPUT"] = omitPullOutput ? "1" : "0";
		}
		if (dotnetRun) {
			psi.ArgumentList.Add (MicrosoftAndroidRunPath);
		} else {
			foreach (var arg in new [] { "test", "--no-ansi", "--no-progress", "--test-modules", MicrosoftAndroidRunPath, "--root-directory", "/" })
				psi.ArgumentList.Add (arg);
			if (listTests)
				psi.ArgumentList.Add ("--list-tests");
			psi.ArgumentList.Add ("--");
		}
		foreach (var arg in new [] { "--adb", adb, "--package", "tests", "--instrument", "runner" })
			psi.ArgumentList.Add (arg);
		if (!listTests && !dotnetRun) {
			foreach (var arg in new [] { "--report-trx", "--report-trx-filename", "results.trx", "--results-directory", directory })
				psi.ArgumentList.Add (arg);
		}

		using var process = Process.Start (psi) ?? throw new InvalidOperationException ($"Failed to start '{psi.FileName}'.");
		var stdout = process.StandardOutput.ReadToEndAsync ();
		var stderrOutput = process.StandardError.ReadToEndAsync ();
		using var timeout = new CancellationTokenSource (TimeSpan.FromMinutes (2));
		try {
			await process.WaitForExitAsync (timeout.Token);
		} catch (OperationCanceledException) {
			process.Kill (entireProcessTree: true);
			throw;
		}
		return (process.ExitCode, await stdout + await stderrOutput);
	}
}
