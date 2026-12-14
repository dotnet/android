using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Xamarin.Android.Build.Tasks;
using Xamarin.Android.Tools;

namespace Xamarin.Android.Tasks;

public class GenerateNativeAotLibraryLoadAssemblerSources : AndroidTask
{
	static readonly HashSet<string> KnownLibraryExtensions = new (StringComparer.OrdinalIgnoreCase) {
		".so",
		".dll",
		".dylib",
	};

	static readonly Regex ValidCIdentifier = new Regex (@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

	static readonly HashSet<string> LibraryNamesToIgnore = new (StringComparer.OrdinalIgnoreCase) {
		"*",
		"android",
		"c",
		"libandroid",
		"libandroid.so",
		"libc",
		"libc.dylib",
		"libc.so",
		"liblog",
		"liblog.so",
		"log",
		"xa-internal-api",
	};

	public override string TaskPrefix => "GNALLAS";

	[Required]
	public ITaskItem[] ResolvedAssemblies { get; set; } = [];

	[Required]
	public ITaskItem[] OutputSources { get; set; } = [];

	// Names of JNI initialization functions in 3rd party libraries. The
	// functions are REQUIRED to use the `JNI_OnLoad(JNIEnv*, void* reserved)` signature.
	// TODO: document it in `Documentation/`
	public ITaskItem[] CustomJniInitFunctions { get; set; } = [];

	public override bool RunTask ()
	{
		if (ResolvedAssemblies.Length == 0) {
			return true;
		}

		// We run in the inner build, there's going to be just a single RID
		string rid = MonoAndroidHelper.GetAssemblyRid (ResolvedAssemblies[0]);
		string abi = MonoAndroidHelper.RidToAbi (rid);
		AndroidTargetArch targetArch = MonoAndroidHelper.RidToArch (rid);

		// There can be only one, since we run in the inner build
		ITaskItem outputFile = FindOutputFile (OutputSources, abi: abi, rid: rid);
		Log.LogDebugMessage ($"JNI init funcs file to generate: {outputFile.ItemSpec}");

		var assemblies = new Dictionary<string, ITaskItem> (StringComparer.OrdinalIgnoreCase);
		foreach (ITaskItem item in ResolvedAssemblies) {
			string name = MonoAndroidHelper.GetAssemblyNameWithCulture (item);
			if (assemblies.ContainsKey (name)) {
				continue;
			}

			assemblies.Add (name, item);
		}

		// The resolver memory-maps each assembly. Dispose it, or ILLink cannot rewrite the files in a later build in the same process.
		using XAAssemblyResolver resolver = MonoAndroidHelper.MakeResolver (Log, useMarshalMethods: false, targetArch, assemblies, loadDebugSymbols: false);
		var pinvokeScanner = new PinvokeScanner (Log, debugLogging: false);
		List<PinvokeScanner.PinvokeEntryInfo> pinfos = pinvokeScanner.Scan (targetArch, resolver, ResolvedAssemblies);

		var seen = new HashSet<string> (LibraryNamesToIgnore, StringComparer.OrdinalIgnoreCase);
		var pinvokeLibraries = new HashSet<string> (StringComparer.OrdinalIgnoreCase);
		foreach (PinvokeScanner.PinvokeEntryInfo pinfo in pinfos) {
			if (seen.Contains (pinfo.LibraryName)) {
				continue;
			}

			seen.Add (pinfo.LibraryName);

			// All the BCL libraries follow the standard naming pattern of `lib<NAME>`, make sure that's what we have
			pinvokeLibraries.Add (MakeCanonicalLibraryName (pinfo.LibraryName));
		}

		// Take library names, match against NativeRuntimeComponents to see whether a
		// component has an init function associated with it.
		var bclComponents = new NativeRuntimeComponents (monoComponents: null);
		var bclInitFunctions = new List<string> ();

		seen = new HashSet<string> (StringComparer.Ordinal);
		foreach (string lib in pinvokeLibraries) {
			foreach (NativeRuntimeComponents.Archive archive in bclComponents.KnownArchives) {
				if (lib != archive.Name) {
					continue;
				}

				if (String.IsNullOrEmpty (archive.JniOnLoadName)) {
					continue;
				}

				if (seen.Contains (archive.JniOnLoadName!)) {
					continue;
				}

				seen.Add (archive.JniOnLoadName!);
				bclInitFunctions.Add (archive.JniOnLoadName!);
			}
		}

		if (bclInitFunctions.Count > 0) {
			Log.LogDebugMessage ("Found BCL JNI init functions to call on application init:");
			foreach (string func in bclInitFunctions) {
				Log.LogDebugMessage ($"  {func}");
			}
		}

		List<string>? customInitFunctions = null;
		if (CustomJniInitFunctions != null && CustomJniInitFunctions.Length > 0) {
			customInitFunctions = new List<string> ();
			seen.Clear ();
			Log.LogDebugMessage ("Custom JNI init functions to call on application init:");
			foreach (ITaskItem func in CustomJniInitFunctions) {
				string name = func.ItemSpec;
				if (seen.Contains (name)) {
					continue;
				}
				// Reject names containing newlines or non-identifier characters: they would break out of
				// the LLVM IR function declaration context and inject arbitrary IR directives (CWE-74).
				if (name.IndexOfAny (['\n', '\r']) >= 0 ||
				    !ValidCIdentifier.IsMatch (name)) {
					throw new InvalidOperationException ($"CustomJniInitFunctions item '{name}' is not a valid C identifier and cannot be used as a JNI init function name.");
				}
				seen.Add (name);
				customInitFunctions.Add (name);
				Log.LogDebugMessage ($"  {name}");
			}
		}

		string jniInitFuncsLlFilePath = outputFile.ItemSpec;
		var generator = new NativeAotJniInitNativeAssemblyGenerator (Log, bclInitFunctions, customInitFunctions);
		LLVMIR.LlvmIrModule jniInitFuncsModule = generator.Construct ();
		using var jniInitFuncsWriter = MemoryStreamPool.Shared.CreateStreamWriter ();
		bool fileFullyWritten = false;
		try {
			generator.Generate (jniInitFuncsModule, targetArch, jniInitFuncsWriter, jniInitFuncsLlFilePath!);
			jniInitFuncsWriter.Flush ();
			Files.CopyIfStreamChanged (jniInitFuncsWriter.BaseStream, jniInitFuncsLlFilePath!);
			fileFullyWritten = true;
		} finally {
			// Log partial contents for debugging if generation failed
			if (!fileFullyWritten) {
				MonoAndroidHelper.LogTextStreamContents (Log, $"Partial contents of file '{jniInitFuncsLlFilePath}'", jniInitFuncsWriter.BaseStream);
			}
		}
		return !Log.HasLoggedErrors;
	}

	internal static ITaskItem FindOutputFile (ITaskItem[] items, string abi, string rid)
	{
		foreach (ITaskItem item in items) {
			string itemAbi = MonoAndroidHelper.GetAssemblyAbi (item);
			if (MonoAndroidHelper.StringEquals (abi, itemAbi, StringComparison.OrdinalIgnoreCase)) {
				return item;
			}
		}

		throw new InvalidOperationException ($"Internal error: no output file found for ABI '{abi}' (RID '{rid}')");
	}

	static string MakeCanonicalLibraryName (string libName)
	{
		string? ext = Path.GetExtension (libName);
		if (!String.IsNullOrEmpty (ext) && KnownLibraryExtensions.Contains (ext)) {
			libName = Path.GetFileNameWithoutExtension (libName);
		}

		if (!libName.StartsWith ("lib", StringComparison.OrdinalIgnoreCase)) {
			libName = $"lib{libName}";
		}

		// We will be matching against list of static archives, add the correct extension
		return $"{libName}.a";
	}
}
