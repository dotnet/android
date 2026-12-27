#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Build.Framework;
using Xamarin.Android.Tools;
using Microsoft.Android.Build.Tasks;

namespace Xamarin.Android.Tasks {
	[MSBuildMultiThreadableTask]
	public class DetectIfAppWasUninstalled : MultithreadedAndroidTask, ICancelableTask {

		const string FindFastDeployFilesScript = """
			if [ ! -d files/.__override__ ]; then exit 0; fi;
			find files/.__override__ ! -type d -print 2>/dev/null || exit 1
			""";

		// Arguments: package name, optional user ID, and whether the APK embeds assemblies.
		const string DetectAppStateScript = $$"""
			detect_app_state () {
				if [ -n "$2" ]; then
					packages=$(pm list packages --user "$2") || return 4;
				else
					packages=$(pm list packages) || return 4;
				fi;
				if ! printf '%s\n' "$packages" | grep -Fxq "package:$1"; then return 1; fi;
				if [ "$3" = true ]; then return 0; fi;

				if [ -n "$2" ]; then
					files=$(run-as "$1" --user "$2" sh -c '{{FindFastDeployFilesScript}}');
				else
					files=$(run-as "$1" sh -c '{{FindFastDeployFilesScript}}');
				fi;
				if [ $? -ne 0 ]; then return 3; fi;
				if [ -z "$files" ]; then return 2; fi;
				return 0;
			};
			detect_app_state "$@";
			status=$?;
			printf '%d\n' "$status";
			""";

		// Keep the adb command on one line, regardless of the source file's line endings.
		static readonly string QuotedDetectAppStateScript = QuoteShellArgument (string.Join (" ",
			DetectAppStateScript.Split (['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select (line => line.Trim ())));

		enum AppDetectionResult {
			Installed = 0,
			NotInstalled = 1,
			FastDeployFilesMissing = 2,
			FastDeployProbeFailed = 3,
			PackageQueryFailed = 4,
		}

		static string QuoteShellArgument (string value) => "'" + value.Replace ("'", "'\"'\"'") + "'";

		readonly CancellationTokenSource tcs = new CancellationTokenSource ();
		public override string TaskPrefix => "DIAWI";

		[Output]
		public string? AdbTarget { get; set; }
		public string? AdbToolPath { get; set; }
		public string? AdbToolExe { get; set; }

		[Required]
		public string PackageName { get; set; } = "";

		[Required]
		public string UploadFlagFile { get; set; } = "";

		public string? UserID { get; set; }

		public bool EmbedAssembliesIntoApk { get; set; }

		public CancellationToken Token { get { return tcs.Token; } }

		internal const string GetPackagesAsyncKey = nameof (DetectIfAppWasUninstalled) + ".QueryPackages";

		public void Cancel ()
		{
			tcs.Cancel ();
		}

		public override bool RunTask ()
		{
			AdbDeviceInfo device;
			try {
				device = AndroidHelper.ParseTarget (AdbTarget, Log, logErrors: false, engine4: BuildEngine4,
					adbToolPath: AdbToolPath, adbToolExe: AdbToolExe, taskEnvironment: TaskEnvironment, cancellationToken: Token);
			} catch (OperationCanceledException) when (Token.IsCancellationRequested) {
				// Cancellation is not a build error.
				return !Log.HasLoggedErrors;
			}
			if (device == null) {
				Log.LogDebugMessage ($"No device found: {nameof (AdbTarget)}=\"{AdbTarget}\"");
				return true;
			}
			Log.LogDebugMessage ($"Found device: {device.Serial}");
			AdbTarget = $"-s {device.Serial}";
			var flagFilePath = TaskEnvironment.GetAbsolutePath (UploadFlagFile);
			var runner = AndroidHelper.CreateAdbRunner (AdbToolPath, AdbToolExe, TaskEnvironment);
			var task = QueryPackages (runner, device.Serial, flagFilePath);
			BuildEngine4.RegisterTaskObjectAssemblyLocal (
				(GetPackagesAsyncKey, TaskEnvironment.ProjectDirectory),
				task,
				RegisteredTaskObjectLifetime.Build,
				allowEarlyCollection: false);
			return !Log.HasLoggedErrors;
		}

		async System.Threading.Tasks.Task<Exception?> QueryPackages (AdbRunner runner, string serial, AbsolutePath uploadFlagFile)
		{
			// Log from the waiter; this query can outlive Execute.
			try {
				string command = $"sh -c {QuotedDetectAppStateScript} sh {QuoteShellArgument (PackageName)} {QuoteShellArgument (UserID ?? "")} {QuoteShellArgument (EmbedAssembliesIntoApk ? "true" : "false")}";
				var output = await runner.ExecuteShellCommandAsync (serial, command, [], tcs.Token).ConfigureAwait (false);
				if (!int.TryParse (output, NumberStyles.None, CultureInfo.InvariantCulture, out int result))
					return new InvalidOperationException ($"Unexpected app detection result: {output}");
				switch ((AppDetectionResult) result) {
					case AppDetectionResult.NotInstalled:
					case AppDetectionResult.FastDeployFilesMissing:
						File.Delete (uploadFlagFile);
						return null;
					case AppDetectionResult.Installed:
						return null;
					case AppDetectionResult.FastDeployProbeFailed:
						return new InvalidOperationException ("The FastDeploy files could not be checked.");
					case AppDetectionResult.PackageQueryFailed:
						return new InvalidOperationException ("The package list could not be queried.");
					default:
						return new InvalidOperationException ($"Unexpected app detection result: {result}");
				}
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				return ex;
			}
		}
	}
}
