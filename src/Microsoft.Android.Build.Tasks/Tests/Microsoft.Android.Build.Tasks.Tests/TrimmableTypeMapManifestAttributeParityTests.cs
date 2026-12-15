#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Microsoft.Android.Sdk.TrimmableTypeMap;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Build.Tests;

/// <summary>
/// Every manifest attribute that build-tools/manifest-attribute-codegen/metadata.xml exposes as a C#
/// attribute property must reach AndroidManifest.xml through the trimmable typemap manifest generator.
/// The test sets each property on in-memory assemblies, runs the real scanner and generator, and
/// reports every android: attribute that is missing from the output.
/// </summary>
[TestClass]
public class TrimmableTypeMapManifestAttributeParityTests
{
	const string AppAssemblyName = "ParityApp";
	const string ActivityType = "Example.ParityActivity";
	const string ActivityJavaName = "parity.activity.name";
	const string ApplicationType = "Example.ParityApplication";
	const string InstrumentationType = "Example.ParityInstrumentation";
	const string ProviderType = "Example.ParityProvider";
	const string TargetActivityType = "Example.ParityTargetActivity";
	const string BackupAgentType = "Example.ParityBackupAgent";
	const string RuntimeProviderJavaName = "mono.MonoRuntimeProvider";

	static readonly Version RuntimeVersion = new (11, 0, 0, 0);
	static readonly XNamespace AndroidNs = "http://schemas.android.com/apk/res/android";
	static readonly Regex PropertyPattern = new (@"^\s*public (?<type>\S+) (?<name>\w+) \{ get; (?<private>private )?set; \}", RegexOptions.Multiline);

	// Properties that must be set on their own attribute instance. Do not add properties
	// here to hide a missing mapping: fix the trimmable manifest generator instead.
	static readonly Dictionary<string, string> SeparateInstanceProperties = new (StringComparer.Ordinal) {
		["uses-feature.glEsVersion"] = "aapt2 rejects a <uses-feature> that has both android:name and android:glEsVersion (APT2020).",
	};

	sealed record ManifestProperty (string Element, string XmlName, string PropertyName, string Type, bool ReadOnly)
	{
		public string Path => $"{Element}.{XmlName}";
	}

	sealed record ManifestAttributeType (string Element, string Namespace, string AttributeName, IReadOnlyList<ManifestProperty> Properties);

	sealed record TypeSample (string TypeName);

	sealed record EnumSample (string TypeName, int Value);

	sealed record AttributeUse (string? Owner, string Namespace, string AttributeName, IReadOnlyList<object> ConstructorArguments, IReadOnlyList<(string Name, object Value)> NamedArguments);

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void EveryBoundManifestAttributeIsEmitted (bool assemblyLevel)
	{
		var types = LoadBoundManifestAttributes ();
		// The baseline sets names, so elements such as <uses-library> exist and their defaults are known.
		var baseline = GenerateManifest (types, assemblyLevel, property => property.ReadOnly || property.PropertyName == "Name" ? CreateFixedSample (property) : null);
		var samples = new Dictionary<ManifestProperty, object> ();
		foreach (var property in types.SelectMany (type => type.Properties)) {
			samples [property] = CreateSample (property, GetValues (baseline, property, assemblyLevel));
		}
		var document = GenerateManifest (types, assemblyLevel, property => samples [property]);

		var missing = new List<string> ();
		foreach (var (property, sample) in samples) {
			var baselineValues = GetValues (baseline, property, assemblyLevel);
			var values = GetValues (document, property, assemblyLevel);
			bool emitted = sample switch {
				string value => values.Contains (value),
				string [] array => values.Contains (array [0]),
				bool value => values.Contains (value ? "true" : "false"),
				int value => values.Contains (FormatInteger (property, value)),
				float value => values.Contains (value.ToString (CultureInfo.InvariantCulture)),
				TypeSample type => values.Any (value => value != type.TypeName &&
					value.EndsWith (type.TypeName.Substring (type.TypeName.LastIndexOf ('.')), StringComparison.Ordinal)),
				_ => values.Except (baselineValues).Any (),
			};
			if (!emitted) {
				missing.Add ($"<{property.Element} android:{property.XmlName}> from {property.PropertyName} = {FormatSample (sample)}; " +
					$"found [{string.Join (", ", values)}], without the property [{string.Join (", ", baselineValues)}]");
			}
		}

		if (missing.Count > 0) {
			Assert.Fail ($"The trimmable manifest generator does not emit {missing.Count} manifest attribute(s) " +
				$"(assemblyLevel: {assemblyLevel}). Map them in src/Microsoft.Android.Sdk.TrimmableTypeMap:{Environment.NewLine}" +
				string.Join (Environment.NewLine, missing));
		}
	}

	static HashSet<string> GetValues (XDocument document, ManifestProperty property, bool assemblyLevel)
	{
		var elements = document.Descendants (property.Element);
		if (property.Element is "meta-data" or "property") {
			var applications = document.Descendants ("application");
			var owners = assemblyLevel ? applications : applications.Elements ("activity")
				.Where (element => (string?) element.Attribute (AndroidNs + "name") == ActivityJavaName);
			elements = owners.Elements (property.Element);
		}
		return new (elements
			.Where (element => !((string?) element.Attribute (AndroidNs + "name") ?? "").StartsWith (RuntimeProviderJavaName, StringComparison.Ordinal))
			.Select (element => (string?) element.Attribute (AndroidNs + property.XmlName))
			.OfType<string> (), StringComparer.Ordinal);
	}

	static string FormatInteger (ManifestProperty property, int value) =>
		property.Path == "uses-feature.glEsVersion" ? $"0x{value:X8}" : value.ToString (CultureInfo.InvariantCulture);

	static string FormatSample (object sample) => sample switch {
		string [] array => $"[{string.Join (", ", array)}]",
		TypeSample type => $"typeof ({type.TypeName})",
		EnumSample value => $"({value.TypeName}) {value.Value}",
		_ => sample.ToString () ?? "",
	};

	static object CreateFixedSample (ManifestProperty property) => property.Type switch {
		"string" when property.Path == "activity.name" => ActivityJavaName,
		"string[]" => new [] { $"parity.{property.Element}.{property.XmlName}" },
		_ => $"parity.{property.Element}.{property.XmlName}",
	};

	// Uses a value that differs from the output without the property, so a generated default
	// (for example application android:allowBackup="true") cannot hide a missing mapping.
	static object CreateSample (ManifestProperty property, HashSet<string> baselineValues) => property.Type switch {
		"string" or "string[]" => CreateFixedSample (property),
		"bool" => !baselineValues.Contains ("true"),
		"int" => Enumerable.Range (1, baselineValues.Count + 1).First (value => !baselineValues.Contains (FormatInteger (property, value))),
		"float" => Enumerable.Range (1, baselineValues.Count + 1).Select (value => value + 0.5f)
			.First (value => !baselineValues.Contains (value.ToString (CultureInfo.InvariantCulture))),
		// Roslyn omits the assembly name for a typeof () that refers to the same assembly.
		"Type" => new TypeSample (property.PropertyName == "BackupAgent" ? BackupAgentType : TargetActivityType),
		_ => new EnumSample ($"{property.Type}, Mono.Android", 1),
	};

	static IReadOnlyList<ManifestAttributeType> LoadBoundManifestAttributes ()
	{
		string root = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		var metadata = XDocument.Load (Path.Combine (root, "build-tools", "manifest-attribute-codegen", "metadata.xml")).Root;
		Assert.IsNotNull (metadata);
		var elements = metadata.Elements ("element")
			.Where (element => (string?) element.Attribute ("visible") != "false")
			.ToLookup (element => ((string?) element.Attribute ("path") ?? "").Split ('.') [0]);

		var types = new List<ManifestAttributeType> ();
		foreach (var type in metadata.Elements ("type")) {
			if ((string?) type.Attribute ("ignore") == "true") {
				continue;
			}
			string element = (string?) type.Attribute ("name") ?? "";
			string attributeName = (string?) type.Attribute ("managedName") ??
				string.Concat (element.Split ('-').Select (Capitalize)) + "Attribute";
			string outputFile = ((string?) type.Attribute ("outputFile") ?? "").Replace ('\\', Path.DirectorySeparatorChar);
			var sourceProperties = PropertyPattern.Matches (File.ReadAllText (Path.Combine (root, outputFile)))
				.ToDictionary (match => match.Groups ["name"].Value, StringComparer.Ordinal);

			var properties = new List<ManifestProperty> ();
			foreach (var metadataElement in elements [element]) {
				string xmlName = ((string?) metadataElement.Attribute ("path") ?? "").Substring (element.Length + 1);
				string propertyName = (string?) metadataElement.Attribute ("name") ?? Capitalize (xmlName);
				Assert.IsTrue (sourceProperties.TryGetValue (propertyName, out var match),
					$"metadata.xml exposes {element}.{xmlName}, but {outputFile} has no property '{propertyName}'.");
				properties.Add (new ManifestProperty (element, xmlName, propertyName,
					match.Groups ["type"].Value.TrimEnd ('?'), match.Groups ["private"].Success));
			}
			types.Add (new ManifestAttributeType (element, (string?) type.Attribute ("namespace") ?? "", attributeName, properties));
		}
		return types;
	}

	static string Capitalize (string value) => value.Length == 0 ? value : char.ToUpperInvariant (value [0]) + value.Substring (1);

	static XDocument GenerateManifest (IReadOnlyList<ManifestAttributeType> types, bool assemblyLevel, Func<ManifestProperty, object?> getSample)
	{
		var uses = new List<AttributeUse> ();
		foreach (var type in types) {
			string? owner = GetOwner (type.Element, assemblyLevel);
			var constructorArguments = new List<object> ();
			if (type.Element == "intent-filter") {
				constructorArguments.Add (new [] { "parity.intent.action" });
			}
			var namedArguments = new List<(string, object)> ();
			foreach (var property in type.Properties) {
				var sample = getSample (property);
				if (sample is null) {
					continue;
				}
				if (property.ReadOnly) {
					constructorArguments.Add (sample);
				} else if (SeparateInstanceProperties.ContainsKey (property.Path)) {
					uses.Add (new AttributeUse (owner, type.Namespace, type.AttributeName, [], [(property.PropertyName, sample)]));
				} else {
					namedArguments.Add ((property.PropertyName, sample));
				}
			}
			uses.Add (new AttributeUse (owner, type.Namespace, type.AttributeName, constructorArguments, namedArguments));
		}

		using var framework = EmitFramework ();
		using var application = EmitApplication (uses, assemblyLevel);
		using var frameworkReader = new PEReader (framework);
		using var applicationReader = new PEReader (application);
		using var scanner = new JavaPeerScanner ();
		var peers = scanner.Scan ([("Mono.Android", frameworkReader), (AppAssemblyName, applicationReader)]);
		var generator = new ManifestGenerator {
			PackageName = "parity.app",
			MinSdkVersion = "24",
			TargetSdkVersion = "36",
			RuntimeProviderJavaName = RuntimeProviderJavaName,
		};
		return generator.Generate (null, peers, scanner.ScanAssemblyManifestInfo ()).Document;
	}

	// Returns the type that carries the attribute, or null for an assembly-level attribute.
	static string? GetOwner (string element, bool assemblyLevel) => element switch {
		"activity" or "intent-filter" or "layout" => ActivityType,
		"service" => "Example.ParityService",
		"receiver" => "Example.ParityReceiver",
		"provider" or "grant-uri-permission" => ProviderType,
		"application" or "uses-library" => assemblyLevel ? null : ApplicationType,
		"instrumentation" => assemblyLevel ? null : InstrumentationType,
		"meta-data" or "property" => assemblyLevel ? null : ActivityType,
		"permission" or "permission-group" or "permission-tree" or "uses-configuration" or "uses-feature" or "uses-permission" => null,
		_ => throw new NotSupportedException ($"metadata.xml binds <{element}>. Add it to {nameof (GetOwner)} so this test covers it."),
	};

	static MemoryStream EmitFramework ()
	{
		var pe = new PEAssemblyBuilder (RuntimeVersion);
		pe.EmitPreamble ("Mono.Android", "Mono.Android.dll");
		var metadata = pe.Metadata;
		var registerType = metadata.AddTypeReference (pe.SystemRuntimeRef,
			metadata.GetOrAddString ("Android.Runtime"), metadata.GetOrAddString ("RegisterAttribute"));
		var registerConstructor = AddConstructorRef (pe, registerType, ["java/lang/Object"]);
		var systemObject = metadata.AddTypeReference (pe.SystemRuntimeRef, metadata.GetOrAddString ("System"), metadata.GetOrAddString ("Object"));
		var javaObject = AddType (pe, "Java.Lang", "Object", systemObject);
		AddAttribute (pe, javaObject, registerConstructor, ["java/lang/Object"], []);
		foreach (var (ns, name, jniName) in new [] {
			("Android.App", "Activity", "android/app/Activity"),
			("Android.App", "Application", "android/app/Application"),
			("Android.App", "Instrumentation", "android/app/Instrumentation"),
			("Android.App", "Service", "android/app/Service"),
			("Android.App.Backup", "BackupAgent", "android/app/backup/BackupAgent"),
			("Android.Content", "BroadcastReceiver", "android/content/BroadcastReceiver"),
			("Android.Content", "ContentProvider", "android/content/ContentProvider"),
		}) {
			AddAttribute (pe, AddType (pe, ns, name, javaObject), registerConstructor, [jniName], []);
		}
		return Write (pe);
	}

	static MemoryStream EmitApplication (IReadOnlyList<AttributeUse> uses, bool assemblyLevel)
	{
		var pe = new PEAssemblyBuilder (RuntimeVersion);
		pe.EmitPreamble (AppAssemblyName, AppAssemblyName + ".dll");
		var metadata = pe.Metadata;
		var owners = new Dictionary<string, EntityHandle> (StringComparer.Ordinal);
		foreach (var (typeName, baseNamespace, baseName) in new [] {
			(ActivityType, "Android.App", "Activity"),
			(TargetActivityType, "Android.App", "Activity"),
			("Example.ParityService", "Android.App", "Service"),
			(BackupAgentType, "Android.App.Backup", "BackupAgent"),
			("Example.ParityReceiver", "Android.Content", "BroadcastReceiver"),
			(ProviderType, "Android.Content", "ContentProvider"),
			(ApplicationType, "Android.App", "Application"),
			(InstrumentationType, "Android.App", "Instrumentation"),
		}) {
			if (assemblyLevel && typeName is ApplicationType or InstrumentationType) {
				continue;
			}
			var baseType = metadata.AddTypeReference (pe.MonoAndroidRef, metadata.GetOrAddString (baseNamespace), metadata.GetOrAddString (baseName));
			int dot = typeName.LastIndexOf ('.');
			owners [typeName] = AddType (pe, typeName.Substring (0, dot), typeName.Substring (dot + 1), baseType);
		}

		foreach (var use in uses) {
			var attributeType = metadata.AddTypeReference (pe.MonoAndroidRef,
				metadata.GetOrAddString (use.Namespace), metadata.GetOrAddString (use.AttributeName));
			var constructor = AddConstructorRef (pe, attributeType, use.ConstructorArguments);
			var parent = use.Owner is null ? EntityHandle.AssemblyDefinition : owners [use.Owner];
			AddAttribute (pe, parent, constructor, use.ConstructorArguments, use.NamedArguments);
		}
		return Write (pe);
	}

	static TypeDefinitionHandle AddType (PEAssemblyBuilder pe, string ns, string name, EntityHandle baseType)
	{
		var metadata = pe.Metadata;
		return metadata.AddTypeDefinition (TypeAttributes.Public | TypeAttributes.Class,
			metadata.GetOrAddString (ns), metadata.GetOrAddString (name), baseType,
			MetadataTokens.FieldDefinitionHandle (metadata.GetRowCount (TableIndex.Field) + 1),
			MetadataTokens.MethodDefinitionHandle (metadata.GetRowCount (TableIndex.MethodDef) + 1));
	}

	static MemberReferenceHandle AddConstructorRef (PEAssemblyBuilder pe, EntityHandle attributeType, IReadOnlyList<object> arguments) =>
		pe.AddMemberRef (attributeType, ".ctor", signature => signature.MethodSignature (isInstanceMethod: true).Parameters (arguments.Count,
			returnType => returnType.Void (),
			parameters => {
				foreach (var argument in arguments) {
					var type = parameters.AddParameter ().Type ();
					switch (argument) {
					case string []:
						type.SZArray ().String ();
						break;
					case string:
						type.String ();
						break;
					default:
						throw new NotSupportedException ($"Unsupported constructor argument type '{argument.GetType ()}'.");
					}
				}
			}));

	static void AddAttribute (PEAssemblyBuilder pe, EntityHandle parent, MemberReferenceHandle constructor,
		IReadOnlyList<object> constructorArguments, IReadOnlyList<(string Name, object Value)> namedArguments)
	{
		var blob = new BlobBuilder ();
		new BlobEncoder (blob).CustomAttributeSignature (out var fixedArguments, out var namedArgumentsEncoder);
		foreach (var argument in constructorArguments) {
			EncodeLiteral (fixedArguments.AddArgument (), argument);
		}
		var encoder = namedArgumentsEncoder.Count (namedArguments.Count);
		foreach (var (name, value) in namedArguments) {
			encoder.AddArgument (isField: false, out var type, out var nameEncoder, out var literal);
			if (value is string []) {
				type.SZArray ().ElementType ().String ();
			} else {
				EncodeScalarType (type.ScalarType (), value);
			}
			nameEncoder.Name (name);
			EncodeLiteral (literal, value);
		}
		pe.Metadata.AddCustomAttribute (parent, constructor, pe.Metadata.GetOrAddBlob (blob));
	}

	static void EncodeScalarType (CustomAttributeElementTypeEncoder type, object value)
	{
		switch (value) {
		case bool:
			type.Boolean ();
			break;
		case int:
			type.Int32 ();
			break;
		case float:
			type.Single ();
			break;
		case string:
			type.String ();
			break;
		case TypeSample:
			type.SystemType ();
			break;
		case EnumSample sample:
			type.Enum (sample.TypeName);
			break;
		default:
			throw new NotSupportedException ($"Unsupported sample type '{value.GetType ()}'.");
		}
	}

	static void EncodeLiteral (LiteralEncoder literal, object value)
	{
		switch (value) {
		case string [] array:
			var items = literal.Vector ().Count (array.Length);
			foreach (var item in array) {
				items.AddLiteral ().Scalar ().Constant (item);
			}
			break;
		case TypeSample sample:
			literal.Scalar ().SystemType (sample.TypeName);
			break;
		case EnumSample sample:
			literal.Scalar ().Constant (sample.Value);
			break;
		default:
			literal.Scalar ().Constant (value);
			break;
		}
	}

	static MemoryStream Write (PEAssemblyBuilder pe)
	{
		var stream = new MemoryStream ();
		pe.WritePE (stream);
		stream.Position = 0;
		return stream;
	}
}
