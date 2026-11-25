using System.Linq;
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Tools.Tests
{
	[TestClass]
	public class ProcessUtilsTests
	{
#nullable enable
		[TestMethod]
		public async Task ExecuteToolAsync_PropagatesResultConversionFailure ()
		{
			var executable = OS.IsWindows ? Path.Combine (Environment.SystemDirectory, "hostname.exe") : "/usr/bin/true";
			var task = ProcessUtils.ExecuteToolAsync<int> (executable, _ => throw new FormatException ("Invalid output."), CancellationToken.None);

			Assert.AreSame (task, await Task.WhenAny (task, Task.Delay (TimeSpan.FromSeconds (5))), "Result conversion did not complete.");
			var exception = await Assert.ThrowsExactlyAsync<FormatException> (() => task);
			Assert.AreEqual ("Invalid output.", exception.Message);
		}

		[TestMethod]
		[OSCondition (OperatingSystems.Linux | OperatingSystems.OSX)]
		public async Task StartProcess_StopsChildWhenStartedCallbackThrows ()
		{
			Process? child = null;
			try {
				var startInfo = ProcessUtils.CreateProcessStartInfo ("/bin/sleep", "60");
				var task = ProcessUtils.StartProcess (startInfo, null, null, CancellationToken.None, process => {
					child = Process.GetProcessById (process.Id);
					throw new InvalidOperationException ("Started callback failed.");
				});

				var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException> (() => task);
				Assert.AreEqual ("Started callback failed.", exception.Message);
				Assert.IsNotNull (child);
				Assert.IsTrue (child.WaitForExit (5000), "The child was left running after the callback failed.");
			} finally {
				if (child != null) {
					if (!child.HasExited) {
						child.Kill ();
						child.WaitForExit ();
					}
					child.Dispose ();
				}
			}
		}

		[TestMethod]
		[OSCondition (OperatingSystems.Linux | OperatingSystems.OSX)]
		public async Task StartProcess_StopsChildWhenOutputWriterThrows ()
		{
			Process? child = null;
			Task<int>? task = null;
			try {
				var startInfo = ProcessUtils.CreateProcessStartInfo ("/bin/sh", "-c", "echo started; exec sleep 60");
				task = ProcessUtils.StartProcess (startInfo, new ThrowingWriter (), null, CancellationToken.None,
					process => child = Process.GetProcessById (process.Id));

				Assert.AreSame (task, await Task.WhenAny (task, Task.Delay (TimeSpan.FromSeconds (5))), "A writer failure left the process running.");
				var exception = await Assert.ThrowsExactlyAsync<IOException> (() => task);
				Assert.AreEqual ("Output writer failed.", exception.Message);
				Assert.IsNotNull (child);
				Assert.IsTrue (child.WaitForExit (5000), "The child was left running after the writer failed.");
			} finally {
				if (child != null) {
					if (!child.HasExited) {
						child.Kill ();
						child.WaitForExit ();
					}
					child.Dispose ();
				}
				if (task != null) {
					try {
						await task;
					} catch (IOException) {
					}
				}
			}
		}

		sealed class ThrowingWriter : StringWriter
		{
			public override void Write (char [] buffer, int index, int count) =>
				throw new IOException ("Output writer failed.");
		}
#nullable restore

		[TestMethod]
		[DataRow (@"\sdk", @"D:\sdk")]
		[DataRow (@"D:sdk", @"D:\project\sdk")]
		[DataRow (@"E:sdk", @"E:\sdk")]
		[OSCondition (OperatingSystems.Windows)]
		public void ResolvePath_UsesWorkingDirectory (string path, string expected)
		{
			const string project = @"D:\project";
			Assert.AreEqual (expected, ProcessUtils.ResolvePath (path, project));
		}

		[TestMethod]
		[OSCondition (OperatingSystems.Windows)]
		public void FindExecutablesInPath_IgnoresInvalidEntries ()
		{
			var directory = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
			Directory.CreateDirectory (directory);
			try {
				File.WriteAllText (Path.Combine (directory, "java.exe"), "");
				var environment = new Dictionary<string, string> { ["PATH"] = "\"C:\\invalid\\\"; ", ["PATHEXT"] = ".EXE" };
				Assert.IsEmpty (ProcessUtils.FindExecutablesInPath ("java", environment, directory));
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[TestMethod]
		public void CreateProcessStartInfo_SetsFileName ()
		{
			var psi = ProcessUtils.CreateProcessStartInfo ("myapp");
			Assert.AreEqual ("myapp", psi.FileName);
		}

		[TestMethod]
		public void CreateProcessStartInfo_SetsShellAndWindow ()
		{
			var psi = ProcessUtils.CreateProcessStartInfo ("myapp");
			Assert.IsFalse (psi.UseShellExecute, "UseShellExecute should be false");
			Assert.IsTrue (psi.CreateNoWindow, "CreateNoWindow should be true");
		}

		[TestMethod]
		public void CreateProcessStartInfo_NoArgs ()
		{
			var psi = ProcessUtils.CreateProcessStartInfo ("myapp");
			Assert.AreEqual (0, psi.ArgumentList.Count);
		}

		[TestMethod]
		public void CreateProcessStartInfo_SingleArg ()
		{
			var psi = ProcessUtils.CreateProcessStartInfo ("myapp", "--version");
			Assert.AreEqual (1, psi.ArgumentList.Count);
			Assert.AreEqual ("--version", psi.ArgumentList [0]);
		}

		[TestMethod]
		public void CreateProcessStartInfo_MultipleArgs ()
		{
			var psi = ProcessUtils.CreateProcessStartInfo ("tar", "-xzf", "archive.tar.gz", "-C", "/tmp/output");
			Assert.AreEqual (4, psi.ArgumentList.Count);
			Assert.AreEqual ("-xzf", psi.ArgumentList [0]);
			Assert.AreEqual ("archive.tar.gz", psi.ArgumentList [1]);
			Assert.AreEqual ("-C", psi.ArgumentList [2]);
			Assert.AreEqual ("/tmp/output", psi.ArgumentList [3]);
		}

		[TestMethod]
		public void CreateProcessStartInfo_ArgWithSpaces ()
		{
			var psi = ProcessUtils.CreateProcessStartInfo ("cmd", "/c", "path with spaces");
			Assert.AreEqual (2, psi.ArgumentList.Count);
			Assert.AreEqual ("path with spaces", psi.ArgumentList [1]);
		}

		[TestMethod]
		public void IsElevated_DoesNotThrow ()
		{
			// Smoke test: just verify it returns without crashing
			bool result = ProcessUtils.IsElevated ();
			Assert.AreEqual (typeof (bool), ((object) result)?.GetType ());
		}

		[TestMethod]
		public void JoinArguments_WindowsPathIsNotDoubleEscaped ()
		{
			// Regression test: escaping every backslash produced `C:\\dir\\file.dll`, which
			// made `adb push` fail with "failed to read all of ...: Invalid argument".
			Assert.AreEqual (@"C:\Users\me\obj\a.dll", ProcessUtils.JoinArguments (@"C:\Users\me\obj\a.dll"));
		}

		[TestMethod]
		public void JoinArguments_PathWithSpacesIsQuotedButNotDoubleEscaped ()
		{
			Assert.AreEqual ("\"C:\\path with spaces\\a.dll\"", ProcessUtils.JoinArguments (@"C:\path with spaces\a.dll"));
		}

		[TestMethod]
		public void JoinArguments_EmbeddedQuoteIsEscaped ()
		{
			Assert.AreEqual ("\"he said \\\"hi\\\"\"", ProcessUtils.JoinArguments ("he said \"hi\""));
		}

		[TestMethod]
		public void JoinArguments_BackslashBeforeQuoteIsDoubled ()
		{
			Assert.AreEqual ("\"a\\\\\\\"b\"", ProcessUtils.JoinArguments ("a\\\"b"));
		}

		[TestMethod]
		public void JoinArguments_TrailingBackslashWithSpacesIsDoubled ()
		{
			// The trailing backslash precedes the closing quote, so it must be doubled.
			Assert.AreEqual ("\"C:\\a b\\\\\"", ProcessUtils.JoinArguments (@"C:\a b\"));
		}

		[TestMethod]
		public void JoinArguments_TrailingBackslashWithoutSpacesNeedsNoQuoting ()
		{
			Assert.AreEqual (@"C:\dir\", ProcessUtils.JoinArguments (@"C:\dir\"));
		}

		[TestMethod]
		public void JoinArguments_EmptyArgument ()
		{
			Assert.AreEqual ("\"\"", ProcessUtils.JoinArguments (""));
		}

		[TestMethod]
		public void JoinArguments_NullArgument ()
		{
			Assert.AreEqual ("\"\"", ProcessUtils.JoinArguments (default (string)));
		}

		[TestMethod]
		public void JoinArguments_NoArguments ()
		{
			Assert.AreEqual ("", ProcessUtils.JoinArguments ());
		}

		[TestMethod]
		public void JoinArguments_MultipleArgumentsAreSpaceSeparated ()
		{
			Assert.AreEqual (
				"push -z any \"C:\\a b\\x.dll\" C:\\y.dll /data/local/tmp",
				ProcessUtils.JoinArguments ("push", "-z", "any", @"C:\a b\x.dll", @"C:\y.dll", "/data/local/tmp"));
		}

		[TestMethod]
		public void JoinArguments_RoundTripsThroughArgumentParsing ()
		{
			var args = new [] {
				@"C:\Users\me\obj\Debug\net11.0-android\a.dll",
				@"C:\path with spaces\b.dll",
				"he said \"hi\"",
				@"C:\dir\",
				@"C:\a b\",
				"plain",
			};
			var parsed = SplitCommandLine (ProcessUtils.JoinArguments (args));
			Assert.AreSequenceEqual (args, parsed);
		}

		/// <summary>
		/// Arguments that contain no whitespace or quotes are now emitted bare rather than
		/// wrapped in quotes. That is transparent to the child process (the quotes were always
		/// stripped by argument parsing), but <see cref="AdbRunner"/> passes many such arguments,
		/// so assert the shapes it uses still arrive unchanged.
		/// </summary>
		[TestMethod]
		[DataRow ("devices")]
		[DataRow ("-l")]
		[DataRow ("-s")]
		[DataRow ("58230DLCR0013R")]
		[DataRow ("emulator-5554")]
		[DataRow ("tcp:5555")]
		[DataRow ("localabstract:org.example_debug")]
		[DataRow ("--remove-all")]
		[DataRow ("ro.product.cpu.abilist")]
		[DataRow ("getprop")]
		public void JoinArguments_AdbArgumentShapesRoundTrip (string argument)
		{
			Assert.AreSequenceEqual (new [] { argument }, SplitCommandLine (ProcessUtils.JoinArguments (argument)).ToArray ());
		}

		[TestMethod]
		public void JoinArguments_AdbShellCommandRoundTrips ()
		{
			// `AdbRunner.RunShellCommandAsync` passes an entire shell command as one argument.
			var args = new [] { "-s", "58230DLCR0013R", "shell", "echo \"remote=$(cat /data/local/tmp/x)\"" };
			Assert.AreSequenceEqual (args, SplitCommandLine (ProcessUtils.JoinArguments (args)).ToArray ());
		}

		/// <summary>
		/// Whitespace detection matches the BCL's <c>PasteArguments</c>, which uses
		/// <see cref="char.IsWhiteSpace(char)"/> rather than just space and tab. Quoting an
		/// argument is always safe, so erring towards quoting keeps the two implementations
		/// in agreement.
		/// </summary>
		[TestMethod]
		[DataRow ("a\rb")]
		[DataRow ("a\fb")]
		[DataRow ("a\nb")]
		[DataRow ("a\vb")]
		[DataRow ("a\u00a0b")]
		public void JoinArguments_AllWhitespaceIsQuoted (string argument)
		{
			var joined = ProcessUtils.JoinArguments (argument);
			Assert.AreEqual ($"\"{argument}\"", joined);
		}

		/// <summary>
		/// Minimal implementation of the <c>CommandLineToArgvW</c> parsing rules, used to verify
		/// that <see cref="ProcessUtils.JoinArguments"/> round-trips.
		/// </summary>
		static List<string> SplitCommandLine (string commandLine)
		{
			var results = new List<string> ();
			var current = new StringBuilder ();
			bool inQuotes = false, hasArgument = false;

			for (int i = 0; i < commandLine.Length; i++) {
				char c = commandLine [i];
				if (c == '\\') {
					int backslashes = 0;
					while (i < commandLine.Length && commandLine [i] == '\\') {
						backslashes++;
						i++;
					}
					if (i < commandLine.Length && commandLine [i] == '"') {
						current.Append ('\\', backslashes / 2);
						if (backslashes % 2 == 0) {
							inQuotes = !inQuotes;
						} else {
							current.Append ('"');
						}
						hasArgument = true;
					} else {
						current.Append ('\\', backslashes);
						i--;
					}
					continue;
				}
				if (c == '"') {
					inQuotes = !inQuotes;
					hasArgument = true;
					continue;
				}
				if (!inQuotes && (c == ' ' || c == '\t')) {
					if (hasArgument || current.Length > 0) {
						results.Add (current.ToString ());
						current.Clear ();
						hasArgument = false;
					}
					continue;
				}
				current.Append (c);
				hasArgument = true;
			}

			if (hasArgument || current.Length > 0) {
				results.Add (current.ToString ());
			}
			return results;
		}
	}
}
