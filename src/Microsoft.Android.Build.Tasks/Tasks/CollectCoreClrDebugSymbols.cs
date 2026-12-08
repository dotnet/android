#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using ELFSharp.ELF;
using ELFSharp.ELF.Sections;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Properties = Xamarin.Android.Tasks.Properties;

namespace Microsoft.Android.Tasks;

[MSBuildMultiThreadableTask]
public sealed class CollectCoreClrDebugSymbols : MultithreadedAndroidTask, ICancelableTask
{
	readonly CancellationTokenSource cancellation = new ();

	public override string TaskPrefix => "CCDS";

	[Required]
	public ITaskItem [] NativeFiles { get; set; } = [];

	[Required]
	public ITaskItem [] FrameworkNativeLibraries { get; set; } = [];

	[Required]
	public string IntermediateOutputPath { get; set; } = "";

	public string? DotNetHostPath { get; set; }

	public string? NetCoreRoot { get; set; }

	[Output]
	public ITaskItem [] MetadataFiles { get; set; } = [];

	public void Cancel () => cancellation.Cancel ();

	public override bool RunTask ()
	{
		var metadata = new List<ITaskItem> ();
		var downloads = new Dictionary<string, List<(string Library, string Symbols, byte [] BuildId)>> (StringComparer.Ordinal);
		foreach (var file in NativeFiles) {
			var archivePath = file.GetMetadata ("ArchivePath").Split ('/');
			if (archivePath.Length != 3 || archivePath [0] != "lib")
				continue;
			var abi = archivePath [1];
			var name = archivePath [2];
			if (name is not ("libcoreclr.so" or "libclrjit.so" or "libmonodroid.so"))
				continue;

			var library = TaskEnvironment.GetAbsolutePath (file.ItemSpec).Value;
			var buildId = GetBuildId (library);
			if (buildId is null)
				return ReportError (library, "The native library has no readable ELF build ID.");

			if (name == "libmonodroid.so") {
				var host = FrameworkNativeLibraries.FirstOrDefault (item =>
					item.GetMetadata ("ArchiveFileName") == name && AndroidRidAbiHelper.GetNativeLibraryAbi (item, TaskEnvironment) == abi);
				if (host is null)
					return ReportError (library, "The .NET for Android host library was not found in the SDK.");

				var original = TaskEnvironment.GetAbsolutePath (host.ItemSpec).Value;
				var symbols = Path.Combine (Path.GetDirectoryName (original) ?? "", "symbols", Path.GetFileName (original) + ".debug");
				if (!Matches (symbols, buildId))
					return ReportError (library, $"'{symbols}' is missing matching ELF debug information.");
				AddMetadata (abi, name, symbols);
			} else {
				var symbols = TaskEnvironment.GetAbsolutePath (Path.Combine (IntermediateOutputPath, "native-debug-symbols", abi, name + ".dbg")).Value;
				if (!Matches (symbols, buildId)) {
					if (!downloads.TryGetValue (abi, out var pending)) {
						pending = [];
						downloads.Add (abi, pending);
					}
					pending.Add ((library, symbols, buildId));
				}
				AddMetadata (abi, name, symbols);
			}
		}

		foreach (var (abi, pending) in downloads) {
			var output = Path.GetDirectoryName (pending [0].Symbols) ?? throw new InvalidOperationException ("Missing symbol output directory.");
			Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (output));
			var arguments = new List<string> {
				"tool", "run", "dotnet-symbol", "--allow-roll-forward", "--", "--symbols", "--overwrite", "--output", output,
			};
			arguments.AddRange (pending.Select (item => item.Library));
			try {
				if (!DownloadSymbols (abi, arguments))
					return false;
			} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
				return !Log.HasLoggedErrors;
			}

			foreach (var (library, symbols, buildId) in pending) {
				if (!Matches (symbols, buildId))
					return ReportError (library, $"dotnet-symbol did not provide '{symbols}' with matching ELF debug information.");
			}
		}

		MetadataFiles = metadata.ToArray ();
		return true;

		void AddMetadata (string abi, string libraryName, string symbolPath)
		{
			metadata.Add (new TaskItem ($"com.android.tools.build.debugsymbols/{abi}/{libraryName}.dbg:{symbolPath}"));
		}
	}

	bool DownloadSymbols (string abi, List<string> arguments)
	{
		var startInfo = TaskEnvironment.GetProcessStartInfo ();
		string? dotnetHostPath = DotNetHostPath;
		if (string.IsNullOrEmpty (dotnetHostPath) && !string.IsNullOrEmpty (NetCoreRoot)) {
			string hostName = OperatingSystem.IsWindows () ? "dotnet.exe" : "dotnet";
			string candidate = Path.Combine (NetCoreRoot, hostName);
			if (File.Exists (TaskEnvironment.GetAbsolutePath (candidate)))
				dotnetHostPath = TaskEnvironment.GetAbsolutePath (candidate).Value;
		}
		startInfo.FileName = string.IsNullOrEmpty (dotnetHostPath) ? "dotnet" : dotnetHostPath;
		startInfo.RedirectStandardError = true;
		startInfo.RedirectStandardOutput = true;
		foreach (string argument in arguments)
			startInfo.ArgumentList.Add (argument);

		var engine = BuildEngine as IBuildEngine3;
		engine?.Yield ();
		try {
			var result = Process.RunAndCaptureTextAsync (startInfo, cancellation.Token).GetAwaiter ().GetResult ();
			if (result.ExitStatus.ExitCode != 0)
				return ReportError (abi, $"{result.StandardOutput}{result.StandardError}".Trim ());
			Log.LogMessage (MessageImportance.Low, "{0}{1}", result.StandardOutput, result.StandardError);
			return true;
		} catch (Win32Exception e) {
			return ReportError (abi, e.Message);
		} finally {
			engine?.Reacquire ();
		}
	}

	bool ReportError (string path, string detail)
	{
		Log.LogCodedError ("XA3009", Properties.Resources.XA3009, path, detail);
		return false;
	}

	bool Matches (string path, byte [] buildId)
	{
		return File.Exists (TaskEnvironment.GetAbsolutePath (path)) &&
			GetBuildId (path, requireDebugInfo: true) is byte [] actual && actual.AsSpan ().SequenceEqual (buildId);
	}

	byte []? GetBuildId (string path, bool requireDebugInfo = false)
	{
		try {
			using var stream = File.OpenRead (TaskEnvironment.GetAbsolutePath (path));
			if (!ELFReader.TryLoad (stream, shouldOwnStream: false, out var elf))
				return null;
			using (elf) {
				if (requireDebugInfo && !elf.TryGetSection (".debug_info", out _) && !elf.TryGetSection (".zdebug_info", out _))
					return null;
				return elf.TryGetSection (".note.gnu.build-id", out var section) && section is INoteSection { NoteName: "GNU", Description.Length: > 0 } note
					? note.Description
					: null;
			}
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or OverflowException or BadImageFormatException or IndexOutOfRangeException or NotSupportedException) {
			Log.LogDebugMessage ($"Failed to read ELF build ID from '{path}': {ex}");
			return null;
		}
	}
}
