using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Generates AndroidManifest.xml from component attributes captured by the JavaPeerScanner.
/// This is the trimmable-path equivalent of ManifestDocument — it works from ComponentInfo
/// records instead of Cecil TypeDefinitions.
/// </summary>
class ManifestGenerator
{
	static readonly XNamespace AndroidNs = ManifestConstants.AndroidNs;
	static readonly XNamespace ToolsNs = "http://schemas.android.com/tools";
	static readonly XName AttName = ManifestConstants.AttName;

	int appInitOrder = 2000000000;

	public string PackageName { get; set; } = "";
	public string ApplicationLabel { get; set; } = "";
	public string VersionCode { get; set; } = "";
	public string VersionName { get; set; } = "";
	public string MinSdkVersion { get; set; } = "";
	public string TargetSdkVersion { get; set; } = "";
	public string RuntimeProviderJavaName { get; set; } = "";
	public string? AppComponentFactoryJavaName { get; set; }

	/// <summary>
	/// The factory that our <see cref="AppComponentFactoryJavaName"/> replaced and delegates to, if any.
	/// Set by <see cref="Generate"/>.
	/// </summary>
	public string? DelegateAppComponentFactoryJavaName { get; private set; }
	public bool Debug { get; set; }
	public bool NeedsInternet { get; set; }
	public bool EmbedAssemblies { get; set; }
	public IReadOnlyList<string>? ManifestPlaceholders { get; set; }
	public string? ApplicationJavaClass { get; set; }
	public IReadOnlyList<string> LibraryManifestPaths { get; set; } = [];
	public IReadOnlyList<string> ManifestOverlayPaths { get; set; } = [];
	public Action<int, string>? Warn { get; set; }
	public Action<string>? WarnInvalidPlaceholder { get; set; }
	public Action<string>? WarnActivityAliasTargetNotFound { get; set; }

	/// <summary>
	/// Generates the application manifest from an optional pre-loaded template.
	/// Returns the list of additional runtime provider class names to generate.
	/// </summary>
	public (XDocument Document, IList<string> ProviderNames) Generate (
		XDocument? manifestTemplate,
		IReadOnlyList<JavaPeerInfo> allPeers,
		AssemblyManifestInfo assemblyInfo)
	{
		var doc = manifestTemplate ?? CreateDefaultManifest ();
		var manifest = doc.Root;
		if (manifest is null) {
			throw new InvalidOperationException ("Manifest document has no root element.");
		}

		ValidateApplicationDeclarations (allPeers, assemblyInfo);
		EnsureManifestAttributes (manifest);
		// Template component names must be resolved before compat-name rewriting.
		ApplyPlaceholders (doc, ManifestPlaceholders, PackageName);
		var templateAttributes = new HashSet<XAttribute> (doc.Descendants ().Attributes ());
		var generatedAttributes = new HashSet<XAttribute> ();
		var app = EnsureApplicationElement (manifest);
		var targetSdkVersionValue = GetTargetSdkVersionValue (manifest);

		// Rewrite compat JNI names in the template to CRC names BEFORE collecting
		// existing types, so the duplicate check works correctly.
		RewriteCompatNames (manifest, allPeers);

		// Apply assembly-level [Application] properties
		if (assemblyInfo.ApplicationProperties is not null) {
			AssemblyLevelElementBuilder.ApplyApplicationProperties (
				app,
				assemblyInfo.ApplicationProperties,
				allPeers,
				Warn,
				generatedAttributes);
		}
		// The template's placeholders are already expanded, so expand the assembly-level names
		// the same way before comparing them with the template's elements.
		var replacements = GetPlaceholderReplacements (ManifestPlaceholders, PackageName);
		Func<string, string> resolveName = name => ReplacePlaceholders (name, replacements);
		AssemblyLevelElementBuilder.AddUsesLibraries (app, assemblyInfo.UsesLibraries, resolveName);
		AssemblyLevelElementBuilder.AddInstrumentations (manifest, assemblyInfo.Instrumentations, resolveName, GetCanonicalPackage (manifest));
		AssemblyLevelElementBuilder.AddAssemblyLevelElements (manifest, app, assemblyInfo, resolveName);

		var existingTypes = new HashSet<string> (
			app.Descendants ()
				.Where (IsComponentElement)
				.Select (a => (string?) a.Attribute (AttName))
				.OfType<string> (),
			StringComparer.Ordinal);

		// Map managed type names to their Java/manifest names so component properties that reference
		// other types (e.g. [Activity (ParentActivity = typeof (...))]) can be resolved.
		var managedToManifestNames = new Dictionary<string, string> (allPeers.Count, StringComparer.Ordinal);
		foreach (var peer in allPeers) {
			if (!string.IsNullOrEmpty (peer.ManagedTypeName)) {
				managedToManifestNames [peer.ManagedTypeName] = JniSignatureHelper.JniNameToJavaBinaryName (peer.JavaName);
			}
		}

		// Add components from scanned types
		foreach (var peer in allPeers) {
			if (peer.IsAbstract || peer.ComponentAttribute is null) {
				continue;
			}

			// Skip Application types (handled separately via assembly-level attribute)
			if (peer.ComponentAttribute.Kind == ComponentKind.Application) {
				ComponentElementBuilder.UpdateApplicationElement (app, peer, targetSdkVersionValue, generatedAttributes);
				AssemblyLevelElementBuilder.ApplyApplicationProperties (
					app,
					peer.ComponentAttribute.Properties,
					allPeers,
					Warn,
					generatedAttributes,
					preserveGeneratedNameWhenEmpty: true);
				continue;
			}

			if (peer.ComponentAttribute.Kind == ComponentKind.Instrumentation) {
				ComponentElementBuilder.AddInstrumentation (manifest, peer, PackageName);
				continue;
			}

			string jniName = JniSignatureHelper.JniNameToJavaBinaryName (peer.JavaName);
			if (existingTypes.Contains (jniName)) {
				continue;
			}

			var element = ComponentElementBuilder.CreateComponentElement (peer, jniName, targetSdkVersionValue, managedToManifestNames);
			if (element is not null) {
				app.Add (element);
			}
		}

		// Match legacy ManifestDocument: the application inherits the first activity's icon.
		if (app.Attribute (AndroidNs + "icon") is null &&
		    app.Element ("activity")?.Attribute (AndroidNs + "icon") is { } activityIcon) {
			app.SetAttributeValue (AndroidNs + "icon", activityIcon.Value);
		}

		// Like legacy ManifestDocument, canonicalize the package only after component names have
		// been resolved against the package as declared in the template.
		if (GetCanonicalPackage (manifest) is { } canonicalPackage) {
			manifest.SetAttributeValue ("package", canonicalPackage);
		}

		if (app.Attribute (AndroidNs + "allowBackup") is null) {
			app.SetAttributeValue (AndroidNs + "allowBackup", "true");
		}

		// Add runtime provider
		AddAppComponentFactory (manifest, app);
		var providerNames = AddRuntimeProviders (app, templateAttributes, generatedAttributes);

		// Set ApplicationJavaClass
		if (!string.IsNullOrEmpty (ApplicationJavaClass) && app.Attribute (AttName) is null) {
			app.SetAttributeValue (AttName, ApplicationJavaClass);
		}

		// Handle debuggable
		bool needDebuggable = Debug && app.Attribute (AndroidNs + "debuggable") is null;
		if (needDebuggable) {
			app.SetAttributeValue (AndroidNs + "debuggable", "true");
		}

		// Handle extractNativeLibs
		if (targetSdkVersionValue >= 23 && app.Attribute (AndroidNs + "extractNativeLibs") is null) {
			app.SetAttributeValue (AndroidNs + "extractNativeLibs", "true");
		}

		// Add internet permission for debug
		if (Debug || NeedsInternet) {
			AssemblyLevelElementBuilder.AddInternetPermission (manifest);
		}

		// Apply manifest placeholders
		ApplyPlaceholders (doc, ManifestPlaceholders, PackageName, WarnInvalidPlaceholder);
		ReplaceGeneratedPackageNameTokens (doc, PackageName, templateAttributes, generatedAttributes);
		ReorderActivityAliases (app, (string?) manifest.Attribute ("package") ?? PackageName);

		RemoveDuplicateElements (doc);
		// Nodes marked tools:node="remove" are kept: the manifest merger must see them to remove
		// matching library-manifest nodes, and ManifestMerger strips them after merging.

		return (doc, providerNames);
	}

	// The factory initializes the runtime on API 29+ before the Application is created, including in
	// restricted backup processes where Android skips the runtime provider. On API < 29 the runtime
	// provider initializes it; otherwise the provider's initialization is a no-op.
	//
	// A factory declared by the app's manifest template, or otherwise by a library manifest (for example
	// androidx.core's CoreComponentFactory), is replaced by ours, which delegates to it.
	//
	// Ours isn't added when the manifest merger's result wouldn't name it, and the merger then handles the
	// factory as it would without ours: a manifest overlay declares a factory (overlays take precedence
	// over the generated manifest), several libraries declare different factories (a merge conflict), a
	// `tools:selector` limits the app's `tools:replace` to a package other than a factory-declaring
	// library's, or a factory name still has an unresolved placeholder.
	void AddAppComponentFactory (XElement manifest, XElement app)
	{
		DelegateAppComponentFactoryJavaName = null;
		if (AppComponentFactoryJavaName.IsNullOrEmpty ()) {
			return;
		}

		var replacements = GetPlaceholderReplacements (ManifestPlaceholders, PackageName);
		if (ManifestOverlayPaths.Any (path => ReadApplicationAttribute (path, "appComponentFactory", replacements).Value is not null)) {
			return;
		}

		var libraryFactories = GetLibraryAppComponentFactories (replacements);
		string? selector = app.Attribute (ToolsNs + "selector")?.Value;
		if (!selector.IsNullOrEmpty () && libraryFactories.Any (f => f.Package != selector)) {
			return;
		}

		string? existing = (string?) app.Attribute (AndroidNs + "appComponentFactory");
		if (existing is not null) {
			existing = ResolveClassName (ReplacePlaceholders (existing, replacements), PackageName);
		} else {
			var factoryNames = libraryFactories.Select (f => f.Factory).Distinct ().ToList ();
			if (factoryNames.Count > 1) {
				return;
			}
			existing = factoryNames.FirstOrDefault ();
		}
		if (existing is not null && existing.Contains ("${", StringComparison.Ordinal)) {
			return;
		}
		if (existing != AppComponentFactoryJavaName) {
			DelegateAppComponentFactoryJavaName = existing;
		}

		app.SetAttributeValue (AndroidNs + "appComponentFactory", AppComponentFactoryJavaName);

		// Library manifests (e.g. androidx.core) also declare a factory; ours must win the merge.
		if (manifest.Attribute (XNamespace.Xmlns + "tools") is null) {
			manifest.SetAttributeValue (XNamespace.Xmlns + "tools", ToolsNs.NamespaceName);
		}
		const string replacedAttribute = "android:appComponentFactory";
		string? replace = app.Attribute (ToolsNs + "replace")?.Value;
		if (replace.IsNullOrWhiteSpace ()) {
			app.SetAttributeValue (ToolsNs + "replace", replacedAttribute);
		} else if (!replace.Split (',').Any (a => a.Trim () == replacedAttribute)) {
			app.SetAttributeValue (ToolsNs + "replace", replace + "," + replacedAttribute);
		}
	}

	List<(string Package, string Factory)> GetLibraryAppComponentFactories (Dictionary<string, string> replacements)
	{
		var factories = new List<(string Package, string Factory)> ();
		foreach (var path in LibraryManifestPaths) {
			var (package, factory) = ReadApplicationAttribute (path, "appComponentFactory", replacements);
			if (factory is not null) {
				factories.Add ((package, ResolveClassName (factory, package)));
			}
		}
		return factories;
	}

	// Reads the manifest package and an <application> attribute, with placeholders expanded as the
	// manifest merger does.
	static (string Package, string? Value) ReadApplicationAttribute (string path, string attribute, Dictionary<string, string> replacements)
	{
		using var stream = File.OpenRead (path);
		using var reader = XmlReader.Create (stream);
		if (!reader.ReadToFollowing ("manifest")) {
			return ("", null);
		}
		string package = ReplacePlaceholders (reader.GetAttribute ("package") ?? "", replacements);
		if (!reader.ReadToFollowing ("application")) {
			return (package, null);
		}
		string? value = reader.GetAttribute (attribute, AndroidNs.NamespaceName);
		return (package, value.IsNullOrEmpty () ? null : ReplacePlaceholders (value, replacements));
	}

	// Android resolves ".Name" and "Name" relative to the declaring manifest's package.
	static string ResolveClassName (string name, string package)
	{
		if (name.StartsWith (".", StringComparison.Ordinal)) {
			return package + name;
		}
		return name.Contains ('.') || package.Length == 0 ? name : package + "." + name;
	}

	internal static void ValidateApplicationDeclarations (
		IReadOnlyList<JavaPeerInfo> allPeers,
		AssemblyManifestInfo assemblyInfo)
	{
		if (assemblyInfo.ApplicationAttributeCount > 1) {
			throw new InvalidOperationException ("There can be only one [assembly:Application] attribute defined.");
		}

		var applicationPeers = allPeers
			.Where (peer => peer.ComponentAttribute?.Kind == ComponentKind.Application)
			.ToList ();
		foreach (var peer in applicationPeers) {
			if (!AssemblyLevelElementBuilder.IsSubclassOf (peer, "android/app/Application", allPeers)) {
				throw new InvalidOperationException (
					$"Found [Application] on type {peer.ManagedTypeName}.  [Application] can only be used on subclasses of Application.");
			}
		}
		if (applicationPeers.Count > 1) {
			throw new InvalidOperationException (
				"There can be only one type with an [Application] attribute; found: " +
				string.Join (", ", applicationPeers.Select (peer => peer.ManagedTypeName)));
		}
		if (assemblyInfo.ApplicationAttributeCount > 0 && applicationPeers.Count > 0) {
			throw new InvalidOperationException (
				"Application cannot have both a type with an [Application] attribute and an [assembly:Application] attribute.");
		}
	}

	static void ReplaceGeneratedPackageNameTokens (
		XDocument doc,
		string packageName,
		ISet<XAttribute> templateAttributes,
		ISet<XAttribute> generatedAttributes)
	{
		foreach (var attribute in doc.Descendants ().Attributes ()) {
			if (templateAttributes.Contains (attribute) && !generatedAttributes.Contains (attribute)) {
				continue;
			}
			if (attribute.Value.Contains ("@PACKAGE_NAME@", StringComparison.Ordinal)) {
				attribute.Value = attribute.Value.Replace ("@PACKAGE_NAME@", packageName);
			}
		}
	}

	/// <summary>
	/// Removes structurally-identical duplicate elements, mirroring ManifestDocument.RemoveDuplicateElements.
	/// </summary>
	static void RemoveDuplicateElements (XDocument doc)
	{
		foreach (var duplicate in ResolveDuplicates (doc.Elements ()).ToList ()) {
			duplicate.Remove ();
		}
	}

	static IEnumerable<XElement> ResolveDuplicates (IEnumerable<XElement> elements)
	{
		var elementList = elements.ToList ();
		foreach (var e in elementList) {
			foreach (var d in ResolveDuplicates (e.Elements ())) {
				yield return d;
			}
		}
		foreach (var d in elementList.GroupBy (x => x.ToString (SaveOptions.DisableFormatting)).SelectMany (x => x.Skip (1))) {
			yield return d;
		}
	}

	/// <summary>
	/// Moves each &lt;activity-alias&gt; after its target &lt;activity&gt;, which Android requires to be declared first,
	/// mirroring ManifestDocument.ReorderActivityAliases.
	/// </summary>
	void ReorderActivityAliases (XElement app, string packageName)
	{
		foreach (var alias in app.Elements ("activity-alias").ToList ()) {
			var targetActivity = (string?) alias.Attribute (AndroidNs + "targetActivity");
			if (targetActivity is null) {
				continue;
			}
			var target = ManifestNameResolver.Resolve (targetActivity, packageName);
			var activity = app.Elements ("activity").FirstOrDefault (e =>
				(string?) e.Attribute (AttName) is { } name && ManifestNameResolver.Resolve (name, packageName) == target);
			if (activity is null) {
				WarnActivityAliasTargetNotFound?.Invoke (targetActivity);
				continue;
			}
			alias.Remove ();
			activity.AddAfterSelf (alias);
		}
	}

	XDocument CreateDefaultManifest ()
	{
		return new XDocument (
			new XDeclaration ("1.0", "utf-8", null),
			new XElement ("manifest",
				new XAttribute (XNamespace.Xmlns + "android", AndroidNs.NamespaceName),
				new XAttribute ("package", PackageName)));
	}

	/// <summary>
	/// Manifest templates may use compat JNI names (e.g., "android.apptests.App")
	/// but the trimmable path generates JCWs with hashed package names (e.g., "crc64.../App").
	/// This method rewrites any compat name references to the actual JCW name so the
	/// Android runtime can find the class.
	/// </summary>
	void RewriteCompatNames (XElement manifest, IReadOnlyList<JavaPeerInfo> allPeers)
	{
		// Build mapping: fully-qualified compat Java name → CRC Java name
		var compatToCrc = new Dictionary<string, string> (allPeers.Count, StringComparer.Ordinal);
		foreach (var peer in allPeers) {
			string javaName = JniSignatureHelper.JniNameToJavaBinaryName (peer.JavaName);
			string compatName = JniSignatureHelper.JniNameToJavaBinaryName (peer.CompatJniName);
			if (javaName != compatName) {
				compatToCrc [compatName] = javaName;
			}
		}

		if (compatToCrc.Count == 0) {
			return;
		}

		// Rewrite android:name attributes throughout the manifest. Android allows
		// android:name to be specified as:
		//   - fully qualified ("com.example.app.MainActivity")
		//   - relative to the manifest package, starting with '.' (".MainActivity")
		//   - bare, with no '.' at all ("MainActivity"), also relative to the package
		// Resolve to the fully-qualified form before the lookup, then write the CRC
		// name back so duplicate detection later in the pipeline works correctly.
		var packageName = (string?) manifest.Attribute ("package") ?? "";

		foreach (var element in manifest.DescendantsAndSelf ()) {
			if (!IsComponentElement (element)) {
				continue;
			}

			var classNameAttr = element.Name.LocalName == "activity-alias"
				? element.Attribute (AndroidNs + "targetActivity")
				: element.Attribute (AttName);
			if (classNameAttr is null) {
				continue;
			}
			var resolved = ManifestNameResolver.Resolve (classNameAttr.Value, packageName);
			if (compatToCrc.TryGetValue (resolved, out var crcName)) {
				classNameAttr.Value = crcName;
			}
		}
	}

	static bool IsComponentElement (XElement element)
	{
		return element.Name.NamespaceName.Length == 0 && ManifestConstants.ComponentElementNames.Contains (element.Name.LocalName);
	}

	void EnsureManifestAttributes (XElement manifest)
	{
		manifest.SetAttributeValue (XNamespace.Xmlns + "android", AndroidNs.NamespaceName);

		// Resolve the package: when the template uses a placeholder token such as "${PACKAGENAME}"
		// (or has no package), write the resolved value provided by MSBuild ($(_AndroidPackage),
		// produced by GetAndroidPackageName, which substitutes placeholders and canonicalizes the
		// package). This matches the legacy GenerateMainAndroidManifest; a valid explicit package is
		// preserved so compat-name resolution keeps using it.
		ResolvePackageName (manifest, PackageName);

		if (manifest.Attribute (AndroidNs + "versionCode") is null) {
			manifest.SetAttributeValue (AndroidNs + "versionCode",
				string.IsNullOrEmpty (VersionCode) ? "1" : VersionCode);
		}

		if (manifest.Attribute (AndroidNs + "versionName") is null) {
			manifest.SetAttributeValue (AndroidNs + "versionName",
				string.IsNullOrEmpty (VersionName) ? "1.0" : VersionName);
		}

		// Add <uses-sdk>
		var usesSdk = manifest.Element ("uses-sdk");
		if (usesSdk is null) {
			if (MinSdkVersion.IsNullOrEmpty ()) {
				throw new InvalidOperationException ("MinSdkVersion must be provided by MSBuild.");
			}
			if (TargetSdkVersion.IsNullOrEmpty ()) {
				throw new InvalidOperationException ("TargetSdkVersion must be provided by MSBuild.");
			}
			manifest.AddFirst (new XElement ("uses-sdk",
				new XAttribute (AndroidNs + "minSdkVersion", MinSdkVersion),
				new XAttribute (AndroidNs + "targetSdkVersion", TargetSdkVersion)));
		} else {
			if (usesSdk.Attribute (AndroidNs + "minSdkVersion") is null) {
				if (MinSdkVersion.IsNullOrEmpty ()) {
					throw new InvalidOperationException ("MinSdkVersion must be provided by MSBuild.");
				}
				usesSdk.SetAttributeValue (AndroidNs + "minSdkVersion", MinSdkVersion);
			}
			// Otherwise aapt2 defaults targetSdkVersion to minSdkVersion.
			if (usesSdk.Attribute (AndroidNs + "targetSdkVersion") is null) {
				if (TargetSdkVersion.IsNullOrEmpty ()) {
					throw new InvalidOperationException ("TargetSdkVersion must be provided by MSBuild.");
				}
				usesSdk.SetAttributeValue (AndroidNs + "targetSdkVersion", TargetSdkVersion);
			}
		}
	}

	internal static void ResolvePackageName (XElement manifest, string? packageName)
	{
		var packageAttr = (string?) manifest.Attribute ("package") ?? "";
		if ((packageAttr.Length == 0 || packageAttr.Contains ("${")) && !packageName.IsNullOrEmpty ()) {
			manifest.SetAttributeValue ("package", packageName);
		}
	}

	static string? GetCanonicalPackage (XElement manifest)
	{
		var packageAttr = (string?) manifest.Attribute ("package");
		if (packageAttr is null || packageAttr.Trim ().Length == 0 || packageAttr.Contains ("${")) {
			return packageAttr;
		}
		return CanonicalizePackageName (packageAttr);
	}

	/// <summary>
	/// Mirrors AndroidAppManifest.CanonicalizePackageName (used by legacy ManifestDocument and GetAndroidPackageName):
	/// replaces invalid characters with '_', prefixes segments starting with a digit or '_' with 'x',
	/// and duplicates a single-segment name so the package contains a '.'.
	/// </summary>
	internal static string CanonicalizePackageName (string packageName)
	{
		var segments = packageName.Trim ().Split (['.'], StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i < segments.Length; i++) {
			var chars = segments [i].ToCharArray ();
			for (int j = 0; j < chars.Length; j++) {
				if (!IsAsciiLetterOrDigit (chars [j]) && chars [j] != '_') {
					chars [j] = '_';
				}
			}
			var segment = new string (chars);
			if (char.IsDigit (segment [0]) || segment [0] == '_') {
				segment = "x" + segment;
			}
			segments [i] = segment;
		}
		return segments.Length == 1
			? segments [0] + "." + segments [0]
			: string.Join (".", segments);

		static bool IsAsciiLetterOrDigit (char c) =>
			(c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
	}

	XElement EnsureApplicationElement (XElement manifest)
	{
		var app = manifest.Element ("application");
		if (app is null) {
			app = new XElement ("application");
			manifest.Add (app);
		}

		if (app.Attribute (AndroidNs + "label") is null && !string.IsNullOrEmpty (ApplicationLabel)) {
			app.SetAttributeValue (AndroidNs + "label", ApplicationLabel);
		}

		return app;
	}

	int GetTargetSdkVersionValue (XElement manifest)
	{
		// Parity note: legacy ManifestDocument resolves the target SDK via VersionResolver.GetApiLevelFromId,
		// which also maps codename ids (e.g. preview API names) to integers. That resolver lives in
		// Xamarin.Android.Build.Tasks and isn't referenceable from this netstandard2.0 generator, so we only
		// handle integer values here. A codename in the user-authored manifest falls through to the MSBuild
		// TargetSdkVersion property, which is always already resolved to an integer (see TrimmableTypeMapGenerator).
		var targetSdk = (string?) manifest.Element ("uses-sdk")?.Attribute (AndroidNs + "targetSdkVersion");
		if (int.TryParse (targetSdk, out int value)) {
			return value;
		}
		if (int.TryParse (TargetSdkVersion, out value)) {
			return value;
		}
		// Fail loudly rather than silently using 0 (which would emit a wrong manifest), matching legacy
		// ManifestDocument, which throws InvalidOperationException on an unrecognized targetSdkVersion.
		throw new InvalidOperationException (
			$"The targetSdkVersion ('{targetSdk ?? TargetSdkVersion}') could not be resolved to an integer API level.");
	}

	IList<string> AddRuntimeProviders (XElement app, ISet<XAttribute> templateAttributes, ISet<XAttribute> generatedAttributes)
	{
		if (RuntimeProviderJavaName.IsNullOrEmpty ()) {
			throw new InvalidOperationException ("RuntimeProviderJavaName must be provided by MSBuild.");
		}
		int lastDot = RuntimeProviderJavaName.LastIndexOf ('.');
		if (lastDot < 0 || lastDot == RuntimeProviderJavaName.Length - 1) {
			throw new InvalidOperationException ($"RuntimeProviderJavaName must be a fully-qualified Java type name: '{RuntimeProviderJavaName}'.");
		}

		string packageName = RuntimeProviderJavaName.Substring (0, lastDot);
		string className = RuntimeProviderJavaName.Substring (lastDot + 1);

		bool directBootAware = DirectBootAware (app);
		var replacements = GetPlaceholderReplacements (ManifestPlaceholders, PackageName);
		var processes = new List<string> ();
		var resolvedProcesses = new List<string> ();
		foreach (var el in app.Elements ()) {
			if (el.Name.NamespaceName.Length == 0) {
				var process = el.Attribute (AndroidNs + "process");
				AddComponentProcess (
					processes,
					resolvedProcesses,
					el.Name.LocalName,
					(string?) process,
					(string?) el.Attribute (AndroidNs + "authorities"),
					replacements,
					process is not null && (!templateAttributes.Contains (process) || generatedAttributes.Contains (process)));
			}
		}

		// Library manifests are merged after generation, but their components also need a runtime provider.
		foreach (var path in LibraryManifestPaths) {
			AddLibraryProcesses (path, processes, resolvedProcesses, replacements, ref directBootAware);
		}

		// Check if runtime provider already exists in template.
		string runtimeProviderName = RuntimeProviderJavaName;
		bool hasRuntimeProvider = false;
		foreach (var provider in app.Elements ("provider")) {
			var name = (string?)provider.Attribute (ManifestConstants.AttName);
			if (name == runtimeProviderName ||
				((string?)provider.Attribute (AndroidNs.GetName ("authorities")))?.EndsWith (".__mono_init__", StringComparison.Ordinal) == true) {
				hasRuntimeProvider = true;
				break;
			}
		}
		if (!hasRuntimeProvider) {
			app.Add (CreateRuntimeProvider (runtimeProviderName, null, --appInitOrder, directBootAware));
		}

		var appProcessAttribute = app.Attribute (AndroidNs + "process");
		var defaultProcess = (string?)appProcessAttribute ?? PackageName;
		if (appProcessAttribute is not null && generatedAttributes.Contains (appProcessAttribute)) {
			defaultProcess = defaultProcess.Replace ("@PACKAGE_NAME@", PackageName, StringComparison.Ordinal);
		}
		defaultProcess = ReplacePlaceholders (defaultProcess, replacements);
		// The manifest merger applies overlays after generation, so their application process determines the default.
		foreach (var path in ManifestOverlayPaths) {
			using var stream = File.OpenRead (path);
			using var reader = XmlReader.Create (stream);
			if (reader.ReadToFollowing ("application") &&
				reader.GetAttribute ("process", AndroidNs.NamespaceName) is string process) {
				defaultProcess = ReplacePlaceholders (process, replacements);
				break;
			}
		}

		var providerNames = new List<string> ();
		var procs = new List<string> ();
		for (int i = 0; i < processes.Count; i++) {
			if (resolvedProcesses [i] == defaultProcess || procs.Contains (resolvedProcesses [i])) {
				continue;
			}
			procs.Add (resolvedProcesses [i]);
			string providerName = $"{className}_{procs.Count}";
			providerNames.Add (providerName);
			app.Add (CreateRuntimeProvider ($"{packageName}.{providerName}", processes [i], --appInitOrder, directBootAware));
		}

		return providerNames;
	}

	void AddComponentProcess (
		List<string> processes,
		List<string> resolvedProcesses,
		string elementName,
		string? process,
		string? authorities,
		Dictionary<string, string> replacements,
		bool replacePackageNameToken)
	{
		if (string.IsNullOrEmpty (process)) {
			return;
		}
		switch (elementName) {
		case "provider":
			if (authorities is not null && authorities.EndsWith (".__mono_init__", StringComparison.Ordinal)) {
				return;
			}
			break;
		case "activity":
		case "receiver":
		case "service":
			break;
		default:
			return;
		}
		processes.Add (process);
		string resolvedProcess = ReplacePlaceholders (process, replacements);
		if (replacePackageNameToken) {
			resolvedProcess = resolvedProcess.Replace ("@PACKAGE_NAME@", PackageName, StringComparison.Ordinal);
		}
		resolvedProcesses.Add (resolvedProcess);
	}

	// Reads only the direct children of <application>, and stops at </application>.
	void AddLibraryProcesses (
		string path,
		List<string> processes,
		List<string> resolvedProcesses,
		Dictionary<string, string> replacements,
		ref bool directBootAware)
	{
		using var stream = File.OpenRead (path);
		using var reader = XmlReader.Create (stream);
		if (!reader.ReadToFollowing ("application")) {
			return;
		}
		directBootAware |= IsDirectBootAware (ReplacePlaceholders (reader.GetAttribute ("directBootAware", AndroidNs.NamespaceName) ?? "", replacements));
		if (reader.IsEmptyElement) {
			return;
		}
		int componentDepth = reader.Depth + 1;
		string androidNs = AndroidNs.NamespaceName;
		while (reader.Read () && reader.Depth >= componentDepth) {
			if (reader.NodeType == XmlNodeType.Element && reader.Depth == componentDepth && reader.NamespaceURI.Length == 0) {
				string? directBootValue = reader.GetAttribute ("directBootAware", androidNs);
				if (directBootValue is not null) {
					directBootAware |= IsDirectBootAware (ReplacePlaceholders (directBootValue, replacements));
				}
				AddComponentProcess (
					processes,
					resolvedProcesses,
					reader.LocalName,
					reader.GetAttribute ("process", androidNs),
					reader.GetAttribute ("authorities", androidNs),
					replacements,
					replacePackageNameToken: false);
			}
		}
	}

	static bool DirectBootAware (XElement app)
	{
		var directBootAwareAttrName = AndroidNs.GetName ("directBootAware");
		if (IsDirectBootAware (app.Attribute (directBootAwareAttrName))) {
			return true;
		}

		foreach (var element in app.Elements ()) {
			if (IsDirectBootAware (element.Attribute (directBootAwareAttrName))) {
				return true;
			}
		}

		return false;
	}

	static bool IsDirectBootAware (XAttribute? attribute)
	{
		return attribute is not null && IsDirectBootAware (attribute.Value);
	}

	static bool IsDirectBootAware (string value)
	{
		return bool.TryParse (value, out bool result) &&
			result;
	}

	XElement CreateRuntimeProvider (string name, string? processName, int initOrder, bool directBootAware)
	{
		return new XElement ("provider",
			new XAttribute (AndroidNs + "name", name),
			new XAttribute (AndroidNs + "exported", "false"),
			new XAttribute (AndroidNs + "initOrder", initOrder),
			directBootAware ? new XAttribute (AndroidNs + "directBootAware", "true") : null,
			processName is not null ? new XAttribute (AndroidNs + "process", processName) : null,
			new XAttribute (AndroidNs + "authorities", PackageName + "." + name + ".__mono_init__"));
	}

	/// <summary>
	/// Replaces ${key} placeholders in all attribute values throughout the document.
	/// Each placeholder is a "key=value" entry.
	/// </summary>
	internal static void ApplyPlaceholders (XDocument doc, IReadOnlyList<string>? placeholders, string? packageName = null, Action<string>? warnInvalidPlaceholder = null)
	{
		var replacements = GetPlaceholderReplacements (placeholders, packageName, warnInvalidPlaceholder);
		if (replacements.Count == 0) {
			return;
		}

		foreach (var element in doc.Descendants ()) {
			foreach (var attr in element.Attributes ()) {
				var val = ReplacePlaceholders (attr.Value, replacements);
				if (val != attr.Value) {
					attr.Value = val;
				}
			}
		}
	}

	static string ReplacePlaceholders (string value, Dictionary<string, string> replacements)
	{
		foreach (var kvp in replacements) {
			if (value.Contains (kvp.Key)) {
				value = value.Replace (kvp.Key, kvp.Value);
			}
		}
		return value;
	}

	static Dictionary<string, string> GetPlaceholderReplacements (IReadOnlyList<string>? placeholders, string? packageName, Action<string>? warnInvalidPlaceholder = null)
	{
		var replacements = new Dictionary<string, string> (StringComparer.Ordinal);
		if (placeholders is not null) {
			// Each item is one `key=value` entry; MSBuild already split the property on ';' and
			// unescaped `%3B`, so a value may itself contain ';'.
			foreach (var entry in placeholders) {
				if (entry.IsNullOrEmpty ()) {
					continue;
				}
				var eqIndex = entry.IndexOf ('=');
				if (eqIndex >= 0) {
					var key = entry.Substring (0, eqIndex).Trim ();
					// Normalize '\' to Path.DirectorySeparatorChar to stay byte-for-byte identical to the
					// legacy pipeline on every platform: there the substituted manifest is re-encoded by
					// aapt2, which rewrites backslashes to the platform separator ('/' on Unix, '\' preserved
					// on Windows) across the whole manifest. The trimmable generator writes the merged
					// manifest directly (no aapt2 re-encode of these values), so it applies the same
					// per-platform normalization to every value. The ManifestPlaceholders build test pins
					// this for both the legacy (CoreCLR) and trimmable (NativeAOT) paths, so a hardcoded '/'
					// would fail on Windows.
					var value = entry.Substring (eqIndex + 1).Trim ().Replace ('\\', Path.DirectorySeparatorChar);
					replacements ["${" + key + "}"] = value;
				} else if (eqIndex < 0) {
					// An entry without '=' is not a valid key=value pair. Mirror the legacy
					// ManifestDocument.ReplacePlaceholders behavior and warn (XA1010).
					warnInvalidPlaceholder?.Invoke (string.Join (";", placeholders));
				}
			}
		}

		// ${applicationId} is a built-in placeholder that always resolves to the application
		// package name (mirrors ManifestDocument.Save, which does
		// s.Replace ("${applicationId}", PackageName) before applying the user placeholders).
		// It is set last so it wins over any user-supplied "applicationId" entry, matching the
		// legacy ordering, and is what substitutes merged library-manifest values such as
		// "${applicationId}.permission.C2D_MESSAGE".
		if (!packageName.IsNullOrEmpty ()) {
			replacements ["${applicationId}"] = packageName;
			replacements ["${packageName}"] = packageName;
		}

		return replacements;
	}
}
