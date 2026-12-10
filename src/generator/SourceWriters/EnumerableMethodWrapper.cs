using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Exposes a method or property that returns a Kotlin `Flow<T>` as an `IAsyncEnumerable<T>` `*AsAsyncEnumerable` method,
	// and one that returns a Kotlin `Sequence<T>` or Java `Stream<T>` as an `IEnumerable<T>` `*AsEnumerable` method.
	// The generated `__KotlinCoroutines` type (see KotlinCoroutinesHelper) collects a flow at run time,
	// and the generated `__Enumerables` type (see EnumerablesHelper) iterates a sequence or stream.
	public class EnumerableMethodWrapper : MethodWriter
	{
		internal enum Kind { None, Flow, Sequence, Stream }

		readonly bool suppress_obsolete_warning;

		public static bool ShouldGenerate (Method method, GenBase type, CodeGenerationOptions opt, Property property = null) =>
			method.IsValid &&
			GetKind (method, opt) != Kind.None &&
			!IsMethodOrPropertyOverride (method, type, property) &&
			(opt.SupportDefaultInterfaceMethods || !method.IsInterfaceDefaultMethod) &&
			string.IsNullOrEmpty (property?.ExplicitInterface ?? method.ExplicitInterface) &&
			!type.ContainsName (GetName (method, property, opt));

		static Kind GetKind (Method method, CodeGenerationOptions opt)
		{
			var symbol = method.RetVal.Symbol is GenericSymbol generic ? generic.Gen : method.RetVal.Symbol;
			// `managedReturn` can change the C# return type.
			if (symbol is not GenBase type || method.RetVal.FullName != type.FullName)
				return Kind.None;
			if (method.KotlinFlowElementType != null)
				return IsFlow (type) && KotlinCoroutinesHelper.IsFlowSupported (opt) ? Kind.Flow : Kind.None;
			// Kotlin metadata tells that a `Sequence` is not null.
			if (type.JavaName == "kotlin.sequences.Sequence")
				return method.KotlinSequenceElementType != null && HasMethods (type, "iterator") ? Kind.Sequence : Kind.None;
			// A Java method has no Kotlin metadata; its element type comes from the generic return type.
			return type.JavaName == "java.util.stream.Stream" && HasMethods (type, "iterator", "close") ? Kind.Stream : Kind.None;
		}

		// `__Enumerables` calls these methods. Metadata can remove them.
		static bool HasMethods (GenBase type, params string [] names) =>
			names.All (name => type.GetAllDerivedInterfaces ().Prepend (type).Any (t => t.Methods.Any (m => m.JavaName == name && m.Parameters.Count == 0)));

		static bool IsMethodOrPropertyOverride (Method method, GenBase type, Property property)
		{
			if (property == null)
				return method.IsOverride;

			var managedOverride = property.Getter.ManagedOverride;
			if (property.Getter.IsAbstract) {
				bool isForcedNew = string.Equals (managedOverride, "new", System.StringComparison.OrdinalIgnoreCase);
				return !isForcedNew && type.BaseSymbol?.GetPropertyByName (property.Name, true) != null;
			}

			bool isOverride = !property.Getter.IsStatic &&
				(BoundProperty.ShouldForceOverride (property) ||
					type.BaseSymbol?.GetPropertyByName (property.Name, true) is Property baseProperty && !baseProperty.Getter.IsInterfaceDefaultMethod);

			if (string.Equals (managedOverride, "override", System.StringComparison.OrdinalIgnoreCase))
				return true;
			if (string.Equals (managedOverride, "new", System.StringComparison.OrdinalIgnoreCase) ||
				string.Equals (managedOverride, "virtual", System.StringComparison.OrdinalIgnoreCase) ||
				string.Equals (managedOverride, "none", System.StringComparison.OrdinalIgnoreCase))
				return false;

			return isOverride;
		}

		// True when the interface extensions class has a wrapper for an instance member.
		public static bool HasExtensions (InterfaceGen iface, CodeGenerationOptions opt) =>
			iface.Methods.Any (m => !m.IsStatic && ShouldGenerate (m, iface, opt)) ||
			iface.Properties.Any (p => !p.Getter.IsStatic && ShouldGenerate (p.Getter, iface, opt, p));

		static bool IsFlow (GenBase type) =>
			type.JavaName == "kotlinx.coroutines.flow.Flow" || type.GetAllDerivedInterfaces ().Any (i => i.JavaName == "kotlinx.coroutines.flow.Flow");

		internal static string GetName (Method method, Property property, CodeGenerationOptions opt) =>
			(property?.AdjustedName ?? (method.IsPropertyAccessor ? method.PropertyName : method.AdjustedName)) +
			(GetKind (method, opt) == Kind.Flow ? "AsAsyncEnumerable" : "AsEnumerable");

		internal static string [] GetParameterTypes (Method method, CodeGenerationOptions opt)
		{
			var types = GenBase.GetParameterTypes (method.Parameters, opt, stringOverload: false);
			return GetKind (method, opt) == Kind.Flow ? types.Append ("System.Threading.CancellationToken").ToArray () : types;
		}

		// Maps a Java generic return type, for example `java.util.stream.Stream<java.lang.Integer>`, to the
		// Kotlin type name of its element (`kotlin/Int?`) for KotlinSuspendMethodWrapper.GetResult.
		// Java elements can be null. Type parameters (names without a package), wildcards, generic types
		// and arrays become `Java.Lang.Object`.
		internal static string GetJavaElementType (string javaType)
		{
			int start = javaType.IndexOf ('<');
			if (start < 0 || !javaType.EndsWith (">", System.StringComparison.Ordinal))
				return "kotlin/Any?";
			var element = javaType.Substring (start + 1, javaType.Length - start - 2).Trim ();
			if (element.StartsWith ("? extends ", System.StringComparison.Ordinal))
				element = element.Substring ("? extends ".Length);
			if (element.IndexOfAny (['?', '<', '[']) >= 0 || !element.Contains ('.'))
				return "kotlin/Any?";
			return element switch {
				"java.lang.Boolean"   => "kotlin/Boolean?",
				"java.lang.Byte"      => "kotlin/Byte?",
				"java.lang.Character" => "kotlin/Char?",
				"java.lang.Short"     => "kotlin/Short?",
				"java.lang.Integer"   => "kotlin/Int?",
				"java.lang.Long"      => "kotlin/Long?",
				"java.lang.Float"     => "kotlin/Float?",
				"java.lang.Double"    => "kotlin/Double?",
				"java.lang.String"    => "kotlin/String?",
				_                     => element + "?",
			};
		}

		public EnumerableMethodWrapper (Method method, CodeGenerationOptions opt, string selfType = null, Property property = null, GenBase ownerType = null)
		{
			var kind = GetKind (method, opt);
			if (kind == Kind.Flow)
				opt.UsesKotlinFlows = true;
			else if (kind == Kind.Sequence)
				opt.UsesKotlinSequences = true;
			else
				opt.UsesJavaStreams = true;

			Name = GetName (method, property, opt);
			IsStatic = method.IsStatic || selfType != null;
			ownerType ??= method.DeclaringType;
			if (selfType == null)
				IsShadow = ownerType.RequiresNewForMethod (Name, GetParameterTypes (method, opt), opt);

			SetVisibility (method.Visibility);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);
			SourceWriterExtensions.AddObsolete (Attributes, method, opt);
			SourceWriterExtensions.AddExperimental (Attributes, method);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, method.AnnotatedVisibility, false, opt);

			var names = KotlinSuspendMethodWrapper.GetNameAllocator (method.Parameters, opt);
			var self = names ("self");
			var token = names ("cancellationToken");
			var value = names ("__value");

			if (selfType != null)
				Parameters.Add (new MethodParameterWriter (self, new TypeReferenceWriter (selfType)) { IsExtension = true });
			foreach (var p in method.Parameters) {
				var type = opt.GetTypeReferenceName (p);
				if (p.Symbol is ArraySymbol array && array.IsParams && type.StartsWith ("params ", System.StringComparison.Ordinal))
					type = type.Substring ("params ".Length);
				var parameter = new MethodParameterWriter (opt.GetSafeIdentifier (p.Name), new TypeReferenceWriter (type));
				if (p.IsEnumified)
					parameter.Attributes.Add (new GeneratedEnumAttr ());
				if (p.Annotation != null)
					parameter.Attributes.Add (new CustomAttr (p.Annotation));
				Parameters.Add (parameter);
			}
			if (kind == Kind.Flow)
				Parameters.Add (new MethodParameterWriter (token, new TypeReferenceWriter ("global::System.Threading.CancellationToken")) { DefaultValue = "default" });

			var target = selfType != null ? $"{self}." : "";
			target += property != null ? property.AdjustedName : $"{method.AdjustedName} ({method.Parameters.GetCall (opt)})";

			var element_type = kind == Kind.Flow ? method.KotlinFlowElementType : method.KotlinSequenceElementType ?? GetJavaElementType (method.RetVal.RawJavaType);
			var element = KotlinSuspendMethodWrapper.GetResult (element_type, value, opt);
			if (element.Type == null)
				element = ("global::Java.Lang.Object", value, value);

			if (kind == Kind.Flow) {
				ReturnType = new TypeReferenceWriter ($"global::System.Collections.Generic.IAsyncEnumerable<{element.Type}>");
				Body.Add ($"return {KotlinCoroutinesHelper.TypeName}.AsAsyncEnumerable<{element.Type}> ({target}, {value} => {element.Convert}, {token});");
			} else {
				ReturnType = new TypeReferenceWriter ($"global::System.Collections.Generic.IEnumerable<{element.Type}>");
				// The stream opens when it is returned, so get it only when the enumeration starts, in the `try` that closes it.
				var source = kind == Kind.Stream ? $"() => {target}" : target;
				Body.Add ($"return {EnumerablesHelper.TypeName}.AsEnumerable<{element.Type}> ({source}, {value} => {element.Convert});");
			}

			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (method.DeclaringType, opt) &&
				SourceWriterExtensions.ReferencesObsoleteType (method, opt);
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
		}
	}
}
