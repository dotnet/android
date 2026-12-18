#nullable enable

using System;
using System.Linq;
using Java.Interop.Tools.Generator;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class JavaOptionalMethodWrapper : MethodWriter
	{
		bool suppress_obsolete_warning;

		public static bool ShouldGenerate (Method method, GenBase type, CodeGenerationOptions opt, string? emittedTypeName = null) =>
			method.IsValid && !method.IsOverride && !method.IsPropertyAccessor &&
			method.RetVal is { Symbol.JavaName: var returnType } && IsOptionalType (returnType) &&
			// Wrappers such as `Optional.OfOrNull (value)` are not useful.
			!IsOptionalType (type.JavaName) &&
			string.IsNullOrEmpty (method.ExplicitInterface) &&
			(opt.SupportDefaultInterfaceMethods || !method.IsInterfaceDefaultMethod) &&
			method.AdjustedName + "OrNull" != (emittedTypeName ?? type.Name) &&
			!type.ContainsName (method.AdjustedName + "OrNull") &&
			!type.Fields.Any (field => field.Name == method.AdjustedName + "OrNull") &&
			!HasGeneratedListenerMember (type, method.AdjustedName + "OrNull") &&
			!HasGeneratedAbstractInterfaceMember (type, method.AdjustedName + "OrNull") &&
			!HasKotlinCompanionMember (type, method.AdjustedName + "OrNull", opt) &&
			!HasNestedInterfaceGeneratedType (type, method.AdjustedName + "OrNull", opt) &&
			!type.HasOverlappingInheritedMember (method.AdjustedName + "OrNull", method.Parameters, opt) &&
			method.RetVal.FullName == opt.SymbolTable.Lookup (method.RetVal.JavaName)?.FullName;

		static bool IsOptionalType (string? javaName) =>
			javaName is "java.util.Optional" or "java.util.OptionalInt" or "java.util.OptionalLong" or "java.util.OptionalDouble";

		static bool HasGeneratedListenerMember (GenBase type, string name)
		{
			var connectors = type.Methods.Concat (type.Properties.Where (p => p.Setter != null).Select (p => p.Setter).OfType<Method> ());
			foreach (var connector in connectors) {
				if (!connector.IsListenerConnector || connector.EventName == "")
					continue;
				var listener = connector.ListenerType;
				if (listener is not { IsValid: true })
					continue;

				var eventName = connector.CalculateEventName (type.ContainsName);
				if (string.IsNullOrEmpty (eventName))
					continue;

				foreach (var method in listener.Methods) {
					if (method.EventName == "")
						continue;

					var nameSpec = listener.Methods.Count > 1 ? method.EventName ?? method.AdjustedName : "";
					var memberName = string.IsNullOrEmpty (nameSpec) ? eventName : nameSpec;
					if (memberName.StartsWith ("On", StringComparison.Ordinal))
						memberName = memberName.Substring (2);
					if (type.ContainsName (memberName))
						memberName += "Event";
					if (memberName == name ||
						!method.RetVal.IsVoid && !method.IsEventHandlerWithHandledProperty && "Impl" + memberName == name)
						return true;
				}
			}

			return false;
		}

		static bool HasGeneratedAbstractInterfaceMember (GenBase type, string name) =>
			type is ClassGen { IsAbstract: true } klass &&
			klass.GetAllDerivedInterfaces ().Any (iface =>
				iface.Methods.Any (method => !method.IsInterfaceDefaultMethod && !method.IsStatic && method.AdjustedName == name) ||
				iface.Properties.Any (property => property.AdjustedName == name));

		static bool HasKotlinCompanionMember (GenBase type, string name, CodeGenerationOptions opt)
		{
			if (type is not ClassGen klass)
				return false;

			var isObsoleteContext = SourceWriterExtensions.IsTypeObsolete (klass, opt);
			foreach (var (companion, field) in klass.GetKotlinCompanions ()) {
				if (!isObsoleteContext && (field.IsDeprecated || SourceWriterExtensions.IsTypeObsolete (companion, opt)))
					continue;

				if (companion.Properties.Any (property =>
					ClassGen.IsKotlinCompanionForwardable (property) &&
					!SourceWriterExtensions.ReferencesObsoleteType (property, opt) &&
					property.AdjustedName == name))
					return true;

				if (companion.Methods.Any (method =>
					ClassGen.IsKotlinCompanionForwardable (method) &&
					!SourceWriterExtensions.ReferencesObsoleteType (method, opt) &&
					method.AdjustedName == name))
					return true;
			}

			return false;
		}

		static bool HasNestedInterfaceGeneratedType (GenBase type, string name, CodeGenerationOptions opt) =>
			type.NestedTypes.OfType<InterfaceGen> ().Any (nested =>
				!nested.NoAlternatives &&
				(nested.Fields.Any () || nested.Methods.Any (m => m.IsStatic)) &&
				((nested.HasManagedName ? nested.Name.Substring (1) + "Consts" : nested.Name.Substring (1)) == name ||
					(!nested.HasManagedName && !opt.SupportInterfaceConstants && nested.Name.Substring (1) + "Consts" == name)));

		public static bool HasExtensions (InterfaceGen iface, CodeGenerationOptions opt, string? declaringTypeName = null)
		{
			var name = InterfaceExtensionsClass.GetName (iface, declaringTypeName);
			var prefix = string.IsNullOrEmpty (iface.Namespace) ? "" : iface.Namespace + ".";
			var companionInterface = prefix + "I" + name;
			var kotlinFacadeOwner = prefix + declaringTypeName + iface.Name;
			return JavaFutureMethodWrapper.IsPubliclyVisible (iface) &&
				iface.Methods.Any (m => !m.IsStatic && ShouldGenerate (m, iface, opt, name)) &&
				!opt.SymbolTable.ContainsManagedType (prefix + name) &&
				// The legacy companion drops the leading 'I' from the interface's managed name.
				!(opt.SymbolTable.Lookup (companionInterface) is InterfaceGen { HasManagedName: false, IsGeneratable: true } companion &&
					companion.FullName == companionInterface && InterfaceMemberAlternativeClass.ShouldGenerate (companion)) &&
				// Do not take the Kotlin facade's name, even if its writer has not run yet.
				!(opt.SymbolTable.Lookup (kotlinFacadeOwner) is ClassGen { IsGeneratable: true } owner &&
					owner.FullName == kotlinFacadeOwner && !owner.AssemblyQualifiedName.Contains ('/') && KotlinExtensionsClass.ShouldGenerate (owner));
		}

		public JavaOptionalMethodWrapper (Method method, GenBase owner, CodeGenerationOptions opt, string? selfType = null, bool isShadow = false, string? callTarget = null)
		{
			Name = method.AdjustedName + "OrNull";
			IsStatic = method.IsStatic || selfType != null;
			IsShadow = isShadow;
			SetVisibility (method.Visibility);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method.ApiAvailableSince < 24 ? new AndroidSdkVersion (24) : method.ApiAvailableSince, opt);
			SourceWriterExtensions.AddUnsupportedOSPlatform (Attributes, method.ApiRemovedSince, opt);
			SourceWriterExtensions.AddObsolete (Attributes, method, opt);
			if (selfType == null)
				SourceWriterExtensions.AddExperimental (Attributes, method);
			else
				SourceWriterExtensions.AddExperimental (Attributes, owner, method);
			var restriction = selfType != null && string.IsNullOrEmpty (method.AnnotatedVisibility)
				? owner.AnnotatedVisibility : method.AnnotatedVisibility;
			SourceWriterExtensions.AddRestrictToWarning (Attributes, restriction, false, opt);
			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (owner, opt) &&
				(SourceWriterExtensions.ReferencesObsoleteType (method, opt) ||
					(opt.UseRestrictToAttributes && !string.IsNullOrEmpty (restriction)));

			var names = KotlinSuspendMethodWrapper.GetNameAllocator (method.Parameters, opt);
			var self = names ("self");
			var optional = names ("__optional");
			var value = names ("__value");
			if (selfType != null)
				Parameters.Add (new MethodParameterWriter (self, new TypeReferenceWriter (selfType)) { IsExtension = true });
			var methodParameterOffset = Parameters.Count;
			this.AddMethodParameters (method.Parameters, opt);
			var callArguments = new string [method.Parameters.Count];
			for (var i = 0; i < method.Parameters.Count; i++) {
				var parameter = Parameters [methodParameterOffset + i];
				if (parameter.Name is "JNIEnv" or "JniHandleOwnership")
					parameter.Name = names (parameter.Name);
				callArguments [i] = parameter.Name + opt.GetNullForgiveness (method.Parameters [i]);
			}
			var target = selfType != null
				? self
				: method.IsStatic
					? GetGlobalTypeName (opt, callTarget ?? owner.FullName)
					: "this";
			Body.Add ($"var {optional} = {target}.{method.AdjustedName} ({string.Join (", ", callArguments)});");
			Body.Add ($"if ({optional} == null || !{optional}.IsPresent)");
			Body.Add ("\treturn null;");

			var primitive = method.RetVal.JavaName switch {
				"java.util.OptionalInt" => ("int?", "AsInt"),
				"java.util.OptionalLong" => ("long?", "AsLong"),
				"java.util.OptionalDouble" => ("double?", "AsDouble"),
				_ => default,
			};
			if (primitive.Item1 != null) {
				ReturnType = new TypeReferenceWriter (primitive.Item1);
				Body.Add ($"return {optional}.{primitive.Item2};");
				return;
			}

			var element = method.RetVal.JavaOptionalElementType;
			if (element == null || !CanMarshalElement (element, opt))
				element = opt.SymbolTable.Lookup ("java.lang.Object");

			suppress_obsolete_warning |= !SourceWriterExtensions.IsTypeObsolete (owner, opt) &&
				SourceWriterExtensions.IsSymbolObsolete (element, opt);
			ReturnType = new TypeReferenceWriter (opt.GetOutputName (element.FullName) + opt.NullableOperator);
			opt.UsesJavaOptional = true;
			Body.Add ($"var {value} = global::__JavaOptional.GetValue ({optional});");
			Body.Add ("try {");
			Body.Add ($"\treturn {element.FromNative (opt, value + ".Handle", false)};");
			Body.Add ("} finally {");
			Body.Add ($"\tglobal::Java.Interop.JniObjectReference.Dispose (ref {value});");
			Body.Add ("}");
		}

		static bool CanMarshalElement (ISymbol element, CodeGenerationOptions opt, bool insideCollection = false) => element switch {
			GenBase { HasNonPublicDeclaringType: true } => false,
			InterfaceGen iface => iface.IsValid && JavaFutureMethodWrapper.IsPubliclyVisible (iface) && !iface.IsConstSugar (opt),
			ClassGen { IsKotlinInlineClass: true } => false,
			GenBase gen => gen.IsValid && JavaFutureMethodWrapper.IsPubliclyVisible (gen),
			GenericSymbol generic => CanMarshalElement (generic.Gen, opt, insideCollection) && generic.TypeParams.All (p => CanMarshalElement (p, opt, insideCollection)),
			ArraySymbol array => CanMarshalArrayElement (array.ElementSymbol, opt, insideCollection),
			CollectionSymbol collection => collection.TypeParams == null || collection.TypeParams.All (p => CanMarshalElement (p, opt, insideCollection: true)),
			StringSymbol or CharSequenceSymbol => true,
			// Collection wrappers use JavaConvert for their elements, not the symbol's adapter.
			StreamSymbol or XmlPullParserSymbol or XmlResourceParserSymbol => !insideCollection,
			_ => false,
		};

		static bool CanMarshalArrayElement (ISymbol element, CodeGenerationOptions opt, bool insideCollection) =>
			!IsAdapterBacked (element) && element switch {
				// For example, the array converter returns string[] for a String[] even with an interface element type.
				CharSequenceSymbol or InterfaceGen or GenericSymbol { Gen: InterfaceGen } => false,
				SimpleSymbol { FullName: "bool" or "byte" or "char" or "double" or "float" or "int" or "long" or "short" or "sbyte" or "uint" or "ushort" or "ulong" } => true,
				_ => CanMarshalElement (element, opt, insideCollection),
			};

		static bool IsAdapterBacked (ISymbol element) => element switch {
			StreamSymbol or XmlPullParserSymbol or XmlResourceParserSymbol or CollectionSymbol => true,
			GenericSymbol generic => IsAdapterBacked (generic.Gen),
			ArraySymbol array => IsAdapterBacked (array.ElementSymbol),
			_ => false,
		};

		static string GetGlobalTypeName (CodeGenerationOptions opt, string typeName)
		{
			var outputName = typeName.StartsWith ("global::", StringComparison.Ordinal) ? typeName : opt.GetOutputName (typeName);
			return outputName.StartsWith ("global::", StringComparison.Ordinal) ? outputName : $"global::{outputName}";
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
		}
	}
}
