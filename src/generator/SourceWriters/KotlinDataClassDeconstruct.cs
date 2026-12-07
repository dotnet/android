using System;
using System.Linq;
using Java.Interop.Tools.Generator;
using Java.Interop.Tools.JavaCallableWrappers;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Kotlin data classes: generate `Deconstruct ()` from the `componentN ()` functions,
	// so C# can write `var (x, y) = point;`. For example:
	//
	//   data class Point (val x: Int, val label: String?)
	//
	// gets:
	//
	//   public void Deconstruct (out int x, out string? label)
	//   {
	//       x = this.Component1 ();
	//       label = this.Component2 ();
	//   }
	public class KotlinDataClassDeconstruct : MethodWriter
	{
		const string MethodName = "Deconstruct";

		readonly bool suppress_obsolete_warning;

		public static void Add (ClassWriter writer, ClassGen klass, CodeGenerationOptions opt)
		{
			var names = klass.KotlinDataClassComponents;
			if (names is null || klass.Name == MethodName ||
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

			var components = new Method [names.Length];
			for (var i = 0; i < names.Length; i++) {
				// Value-class types mangle the JVM name, for example `component3-4GSrONk`.
				var java_name = "component" + (i + 1);
				components [i] = klass.Methods.FirstOrDefault (m => m.IsValid && !m.IsVoid && !m.IsStatic && m.Visibility == "public" && m.Parameters.Count == 0 && string.IsNullOrEmpty (m.ExplicitInterface) &&
						(m.JavaName == java_name || m.JavaName.StartsWith (java_name + "-", StringComparison.Ordinal)));
				if (components [i] is null)
					return;
			}

			var api_available_since = klass.ApiAvailableSince;
			var api_removed_since = klass.ApiRemovedSince;
			foreach (var component in components) {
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

			var deconstruct = new KotlinDataClassDeconstruct (klass, safe_names, components, opt);
			SourceWriterExtensions.AddSupportedOSPlatform (deconstruct.Attributes, api_available_since, opt);
			SourceWriterExtensions.AddUnsupportedOSPlatform (deconstruct.Attributes, api_removed_since, opt);
			writer.Methods.Add (deconstruct);
		}

		KotlinDataClassDeconstruct (ClassGen klass, string [] names, Method [] components, CodeGenerationOptions opt)
		{
			Name = MethodName;
			IsPublic = true;
			ReturnType = TypeReferenceWriter.Void;

			Comments.Add ("// Kotlin data class: returns the values of the 'componentN ()' functions.");

			for (var i = 0; i < names.Length; i++) {
				Parameters.Add (new MethodParameterWriter (names [i], new TypeReferenceWriter ("out " + opt.GetTypeReferenceName (components [i].RetVal))));
				Body.Add ($"{names [i]} = this.{components [i].AdjustedName} ();");
			}

			SourceWriterExtensions.AddObsoleteIfError (Attributes, components.FirstOrDefault (c => c.IsDeprecatedError), opt);
			SourceWriterExtensions.AddExperimental (Attributes, components.FirstOrDefault (c => c.ExperimentalId != null));

			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (klass, opt) && components.Any (c =>
				SourceWriterExtensions.WillEmitObsolete (c.Deprecated, opt, deprecatedSince: c.DeprecatedSince) ||
				SourceWriterExtensions.ReferencesObsoleteType (c, opt));
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
		}
	}
}
