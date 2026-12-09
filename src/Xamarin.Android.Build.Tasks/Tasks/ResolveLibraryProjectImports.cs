#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Build.Utilities;
using Microsoft.Build.Framework;
using Xamarin.Android.Tools;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Microsoft.Android.Build.Tasks;

namespace Xamarin.Android.Tasks
{
	public class ResolveLibraryProjectImports : AndroidTask
	{
		public override string TaskPrefix => "RLP";

		internal const string AndroidSkipResourceExtraction = "AndroidSkipResourceExtraction";

		[Required]
		public string ImportsDirectory { get; set; } = "";

		[Required]
		public string NativeImportsDirectory { get; set; } = "";

		[Required]
		public string OutputDirectory { get; set; } = "";

		[Required]
		public string OutputImportDirectory { get; set; } = "";

		[Required]
		public ITaskItem[] Assemblies { get; set; } = [];

		public ITaskItem []? AarLibraries { get; set; }

		[Required]
		public string AssemblyIdentityMapFile { get; set; } = "";

		public string? CacheFile { get; set; }

		[Required]
		public bool DesignTimeBuild { get; set; }

		public bool AndroidApplication { get; set; }

		[Output]
		public ITaskItem []? Jars { get; set; }

		[Output]
		public ITaskItem []? ResolvedAssetDirectories { get; set; }

		[Output]
		public ITaskItem []? ResolvedResourceDirectories { get; set; }

		[Output]
		public ITaskItem []? ResolvedEnvironmentFiles { get; set; }

		[Output]
		public ITaskItem []? ResolvedResourceDirectoryStamps { get; set; }

		[Output]
		public ITaskItem []? ProguardConfigFiles { get; set; }

		[Output]
		public ITaskItem []? ExtractedDirectories { get; set; }

		internal const string OriginalFile = "OriginalFile";
		internal const string AndroidSkipResourceProcessing = "AndroidSkipResourceProcessing";

		internal const string NuGetPackageVersion = "NuGetPackageVersion";

		internal const string NuGetPackageId = "NuGetPackageId";

		internal static readonly string [] KnownMetadata = new [] {
			OriginalFile,
			AndroidSkipResourceProcessing,
			NuGetPackageId,
			NuGetPackageVersion,
		};

		AssemblyIdentityMap assemblyMap = new AssemblyIdentityMap();

		public ResolveLibraryProjectImports ()
		{
		}

		// Extracts library project contents under e.g. obj/Debug/[__library_projects__/*.jar | res/*/*]
		// Extracts library project contents under e.g. obj/Debug/[lp/*.jar | res/*/*]
		public override bool RunTask ()
		{
			var jars                          = new Dictionary<string, ITaskItem> ();
			var resolvedResourceDirectories   = new List<ITaskItem> ();
			var resolvedAssetDirectories      = new List<ITaskItem> ();
			var resolvedEnvironmentFiles      = new List<ITaskItem> ();
			var proguardConfigFiles           = new List<ITaskItem> ();
			var extractedDirectories          = new List<ITaskItem> ();

			assemblyMap.Load (AssemblyIdentityMapFile);
			try {
				Extract (jars, resolvedResourceDirectories, resolvedAssetDirectories, resolvedEnvironmentFiles, proguardConfigFiles, extractedDirectories);
			} catch (InvalidDataException ex) {
				Log.LogCodedError ("XA1004", ex.Message);
				Log.LogDebugMessage (ex.ToString ());
			}

			Jars                        = jars.Values.ToArray ();
			ResolvedResourceDirectories = resolvedResourceDirectories.ToArray ();
			ResolvedAssetDirectories    = resolvedAssetDirectories.ToArray ();
			ResolvedEnvironmentFiles    = resolvedEnvironmentFiles.ToArray ();
			ProguardConfigFiles         = proguardConfigFiles.ToArray ();
			ExtractedDirectories        = extractedDirectories.ToArray ();

			ResolvedResourceDirectoryStamps = ResolvedResourceDirectories
				.Select (s => new TaskItem (Path.GetFullPath (Path.Combine (s.ItemSpec, "../..")) + ".stamp"))
				.ToArray ();

			if (OS.IsWindows) {
				foreach (var directory in ResolvedResourceDirectories) {
					Files.SetDirectoryWriteable (TaskEnvironment.Fallback.GetAbsolutePath (directory.ItemSpec));
				}

				foreach (var directory in ResolvedAssetDirectories) {
					Files.SetDirectoryWriteable (TaskEnvironment.Fallback.GetAbsolutePath (directory.ItemSpec));
				}
			}

			if (!CacheFile.IsNullOrEmpty ()) {
				var document = new XDocument (
					new XDeclaration ("1.0", "UTF-8", null),
					new XElement ("Paths",
						new XElement ("Jars",
							Jars.Select(e => new XElement ("Jar", e))),
						new XElement ("ResolvedResourceDirectories",
							ResolvedResourceDirectories.ToXElements ("ResolvedResourceDirectory", KnownMetadata)),
						new XElement ("ResolvedAssetDirectories",
							ResolvedAssetDirectories.ToXElements ("ResolvedAssetDirectory", KnownMetadata)),
						new XElement ("ResolvedEnvironmentFiles",
							ResolvedEnvironmentFiles.ToXElements ("ResolvedEnvironmentFile", KnownMetadata)),
						new XElement ("ResolvedResourceDirectoryStamps",
							ResolvedResourceDirectoryStamps.ToXElements ("ResolvedResourceDirectoryStamp", KnownMetadata)),
						new XElement ("ProguardConfigFiles",
							ProguardConfigFiles.ToXElements ("ProguardConfigFile", KnownMetadata)),
						new XElement ("ExtractedDirectories",
							ExtractedDirectories.ToXElements ("ExtractedDirectory", KnownMetadata))
					));
				document.SaveIfChanged (CacheFile);
			}

			assemblyMap.Save (AssemblyIdentityMapFile);

			return !Log.HasLoggedErrors;
		}

		// Extracts library project contents under e.g. obj/Debug/[__library_projects__/*.jar | res/*/*]
		// Extracts library project contents under e.g. obj/Debug/[lp/*.jar | res/*/*]
		void Extract (
				IDictionary<string, ITaskItem> jars,
				ICollection<ITaskItem> resolvedResourceDirectories,
				ICollection<ITaskItem> resolvedAssetDirectories,
				ICollection<ITaskItem> resolvedEnvironments,
				ICollection<ITaskItem> proguardConfigFiles,
				ICollection<ITaskItem> extractedDirectories)
		{
			// lets "upgrade" the old directory.
			string oldPath = Path.GetFullPath (Path.Combine (OutputImportDirectory, "..", "__library_projects__"));
			if (!OutputImportDirectory.Contains ("__library_projects__") && Directory.Exists (oldPath)) {
				Files.SetDirectoryWriteable (TaskEnvironment.Fallback.GetAbsolutePath (Path.Combine (oldPath, "..")));
				Directory.Delete (oldPath, recursive: true);
			}
			var outdir = Path.GetFullPath (OutputImportDirectory);
			Directory.CreateDirectory (outdir);

			bool skip;
			foreach (var assemblyItem in Assemblies) {
				var assemblyPath = assemblyItem.ItemSpec;
				var fileName = Path.GetFileName (assemblyPath);
				if (MonoAndroidHelper.IsFrameworkAssembly (fileName)) {
					Log.LogDebugMessage ($"Skipping framework assembly '{fileName}'.");
					continue;
				}
				if (!File.Exists (assemblyPath)) {
					Log.LogDebugMessage ($"Skipping non-existent dependency '{assemblyPath}'.");
					continue;
				}
				if (bool.TryParse (assemblyItem.GetMetadata (AndroidSkipResourceExtraction), out skip) && skip) {
					Log.LogDebugMessage ("Skipping resource extraction for '{0}' .", assemblyPath);
					continue;
				}
				string assemblyIdentName = assemblyMap.GetLibraryImportDirectoryNameForAssembly (fileName);
				string outDirForDll = Path.Combine (OutputImportDirectory, assemblyIdentName);
				string importsDir = Path.Combine (outDirForDll, ImportsDirectory);
				string nativeimportsDir = Path.Combine (outDirForDll, NativeImportsDirectory);
				string resDir = Path.Combine (importsDir, "res");
				string assetsDir = Path.Combine (importsDir, "assets");
				string nuGetPackageId = assemblyItem.GetMetadata (NuGetPackageId) ?? "";
				string nuGetPackageVersion = assemblyItem.GetMetadata (NuGetPackageVersion) ?? "";
				extractedDirectories.Add (new TaskItem (outDirForDll, new Dictionary<string, string> {
					[OriginalFile] = assemblyPath,
					[NuGetPackageId] = nuGetPackageId,
					[NuGetPackageVersion] = nuGetPackageVersion
				}));

				// Skip already-extracted resources.
				bool updated = false;
				string assemblyHash = Files.HashFile (TaskEnvironment.Fallback.GetAbsolutePath (assemblyPath));
				string stamp = Path.Combine (outdir, assemblyIdentName + ".stamp");
				string? stampHash = File.Exists (stamp) ? File.ReadAllText (stamp) : null;
				if (assemblyHash == stampHash) {
					Log.LogDebugMessage ("Skipped resource lookup for {0}: extracted files are up to date", assemblyPath);
					if (Directory.Exists (importsDir)) {
						foreach (var file in Directory.EnumerateFiles (importsDir, "*.jar", SearchOption.AllDirectories)) {
							AddJar (jars, Path.GetFullPath (file), nuGetPackageId: nuGetPackageId, nuGetPackageVersion: nuGetPackageVersion);
						}
					}
					if (Directory.Exists (resDir)) {
						var taskItem = new TaskItem (Path.GetFullPath (resDir), new Dictionary<string, string> {
							[OriginalFile] = assemblyPath,
							[NuGetPackageId] = nuGetPackageId,
							[NuGetPackageVersion] = nuGetPackageVersion,
						});
						if (bool.TryParse (assemblyItem.GetMetadata (AndroidSkipResourceProcessing), out skip) && skip)
							taskItem.SetMetadata (AndroidSkipResourceProcessing, "True");
						resolvedResourceDirectories.Add (taskItem);
					}
					if (Directory.Exists (assetsDir))
						resolvedAssetDirectories.Add (new TaskItem (Path.GetFullPath (assetsDir), new Dictionary<string, string> {
							[OriginalFile] = assemblyPath,
							[NuGetPackageId] = nuGetPackageId,
							[NuGetPackageVersion] = nuGetPackageVersion,
						}));
					continue;
				}

				Log.LogDebugMessage ($"Refreshing {fileName}");

				using (var pe = new PEReader (File.OpenRead (assemblyPath))) {
					if (!pe.HasMetadata) {
						Log.LogDebugMessage ($"Skipping non-.NET assembly: {assemblyPath}");
						continue;
					}
					var reader = pe.GetMetadataReader ();
					foreach (var handle in reader.ManifestResources) {
						var resource = reader.GetManifestResource (handle);
						string name = reader.GetString (resource.Name);

						// android environment files
						if (name.StartsWith ("__AndroidEnvironment__", StringComparison.OrdinalIgnoreCase)) {
							if (nuGetPackageId.IsNullOrEmpty ()) {
								Log.LogCodedWarning ("XA0149", Properties.Resources.XA0149_Assembly, name, assemblyPath);
							} else {
								Log.LogCodedWarning ("XA0149", Properties.Resources.XA0149, name, nuGetPackageId, nuGetPackageVersion, assemblyPath);
							}
						}
						// embedded jars (EmbeddedJar, EmbeddedReferenceJar)
						else if (name.EndsWith (".jar", StringComparison.InvariantCultureIgnoreCase)) {
							// SAFETY: resource comes from this local reader. The synchronous copy and
							// stream disposal finish before pe's enclosing using exits, also on failure.
							using (var stream = unsafe (pe.GetEmbeddedResourceStream (resource))) {
								AddJar (jars, importsDir, name, assemblyPath, nuGetPackageId: nuGetPackageId, nuGetPackageVersion: nuGetPackageVersion);
								updated |= Files.CopyIfStreamChanged (stream, Files.GetArchiveExtractionPath (TaskEnvironment.Fallback.GetAbsolutePath (importsDir), name), TaskEnvironment.Fallback);
							}
						}
						// embedded native libraries
						else if (name == "__AndroidNativeLibraries__.zip") {
							List<string> files = new List<string> ();
							// SAFETY: resource comes from this local reader. Extraction and both nested
							// disposals complete before pe is disposed, including exceptions and early returns.
							using (var stream = unsafe (pe.GetEmbeddedResourceStream (resource)))
							using (var zip = new ZipArchive (stream, ZipArchiveMode.Read)) {
								try {
									updated |= Files.ExtractAll (zip, TaskEnvironment.Fallback.GetAbsolutePath (nativeimportsDir), TaskEnvironment.Fallback, modifyCallback: (entryFullName) => {
										files.Add (Path.GetFullPath (Path.Combine (nativeimportsDir, entryFullName)));
										return entryFullName
											.Replace ("native_library_imports\\", "")
											.Replace ("native_library_imports/", "");
									}, deleteCallback: (fileToDelete) => {
										return !files.Contains (fileToDelete);
									}, log: Log);
								} catch (PathTooLongException ex) {
									Log.LogCodedError ("XA4303", Properties.Resources.XA4303, assemblyPath, ex);
									return;
								} catch (NotSupportedException ex) {
									Log.LogCodedError ("XA4303", Properties.Resources.XA4303, assemblyPath, ex);
									return;
								}
							}
						}
						// embedded AndroidResourceLibrary archive
						else if (name == "__AndroidLibraryProjects__.zip") {
							// temporarily extracted directory will look like:
							//    __library_projects__/[dllname]/[library_project_imports | jlibs]/bin
							// SAFETY: resource comes from this local reader. Extraction and both nested
							// disposals complete before pe is disposed, including exceptions and early returns.
							using (var stream = unsafe (pe.GetEmbeddedResourceStream (resource)))
							using (var zip = new ZipArchive (stream, ZipArchiveMode.Read)) {
								try {
									updated |= Files.ExtractAll (zip, TaskEnvironment.Fallback.GetAbsolutePath (importsDir), TaskEnvironment.Fallback, modifyCallback: (entryFullName) => {
										var path = entryFullName
											.Replace ("library_project_imports\\", "")
											.Replace ("library_project_imports/", "");
										if (path.EndsWith (".jar", StringComparison.OrdinalIgnoreCase)) {
											AddJar (jars, importsDir, path, assemblyPath, nuGetPackageId, nuGetPackageVersion);
										}
										return path;
									}, deleteCallback: (fileToDelete) => {
										return !jars.ContainsKey (fileToDelete);
									}, log: Log);
								} catch (PathTooLongException ex) {
									Log.LogCodedError ("XA4303", Properties.Resources.XA4303, assemblyPath, ex);
									return;
								} catch (NotSupportedException ex) {
									Log.LogCodedError ("XA4303", Properties.Resources.XA4303, assemblyPath, ex);
									return;
								}
							}

							// We used to *copy* the resources to overwrite other resources,
							// which resulted in missing resource issue.
							// Here we replaced copy with use of '-S' option and made it to work.
							if (Directory.Exists (resDir)) {
								var taskItem = new TaskItem (Path.GetFullPath (resDir), new Dictionary<string, string> {
									[OriginalFile] = assemblyPath,
									[NuGetPackageId] = nuGetPackageId,
									[NuGetPackageVersion] = nuGetPackageVersion,
								});
								if (bool.TryParse (assemblyItem.GetMetadata (AndroidSkipResourceProcessing), out skip) && skip)
									taskItem.SetMetadata (AndroidSkipResourceProcessing, "True");
								resolvedResourceDirectories.Add (taskItem);
							}
							if (Directory.Exists (assetsDir)) {
								resolvedAssetDirectories.Add (new TaskItem (Path.GetFullPath (assetsDir), new Dictionary<string, string> {
									[OriginalFile] = assemblyPath,
									[NuGetPackageId] = nuGetPackageId,
									[NuGetPackageVersion] = nuGetPackageVersion,
								}));
							}
						}
					}
				}

				if (Directory.Exists (importsDir)) {
					// Delete unknown files in the top directory of importsDir
					foreach (var file in Directory.EnumerateFiles (importsDir, "*")) {
						var fullPath = Path.GetFullPath (file);
						if (file.StartsWith ("__AndroidEnvironment__", StringComparison.OrdinalIgnoreCase) && !resolvedEnvironments.Any (x => x.ItemSpec == fullPath)) {
							Log.LogDebugMessage ($"Deleting unknown AndroidEnvironment file: {Path.GetFileName (file)}");
							File.Delete (fullPath);
							updated = true;
						} else if (file.EndsWith (".jar", StringComparison.OrdinalIgnoreCase) && !jars.ContainsKey (fullPath)) {
							Log.LogDebugMessage ($"Deleting unknown jar: {Path.GetFileName (file)}");
							File.Delete (fullPath);
							updated = true;
						}
					}
					if (assemblyHash != stampHash) {
						Log.LogDebugMessage ($"Saving hash to {stamp}, changes: {updated}");
						//NOTE: if the hash is different we always want to write the file, but preserve the timestamp if no changes
						WriteAllText (stamp, assemblyHash, preserveTimestamp: !updated);
					}
				}
			}
			var aarPaths = new Dictionary<string, List<string>> (StringComparer.OrdinalIgnoreCase);
			var exactAarPaths = new HashSet<string> (StringComparer.Ordinal);
			foreach (var aarFile in AarLibraries ?? []) {
				var aarFullPath = Path.GetFullPath (aarFile.ItemSpec);
				if (!exactAarPaths.Add (aarFullPath) || !File.Exists (aarFullPath))
					continue;
				if (aarPaths.TryGetValue (aarFullPath, out var equivalentPaths)) {
					var actualCasePath = GetPathWithActualCase (aarFullPath);
					bool isDuplicate = false;
					for (int i = 0; i < equivalentPaths.Count; i++) {
						var existingPath = GetPathWithActualCase (equivalentPaths [i]);
						equivalentPaths [i] = existingPath;
						if (StringComparer.Ordinal.Equals (existingPath, actualCasePath))
							isDuplicate = true;
					}
					if (isDuplicate)
						continue;
					aarFullPath = actualCasePath;
					equivalentPaths.Add (aarFullPath);
				} else {
					aarPaths.Add (aarFullPath, [aarFullPath]);
				}
				string aarIdentityName = assemblyMap.GetLibraryImportDirectoryNameForAssembly (aarFullPath);
				string outDirForDll = Path.Combine (OutputImportDirectory, aarIdentityName);
				string importsDir = Path.Combine (outDirForDll, ImportsDirectory);
				string resDir = Path.Combine (importsDir, "res");
				string rTxt = Path.Combine (importsDir, "R.txt");
				string assetsDir = Path.Combine (importsDir, "assets");
				string proguardFile = Path.Combine (importsDir, "proguard.txt");
				string nuGetPackageId = aarFile.GetMetadata (NuGetPackageId) ?? "";
				string nuGetPackageVersion = aarFile.GetMetadata (NuGetPackageVersion) ?? "";
				extractedDirectories.Add (new TaskItem (outDirForDll, new Dictionary<string, string> {
					[OriginalFile] = aarFile.ItemSpec,
					[NuGetPackageId] = nuGetPackageId,
					[NuGetPackageVersion] = nuGetPackageVersion,
				}));

				bool updated = false;
				string aarHash = Files.HashFile (TaskEnvironment.Fallback.GetAbsolutePath (aarFile.ItemSpec));
				string stamp = Path.Combine (outdir, aarIdentityName + ".stamp");
				string? stampHash = File.Exists (stamp) ? File.ReadAllText (stamp) : null;
				if (aarHash == stampHash) {
					Log.LogDebugMessage ("Skipped {0}: extracted files are up to date", aarFile.ItemSpec);
					if (Directory.Exists (importsDir)) {
						foreach (var file in Directory.EnumerateFiles (importsDir, "*.jar", SearchOption.AllDirectories)) {
							AddJar (jars, Path.GetFullPath (file), nuGetPackageId: nuGetPackageId, nuGetPackageVersion: nuGetPackageVersion);
						}
					}
					if (Directory.Exists (resDir) || File.Exists (rTxt)) {
						var skipProcessing = aarFile.GetMetadata (AndroidSkipResourceProcessing);
						if (skipProcessing.IsNullOrEmpty ()) {
							skipProcessing = "True";
						}
						resolvedResourceDirectories.Add (new TaskItem (Path.GetFullPath (resDir), new Dictionary<string, string> {
							[OriginalFile] = aarFullPath,
							[AndroidSkipResourceProcessing] = skipProcessing,
							[NuGetPackageId] = nuGetPackageId,
							[NuGetPackageVersion] = nuGetPackageVersion,
						}));
					}
					if (Directory.Exists (assetsDir))
						resolvedAssetDirectories.Add (new TaskItem  (Path.GetFullPath (assetsDir), new Dictionary<string, string> {
							[OriginalFile] = aarFullPath,
							[NuGetPackageId] = nuGetPackageId,
							[NuGetPackageVersion] = nuGetPackageVersion,
						}));
					if (AndroidApplication && File.Exists (proguardFile)) {
						proguardConfigFiles.Add (new TaskItem (Path.GetFullPath (proguardFile), new Dictionary<string, string> {
							[OriginalFile] = aarFullPath,
							[NuGetPackageId] = nuGetPackageId,
							[NuGetPackageVersion] = nuGetPackageVersion,
						}));
					}
					continue;
				}

				Log.LogDebugMessage ($"Refreshing {aarFile.ItemSpec}");

				// temporarily extracted directory will look like:
				// _lp_/[aarFile]

				using (var zip = MonoAndroidHelper.ReadZipFile (aarFile.ItemSpec)) {
					try {
						updated |= Files.ExtractAll (zip, TaskEnvironment.Fallback.GetAbsolutePath (importsDir), TaskEnvironment.Fallback, modifyCallback: (entryFullName) => {
							var entryFileName = Path.GetFileName (entryFullName);
							var entryPath = Path.GetDirectoryName (entryFullName);
							if (entryFileName.StartsWith ("internal_impl", StringComparison.InvariantCulture)) {
								var hash = Files.HashString (entryFileName);
								var jar = Path.Combine (entryPath, $"internal_impl-{hash}.jar");
								AddJar (jars, importsDir, jar, aarFullPath, nuGetPackageId: nuGetPackageId, nuGetPackageVersion: nuGetPackageVersion);
								return jar;
							}
							if (entryFullName.EndsWith (".jar", StringComparison.OrdinalIgnoreCase)) {
								AddJar (jars, importsDir, entryFullName, aarFullPath, nuGetPackageId: nuGetPackageId, nuGetPackageVersion: nuGetPackageVersion);
							} else if (entryFullName.StartsWith (".net/env/", StringComparison.OrdinalIgnoreCase) ||
									entryFullName.StartsWith (".net\\env\\", StringComparison.OrdinalIgnoreCase)) {
								var fullPath = Files.GetArchiveExtractionPath (TaskEnvironment.Fallback.GetAbsolutePath (importsDir), entryFullName);
								resolvedEnvironments.Add (new TaskItem (fullPath, new Dictionary<string, string> {
									[OriginalFile] = aarFile.ItemSpec,
									[NuGetPackageId] = nuGetPackageId,
									[NuGetPackageVersion] = nuGetPackageVersion,
								}));
							}
							return entryFullName;
						}, deleteCallback: (fileToDelete) => {
							return !jars.ContainsKey (fileToDelete);
						}, skipCallback: Files.ShouldSkipEntryInAar, log: Log);

						if (Directory.Exists (importsDir) && aarHash != stampHash) {
							Log.LogDebugMessage ($"Saving hash to {stamp}, changes: {updated}");
							//NOTE: if the hash is different we always want to write the file, but preserve the timestamp if no changes
							WriteAllText (stamp, aarHash, preserveTimestamp: !updated);
						}
					} catch (PathTooLongException ex) {
						Log.LogErrorFromException (new PathTooLongException ($"Error extracting resources from \"{aarFile.ItemSpec}\"", ex));
					}
				}
				if (Directory.Exists (resDir) || File.Exists (rTxt)) {
					var skipProcessing = aarFile.GetMetadata (AndroidSkipResourceProcessing);
					if (skipProcessing.IsNullOrEmpty ()) {
						skipProcessing = "True";
					}
					resolvedResourceDirectories.Add (new TaskItem (Path.GetFullPath (resDir), new Dictionary<string, string> {
						[OriginalFile] = aarFullPath,
						[AndroidSkipResourceProcessing] = skipProcessing,
						[NuGetPackageId] = nuGetPackageId,
						[NuGetPackageVersion] = nuGetPackageVersion,
					}));
				}
				if (Directory.Exists (assetsDir))
					resolvedAssetDirectories.Add (new TaskItem (Path.GetFullPath (assetsDir), new Dictionary<string, string> {
						[OriginalFile] = aarFullPath,
						[NuGetPackageId] = nuGetPackageId,
						[NuGetPackageVersion] = nuGetPackageVersion,
					}));
				if (AndroidApplication && File.Exists (proguardFile)) {
					proguardConfigFiles.Add (new TaskItem (Path.GetFullPath (proguardFile), new Dictionary<string, string> {
						[OriginalFile] = aarFullPath,
						[NuGetPackageId] = nuGetPackageId,
						[NuGetPackageVersion] = nuGetPackageVersion,
					}));
				}
			}
		}

		static string GetPathWithActualCase (string path)
		{
			var fullPath = Path.GetFullPath (path);
			var currentPath = Path.GetPathRoot (fullPath);
			if (currentPath.IsNullOrEmpty ())
				return fullPath;
			foreach (var component in fullPath.Substring (currentPath.Length).Split ([Path.DirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)) {
				string? matchingEntry = null;
				try {
					foreach (var entry in Directory.EnumerateFileSystemEntries (currentPath)) {
						var entryName = Path.GetFileName (entry);
						if (string.Equals (entryName, component, StringComparison.Ordinal)) {
							matchingEntry = entryName;
							break;
						}
						if (matchingEntry.IsNullOrEmpty () && string.Equals (entryName, component, StringComparison.OrdinalIgnoreCase))
							matchingEntry = entryName;
					}
				} catch (UnauthorizedAccessException) {
					return fullPath;
				}
				if (matchingEntry.IsNullOrEmpty ())
					return fullPath;
				currentPath = Path.Combine (currentPath, matchingEntry);
			}
			return currentPath;
		}

		static void AddJar (IDictionary<string, ITaskItem> jars, string destination, string path, string? originalFile = null, string? nuGetPackageId = null, string? nuGetPackageVersion = null)
		{
			var fullPath = Files.GetArchiveExtractionPath (TaskEnvironment.Fallback.GetAbsolutePath (destination), path);
			AddJar (jars, fullPath, originalFile: originalFile, nuGetPackageId: nuGetPackageId, nuGetPackageVersion: nuGetPackageVersion);
		}

		static void AddJar (IDictionary<string, ITaskItem> jars, string fullPath, string? originalFile = null, string? nuGetPackageId = null, string? nuGetPackageVersion = null)
		{
			if (!jars.ContainsKey (fullPath)) {
				jars.Add (fullPath, new TaskItem (fullPath, new Dictionary<string, string?> {
					[OriginalFile] = originalFile,
					[NuGetPackageId] = nuGetPackageId,
					[NuGetPackageVersion] = nuGetPackageVersion,
				}));
			}
		}

		void WriteAllText (string path, string contents, bool preserveTimestamp)
		{
			if (preserveTimestamp && File.Exists (path)) {
				var timestamp = File.GetLastWriteTimeUtc (path);
				File.WriteAllText (path, contents);
				File.SetLastWriteTimeUtc (path, timestamp);
			} else {
				File.WriteAllText (path, contents);
			}
		}
	}
}
