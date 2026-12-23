using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Xml.Linq;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

public class TrimmableTypeMapGenerator
{
	readonly ITrimmableTypeMapLogger logger;

	static readonly HashSet<string> RequiredFrameworkDeferredRegistrationTypes = new (StringComparer.Ordinal) {
		"android/app/Application",
		"android/app/Instrumentation",
	};

	public TrimmableTypeMapGenerator (ITrimmableTypeMapLogger logger)
	{
		this.logger = logger ?? throw new ArgumentNullException (nameof (logger));
	}

	/// <summary>
	/// Optional cache of per-assembly scan results reused across <see cref="Execute"/> calls.
	/// </summary>
	public JavaPeerScanCache? ScanCache { get; init; }

	/// <summary>
	/// Runs the full generation pipeline: scan assemblies, generate typemap
	/// assemblies, generate JCW Java sources, and optionally generate an application manifest.
	/// No file IO is performed — all results are returned in memory.
	/// </summary>
	/// <param name="collectMarshalMethodsForNonAcw">
	/// Set to <see langword="false"/> when callers do not consume method metadata for types
	/// that cannot generate Java callable wrappers.
	/// </param>
	/// <param name="shouldGenerateTypeMapAssembly">
	/// Optional incremental-build callback. It receives each output assembly name and a
	/// content-model fingerprint, and returns whether that assembly should be emitted.
	/// Assemblies skipped by the callback are omitted from
	/// <see cref="TrimmableTypeMapResult.GeneratedAssemblies"/>. When omitted, all typemap
	/// assemblies are generated.
	/// </param>
	public TrimmableTypeMapResult Execute (
		IReadOnlyList<AssemblyInput> assemblies,
		Version systemRuntimeVersion,
		HashSet<string> frameworkAssemblyNames,
		bool useSharedTypemapUniverse = false,
		ManifestConfig? manifestConfig = null,
		XDocument? manifestTemplate = null,
		string? packageNamingPolicy = null,
		bool generateTypeMapAssemblies = true,
		bool errorOnCustomJavaObject = true,
		IReadOnlyCollection<string>? customViewTypeNames = null,
		bool collectMarshalMethodsForNonAcw = true,
		bool includeBuiltInValueTypeUniverses = false,
		Func<string, byte [], bool>? shouldGenerateTypeMapAssembly = null)
	{
		_ = assemblies ?? throw new ArgumentNullException (nameof (assemblies));
		_ = systemRuntimeVersion ?? throw new ArgumentNullException (nameof (systemRuntimeVersion));
		_ = frameworkAssemblyNames ?? throw new ArgumentNullException (nameof (frameworkAssemblyNames));
		var (allPeers, assemblyManifestInfo) = ScanAssemblies (
			assemblies,
			packageNamingPolicy,
			frameworkAssemblyNames,
			errorOnCustomJavaObject,
			collectMarshalMethodsForNonAcw);
		var manifestForRooting = PrepareManifestForRooting (manifestTemplate, manifestConfig);
		if (allPeers.Count == 0) {
			if (ValidateJavaNames (allPeers, manifestConfig?.ApplicationJavaClass, manifestForRooting)) {
				logger.LogNoJavaPeerTypesFound ();
			}
			return new TrimmableTypeMapResult ([], [], allPeers);
		}
		MarkFrameworkAssemblyPeers (allPeers, frameworkAssemblyNames);
		ManifestGenerator.ValidateApplicationDeclarations (allPeers, assemblyManifestInfo);
		bool validConstructors = ValidateConstructors (allPeers);

		RootCustomViewTypes (allPeers, customViewTypeNames);
		var assemblyManifestComponentNames = GetAssemblyManifestComponentNames (assemblyManifestInfo, manifestConfig);
		RootManifestReferencedTypes (
			allPeers,
			manifestForRooting,
			manifestConfig?.ApplicationJavaClass,
			assemblyManifestComponentNames);
		RootAssemblyApplicationTypeReferences (allPeers, assemblyManifestInfo.ApplicationProperties);
		PropagateDeferredRegistrationToBaseClasses (allPeers);
		PropagateCannotRegisterToDescendants (allPeers);
		bool validJavaNames = ValidateJavaNames (allPeers, manifestConfig?.ApplicationJavaClass, manifestForRooting);
		if (!validConstructors || !validJavaNames) {
			return new TrimmableTypeMapResult ([], [], allPeers);
		}

		var generatedAssemblies = generateTypeMapAssemblies
			? GenerateTypeMapAssemblies (
				allPeers,
				systemRuntimeVersion,
				useSharedTypemapUniverse,
				shouldGenerateTypeMapAssembly,
				includeBuiltInValueTypeUniverses)
			: [];
		var jcwPeers = allPeers.Where (ShouldGenerateJcw).ToList ();
		logger.LogGeneratingJcwFilesInfo (jcwPeers.Count, allPeers.Count);
		var generatedJavaSources = GenerateJcwJavaSources (jcwPeers, manifestConfig?.ApplicationJavaClass);

		var appRegTypes = CollectApplicationRegistrationTypes (allPeers);
		if (appRegTypes.Count > 0) {
			logger.LogDeferredRegistrationTypesInfo (appRegTypes.Count);
		}

		var manifest = manifestConfig is not null
			? GenerateManifest (allPeers, assemblyManifestInfo, manifestConfig, manifestTemplate)
			: null;

		return new TrimmableTypeMapResult (generatedAssemblies, generatedJavaSources, allPeers, manifest, appRegTypes);
	}

	public static string GenerateApplicationRegistrationJava (IReadOnlyList<string> registrationTypes)
	{
		var sb = new StringBuilder ();
		sb.AppendLine ("package net.dot.android;");
		sb.AppendLine ();
		sb.AppendLine ("public class ApplicationRegistration {");
		sb.AppendLine ();
		sb.AppendLine ("\tpublic static android.content.Context Context;");
		sb.AppendLine ();
		sb.AppendLine ("\tpublic static void registerApplications ()");
		sb.AppendLine ("\t{");
		foreach (var javaClassName in registrationTypes) {
			sb.AppendLine (CultureInfo.InvariantCulture, $"\t\tmono.android.Runtime.registerNatives ({javaClassName}.class);");
		}
		sb.AppendLine ("\t}");
		sb.AppendLine ("}");
		return sb.ToString ();
	}

	static List<string> GetAssemblyManifestComponentNames (AssemblyManifestInfo assemblyManifestInfo, ManifestConfig? manifestConfig)
	{
		var names = new List<string> ();
		if (assemblyManifestInfo.ApplicationProperties?.TryGetValue ("Name", out var applicationName) == true &&
		    applicationName is string applicationNameString) {
			names.Add (applicationNameString);
		}
		names.AddRange (assemblyManifestInfo.Instrumentations.Select (instrumentation => instrumentation.Name));

		if (names.Count == 0 || manifestConfig is null) {
			return names;
		}

		var doc = new XDocument (new XElement ("manifest",
			names.Select (name => new XElement ("instrumentation", new XAttribute (ManifestConstants.AttName, name)))));
		ManifestGenerator.ApplyPlaceholders (doc, manifestConfig.ManifestPlaceholders, manifestConfig.PackageName);

		var resolvedNames = new List<string> (names.Count);
		foreach (var element in doc.Descendants ("instrumentation")) {
			if (element.Attribute (ManifestConstants.AttName) is { } nameAttribute) {
				resolvedNames.Add (nameAttribute.Value.Replace ("@PACKAGE_NAME@", manifestConfig.PackageName, StringComparison.Ordinal));
			}
		}
		return resolvedNames;
	}

	internal static void RootCustomViewTypes (List<JavaPeerInfo> allPeers, IReadOnlyCollection<string>? customViewTypeNames)
	{
		if (customViewTypeNames is null || customViewTypeNames.Count == 0) {
			return;
		}

		var names = new HashSet<string> (customViewTypeNames, StringComparer.Ordinal);
		foreach (var peer in allPeers) {
			if (names.Contains (peer.ManagedTypeName) ||
					names.Contains (JniSignatureHelper.JniNameToJavaBinaryName (peer.JavaName)) ||
					names.Contains (JniSignatureHelper.JniNameToJavaBinaryName (peer.CompatJniName))) {
				peer.IsUnconditional = true;
			}
		}
	}

	internal static void RootAssemblyApplicationTypeReferences (
		List<JavaPeerInfo> allPeers,
		IReadOnlyDictionary<string, object?>? applicationProperties)
	{
		if (applicationProperties is null) {
			return;
		}

		foreach (var propertyName in new [] { "BackupAgent", "ManageSpaceActivity" }) {
			if (applicationProperties.TryGetValue (propertyName, out var value) &&
			    value is string managedName &&
			    AssemblyLevelElementBuilder.FindPeerByAssemblyQualifiedName (allPeers, managedName) is JavaPeerInfo peer) {
				peer.IsUnconditional = true;
			}
		}
	}

	internal bool ValidateConstructors (IReadOnlyList<JavaPeerInfo> peers)
	{
		bool valid = true;
		foreach (var peer in peers) {
			if (peer.IsFrameworkAssembly || !ShouldGenerateJcw (peer)) {
				continue;
			}
			foreach (var diagnostic in peer.ConstructorDiagnostics) {
				valid = false;
				switch (diagnostic.Kind) {
					case ConstructorDiagnosticKind.AmbiguousJniSignature:
						logger.LogAmbiguousConstructorSignatureError (peer.ManagedTypeName, diagnostic.Detail);
						break;
					case ConstructorDiagnosticKind.UnsupportedParameterType:
						logger.LogUnsupportedConstructorParameterTypeError (peer.ManagedTypeName, diagnostic.Detail);
						break;
					case ConstructorDiagnosticKind.MissingBaseConstructor:
						logger.LogMissingBaseConstructorError (peer.ManagedTypeName, diagnostic.Detail);
						break;
					case ConstructorDiagnosticKind.InvalidSuperArgumentsString:
						logger.LogInvalidSuperArgumentsStringError (peer.ManagedTypeName, diagnostic.Detail);
						break;
					default:
						throw new InvalidOperationException ($"Unknown constructor diagnostic kind '{diagnostic.Kind}'.");
				}
			}
		}
		return valid;
	}

	internal bool ValidateJavaNames (
		IReadOnlyList<JavaPeerInfo> peers,
		string? applicationJavaClass = null,
		XDocument? manifest = null)
	{
		bool valid = true;
		var reportedNames = new HashSet<string> (StringComparer.Ordinal);
		var generatedPeerNames = peers.Where (ShouldGenerateJcw)
			.Select (peer => peer.JavaName).ToHashSet (StringComparer.Ordinal);
		foreach (var group in peers
				.Where (ShouldGenerateJcw)
				.GroupBy (peer => peer.JavaName, StringComparer.Ordinal)
				.OrderBy (group => group.Key, StringComparer.Ordinal)) {
			var firstAssemblyName = group.First ().AssemblyName;
			if (group.All (peer => string.Equals (peer.AssemblyName, firstAssemblyName, StringComparison.Ordinal))) {
				continue;
			}

			var javaName = JniSignatureHelper.JniNameToJavaBinaryName (group.Key);
			logger.LogDuplicateJavaTypeError (javaName);
			foreach (var peer in group
					.OrderBy (peer => peer.ManagedTypeName, StringComparer.Ordinal)
					.ThenBy (peer => peer.AssemblyName, StringComparer.Ordinal)) {
				logger.LogDuplicateJavaTypeDetailsError (javaName, $"{peer.ManagedTypeName}, {peer.AssemblyName}");
			}
			valid = false;
		}
		if (applicationJavaClass is not null &&
				JavaNameValidator.TryGetInvalidJavaManifestTypeSegment (applicationJavaClass, out var invalidApplicationIdentifier)) {
			ReportInvalidName (applicationJavaClass, invalidApplicationIdentifier);
		}
		ValidateManifestComponentNames ();
		foreach (var peer in peers) {
			if (!ShouldGenerateJcw (peer)) {
				continue;
			}
			ReportInvalidJniName (peer.JavaName);
			if (!peer.IsAbstract && peer.ComponentAttribute is not null &&
					JavaNameValidator.TryGetInvalidJniManifestNameSegment (peer.JavaName, out var invalidManifestIdentifier)) {
				ReportInvalidName (peer.JavaName, invalidManifestIdentifier);
			}
			if (peer.CannotRegisterInStaticConstructor &&
					JavaNameValidator.TryGetInvalidJniSourceTypeSegment (peer.JavaName, out var invalidIdentifier, generatedPeerNames)) {
				ReportInvalidName (peer.JavaName, invalidIdentifier);
			}
			if (peer.BaseJavaName is not null) {
				ReportInvalidJniSourceType (peer.BaseJavaName);
			}
			foreach (var interfaceName in peer.JavaCallableWrapperInterfaceJavaNames ?? peer.ImplementedInterfaceJavaNames) {
				ReportInvalidJniSourceType (interfaceName);
			}
			foreach (var constructor in peer.JavaConstructors) {
				ValidateJniSignature (constructor.JniSignature);
				if (constructor.ThrownNames is not null) {
					foreach (var thrownName in constructor.ThrownNames) {
						if (TryGetInvalidThrownNameSegment (thrownName, out invalidIdentifier)) {
							ReportInvalidName (thrownName, invalidIdentifier);
						}
					}
				}
			}
			foreach (var method in peer.MarshalMethods) {
				if (!method.IsConstructor) {
					ValidateJniSignature (method.JniSignature);
				}
				if (method.ThrownNames is not null) {
					foreach (var thrownName in method.ThrownNames) {
						if (TryGetInvalidThrownNameSegment (thrownName, out invalidIdentifier)) {
							ReportInvalidName (thrownName, invalidIdentifier);
						}
					}
				}
			}
			foreach (var field in peer.JavaFields) {
				bool invalid = field.JniTypeName is not null
					? JavaNameValidator.TryGetInvalidJniTypeSegment (field.JniTypeName, out _, out invalidIdentifier, generatedPeerNames)
					: JavaNameValidator.TryGetInvalidJavaSourceTypeSegment (field.JavaTypeName, out invalidIdentifier);
				if (invalid) {
					ReportInvalidName (field.JavaTypeName, invalidIdentifier);
				}
			}
		}
		return valid;

		void ValidateJniSignature (string jniSignature)
		{
			foreach (var parameter in JniSignatureHelper.ParseParameters (jniSignature)) {
				ReportInvalidJniType (parameter.JniType);
			}
			ReportInvalidJniType (JniSignatureHelper.ParseReturnTypeString (jniSignature));
		}

		bool TryGetInvalidThrownNameSegment (string thrownName, out ReadOnlySpan<char> invalidIdentifier) =>
			thrownName.IndexOf ('/') >= 0 || generatedPeerNames.Contains (thrownName)
				? JavaNameValidator.TryGetInvalidJniSourceTypeSegment (thrownName, out invalidIdentifier, generatedPeerNames)
				: JavaNameValidator.TryGetInvalidJavaSourceTypeSegment (thrownName, out invalidIdentifier);

		void ValidateManifestComponentNames ()
		{
			if (manifest?.Root is not { } root) {
				return;
			}

			XNamespace androidNs = "http://schemas.android.com/apk/res/android";
			XName attName = androidNs + "name";
			string packageName = (string?) root.Attribute ("package") ?? "";
			foreach (var element in root.Descendants ()) {
				if (!ManifestConstants.ComponentElementNames.Contains (element.Name.LocalName)) {
					continue;
				}

				if (element.Name.LocalName == "activity-alias") {
					// An alias name is an arbitrary component identifier, not a Java type.
					ValidateComponentName ((string?) element.Attribute (androidNs + "targetActivity"));
				} else {
					ValidateComponentName ((string?) element.Attribute (attName));
				}
			}

			void ValidateComponentName (string? name)
			{
				if (name is not null) {
					string resolvedName = ManifestNameResolver.Resolve (name, packageName);
					if (JavaNameValidator.TryGetInvalidJavaManifestTypeSegment (resolvedName, out var invalidIdentifier)) {
						ReportInvalidName (resolvedName, invalidIdentifier);
					}
				}
			}
		}

		void ReportInvalidJniName (string jniName)
		{
			if (JavaNameValidator.TryGetInvalidJniNameSegment (jniName, out var invalidIdentifier)) {
				ReportInvalidName (jniName, invalidIdentifier);
			}
		}

		void ReportInvalidJniSourceType (string jniName)
		{
			if (JavaNameValidator.TryGetInvalidJniSourceTypeSegment (jniName, out var invalidIdentifier, generatedPeerNames)) {
				ReportInvalidName (jniName, invalidIdentifier);
			}
		}

		void ReportInvalidJniType (string jniType)
		{
			if (JavaNameValidator.TryGetInvalidJniTypeSegment (jniType, out var typeName, out var invalidIdentifier, generatedPeerNames)) {
				ReportInvalidName (typeName.ToString (), invalidIdentifier);
			}
		}

		void ReportInvalidName (string name, ReadOnlySpan<char> invalidIdentifier)
		{
			if (reportedNames.Add (name)) {
				logger.LogInvalidJavaNameError (name, invalidIdentifier.ToString ());
				valid = false;
			}
		}
	}

	internal static List<string> CollectApplicationRegistrationTypes (List<JavaPeerInfo> allPeers)
	{
		var appRegTypes = new List<string> ();
		var seen = new HashSet<string> (StringComparer.Ordinal);

		foreach (var peer in allPeers) {
			if (!peer.CannotRegisterInStaticConstructor) {
				continue;
			}

			// ApplicationRegistration.java is compiled against the app's target Android API
			// surface. Legacy framework descendants such as android.test.* may not exist there,
			// so keep only the two framework roots plus app/runtime types that participate in
			// the deferred-registration flow.
			if (peer.DoNotGenerateAcw && !RequiredFrameworkDeferredRegistrationTypes.Contains (peer.JavaName)) {
				continue;
			}

			var javaName = peer.DoNotGenerateAcw
				? JniSignatureHelper.JniNameToJavaName (peer.JavaName)
				: JniSignatureHelper.JniNameToJavaBinaryName (peer.JavaName);
			if (seen.Add (javaName)) {
				appRegTypes.Add (javaName);
			}
		}

		return appRegTypes;
	}

	static bool ShouldGenerateJcw (JavaPeerInfo peer)
	{
		if (peer.DoNotGenerateAcw || peer.IsInterface) {
			return false;
		}

		return HasNonEmptyJniNameSegments (peer.JavaName);
	}

	static bool HasNonEmptyJniNameSegments (string jniName)
	{
		if (jniName.Length == 0 || jniName [0] == '/' || jniName [jniName.Length - 1] == '/') {
			return false;
		}

		return !jniName.Contains ("//", StringComparison.Ordinal);
	}

	GeneratedManifest GenerateManifest (List<JavaPeerInfo> allPeers, AssemblyManifestInfo assemblyManifestInfo,
		ManifestConfig config, XDocument? manifestTemplate)
	{
		string minSdk = config.SupportedOSPlatformVersion ?? throw new InvalidOperationException ("SupportedOSPlatformVersion must be provided by MSBuild.");
		if (Version.TryParse (minSdk, out var sopv)) {
			minSdk = sopv.Major.ToString (System.Globalization.CultureInfo.InvariantCulture);
		}

		string targetSdk = config.AndroidApiLevel ?? throw new InvalidOperationException ("AndroidApiLevel must be provided by MSBuild.");
		if (Version.TryParse (targetSdk, out var apiVersion)) {
			targetSdk = apiVersion.Major.ToString (System.Globalization.CultureInfo.InvariantCulture);
		}

		var generator = new ManifestGenerator {
			PackageName = config.PackageName,
			ApplicationLabel = config.ApplicationLabel ?? config.PackageName,
			VersionCode = config.VersionCode ?? "",
			VersionName = config.VersionName ?? "",
			MinSdkVersion = minSdk,
			TargetSdkVersion = targetSdk,
			RuntimeProviderJavaName = config.RuntimeProviderJavaName ?? throw new InvalidOperationException ("RuntimeProviderJavaName must be provided by MSBuild."),
			AppComponentFactoryJavaName = config.AppComponentFactoryJavaName,
			Debug = config.Debug,
			NeedsInternet = config.NeedsInternet,
			EmbedAssemblies = config.EmbedAssemblies,
			ManifestPlaceholders = config.ManifestPlaceholders,
			ApplicationJavaClass = config.ApplicationJavaClass,
			LibraryManifestPaths = config.LibraryManifestPaths ?? [],
			ManifestOverlayPaths = config.ManifestOverlayPaths ?? [],
			WarnInvalidPlaceholder = placeholders => logger.LogInvalidManifestPlaceholderWarning (placeholders),
			WarnActivityAliasTargetNotFound = targetActivity => logger.LogActivityAliasTargetNotFoundWarning (targetActivity),
		};

		var (doc, providerNames) = generator.Generate (manifestTemplate, allPeers, assemblyManifestInfo);
		return new GeneratedManifest (doc, providerNames.Count > 0 ? providerNames.ToArray () : [], generator.DelegateAppComponentFactoryJavaName);
	}

	(List<JavaPeerInfo> peers, AssemblyManifestInfo manifestInfo) ScanAssemblies (
		IReadOnlyList<AssemblyInput> assemblies,
		string? packageNamingPolicy,
		HashSet<string> frameworkAssemblyNames,
		bool errorOnCustomJavaObject,
		bool collectMarshalMethodsForNonAcw)
	{
		using var scanner = new JavaPeerScanner (
			packageNamingPolicy,
			logger,
			frameworkAssemblyNames,
			errorOnCustomJavaObject,
			collectMarshalMethodsForNonAcw);
		var peers = scanner.Scan (assemblies, ScanCache);
		var manifestInfo = scanner.ScanAssemblyManifestInfo ();
		logger.LogJavaPeerScanInfo (assemblies.Count, peers.Count);
		return (peers, manifestInfo);
	}

	internal List<GeneratedAssembly> GenerateTypeMapAssemblies (
		List<JavaPeerInfo> allPeers,
		Version systemRuntimeVersion,
		bool useSharedTypemapUniverse,
		Func<string, byte [], bool>? shouldGenerateTypeMapAssembly = null,
		bool includeBuiltInValueTypeUniverses = false)
	{
		List<(string AssemblyName, List<JavaPeerInfo> Peers)> peersByAssembly;

		if (useSharedTypemapUniverse) {
			// In Release builds all per-assembly typemaps are merged into a single
			// shared universe dictionary.  Cross-assembly aliases (e.g. Java.Lang.Object
			// in Mono.Android and JavaObject in Java.Interop both mapping to
			// java/lang/Object) must be moved into the owner assembly's group so the
			// ModelBuilder can handle them as an alias group and the runtime doesn't
			// crash on duplicate keys.
			peersByAssembly = MergeCrossAssemblyAliases (allPeers);
		} else {
			// In Debug builds each typemap DLL has its own per-assembly universe, so
			// cross-assembly duplicates don't collide — simple GroupBy is sufficient.
			peersByAssembly = allPeers
				.GroupBy (p => p.AssemblyName, StringComparer.Ordinal)
				.OrderBy (g => g.Key, StringComparer.Ordinal)
				.Select (g => (g.Key, g.ToList ()))
				.ToList ();
		}

		var generatedAssemblies = new List<GeneratedAssembly> ();
		var perAssemblyNames = new List<string> ();
		var generator = new TypeMapAssemblyGenerator (systemRuntimeVersion);
		foreach (var (assemblyName, peers) in peersByAssembly) {
			string typeMapAssemblyName = $"_{assemblyName}.TypeMap";
			perAssemblyNames.Add (typeMapAssemblyName);
			var model = generator.CreateModel (peers, typeMapAssemblyName);
			// Both fingerprints come out of a single walk over the model: the incremental one
			// gates emission, the content one seeds the emitted assembly's deterministic MVID.
			var fingerprints = generator.ComputeFingerprints (model, useSharedTypemapUniverse,
				includeIncremental: shouldGenerateTypeMapAssembly is not null);
			if (shouldGenerateTypeMapAssembly is not null) {
				var fingerprint = fingerprints.Incremental ?? throw new InvalidOperationException ("Incremental fingerprint was requested but not produced.");
				if (!shouldGenerateTypeMapAssembly (typeMapAssemblyName, fingerprint)) {
					continue;
				}
			}
			var stream = generator.GenerateToStream (model, useSharedTypemapUniverse, fingerprints.Content);
			generatedAssemblies.Add (new GeneratedAssembly (typeMapAssemblyName, stream));
			logger.LogGeneratedTypeMapAssemblyInfo (typeMapAssemblyName, peers.Count);
		}
		const string rootAssemblyName = "_Microsoft.Android.TypeMaps";
		bool generateRoot = true;
		if (shouldGenerateTypeMapAssembly is not null) {
			var rootFingerprint = MetadataHelper.ComputeRootIncrementalFingerprint (
				perAssemblyNames,
				systemRuntimeVersion,
				useSharedTypemapUniverse,
				includeBuiltInValueTypeUniverses);
			generateRoot = shouldGenerateTypeMapAssembly (rootAssemblyName, rootFingerprint);
		}
		if (generateRoot) {
			var rootGenerator = new RootTypeMapAssemblyGenerator (systemRuntimeVersion);
			var rootStream = rootGenerator.GenerateToStream (
				perAssemblyNames,
				useSharedTypemapUniverse,
				includeBuiltInValueTypeUniverses);
			generatedAssemblies.Add (new GeneratedAssembly (rootAssemblyName, rootStream));
			logger.LogGeneratedRootTypeMapInfo (perAssemblyNames.Count);
		}
		logger.LogGeneratedTypeMapAssembliesInfo (generatedAssemblies.Count);
		return generatedAssemblies;
	}

	static void MarkFrameworkAssemblyPeers (List<JavaPeerInfo> allPeers, HashSet<string> frameworkAssemblyNames)
	{
		foreach (var peer in allPeers) {
			if (frameworkAssemblyNames.Contains (peer.AssemblyName)) {
				peer.IsFrameworkAssembly = true;
			}
		}
	}

	/// <summary>
	/// Groups peers by assembly, merging cross-assembly aliases into a single group.
	/// When the same JNI name appears in multiple assemblies (e.g. <c>Java.Lang.Object</c>
	/// in <c>Mono.Android</c> and <c>JavaObject</c> in <c>Java.Interop</c> both mapping
	/// to <c>java/lang/Object</c>), peers from later assemblies are moved into the owner
	/// assembly's group so the <see cref="ModelBuilder"/> can handle them as an alias group.
	/// </summary>
	/// <remarks>
	/// Ownership is determined by <c>[Register]</c> over <c>[JniTypeSignature]</c> — the
	/// canonical MCW binding type takes precedence. Among peers with the same attribute
	/// kind, the first assembly in sorted order wins.
	/// </remarks>
	internal static List<(string AssemblyName, List<JavaPeerInfo> Peers)> MergeCrossAssemblyAliases (List<JavaPeerInfo> allPeers)
	{
		var groups = new SortedDictionary<string, List<JavaPeerInfo>> (StringComparer.Ordinal);

		// Group by assembly (sorted order)
		foreach (var peer in allPeers) {
			if (!groups.TryGetValue (peer.AssemblyName, out var list)) {
				list = [];
				groups [peer.AssemblyName] = list;
			}
			list.Add (peer);
		}

		// Build JNI name → owner assembly map.
		// [Register] types take precedence over [JniTypeSignature] types.
		// Among peers of the same kind, the first assembly (sorted order) wins.
		var jniNameOwner = new Dictionary<string, (string AssemblyName, bool IsFromJniTypeSignature)> (StringComparer.Ordinal);
		foreach (var kvp in groups) {
			string assemblyName = kvp.Key;
			foreach (var peer in kvp.Value) {
				if (!jniNameOwner.TryGetValue (peer.JavaName, out var current)) {
					jniNameOwner [peer.JavaName] = (assemblyName, peer.IsFromJniTypeSignature);
				} else if (current.IsFromJniTypeSignature && !peer.IsFromJniTypeSignature) {
					// [Register] type takes ownership from [JniTypeSignature] type
					jniNameOwner [peer.JavaName] = (assemblyName, false);
				}
			}
		}

		// Move colliding peers to the owner assembly
		var movedPeers = new List<(JavaPeerInfo Peer, string TargetAssembly)> ();
		foreach (var kvp in groups) {
			string assemblyName = kvp.Key;
			foreach (var peer in kvp.Value) {
				var owner = jniNameOwner [peer.JavaName];
				if (!string.Equals (owner.AssemblyName, assemblyName, StringComparison.Ordinal)) {
					movedPeers.Add ((peer, owner.AssemblyName));
				}
			}
		}

		foreach (var moved in movedPeers) {
			groups [moved.Peer.AssemblyName].Remove (moved.Peer);
			groups [moved.TargetAssembly].Add (moved.Peer);
		}

		// Return non-empty groups
		var result = new List<(string, List<JavaPeerInfo>)> ();
		foreach (var kvp in groups) {
			if (kvp.Value.Count > 0) {
				result.Add ((kvp.Key, kvp.Value));
			}
		}
		return result;
	}

	List<GeneratedJavaSource> GenerateJcwJavaSources (List<JavaPeerInfo> allPeers, string? applicationJavaClass)
	{
		var jcwGenerator = new JcwJavaSourceGenerator ();
		var sources = jcwGenerator.GenerateContent (allPeers, applicationJavaClass);
		logger.LogGeneratedJcwFilesInfo (sources.Count);
		return sources.ToList ();
	}

	internal void RootManifestReferencedTypes (
		List<JavaPeerInfo> allPeers,
		XDocument? doc,
		string? applicationJavaClass = null,
		IReadOnlyCollection<string>? generatedComponentNames = null)
	{
		if (doc?.Root is not { } root) {
			return;
		}

		XNamespace androidNs = "http://schemas.android.com/apk/res/android";
		XName attName = androidNs + "name";
		var packageName = (string?) root.Attribute ("package") ?? "";

		var componentNames = new HashSet<string> (StringComparer.Ordinal);
		var deferredRegistrationNames = new HashSet<string> (StringComparer.Ordinal);
		var generatedNames = new HashSet<string> (StringComparer.Ordinal);
		XName toolsNodeName = (XNamespace) "http://schemas.android.com/tools" + "node";
		foreach (var element in root.Descendants ()) {
			// tools:node="remove" only tells the manifest merger to drop a library node; it doesn't reference a type.
			if ((string?) element.Attribute (toolsNodeName) == "remove") {
				continue;
			}
			switch (element.Name.LocalName) {
			case "application":
			case "activity":
			case "instrumentation":
			case "service":
			case "receiver":
			case "provider":
				var name = (string?) element.Attribute (attName);
				if (name is not null) {
					var resolvedName = ManifestNameResolver.Resolve (name, packageName);
					componentNames.Add (resolvedName);

					if (element.Name.LocalName is "application" or "instrumentation") {
						deferredRegistrationNames.Add (resolvedName);
					}
				}
				break;
			case "activity-alias":
				var targetActivity = (string?) element.Attribute (androidNs + "targetActivity");
				if (targetActivity is not null) {
					componentNames.Add (ManifestNameResolver.Resolve (targetActivity, packageName));
				}
				break;
			}
		}

		if (generatedComponentNames is not null) {
			foreach (var name in generatedComponentNames) {
				if (name.IsNullOrEmpty ()) {
					continue;
				}
				var resolvedName = ManifestNameResolver.Resolve (name, packageName);
				componentNames.Add (resolvedName);
				deferredRegistrationNames.Add (resolvedName);
				generatedNames.Add (resolvedName);
			}
		}

		if (componentNames.Count == 0) {
			return;
		}

		// Build lookup by both Java and compat dot-names. Keep '$' for nested types,
		// because manifests commonly use '$', but also include the Java source form.
		var peersByDotName = new Dictionary<string, List<JavaPeerInfo>> (StringComparer.Ordinal);
		foreach (var peer in allPeers) {
			AddJniLookupNames (peersByDotName, peer.JavaName, peer);
			if (peer.CompatJniName != peer.JavaName) {
				AddJniLookupNames (peersByDotName, peer.CompatJniName, peer);
			}
		}

		foreach (var name in componentNames) {
			if (peersByDotName.TryGetValue (name, out var peers)) {
				foreach (var peer in peers) {
					if (deferredRegistrationNames.Contains (name)) {
						peer.CannotRegisterInStaticConstructor = true;
					}

					if (!peer.IsUnconditional) {
						peer.IsUnconditional = true;
						logger.LogRootingManifestReferencedTypeInfo (name, peer.ManagedTypeName);
					}
				}
			} else {
				if (generatedNames.Contains (name)) {
					continue;
				}
				// $(AndroidApplicationJavaClass) (e.g. android.support.multidex.MultiDexApplication
				// when $(AndroidEnableMultiDex) is true) is a Java framework type with no managed
				// peer, so it is expected to be absent from the scanned assemblies — don't warn.
				if (!applicationJavaClass.IsNullOrEmpty () &&
				    string.Equals (name, ManifestNameResolver.Resolve (applicationJavaClass, packageName), StringComparison.Ordinal)) {
					continue;
				}
				logger.LogManifestReferencedTypeNotFoundWarning (name);
			}
		}
	}

	/// <summary>
	/// Propagates <see cref="JavaPeerInfo.CannotRegisterInStaticConstructor"/> up the base class chain.
	/// When a type like NUnitInstrumentation has deferred registration, its base class
	/// TestInstrumentation_1 must also defer — otherwise the base class <c>&lt;clinit&gt;</c> will call
	/// <c>registerNatives</c> before the managed runtime is ready.
	/// </summary>
	internal static void PropagateDeferredRegistrationToBaseClasses (List<JavaPeerInfo> allPeers)	{
		// In practice only 1–2 types need propagation (one Application, maybe one
		// Instrumentation), each with a short base-class chain.  A linear scan per
		// ancestor is simpler and cheaper than building a Dictionary<JavaName, List<Peer>>
		// lookup over all peers up front.
		foreach (var peer in allPeers) {
			if (peer.CannotRegisterInStaticConstructor) {
				PropagateToAncestors (peer.BaseJavaName, allPeers);
			}
		}

		static void PropagateToAncestors (string? baseJniName, List<JavaPeerInfo> allPeers)
		{
			while (baseJniName is not null) {
				string? nextBase = null;
				foreach (var basePeer in allPeers) {
					if (!string.Equals (basePeer.JavaName, baseJniName, StringComparison.Ordinal) || basePeer.DoNotGenerateAcw) {
						continue;
					}

					basePeer.CannotRegisterInStaticConstructor = true;
					nextBase = basePeer.BaseJavaName;
				}

				baseJniName = nextBase;
			}
		}
	}

	/// <summary>
	/// Propagates <see cref="JavaPeerInfo.CannotRegisterInStaticConstructor"/> DOWN
	/// from Application/Instrumentation types to all their descendants. Any subclass of
	/// an Instrumentation/Application type can be loaded by Android before the native
	/// library is ready, so it must also use the lazy __md_registerNatives pattern.
	/// </summary>
	internal static void PropagateCannotRegisterToDescendants (List<JavaPeerInfo> allPeers)
	{
		// Build a set of JavaNames that have CannotRegisterInStaticConstructor
		var cannotRegister = new HashSet<string> (StringComparer.Ordinal);
		foreach (var peer in allPeers) {
			if (peer.CannotRegisterInStaticConstructor) {
				cannotRegister.Add (peer.JavaName);
			}
		}

		// Also include the framework base types
		cannotRegister.Add ("android/app/Application");
		cannotRegister.Add ("android/app/Instrumentation");

		// Propagate to descendants: if your base is in the set, you're in the set too
		bool changed = true;
		while (changed) {
			changed = false;
			foreach (var peer in allPeers) {
				if (peer.CannotRegisterInStaticConstructor || peer.BaseJavaName is null) {
					continue;
				}
				if (cannotRegister.Contains (peer.BaseJavaName)) {
					peer.CannotRegisterInStaticConstructor = true;
					cannotRegister.Add (peer.JavaName);
					changed = true;
				}
			}
		}
	}

	static void AddPeerByDotName (Dictionary<string, List<JavaPeerInfo>> peersByDotName, string dotName, JavaPeerInfo peer)
	{
		if (!peersByDotName.TryGetValue (dotName, out var list)) {
			list = [];
			peersByDotName [dotName] = list;
		}

		list.Add (peer);
	}

	static XDocument? PrepareManifestForRooting (XDocument? manifestTemplate, ManifestConfig? manifestConfig)
	{
		if (manifestTemplate is null && manifestConfig is null) {
			return null;
		}

		var doc = manifestTemplate is not null
			? new XDocument (manifestTemplate)
			: new XDocument (
				new XElement (
					"manifest",
					new XAttribute (XNamespace.Xmlns + "android", ManifestConstants.AndroidNs.NamespaceName)));

		if (doc.Root is not { } root) {
			return doc;
		}

		if (manifestConfig is null) {
			return doc;
		}

		ManifestGenerator.ResolvePackageName (root, manifestConfig.PackageName);
		ManifestGenerator.ApplyPlaceholders (doc, manifestConfig.ManifestPlaceholders, manifestConfig.PackageName);

		if (!manifestConfig.ApplicationJavaClass.IsNullOrEmpty ()) {
			var app = root.Element ("application");
			if (app is null) {
				app = new XElement ("application");
				root.Add (app);
			}

			if (app.Attribute (ManifestConstants.AttName) is null) {
				app.SetAttributeValue (ManifestConstants.AttName, manifestConfig.ApplicationJavaClass);
			}
		}

		return doc;
	}

	static void AddJniLookupNames (Dictionary<string, List<JavaPeerInfo>> peersByDotName, string jniName, JavaPeerInfo peer)
	{
		var manifestName = JniSignatureHelper.JniNameToJavaBinaryName (jniName);
		AddPeerByDotName (peersByDotName, manifestName, peer);

		var javaSourceName = JniSignatureHelper.JniNameToJavaName (jniName);
		if (javaSourceName != manifestName) {
			AddPeerByDotName (peersByDotName, javaSourceName, peer);
		}
	}

}
