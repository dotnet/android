using System;
using System.Collections.Generic;
using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Kotlin `companion object` members are instance members of the nested companion class,
	// and the static `Companion` field that holds the instance has the same name as that class,
	// so the field is not bound. For example:
	//
	//   class Foo { companion object { fun create (): Foo } }
	//
	// gets a private `__Companion` accessor and `public static Foo Create () => __Companion.Create ();`.
	// Members that would clash with an existing member (such as `@JvmStatic` methods, which are
	// already static methods of `Foo`) are not forwarded.
	static class KotlinCompanionMembers
	{
		public static void AddMembers (TypeWriter writer, ClassGen klass, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			var isObsoleteContext = SourceWriterExtensions.IsTypeObsolete (klass, opt);
			var className = opt.GetOutputName (klass.FullName);
			if (!opt.UseGlobal)
				className = $"global::{className}";

			foreach (var (companion, field) in klass.GetKotlinCompanions ()) {
				if (!field.Validate (opt, klass.TypeParameters, context))
					continue;
				if (!isObsoleteContext && (field.IsDeprecated || SourceWriterExtensions.IsTypeObsolete (companion, opt)))
					continue;

				var names = new HashSet<string> (StringComparer.Ordinal) { writer.Name };
				names.UnionWith (writer.Fields.Select (f => f.Name));
				names.UnionWith (writer.Properties.Select (p => p.Name));
				names.UnionWith (writer.Events.Select (e => e.Name));
				names.UnionWith (writer.Delegates.Select (d => d.Name));
				names.UnionWith (writer.NestedTypes.Select (t => t.Name));
				var methodNames = new HashSet<string> (writer.Methods.Select (m => m.Name), StringComparer.Ordinal);
				var signatures = new HashSet<string> (StringComparer.Ordinal);
				foreach (var method in writer.Methods) {
					var sourceParameters = klass.Methods
						.Where (m => m.AdjustedName == method.Name && m.Parameters.Count >= method.Parameters.Count)
						.Where (m => method.Parameters.Select ((p, i) => GetTypeName (p.Type) == NormalizeTypeName (opt.GetTypeReferenceName (m.Parameters [i]))).All (matches => matches))
						.Select (m => m.Parameters)
						.FirstOrDefault ();
					signatures.Add (GetSignature (method.Name, method.Parameters, sourceParameters));
				}

				// The companion instance is never null.
				field.NotNull = true;
				var accessor = new BoundFieldAsProperty (klass, field, opt, isShadow: klass.RequiresNewForMemberName ("__" + field.Name, opt)) {
					Name = "__" + field.Name,
					IsPrivate = true,
					HasSet = false,
				};
				if (names.Contains (accessor.Name) || methodNames.Contains (accessor.Name))
					continue;
				names.Add (accessor.Name);
				accessor.Attributes.RemoveAll (a => a is RegisterAttr);
				var properties = new List<PropertyWriter> ();
				var methods = new List<MethodWriter> ();

				foreach (var p in companion.Properties) {
					if (!ClassGen.IsKotlinCompanionForwardable (p) || SourceWriterExtensions.ReferencesObsoleteType (p, opt))
						continue;
					var name = p.AdjustedName;
					if (names.Contains (name) || methodNames.Contains (name) || !CanHide (klass, name, null, opt, out var isShadow))
						continue;
					names.Add (name);
					properties.Add (new KotlinCompanionProperty (p, accessor.Name, isShadow, opt));
				}

				foreach (var m in companion.Methods) {
					if (!ClassGen.IsKotlinCompanionForwardable (m) || SourceWriterExtensions.ReferencesObsoleteType (m, opt))
						continue;
					var name = m.AdjustedName;
					var paramTypes = GenBase.GetParameterTypes (m.Parameters, opt, stringOverload: false);
					if (names.Contains (name) || !CanHide (klass, name, paramTypes, opt, out var isShadow))
						continue;
					var method = new KotlinCompanionMethod (m, $"{className}.{accessor.Name}", isShadow, opt);
					if (!signatures.Add (GetSignature (name, method.Parameters, m.Parameters)))
						continue;
					methodNames.Add (name);
					methods.Add (method);
				}

				if (properties.Count == 0 && methods.Count == 0)
					continue;
				writer.Properties.Add (accessor);
				foreach (var p in properties)
					writer.Properties.Add (p);
				foreach (var m in methods)
					writer.Methods.Add (m);
			}
		}

		// A forwarder can hide the forwarder of a base class companion (with `new`), but not other inherited members.
		static bool CanHide (ClassGen klass, string name, string [] paramTypes, CodeGenerationOptions opt, out bool isShadow)
		{
			isShadow = klass.RequiresNewForMethod (name, paramTypes, opt);
			return !isShadow || klass.HidesBaseKotlinCompanionMember (name, paramTypes, opt);
		}

		// Nullable annotations and `params` are not part of a C# signature.
		static string GetSignature (string name, IEnumerable<MethodParameterWriter> parameters, ParameterList sourceParameters = null) =>
			name + "(" + string.Join (",", parameters.Select ((p, i) => {
				var type = GetTypeName (p.Type);
				if (sourceParameters == null || !sourceParameters [i].IsKotlinInlineClass)
					type = type.TrimEnd ('?');
				return type;
			})) + ")";

		static string GetTypeName (TypeReferenceWriter type) =>
			NormalizeTypeName ((type.Namespace.HasValue () ? type.Namespace + "." : "") + type.Name);

		static string NormalizeTypeName (string type) =>
			type.Replace ("params ", "").Replace ("global::", "");
	}

	public class KotlinCompanionMethod : MethodWriter
	{
		public KotlinCompanionMethod (Method method, string accessor, bool isShadow, CodeGenerationOptions opt)
		{
			Name = method.AdjustedName;
			IsStatic = true;
			IsPublic = true;
			IsShadow = isShadow;
			ReturnType = new TypeReferenceWriter (opt.GetTypeReferenceName (method.RetVal));

			SourceWriterExtensions.AddObsolete (Attributes, method.Deprecated, opt, deprecatedSince: method.DeprecatedSince);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, method.AnnotatedVisibility, false, opt);
			if (method.IsReturnEnumified)
				Attributes.Add (new GeneratedEnumAttr (true));
			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);
			SourceWriterExtensions.AddMethodCustomAttributes (Attributes, method);

			this.AddMethodParameters (method.Parameters, opt);
			Body.Add ($"{(method.IsVoid ? "" : "return ")}{accessor}.{method.AdjustedName} ({method.Parameters.GetCall (opt)});");
		}
	}

	public class KotlinCompanionProperty : PropertyWriter
	{
		public KotlinCompanionProperty (Property property, string accessor, bool isShadow, CodeGenerationOptions opt)
		{
			Name = property.AdjustedName;
			IsStatic = true;
			IsPublic = true;
			IsShadow = isShadow;
			PropertyType = new TypeReferenceWriter (opt.GetTypeReferenceName (property.Getter.RetVal));

			if (property.IsWholePropertyDeprecated) {
				SourceWriterExtensions.AddObsolete (Attributes, property.Getter.Deprecated, opt, deprecatedSince: property.Getter.DeprecatedSince);
			} else {
				SourceWriterExtensions.AddObsolete (GetterAttributes, property.Getter.Deprecated, opt, deprecatedSince: property.Getter.DeprecatedSince);
				SourceWriterExtensions.AddObsolete (SetterAttributes, property.Setter?.Deprecated, opt, deprecatedSince: property.Setter?.DeprecatedSince);
			}
			SourceWriterExtensions.AddRestrictToWarning (GetterAttributes, property.Getter.AnnotatedVisibility, false, opt);
			SourceWriterExtensions.AddRestrictToWarning (SetterAttributes, property.Setter?.AnnotatedVisibility, false, opt);
			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, property.Getter, opt);
			SourceWriterExtensions.AddAllowNull (Attributes, property, opt);
			SourceWriterExtensions.AddMethodCustomAttributes (GetterAttributes, property.Getter);

			HasGet = true;
			GetBody.Add ($"return {accessor}.{Name};");
			if (property.Setter != null) {
				HasSet = true;
				SourceWriterExtensions.AddSupportedOSPlatform (SetterAttributes, property.Setter, opt);
				SourceWriterExtensions.AddMethodCustomAttributes (SetterAttributes, property.Setter);
				SetBody.Add ($"{accessor}.{Name} = value;");
			}
		}
	}
}
