using System;
using System.Linq;
using Java.Interop.Tools.Generator;
using Java.Interop.Tools.JavaCallableWrappers;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Generates `Deconstruct ()`, so C# can write `var (x, label) = point;`, for:
	//
	//   - Kotlin data classes, from the `componentN ()` functions:
	//
	//       data class Point (val x: Int, val label: String?)
	//
	//   - Java records, from the record component accessors:
	//
	//       record Point (int x, String label) { }
	//
	// Both get:
	//
	//   public void Deconstruct (out int x, out string? label)
	//   {
	//       x = this.Component1 ();  // Java record: x = this.X;
	//       label = this.Component2 ();  // Java record: label = this.Label;
	//   }
	public class DeconstructMethod : MethodWriter
	{
		const string MethodName = "Deconstruct";

		readonly bool suppress_obsolete_warning;

		public static void Add (ClassWriter writer, ClassGen klass, CodeGenerationOptions opt)
		{
			if (klass.KotlinDataClassComponents is string [] kotlin_names)
				Add (writer, klass, opt, kotlin_names, GetKotlinDataClassComponents (klass, kotlin_names));
			else if (klass.RecordComponents is string [] record_names)
				Add (writer, klass, opt, record_names, GetRecordComponents (klass, record_names));
		}

		// Value-class types mangle the JVM name, for example `component3-4GSrONk`.
		static (Method, string)? [] GetKotlinDataClassComponents (ClassGen klass, string [] names) =>
			names.Select ((_, i) => {
				var java_name = "component" + (i + 1);
				var m = klass.Methods.FirstOrDefault (m => IsComponent (m) &&
						(m.JavaName == java_name || m.JavaName.StartsWith (java_name + "-", StringComparison.Ordinal)));
				return m is null ? null : ((Method, string)?) (m, $"this.{m.AdjustedName} ()");
			}).ToArray ();

		// Accessors are properties, unless they stay methods, for example to implement an interface method.
		static (Method, string)? [] GetRecordComponents (ClassGen klass, string [] names) =>
			names.Select (name => {
				if (klass.Properties.FirstOrDefault (p => p.Getter.JavaName == name && IsComponent (p.Getter)) is Property p)
					return ((Method, string)?) (p.Getter, $"this.{p.AdjustedName}");
				if (klass.Methods.FirstOrDefault (m => m.JavaName == name && IsComponent (m)) is Method m)
					return ((Method, string)?) (m, $"this.{m.AdjustedName} ()");
				return null;
			}).ToArray ();

		static bool IsComponent (Method m) =>
			m.IsValid && !m.IsVoid && !m.IsStatic && m.Visibility == "public" && m.Parameters.Count == 0 && string.IsNullOrEmpty (m.ExplicitInterface);

		static void Add (ClassWriter writer, ClassGen klass, CodeGenerationOptions opt, string [] names, (Method Getter, string Access)? [] found)
		{
			if (klass.Name == MethodName ||
				writer.Methods.Any (m => m.Name == MethodName) ||
				writer.Properties.Any (p => p.Name == MethodName) ||
				writer.Fields.Any (f => f.Name == MethodName) ||
				writer.Events.Any (e => e.Name == MethodName) ||
				writer.Delegates.Any (d => d.Name == MethodName) ||
				writer.NestedTypes.Any (t => t.Name == MethodName) ||
				klass.RequiresNewForMemberName (MethodName, opt))
				return;

			// Kotlin allows names that are not valid C# identifiers, for example `first-name`.
			var safe_names = names.Select (n => opt.GetSafeIdentifier (n)).ToArray ();
			if (safe_names.Distinct ().Count () != safe_names.Length || !safe_names.All (IdentifierValidator.IsValidIdentifier))
				return;

			if (found.Any (c => c is null))
				return;
			var components = found.Select (c => c.Value).ToArray ();

			var api_available_since = klass.ApiAvailableSince;
			var api_removed_since = klass.ApiRemovedSince;
			foreach (var (component, _) in components) {
				if (component.ApiAvailableSince > api_available_since)
					api_available_since = component.ApiAvailableSince;
				if (component.ApiRemovedSince > 0 && (api_removed_since == 0 || component.ApiRemovedSince < api_removed_since))
					api_removed_since = component.ApiRemovedSince;
			}

			var supported_from = api_available_since > opt.MinimumApiLevel
				? api_available_since
				: new AndroidSdkVersion (opt.MinimumApiLevel);
			if (api_removed_since > 0 && api_removed_since <= supported_from)
				return;

			var deconstruct = new DeconstructMethod (klass, safe_names, components, opt);
			SourceWriterExtensions.AddSupportedOSPlatform (deconstruct.Attributes, api_available_since, opt);
			SourceWriterExtensions.AddUnsupportedOSPlatform (deconstruct.Attributes, api_removed_since, opt);
			writer.Methods.Add (deconstruct);
		}

		DeconstructMethod (ClassGen klass, string [] names, (Method Getter, string Access) [] components, CodeGenerationOptions opt)
		{
			Name = MethodName;
			IsPublic = true;
			ReturnType = TypeReferenceWriter.Void;

			Comments.Add (klass.KotlinDataClassComponents is null
				? "// Java record: returns the values of the record components."
				: "// Kotlin data class: returns the values of the 'componentN ()' functions.");

			for (var i = 0; i < names.Length; i++) {
				Parameters.Add (new MethodParameterWriter (names [i], new TypeReferenceWriter ("out " + opt.GetTypeReferenceName (components [i].Getter.RetVal))));
				Body.Add ($"{names [i]} = {components [i].Access};");
			}

			var getters = components.Select (c => c.Getter).ToArray ();
			SourceWriterExtensions.AddObsoleteIfError (Attributes, getters.FirstOrDefault (g => g.IsDeprecatedError), opt);
			SourceWriterExtensions.AddExperimental (Attributes, getters);

			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (klass, opt) && components.Any (c =>
				SourceWriterExtensions.WillEmitObsolete (c.Getter.Deprecated, opt, deprecatedSince: c.Getter.DeprecatedSince) ||
				SourceWriterExtensions.ReferencesObsoleteType (c.Getter, opt));
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
		}
	}
}
