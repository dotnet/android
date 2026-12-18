using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using Microsoft.Android.Build.Tasks;
using Microsoft.Android.Sdk.TrimmableTypeMap;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Xamarin.Android.Tasks;
using Properties = Xamarin.Android.Tasks.Properties;

namespace Microsoft.Android.Tasks;

[MSBuildMultiThreadableTask]
public class GenerateTrimmableTypeMap : MultithreadedAndroidTask
{
	static readonly string [] DefaultFrameworkAssemblyNames = [
		"Java.Interop",
		"Mono.Android",
	];

	sealed class MSBuildTrimmableTypeMapLogger (TaskLoggingHelper log) : ITrimmableTypeMapLogger
	{
		public void LogNoJavaPeerTypesFound () =>
			log.LogMessage (MessageImportance.Low, "No Java peer types found, skipping typemap generation.");
		public void LogJavaPeerScanInfo (int assemblyCount, int peerCount) =>
			log.LogMessage (MessageImportance.Low, $"Scanned {assemblyCount} assemblies, found {peerCount} Java peer types.");
		public void LogGeneratingJcwFilesInfo (int jcwPeerCount, int totalPeerCount) =>
			log.LogMessage (MessageImportance.Low, $"Generating JCW files for {jcwPeerCount} types (filtered from {totalPeerCount} total).");
		public void LogDeferredRegistrationTypesInfo (int typeCount) =>
			log.LogMessage (MessageImportance.Low, $"Found {typeCount} Application/Instrumentation types for deferred registration.");
		public void LogGeneratedTypeMapAssemblyInfo (string assemblyName, int typeCount) =>
			log.LogMessage (MessageImportance.Low, $"  {assemblyName}: {typeCount} types");
		public void LogGeneratedRootTypeMapInfo (int assemblyReferenceCount) =>
			log.LogMessage (MessageImportance.Low, $"  Root: {assemblyReferenceCount} per-assembly refs");
		public void LogGeneratedTypeMapAssembliesInfo (int assemblyCount) =>
			log.LogMessage (MessageImportance.Low, $"Generated {assemblyCount} typemap assemblies.");
		public void LogGeneratedJcwFilesInfo (int sourceCount) =>
			log.LogMessage (MessageImportance.Low, $"Generated {sourceCount} JCW Java source files.");
		public void LogRootingManifestReferencedTypeInfo (string javaTypeName, string managedTypeName) =>
			log.LogMessage (MessageImportance.Low, $"Rooting manifest-referenced type '{javaTypeName}' ({managedTypeName}) as unconditional.");
		public void LogManifestReferencedTypeNotFoundWarning (string javaTypeName) =>
			log.LogCodedWarning ("XA4250", Properties.Resources.XA4250, javaTypeName);
		public void LogInvalidManifestPlaceholderWarning (string placeholders) =>
			log.LogCodedWarning ("XA1010", Properties.Resources.XA1010, placeholders);
		public void LogActivityAliasTargetNotFoundWarning (string targetActivity) =>
			log.LogCodedWarning ("XA4228", Properties.Resources.XA4228, targetActivity);
		public void LogUnresolvableJavaPeerSkippedWarning (
			string managedTypeName,
			string assemblyName,
			string unresolvedTypeName,
			string unresolvedAssemblyName,
			string unresolvedAssemblyPath) =>
			log.LogCodedWarning ("XA4257", Properties.Resources.XA4257, managedTypeName, assemblyName, unresolvedTypeName, unresolvedAssemblyName, unresolvedAssemblyPath);
		public void LogInvalidJavaNameError (string javaName, string invalidIdentifier) =>
			log.LogCodedError ("XA4258", Properties.Resources.XA4258, javaName, invalidIdentifier);
		public void LogDuplicateJavaTypeError (string javaName) =>
			log.LogCodedError ("XA4215", Properties.Resources.XA4215, javaName);
		public void LogDuplicateJavaTypeDetailsError (string javaName, string managedTypeName) =>
			log.LogCodedError ("XA4215", Properties.Resources.XA4215_Details, javaName, managedTypeName);
		public void LogExportFieldWithParametersError () =>
			log.LogCodedError ("XA4205", Java.Interop.Localization.Resources.JavaCallableWrappers_XA4205);
		public void LogExportOnGenericTypeError () =>
			log.LogCodedError ("XA4206", Java.Interop.Localization.Resources.JavaCallableWrappers_XA4206);
		public void LogExportFieldOnGenericTypeError () =>
			log.LogCodedError ("XA4207", Java.Interop.Localization.Resources.JavaCallableWrappers_XA4207);
		public void LogExportFieldReturnsVoidError () =>
			log.LogCodedError ("XA4208", Java.Interop.Localization.Resources.JavaCallableWrappers_XA4208);
		public void LogUnsupportedExportSignatureError (string memberName, string managedTypeName) =>
			log.LogCodedError ("XA4263", Properties.Resources.XA4263, memberName, managedTypeName);
		public void LogAmbiguousConstructorSignatureError (string managedTypeName, string jniSignature) =>
			log.LogCodedError ("XA4259", Properties.Resources.XA4259, managedTypeName, jniSignature);
		public void LogUnsupportedConstructorParameterTypeError (string managedTypeName, string parameterType) =>
			log.LogCodedError ("XA4260", Properties.Resources.XA4260, managedTypeName, parameterType);
		public void LogMissingBaseConstructorError (string managedTypeName, string jniSignature) =>
			log.LogCodedError ("XA4261", Properties.Resources.XA4261, managedTypeName, jniSignature);
		public void LogInvalidSuperArgumentsStringError (string managedTypeName, string superArgumentsString) =>
			log.LogCodedError ("XA4262", Properties.Resources.XA4262, managedTypeName, superArgumentsString);
		public void LogRidSpecificCallbackMetadataMismatchError (string assemblyName, string firstPath, string secondPath) =>
			log.LogCodedError ("XA4266", Properties.Resources.XA4266, assemblyName, firstPath, secondPath);
		public void LogCustomJavaObjectError (string managedTypeName) =>
			log.LogError ("{0}", $"XA4212: {string.Format (CultureInfo.CurrentCulture, Properties.Resources.XA4212, managedTypeName)}");
		public void LogCustomJavaObjectWarning (string managedTypeName) =>
			log.LogWarning ("{0}", $"XA4212: {string.Format (CultureInfo.CurrentCulture, Properties.Resources.XA4212, managedTypeName)}");
	}

	public override string TaskPrefix => "GTT";

	static readonly object scanCacheLock = new ();

	[Required]
	public ITaskItem [] ResolvedAssemblies { get; set; } = [];
	public ITaskItem [] ResolvedFrameworkAssemblies { get; set; } = [];
	public string [] FrameworkAssemblyNames { get; set; } = [];
	[Required]
	public string OutputDirectory { get; set; } = "";
	[Required]
	public string JavaSourceOutputDirectory { get; set; } = "";
	public string? JavaSourceInputDirectory { get; set; }
	public string? RetainedJavaTypesFile { get; set; }
	public ITaskItem []? UserJavaSourceFiles { get; set; }
	public ITaskItem []? JavaLibraryFiles { get; set; }
	public bool DisableOrphanedJavaPeerPruning { get; set; }
	[Required]
	public string TargetFrameworkVersion { get; set; } = "";

	public string? AcwMapOutputFile { get; set; }

	// Java names of the interface peers. R8 keeps 'implements' for these interfaces.
	public string? JavaInterfacesOutputFile { get; set; }

	public string? ApplicationRegistrationOutputFile { get; set; }

	public string? GeneratedAssembliesListFile { get; set; }
	public string? TypeMapFingerprintsFile { get; set; }

	/// <summary>
	/// Optional cache recording, for each generated Java source, the identity of its content and
	/// the size and timestamp of the file written. Unchanged sources whose output file still
	/// matches are then verified with a file-system stat instead of being reopened and hashed.
	/// </summary>
	public string? JavaSourcesCacheFile { get; set; }

	public string? ManifestTemplate { get; set; }

	public string? CustomViewMapFile { get; set; }

	public string? MergedAndroidManifestOutput { get; set; }

	public string? PackageName { get; set; }
	public string? ApplicationLabel { get; set; }
	public string? VersionCode { get; set; }
	public string? VersionName { get; set; }
	public string? AndroidApiLevel { get; set; }
	public string? SupportedOSPlatformVersion { get; set; }
	public string? RuntimeProviderJavaName { get; set; }
	public bool Debug { get; set; }
	public bool NeedsInternet { get; set; }
	public bool EmbedAssemblies { get; set; }
	public string? PackageNamingPolicy { get; set; }

	public string []? ManifestPlaceholders { get; set; }
	public string? ApplicationJavaClass { get; set; }
	public ITaskItem [] LibraryManifests { get; set; } = [];
	public ITaskItem [] ManifestOverlays { get; set; } = [];
	public bool GenerateTypeMapAssemblies { get; set; } = true;
	public bool IncludeBuiltInValueTypeUniverses { get; set; }
	public bool CleanJavaSourceOutputDirectory { get; set; }

	/// <summary>
	/// When true (the default, from <c>$(AndroidErrorOnCustomJavaObject)</c>), a managed class
	/// that implements <c>Android.Runtime.IJavaObject</c> without deriving from a Java peer is
	/// reported as the XA4212 error; otherwise it is reported as a warning.
	/// </summary>
	public bool ErrorOnCustomJavaObject { get; set; } = true;

	[Output]
	public ITaskItem [] GeneratedAssemblies { get; set; } = [];
	[Output]
	public ITaskItem [] GeneratedJavaFiles { get; set; } = [];
	[Output]
	public ITaskItem [] DeletedJavaFiles { get; set; } = [];
	[Output]
	public string[]? AdditionalProviderSources { get; set; }

	public override bool RunTask ()
	{
		var systemRuntimeVersion = ParseTargetFrameworkVersion (TargetFrameworkVersion);
		var frameworkAssemblyPaths = new HashSet<string> (
			ResolvedFrameworkAssemblies.Select (i => Path.GetFullPath (TaskEnvironment.GetAbsolutePath (i.ItemSpec).Value)),
			StringComparer.OrdinalIgnoreCase);
		var assemblyInputs = ResolvedAssemblies
			.GroupBy (i => Path.GetFullPath (TaskEnvironment.GetAbsolutePath (i.ItemSpec).Value), StringComparer.OrdinalIgnoreCase)
			.Select (g => (
				Path: g.Key,
				IsFrameworkAssembly: frameworkAssemblyPaths.Contains (g.Key) || g.Any (IsFrameworkAssemblyItem)))
			.ToList ();
		var frameworkAssemblyNames = new HashSet<string> (DefaultFrameworkAssemblyNames, StringComparer.OrdinalIgnoreCase);
		foreach (var assemblyName in FrameworkAssemblyNames) {
			frameworkAssemblyNames.Add (assemblyName);
		}
		if (CleanJavaSourceOutputDirectory && !JavaSourceInputDirectory.IsNullOrEmpty ()) {
			var inputDirectory = Path.TrimEndingDirectorySeparator (Path.GetFullPath (TaskEnvironment.GetAbsolutePath (JavaSourceInputDirectory).Value));
			var outputDirectory = Path.TrimEndingDirectorySeparator (Path.GetFullPath (TaskEnvironment.GetAbsolutePath (JavaSourceOutputDirectory).Value));
			if (string.Equals (inputDirectory, outputDirectory, StringComparison.OrdinalIgnoreCase)) {
				Log.LogCodedError ("XA4254", Properties.Resources.XA4254, inputDirectory, outputDirectory);
				return false;
			}
		}

		Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (OutputDirectory));
		var javaSourceOutputDirectory = TaskEnvironment.GetAbsolutePath (JavaSourceOutputDirectory);
		string[]? priorJavaSnapshot = null;
		if (CleanJavaSourceOutputDirectory) {
			// Capture the previously generated set before wiping it, so DeleteStaleJavaSources can
			// report which Java sources are no longer produced (e.g. a type that was trimmed away).
			// An empty snapshot (first run, nothing to wipe) still routes through the snapshot-diff
			// path so clean mode is handled consistently.
			if (Directory.Exists (javaSourceOutputDirectory)) {
				priorJavaSnapshot = Directory.GetFiles (javaSourceOutputDirectory, "*.java", SearchOption.AllDirectories);
				Directory.Delete (javaSourceOutputDirectory, recursive: true);
			} else {
				priorJavaSnapshot = [];
			}
		}
		Directory.CreateDirectory (javaSourceOutputDirectory);

		var peReaders = new List<PEReader> ();
		var assemblies = new List<AssemblyInput> ();
		var typeMapAssemblyNames = new List<string> ();
		var typeMapFingerprints = new SortedDictionary<string, string> (StringComparer.Ordinal);
		var priorTypeMapFingerprints = ReadTypeMapFingerprints ();
		TrimmableTypeMapResult? result = null;
		try {
			foreach (var (path, isFrameworkAssembly) in assemblyInputs) {
				var peReader = new PEReader (File.OpenRead (TaskEnvironment.GetAbsolutePath (path)));
				peReaders.Add (peReader);
				if (!peReader.HasMetadata) {
					continue;
				}
				var mdReader = peReader.GetMetadataReader ();
				if (!mdReader.IsAssembly) {
					continue;
				}
				var assemblyName = mdReader.GetString (mdReader.GetAssemblyDefinition ().Name);
				assemblies.Add (new AssemblyInput (assemblyName, path, peReader));
				if (isFrameworkAssembly) {
					frameworkAssemblyNames.Add (assemblyName);
				}
			}

			ManifestConfig? manifestConfig = null;
			if (!MergedAndroidManifestOutput.IsNullOrEmpty () && !PackageName.IsNullOrEmpty ()) {
				var libraryManifestPaths = new List<string> ();
				foreach (var item in LibraryManifests) {
					string path = TaskEnvironment.GetAbsolutePath (item.ItemSpec);
					if (File.Exists (path)) {
						libraryManifestPaths.Add (path);
					}
				}
				var manifestOverlayPaths = new List<string> ();
				foreach (var item in ManifestOverlays) {
					string path = TaskEnvironment.GetAbsolutePath (item.ItemSpec);
					if (File.Exists (path)) {
						manifestOverlayPaths.Add (path);
					}
				}
				manifestConfig = new ManifestConfig (
					PackageName: PackageName,
					ApplicationLabel: ApplicationLabel,
					VersionCode: VersionCode,
					VersionName: VersionName,
					AndroidApiLevel: AndroidApiLevel,
					SupportedOSPlatformVersion: SupportedOSPlatformVersion,
					RuntimeProviderJavaName: RuntimeProviderJavaName,
					Debug: Debug,
					NeedsInternet: NeedsInternet,
					EmbedAssemblies: EmbedAssemblies,
					ManifestPlaceholders: ManifestPlaceholders,
					ApplicationJavaClass: ApplicationJavaClass,
					LibraryManifestPaths: libraryManifestPaths,
					ManifestOverlayPaths: manifestOverlayPaths);
			}

			var scanCache = GetScanCache ();
			var priorScanStatistics = scanCache?.LastStatistics;
			var generator = new TrimmableTypeMapGenerator (new MSBuildTrimmableTypeMapLogger (Log)) {
				ScanCache = scanCache,
			};

			XDocument? manifestTemplate = null;
			if (!ManifestTemplate.IsNullOrEmpty ()) {
				var manifestPath = TaskEnvironment.GetAbsolutePath (ManifestTemplate);
				if (File.Exists (manifestPath)) {
					manifestTemplate = XDocument.Load (manifestPath);
				}
			}
			IReadOnlyCollection<string>? customViewTypeNames = CustomViewMapFile.IsNullOrEmpty ()
				? null
				: LoadCustomViewTypeNames (CustomViewMapFile, TaskEnvironment);

			result = generator.Execute (
				assemblies,
				systemRuntimeVersion,
				frameworkAssemblyNames,
				useSharedTypemapUniverse: !Debug,
				manifestConfig: manifestConfig,
				manifestTemplate: manifestTemplate,
				packageNamingPolicy: PackageNamingPolicy,
				generateTypeMapAssemblies: GenerateTypeMapAssemblies,
				errorOnCustomJavaObject: ErrorOnCustomJavaObject,
				customViewTypeNames: customViewTypeNames,
				collectMarshalMethodsForNonAcw: false,
				includeBuiltInValueTypeUniverses: IncludeBuiltInValueTypeUniverses,
				shouldGenerateTypeMapAssembly: TypeMapFingerprintsFile.IsNullOrEmpty () ? null : ShouldGenerateTypeMapAssembly);
			if (scanCache?.LastStatistics is { } scanStatistics && !ReferenceEquals (scanStatistics, priorScanStatistics)) {
				Log.LogDebugMessage ($"Java peer scan cache: reused {scanStatistics.ReusedAssemblyCount}, scanned {scanStatistics.ScannedAssemblyCount}, indexed {scanStatistics.IndexedAssemblyCount} of {scanStatistics.AssemblyCount} assemblies.");
			}
			if (Log.HasLoggedErrors) {
				return false;
			}

			if (GenerateTypeMapAssemblies) {
				if (TypeMapFingerprintsFile.IsNullOrEmpty ()) {
					typeMapAssemblyNames.AddRange (result.GeneratedAssemblies.Select (assembly => assembly.Name));
				}
				GeneratedAssemblies = WriteAssembliesToDisk (result.GeneratedAssemblies, typeMapAssemblyNames);
				WriteGeneratedAssembliesListFile (GeneratedAssemblies);
				WriteTypeMapFingerprints (typeMapFingerprints);
			}
			var javaSourcesCache = ReadJavaSourcesCache ();
			HashSet<string> orphanedPeers = [];
			if (JavaSourceInputDirectory.IsNullOrEmpty ()) {
				GeneratedJavaFiles = WriteJavaSourcesToDisk (result.GeneratedJavaSources, javaSourcesCache);
			} else {
				orphanedPeers = FindOrphanedJavaPeers (result.AllPeers, JavaSourceInputDirectory);
				GeneratedJavaFiles = CopyJavaSourcesFromInputDirectory (result.GeneratedJavaSources, javaSourcesCache, orphanedPeers);
			}
			WriteJavaSourcesCache (javaSourcesCache);
			DeletedJavaFiles = DeleteStaleJavaSources (GeneratedJavaFiles, priorJavaSnapshot);

			// Write manifest to disk if generated
			if (result.Manifest is not null && !MergedAndroidManifestOutput.IsNullOrEmpty ()) {
				var manifestPath = TaskEnvironment.GetAbsolutePath (MergedAndroidManifestOutput);
				var manifestDir = Path.GetDirectoryName (manifestPath);
				if (!manifestDir.IsNullOrEmpty ()) {
					Directory.CreateDirectory (manifestDir);
				}
				using (var ms = new MemoryStream ()) {
					result.Manifest.Document.Save (ms);
					ms.Position = 0;
					Files.CopyIfStreamChanged (ms, manifestPath, TaskEnvironment);
				}
				AdditionalProviderSources = result.Manifest.AdditionalProviderSources;
			}

			// Write merged acw-map.txt if requested
			if (!AcwMapOutputFile.IsNullOrEmpty ()) {
				var acwPath = TaskEnvironment.GetAbsolutePath (AcwMapOutputFile);
				var acwDirectory = Path.GetDirectoryName (acwPath);
				if (!acwDirectory.IsNullOrEmpty ()) {
					Directory.CreateDirectory (acwDirectory);
				}
				using (var sw = MemoryStreamPool.Shared.CreateStreamWriter ()) {
					AcwMapWriter.Write (sw, result.AllPeers.Where (peer => !orphanedPeers.Contains (peer.JavaName)));
					sw.Flush ();
					Files.CopyIfStreamChanged (sw.BaseStream, acwPath, TaskEnvironment);
				}
				Log.LogDebugMessage ($"Wrote merged acw-map.txt with {result.AllPeers.Count} types to {AcwMapOutputFile}.");
			}

			if (!JavaInterfacesOutputFile.IsNullOrEmpty ()) {
				using var sw = MemoryStreamPool.Shared.CreateStreamWriter ();
				AcwMapWriter.WriteInterfaces (sw, result.AllPeers);
				sw.Flush ();
				Files.CopyIfStreamChanged (sw.BaseStream, TaskEnvironment.GetAbsolutePath (JavaInterfacesOutputFile), TaskEnvironment);
			}

			// Generate ApplicationRegistration.java with registerNatives calls for
			// Application/Instrumentation types whose static initializers were skipped.
			if (!ApplicationRegistrationOutputFile.IsNullOrEmpty ()) {
				var appRegPath = TaskEnvironment.GetAbsolutePath (ApplicationRegistrationOutputFile);
				var appRegDir = Path.GetDirectoryName (appRegPath);
				if (!appRegDir.IsNullOrEmpty ()) {
					Directory.CreateDirectory (appRegDir);
				}
				Files.CopyIfStringChanged (TrimmableTypeMapGenerator.GenerateApplicationRegistrationJava (result.ApplicationRegistrationTypes), appRegPath);
				Log.LogDebugMessage ($"Generated ApplicationRegistration.java with {result.ApplicationRegistrationTypes.Count} deferred registration(s).");
			}
		} finally {
			if (result is not null) {
				foreach (var assembly in result.GeneratedAssemblies) {
					assembly.Content.Dispose ();
				}
			}
			foreach (var peReader in peReaders) {
				peReader.Dispose ();
			}
		}

		return !Log.HasLoggedErrors;

		bool ShouldGenerateTypeMapAssembly (string assemblyName, byte [] fingerprint)
		{
			typeMapAssemblyNames.Add (assemblyName);
			string fingerprintText = Files.ToHexString (fingerprint);
			typeMapFingerprints.Add (assemblyName, fingerprintText);
			string outputPath = TaskEnvironment.GetAbsolutePath (Path.Combine (OutputDirectory, assemblyName + ".dll"));
			bool generate = !File.Exists (outputPath) ||
				!priorTypeMapFingerprints.TryGetValue (assemblyName, out var priorFingerprint) ||
				!string.Equals (fingerprintText, priorFingerprint, StringComparison.Ordinal);
			Log.LogDebugMessage ($"  {assemblyName}: {(generate ? "changed, generating" : "unchanged, skipping emission")}");
			return generate;
		}
	}

	internal Dictionary<string, string> ReadTypeMapFingerprints ()
	{
		var fingerprints = new Dictionary<string, string> (StringComparer.Ordinal);
		if (TypeMapFingerprintsFile.IsNullOrEmpty ()) {
			return fingerprints;
		}
		var fingerprintsPath = TaskEnvironment.GetAbsolutePath (TypeMapFingerprintsFile);
		if (!File.Exists (fingerprintsPath)) {
			return fingerprints;
		}
		try {
			foreach (var line in File.ReadLines (fingerprintsPath)) {
				int separator = line.IndexOf ('\t');
				if (separator <= 0 || separator == line.Length - 1) {
					Log.LogDebugMessage ($"Ignoring invalid trimmable typemap fingerprint cache '{TypeMapFingerprintsFile}'.");
					return new Dictionary<string, string> (StringComparer.Ordinal);
				}
				fingerprints [line.Substring (0, separator)] = line.Substring (separator + 1);
			}
		} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
			Log.LogDebugMessage ($"Could not read trimmable typemap fingerprint cache '{TypeMapFingerprintsFile}': {ex.Message}");
			fingerprints.Clear ();
		}
		return fingerprints;
	}

	void WriteTypeMapFingerprints (IReadOnlyDictionary<string, string> fingerprints)
	{
		if (TypeMapFingerprintsFile.IsNullOrEmpty ()) {
			return;
		}
		var fingerprintsPath = TaskEnvironment.GetAbsolutePath (TypeMapFingerprintsFile);
		var directory = Path.GetDirectoryName (fingerprintsPath);
		if (!directory.IsNullOrEmpty ()) {
			Directory.CreateDirectory (directory);
		}
		var text = fingerprints.Count == 0
			? ""
			: string.Join (Environment.NewLine, fingerprints.Select (entry => $"{entry.Key}\t{entry.Value}")) + Environment.NewLine;
		Files.CopyIfStringChanged (text, fingerprintsPath);
	}

	static bool IsFrameworkAssemblyItem (ITaskItem item) =>
		string.Equals (item.GetMetadata ("FrameworkAssembly"), bool.TrueString, StringComparison.OrdinalIgnoreCase) ||
		string.Equals (item.GetMetadata ("FrameworkReferenceName"), "Microsoft.Android", StringComparison.Ordinal) ||
		item.GetMetadata ("FrameworkReferenceName").StartsWith ("Microsoft.NETCore.", StringComparison.OrdinalIgnoreCase) ||
		item.GetMetadata ("NuGetPackageId").StartsWith ("Microsoft.NETCore.App.Runtime.", StringComparison.OrdinalIgnoreCase) ||
		// The Microsoft.Android.net[version] NuGets
		item.GetMetadata ("NuGetPackageId").StartsWith ("Microsoft.Android.net", StringComparison.OrdinalIgnoreCase);

	internal static IReadOnlyCollection<string> LoadCustomViewTypeNames (string mapFile, TaskEnvironment? taskEnvironment = null)
	{
		taskEnvironment ??= TaskEnvironment.Fallback;
		var typeNames = new HashSet<string> (StringComparer.Ordinal);
		if (!File.Exists (taskEnvironment.GetAbsolutePath (mapFile))) {
			return typeNames;
		}
		foreach (var line in File.ReadLines (taskEnvironment.GetAbsolutePath (mapFile))) {
			if (line.IsNullOrWhiteSpace ()) {
				continue;
			}
			int separator = line.IndexOf (';');
			if (separator <= 0 || separator == line.Length - 1) {
				throw new InvalidDataException ($"Invalid custom view map entry '{line}' in '{mapFile}'.");
			}
			typeNames.Add (line.Substring (0, separator));
		}
		return typeNames;
	}

	void WriteGeneratedAssembliesListFile (IReadOnlyList<ITaskItem> assemblies)
	{
		if (GeneratedAssembliesListFile.IsNullOrEmpty ()) {
			return;
		}

		var listPath = TaskEnvironment.GetAbsolutePath (GeneratedAssembliesListFile);
		var directory = Path.GetDirectoryName (listPath);
		if (!directory.IsNullOrEmpty ()) {
			Directory.CreateDirectory (directory);
		}

		var text = assemblies.Count == 0
			? ""
			: string.Join (Environment.NewLine, assemblies.Select (a => a.ItemSpec)) + Environment.NewLine;
		Files.CopyIfStringChanged (text, listPath);
	}

	HashSet<string> FindOrphanedJavaPeers (IReadOnlyList<JavaPeerInfo> peers, string javaSourceInputDirectory)
	{
		if (DisableOrphanedJavaPeerPruning || RetainedJavaTypesFile.IsNullOrEmpty () || UserJavaSourceFiles?.Length > 0 || JavaLibraryFiles?.Length > 0) {
			return [];
		}

		var retained = File.ReadLines (TaskEnvironment.GetAbsolutePath (RetainedJavaTypesFile)).ToHashSet (StringComparer.Ordinal);
		var orphaned = peers
			.GroupBy (peer => peer.JavaName, StringComparer.Ordinal)
			.Where (group => group.All (peer => !peer.DoNotGenerateAcw && !peer.IsInterface && !peer.IsAbstract &&
				!peer.CannotRegisterInStaticConstructor && !retained.Contains (peer.JavaName) &&
				peer.MarshalMethods.All (method => method.IsConstructor) && !peer.JavaConstructors.Any (constructor => constructor.HasMatchingManagedCtor)))
			.Select (group => group.Key)
			.ToHashSet (StringComparer.Ordinal);

		var referencesByJavaName = new Dictionary<string, HashSet<string>> (StringComparer.Ordinal);
		foreach (var peer in peers) {
			if (!referencesByJavaName.TryGetValue (peer.JavaName, out var references)) {
				references = new HashSet<string> (StringComparer.Ordinal);
				referencesByJavaName.Add (peer.JavaName, references);
				string sourcePath = TaskEnvironment.GetAbsolutePath (Path.Combine (
					javaSourceInputDirectory,
					peer.JavaName.Replace ('/', Path.DirectorySeparatorChar) + ".java"));
				if (File.Exists (sourcePath)) {
					AddJavaTextReferences (File.ReadAllText (sourcePath), peer.JavaName, references);
				}
			}
			AddJavaPeerReferences (peer, references);
		}

		var orphanedNamesByReference = new Dictionary<string, HashSet<string>> (StringComparer.Ordinal);
		foreach (string javaName in orphaned) {
			AddJavaNameAlias (orphanedNamesByReference, javaName, javaName);
			AddJavaNameAlias (orphanedNamesByReference, javaName.Replace ('/', '.'), javaName);
			AddJavaNameAlias (orphanedNamesByReference, javaName.Replace ('/', '.').Replace ('$', '.'), javaName);
		}

		var pending = new Queue<string> (
			peers.Select (peer => peer.JavaName).Where (javaName => !orphaned.Contains (javaName)).Distinct (StringComparer.Ordinal));
		while (pending.Count > 0) {
			string javaName = pending.Dequeue ();
			if (!referencesByJavaName.TryGetValue (javaName, out var references)) {
				continue;
			}
			foreach (string reference in references) {
				if (!orphanedNamesByReference.TryGetValue (reference, out var referencedNames)) {
					continue;
				}
				foreach (string referencedName in referencedNames) {
					if (orphaned.Remove (referencedName)) {
						pending.Enqueue (referencedName);
					}
				}
			}
		}

		return orphaned;
	}

	static void AddJavaNameAlias (Dictionary<string, HashSet<string>> aliases, string alias, string javaName)
	{
		if (!aliases.TryGetValue (alias, out var names)) {
			names = new HashSet<string> (StringComparer.Ordinal);
			aliases.Add (alias, names);
		}
		names.Add (javaName);
	}

	static void AddJavaPeerReferences (JavaPeerInfo peer, HashSet<string> references)
	{
		if (peer.BaseJavaName is not null) {
			references.Add (peer.BaseJavaName);
		}
		foreach (string interfaceName in peer.ImplementedInterfaceJavaNames) {
			references.Add (interfaceName);
		}
		foreach (var annotation in peer.Annotations) {
			AddJavaAnnotationReferences (annotation, peer.JavaName, references);
		}
		foreach (var method in peer.MarshalMethods) {
			AddJavaTypeReferences (method.JniSignature, references);
			if (method.SuperArgumentsString is not null) {
				AddJavaTextReferences (method.SuperArgumentsString, peer.JavaName, references);
			}
			if (method.ThrownNames is not null) {
				references.UnionWith (method.ThrownNames);
			}
			foreach (var annotation in method.Annotations) {
				AddJavaAnnotationReferences (annotation, peer.JavaName, references);
			}
		}
		foreach (var constructor in peer.JavaConstructors) {
			AddJavaTypeReferences (constructor.JniSignature, references);
			if (constructor.SuperArgumentsString is not null) {
				AddJavaTextReferences (constructor.SuperArgumentsString, peer.JavaName, references);
			}
			if (constructor.ThrownNames is not null) {
				references.UnionWith (constructor.ThrownNames);
			}
			foreach (var annotation in constructor.Annotations) {
				AddJavaAnnotationReferences (annotation, peer.JavaName, references);
			}
		}
		foreach (var field in peer.JavaFields) {
			string javaTypeName = field.JavaTypeName;
			while (javaTypeName.EndsWith ("[]", StringComparison.Ordinal)) {
				javaTypeName = javaTypeName [..^2];
			}
			references.Add (javaTypeName);
			foreach (var annotation in field.Annotations) {
				AddJavaAnnotationReferences (annotation, peer.JavaName, references);
			}
		}
	}

	static void AddJavaAnnotationReferences (JavaAnnotationInfo annotation, string javaName, HashSet<string> references)
	{
		references.Add (annotation.Name);
		foreach (var property in annotation.Properties) {
			AddJavaTextReferences (property.Value, javaName, references);
		}
	}

	static void AddJavaTextReferences (string text, string javaName, HashSet<string> references)
	{
		int packageSeparator = javaName.LastIndexOf ('/');
		string packageName = packageSeparator < 0 ? "" : javaName [..(packageSeparator + 1)];
		int position = 0;
		char quote = '\0';
		while (position < text.Length) {
			if (quote != '\0') {
				if (text [position] == '\\') {
					position += Math.Min (2, text.Length - position);
					continue;
				}
				if (text [position] == quote) {
					quote = '\0';
					position++;
					continue;
				}
			} else if (text [position] == '"' || text [position] == '\'') {
				quote = text [position++];
				continue;
			} else if (text [position] == '/' && position + 1 < text.Length) {
				if (text [position + 1] == '/' || text [position + 1] == '*') {
					position = SkipJavaWhitespaceAndComments (text, position, skipComments: true);
					continue;
				}
			}

			if (!IsJavaIdentifierStart (text [position])) {
				position++;
				continue;
			}

			int start = position++;
			while (position < text.Length && IsJavaIdentifierPart (text [position])) {
				position++;
			}
			string simpleName = text [start..position];
			string qualifiedName = simpleName;
			references.Add (packageName + simpleName);
			while (position < text.Length) {
				int separatorPosition = SkipJavaWhitespaceAndComments (text, position, skipComments: quote == '\0');
				if (separatorPosition >= text.Length || text [separatorPosition] != '.') {
					break;
				}

				int segmentStart = SkipJavaWhitespaceAndComments (text, separatorPosition + 1, skipComments: quote == '\0');
				if (segmentStart >= text.Length || !IsJavaIdentifierStart (text [segmentStart])) {
					break;
				}
				position = segmentStart + 1;
				while (position < text.Length && IsJavaIdentifierPart (text [position])) {
					position++;
				}
				qualifiedName += "." + text [segmentStart..position];
				references.Add (qualifiedName);
				references.Add (packageName.Replace ('/', '.') + qualifiedName);
			}
		}
	}

	static int SkipJavaWhitespaceAndComments (string text, int position, bool skipComments)
	{
		while (position < text.Length) {
			if (char.IsWhiteSpace (text [position])) {
				position++;
				continue;
			}
			if (!skipComments || text [position] != '/' || position + 1 >= text.Length) {
				break;
			}
			if (text [position + 1] == '/') {
				position += 2;
				while (position < text.Length && text [position] != '\r' && text [position] != '\n') {
					position++;
				}
				continue;
			}
			if (text [position + 1] == '*') {
				int commentEnd = text.IndexOf ("*/", position + 2, StringComparison.Ordinal);
				if (commentEnd < 0) {
					return text.Length;
				}
				position = commentEnd + 2;
				continue;
			}
			break;
		}
		return position;
	}

	static bool IsJavaIdentifierStart (char value) =>
		JavaNameValidator.IsSupportedIdentifierStart (value);

	static bool IsJavaIdentifierPart (char value) =>
		JavaNameValidator.IsSupportedIdentifierPart (value);

	static void AddJavaTypeReferences (string jniSignature, HashSet<string> references)
	{
		int position = 0;
		while ((position = jniSignature.IndexOf ('L', position)) >= 0) {
			int end = jniSignature.IndexOf (';', position);
			if (end < 0) {
				return;
			}
			references.Add (jniSignature [(position + 1)..end]);
			position = end + 1;
		}
	}

	ITaskItem [] CopyJavaSourcesFromInputDirectory (IReadOnlyList<GeneratedJavaSource> javaSources, GeneratedFileCache cache, HashSet<string> orphanedPeers)
	{
		var items = new List<ITaskItem> ();
		foreach (var source in javaSources) {
			if (orphanedPeers.Count != 0 && orphanedPeers.Contains (source.RelativePath [..^".java".Length])) {
				continue;
			}
			AbsolutePath inputPath = TaskEnvironment.GetAbsolutePath (Path.Combine (JavaSourceInputDirectory ?? "", source.RelativePath));
			if (!File.Exists (inputPath)) {
				Log.LogCodedError ("XA4255", Properties.Resources.XA4255, inputPath);
				continue;
			}

			string outputPath = Path.Combine (JavaSourceOutputDirectory, source.RelativePath);
			AbsolutePath physicalOutputPath = TaskEnvironment.GetAbsolutePath (outputPath);
			string sourceKey = GeneratedFileCache.GetFileKey (inputPath);
			if (!cache.IsUpToDate (source.RelativePath, sourceKey, physicalOutputPath)) {
				string? dir = Path.GetDirectoryName (physicalOutputPath);
				if (!string.IsNullOrEmpty (dir)) {
					Directory.CreateDirectory (dir);
				}
				using (var stream = File.OpenRead (inputPath)) {
					Files.CopyIfStreamChanged (stream, physicalOutputPath, TaskEnvironment);
				}
				cache.Record (source.RelativePath, sourceKey, physicalOutputPath);
			}
			items.Add (new TaskItem (outputPath));
		}
		return items.ToArray ();
	}

	ITaskItem [] WriteAssembliesToDisk (IReadOnlyList<GeneratedAssembly> assemblies, IReadOnlyList<string> assemblyNames)
	{
		var generatedByName = assemblies.ToDictionary (assembly => assembly.Name, StringComparer.Ordinal);
		var items = new List<ITaskItem> ();
		foreach (var assemblyName in assemblyNames) {
			string outputPath = Path.Combine (OutputDirectory, assemblyName + ".dll");
			if (generatedByName.TryGetValue (assemblyName, out var assembly)) {
				Files.CopyIfStreamChanged (assembly.Content, TaskEnvironment.GetAbsolutePath (outputPath), TaskEnvironment);
				Log.LogDebugMessage ($"  {assemblyName}: written");
			}
			items.Add (new TaskItem (outputPath));
		}
		return items.ToArray ();
	}

	ITaskItem [] WriteJavaSourcesToDisk (IReadOnlyList<GeneratedJavaSource> javaSources, GeneratedFileCache cache)
	{
		var items = new List<ITaskItem> ();
		foreach (var source in javaSources) {
			string outputPath = Path.Combine (JavaSourceOutputDirectory, source.RelativePath);
			AbsolutePath physicalOutputPath = TaskEnvironment.GetAbsolutePath (outputPath);
			using (var sw = MemoryStreamPool.Shared.CreateStreamWriter ()) {
				sw.Write (source.Content);
				sw.Flush ();
				string sourceKey = Files.HashStream (sw.BaseStream);
				if (!cache.IsUpToDate (source.RelativePath, sourceKey, physicalOutputPath)) {
					string? dir = Path.GetDirectoryName (physicalOutputPath);
					if (!string.IsNullOrEmpty (dir)) {
						Directory.CreateDirectory (dir);
					}
					Files.CopyIfStreamChanged (sw.BaseStream, physicalOutputPath, TaskEnvironment);
					cache.Record (source.RelativePath, sourceKey, physicalOutputPath);
				}
			}
			items.Add (new TaskItem (outputPath));
		}
		return items.ToArray ();
	}

	GeneratedFileCache ReadJavaSourcesCache ()
	{
		if (JavaSourcesCacheFile.IsNullOrEmpty ()) {
			return new GeneratedFileCache ();
		}
		var cachePath = TaskEnvironment.GetAbsolutePath (JavaSourcesCacheFile);
		try {
			return GeneratedFileCache.Read (cachePath);
		} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
			Log.LogDebugMessage ($"Could not read generated Java sources cache '{JavaSourcesCacheFile}': {ex.Message}");
			return new GeneratedFileCache ();
		}
	}

	void WriteJavaSourcesCache (GeneratedFileCache cache)
	{
		if (JavaSourcesCacheFile.IsNullOrEmpty ()) {
			return;
		}
		var cachePath = TaskEnvironment.GetAbsolutePath (JavaSourcesCacheFile);
		var directory = Path.GetDirectoryName (cachePath);
		if (!directory.IsNullOrEmpty ()) {
			Directory.CreateDirectory (directory);
		}
		Files.CopyIfStringChanged (cache.ToText (), cachePath);
	}

	// Removes generated Java sources from a previous build that the current generation pass
	// no longer produces (for example when a managed type is removed or trimmed away). Returns
	// the deleted files (with RelativePath metadata) so the targets can force Java recompilation.
	//
	// When the output directory was wiped before generation (CleanJavaSourceOutputDirectory), the
	// stale files are already gone from disk; the previous contents are supplied via
	// priorJavaSnapshot and the difference against the freshly generated set is reported.
	// Otherwise the directory is scanned and any file the current pass did not produce is deleted.
	ITaskItem [] DeleteStaleJavaSources (IReadOnlyCollection<ITaskItem> generatedJavaFiles, string[]? priorJavaSnapshot)
	{
		// GeneratedJavaFiles can be incomplete after an error (for example XA4255 when a
		// pre-trim source is missing). The build will fail, but keep the last known-good output
		// set intact rather than pruning files based on a partial result.
		if (Log.HasLoggedErrors) {
			return [];
		}

		var expectedFiles = new HashSet<string> (
			generatedJavaFiles.Select (i => Path.GetFullPath (TaskEnvironment.GetAbsolutePath (i.ItemSpec).Value)),
			Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		var deleted = new List<ITaskItem> ();

		if (priorJavaSnapshot is not null) {
			foreach (var path in priorJavaSnapshot) {
				var fullPath = Path.GetFullPath (TaskEnvironment.GetAbsolutePath (path).Value);
				if (expectedFiles.Contains (fullPath)) {
					continue;
				}

				Log.LogDebugMessage ($"Post-trim regeneration no longer produces generated Java source '{fullPath}'.");
				deleted.Add (CreateDeletedJavaItem (fullPath));
			}

			return deleted.ToArray ();
		}

		foreach (var path in Directory.EnumerateFiles (TaskEnvironment.GetAbsolutePath (JavaSourceOutputDirectory), "*.java", SearchOption.AllDirectories)) {
			var fullPath = Path.GetFullPath (TaskEnvironment.GetAbsolutePath (path).Value);
			if (expectedFiles.Contains (fullPath)) {
				continue;
			}

			File.Delete (fullPath);
			Log.LogDebugMessage ($"Deleted stale generated Java source '{fullPath}'.");
			deleted.Add (CreateDeletedJavaItem (fullPath));
		}

		return deleted.ToArray ();
	}

	TaskItem CreateDeletedJavaItem (string fullPath)
	{
		var item = new TaskItem (fullPath);
		item.SetMetadata ("RelativePath", Path.GetRelativePath (TaskEnvironment.GetAbsolutePath (JavaSourceOutputDirectory), fullPath));
		return item;
	}

	/// <summary>
	/// Returns the in-memory scan cache for this output directory, which a reused MSBuild node
	/// keeps across builds. Only the pre-trim pass uses it; the post-trim pass scans freshly
	/// linked assemblies on every run.
	/// </summary>
	JavaPeerScanCache? GetScanCache ()
	{
		if (!GenerateTypeMapAssemblies || !JavaSourceInputDirectory.IsNullOrEmpty () || BuildEngine4 is not { } engine) {
			return null;
		}
		var key = ($"{nameof (GenerateTrimmableTypeMap)}.{nameof (JavaPeerScanCache)}",
			TaskEnvironment.GetAbsolutePath (OutputDirectory).GetCanonicalForm ().Value);
		lock (scanCacheLock) {
			var cache = engine.GetRegisteredTaskObjectAssemblyLocal<JavaPeerScanCache> (key, RegisteredTaskObjectLifetime.AppDomain);
			if (cache is null) {
				cache = new JavaPeerScanCache ();
				engine.RegisterTaskObjectAssemblyLocal (key, cache, RegisteredTaskObjectLifetime.AppDomain, allowEarlyCollection: true);
			}
			return cache;
		}
	}

	static Version ParseTargetFrameworkVersion (string tfv)
	{
		if (tfv.Length > 0 && (tfv [0] == 'v' || tfv [0] == 'V')) {
			tfv = tfv.Substring (1);
		}
		if (Version.TryParse (tfv, out var version)) {
			return version;
		}
		throw new ArgumentException ($"Cannot parse TargetFrameworkVersion '{tfv}' as a Version.");
	}
}
