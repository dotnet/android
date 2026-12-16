// Copyright (C) 2011 Xamarin, Inc. All rights reserved.

#nullable enable
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Monodroid;
using Microsoft.Android.Build.Tasks;

namespace Xamarin.Android.Tasks
{
	public class ConvertResourcesCases : AndroidTask
	{
		public override string TaskPrefix => "CRC";

		[Required]
		public ITaskItem[] ResourceDirectories { get; set; } = [];

		[Required]
		public string CustomViewMapFile { get; set; } = "";

		public string? AndroidConversionFlagFile { get; set; }

		Dictionary<string,string>? _resource_name_case_map;
		Dictionary<string, HashSet<string>>? customViewMap;
		static StringComparer ResourcePathComparer => Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

		Dictionary<string, string> resource_name_case_map => _resource_name_case_map ??= MonoAndroidHelper.LoadResourceCaseMap (BuildEngine4, ProjectSpecificTaskObjectKey);

		public override bool RunTask ()
		{
			if (!CustomViewMapFile.IsNullOrEmpty ())
				customViewMap = Xamarin.Android.Tasks.MonoAndroidHelper.LoadCustomViewMapFile (BuildEngine4, CustomViewMapFile);

			// Custom views found in each successfully parsed XML file
			var processedFiles = new Dictionary<string, HashSet<string>> (ResourcePathComparer);
			// Look in the resource xml's for capitalized stuff and fix them
			foreach (var dir in ResourceDirectories) {
				var skipResourceProcessing = dir.GetMetadata (ResolveLibraryProjectImports.AndroidSkipResourceProcessing);
				if (skipResourceProcessing != null && skipResourceProcessing.Equals ("true", StringComparison.OrdinalIgnoreCase)) {
					var originalFile = dir.GetMetadata (ResolveLibraryProjectImports.OriginalFile);
					Log.LogDebugMessage ($"Skipping: `{dir.ItemSpec}` via `{ResolveLibraryProjectImports.AndroidSkipResourceProcessing}`, original file: `{originalFile}`...");
					continue;
				}

				FixupResources (dir, processedFiles);
			}

			if (customViewMap != null) {
				UpdateCustomViewMap (customViewMap, processedFiles);
				Xamarin.Android.Tasks.MonoAndroidHelper.SaveCustomViewMapFile (BuildEngine4, CustomViewMapFile, customViewMap);
			}

			return !Log.HasLoggedErrors;
		}

		void FixupResources (ITaskItem item, Dictionary<string, HashSet<string>> processedFiles)
		{
			var resdir = item.ItemSpec;
			// Find all the xml and axml files
			var xmls = new List<string> ();
			var colorDir = Path.Combine (resdir, "color");
			var rawDir = Path.Combine (resdir, "raw");
			foreach (var file in Directory.GetFiles (resdir, "*.*xml", SearchOption.AllDirectories)) {
				if (file.StartsWith (colorDir, StringComparison.Ordinal) || file.StartsWith (rawDir, StringComparison.Ordinal))
					continue;
				var ext = Path.GetExtension (file);
				if (ext != ".xml" && ext != ".axml")
				    continue;
				xmls.Add (file);
			}

			var lastUpdate = DateTime.MinValue;
			if (!AndroidConversionFlagFile.IsNullOrEmpty () && File.Exists (AndroidConversionFlagFile)) {
				lastUpdate = File.GetLastWriteTimeUtc (AndroidConversionFlagFile);
			}
			Log.LogDebugMessage ("  AndroidConversionFlagFile modified: {0}", lastUpdate);

			var resourcedirectories = new List<string> ();
			foreach (var dir in ResourceDirectories) {
				if (dir == item)
					continue;
				resourcedirectories.Add (dir.ItemSpec);
			}

			// Fix up each file
			foreach (string file in xmls) {
				var srcmodifiedDate = File.GetLastWriteTimeUtc (file);
				if (srcmodifiedDate <= lastUpdate) {
					continue;
				}
				Log.LogDebugMessage ("  Processing: {0}   {1} > {2}", file, srcmodifiedDate, lastUpdate);
				Files.SetWriteable (file);
				var customViews = new HashSet<string> ();
				// UpdateXmlResource () reports load and write failures through this callback.
				// Its return value only tells whether it changed the file.
				bool failed = false;
				bool changed = AndroidResource.UpdateXmlResource (resdir, file,
					resourcedirectories, (level, message) => {
						switch (level) {
						case TraceLevel.Error:
							failed = true;
							Log.FixupResourceFilenameAndLogCodedError ("XA1002", message, file, resdir, resource_name_case_map);
							break;
						case TraceLevel.Warning:
							failed = true;
							Log.FixupResourceFilenameAndLogCodedWarning ("XA1001", message, file, resdir, resource_name_case_map);
							break;
						default:
							Log.LogDebugMessage (message);
							break;
						}
					}, registerCustomView : (name, _) => customViews.Add (name));
				if (!failed)
					processedFiles [file] = customViews;
				if (!changed) {
					// Skip BOM cleanup for unchanged files and for files that failed to load
					continue;
				}

				// We strip away an eventual UTF-8 BOM from the XML file.
				// This is a requirement for the Android designer because the desktop Java renderer
				// doesn't support those type of BOM (it really wants the document to start
				// with "<?"). Since there is no way to plug into the file saving mechanism in X.S
				// we strip those here and point the designer to use resources from obj/
				Files.CleanBOM (file);
			}
		}

		// Replaces the entries of each processed file, and removes the entries of deleted files.
		static void UpdateCustomViewMap (Dictionary<string, HashSet<string>> map, Dictionary<string, HashSet<string>> processedFiles)
		{
			var fileExists = new Dictionary<string, bool> (ResourcePathComparer);
			foreach (var entry in map.ToArray ()) {
				entry.Value.RemoveWhere (path => processedFiles.ContainsKey (path) || !FileExists (path));
				if (entry.Value.Count == 0)
					map.Remove (entry.Key);
			}

			foreach (var processed in processedFiles) {
				foreach (var name in processed.Value) {
					if (!map.TryGetValue (name, out var files))
						map.Add (name, files = []);
					files.Add (processed.Key);
				}
			}

			bool FileExists (string path)
			{
				if (!fileExists.TryGetValue (path, out bool exists))
					fileExists.Add (path, exists = File.Exists (path));
				return exists;
			}
		}
	}
}
