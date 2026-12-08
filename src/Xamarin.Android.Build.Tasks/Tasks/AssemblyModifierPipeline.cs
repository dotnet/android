#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Java.Interop.Tools.Cecil;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Mono.Cecil;
using MonoDroid.Tuner;
using Xamarin.Android.Tools;

namespace Xamarin.Android.Tasks;

/// <summary>
/// This task runs additional "linker steps" that are not part of ILLink. These steps
/// are run *after* the linker has run. Additionally, this task is run by
/// LinkAssembliesNoShrink to modify assemblies when ILLink is not used.
/// </summary>
[MSBuildMultiThreadableTask]
public class AssemblyModifierPipeline : MultithreadedAndroidTask
{
	public override string TaskPrefix => "AMP";

	public string CodeGenerationTarget { get; set; } = "";

	public bool Debug { get; set; }

	[Required]
	public ITaskItem [] DestinationFiles { get; set; } = [];

	public bool Deterministic { get; set; }

	/// <summary>
	/// Defaults to false, enables Mono.Cecil to load symbols
	/// </summary>
	public bool ReadSymbols { get; set; }

	/// <summary>
	/// These are used so we have the full list of SearchDirectories
	/// </summary>
	[Required]
	public ITaskItem [] ResolvedAssemblies { get; set; } = [];

	[Required]
	public ITaskItem [] ResolvedUserAssemblies { get; set; } = [];

	[Required]
	public ITaskItem [] SourceFiles { get; set; } = [];

	/// <summary>
	/// $(TargetName) would be "AndroidApp1" with no extension
	/// </summary>
	[Required]
	public string TargetName { get; set; } = "";

	public override bool RunTask ()
	{
		if (SourceFiles.Length != DestinationFiles.Length)
			throw new ArgumentException ("source and destination count mismatch");

		var readerParameters = new ReaderParameters {
			ReadSymbols = ReadSymbols,
		};

		Dictionary<AndroidTargetArch, Dictionary<string, ITaskItem>> perArchAssemblies = MonoAndroidHelper.GetPerArchAssemblies (ResolvedAssemblies, [], validate: false);

		var userAssemblies = new HashSet<string> (ResolvedUserAssemblies.Select (a => a.ItemSpec), StringComparer.Ordinal);

		AssemblyPipeline? pipeline = null;
		var currentArch = AndroidTargetArch.None;

		for (int i = 0; i < SourceFiles.Length; i++) {
			ITaskItem source = SourceFiles [i];
			AndroidTargetArch sourceArch = MonoAndroidHelper.GetRequiredValidArchitecture (source);
			ITaskItem destination = DestinationFiles [i];
			AndroidTargetArch destinationArch = MonoAndroidHelper.GetRequiredValidArchitecture (destination);

			if (sourceArch != destinationArch) {
				throw new InvalidOperationException ($"Internal error: assembly '{source.ItemSpec}' targets architecture '{sourceArch}', while destination assembly '{destination.ItemSpec}' targets '{destinationArch}' instead");
			}

			// Each architecture must have a different set of context classes, or otherwise only the first instance of the assembly may be rewritten.
			if (currentArch != sourceArch) {
				currentArch = sourceArch;
				pipeline?.Dispose ();

				var resolver = new DirectoryAssemblyResolver (this.CreateTaskLogger (), loadDebugSymbols: ReadSymbols, loadReaderParameters: readerParameters);

				// Add SearchDirectories for the current architecture's ResolvedAssemblies
				foreach (var kvp in perArchAssemblies [sourceArch]) {
					ITaskItem assembly = kvp.Value;
					string path = TaskEnvironment.GetAbsolutePath (Path.GetDirectoryName (assembly.ItemSpec)).GetCanonicalForm ().Value;
					if (!resolver.SearchDirectories.Contains (path)) {
						resolver.SearchDirectories.Add (path);
					}
				}

				// Set up the FixAbstractMethodsStep and AddKeepAlivesStep
				var context = new MSBuildLinkContext (resolver, Log);
				pipeline = new AssemblyPipeline (resolver);

				BuildPipeline (pipeline, context);
			}

			Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (Path.GetDirectoryName (destination.ItemSpec)));

			RunPipeline (pipeline!, source, destination, userAssemblies);
		}

		pipeline?.Dispose ();

		return !Log.HasLoggedErrors;
	}

	protected virtual void BuildPipeline (AssemblyPipeline pipeline, MSBuildLinkContext context)
	{
		// SaveChangedAssemblyStep
		var writerParameters = new WriterParameters {
			DeterministicMvid = Deterministic,
		};

		var saveChangedAssemblyStep = new SaveChangedAssemblyStep (Log, writerParameters, TaskEnvironment);
		pipeline.Steps.Add (saveChangedAssemblyStep);
	}

	void RunPipeline (AssemblyPipeline pipeline, ITaskItem source, ITaskItem destination, HashSet<string> userAssemblies)
	{
		// Use Load with the exact ItemSpec path to ensure the correct TFM version
		// is loaded, rather than GetAssembly which strips the path and resolves by
		// name through search directories (which may find wrong-TFM copies).
		var assembly = pipeline.Resolver.Load (TaskEnvironment.GetAbsolutePath (source.ItemSpec).Value)
			?? throw new FileNotFoundException ($"Could not load assembly '{source.ItemSpec}'.", source.ItemSpec);

		var context = new StepContext (source, destination) {
			IsAndroidAssembly = MonoAndroidHelper.IsAndroidAssembly (source),
			IsDebug = Debug,
			IsFrameworkAssembly = MonoAndroidHelper.IsFrameworkAssembly (source),
			IsMainAssembly = Path.GetFileNameWithoutExtension (source.ItemSpec) == TargetName,
			IsUserAssembly = userAssemblies.Contains (source.ItemSpec),
		};

		pipeline.Run (assembly, context);
	}
}

class SaveChangedAssemblyStep : IAssemblyModifierPipelineStep
{
	public TaskLoggingHelper Log { get; set; }

	public WriterParameters WriterParameters { get; set; }

	readonly TaskEnvironment taskEnvironment;

	public SaveChangedAssemblyStep (TaskLoggingHelper log, WriterParameters writerParameters, TaskEnvironment taskEnvironment)
	{
		Log = log;
		WriterParameters = writerParameters;
		this.taskEnvironment = taskEnvironment;
	}

	public void ProcessAssembly (AssemblyDefinition assembly, StepContext context)
	{
		if (context.IsAssemblyModified) {
			Log.LogDebugMessage ($"Saving modified assembly: {context.Destination.ItemSpec}");
			string destination = taskEnvironment.GetAbsolutePath (context.Destination.ItemSpec).Value;
			Directory.CreateDirectory (Path.GetDirectoryName (destination));
			WriterParameters.WriteSymbols = assembly.MainModule.HasSymbols;
			assembly.Write (destination, WriterParameters);
		} else {
			// If we didn't write a modified file, copy the original to the destination
			CopyIfChanged (context.Source, context.Destination);
		}

		// We just saved the assembly, so it is no longer modified
		context.IsAssemblyModified = false;
	}

	void CopyIfChanged (ITaskItem source, ITaskItem destination)
	{
		string destinationPath = taskEnvironment.GetAbsolutePath (destination.ItemSpec).Value;
		if (MonoAndroidHelper.CopyAssemblyAndSymbols (taskEnvironment.GetAbsolutePath (source.ItemSpec).Value, destinationPath, taskEnvironment)) {
			Log.LogDebugMessage ($"Copied: {destination.ItemSpec}");
		} else {
			Log.LogDebugMessage ($"Skipped unchanged file: {destination.ItemSpec}");

			// NOTE: We still need to update the timestamp on this file, or this target would run again
			File.SetLastWriteTimeUtc (destinationPath, DateTime.UtcNow);
		}
	}
}
