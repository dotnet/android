using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Xamarin.Android.Tasks;

namespace Microsoft.Android.Tasks;

[MSBuildMultiThreadableTask]
public sealed class FilterOptionalNativeLibraries : MultithreadedAndroidTask
{
	public override string TaskPrefix => "FONL";

	public ITaskItem [] Libraries { get; set; } = [];
	public ITaskItem [] OptionalLibraries { get; set; } = [];
	public ITaskItem [] OtherLibraries { get; set; } = [];
	public ITaskItem [] JavaSourceFiles { get; set; } = [];
	public ITaskItem [] JavaLibraries { get; set; } = [];
	public ITaskItem [] LibraryProjectJars { get; set; } = [];

	[Output]
	public ITaskItem [] KeptLibraries { get; set; } = [];

	public override bool RunTask ()
	{
		var optional = OptionalLibraries.ToLookup (item => item.ItemSpec, StringComparer.Ordinal);
		var omitted = new HashSet<ITaskItem> ();
		var jarNativeLibraryAbis = new HashSet<string> (StringComparer.Ordinal);
		string source = "";
		try {
			var jarPaths = JavaSourceFiles.Where (item => item.ItemSpec.EndsWith (".jar", StringComparison.OrdinalIgnoreCase))
				.Select (item => item.ItemSpec)
				.Concat (JavaLibraries.Select (item => item.ItemSpec))
				.Concat (MonoAndroidHelper.ExpandFiles (LibraryProjectJars, TaskEnvironment));
			foreach (string jarPath in MonoAndroidHelper.DistinctFilesByContent (jarPaths, TaskEnvironment)) {
				source = jarPath;
				using var stream = File.OpenRead (TaskEnvironment.GetAbsolutePath (jarPath));
				using var jar = new ZipArchive (stream, ZipArchiveMode.Read);
				foreach (var entry in jar.Entries) {
					if (!IsNativeLibrary (entry.FullName))
						continue;
					if (AndroidRidAbiHelper.GetNativeLibraryAbi (entry.FullName, TaskEnvironment) is not string abi) {
						Log.LogMessage (MessageImportance.High, $"Keeping optional native libraries: could not determine the ABI of '{entry.FullName}' in '{jarPath}'.");
						KeptLibraries = Libraries;
						return !Log.HasLoggedErrors;
					}
					jarNativeLibraryAbis.Add (abi);
				}
			}
		} catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException)) {
			Log.LogMessage (MessageImportance.High, $"Keeping optional native libraries: could not inspect Java library '{source}': {ex.Message}");
			Log.LogDebugMessage (ex.ToString ());
			KeptLibraries = Libraries;
			return !Log.HasLoggedErrors;
		}

		foreach (var group in Libraries.GroupBy (item => AndroidRidAbiHelper.GetNativeLibraryAbi (item, TaskEnvironment))) {
			var candidates = group.Where (item => {
				string package = item.GetMetadata ("NuGetPackageId");
				return package.Length > 0 && optional [GetArchiveName (item)]
					.Any (declaration => string.Equals (declaration.GetMetadata ("PackageId"), package, StringComparison.OrdinalIgnoreCase));
			}).ToArray ();
			if (group.Key is not string abi || candidates.Length == 0)
				continue;
			if (jarNativeLibraryAbis.Contains (abi)) {
				Log.LogMessage (MessageImportance.High, $"Keeping optional native libraries for '{abi}': Java library jars contain native libraries.");
				continue;
			}

			var reports = group.Select (item => item.GetMetadata ("AndroidPInvokeReport")).Distinct ().ToArray ();
			if (reports.Length != 1 || reports [0].Length == 0) {
				Log.LogMessage (MessageImportance.High, $"Keeping optional native libraries for '{abi}': no unambiguous ILLink P/Invoke report.");
				continue;
			}

			source = reports [0];
			try {
				var imports = ReadImports (source);
				var dependencies = new HashSet<string> (StringComparer.Ordinal);
				var sonames = new Dictionary<ITaskItem, string> ();
				var libraries = group.Concat (OtherLibraries.Where (item => GetArchiveName (item).EndsWith (".so", StringComparison.Ordinal) &&
					(AndroidRidAbiHelper.GetNativeLibraryAbi (item, TaskEnvironment) is not string otherAbi || otherAbi == abi)));
				foreach (var library in libraries) {
					source = library.ItemSpec;
					using var stream = File.OpenRead (TaskEnvironment.GetAbsolutePath (source));
					var (soname, needed) = ELFHelper.ReadNativeLibraryDependencies (stream);
					foreach (string name in needed)
						CoreClrBootstrapBuilder.AddNameMutations (name, dependencies);
					if (soname != null)
						sonames [library] = soname;
				}

				foreach (var candidate in candidates) {
					var names = new HashSet<string> (StringComparer.Ordinal);
					CoreClrBootstrapBuilder.AddNameMutations (GetArchiveName (candidate), names);
					if (names.Overlaps (imports) || names.Overlaps (dependencies))
						continue;
					if (sonames.TryGetValue (candidate, out var soname)) {
						var sonameNames = new HashSet<string> (StringComparer.Ordinal);
						CoreClrBootstrapBuilder.AddNameMutations (soname, sonameNames);
						if (sonameNames.Overlaps (imports) || sonameNames.Overlaps (dependencies))
							continue;
					}
					Log.LogDebugMessage ($"Omitting optional native library '{candidate.ItemSpec}' for '{abi}'.");
					omitted.Add (candidate);
				}
			} catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException)) {
				Log.LogMessage (MessageImportance.High, $"Keeping optional native libraries for '{abi}': could not read '{source}': {ex.Message}");
				Log.LogDebugMessage (ex.ToString ());
			}
		}

		// The CoreCLR bootstrap has one filename-based JNI preload list for all ABIs.
		// Keep every ABI variant when any variant is retained.
		var retainedLibraryNames = OtherLibraries.Select (GetArchiveName).ToHashSet (StringComparer.Ordinal);
		foreach (var group in Libraries.GroupBy (GetArchiveName, StringComparer.Ordinal)) {
			if (!group.Any (omitted.Contains) || (!retainedLibraryNames.Contains (group.Key) && !group.Any (item => !omitted.Contains (item))))
				continue;
			foreach (var library in group)
				omitted.Remove (library);
		}

		KeptLibraries = Libraries.Where (item => !omitted.Contains (item)).ToArray ();
		return !Log.HasLoggedErrors;
	}

	static bool IsNativeLibrary (string path)
	{
		string normalizedPath = path.Replace ('\\', '/');
		return normalizedPath.Contains ("/lib/", StringComparison.Ordinal) && normalizedPath.EndsWith (".so", StringComparison.OrdinalIgnoreCase) ||
			normalizedPath.StartsWith ("lib/", StringComparison.Ordinal) && normalizedPath.EndsWith (".so", StringComparison.OrdinalIgnoreCase);
	}

	HashSet<string> ReadImports (string report)
	{
		using var stream = File.OpenRead (TaskEnvironment.GetAbsolutePath (report));
		using var json = JsonDocument.Parse (stream);
		var imports = new HashSet<string> (StringComparer.Ordinal);
		foreach (var entry in json.RootElement.EnumerateArray ()) {
			if (!entry.TryGetProperty ("moduleName", out var moduleName) || moduleName.ValueKind != JsonValueKind.String ||
					moduleName.GetString () is not string module || module.Length == 0)
				throw new InvalidDataException ("The ILLink P/Invoke report contains an entry without a module name.");
			CoreClrBootstrapBuilder.AddNameMutations (GetLibraryName (module), imports);
		}
		return imports;
	}

	static string GetArchiveName (ITaskItem item) =>
		item.GetMetadata ("ArchiveFileName") is { Length: > 0 } name ? name : GetLibraryName (item.ItemSpec);

	static string GetLibraryName (string path) => Path.GetFileName (path.Replace ('\\', '/'));
}
