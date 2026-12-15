using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Xamarin.Android.Tasks;
using Properties = Xamarin.Android.Tasks.Properties;

namespace Microsoft.Android.Tasks;

[MSBuildMultiThreadableTask]
public class RunAndroidGradle : MultithreadedAndroidTask, ICancelableTask
{
	readonly CancellationTokenSource cancellation = new ();

	public override string TaskPrefix => "RAG";

	[Required]
	public string WrapperPath { get; set; } = "";

	[Required]
	public string ProjectDirectory { get; set; } = "";

	[Required]
	public string OutputPath { get; set; } = "";

	[Required]
	public string GradleTask { get; set; } = "";

	public string? InitScript { get; set; }
	public string? DependencyInitScript { get; set; }
	public string? AndroidSdkDirectory { get; set; }
	public string? JavaSdkDirectory { get; set; }
	public string? DefaultNamespace { get; set; }
	public string? CompileSdk { get; set; }
	public string? MinSdk { get; set; }
	public string? SyntheticModule { get; set; }

	/// <summary>
	/// When set, a successful Gradle run writes this file with the .aar and .apk files
	/// that Gradle produced under OutputPath. See ResolveAndroidGradleOutputs.
	/// </summary>
	public string? ResultsFile { get; set; }
	public bool Daemon { get; set; } = true;

	/// <summary>
	/// Use the SDK init script to export the runtime dependencies for the selected Android variants.
	/// The dependency manifest is separate from ResultsFile and is not consumed by this task.
	/// </summary>
	public bool ResolveDependencies { get; set; }

	public void Cancel () => cancellation.Cancel ();

	public override bool RunTask ()
	{
		var start = TaskEnvironment.GetProcessStartInfo ();
		start.WorkingDirectory = TaskEnvironment.GetAbsolutePath (ProjectDirectory);
		start.Environment.Clear ();
		foreach (var pair in TaskEnvironment.GetEnvironmentVariables ()) {
			start.Environment [pair.Key] = pair.Value;
		}
		if (!string.IsNullOrEmpty (AndroidSdkDirectory)) {
			start.Environment ["ANDROID_HOME"] = TaskEnvironment.GetAbsolutePath (AndroidSdkDirectory);
		}
		if (!string.IsNullOrEmpty (JavaSdkDirectory)) {
			start.Environment ["JAVA_HOME"] = TaskEnvironment.GetAbsolutePath (JavaSdkDirectory);
		}
		string output = Path.TrimEndingDirectorySeparator (TaskEnvironment.GetAbsolutePath (OutputPath).GetCanonicalForm ().Value);
		string task = GradleTask;
		string? dependencyManifest = null;
		if (ResolveDependencies) {
			Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (output));
			dependencyManifest = Path.Combine (output, "net-android-gradle.dependencies.json");
			File.Delete (dependencyManifest);
			// Use a qualified task name so a root build does not select tasks in other modules.
			int separator = GradleTask.LastIndexOf (':');
			string module = separator < 0 ? "" : GradleTask.Substring (0, separator);
			task = $"{(module.Length > 0 && module [0] != ':' ? ":" : "")}{module}:netAndroidBuild";
		}
		var arguments = new List<string> {
			task, "--project-cache-dir", Path.Combine (output, ".gradle"),
			"--console=plain", Daemon ? "--daemon" : "--no-daemon",
		};
		if (!string.IsNullOrEmpty (InitScript)) {
			arguments.AddRange (["--init-script", TaskEnvironment.GetAbsolutePath (InitScript)]);
			arguments.Add ("-PnetAndroidBuildDirOverride=" + Path.Combine (output, "."));
			AddProperty ("netAndroidDefaultNamespace", DefaultNamespace);
			AddProperty ("netAndroidCompileSdk", CompileSdk);
			AddProperty ("netAndroidMinSdk", MinSdk);
			AddProperty ("netAndroidSyntheticModule", SyntheticModule);
		}
		if (ResolveDependencies && DependencyInitScript is { Length: > 0 } dependencyInitScript &&
				!string.Equals (TaskEnvironment.GetAbsolutePath (InitScript ?? ""), TaskEnvironment.GetAbsolutePath (dependencyInitScript), StringComparison.OrdinalIgnoreCase)) {
			arguments.AddRange (["--init-script", TaskEnvironment.GetAbsolutePath (dependencyInitScript)]);
		}
		if (ResolveDependencies) {
			AddProperty ("netAndroidAssembleTask", GradleTask);
			AddProperty ("netAndroidDependencyManifest", dependencyManifest);
		}
		string wrapper = TaskEnvironment.GetAbsolutePath (WrapperPath);
		if (OperatingSystem.IsWindows ()) {
			start.FileName = TaskEnvironment.GetEnvironmentVariable ("ComSpec") ??
				throw new InvalidOperationException ("ComSpec is not set.");
			// Expand environment variables once, with delayed expansion disabled. Literal %, ! and
			// shell operators in paths must not become commands or environment references.
			var all = new [] { wrapper }.Concat (arguments).ToArray ();
			for (int i = 0; i < all.Length; i++) {
				if (all [i].Contains ('"') || all [i].Contains ('\r') || all [i].Contains ('\n')) {
					throw new ArgumentException ("Gradle arguments cannot contain quotes or newlines.");
				}
				start.Environment [$"NET_ANDROID_GRADLE_ARG_{i}"] = all [i];
			}
			start.Arguments = "/d /s /v:off /c \"" +
				string.Join (" ", Enumerable.Range (0, all.Length).Select (i => $"\"%NET_ANDROID_GRADLE_ARG_{i}%\"")) + "\"";
		} else {
			start.FileName = wrapper;
			foreach (string argument in arguments) {
				start.ArgumentList.Add (argument);
			}
		}
		start.UseShellExecute = false;
		start.CreateNoWindow = true;
		start.RedirectStandardInput = true;
		start.RedirectStandardOutput = true;
		start.RedirectStandardError = true;
		var engine = BuildEngine as IBuildEngine3;
		engine?.Yield ();
		try {
			using var process = new Process { StartInfo = start };
			process.Start ();
			process.StandardInput.Close ();
			var stdout = process.StandardOutput.ReadToEndAsync ();
			var stderr = process.StandardError.ReadToEndAsync ();
			using var registration = cancellation.Token.Register (() => {
				try {
					process.Kill (entireProcessTree: true);
				} catch (InvalidOperationException) {
					// The wrapper has already exited.
				}
			});
			process.WaitForExit ();
			string text = stdout.GetAwaiter ().GetResult ();
			string error = stderr.GetAwaiter ().GetResult ();
			// Log on the task thread, not from pipe-reader callbacks.
			Log.LogMessage (MessageImportance.Low, "{0}", text);
			if (error.Length != 0) {
				Log.LogMessage (MessageImportance.Normal, "{0}", error);
			}
			if (process.ExitCode != 0) {
				Log.LogCodedError ("XAGRDL1001", Properties.Resources.XAGRDL1001, task, process.ExitCode);
			} else if (!string.IsNullOrEmpty (ResultsFile)) {
				ResolveAndroidGradleOutputs.Write (ResultsFile, output, TaskEnvironment);
			}
			return !Log.HasLoggedErrors;
		} finally {
			engine?.Reacquire ();
		}

		void AddProperty (string name, string? value)
		{
			if (!string.IsNullOrEmpty (value)) {
				arguments.Add ($"-P{name}={value}");
			}
		}
	}
}
