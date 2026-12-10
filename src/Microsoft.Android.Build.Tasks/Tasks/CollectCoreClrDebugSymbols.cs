#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
public sealed class CollectCoreClrDebugSymbols : MultithreadedAndroidToolTask
{
	readonly List<string> toolOutput = [];
	string currentAbi = "";
	string currentOutputDirectory = "";
	string [] currentLibraries = [];
	bool canceled;

	public override string TaskPrefix => "CCDS";

	protected override string ToolName => OperatingSystem.IsWindows () ? "dotnet.exe" : "dotnet";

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

	public override void Cancel ()
	{
		canceled = true;
		base.Cancel ();
	}

	public override bool RunTask ()
	{
		YieldDuringToolExecution = true;
		var metadata = new List<ITaskItem> ();
		var downloads = new Dictionary<string, List<(string Library, string Symbols, byte [] BuildId)>> (StringComparer.Ordinal);
		foreach (var file in NativeFiles) {
			var archivePath = file.GetMetadata ("ArchivePath").Split ('/');
			if (archivePath.Length != 3 || archivePath [0] != "lib")
				continue;
			var abi = archivePath [1];
			var name = archivePath [2];
			if (name is not ("libcoreclr.so" or "libclrjit.so" or "libdotnet-android.so"))
				continue;

			var library = TaskEnvironment.GetAbsolutePath (file.ItemSpec).Value;
			var buildId = GetBuildId (library);
			if (buildId is null)
				return ReportError (library, "The native library has no readable ELF build ID.");

			if (name == "libdotnet-android.so") {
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
			currentAbi = abi;
			currentOutputDirectory = Path.GetDirectoryName (pending [0].Symbols) ?? throw new InvalidOperationException ("Missing symbol output directory.");
			currentLibraries = pending.Select (item => item.Library).ToArray ();
			toolOutput.Clear ();
			Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (currentOutputDirectory));
			bool succeeded = base.RunTask ();
			if (canceled)
				return !Log.HasLoggedErrors;
			if (!succeeded)
				return false;
			foreach (string line in toolOutput)
				Log.LogMessage (MessageImportance.Low, "{0}", line);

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

	protected override string GenerateFullPathToTool ()
	{
		if (!string.IsNullOrEmpty (DotNetHostPath))
			return DotNetHostPath;

		if (!string.IsNullOrEmpty (NetCoreRoot)) {
			string hostName = OperatingSystem.IsWindows () ? "dotnet.exe" : "dotnet";
			string candidate = Path.Combine (NetCoreRoot, hostName);
			if (File.Exists (TaskEnvironment.GetAbsolutePath (candidate)))
				return TaskEnvironment.GetAbsolutePath (candidate).Value;
		}

		return ToolExe;
	}

	protected override string GenerateCommandLineCommands ()
	{
		var command = new CommandLineBuilder ();
		command.AppendSwitch ("tool");
		command.AppendSwitch ("run");
		command.AppendFileNameIfNotNull ("dotnet-symbol");
		command.AppendSwitch ("--allow-roll-forward");
		command.AppendSwitch ("--");
		command.AppendSwitch ("--symbols");
		command.AppendSwitch ("--overwrite");
		command.AppendSwitchIfNotNull ("--output ", currentOutputDirectory);
		foreach (string library in currentLibraries)
			command.AppendFileNameIfNotNull (library);
		return command.ToString ();
	}

	protected override void LogEventsFromTextOutput (string singleLine, MessageImportance messageImportance)
	{
		toolOutput.Add (singleLine);
	}

	protected override bool HandleTaskExecutionErrors ()
	{
		if (canceled)
			return !Log.HasLoggedErrors;

		string detail = string.Join (Environment.NewLine, toolOutput);
		if (string.IsNullOrWhiteSpace (detail))
			detail = $"dotnet-symbol exited with code {ExitCode}.";
		return ReportError (currentAbi, detail);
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
