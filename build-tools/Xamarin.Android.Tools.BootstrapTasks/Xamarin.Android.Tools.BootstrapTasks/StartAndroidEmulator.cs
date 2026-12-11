using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

using Xamarin.Android.BuildTools.PrepTasks;

namespace Xamarin.Android.Tools.BootstrapTasks
{
	public class StartAndroidEmulator : Task
	{
		[Output]
		public                  string          AdbTarget       {get; set;}

		[Output]
		public                  int             EmulatorProcessId       {get; set;}

		/// <summary>
		/// Specifies $ANDROID_HOME and $ANDROID_SDK_ROOT. This is the path to the Android SDK.
		/// </summary>
		[Required]
		public                  string          AndroidSdkDirectory     {get; set;}

		/// <summary>
		/// Specifies $ANDROID_PREFS_ROOT. This is not the path to the Android SDK, but a root folder that contains the `.android` folder.
		/// </summary>
		[Required]
		public                  string          AvdManagerHome  {get; set;}
		public                  string          Port            {get; set;}
		public                  string          ImageName       {get; set;} = "XamarinAndroidTestRunner64";
		public                  string          Arguments       {get; set;}
		public                  string          ToolPath        {get; set;}
		public                  string          ToolExe         {get; set;}
		public                  string          LogcatFile      {get; set;}
		public                  int             MaxRetries      {get; set;} = 3;

		public override bool Execute ()
		{
			string emulatorPath = GetEmulatorPath ();
			if (string.IsNullOrEmpty (emulatorPath)) {
				return false;
			}

			bool ranSuccessfully = false;
			int attempt = 0;

			while (attempt < MaxRetries && !ranSuccessfully) {
				attempt++;
				if (attempt > 1) {
					Log.LogMessage (MessageImportance.High, $"Retrying emulator start (attempt {attempt} of {MaxRetries})...");
					// Wait a bit before retrying
					Thread.Sleep (2000);
				}

				ranSuccessfully = Run (emulatorPath, out bool shouldRetry);

				if (!ranSuccessfully && shouldRetry && attempt < MaxRetries) {
					Log.LogMessage (MessageImportance.High, $"Emulator failed to start due to transient error. Will retry...");
					continue;
				}

				if (!ranSuccessfully && !shouldRetry) {
					// Non-retryable error, break immediately
					break;
				}
			}

			if (!string.IsNullOrEmpty (Port)) {
				AdbTarget   = $"-s emulator-{Port}";
			}

			return ranSuccessfully && !Log.HasLoggedErrors;
		}

		string GetEmulatorPath ()
		{
			if (string.IsNullOrEmpty (ToolExe))
				ToolExe = "emulator";

			var dirs = string.IsNullOrEmpty (ToolPath)
				? null
				: new [] { ToolPath };
			string filename;
			var path = PathToolTask.GetProgramLocation (ToolExe, out filename, dirs);
			if (path == null) {
				Log.LogError ($"Could not find `emulator`. Please set the `{nameof (StartAndroidEmulator)}.{nameof (ToolExe)}` property appropriately.");
				return null;
			}
			return path;
		}

		bool Run (string emulator, out bool shouldRetry)
		{
			shouldRetry = false;

			if (emulator == null)
				return false;

			var port = string.IsNullOrEmpty (Port) ? "" : $"-port {Port}";
			var arguments = $"{Arguments ?? ""} -verbose -detect-image-hang -logcat-output \"{LogcatFile}\" -no-audio -no-snapshot -cache-size 512 -timezone \"Etc/UTC\" {port} -avd {ImageName}";
			Log.LogMessage ($"Tool {emulator} execution started with arguments: {arguments}");
			var psi = new ProcessStartInfo () {
				FileName                = emulator,
				Arguments               = arguments,
				UseShellExecute         = false,
				CreateNoWindow          = true,
				RedirectStandardOutput  = true,
				RedirectStandardError   = true,
				WindowStyle             = ProcessWindowStyle.Hidden,
			};

			Log.LogMessage (MessageImportance.Low, $"Environment variables being passed to the tool:");
			var p = new Process () {
				StartInfo = psi,
			};
			psi.EnvironmentVariables ["ANDROID_HOME"]       = AndroidSdkDirectory;
			psi.EnvironmentVariables ["ANDROID_PREFS_ROOT"] = AvdManagerHome;
			psi.EnvironmentVariables ["ANDROID_SDK_ROOT"]   = AndroidSdkDirectory;
			Log.LogMessage (MessageImportance.Low, $"\tANDROID_HOME=\"{psi.EnvironmentVariables ["ANDROID_HOME"]}\"");
			Log.LogMessage (MessageImportance.Low, $"\tANDROID_PREFS_ROOT=\"{psi.EnvironmentVariables ["ANDROID_PREFS_ROOT"]}\"");
			Log.LogMessage (MessageImportance.Low, $"\tANDROID_SDK_ROOT=\"{psi.EnvironmentVariables ["ANDROID_SDK_ROOT"]}\"");

			// A task host exits after startup. On Unix, a supervising shell redirects
			// emulator output to files and waits for the emulator, so its output and
			// eventual exit status (e.g. a crash mid-test-run) are recorded after that exit.
			bool logToFiles = !OperatingSystem.IsWindows () && !string.IsNullOrEmpty (LogcatFile);
			string hostLogBase = Path.GetFullPath (LogcatFile + $".{Guid.NewGuid ():N}");
			string stdoutFile = hostLogBase + ".stdout.log";
			string stderrFile = hostLogBase + ".stderr.log";
			string processLogFile = hostLogBase + ".process.log";
			string pidFile = hostLogBase + ".pid";
			if (logToFiles) {
				Directory.CreateDirectory (Path.GetDirectoryName (stdoutFile));
				File.WriteAllText (stdoutFile, "");
				File.WriteAllText (stderrFile, "");
				psi.FileName = "/bin/sh";
				var command = new CommandLineBuilder ();
				command.AppendSwitchIfNotNull ("", new [] {
					"-c", SupervisorScript,
					"emulator", emulator,
				}, " ");
				psi.Arguments = command + " " + arguments;
				psi.EnvironmentVariables ["ANDROID_EMULATOR_STDOUT"] = stdoutFile;
				psi.EnvironmentVariables ["ANDROID_EMULATOR_STDERR"] = stderrFile;
				psi.EnvironmentVariables ["ANDROID_EMULATOR_PROCESS_LOG"] = processLogFile;
				psi.EnvironmentVariables ["ANDROID_EMULATOR_PID_FILE"] = pidFile;
				psi.RedirectStandardOutput = false;
				psi.RedirectStandardError = false;
			}

			var sawError        = new AutoResetEvent (false);
			bool isRetryableError = false;

			void OnOutput (string line) {
				Log.LogMessage (MessageImportance.Low, $"[emulator stdout] {line}");
				if (string.IsNullOrWhiteSpace (line))
					return;
				if (line.StartsWith ("Hax ram_size", StringComparison.Ordinal) &&
						line.EndsWith (" 0x0", StringComparison.Ordinal)) {
					Log.LogError ("Emulator failed to start: ram_size is 0MB! Please re-install HAXM.");
					sawError.Set ();
				}
				if (line.IndexOf ("ERROR:", StringComparison.Ordinal) >= 0) {
					Log.LogError ($"Emulator failed to start: {line}");
					sawError.Set ();
				}
			}
			void OnError (string line) {
				Log.LogMessage (MessageImportance.Low, $"[emulator stderr] {line}");
				if (string.IsNullOrWhiteSpace (line))
					return;
				if (line.IndexOf ("failed to initialize WHPX", StringComparison.OrdinalIgnoreCase) >= 0 ||
						line.IndexOf ("failed to initialize HAX", StringComparison.OrdinalIgnoreCase) >= 0 ||
						line.StartsWith ("Unknown hax vcpu return", StringComparison.Ordinal) ||
						line.Contains ("Internal error")) {
					Log.LogWarning ($"Emulator failed to start: {line}");
					isRetryableError = true;
					sawError.Set ();
					return;
				}
				if (line.StartsWith ("Failed to sync", StringComparison.Ordinal)) {
					Log.LogError ($"Emulator failed to start: {line}");
					Log.LogError ($"Do you have another VM running on the machine? If so, please try exiting the VM and try again.");
					sawError.Set ();
				}
				// The following may not be fatal:
				// [emulator stderr] eglMakeCurrent failed in binding subwindow!
				if (line.IndexOf ("ERROR:", StringComparison.Ordinal) >= 0 ||
						(line.IndexOf (" failed ", StringComparison.Ordinal) >= 0 && line.IndexOf ("eglMakeCurrent", StringComparison.Ordinal) == -1)) {
					Log.LogError ($"Emulator failed to start: {line}");
					sawError.Set ();
				}
			}
			DataReceivedEventHandler output = (o, e) => OnOutput (e.Data);
			DataReceivedEventHandler error = (o, e) => OnError (e.Data);

			if (!logToFiles) {
				p.OutputDataReceived  += output;
				p.ErrorDataReceived   += error;
			}

			try {
				p.Start ();
				EmulatorProcessId = p.Id;
				if (!logToFiles) {
					p.BeginOutputReadLine ();
					p.BeginErrorReadLine ();
				}

				const int Timeout = 20*1000;
				int i;
				if (logToFiles) {
					File.AppendAllText (processLogFile, $"{DateTime.UtcNow:O} supervisor pid={p.Id} executable={emulator} arguments={arguments}\nstdout={stdoutFile}\nstderr={stderrFile}\n");
					using var stdout = new StreamReader (File.Open (stdoutFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
					using var stderr = new StreamReader (File.Open (stderrFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
					string stdoutLine = "";
					string stderrLine = "";
					bool haveEmulatorPid = false;
					var stopwatch = Stopwatch.StartNew ();
					i = WaitHandle.WaitTimeout;
					while (stopwatch.ElapsedMilliseconds < Timeout) {
						if (!haveEmulatorPid)
							haveEmulatorPid = TryReadEmulatorPid (pidFile);
						ReadOutput (stdout, ref stdoutLine, OnOutput);
						ReadOutput (stderr, ref stderrLine, OnError);
						bool exited = p.HasExited;
						if (exited) {
							ReadOutput (stdout, ref stdoutLine, OnOutput, flush: true);
							ReadOutput (stderr, ref stderrLine, OnError, flush: true);
						}
						if (sawError.WaitOne (exited ? 0 : 100)) {
							i = 0;
							break;
						}
						if (exited) {
							if (p.ExitCode != 0) {
								Log.LogError ($"Emulator exited during startup with code {p.ExitCode}. See {stdoutFile}, {stderrFile} and {processLogFile}.");
								return false;
							}
							break;
						}
					}
				} else {
					i = WaitHandle.WaitAny (new[]{sawError}, millisecondsTimeout: Timeout);
				}
				if (i == 0 || Log.HasLoggedErrors) {
					if (!p.HasExited) {
						if (logToFiles) {
							File.AppendAllText (processLogFile, $"{DateTime.UtcNow:O} terminating emulator pid={EmulatorProcessId} after startup error\n");
							p.Kill (entireProcessTree: true);
						} else {
							p.Kill ();
						}
					}
					shouldRetry = isRetryableError;
					return false;
				}
				if (logToFiles)
					File.AppendAllText (processLogFile, $"{DateTime.UtcNow:O} startup check finished; emulator pid={EmulatorProcessId}; exited={p.HasExited}\n");
			} finally {
				if (!logToFiles) {
					p.CancelOutputRead ();
					p.CancelErrorRead ();
					p.OutputDataReceived  -= output;
					p.ErrorDataReceived   -= error;
				}
			}
			return true;
		}

		static void ReadOutput (StreamReader reader, ref string pending, Action<string> handler, bool flush = false)
		{
			pending += reader.ReadToEnd ();
			int newline;
			while ((newline = pending.IndexOf ('\n')) >= 0) {
				handler (pending.Substring (0, newline).TrimEnd ('\r'));
				pending = pending.Substring (newline + 1);
			}
			if (flush && pending.Length > 0) {
				handler (pending.TrimEnd ('\r'));
				pending = "";
			}
		}

		bool TryReadEmulatorPid (string pidFile)
		{
			if (!File.Exists (pidFile) || !int.TryParse (File.ReadAllText (pidFile).Trim (), out int pid) || pid <= 0)
				return false;
			// Stop the emulator itself, so the supervising shell can record its exit status.
			EmulatorProcessId = pid;
			return true;
		}

		// Detach stdio before waiting so the supervisor can outlive the task host.
		const string SupervisorScript = """
			exec < /dev/null > /dev/null 2>&1
			"$@" > "$ANDROID_EMULATOR_STDOUT" 2> "$ANDROID_EMULATOR_STDERR" &
			child=$!
			echo "$child" > "$ANDROID_EMULATOR_PID_FILE"
			wait "$child"
			status=$?
			echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) emulator pid=$child exited status=$status (128+N means killed by signal N)" >> "$ANDROID_EMULATOR_PROCESS_LOG"
			exit "$status"
			""";
	}
}
