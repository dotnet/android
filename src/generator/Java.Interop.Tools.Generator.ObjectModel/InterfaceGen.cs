using System.Globalization;
using System;
using System.Collections.Generic;
using System.Linq;
using Java.Interop.Tools.Generator;
using Xamarin.Android.Binder;

namespace MonoDroid.Generation
{
	public class InterfaceGen : GenBase, IRequireGenericMarshal
	{
		public InterfaceGen (GenBaseSupport support) : base (support)
		{
			DefaultValue = "IntPtr.Zero";
			NativeType = "IntPtr";
		}

		public override void AddNestedType (GenBase gen)
		{
			base.AddNestedType (gen);

			var nest_name = gen.JavaName.Substring (JavaName.Length + 1);

			if (nest_name.IndexOf ('.') < 0) {
				// We don't need to mangle the name if we support nested interface types
				// ex: my.namespace.IParent.IChild
				if (!gen.Unnest) {
					gen.FullName = FullName + "." + gen.Name;
					return;
				}

				if (gen is InterfaceGen) {
					// ex: my.namespace.IParentChild
					gen.FullName = FullName + gen.Name.Substring (1);
					gen.Name = Name + gen.Name.Substring (1);
				} else {
					gen.FullName = FullName.Substring (0, FullName.Length - Name.Length) + Name.Substring (1) + gen.Name;
					gen.Name = Name.Substring (1) + gen.Name;
				}
			}
		}

		public string ArgsType { get; set; }

		public List<string> JavaGenericInterfaces { get; } = new List<string> ();

		public bool HasJavaTypeParameters { get; set; }

		public bool IsSealed { get; set; }

		public bool IsFunctionalInterface { get; set; }

		public override string FromNative (CodeGenerationOptions opt, string varname, bool owned)
		{
			return string.Format (CultureInfo.InvariantCulture, "global::Java.Lang.Object.GetObject<{0}> ({1}, {2})", opt.GetOutputName (FullName), varname, owned ? "JniHandleOwnership.TransferLocalRef" : "JniHandleOwnership.DoNotTransfer");
			/*
			if (String.IsNullOrEmpty (Marshaler))
				return String.Format ("global::Java.Lang.Object.GetObject<{0}> ({1}, {2})", opt.GetOutputName (FullName), varname, owned ? "JniHandleOwnership.TransferLocalRef" : "JniHandleOwnership.DoNotTransfer");
			else
				return String.Format ("new {1} ({0})", varname, Marshaler);
			*/
		}

		public override void FixupAccessModifiers (CodeGenerationOptions opt)
		{
			if (!IsAnnotation) {
				var visited = new HashSet<string> (StringComparer.Ordinal);

				void AddMethods (InterfaceGen iface)
				{
					if (iface.RawVisibility == "public" || !visited.Add (iface.FullName))
						return;

					foreach (var method in iface.Methods)
						if (!Methods.Any (m => m.Matches (method)))
							Methods.Add (method.Clone (this));

					foreach (var parentName in iface.ImplementedInterfaces) {
						var parent = opt.SymbolTable.Lookup (parentName);
						if (parent is InterfaceGen parentInterface)
							AddMethods (parentInterface);
					}
				}

				foreach (var implementedInterface in ImplementedInterfaces) {
					if (string.IsNullOrEmpty (implementedInterface)) {
						System.Diagnostics.Debug.Assert (false, "BUGBUG - We should never have an empty or null string added on the implemented interface list.");
						continue;
					}

					if (opt.SymbolTable.Lookup (implementedInterface) is InterfaceGen interfaceGen)
						AddMethods (interfaceGen);
				}
			}

			base.FixupAccessModifiers (opt);
		}

		public override void Generate (CodeGenerationOptions opt, GenerationInfo gen_info)
		{
			using (var sw = gen_info.OpenStream (opt.GetFileName (FullName))) {
				sw.WriteLine ("using System;");
				sw.WriteLine ("using System.Collections.Generic;");
				sw.WriteLine ("using Android.Runtime;");
				sw.WriteLine ("using Java.Interop;");
				sw.WriteLine ();
				var hasNamespace = !string.IsNullOrWhiteSpace (Namespace);
				if (hasNamespace) {
					sw.WriteLine ("namespace {0} {{", Namespace);
					sw.WriteLine ();
				}

				var generator = new JavaInteropCodeGenerator (sw, opt);
				generator.WriteType (this, hasNamespace ? "\t" : string.Empty, gen_info);

				if (hasNamespace) {
					sw.WriteLine ("}");
				}
			}

			GenerateAnnotationAttribute (opt, gen_info);
		}

		internal string GetArgsName (Method m)
		{

			string nameBase;
			int start;
			int trim = 0;

			if (Methods.Count > 1) {
				if (!string.IsNullOrEmpty (m.ArgsType))
					return m.ArgsType;
				if (m.IsSimpleEventHandler)
					return "EventArgs";
				nameBase = m.AdjustedName;
				start = nameBase.StartsWith ("On", StringComparison.Ordinal) ? 2 : 0;
			} else {
				if (!string.IsNullOrEmpty (ArgsType))
					return ArgsType;
				if (m.IsSimpleEventHandler)
					return "EventArgs";
				nameBase = Name;
				start = Name.StartsWith ("IOn", StringComparison.Ordinal) ? 3 : 1;
				trim = 8; // "Listener"
			}
			return nameBase.Substring (start, nameBase.Length - start - trim) + "EventArgs";
		}

		internal string GetEventDelegateName (Method m)
		{
			int start = Name.StartsWith ("IOn", StringComparison.Ordinal) ? 3 : 1;
			if (m.RetVal.IsVoid) {
				if (m.IsSimpleEventHandler)
					return "EventHandler";
				else {
					return "EventHandler<" + GetArgsName (m) + ">";
				}
			} else if (m.IsEventHandlerWithHandledProperty) {
				return "EventHandler<" + GetArgsName (m) + ">";
			} else {
				string methodSpec = Methods.Count > 1 ? m.AdjustedName : string.Empty;
				return Name.Substring (start, Name.Length - start - 8) + methodSpec + "Handler";
			}
		}

		// These are fields that we currently support generating on the interface with DIM
		public IEnumerable<Field> GetGeneratableFields (CodeGenerationOptions options)
		{
			var fields = new List<Field> ();

			// Constant fields
			if (options.SupportInterfaceConstants)
				fields.AddRange (Fields.Where (f => !f.NeedsProperty && !(f.DeprecatedComment?.Contains ("constant will be removed") == true)));

			// Invoked fields exposed as properties
			if (options.SupportDefaultInterfaceMethods)
				fields.AddRange (Fields.Where (f => f.NeedsProperty && !(f.DeprecatedComment?.Contains ("constant will be removed") == true)));

			return fields;
		}

		public bool HasDefaultMethods => GetAllMethods ().Any (m => m.IsInterfaceDefaultMethod);

		public bool HasFieldsAsProperties => Fields.Any (f => f.NeedsProperty);

		public bool HasStaticMethods => GetAllMethods ().Any (m => m.IsStatic);

		public bool IsConstSugar (CodeGenerationOptions options)
		{
			if (!options.RemoveConstSugar)
				return false;

			if (Methods.Count > 0 || Properties.Count > 0)
				return false;

			foreach (InterfaceGen impl in GetAllDerivedInterfaces ())
				if (!impl.IsConstSugar (options))
					return false;

			// Need to keep Java.IO.ISerializable as a "marker interface"; want to
			// hide android.provider.ContactsContract.DataColumnsWithJoins
			if (Fields.Count == 0 && Interfaces.Count == 0)
				return false;

			return true;
		}

		// If there is a property it cannot generate valid implementor, so reject this at least so far.
		public bool IsListener => Name.EndsWith ("Listener", StringComparison.Ordinal) && Properties.Count == 0 && Interfaces.Count == 0;

		public bool HasManagedName { get; set; }

		public bool MayHaveManagedGenericArguments { get; set; }

		internal bool NeedsSender =>
			Methods.Any (m => (m.RetVal.IsVoid && !m.Parameters.HasSender) || (m.IsEventHandlerWithHandledProperty && !m.Parameters.HasSender));

		// If true, we will no longer generate the "interface alternative" legacy classes
		// used to hold interface constants/static methods before we had C#8
		public bool NoAlternatives { get; set; }

		protected override bool OnValidate (CodeGenerationOptions opt, GenericParameterDefinitionList type_params, CodeGeneratorContext context)
		{
			if (validated)
				return IsValid;

			validated = true;

			// Due to demand to validate in prior to validate ClassGen's BaseType, it is *not* done at
			// GenBase.
			if (TypeParameters != null && !TypeParameters.Validate (opt, type_params, context))
				return false;

			if (!base.OnValidate (opt, type_params, context) || iface_validation_failed || MethodValidationFailed) {
				if (iface_validation_failed)
					Report.LogCodedWarning (0, Report.WarningInvalidDueToInterfaces, this, FullName);
				else if (MethodValidationFailed)
					Report.LogCodedWarning (0, Report.WarningInvalidDueToMethods, this, FullName);
				foreach (GenBase nest in NestedTypes)
					nest.Invalidate ();
				IsValid = false;
				return false;
			}

			return true;
		}

		bool invoker_method_names_fixed;

		// A method whose managed name would collide with the interface itself or with one of its
		// properties is prefixed with "Invoke".
		internal void FixupInvokerMethodNames ()
		{
			if (invoker_method_names_fixed)
				return;
			invoker_method_names_fixed = true;

			foreach (var m in Methods) {
				if (m.IsStatic || m.IsInterfaceDefaultMethod)
					continue;
				if (m.Name == Name || ContainsProperty (m.Name, true))
					m.Name = "Invoke" + m.Name;
			}
		}

		public override void ResetValidation ()
		{
			validated = false;
			invoker_method_names_fixed = false;
			base.ResetValidation ();
		}

		// Java interfaces can inherit public interfaces through non-public intermediates.
		internal IEnumerable<InterfaceGen> GetPublicAncestorInterfaces (CodeGenerationOptions opt)
		{
			var visited = new HashSet<(string Name, bool HiddenPath)> ();
			var yielded = new HashSet<string> (StringComparer.Ordinal);
			var queue = new Queue<(InterfaceGen Interface, bool HiddenPath)> ();
			queue.Enqueue ((this, false));
			while (queue.Count > 0) {
				var (cur, hiddenPath) = queue.Dequeue ();
				foreach (var isym in cur.Interfaces) {
					var igen = (isym is GenericSymbol gs ? gs.Gen : isym) as InterfaceGen;
					if (igen is null || (opt != null && igen.IsConstSugar (opt)) ||
							(hiddenPath && igen.IsGeneric && (igen is not IRequireGenericMarshal marshal || marshal.MayHaveManagedGenericArguments)) ||
							!visited.Add ((igen.FullName, hiddenPath)))
						continue;

					if (igen.RawVisibility == "public") {
						if (yielded.Add (igen.FullName))
							yield return igen;
						queue.Enqueue ((igen, false));
					} else {
						queue.Enqueue ((igen, true));
					}
				}
			}
		}

		private protected override bool HidesInheritedMember (string memberName, string [] paramTypes, CodeGenerationOptions opt)
		{
			if ((opt == null || !IsConstSugar (opt)) && JavaInterfaceMembers.Matches (memberName, paramTypes))
				return true;

			foreach (var baseIface in GetPublicAncestorInterfaces (opt)) {
				if (baseIface.HasEmittedMember (memberName, paramTypes, opt, includePrivate: false))
					return true;
			}

			return false;
		}

		private protected override void PopulateEmittedMembers (EmittedMemberTable accessible, EmittedMemberTable privateOnly, CodeGenerationOptions opt)
		{
			FixupInvokerMethodNames ();

			var fields = opt != null ? GetGeneratableFields (opt) : Fields;
			foreach (var f in fields) {
				if (!ContainsName (f.Name))
					accessible.AddNonMethod (f.Name);
			}

			bool supportDim = opt?.SupportDefaultInterfaceMethods ?? false;

			foreach (var p in Properties) {
				if (!string.IsNullOrEmpty (p.ExplicitInterface))
					continue;
				bool isDimOrStatic = p.Getter.IsStatic || p.Getter.IsInterfaceDefaultMethod;
				if (isDimOrStatic && !supportDim)
					continue;
				accessible.AddNonMethod (p.AdjustedName);
				if (isDimOrStatic && p.Type.StartsWith ("Java.Lang.ICharSequence", StringComparison.Ordinal))
					accessible.AddNonMethod (p.Name);
				if (p.Getter.IsStatic && generator.SourceWriters.AsyncEnumerableMethodWrapper.ShouldGenerate (p.Getter, this, opt, p))
					accessible.AddMethod (generator.SourceWriters.AsyncEnumerableMethodWrapper.GetName (p.Getter, p), generator.SourceWriters.AsyncEnumerableMethodWrapper.GetParameterTypes (p.Getter, opt));
				if (p.Getter.IsStatic && generator.SourceWriters.JavaFutureMethodWrapper.ShouldGenerate (p.Getter, this, opt, p))
					accessible.AddMethod (generator.SourceWriters.JavaFutureMethodWrapper.GetName (p.Getter, p), generator.SourceWriters.AsyncEnumerableMethodWrapper.GetParameterTypes (p.Getter, opt));
			}

			foreach (var nt in NestedTypes) {
				if (!nt.Unnest) {
					accessible.AddNonMethod (nt.Name);
					if (opt != null && nt is InterfaceGen nestedIface && generator.SourceWriters.KotlinSuspendInterfaceClass.ShouldGenerate (nestedIface, opt))
						accessible.AddNonMethod (nestedIface.Name + "Async");
				}
			}

			foreach (var m in Methods) {
				if (!m.IsValid || !string.IsNullOrEmpty (m.ExplicitInterface))
					continue;
				bool isDimOrStatic = m.IsStatic || m.IsInterfaceDefaultMethod;
				if (isDimOrStatic) {
					if (!supportDim || m.OverriddenInterfaceMethod != null)
						continue;
				}
				var paramTypes = GetParameterTypes (m.Parameters, opt, stringOverload: false);
				accessible.AddMethod (m.AdjustedName, paramTypes);
				if (isDimOrStatic) {
					if (MethodEmitsStringOverload (m))
						accessible.AddMethod (m.Name, GetParameterTypes (m.Parameters, opt, stringOverload: true));
					if (m.Asyncify)
						accessible.AddMethod (m.AdjustedName + "Async", paramTypes);
				}
				if (m.IsStatic && generator.SourceWriters.AsyncEnumerableMethodWrapper.ShouldGenerate (m, this, opt))
					accessible.AddMethod (generator.SourceWriters.AsyncEnumerableMethodWrapper.GetName (m, null), generator.SourceWriters.AsyncEnumerableMethodWrapper.GetParameterTypes (m, opt));
				if (m.IsStatic && generator.SourceWriters.JavaFutureMethodWrapper.ShouldGenerate (m, this, opt))
					accessible.AddMethod (generator.SourceWriters.JavaFutureMethodWrapper.GetName (m, null), generator.SourceWriters.AsyncEnumerableMethodWrapper.GetParameterTypes (m, opt));
			}
		}

		public override string ToNative (CodeGenerationOptions opt, string varname, Dictionary<string, string> mappings = null)
		{
			return string.Format (CultureInfo.InvariantCulture, "JNIEnv.ToLocalJniHandle ({0})", varname);
			/*
			if (String.IsNullOrEmpty (Marshaler))
				return String.Format ("JNIEnv.ToLocalJniHandle ({0})", varname);
			else
				return GetObjectHandleProperty (varname);
			*/
		}

		#region IRequireGenericMarshal implementation.
		// SymbolTable.Lookup() for IList/IDictioanry/etc. results in this InterfaceGen,
		// so we also have to override this property here.
		public string GetGenericJavaObjectTypeOverride ()
		{
			int idx = FullName.IndexOf ('<');
			return TypeNameUtilities.GetGenericJavaObjectTypeOverride (
				idx < 0 ? FullName : FullName.Substring (0, idx),
				idx < 0 ? null : FullName.Substring (idx + 1).TrimEnd ('>'));
		}

		public string ToInteroperableJavaObject (string var_name)
		{
			return GetGenericJavaObjectTypeOverride () != null ? TypeNameUtilities.GetNativeName (var_name) : var_name;
		}
		#endregion
	}
}
