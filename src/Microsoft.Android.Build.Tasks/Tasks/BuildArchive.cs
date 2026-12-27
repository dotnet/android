#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Xamarin.Android.Tasks;

namespace Microsoft.Android.Tasks;

/// <summary>
/// Takes a list of files and adds them to an APK archive. If the APK archive already
/// exists, files are only added if they were changed. Note *ALL* files to be in the final
/// APK must be passed in via @(FilesToAddToArchive). This task will determine any unchanged files
/// and skip them, as well as remove any existing files in the APK that are no longer required.
/// </summary>
[MSBuildMultiThreadableTask]
public class BuildArchive : MultithreadedAndroidTask
{
	public override string TaskPrefix => "BAA";

	public string? AndroidPackageFormat { get; set; }

	public string? ApkInputPath { get; set; }

	[Required]
	public string ApkOutputPath { get; set; } = "";

	[Required]
	public ITaskItem [] FilesToAddToArchive { get; set; } = [];

	public string? UncompressedFileExtensions { get; set; }

	HashSet<string>? uncompressedFileExtensions;
	HashSet<string> UncompressedFileExtensionsSet => uncompressedFileExtensions ??= ParseUncompressedFileExtensions ();

	CompressionLevel uncompressedMethod = CompressionLevel.NoCompression;

	public override bool RunTask ()
	{
		var is_aab = string.Equals (AndroidPackageFormat, "aab", StringComparison.CurrentCultureIgnoreCase);

		// Nothing needs to be compressed with app bundles. BundleConfig.json specifies the final compression mode.
		if (is_aab)
			uncompressedMethod = CompressionLevel.Optimal;

		var refresh = true;
		AbsolutePath? apkInputPath = ApkInputPath is null ? null : TaskEnvironment.GetAbsolutePath (ApkInputPath);
		var apkOutputPath = TaskEnvironment.GetAbsolutePath (ApkOutputPath);

		// If we have an input apk but no output apk, copy it to the output
		// so we don't modify the original.
		if (apkInputPath is AbsolutePath inputPath && File.Exists (inputPath) && !File.Exists (apkOutputPath)) {
			Log.LogDebugMessage ($"Copying {ApkInputPath} to {ApkOutputPath}");
			File.Copy (inputPath, apkOutputPath, overwrite: true);
			refresh = false;
		}

		using var apk = new ZipArchiveEx (apkOutputPath, FileMode.OpenOrCreate, TaskEnvironment);

		// If we're modifying an existing APK we need to track what entries we started
		// with so we can remove any existing entries that are no longer used.
		var existingEntries = new HashSet<string> (StringComparer.Ordinal);

		if (refresh) {
			foreach (var entry in apk.GetAllEntryNames ()) {
				if (existingEntries.Add (entry))
					Log.LogDebugMessage ($"Registering item {entry}");
			}
		}

		// If we're modifying an existing APK we need to update any out
		// of date entries in the output APK from the input APK.
		if (apkInputPath is AbsolutePath refreshInputPath && File.Exists (refreshInputPath) && refresh) {

			var lastWriteOutput = File.Exists (apkOutputPath) ? File.GetLastWriteTimeUtc (apkOutputPath) : DateTime.MinValue;
			var lastWriteInput = File.GetLastWriteTimeUtc (refreshInputPath);

			using (var packaged = ZipFile.OpenRead (refreshInputPath)) {
				foreach (var entry in packaged.Entries) {

					// NOTE: aapt2 is creating zip entries on Windows such as `assets\subfolder/asset2.txt`
					var entryName = entry.FullName;

					if (entryName.Contains ("\\")) {
						entryName = entryName.Replace ('\\', '/');
						Log.LogDebugMessage ($"Fixing up malformed entry `{entry.FullName}` -> `{entryName}`");
					}

					if (entryName == "AndroidManifest.xml" && is_aab) {
						Log.LogDebugMessage ("Renaming AndroidManifest.xml to manifest/AndroidManifest.xml");
						entryName = "manifest/AndroidManifest.xml";
					}

					Log.LogDebugMessage ($"Deregistering item {entryName}");
					existingEntries.Remove (entryName);

					if (lastWriteInput <= lastWriteOutput) {
						Log.LogDebugMessage ($"Skipping to next item. {lastWriteInput} <= {lastWriteOutput}.");
						continue;
					}

					if (apk.ContainsEntry (entryName)) {
						var e = apk.GetEntry (entryName);
						// check the CRC values as the ModifiedDate is always 01/01/1980 in the aapt generated file.
						if (ZipArchiveEx.TryGetEntryLength (e, out _) && entry.Crc32 == e.Crc32 && entry.CompressedLength == e.CompressedLength) {
							Log.LogDebugMessage ($"Skipping {entryName} from {ApkInputPath} as its up to date.");
							continue;
						}
					}

					using var stream = entry.Open ();
					Log.LogDebugMessage ($"Refreshing {entryName} from {ApkInputPath}");
					apk.AddEntry (stream, entryName, ZipArchiveEx.GetCompressionLevel (entry), entry.Length);
				}
			}
		}

		apk.FixupWindowsPathSeparators (Log);

		// Add the files to the apk
		foreach (var file in FilesToAddToArchive) {
			var disk_path = file.ItemSpec;
			if (!file.TryGetRequiredMetadata ("FilesToAddToArchive", "ArchivePath", Log, out var apk_path)) {
				return !Log.HasLoggedErrors;
			}

			apk_path = apk_path.Replace ('\\', '/');

			// This is a temporary hack for adding files directly from inside a .jar/.aar
			// into the APK. Eventually another task should be writing them to disk and just
			// passing us a filename like everything else.
			var jar_entry_name = file.GetMetadata ("JavaArchiveEntry");

			if (!jar_entry_name.IsNullOrEmpty ()) {
				// ItemSpec for these will be "<jarfile>#<entrypath>
				// eg: "obj/myjar.jar#myfile.txt"
				var jar_file_path = disk_path.Substring (0, disk_path.Length - (jar_entry_name.Length + 1));
				var wasExistingOutputEntry = existingEntries.Remove (apk_path);
				var hasApkEntry = apk.ContainsEntry (apk_path);

				if (hasApkEntry && !wasExistingOutputEntry) {
					Log.LogDebugMessage ("Failed to add jar entry {0} from {1}: the same file already exists in the apk", jar_entry_name, Path.GetFileName (jar_file_path));
					continue;
				}

				using (var jar = ZipFile.OpenRead (TaskEnvironment.GetAbsolutePath (jar_file_path))) {
					var jar_item = jar.GetEntry (jar_entry_name);
					if (jar_item is null) {
						Log.LogDebugMessage ("Failed to add jar entry {0} from {1}: entry not found in jar.", jar_entry_name, jar_file_path);
						if (wasExistingOutputEntry)
							existingEntries.Add (apk_path);
						continue;
					}

					if (hasApkEntry) {
						// CRC is computed on uncompressed data — matching CRC means identical content regardless of compression settings.
						if (apk.GetEntry (apk_path).Crc32 == jar_item.Crc32) {
							Log.LogDebugMessage ("Skipping {0} from {1} as it is up to date.", jar_entry_name, jar_file_path);
							continue;
						}
					}

					Log.LogDebugMessage ($"Adding {jar_entry_name} from {jar_file_path} as the archive file is out of date.");
					using var jarStream = jar_item.Open ();
					apk.AddEntry (jarStream, apk_path, CompressionLevel.Optimal, jar_item.Length);
				}

				continue;
			}

			var compression = UncompressedFileExtensionsSet.Contains (Path.GetExtension (disk_path)) ? uncompressedMethod : GetCompressionLevel (file);
			existingEntries.Remove (apk_path);
			apk.AddFileIfChanged (Log, TaskEnvironment.GetAbsolutePath (disk_path), apk_path, compression);
		}

		// Clean up Removed files.
		foreach (var entry in existingEntries) {
			// Never remove an AndroidManifest. It may be renamed when using aab.
			if (string.Equals (Path.GetFileName (entry), "AndroidManifest.xml", StringComparison.OrdinalIgnoreCase))
				continue;

			Log.LogDebugMessage ($"Removing {entry} as it is no longer required.");
			apk.DeleteEntry (entry);
		}

		if (is_aab)
			FixupArchive (apk);

		return !Log.HasLoggedErrors;
	}

	static CompressionLevel GetCompressionLevel (ITaskItem file)
	{
		var compression = file.GetMetadata ("Compression");
		return compression.IsNullOrEmpty () ? CompressionLevel.Optimal : Enum.Parse<CompressionLevel> (compression, ignoreCase: true);
	}

	/// <summary>
	/// aapt2 is putting AndroidManifest.xml in the root of the archive instead of at manifest/AndroidManifest.xml that bundletool expects.
	/// I see no way to change this behavior, so we can move the file for now:
	/// https://github.com/aosp-mirror/platform_frameworks_base/blob/e80b45506501815061b079dcb10bf87443bd385d/tools/aapt2/LoadedApk.h#L34
	/// </summary>
	void FixupArchive (ZipArchiveEx zip)
	{
		if (!zip.ContainsEntry ("AndroidManifest.xml")) {
			Log.LogDebugMessage ($"No AndroidManifest.xml. Skipping Fixup");
			return;
		}

		Log.LogDebugMessage ($"Fixing up AndroidManifest.xml to be manifest/AndroidManifest.xml.");

		zip.MoveEntry ("AndroidManifest.xml", "manifest/AndroidManifest.xml");
	}

	HashSet<string> ParseUncompressedFileExtensions ()
	{
		var uncompressedFileExtensions = new HashSet<string> (StringComparer.OrdinalIgnoreCase);

		foreach (var extension in UncompressedFileExtensions?.Split ([';', ','], StringSplitOptions.RemoveEmptyEntries) ?? []) {
			var ext = extension.Trim ();

			if (ext.IsNullOrEmpty ()) {
				continue;
			}

			if (ext [0] != '.') {
				ext = $".{ext}";
			}

			uncompressedFileExtensions.Add (ext);
		}

		return uncompressedFileExtensions;
	}
}
