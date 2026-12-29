using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class BoundInterface : InterfaceWriter
	{
		readonly List<TypeWriter> pre_sibling_types = new List<TypeWriter> ();
		readonly List<ISourceWriter> post_sibling_types = new List<ISourceWriter> ();
		readonly bool dont_generate;
		bool suppress_obsolete_signature;

		internal IReadOnlyList<TypeWriter> PreSiblingTypes => pre_sibling_types;
		internal IReadOnlyList<ISourceWriter> PostSiblingTypes => post_sibling_types;

		public BoundInterface (InterfaceGen iface, CodeGenerationOptions opt, CodeGeneratorContext context, GenerationInfo genInfo)
		{
			context.ContextTypes.Push (iface);

			Name = iface.Name;

			AddNestedSiblingTypes (iface, opt, context, genInfo);
			AddAlternativesClass (iface, opt, context);

			// If this interface is just fields and we can't generate any of them
			// then we don't need to write the interface.  We still keep this type
			// because it may have nested types or need an InterfaceMemberAlternativeClass.
			if (iface.IsConstSugar (opt) && iface.GetGeneratableFields (opt).Count () == 0) {
				dont_generate = true;
				return;
			}

			IsPartial = true;

			UsePriorityOrder = true;

			// Renaming happens up front, before any member is written, so that every writer -- and
			// in particular the callback name allocator, which snapshots a type's members the first
			// time it is asked about one of them -- observes the final managed names.
			iface.FixupInvokerMethodNames ();

			SetVisibility (iface.Visibility);

			iface.JavadocInfo?.AddJavadocs (Comments);
			Comments.Add ($"// Metadata.xml XPath interface reference: path=\"{iface.MetadataXPathReference}\"");

			SourceWriterExtensions.AddObsolete (Attributes, iface.DeprecatedComment, opt, iface.IsDeprecated, deprecatedSince: iface.DeprecatedSince);
			SourceWriterExtensions.AddExperimental (Attributes, iface);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, iface.AnnotatedVisibility, true, opt);

			if (!iface.IsConstSugar (opt)) {
				var signature = string.IsNullOrWhiteSpace (iface.Namespace)
					? iface.FullName.Replace ('.', '/')
					: iface.Namespace + "." + iface.FullName.Substring (iface.Namespace.Length + 1).Replace ('.', '/');

				var javaGenericInterfaces = iface.GetAllDerivedInterfaces ()
					.Prepend (iface)
					.SelectMany (i => i.JavaGenericInterfaces)
					.Distinct (StringComparer.Ordinal)
					.ToList ();
				var javaGenericInterfaceAttribute = opt.BuildingCoreAssembly || javaGenericInterfaces.Count == 0 ? string.Empty
					: ", JavaGenericInterfaces = new string[] { " + string.Join (", ", javaGenericInterfaces.Select (name =>
						"\"" + name.Replace ("\\", "\\\\").Replace ("\"", "\\\"") + "\"")) + " }";
				Attributes.Add (new RegisterAttr (iface.RawJniName, string.Empty, signature + "Invoker",
					additionalProperties: iface.AdditionalAttributeString () + javaGenericInterfaceAttribute));
			}

			if (iface.TypeParameters != null && iface.TypeParameters.Any ())
				Attributes.Add (new CustomAttr (iface.TypeParameters.ToGeneratedAttributeString ()));

			AddInheritedInterfaces (iface, opt);

			AddClassHandle (iface, opt);
			AddFields (iface, opt, context);
			AddProperties (iface, opt);
			AddMethods (iface, opt);
			AddIterableEnumerator (iface, opt);
			if (opt.SupportDefaultInterfaceMethods)
				KotlinDefaultArguments.AddMethods (this, iface, opt, context);
			AddNestedTypes (iface, opt, context, genInfo);

			// If this interface is just constant fields we don't need to add all the invoker bits
			if (iface.IsConstSugar (opt))
				return;

			if (!iface.AssemblyQualifiedName.Contains ('/')) {
				if (iface.Methods.Any (m => m.CanHaveStringOverload) || iface.Methods.Any (m => m.Asyncify || (!m.IsStatic && (KotlinSuspendMethodWrapper.ShouldGenerate (m, iface, opt) || KotlinFunctionOverload.HasOverloads (m, iface, opt)))) || AsyncEnumerableMethodWrapper.HasExtensions (iface, opt) || JavaFutureMethodWrapper.HasExtensions (iface, opt))
					post_sibling_types.Add (new InterfaceExtensionsClass (iface, null, opt));
			}

			post_sibling_types.Add (new InterfaceInvokerClass (iface, opt));

			if (KotlinSuspendInterfaceClass.ShouldGenerate (iface, opt))
				post_sibling_types.Add (new KotlinSuspendInterfaceClass (iface, opt));

			AddInterfaceEventHandler (iface, opt, context);

			context.ContextTypes.Pop ();
		}


		void AddNestedSiblingTypes (InterfaceGen iface, CodeGenerationOptions opt, CodeGeneratorContext context, GenerationInfo genInfo)
		{
			// Generate sibling types for nested types we don't want to nest
			foreach (var nest in iface.NestedTypes.Where (t => t.Unnest))
				pre_sibling_types.Add (SourceWriterExtensions.BuildManagedTypeModel (nest, opt, context, genInfo));
		}


		void AddAlternativesClass (InterfaceGen iface, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			if (iface.NoAlternatives)
				return;

			var staticMethods = iface.Methods.Where (m => m.IsStatic);

			if (iface.Fields.Any () || staticMethods.Any ()) {
				pre_sibling_types.Add (new InterfaceMemberAlternativeClass (iface, opt, context));
			}
		}

		void AddInterfaceEventHandler (InterfaceGen iface, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			if (!iface.IsListener)
				return;

			foreach (var method in iface.Methods.Where (m => m.EventName != string.Empty)) {
				if (method.RetVal.IsVoid || method.IsEventHandlerWithHandledProperty) {
					if (!method.IsSimpleEventHandler || method.IsEventHandlerWithHandledProperty) {
						var event_args_class = post_sibling_types.OfType<InterfaceEventArgsClass> ().SingleOrDefault (c => c.Name == iface.GetArgsName (method));

						// Check if there's an existing EventArgs class to add to
						if (event_args_class is null) {
							event_args_class = new InterfaceEventArgsClass (iface, method);
							post_sibling_types.Add (event_args_class);
						}

						event_args_class.AddMembersFromMethod (iface, method, opt);
					}
				} else {
					var del = new DelegateWriter {
						Name = iface.GetEventDelegateName (method),
						Type = new TypeReferenceWriter (opt.GetTypeReferenceName (method.RetVal)),
						IsPublic = true
					};

					SourceWriterExtensions.AddMethodParameters (del, method.Parameters, opt);

					post_sibling_types.Add (del);
				}
			}

			post_sibling_types.Add (new InterfaceEventHandlerImplClass (iface, opt, context));
		}

		void AddInheritedInterfaces (InterfaceGen iface, CodeGenerationOptions opt)
		{
			var ifaceIsObsolete = SourceWriterExtensions.IsTypeObsolete (iface, opt);
			var visited = new HashSet<string> (StringComparer.Ordinal);
			var emitted = new HashSet<string> (StringComparer.Ordinal);

			string GetManagedTypeName (ISymbol symbol, Dictionary<string, string> mappings)
			{
				if (symbol is GenericTypeParameter parameter)
					return mappings.TryGetValue (parameter.Definition.Name, out var mapped) ? mapped : parameter.Definition.Name;

				if (symbol is GenericSymbol generic) {
					if (generic.Gen is IRequireGenericMarshal marshal && !marshal.MayHaveManagedGenericArguments)
						return generic.Gen.FullName;

					var typeParams = generic.TypeParams.Select (p => GetManagedTypeName (p, mappings));
					return generic.Gen.FullName + "<" + string.Join (", ", typeParams) + ">";
				}

				return symbol.GetGenericType (mappings) ?? symbol.FullName;
			}

			void AddVisibleInterfaces (ISymbol symbol, Dictionary<string, string> mappings, bool inheritedThroughHiddenInterface = false)
			{
				var igen = (symbol is GenericSymbol generic ? generic.Gen : symbol) as InterfaceGen;
				// Constants-only interfaces can be represented by classes instead of C# interfaces.
				if (igen is null || igen.IsConstSugar (opt))
					return;

				if (inheritedThroughHiddenInterface && igen.IsGeneric &&
						(igen is not IRequireGenericMarshal marshal || marshal.MayHaveManagedGenericArguments))
					return;

				var typeName = GetManagedTypeName (symbol, mappings);
				if (igen.RawVisibility == "public") {
					var outputName = opt.GetOutputName (typeName);
					if (emitted.Add (outputName))
						Implements.Add (outputName);
					if (!ifaceIsObsolete && SourceWriterExtensions.IsSymbolObsolete (symbol, opt))
						suppress_obsolete_signature = true;
					return;
				}

				if (!visited.Add (typeName))
					return;

				var inheritedMappings = new Dictionary<string, string> (mappings);
				if (symbol is GenericSymbol inheritedGeneric) {
					for (var i = 0; i < inheritedGeneric.TypeParams.Length; i++)
						inheritedMappings [inheritedGeneric.Gen.TypeParameters [i].Name] = GetManagedTypeName (inheritedGeneric.TypeParams [i], mappings);
				}

				foreach (var parent in igen.Interfaces)
					AddVisibleInterfaces (parent, inheritedMappings, inheritedThroughHiddenInterface: true);
			}

			foreach (var isym in iface.Interfaces)
				AddVisibleInterfaces (isym, new Dictionary<string, string> ());

			if (Implements.Count == 0 && !iface.IsConstSugar (opt)) {
				Implements.Add ("IJavaObject");
				Implements.Add ("IJavaPeerable");
			}
		}

		void AddClassHandle (InterfaceGen iface, CodeGenerationOptions opt)
		{
			if (opt.SupportDefaultInterfaceMethods && (iface.HasDefaultMethods || iface.HasStaticMethods || iface.HasFieldsAsProperties))
				Fields.Add (new PeerMembersField (opt, iface.RawJniName, iface.Name, true));
		}

		void AddFields (InterfaceGen iface, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			// Interface fields are only supported with DIM
			if (!opt.SupportInterfaceConstants && !opt.SupportDefaultInterfaceMethods)
				return;

			var seen = new Dictionary<string, GenBase> ();
			var fields = iface.GetGeneratableFields (opt).ToList ();

			SourceWriterExtensions.AddFields (this, iface, fields, seen, opt, context);
		}

		void AddProperties (InterfaceGen iface, CodeGenerationOptions opt)
		{
			foreach (var prop in iface.Properties.Where (p => !p.Getter.IsStatic && !p.Getter.IsInterfaceDefaultMethod))
				Properties.Add (new BoundInterfacePropertyDeclaration (iface, prop, iface.AssemblyQualifiedName + "Invoker", opt));

			if (!opt.SupportDefaultInterfaceMethods)
				return;

			var dim_properties = iface.Properties.Where (p => p.Getter.IsInterfaceDefaultMethod || p.Getter.IsStatic);

			foreach (var prop in dim_properties) {
				if (prop.Getter.IsStatic && AsyncEnumerableMethodWrapper.ShouldGenerate (prop.Getter, iface, opt, prop))
					Methods.Add (new AsyncEnumerableMethodWrapper (prop.Getter, opt, property: prop, ownerType: iface));

				if (prop.Getter.IsStatic && JavaFutureMethodWrapper.ShouldGenerate (prop.Getter, iface, opt, prop))
					Methods.Add (new JavaFutureMethodWrapper (prop.Getter, opt, property: prop, ownerType: iface));

				if (prop.Getter.IsAbstract) {
					var baseProp = iface.BaseSymbol != null ? iface.BaseSymbol.GetPropertyByName (prop.Name, true) : null;
					if (baseProp != null) {
						if (baseProp.Type != prop.Getter.Return) {
							// This may not be required if we can change generic parameter support to return constrained type (not just J.L.Object).
							//writer.WriteLine ("{0}// skipped generating property {1} because its Java method declaration is variant that we cannot represent in C#", indent, property.Name);
							return;
						}
					}

					var bound_property = new BoundAbstractProperty (iface, prop, opt);
					Properties.Add (bound_property);

					if (prop.Type.StartsWith ("Java.Lang.ICharSequence", StringComparison.Ordinal) && !bound_property.IsOverride)
						Properties.Add (new BoundPropertyStringVariant (prop, opt, bound_property, iface));
				} else {
					var bound_property = new BoundProperty (iface, prop, opt, true, false);
					Properties.Add (bound_property);

					if (prop.Type.StartsWith ("Java.Lang.ICharSequence", StringComparison.Ordinal) && !bound_property.IsOverride)
						Properties.Add (new BoundPropertyStringVariant (prop, opt, bound_property, iface));
				}
			}
		}

		void AddMethods (InterfaceGen iface, CodeGenerationOptions opt)
		{
			foreach (var m in iface.Methods.Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod)) {
				Methods.Add (new BoundInterfaceMethodDeclaration (iface, m, iface.AssemblyQualifiedName + "Invoker", opt));
			}

			if (!opt.SupportDefaultInterfaceMethods)
				return;

			foreach (var method in iface.Methods.Where (m => m.IsInterfaceDefaultMethod || m.IsStatic)) {
				if (!method.IsValid)
					continue;

				Methods.Add (new BoundMethod (iface, method, opt, true));

				if (iface.MethodEmitsStringOverload (method))
					Methods.Add (new BoundMethodStringOverload (method, opt, iface));

				if (method.Asyncify)
					Methods.Add (new MethodAsyncWrapper (method, opt, iface));

				if (method.IsStatic && KotlinSuspendMethodWrapper.ShouldGenerate (method, iface, opt))
					Methods.Add (new KotlinSuspendMethodWrapper (method, opt));

				if (method.IsStatic && AsyncEnumerableMethodWrapper.ShouldGenerate (method, iface, opt))
					Methods.Add (new AsyncEnumerableMethodWrapper (method, opt, ownerType: iface));

				if (method.IsStatic && JavaFutureMethodWrapper.ShouldGenerate (method, iface, opt))
					Methods.Add (new JavaFutureMethodWrapper (method, opt, ownerType: iface));

				if (method.IsStatic)
					foreach (var overload in KotlinFunctionOverload.CreateOverloads (method, iface, opt))
						Methods.Add (overload);
			}
		}

		void AddIterableEnumerator (InterfaceGen iface, CodeGenerationOptions opt)
		{
			var iterator = IterableEnumerator.GetIteratorMethod (iface, opt);
			if (iterator == null)
				return;

			Implements.Add (IterableEnumerator.GetEnumerableType (opt));
			Methods.Add (new IterableGenericEnumeratorMethod (iterator, opt));
			Methods.Add (new IterableEnumeratorMethod (opt));
		}

		void AddNestedTypes (InterfaceGen iface, CodeGenerationOptions opt, CodeGeneratorContext context, GenerationInfo genInfo)
		{
			// Generate nested types for supported nested types.  This is a new addition in C#8.
			// Prior to this, types nested in an interface had to be generated as sibling types.
			// The "Unnest" property is used to support backwards compatibility with pre-C#8 bindings.
			foreach (var nest in iface.NestedTypes.Where (t => !t.Unnest)) {
				var nestedWriter = SourceWriterExtensions.BuildManagedTypeModel (nest, opt, context, genInfo);
				if (iface.RequiresNewForMemberName (nestedWriter.Name, opt))
					nestedWriter.IsShadow = true;
				if (nestedWriter is BoundInterface nestedIface) {
					foreach (var sibling in nestedIface.PreSiblingTypes)
						if (iface.RequiresNewForMemberName (sibling.Name, opt))
							sibling.IsShadow = true;
					foreach (var sibling in nestedIface.PostSiblingTypes) {
						if (sibling is TypeWriter typeWriter && iface.RequiresNewForMemberName (typeWriter.Name, opt))
							typeWriter.IsShadow = true;
						else if (sibling is DelegateWriter delegateWriter && iface.RequiresNewForMemberName (delegateWriter.Name, opt))
							delegateWriter.IsShadow = true;
					}
				}
				NestedTypes.Add (nestedWriter);
			}
		}

		public override void WriteSignature (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_signature, "0618", () => base.WriteSignature (writer));
		}

		public override void Write (CodeWriter writer)
		{
			WritePreSiblingClasses (writer);

			if (!dont_generate)
				base.Write (writer);

			WritePostSiblingClasses (writer);
		}

		public void WritePreSiblingClasses (CodeWriter writer)
		{
			foreach (var sibling in pre_sibling_types) {
				sibling.Write (writer);
				writer.WriteLine ();
			}
		}

		public void WritePostSiblingClasses (CodeWriter writer)
		{
			foreach (var sibling in post_sibling_types) {
				writer.WriteLine ();
				sibling.Write (writer);
			}
		}
	}
}
