using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using MonoDroid.Generation;
using Xamarin.Android.Binder;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class BoundClass : ClassWriter
	{
		readonly CodeGenerationOptions opt;
		readonly List<TypeWriter> sibling_types = new List<TypeWriter> ();
		bool suppress_obsolete_signature;

		internal IReadOnlyList<TypeWriter> SiblingTypes => sibling_types;

		public BoundClass (ClassGen klass, CodeGenerationOptions opt, CodeGeneratorContext context, GenerationInfo generationInfo)
		{
			context.ContextTypes.Push (klass);
			context.ContextGeneratedMethods = new List<Method> ();

			var is_enum = klass.base_symbol != null && klass.base_symbol.FullName == "Java.Lang.Enum";

			if (is_enum)
				generationInfo.Enums.Add (klass.RawJniName.Replace ('/', '.') + ":" + klass.Namespace + ":" + klass.JavaSimpleName);

			this.opt = opt;

			Name = klass.Name;

			SetVisibility (klass.Visibility);
			IsAbstract = klass.IsAbstract;
			IsSealed = klass.IsFinal;
			IsPartial = true;

			UsePriorityOrder = true;

			AddImplementedInterfaces (klass);

			klass.JavadocInfo?.AddJavadocs (Comments);
			Comments.Add ($"// Metadata.xml XPath class reference: path=\"{klass.MetadataXPathReference}\"");

			SourceWriterExtensions.AddObsolete (Attributes, klass.DeprecatedComment, opt, forceDeprecate: klass.IsDeprecated, deprecatedSince: klass.DeprecatedSince);
			SourceWriterExtensions.AddExperimental (Attributes, klass);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, klass.AnnotatedVisibility, true, opt);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, klass, opt);

			Attributes.Add (new RegisterAttr (klass.RawJniName,
					signature: null,
					connector: IsAbstract ? Name + "Invoker" : null,
					noAcw: true,
					additionalProperties: klass.AdditionalAttributeString ()) {
				UseGlobal       = true,
				UseShortForm    = true,
			});

			if (klass.TypeParameters != null && klass.TypeParameters.Any ())
				Attributes.Add (new CustomAttr (klass.TypeParameters.ToGeneratedAttributeString ()));

			// Figure out our base class
			string obj_type = null;

			if (klass.base_symbol != null)
				obj_type = klass.base_symbol is GenericSymbol gs &&
					gs.IsConcrete ? gs.GetGenericType (null) : opt.GetOutputName (klass.base_symbol.FullName);

			if (klass.InheritsObject && obj_type != null)
				Inherits = obj_type;

			if (!SourceWriterExtensions.IsTypeObsolete (klass, opt) && klass.InheritsObject && SourceWriterExtensions.IsSymbolObsolete (klass.base_symbol, opt))
				suppress_obsolete_signature = true;

			// Handle fields
			var seen = new Dictionary<string, GenBase> ();

			SourceWriterExtensions.AddFields (this, klass, klass.Fields, seen, opt, context);

			var ic = new InterfaceConstsClass (klass, seen, opt, context);

			if (ic.ShouldGenerate) {
				if (klass.RequiresNewForMemberName (ic.Name, opt))
					ic.IsShadow = true;
				NestedTypes.Add (ic);
			}

			// Sibling classes
			if (!klass.AssemblyQualifiedName.Contains ('/')) {
				foreach (InterfaceExtensionInfo nestedIface in klass.GetNestedInterfaceTypes ())
					if (nestedIface.Type.Methods.Any (m => m.CanHaveStringOverload) || nestedIface.Type.Methods.Any (m => m.Asyncify || (!m.IsStatic && (KotlinSuspendMethodWrapper.ShouldGenerate (m, nestedIface.Type, opt) || KotlinFunctionOverload.HasOverloads (m, nestedIface.Type, opt)))) || AsyncEnumerableMethodWrapper.HasExtensions (nestedIface.Type, opt) || JavaFutureMethodWrapper.HasExtensions (nestedIface.Type, opt))
						sibling_types.Add (new InterfaceExtensionsClass (nestedIface.Type, nestedIface.DeclaringType, opt));

				if (KotlinExtensionsClass.ShouldGenerate (klass)) {
					var unsignedReceivers = AddUnsignedExtensionReceivers (klass, opt, context);
					sibling_types.Add (new KotlinExtensionsClass (klass, opt, unsignedReceivers));
				}
			}

			if (klass.IsAbstract)
				sibling_types.Add (new ClassInvokerClass (klass, opt));

			AddNestedTypes (klass, opt, context, generationInfo);
			AddBindingInfrastructure (klass, opt);
			AddConstructors (klass, opt, context);
			AddProperties (klass, opt);
			AddCovariantInterfaceProperties (klass, opt);
			AddMethods (klass, opt, context);
			AddCovariantInterfaceMethods (klass, opt);
			AddAbstractMembers (klass, opt, context);
			AddExplicitGenericInterfaceMembers (klass, opt);
			KotlinDefaultArguments.AddMethods (this, klass, opt, context);
			DeconstructMethod.Add (this, klass, opt);
			AddCharSequenceEnumerator (klass, opt);
			KotlinCompanionMembers.AddMembers (this, klass, opt, context);
			KotlinOperators.Add (this, klass, opt);

			context.ContextGeneratedMethods.Clear ();
			context.ContextTypes.Pop ();
		}

		Dictionary<Method, (Method Method, string Name)> AddUnsignedExtensionReceivers (ClassGen klass, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			var helpers = new Dictionary<Method, (Method Method, string Name)> ();
			var index = 0;
			foreach (var method in klass.Methods.Where (m => m.IsKotlinExtension && m.IsStatic && m.IsValid && m.Visibility == "public" && m.Parameters.Count > 0 && m.KotlinExtensionReceiverType != null)) {
				string name;
				do {
					name = $"__KotlinUnsignedReceiver{index++}";
				} while (klass.ContainsName (name));

				// Keep the signed binding for existing callers; marshal the unsigned receiver separately.
				var projected = method.Clone (klass);
				projected.Parameters.Replace (0, method.Parameters [0].CloneWithType (method.KotlinExtensionReceiverType));
				projected.Visibility = "internal";
				if (!projected.Validate (opt, new GenericParameterDefinitionList (), context))
					throw new InvalidOperationException ($"Unable to generate unsigned receiver for {klass.FullName}.{method.Name}.");

				Methods.Add (new BoundMethod (klass, projected, opt, false) { Name = name });
				helpers.Add (method, (projected, name));
			}
			return helpers;
		}

		void AddBindingInfrastructure (ClassGen klass, CodeGenerationOptions opt)
		{
			var membersField = new PeerMembersField (opt, klass.RawJniName, klass.Name, false) {
				IsShadow = klass.HasEnclosingAncestor (opt),
			};
			Fields.Add (membersField);

			if (klass.BaseGen != null && klass.InheritsObject) {
				Properties.Add (new JniPeerMembersGetter ());
			}
		}

		void AddConstructors (ClassGen klass, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			// Add required constructor for all JLO inheriting classes
			if (klass.FullName != "Java.Lang.Object" && klass.InheritsObject) {
				if (!string.IsNullOrWhiteSpace (klass.PeerConstructorPartialMethod)) {
					Methods.Add (new ConstructorPartialMethod (klass.PeerConstructorPartialMethod));
				}
				Constructors.Add (new JavaLangObjectConstructor (klass, opt, klass.PeerConstructorPartialMethod));

				if (SourceWriterExtensions.UsesDeferredThrowableConstructor (klass)) {
					if (klass.Ctors.Any (c => c.Parameters.Count == 1 && c.Parameters [0].Type == "Java.Interop.JniObjectReferenceOptions"))
						throw new InvalidOperationException ($"The deferred throwable constructor for '{klass.FullName}' conflicts with a bound Java constructor.");
					var deferred = new ConstructorWriter {
						Name = klass.Name,
						IsInternal = true,
						BaseCall = "base (options)",
					};
					deferred.Comments.Add ("// Initializes an empty peer; the Java constructor is invoked by the derived binding.");
					deferred.Comments.Add ("/// <param name=\"options\">");
					deferred.Comments.Add ("/// Must be JniObjectReferenceOptions.None; other values throw before a peer is constructed.");
					deferred.Comments.Add ("/// </param>");
					deferred.Comments.Add ("/// <remarks>");
					deferred.Comments.Add ("/// No JNI reference is accepted or transferred. The forwarding chain preserves");
					deferred.Comments.Add ("/// peer-constructor partial hooks; JNI-dependent members require the derived binding");
					deferred.Comments.Add ("/// to complete peer construction.");
					deferred.Comments.Add ("/// </remarks>");
					deferred.Parameters.Add (new MethodParameterWriter ("options", new TypeReferenceWriter ("global::Java.Interop.JniObjectReferenceOptions")));
					if (!string.IsNullOrWhiteSpace (klass.PeerConstructorPartialMethod))
						deferred.Body.Add ($"{klass.PeerConstructorPartialMethod} ();");
					Constructors.Add (deferred);
				}
			}

			foreach (var ctor in klass.Ctors) {
				// Don't bind final or protected constructors
				if (klass.IsFinal && ctor.Visibility == "protected")
					continue;

				// Bind Java declared constructor
				Constructors.Add (new BoundConstructor(klass, ctor, klass.InheritsObject, opt, context));

				// If the constructor takes ICharSequence, create an overload constructor that takes a string
				if (ctor.Parameters.HasCharSequence && !klass.ContainsCtor (ctor.JniSignature.Replace ("java/lang/CharSequence", "java/lang/String")))
					Constructors.Add (new StringOverloadConstructor(klass, ctor, klass.InheritsObject, opt, context));
			}

			KotlinDefaultArguments.AddConstructors (this, klass, opt, context);
		}

		void AddCharSequenceEnumerator (ClassGen klass, CodeGenerationOptions opt)
		{
			if (GetExposedInterfaces (klass, opt).Any (iface => iface.FullName == "Java.Lang.ICharSequence")) {
				Methods.Add (new CharSequenceEnumeratorMethod ());
				var genericEnum = new CharSequenceGenericEnumeratorMethod {
					IsShadow = klass.RequiresNewForMethod ("GetEnumerator", [], opt),
				};
				Methods.Add (genericEnum);
			}
		}

		void AddImplementedInterfaces (ClassGen klass)
		{
			var classIsObsolete = SourceWriterExtensions.IsTypeObsolete (klass, opt);
			foreach (var isym in klass.Interfaces) {
				if ((!(isym is GenericSymbol gs) ? isym : gs.Gen) is InterfaceGen gen && (gen.IsConstSugar (opt) || gen.RawVisibility != "public"))
					continue;

				Implements.Add (opt.GetOutputName (isym.FullName));
				if (!classIsObsolete && SourceWriterExtensions.IsSymbolObsolete (isym, opt))
					suppress_obsolete_signature = true;
			}
		}

		void AddExplicitGenericInterfaceMembers (ClassGen klass, CodeGenerationOptions opt)
		{
			var added = new HashSet<string> (StringComparer.Ordinal);

			void AddMembers (GenericSymbol gs, Dictionary<string, string> mappings)
			{
				if (!gs.IsConcrete)
					return;

				var key = gs.Gen.FullName + "<" + string.Join (", ", gs.Gen.TypeParameters.Select (parameter => mappings.TryGetValue (parameter.Name, out var mapped) ? mapped : parameter.Name)) + ">";
				if (!added.Add (key))
					return;

				// FIXME: not sure if excluding default methods is a valid idea...
				foreach (var m in gs.Gen.Methods) {
					if (m.IsInterfaceDefaultMethod || m.IsStatic)
						continue;
					if (m.IsGeneric)
						Methods.Add (new GenericExplicitInterfaceImplementationMethod (m, gs, FindConcreteMethod (klass, m, mappings, opt), mappings, opt));
				}

				foreach (var p in gs.Gen.Properties) {
					if (p.Getter?.IsInterfaceDefaultMethod == true || p.Getter?.IsStatic == true)
						continue;

					if (p.Setter?.IsInterfaceDefaultMethod == true || p.Setter?.IsStatic == true)
						continue;

					if (p.IsGeneric) {
						//If the property type is Java.Lang.Object, we don't need to generate an explicit implementation
						if (p.Getter?.RetVal.GetGenericType (mappings) == "Java.Lang.Object")
							return;
						if (p.Setter?.Parameters [0].GetGenericType (mappings) == "Java.Lang.Object")
							return;

						Properties.Add (new GenericExplicitInterfaceImplementationProperty (p, gs, klass.GetPropertyByName (p.Name, false), gs.Gen.AssemblyQualifiedName + "Invoker", mappings, opt));
					}
				}
			}

			Dictionary<string, string> GetMappings (GenericSymbol generic, Dictionary<string, string> inheritedMappings = null)
			{
				var mappings = inheritedMappings is null
					? new Dictionary<string, string> ()
					: new Dictionary<string, string> (inheritedMappings);
				for (var i = 0; i < generic.TypeParams.Length; i++) {
					var typeParameter = generic.Gen.TypeParameters [i];
					var typeArgument = generic.TypeParams [i].GetGenericType (mappings) ?? generic.TypeParams [i].FullName;
					mappings [typeParameter.Name] = typeArgument;
				}
				return mappings;
			}

			var visited = new HashSet<string> (StringComparer.Ordinal);
			void AddInheritedGenericInterfaces (InterfaceGen iface, Dictionary<string, string> mappings, bool inheritedThroughHiddenInterface)
			{
				foreach (var symbol in iface.Interfaces) {
					var parent = (symbol is GenericSymbol generic ? generic.Gen : symbol) as InterfaceGen;
					if (parent is null || parent.IsConstSugar (opt))
						continue;

					if (inheritedThroughHiddenInterface && parent.IsGeneric &&
							(parent is not IRequireGenericMarshal marshal || marshal.MayHaveManagedGenericArguments))
						continue;

					var inheritedMappings = symbol is GenericSymbol genericSymbol
						? GetMappings (genericSymbol, mappings)
						: new Dictionary<string, string> (mappings);
					if (symbol is GenericSymbol inheritedGeneric)
						AddMembers (inheritedGeneric, inheritedMappings);

					var key = parent.FullName + "|" + string.Join (";", inheritedMappings.OrderBy (mapping => mapping.Key).Select (mapping => mapping.Key + "=" + mapping.Value));
					if (visited.Add (key))
						AddInheritedGenericInterfaces (parent, inheritedMappings, parent.RawVisibility != "public");
				}
			}

			foreach (var gs in klass.Interfaces.Where (sym => sym is GenericSymbol).Cast<GenericSymbol> ().Where (sym => sym.IsConcrete))
				AddMembers (gs, GetMappings (gs));

			foreach (var symbol in klass.Interfaces) {
				var iface = (symbol is GenericSymbol generic ? generic.Gen : symbol) as InterfaceGen;
				if (iface is null || iface.IsConstSugar (opt))
					continue;
				var mappings = symbol is GenericSymbol genericSymbol
					? GetMappings (genericSymbol)
					: new Dictionary<string, string> ();
				AddInheritedGenericInterfaces (iface, mappings, inheritedThroughHiddenInterface: false);
			}
		}

		static Method FindConcreteMethod (ClassGen klass, Method method, Dictionary<string, string> mappings, CodeGenerationOptions opt)
		{
			for (var gen = (GenBase) klass; gen != null; gen = gen.GetBaseGen (opt)) {
				var implementation = gen.GetAllMethods ().FirstOrDefault (candidate =>
					candidate.Name == method.Name &&
					candidate.Parameters.Count == method.Parameters.Count &&
					candidate.Parameters.Select ((parameter, index) =>
						parameter.Type == method.Parameters [index].GetGenericType (mappings) ||
						parameter.Type == method.Parameters [index].Type).All (matches => matches));
				if (implementation != null)
					return implementation;
			}
			return null;
		}

		void AddAbstractMembers (ClassGen klass, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			if (!klass.IsAbstract)
				return;

			foreach (var gen in klass.GetAllDerivedInterfaces ())
				AddInterfaceAbstractMembers(klass, gen, opt, context);
		}

		// For each interface, generate either an abstract method or an explicit implementation method.
		void AddInterfaceAbstractMembers (ClassGen klass, InterfaceGen iface, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			methods: foreach (var method in iface.Methods.Where (m => !m.IsInterfaceDefaultMethod && !m.IsStatic)) {
				var sig = method.GetSignature ();

				if (context.ContextGeneratedMethods.Any (_ => _.Name == method.Name && _.JniSignature == method.JniSignature))
					continue;
				if (klass.SkippedInterfaceMethods.Contains (method.GetSkipInvokerSignature ()))
					continue;

				for (var cls = klass; cls != null; cls = cls.BaseGen)
					if (cls.ContainsMethod (method, false) || cls != klass && klass.ExplicitlyImplementedInterfaceMethods.Contains (sig)) {
						continue methods;
					}

				if (klass.ExplicitlyImplementedInterfaceMethods.Contains (sig))
					Methods.Add (new MethodExplicitInterfaceImplementation(iface, method, opt));
				else
					AddAbstractMethodDeclaration (klass, method, iface);

				context.ContextGeneratedMethods.Add (method);
			}

			foreach (var prop in iface.Properties.Where (p => !p.Getter.IsInterfaceDefaultMethod && !p.Getter.IsStatic)) {
				if (klass.ContainsProperty (prop.Name, false))
					continue;

				AddAbstractPropertyDeclaration (klass, prop, opt);
			}
		}

		void AddMethods (ClassGen klass, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			foreach (var m in klass.GetMethodsToDeclare (opt)) {
				var virt = m.IsVirtual;
				m.IsVirtual = !klass.IsFinal && virt;

				if (m.IsAbstract && m.OverriddenInterfaceMethod == null && (opt.SupportDefaultInterfaceMethods || !m.IsInterfaceDefaultMethod))
					AddAbstractMethodDeclaration (klass, m, null);
				else
					AddMethod (klass, m, opt);

				context.ContextGeneratedMethods.Add (m);
				m.IsVirtual = virt;
			}

			var methods = klass.Methods.Concat (klass.Properties.Where (p => p.Setter != null).Select (p => p.Setter));

			foreach (var type in methods.Where (m => m.IsListenerConnector && m.EventName != string.Empty).Select (m => m.ListenerType).Distinct ()) {
				AddInlineComment ($"#region \"Event implementation for {type.FullName}\"");
				SourceWriterExtensions.AddInterfaceListenerEventsAndProperties (this, type, klass, opt);
				AddInlineComment ("#endregion");
			}

		}

		void AddAbstractMethodDeclaration (GenBase klass, Method method, InterfaceGen iface)
		{
			Methods.Add (new BoundMethodAbstractDeclaration (iface, method, opt, klass));

			if (klass.MethodEmitsStringOverload (method, isAbstractDecl: true))
				Methods.Add (new BoundMethodStringOverload (method, opt, klass, directJniCall: iface == null));

			if (method.Asyncify)
				Methods.Add (new MethodAsyncWrapper (method, opt, klass));

			if (KotlinSuspendMethodWrapper.ShouldGenerate (method, klass, opt))
				Methods.Add (new KotlinSuspendMethodWrapper (method, opt));

			if (AsyncEnumerableMethodWrapper.ShouldGenerate (method, klass, opt) && !(iface != null && method.RetVal.IsGeneric))
				Methods.Add (new AsyncEnumerableMethodWrapper (method, opt, ownerType: klass));

			if (JavaFutureMethodWrapper.ShouldGenerate (method, klass, opt) && !(iface != null && method.RetVal.IsGeneric))
				Methods.Add (new JavaFutureMethodWrapper (method, opt, ownerType: klass));

			if (!(iface != null && method.RetVal.IsGeneric))
				foreach (var overload in KotlinFunctionOverload.CreateOverloads (method, klass, opt))
					Methods.Add (overload);
		}

		void AddMethod (GenBase klass, Method method, CodeGenerationOptions opt)
		{
			if (!method.IsValid)
				return;

			Methods.Add (new BoundMethod(klass, method, opt, true));

			if (klass.MethodEmitsStringOverload (method))
				Methods.Add (new BoundMethodStringOverload (method, opt, klass, directJniCall: true));

			if (method.Asyncify)
				Methods.Add (new MethodAsyncWrapper (method, opt, klass));

			if (KotlinSuspendMethodWrapper.ShouldGenerate (method, klass, opt))
				Methods.Add (new KotlinSuspendMethodWrapper (method, opt));

			if (AsyncEnumerableMethodWrapper.ShouldGenerate (method, klass, opt))
				Methods.Add (new AsyncEnumerableMethodWrapper (method, opt, ownerType: klass));

			if (JavaFutureMethodWrapper.ShouldGenerate (method, klass, opt))
				Methods.Add (new JavaFutureMethodWrapper (method, opt, ownerType: klass));

			foreach (var overload in KotlinFunctionOverload.CreateOverloads (method, klass, opt))
				Methods.Add (overload);
		}

		void AddProperties (ClassGen klass, CodeGenerationOptions opt)
		{
			foreach (var prop in klass.Properties) {
				var get_virt = prop.Getter.IsVirtual;
				var set_virt = prop.Setter == null ? false : prop.Setter.IsVirtual;

				prop.Getter.IsVirtual = !klass.IsFinal && get_virt;

				if (prop.Setter != null)
					prop.Setter.IsVirtual = !klass.IsFinal && set_virt;

				if (prop.Getter.IsAbstract)
					AddAbstractPropertyDeclaration (klass, prop, opt);
				else
					AddProperty (klass, prop, opt);

				prop.Getter.IsVirtual = get_virt;

				if (prop.Setter != null)
					prop.Setter.IsVirtual = set_virt;
			}
		}

		void AddCovariantInterfaceProperties (ClassGen klass, CodeGenerationOptions opt)
		{
			var added = new HashSet<string> (StringComparer.Ordinal);
			foreach (var iface in GetExposedInterfaces (klass, opt)) {
				foreach (var property in iface.Properties.Where (p => !p.Getter.IsStatic && !p.Getter.IsInterfaceDefaultMethod && !p.IsGeneric)) {
					Property implementation = null;
					Method implementationGetter = null;
					for (var gen = (GenBase) klass; gen != null; gen = gen.GetBaseGen (opt)) {
						if (gen is not ClassGen classGen)
							continue;

						implementation = classGen.Properties.FirstOrDefault (candidate =>
							!candidate.Getter.IsStatic &&
							string.IsNullOrEmpty (candidate.Getter.ExplicitInterface) &&
							candidate.Getter.Name == property.Getter.Name &&
							ParameterList.Equals (candidate.Getter.Parameters, property.Getter.Parameters));
						implementationGetter = implementation?.Getter ?? classGen.Methods.FirstOrDefault (candidate =>
							!candidate.IsStatic &&
							!candidate.IsGeneric &&
							string.IsNullOrEmpty (candidate.ExplicitInterface) &&
							candidate.Name == property.Getter.Name &&
							ParameterList.Equals (candidate.Parameters, property.Getter.Parameters));
						if (implementationGetter != null)
							break;
					}

					if (implementationGetter is null)
						continue;
					var hasCovariantReturn = implementationGetter.RetVal.FullName != property.Getter.RetVal.FullName &&
						IsJavaCovariantReturn (implementationGetter, property.Getter, opt);
					var hasMissingSetter = property.Setter != null && implementation?.Setter == null;
					var hasEnclosingNameCollisionMethod = implementation is null &&
						implementationGetter.DeclaringType.Name == property.Name &&
						implementationGetter.RetVal.FullName == property.Getter.RetVal.FullName;
					if (!hasCovariantReturn && !hasMissingSetter && !hasEnclosingNameCollisionMethod)
						continue;

					var explicitInterface = opt.GetOutputName (iface.FullName);
					if (!added.Add ($"{explicitInterface}.{property.AdjustedName}"))
						continue;

					Properties.Add (new BoundProperty (klass, property, opt, withCallbacks: false, explicitInterfaceImplementation: explicitInterface, registerVirtualConnector: false));
				}
			}
		}

		static IEnumerable<InterfaceGen> GetExposedInterfaces (ClassGen klass, CodeGenerationOptions opt)
		{
			var added = new HashSet<string> (StringComparer.Ordinal);
			foreach (var symbol in klass.Interfaces) {
				var iface = symbol is GenericSymbol generic ? generic.Gen as InterfaceGen : symbol as InterfaceGen;
				if (iface is null || iface.RawVisibility != "public" || iface.IsConstSugar (opt))
					continue;

				foreach (var candidate in new [] { iface }.Concat (GetManagedBaseInterfaces (iface, opt))) {
					if (candidate.RawVisibility == "public" && !candidate.IsConstSugar (opt) &&
							(!candidate.IsGeneric || candidate is IRequireGenericMarshal marshal && !marshal.MayHaveManagedGenericArguments) &&
							added.Add (candidate.FullName))
						yield return candidate;
				}
			}
		}

		static IEnumerable<InterfaceGen> GetManagedBaseInterfaces (InterfaceGen iface, CodeGenerationOptions opt)
			=> iface.GetPublicAncestorInterfaces (opt);

		void AddCovariantInterfaceMethods (ClassGen klass, CodeGenerationOptions opt)
		{
			if (klass.IsAbstract)
				return;

			foreach (var iface in GetExposedInterfaces (klass, opt)) {
				foreach (var method in iface.Methods.Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod && !m.IsGeneric && !m.RetVal.IsGeneric)) {
					var implementation = FindCovariantMethodImplementation (klass, method, opt);
					if (implementation == null || implementation.RetVal.FullName == method.RetVal.FullName ||
							!IsJavaCovariantReturn (implementation, method, opt))
						continue;

					Methods.Add (new MethodExplicitInterfaceImplementation (iface, method, opt, invokeJavaMethod: true));
				}
			}
		}

		static Method FindCovariantMethodImplementation (ClassGen klass, Method method, CodeGenerationOptions opt)
		{
			for (var gen = (GenBase) klass; gen != null; gen = gen.GetBaseGen (opt)) {
				if (gen is not ClassGen classGen)
					continue;

				var implementation = classGen.GetAllMethods ().FirstOrDefault (candidate =>
					!candidate.IsStatic &&
					!candidate.IsGeneric &&
					!candidate.RetVal.IsGeneric &&
					string.IsNullOrEmpty (candidate.ExplicitInterface) &&
					candidate.Name == method.Name &&
					ParameterList.Equals (candidate.Parameters, method.Parameters));
				if (implementation != null)
					return implementation;
			}

			return null;
		}

		static bool IsJavaCovariantReturn (Method method, Method baseMethod, CodeGenerationOptions opt)
		{
			return method.RetVal.JavaName != baseMethod.RetVal.JavaName &&
				IsJavaAssignable (method.RetVal.Symbol, baseMethod.RetVal.Symbol, opt);
		}

		static bool IsJavaAssignable (ISymbol source, ISymbol target, CodeGenerationOptions opt)
		{
			if (source.JavaName == target.JavaName)
				return true;

			if (source is ArraySymbol sourceArray) {
				if (target is ArraySymbol targetArray) {
					var sourceElement = sourceArray.ElementSymbol;
					var targetElement = targetArray.ElementSymbol;
					var sourceElementIsReference = sourceElement.JniName.StartsWith ("L", StringComparison.Ordinal) || sourceElement.JniName.StartsWith ("[", StringComparison.Ordinal);
					var targetElementIsReference = targetElement.JniName.StartsWith ("L", StringComparison.Ordinal) || targetElement.JniName.StartsWith ("[", StringComparison.Ordinal);
					return sourceElementIsReference && targetElementIsReference
						? IsJavaAssignable (sourceElement, targetElement, opt)
						: sourceElement.JniName == targetElement.JniName;
				}

				return target.JavaName is "java.lang.Object" or "java.lang.Cloneable" or "java.io.Serializable";
			}

			if (target is ArraySymbol)
				return false;

			if (target.JavaName == "java.lang.Object")
				return source.JniName.StartsWith ("L", StringComparison.Ordinal);

			// These symbols intentionally replace the corresponding API types.
			if (source.JavaName == "java.lang.String" && target.JavaName == "java.lang.CharSequence")
				return true;

			static GenBase GetTypeDefinition (ISymbol symbol) =>
				symbol as GenBase ?? (symbol as GenericSymbol)?.Gen;

			var sourceType = GetTypeDefinition (source);
			var targetType = GetTypeDefinition (target);
			if (sourceType is null || targetType is null)
				return false;

			for (GenBase type = sourceType; type != null; type = type.GetBaseGen (opt)) {
				if (type.JavaName == target.JavaName || type.GetAllDerivedInterfaces ().Any (i => i.JavaName == target.JavaName))
					return true;
			}

			return false;
		}

		void AddProperty (ClassGen klass, Property property, CodeGenerationOptions opt)
		{
			var bound_property = new BoundProperty (klass, property, opt, true, false);
			Properties.Add (bound_property);

			if (property.Type.StartsWith ("Java.Lang.ICharSequence", StringComparison.Ordinal) && !bound_property.IsOverride)
				Properties.Add (new BoundPropertyStringVariant (property, opt, bound_property, klass));

			AddPropertyWrappers (klass, property, bound_property);
		}

		void AddPropertyWrappers (ClassGen klass, Property property, PropertyWriter boundProperty)
		{
			if (!boundProperty.IsOverride && AsyncEnumerableMethodWrapper.ShouldGenerate (property.Getter, klass, opt, property))
				Methods.Add (new AsyncEnumerableMethodWrapper (property.Getter, opt, property: property, ownerType: klass));

			if (!boundProperty.IsOverride && JavaFutureMethodWrapper.ShouldGenerate (property.Getter, klass, opt, property))
				Methods.Add (new JavaFutureMethodWrapper (property.Getter, opt, property: property, ownerType: klass));
		}

		void AddAbstractPropertyDeclaration (ClassGen klass, Property property, CodeGenerationOptions opt)
		{
			var isForcedNew = string.Equals ((property.Getter ?? property.Setter).ManagedOverride, "new", StringComparison.OrdinalIgnoreCase);
			var baseProp = isForcedNew ? null : klass.BaseSymbol?.GetPropertyByName (property.Name, true);

			if (baseProp != null) {
				if (baseProp.Type != property.Getter.Return) {
					// This may not be required if we can change generic parameter support to return constrained type (not just J.L.Object).
					AddInlineComment ($"// skipped generating property {property.Name} because its Java method declaration is variant that we cannot represent in C#");
					return;
				}
			}

			var bound_property = new BoundAbstractProperty (klass, property, opt);
			Properties.Add (bound_property);

			if (property.Type.StartsWith ("Java.Lang.ICharSequence", StringComparison.Ordinal))
				Properties.Add (new BoundPropertyStringVariant (property, opt, bound_property, klass));

			AddPropertyWrappers (klass, property, bound_property);
		}

		void AddNestedTypes (ClassGen klass, CodeGenerationOptions opt, CodeGeneratorContext context, GenerationInfo genInfo)
		{
			foreach (var nest in klass.NestedTypes) {
				var nestedWriter = SourceWriterExtensions.BuildManagedTypeModel (nest, opt, context, genInfo);
				if (klass.RequiresNewForMemberName (nestedWriter.Name, opt))
					nestedWriter.IsShadow = true;

				if (nestedWriter is BoundClass nestedClass) {
					foreach (var sibling in nestedClass.SiblingTypes) {
						if (klass.RequiresNewForMemberName (sibling.Name, opt))
							sibling.IsShadow = true;
					}
				} else if (nestedWriter is BoundInterface nestedIface) {
					foreach (var sibling in nestedIface.PreSiblingTypes) {
						if (klass.RequiresNewForMemberName (sibling.Name, opt))
							sibling.IsShadow = true;
					}
					foreach (var sibling in nestedIface.PostSiblingTypes) {
						if (sibling is TypeWriter tw && klass.RequiresNewForMemberName (tw.Name, opt))
							tw.IsShadow = true;
						else if (sibling is DelegateWriter dw && klass.RequiresNewForMemberName (dw.Name, opt))
							dw.IsShadow = true;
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
			base.Write (writer);

			WriteSiblingClasses (writer);
		}

		public void WriteSiblingClasses (CodeWriter writer)
		{
			foreach (var sibling in sibling_types) {
				writer.WriteLine ();
				sibling.Write (writer);
			}
		}
	}
}
