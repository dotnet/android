using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Builds XML elements for individual Android components (Activity, Service, BroadcastReceiver, ContentProvider).
/// </summary>
static class ComponentElementBuilder
{
	static readonly XNamespace AndroidNs = ManifestConstants.AndroidNs;
	static readonly XName AttName = ManifestConstants.AttName;

	internal static XElement? CreateComponentElement (JavaPeerInfo peer, string jniName, int targetSdkVersion = 0, IReadOnlyDictionary<string, string>? managedToManifestNames = null)
	{
		var component = peer.ComponentAttribute;
		if (component is null) {
			return null;
		}

		string elementName = component.Kind switch {
			ComponentKind.Activity => "activity",
			ComponentKind.Service => "service",
			ComponentKind.BroadcastReceiver => "receiver",
			ComponentKind.ContentProvider => "provider",
			_ => throw new NotSupportedException ($"Unsupported component kind: {component.Kind}"),
		};

		var element = new XElement (elementName, new XAttribute (AttName, jniName));

		// Map known properties to android: attributes
		PropertyMapper.MapComponentProperties (element, component, targetSdkVersion);

		// android:parentActivityName comes from a [Activity (ParentActivity = typeof (...))] and is
		// captured as the managed type name. Resolve it to the parent's Java/manifest name, matching
		// the legacy ManifestDocument behavior (JavaNativeTypeManager.ToJniName).
		ResolveParentActivityName (element, managedToManifestNames);

		// Add intent filters
		foreach (var intentFilter in component.IntentFilters) {
			element.Add (CreateIntentFilterElement (intentFilter));
		}

		if (component.Kind == ComponentKind.Activity && component.LayoutProperties is not null) {
			var layout = CreateLayoutElement (component.LayoutProperties);
			if (layout is not null) {
				element.Add (layout);
			}
		}

		// Handle MainLauncher for activities
		if (component.Kind == ComponentKind.Activity && component.Properties.TryGetValue ("MainLauncher", out var ml) && ml is bool b && b) {
			AddLauncherIntentFilter (element);
		}

		// Add metadata
		foreach (var meta in component.MetaData) {
			element.Add (CreateMetaDataElement (meta));
		}

		foreach (var property in component.ManifestProperties) {
			element.Add (CreatePropertyElement (property));
		}

		if (component.Kind == ComponentKind.ContentProvider) {
			foreach (var grant in component.GrantUriPermissions) {
				element.Add (CreateGrantUriPermissionElement (grant));
			}
		}

		// Match ManifestDocumentElement.ToElement's attribute ordering.
		SortAttributesAlphabetically (element);

		return element;
	}

	// Reorders an element's attributes alphabetically by local name (case-insensitive),
	// matching the legacy manifest generator's attribute ordering.
	static void SortAttributesAlphabetically (XElement element)
	{
		var sorted = element.Attributes ()
			.OrderBy (a => a.Name.LocalName, StringComparer.OrdinalIgnoreCase)
			.ToList ();
		if (sorted.Count < 2) {
			return;
		}
		foreach (var attr in element.Attributes ().ToList ()) {
			attr.Remove ();
		}
		foreach (var attr in sorted) {
			element.Add (attr);
		}
	}

	static void ResolveParentActivityName (XElement element, IReadOnlyDictionary<string, string>? managedToManifestNames)
	{
		if (managedToManifestNames is null) {
			return;
		}

		var attr = element.Attribute (AndroidNs + "parentActivityName");
		if (attr is null) {
			return;
		}

		// The value may be assembly-qualified ("Foo.Bar, Asm [Version=...]"); use the type name part.
		var value = attr.Value;
		int comma = value.IndexOf (',');
		var typeName = (comma < 0 ? value : value.Substring (0, comma)).Trim ();

		if (managedToManifestNames.TryGetValue (typeName, out var manifestName)) {
			attr.Value = manifestName;
		}
	}

	internal static void AddLauncherIntentFilter (XElement activity)
	{
		// A launcher activity must be exported, even when it already declares its own launcher intent filter.
		if (activity.Attribute (AndroidNs + "exported") is null) {
			activity.Add (new XAttribute (AndroidNs + "exported", "true"));
		}

		// Check if there's already a launcher intent filter
		if (activity.Elements ("intent-filter").Any (f =>
			f.Elements ("action").Any (a => (string?)a.Attribute (AttName) == "android.intent.action.MAIN") &&
			f.Elements ("category").Any (c => (string?)c.Attribute (AttName) == "android.intent.category.LAUNCHER"))) {
			return;
		}

		var filter = new XElement ("intent-filter",
			new XElement ("action", new XAttribute (AttName, "android.intent.action.MAIN")),
			new XElement ("category", new XAttribute (AttName, "android.intent.category.LAUNCHER")));
		activity.AddFirst (filter);
	}

	internal static XElement CreateIntentFilterElement (IntentFilterInfo intentFilter)
	{
		var filter = new XElement ("intent-filter");

		foreach (var action in intentFilter.Actions) {
			filter.Add (new XElement ("action", new XAttribute (AttName, action)));
		}

		foreach (var category in intentFilter.Categories) {
			filter.Add (new XElement ("category", new XAttribute (AttName, category)));
		}

		// Map IntentFilter properties to XML attributes
		if (intentFilter.Properties.TryGetValue ("AutoVerify", out var autoVerify) && autoVerify is bool autoVerifyBool) {
			filter.SetAttributeValue (AndroidNs + "autoVerify", autoVerifyBool ? "true" : "false");
		}
		if (intentFilter.Properties.TryGetValue ("Label", out var label) && label is string labelStr) {
			filter.SetAttributeValue (AndroidNs + "label", labelStr);
		}
		if (intentFilter.Properties.TryGetValue ("Icon", out var icon) && icon is string iconStr) {
			filter.SetAttributeValue (AndroidNs + "icon", iconStr);
		}
		if (intentFilter.Properties.TryGetValue ("RoundIcon", out var roundIcon) && roundIcon is string roundIconStr) {
			filter.SetAttributeValue (AndroidNs + "roundIcon", roundIconStr);
		}
		if (intentFilter.Properties.TryGetValue ("Priority", out var priority) && priority is int priorityInt) {
			filter.SetAttributeValue (AndroidNs + "priority", priorityInt.ToString (CultureInfo.InvariantCulture));
		}

		// Data elements
		var ports = GetIntentFilterPorts (intentFilter);
		bool hasHost = HasIntentFilterHost (intentFilter);
		AddIntentFilterDataElement (filter, intentFilter, ports, hasHost);
		AddIntentFilterDataElements (filter, intentFilter, ports, hasHost);

		return filter;
	}

	// Ordered to match the legacy IntentFilterAttribute.GetData emission order (singular block first,
	// then plural block), so trimmable manifest generation stays byte-for-byte compatible with ManifestDocument.
	static readonly (string SingularProperty, string PluralProperty, string AttributeName) [] IntentFilterDataProperties = [
		("DataHost",                "DataHosts",                "host"),
		("DataMimeType",            "DataMimeTypes",            "mimeType"),
		("DataPath",                "DataPaths",                "path"),
		("DataPathPattern",         "DataPathPatterns",         "pathPattern"),
		("DataPathPrefix",          "DataPathPrefixes",         "pathPrefix"),
		("DataPort",                "DataPorts",                "port"),
		("DataScheme",              "DataSchemes",              "scheme"),
		("DataPathSuffix",          "DataPathSuffixes",         "pathSuffix"),
		("DataPathAdvancedPattern", "DataPathAdvancedPatterns", "pathAdvancedPattern"),
	];

	// Android only reads android:port from the same <data> element as android:host
	// (ParsedIntentInfoUtils.parseData), so ports are emitted on every host element.
	static List<string> GetIntentFilterPorts (IntentFilterInfo intentFilter)
	{
		var ports = new List<string> ();
		if (intentFilter.Properties.TryGetValue ("DataPort", out var port) && port is string portString && !portString.IsNullOrEmpty ()) {
			ports.Add (portString);
		}
		if (intentFilter.Properties.TryGetValue ("DataPorts", out var portValues) && portValues is IReadOnlyList<string> portList) {
			ports.AddRange (portList.Where (p => !p.IsNullOrEmpty ()));
		}
		return ports;
	}

	static bool HasIntentFilterHost (IntentFilterInfo intentFilter) =>
		(intentFilter.Properties.TryGetValue ("DataHost", out var host) && host is string hostString && !hostString.IsNullOrEmpty ()) ||
		(intentFilter.Properties.TryGetValue ("DataHosts", out var hosts) && hosts is IReadOnlyList<string> hostList && hostList.Any (h => !h.IsNullOrEmpty ()));

	static void AddIntentFilterDataElement (XElement filter, string attributeName, string value, IReadOnlyList<string> ports, bool hasHost)
	{
		if (attributeName == "port" && hasHost) {
			return;
		}
		if (attributeName != "host" || ports.Count == 0) {
			filter.Add (new XElement ("data", new XAttribute (AndroidNs + attributeName, value)));
			return;
		}
		foreach (var port in ports) {
			filter.Add (new XElement ("data",
				new XAttribute (AndroidNs + "host", value),
				new XAttribute (AndroidNs + "port", port)));
		}
	}

	static void AddIntentFilterDataElement (XElement filter, IntentFilterInfo intentFilter, IReadOnlyList<string> ports, bool hasHost)
	{
		foreach (var (propertyName, _, attributeName) in IntentFilterDataProperties) {
			if (intentFilter.Properties.TryGetValue (propertyName, out var value) && value is string item && !string.IsNullOrEmpty (item)) {
				AddIntentFilterDataElement (filter, attributeName, item, ports, hasHost);
			}
		}
	}

	static void AddIntentFilterDataElements (XElement filter, IntentFilterInfo intentFilter, IReadOnlyList<string> ports, bool hasHost)
	{
		foreach (var (_, propertyName, attributeName) in IntentFilterDataProperties) {
			if (!intentFilter.Properties.TryGetValue (propertyName, out var value) || value is not IReadOnlyList<string> values) {
				continue;
			}

			foreach (var item in values) {
				if (!string.IsNullOrEmpty (item)) {
					AddIntentFilterDataElement (filter, attributeName, item, ports, hasHost);
				}
			}
		}
	}

	internal static XElement CreateMetaDataElement (MetaDataInfo meta)
	{
		var element = new XElement ("meta-data",
			new XAttribute (AndroidNs + "name", meta.Name));

		if (meta.Value is not null) {
			element.SetAttributeValue (AndroidNs + "value", meta.Value);
		}
		if (meta.Resource is not null) {
			element.SetAttributeValue (AndroidNs + "resource", meta.Resource);
		}
		return element;
	}

	// Maps [Layout] attribute properties to the <layout> element's android: attributes.
	static readonly (string Property, string Attribute) [] LayoutMappings = [
		("DefaultHeight", "defaultHeight"),
		("DefaultWidth", "defaultWidth"),
		("Gravity", "gravity"),
		("MinHeight", "minHeight"),
		("MinWidth", "minWidth"),
	];

	internal static XElement? CreateLayoutElement (IReadOnlyDictionary<string, object?> layoutProperties)
	{
		var element = new XElement ("layout");
		bool hasAttribute = false;

		foreach (var (property, attribute) in LayoutMappings) {
			if (layoutProperties.TryGetValue (property, out var value) && value is string s && !s.IsNullOrEmpty ()) {
				element.SetAttributeValue (AndroidNs + attribute, s);
				hasAttribute = true;
			}
		}

		return hasAttribute ? element : null;
	}

	internal static void UpdateApplicationElement (
		XElement app,
		JavaPeerInfo peer,
		int targetSdkVersion = 0,
		ISet<XAttribute>? writtenAttributes = null)
	{
		string jniName = JniSignatureHelper.JniNameToJavaBinaryName (peer.JavaName);
		app.SetAttributeValue (AttName, jniName);
		var nameAttribute = app.Attribute (AttName);
		if (nameAttribute is not null) {
			writtenAttributes?.Add (nameAttribute);
		}

		var component = peer.ComponentAttribute;
		if (component is null) {
			return;
		}
		PropertyMapper.ApplyMappings (
			app,
			component.Properties,
			PropertyMapper.ApplicationElementMappings,
			targetSdkVersion: targetSdkVersion,
			writtenAttributes: writtenAttributes);
		foreach (var meta in component.MetaData) {
			app.Add (CreateMetaDataElement (meta));
		}
		foreach (var property in component.ManifestProperties) {
			app.Add (CreatePropertyElement (property));
		}
		var existingLibraries = new HashSet<string> (
			app.Elements ("uses-library").Select (e => (string?)e.Attribute (AttName)).OfType<string> ());
		foreach (var library in component.UsesLibraries) {
			if (!string.IsNullOrEmpty (library.Name) && existingLibraries.Add (library.Name)) {
				app.Add (new XElement ("uses-library",
					new XAttribute (AttName, library.Name),
					new XAttribute (AndroidNs + "required", library.Required ? "true" : "false")));
			}
		}
	}

	internal static void AddInstrumentation (XElement manifest, JavaPeerInfo peer, string packageName)
	{
		string jniName = JniSignatureHelper.JniNameToJavaBinaryName (peer.JavaName);
		var element = new XElement ("instrumentation",
			new XAttribute (AttName, jniName));

		var component = peer.ComponentAttribute;
		if (component is null) {
			return;
		}
		PropertyMapper.ApplyMappings (element, component.Properties, PropertyMapper.InstrumentationMappings);

		// Default targetPackage to the app package name, matching legacy ManifestDocument behavior
		if (element.Attribute (AndroidNs + "targetPackage") is null) {
			element.SetAttributeValue (AndroidNs + "targetPackage", packageName);
		}

		foreach (var meta in component.MetaData) {
			element.Add (CreateMetaDataElement (meta));
		}
		foreach (var intentFilter in component.IntentFilters) {
			element.Add (CreateIntentFilterElement (intentFilter));
		}
		foreach (var property in component.ManifestProperties) {
			element.Add (CreatePropertyElement (property));
		}

		manifest.Add (element);
	}

	internal static XElement CreatePropertyElement (PropertyInfo property)
	{
		var element = new XElement ("property", new XAttribute (AndroidNs + "name", property.Name));
		if (property.Value is not null) {
			element.SetAttributeValue (AndroidNs + "value", property.Value);
		}
		if (property.Resource is not null) {
			element.SetAttributeValue (AndroidNs + "resource", property.Resource);
		}
		return element;
	}

	static XElement CreateGrantUriPermissionElement (GrantUriPermissionInfo grant)
	{
		var element = new XElement ("grant-uri-permission");
		if (grant.Path is not null) {
			element.SetAttributeValue (AndroidNs + "path", grant.Path);
		}
		if (grant.PathPattern is not null) {
			element.SetAttributeValue (AndroidNs + "pathPattern", grant.PathPattern);
		}
		if (grant.PathPrefix is not null) {
			element.SetAttributeValue (AndroidNs + "pathPrefix", grant.PathPrefix);
		}
		return element;
	}
}
