using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

#if !NET5_0_OR_GREATER
using System.Runtime.InteropServices;
#endif

namespace Xamarin.Android.Tools
{
	public static class ProcessUtils
	{
		static readonly Lazy<string[]> ExecutableFileExtensions = new Lazy<string[]> (() => {
			var pathExt     = Environment.GetEnvironmentVariable (EnvironmentVariableNames.PathExt);
			var pathExts    = pathExt?.Split (new char [] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries) ?? new string [0];
			return pathExts;
		});

		/// Backward-compatible overload matching the original shipped API (without environmentVariables).
#pragma warning disable RS0027 // Public API with optional parameter(s) should have the most parameters amongst its public overloads
		public static Task<int> StartProcess (ProcessStartInfo psi, TextWriter? stdout, TextWriter? stderr, CancellationToken cancellationToken, Action<Process>? onStarted = null)
#pragma warning restore RS0027
		{
			return StartProcess (psi, stdout, stderr, cancellationToken, null, onStarted);
		}

		/// Convenience overload accepting environmentVariables without requiring onStarted.
		public static Task<int> StartProcess (ProcessStartInfo psi, TextWriter? stdout, TextWriter? stderr, CancellationToken cancellationToken, IDictionary<string, string>? environmentVariables)
		{
			return StartProcess (psi, stdout, stderr, cancellationToken, environmentVariables, null);
		}

		public static async Task<int> StartProcess (ProcessStartInfo psi, TextWriter? stdout, TextWriter? stderr, CancellationToken cancellationToken, IDictionary<string, string>? environmentVariables, Action<Process>? onStarted)
		{
			cancellationToken.ThrowIfCancellationRequested ();
			psi.UseShellExecute = false;
			psi.RedirectStandardOutput |= stdout != null;
			psi.RedirectStandardError |= stderr != null;

			if (environmentVariables != null) {
				foreach (var kvp in environmentVariables)
					psi.EnvironmentVariables[kvp.Key] = kvp.Value;
			}

			var process = new Process {
				StartInfo = psi,
				EnableRaisingEvents = true,
			};

			Task output = Task.FromResult (true);
			Task error = Task.FromResult (true);
			Task exit = WaitForExitAsync (process);
			var stopReading = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			using (process) {
				process.Start ();
				try {
					// Redirected streams without a writer must still be drained so the process cannot block.
					using (cancellationToken.Register (() => KillProcess (process))) {
						onStarted?.Invoke (process);

						if (psi.RedirectStandardOutput)
							output = ReadStreamAsync (process.StandardOutput, TextWriter.Synchronized (stdout ?? TextWriter.Null), stopReading.Task);

						if (psi.RedirectStandardError)
							error = ReadStreamAsync (process.StandardError, TextWriter.Synchronized (stderr ?? TextWriter.Null), stopReading.Task);

						// Observe a failed reader immediately rather than waiting for the still-running process.
						var pending = new List<Task> { output, error, exit };
						while (pending.Count > 0) {
							var completed = await Task.WhenAny (pending).ConfigureAwait (false);
							await completed.ConfigureAwait (false);
							pending.Remove (completed);
						}
					}
				} catch (Exception failure) {
					try {
						try {
							KillProcess (process);
							await exit.ConfigureAwait (false);
						} finally {
							stopReading.SetResult (true);
						}
						try {
							await Task.WhenAll (output, error).ConfigureAwait (false);
						} catch (Exception streamFailure) when (ReferenceEquals (streamFailure, failure)) {
							// The original reader failure is rethrown below.
						}
					} catch (Exception cleanupFailure) {
						throw new AggregateException (failure, cleanupFailure);
					}
					throw;
				}
				// If we invoke 'KillProcess' our output, error and exit tasks will all complete normally.
				// To protected against passing the user incomplete data we have to call
				// `cancellationToken.ThrowIfCancellationRequested ()` here.
				cancellationToken.ThrowIfCancellationRequested ();
				return process.ExitCode;
			}
		}

		static void KillProcess (Process p)
		{
			try {
				p.Kill ();
			} catch (InvalidOperationException) {
				// If the process has already exited this could happen
			}
		}

		static Task WaitForExitAsync (Process process)
		{
			var exitDone = new TaskCompletionSource<bool> ();
			process.Exited += (o, e) => exitDone.TrySetResult (true);
			return exitDone.Task;
		}

		static async Task ReadStreamAsync (StreamReader stream, TextWriter destination, Task stopReading)
		{
			using (stream) {
				var buffer = new char [4096];
				while (!stopReading.IsCompleted) {
					var readTask = stream.ReadAsync (buffer, 0, buffer.Length);
					if (!readTask.IsCompleted && await Task.WhenAny (readTask, stopReading).ConfigureAwait (false) == stopReading) {
						// On netstandard2.0 the read itself cannot be canceled; closing the reader
						// can fault it later. Don't wait for a descendant to close its pipe.
						_ = readTask.ContinueWith (t => _ = t.Exception, CancellationToken.None,
							TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
						break;
					}
					int read = await readTask.ConfigureAwait (false);
					if (read == 0 || stopReading.IsCompleted)
						break;
					destination.Write (buffer, 0, read);
				}
			}
		}

		/// <summary>
		/// Executes an Android Sdk tool and returns a result. The result is based on a function of the command output.
		/// </summary>
		public static async Task<TResult> ExecuteToolAsync<TResult> (string exe, Func<string, TResult> result, CancellationToken token, Action<Process>? onStarted = null)
		{
			using var log = new StringWriter ();
			using var error = new StringWriter ();
			var psi = new ProcessStartInfo (exe) {
				CreateNoWindow = true,
				RedirectStandardInput = onStarted != null,
			};

			int exitCode = await StartProcess (psi, log, error, token, null, onStarted).ConfigureAwait (false);
			if (exitCode == 0) {
#pragma warning disable CS8603 // A null converter has historically returned default(TResult).
				return result != null ? result (log.ToString ()) : default;
#pragma warning restore CS8603
			}

			var message = error.GetStringBuilder ().Length > 0 ? error.ToString () : log.ToString ();
			throw new InvalidOperationException (string.IsNullOrEmpty (message)
				? $"`{Path.GetFileName (exe)}` returned non-zero exit code"
				: $"{exitCode} : {message}");
		}

		internal static void Exec (ProcessStartInfo processStartInfo, DataReceivedEventHandler output, bool includeStderr = true)
		{
			processStartInfo.UseShellExecute         = false;
			processStartInfo.RedirectStandardInput   = false;
			processStartInfo.RedirectStandardOutput  = true;
			processStartInfo.RedirectStandardError   = true;
			processStartInfo.CreateNoWindow          = true;
			processStartInfo.WindowStyle             = ProcessWindowStyle.Hidden;

			var p = new Process () {
				StartInfo   = processStartInfo,
			};
			p.OutputDataReceived    += output;
			if (includeStderr) {
				p.ErrorDataReceived   += output;
			}

			using (p) {
				p.Start ();
				p.BeginOutputReadLine ();
				p.BeginErrorReadLine ();
				p.WaitForExit ();
			}
		}

		/// <summary>
		/// Creates a <see cref="ProcessStartInfo"/> with the given filename and arguments.
		/// On .NET 5+ uses <see cref="ProcessStartInfo.ArgumentList"/> to avoid shell-escaping issues;
		/// on older frameworks falls back to a single <see cref="ProcessStartInfo.Arguments"/> string
		/// built by <see cref="JoinArguments"/>.
		/// </summary>
		public static ProcessStartInfo CreateProcessStartInfo (string fileName, params string[] args)
		{
			var psi = new ProcessStartInfo {
				FileName = fileName,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
#if NET5_0_OR_GREATER
			foreach (var arg in args)
				psi.ArgumentList.Add (arg);
#else
			psi.Arguments = JoinArguments (args);
#endif
			return psi;
		}

		/// <summary>
		/// Joins <paramref name="args"/> into a single command line suitable for
		/// <see cref="ProcessStartInfo.Arguments"/>.
		/// </summary>
		/// <remarks>
		/// Implements the quoting rules understood by <c>CommandLineToArgvW</c>, which are also
		/// the rules .NET uses when it parses <see cref="ProcessStartInfo.Arguments"/> on Unix.
		/// A run of backslashes is only an escape sequence when it is immediately followed by a
		/// quote, so backslashes must *not* be doubled unconditionally: doing so turns
		/// <c>C:\dir\file.dll</c> into <c>C:\\dir\\file.dll</c>, which some tools (notably
		/// <c>adb push</c>) reject.
		/// </remarks>
		internal static string JoinArguments (params string?[] args)
		{
			var sb = new StringBuilder ();
			for (int i = 0; i < args.Length; i++) {
				if (i > 0)
					sb.Append (' ');
				AppendArgument (sb, args [i]);
			}
			return sb.ToString ();
		}

		static void AppendArgument (StringBuilder sb, string? argument)
		{
			if (argument is null || argument.Length == 0) {
				sb.Append ("\"\"");
				return;
			}

			if (ContainsNoWhitespaceOrQuotes (argument)) {
				sb.Append (argument);
				return;
			}

			sb.Append ('"');
			for (int i = 0; i < argument.Length; i++) {
				int backslashes = 0;
				while (i < argument.Length && argument [i] == '\\') {
					backslashes++;
					i++;
				}

				if (i == argument.Length) {
					// Trailing backslashes precede the closing quote, so they must be doubled
					// to avoid escaping it.
					sb.Append ('\\', backslashes * 2);
					break;
				}

				if (argument [i] == '"') {
					sb.Append ('\\', backslashes * 2 + 1).Append ('"');
				} else {
					sb.Append ('\\', backslashes).Append (argument [i]);
				}
			}
			sb.Append ('"');
		}

		static bool ContainsNoWhitespaceOrQuotes (string s)
		{
			for (int i = 0; i < s.Length; i++) {
				char c = s [i];
				if (char.IsWhiteSpace (c) || c == '"')
					return false;
			}
			return true;
		}

		/// <summary>
		/// Throws <see cref="InvalidOperationException"/> when <paramref name="exitCode"/> is non-zero.
		/// Includes stderr/stdout context in the message when available.
		/// </summary>
		internal static void ThrowIfFailed (int exitCode, string command, string? stderr = null, string? stdout = null)
		{
			if (exitCode == 0)
				return;

			throw new InvalidOperationException (FormatFailureMessage (exitCode, command, stderr, stdout));
		}

		internal static string FormatFailureMessage (int exitCode, string command, string? stderr, string? stdout)
		{
			var message = $"'{command}' failed with exit code {exitCode}.";

			if (stderr is { Length: > 0 })
				message += $" stderr:{Environment.NewLine}{stderr.Trim ()}";
			if (stdout is { Length: > 0 })
				message += $" stdout:{Environment.NewLine}{stdout.Trim ()}";

			return message;
		}

		/// <summary>
		/// Overload that accepts <see cref="StringWriter"/> directly so callers don't need to call ToString().
		/// </summary>
		internal static void ThrowIfFailed (int exitCode, string command, StringWriter? stderr = null, StringWriter? stdout = null)
		{
			ThrowIfFailed (exitCode, command, stderr?.ToString (), stdout?.ToString ());
		}

		/// <summary>
		/// Searches for a cmdline-tools binary in the SDK.
		/// Selects cmdline-tools/latest first, then the highest installed revision reported
		/// by source.properties, with deterministic directory-name fallback when metadata is unavailable.
		/// Legacy tools/bin installations are not supported.
		/// </summary>
		/// <param name="sdkPath">Root path to the Android SDK.</param>
		/// <param name="toolName">Tool binary name without extension (e.g., "avdmanager").</param>
		/// <param name="extension">File extension including the dot (e.g., ".bat") or empty string for no extension.</param>
		/// <param name="logger">Optional logger for diagnostic messages.</param>
		internal static string? FindCmdlineTool (string sdkPath, string toolName, string extension, Action<TraceLevel, string>? logger = null)
		{
			return CommandLineToolsResolver.Find (
				sdkPath,
				toolName,
				extension,
				logger: logger)?.Path;
		}

		internal static IEnumerable<string> FindExecutablesInPath (string executable, IDictionary<string, string>? environmentVariables = null, string? workingDirectory = null)
		{
			var path        = GetEnvironmentVariable (EnvironmentVariableNames.Path, environmentVariables) ?? "";
			var pathDirs    = path.Split (new char[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries);

			foreach (var dir in pathDirs) {
				foreach (var exe in FindExecutablesInDirectory (dir, executable, environmentVariables, workingDirectory)) {
					yield return exe;
				}
			}
		}

		internal static IEnumerable<string> FindExecutablesInDirectory (string dir, string executable, IDictionary<string, string>? environmentVariables = null, string? workingDirectory = null)
		{
			var directory = ResolvePath (dir, workingDirectory);
			if (directory == null || !Directory.Exists (directory))
				yield break;
			foreach (var exe in ExecutableFiles (executable, environmentVariables)) {
				string exePath;
				try {
					exePath = Path.Combine (directory, exe);
				} catch (ArgumentException) {
					continue;
				}
				if (File.Exists (exePath))
					yield return exePath;
			}
		}

		internal static string? ResolvePath (string path, string? workingDirectory)
		{
			if (workingDirectory == null)
				return path;
			var baseRoot = Path.GetPathRoot (workingDirectory);
			if (string.IsNullOrEmpty (baseRoot) || (OS.IsWindows && baseRoot.Length < 3))
				throw new ArgumentException ("The working directory must be an absolute path.", nameof (workingDirectory));
			if (path.Length == 0 || (OS.IsWindows && string.IsNullOrWhiteSpace (path)) || path.IndexOfAny (Path.GetInvalidPathChars ()) >= 0)
				return null;
			try {
				if (OS.IsWindows) {
					var root = Path.GetPathRoot (path);
					if (root?.Length == 1) {
						path = Path.Combine (baseRoot, path.Substring (1));
					} else if (root?.Length == 2 && root [1] == ':') {
						// Drive-relative paths use the project's directory on the same drive.
						path = string.Equals (root, baseRoot.Substring (0, 2), StringComparison.OrdinalIgnoreCase)
							? path.Substring (2)
							: root + Path.DirectorySeparatorChar + path.Substring (2);
					}
				}
				return Path.GetFullPath (Path.Combine (workingDirectory, path));
			} catch (ArgumentException) {
				return null;
			} catch (NotSupportedException) {
				return null;
			} catch (PathTooLongException) {
				return null;
			}
		}

		internal static string? GetEnvironmentVariable (string name, IDictionary<string, string>? environmentVariables)
		{
			if (environmentVariables == null)
				return Environment.GetEnvironmentVariable (name);
			if (environmentVariables.TryGetValue (name, out var value))
				return value;
			if (OS.IsWindows)
				foreach (var pair in environmentVariables)
					if (string.Equals (pair.Key, name, StringComparison.OrdinalIgnoreCase))
						return pair.Value;
			return null;
		}

		internal static string? GetUnixHome (IDictionary<string, string>? environmentVariables)
			=> environmentVariables == null
				? Environment.GetFolderPath (Environment.SpecialFolder.UserProfile)
				: GetEnvironmentVariable ("HOME", environmentVariables);

		internal static IEnumerable<string> ExecutableFiles (string executable, IDictionary<string, string>? environmentVariables = null)
		{
			var extensions = environmentVariables == null ? ExecutableFileExtensions.Value :
				GetEnvironmentVariable (EnvironmentVariableNames.PathExt, environmentVariables)?.Split (new [] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries);
			if (extensions == null || extensions.Length == 0) {
				yield return executable;
				yield break;
			}

			foreach (var ext in extensions)
				yield return Path.ChangeExtension (executable, ext);
			yield return executable;
		}

		/// <summary>Checks if running as Administrator (Windows) or root (macOS/Linux).</summary>
		public static bool IsElevated ()
		{
#if NET5_0_OR_GREATER
			return Environment.IsPrivilegedProcess;
#else
			if (OS.IsWindows)
				return IsUserAnAdmin ();
			return geteuid () == 0;
#endif
		}

#if !NET5_0_OR_GREATER
		[DllImport ("shell32.dll")]
		[return: MarshalAs (UnmanagedType.Bool)]
		static safe extern bool IsUserAnAdmin ();

		[DllImport ("libc", SetLastError = true)]
		static safe extern uint geteuid ();
#endif
	}
}
