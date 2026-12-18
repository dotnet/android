using System.Globalization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Java.Interop.Tools.Generator;
using MonoDroid.Generation.Utilities;
using Xamarin.Android.Binder;

namespace MonoDroid.Generation
{
	public abstract class GenBase : IGeneratable, ApiVersionsSupport.IApiAvailability, ISourceLineInfo
	{
		bool enum_updated;
		bool nullability_fixed;
		bool property_filled;
		bool property_filling;
		protected internal ISymbol base_symbol;
		protected bool iface_validation_failed;
		protected GenBaseSupport support;
		protected bool validated = false;

		readonly List<string> implemented_interfaces = new List<string> ();
		readonly Dictionary<string, Method> jni_sig_hash = new Dictionary<string, Method> ();
		readonly Dictionary<string, Property> prop_hash = new Dictionary<string, Property> ();

		protected GenBase (GenBaseSupport support)
		{
			this.support = support;
		}

		public List<Field> Fields { get; private set; } = new List<Field> ();
		public List<ISymbol> Interfaces { get; } = new List<ISymbol> ();
		public List<Method> Methods { get; private set; } = new List<Method> ();
		public List<GenBase> NestedTypes { get; private set; } = new List<GenBase> ();
		public List<Property> Properties { get; } = new List<Property> ();
		internal GenBase DeclaringType { get; private set; }
		internal bool HasNonPublicDeclaringType { get; set; }
		public string DefaultValue { get; set; }
		public bool HasVirtualMethods { get; set; }

		public int LineNumber { get; set; } = -1;
		public int LinePosition { get; set; } = -1;
		public string SourceFile { get; set; }

		public string ReturnCast => string.Empty;

		public JavadocInfo JavadocInfo { get; set; }

		// This means Ctors/Methods/Properties/Fields has not been populated yet.
		// If this type is retrieved from the SymbolTable, it will call PopulateAction
		// to fill in members before returning it to the user.
		internal bool IsShallow { get; set; }
		internal Action PopulateAction { get; set; }

		public void AddField (Field f)
		{
			Fields.Add (f);
		}

		public void AddImplementedInterface (string name)
		{
			implemented_interfaces.Add (name);
		}

		public void AddMethod (Method m)
		{
			Methods.Add (m);
		}

		public virtual void AddNestedType (GenBase gen)
		{
			foreach (var nest in NestedTypes) {
				if (gen.JavaName.StartsWith (nest.JavaName + ".", StringComparison.Ordinal)) {
					nest.AddNestedType (gen);
					return;
				}
			}

			var removes = new List<GenBase> ();

			foreach (var nest in NestedTypes) {
				if (nest.JavaName.StartsWith (gen.JavaName + ".", StringComparison.Ordinal)) {
					gen.AddNestedType (nest);
					removes.Add (nest);
				}
			}

			foreach (var rmv in removes)
				NestedTypes.Remove (rmv);

			gen.DeclaringType = this;
			NestedTypes.Add (gen);
		}

		void AdjustNestedTypeFullName (GenBase parent)
		{
			if (parent is ClassGen)
				foreach (var nested in parent.NestedTypes)
					nested.FullName = parent.FullName + "." + nested.Name;
		}

		void AddPropertyAccessors ()
		{
			// First pass extracts getters and creates property hash
			List<Method> unmatched = new List<Method> ();
			foreach (Method m in Methods) {
				if (m.IsPropertyAccessor) {
					string prop_name = m.PropertyName;
					if (m.CanSet || prop_name == string.Empty || Name == prop_name || m.Name == "GetHashCode" || HasNestedType (prop_name) || IsInfrastructural (prop_name) || ConflictsWithInterfaceMember (m))
						unmatched.Add (m);
					else if (BaseGen != null && !BaseGen.prop_hash.ContainsKey (prop_name) && BaseGen.Methods.Any (mm => mm.Name == m.Name && ReturnTypeMatches (m, mm) && ParameterList.Equals (mm.Parameters, m.Parameters)))
						// this is to filter out those method that was *not* a property
						// in the base type for some reason (e.g. name overlap).
						// For example, android.graphics.drawable.BitmapDrawable#getConstantState()
						// ContainsProperty() check is required here to not exclude such methods
						// that are known to be property. AbstractSelectionKey.IsValid is an example.
						unmatched.Add (m);
					else if (HidesSettableBaseProperty (m, prop_name))
						// A getter with a covariant return type can not override a settable base property,
						// and a get-only property would hide the base setter. Keep it as a method.
						unmatched.Add (m);
					else {
						if (prop_hash.TryGetValue (prop_name, out var existing)) {
							if (m.IsKotlinDeprecatedAlias && !existing.Getter.IsKotlinDeprecatedAlias)
								unmatched.Add (m);
							else if (!m.IsKotlinDeprecatedAlias && existing.Getter.IsKotlinDeprecatedAlias) {
								unmatched.Add (existing.Getter);
								existing.Getter = m;
							} else if (m.Name.StartsWith ("Get", StringComparison.Ordinal))
								unmatched.Add (m);
							else {
								unmatched.Add (existing.Getter);
								existing.Getter = m;
							}
						} else {
							var prop = new Property (prop_name) {
								Getter = m
							};
							prop_hash [prop_name] = prop;
						}
					}
				} else
					unmatched.Add (m);
			}
			Methods = unmatched;

			// Second pass adds setters
			unmatched = new List<Method> ();
			foreach (Method m in Methods) {
				if (!m.CanSet || m.IsKotlinDeprecatedAlias) {
					unmatched.Add (m);
					continue;
				}

				if (Ancestors ().All (a => !a.prop_hash.ContainsKey (m.PropertyName)) && Ancestors ().Any (a => a.Methods.Any (mm => mm.Name == m.Name && ReturnTypeMatches (m, mm) && ParameterList.Equals (mm.Parameters, m.Parameters))))
					unmatched.Add (m); // base setter exists, and it was not a property.
				else if (prop_hash.TryGetValue (m.PropertyName, out var prop) &&
					!(prop.Getter.IsKotlinDeprecatedAlias &&
						prop_hash.TryGetValue ("Is" + m.PropertyName, out var isStyleProperty) &&
						!isStyleProperty.Getter.IsKotlinDeprecatedAlias)) {
					Property baseProp = BaseGen?.Properties.FirstOrDefault (p => p.Name == m.PropertyName);
					if (!IsRecordComponent (prop) &&
							prop.Getter.RetVal.FullName == m.Parameters [0].Type &&
							prop.Getter.IsAbstract == m.IsAbstract && // SearchIterator abstract getIndex() and non-abstract setIndex()
							prop.Getter.Visibility == m.Visibility &&
							(baseProp == null || baseProp.Setter != null) &&
							prop.Getter.SourceApiLevel <= m.SourceApiLevel)
						prop.Setter = m;
					else
						unmatched.Add (m);
				} else if (prop_hash.TryGetValue ("Is" + m.PropertyName, out prop)) {
					if (!IsRecordComponent (prop) &&
							prop.Getter.RetVal.FullName == m.Parameters [0].Type &&
							prop.Getter.IsAbstract == m.IsAbstract &&
							prop.Getter.Visibility == m.Visibility &&
							CanMethodBeIsStyleSetter (m) &&
							prop.Getter.SourceApiLevel <= m.SourceApiLevel) {
						if (prop_hash.TryGetValue (m.PropertyName, out var existing) &&
							existing != prop && existing.Getter.IsKotlinDeprecatedAlias) {
							unmatched.Add (existing.Getter);
							prop_hash.Remove (m.PropertyName);
						}
						prop.Name = m.PropertyName;
						prop.Setter = m;
						prop_hash [m.PropertyName] = prop;
						prop_hash.Remove ("Is" + m.PropertyName);
					} else
						unmatched.Add (m);
				} else
					unmatched.Add (m);
				if (m.GenerateDispatchingSetter && prop_hash.TryGetValue (m.PropertyName, out var dispatchingProp))
					dispatchingProp.GenerateDispatchingSetter = true;
			}
			Methods = unmatched;
		}

		// A record accessor must stay a method when an interface has a member with the same name,
		// for example `x ()` of `record Point (int x) implements HasX`.
		bool ConflictsWithInterfaceMember (Method m) =>
			m.IsRecordAccessor && GetAllDerivedInterfaces ().Any (i =>
				i.Methods.Any (im => !im.IsStatic && (im.JavaName == m.JavaName || im.Name == m.PropertyName)) ||
				i.Properties.Any (ip => !ip.Getter.IsStatic && ip.Name == m.PropertyName && ip.Getter.JavaName != m.JavaName));

		// Record components are read-only, so a `setX ()` method stays a method. A component with a getter name,
		// for example `isEnabled`, pairs with `setEnabled ()` like other getters, for example to implement an interface property.
		static bool IsRecordComponent (Property prop) =>
			prop.Getter.IsRecordAccessor && !prop.Getter.HasGetterName;

		bool HidesSettableBaseProperty (Method getter, string propertyName)
		{
			foreach (var ancestor in Ancestors ()) {
				if (ancestor.prop_hash.TryGetValue (propertyName, out var baseProp))
					return baseProp.Setter != null && baseProp.Getter.RetVal.FullName != getter.RetVal.FullName;
			}
			return false;
		}

		IEnumerable<GenBase> Ancestors ()
		{
			for (var g = BaseGen; g != null; g = g.BaseGen)
				yield return g;
		}

		public string AnnotatedVisibility => support.AnnotatedVisibility;

		// not: not currently assembly qualified, but it uses needed
		// Type.GetType() conventions such as '/' for nested types.
		public string AssemblyQualifiedName => string.IsNullOrWhiteSpace (Namespace)
			? $"{FullName.Replace ('.', '/')}"
			: $"{Namespace}." + $"{FullName.Substring (Namespace.Length + 1).Replace ('.', '/')}";

		public AndroidSdkVersion ApiAvailableSince { get; set; }

		public AndroidSdkVersion ApiRemovedSince { get; set; }

		public virtual ClassGen BaseGen => null;

		public GenBase BaseSymbol =>
			(base_symbol is GenericSymbol ? (base_symbol as GenericSymbol).Gen : base_symbol) as GenBase;

		public string Call (CodeGenerationOptions opt, string var_name) => opt.GetSafeIdentifier (var_name);

		bool CanMethodBeIsStyleSetter (Method m)
		{
			// returns false if there is an interface which has such a property that
			// the method "will" result in the same name but lacks the corresponding setter.
			// In that case, the method should not be converted to the setter, because
			// it breaks the class due to missing interface implementation member (getter).
			// bug #5020 repro uncovered this issue.
			return GetAllDerivedInterfaces ().All (iface => !iface.Properties.Any (p => p.Name == "Is" + m.PropertyName && p.Setter == null));
		}

		public bool ContainsMethod (string name_and_jnisig) => jni_sig_hash.ContainsKey (name_and_jnisig);

		public bool ContainsMethod (Method method, bool check_ifaces) => ContainsMethod (method, check_ifaces, true);

		public bool ContainsMethod (Method method, bool check_ifaces, bool check_base_ifaces)
		{
			// background: bug #10123.
			// Visibility check was introduced - and required so far - to block "public overrides protected" methods
			// (which is allowed in Java but not in C#).
			// The problem is, it does not *always* result in error and generates callable code, and we depend on
			// that fact in several classes that implements some interface that requires "public Object clone()".
			//
			// This visibility inconsistency results in 1) error for abstract methods and 2) warning for virtual methods.
			// Hence, for abstract methods we dare to ignore visibility difference and treat it as override,
			// *then* C# compiler will report this inconsistency as error that users need to fix manually, but
			// with obvious message saying "it is because of visibility consistency",
			// not "abstract member not implemented" (it is *implemented* in different visibility and brings confusion).
			// For virtual methods, just check the visibility difference and treat as different method.
			// Regardless of whether it is actually an override or not, we just invoke Java method.
			if (jni_sig_hash.TryGetValue (method.JavaName + method.JniSignature, out var bm)) {
				if (bm.Visibility == method.Visibility || bm.IsAbstract)
					return true;
			}
			if (check_ifaces) {
				foreach (ISymbol isym in Interfaces) {
					if ((isym is GenericSymbol ? (isym as GenericSymbol).Gen : isym) is InterfaceGen igen && igen.ContainsMethod (method, true))
						return true;
				}
			}
			return BaseSymbol != null && BaseSymbol.ContainsMethod (method, check_base_ifaces, check_base_ifaces);
		}

		public bool ContainsName (string name)
		{
			if (HasNestedType (name) || ContainsProperty (name, true))
				return true;

			return Methods.Any (m => m.Name == name);
		}

#nullable enable
		internal IEnumerable<(string Name, Method ListenerMethod)> GetListenerMemberNames ()
		{
			var connectors = Methods.Concat (Properties.Select (p => p.Setter).OfType<Method> ());
			foreach (var connector in connectors) {
				if (!connector.IsListenerConnector || connector.EventName == "" || connector.ListenerType is not { IsValid: true } listener)
					continue;
				var eventName = connector.CalculateEventName (ContainsName);
				if (string.IsNullOrEmpty (eventName))
					continue;

				foreach (var method in listener.Methods) {
					if (method.EventName == "")
						continue;
					var nameSpec = listener.Methods.Count > 1 ? method.EventName ?? method.AdjustedName : "";
					var name = string.IsNullOrEmpty (nameSpec) ? eventName : nameSpec;
					if (name.StartsWith ("On", StringComparison.Ordinal))
						name = name.Substring (2);
					if (ContainsName (name))
						name += "Event";
					yield return (name, method);
				}
			}
		}
#nullable restore

		public bool ContainsProperty (string name, bool check_ifaces) => ContainsProperty (name, check_ifaces, true);

		public bool ContainsProperty (string name, bool check_ifaces, bool check_base_ifaces) =>
			GetPropertyByName (name, check_ifaces, check_base_ifaces) != null;

		public string DeprecatedComment => support.DeprecatedComment;

		public AndroidSdkVersion? DeprecatedSince => support.DeprecatedSince;

		IEnumerable<GenBase> Descendants (IList<GenBase> gens)
		{
			foreach (var directDescendants in gens.Where (x => x.BaseGen == this)) {
				yield return directDescendants;
				foreach (var indirectDescendants in directDescendants.Descendants (gens)) {
					yield return indirectDescendants;
				}
			}
		}

		public string ElementType { get; set; }

		public void FillProperties ()
		{
			if (property_filled)
				return;
			if (property_filling)
				throw new Exception (); // check bad recursion
			property_filling = true;
			property_filled = true;

			if (BaseGen != null)
				BaseGen.FillProperties ();
			foreach (var iface in GetAllDerivedInterfaces ())
				iface.FillProperties ();

			AddPropertyAccessors ();

			var names = prop_hash.Keys;
			foreach (string name in names)
				Properties.Add (prop_hash [name]);
			Properties.Sort ((p1, p2) => string.CompareOrdinal (p1.Name, p2.Name));
			property_filling = false;

			foreach (var nt in NestedTypes)
				nt.FillProperties ();
		}

		public virtual void FixupAccessModifiers (CodeGenerationOptions opt)
		{
			foreach (var nt in NestedTypes)
				nt.FixupAccessModifiers (opt);
		}

		public virtual void FixupExplicitImplementation ()
		{
		}

		bool method_overrides_fixed;

		public void FixupMethodOverrides (CodeGenerationOptions opt)
		{
			if (method_overrides_fixed)
				return;
			method_overrides_fixed = true;
			GetBaseGen (opt)?.FixupMethodOverrides (opt);

			FixupAbstractPropertyReturnTypes (opt);
			PreserveShippedReturnTypes (opt);

			// Process regular methods (non-static, non-interface default methods)
			foreach (var m in Methods.Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod)) {
				bool MatchesSignature (Method mm) =>
					mm.Name == m.Name &&
					mm.Visibility == m.Visibility &&
					ParameterList.Equals (mm.Parameters, m.Parameters);

				// If the return type is different, it is an "override" only when C# allows a covariant return.
				// Otherwise it is "new".
				bool Matches (Method mm) =>
					MatchesSignature (mm) &&
					mm.RetVal.FullName == m.RetVal.FullName;

				for (var bt = GetBaseGen (opt); bt != null; bt = bt.GetBaseGen (opt)) {
					// Prefer a real method when a deprecated Kotlin alias has the same signature.
					var matchingMethods = bt.Methods.Where (mm => !mm.IsKotlinDeprecatedAlias && MatchesSignature (mm));
					if (!matchingMethods.Any ())
						matchingMethods = bt.Methods.Where (MatchesSignature);

					var bm = matchingMethods.FirstOrDefault (Matches);
					if (bm == null) {
						var hidden = matchingMethods.FirstOrDefault (mm => !m.IsAbstract || mm.IsAbstract);
						if (hidden != null && IsCovariantReturn (m, hidden, opt))
							bm = hidden;
						else if (hidden != null && hidden.IsAbstract && CanReturnBaseType (m, hidden)) {
							// C# can not hide an abstract method with `new`. Override it, and use the return type of the base method.
							m.RetVal.SetManagedType (hidden.RetVal.FullName);
							bm = hidden;
						}
					}
					if (bm == null && bt is ClassGen { IsAbstract: true } abstractBase &&
							!bt.ContainsMethod (m, false, false)) {
						// These abstract slots are emitted from interfaces later, during class generation.
						// Skip methods that BoundClass emits as explicit implementations instead.
						bm = bt.GetAllDerivedInterfaces ().SelectMany (iface => iface.Methods).FirstOrDefault (mm =>
							!mm.IsInterfaceDefaultMethod && !mm.IsStatic && !mm.IsGeneric && !mm.RetVal.IsGeneric &&
							string.IsNullOrEmpty (mm.ExplicitInterface) &&
							!abstractBase.SkippedInterfaceMethods.Contains (mm.GetSkipInvokerSignature ()) &&
							!abstractBase.IsCovariantMethod (mm) &&
							Matches (mm));
					}
					if (bm == null) {
						continue;
					}

					m.IsOverride = true;
					m.IsAbstractOverride = m.IsAbstract && bm.IsAbstract;
					if (opt.FixObsoleteOverrides) {
						// If method overrides a deprecated method, it also needs to be marked as deprecated
						if (bm.Deprecated.HasValue () && !m.Deprecated.HasValue ())
							m.Deprecated = bm.Deprecated;

						// Fix issue when base method was deprecated before the overriding method, set both both to base method value
						if (bm.DeprecatedSince.GetValueOrDefault (default) < m.DeprecatedSince.GetValueOrDefault (default))
							m.DeprecatedSince = bm.DeprecatedSince;
					}

					// If a "removed" method overrides a "not removed" method, the method was
					// likely moved to a base class, so don't mark it as removed.
					if (m.ApiRemovedSince > 0 && bm.ApiRemovedSince == 0) {
						m.ApiRemovedSince = default;
					}
					break;
				}
			}

			// A property accessor can correspond to a standalone method in a base class
			// when the accessor types differ. Compare the underlying Java methods.
			foreach (var prop in Properties) {
				foreach (var m in new [] { prop.Getter, prop.Setter }) {
					if (m == null || m.ApiRemovedSince == 0) {
						continue;
					}

					for (var bt = GetBaseGen (opt); bt != null; bt = bt.GetBaseGen (opt)) {
						var bm = bt.GetAllMethods ().FirstOrDefault (mm =>
							mm.ApiRemovedSince == 0 &&
							mm.JavaName == m.JavaName &&
							mm.Visibility == m.Visibility &&
							((m == prop.Getter &&
								mm.RetVal.FullName == m.RetVal.FullName &&
								ParameterList.Equals (mm.Parameters, m.Parameters)) ||
							(m == prop.Setter &&
								(ParameterList.Equals (mm.Parameters, m.Parameters) ||
									(mm.Parameters.Count == 1 && mm.Parameters [0].Symbol is GenericTypeParameter)))));
						if (bm != null) {
							m.ApiRemovedSince = default;
							break;
						}
					}
				}
			}

			// Process interface inheritance for both regular and default interface methods
			if (this is InterfaceGen currentInterface) {
				// For interfaces, check all base interfaces (interfaces that this interface implements/extends)
				var baseInterfaces = currentInterface.GetAllDerivedInterfaces ();

				foreach (var m in Methods.Where (m => !m.IsStatic)) {
					foreach (var baseIface in baseInterfaces) {
						var bm = baseIface.Methods.FirstOrDefault (mm =>
							mm.Name == m.Name &&
							mm.Visibility == m.Visibility &&
							mm.RetVal.FullName == m.RetVal.FullName &&
							ParameterList.Equals (mm.Parameters, m.Parameters));
						if (bm == null) {
							continue;
						}
						// If a "removed" interface method overrides a "not removed" method, the method was
						// likely moved to a base interface, so don't mark it as removed.
						if (m.ApiRemovedSince > 0 && bm.ApiRemovedSince == 0) {
							m.ApiRemovedSince = default;
						}
						break;
					}
				}

				// Process interface property getter/setter methods for ApiRemovedSince fixup
				foreach (var prop in Properties) {
					foreach (var baseIface in baseInterfaces) {
						var baseProp = baseIface.Properties.FirstOrDefault (p => p.Name == prop.Name && p.Type == prop.Type);
						if (baseProp == null)
							continue;

						bool shouldBreak = false;
						if (prop.Getter != null && prop.Getter.ApiRemovedSince > 0 && baseProp.Getter != null && baseProp.Getter.ApiRemovedSince == 0) {
							if (baseProp.Getter.Visibility == prop.Getter.Visibility &&
								ParameterList.Equals (baseProp.Getter.Parameters, prop.Getter.Parameters) &&
								baseProp.Getter.RetVal.FullName == prop.Getter.RetVal.FullName) {
								prop.Getter.ApiRemovedSince = default;
								shouldBreak = true;
							}
						}
						if (prop.Setter != null && prop.Setter.ApiRemovedSince > 0 && baseProp.Setter != null && baseProp.Setter.ApiRemovedSince == 0) {
							if (baseProp.Setter.Visibility == prop.Setter.Visibility &&
								ParameterList.Equals (baseProp.Setter.Parameters, prop.Setter.Parameters)) {
								prop.Setter.ApiRemovedSince = default;
								shouldBreak = true;
							}
						}
						if (shouldBreak) {
							break;
						}
					}
				}

				// Process interface field inheritance for ApiRemovedSince fixup
				foreach (var field in Fields) {
					foreach (var baseIface in baseInterfaces) {
						var baseField = baseIface.Fields.FirstOrDefault (f => f.Name == field.Name && f.TypeName == field.TypeName && f.Visibility == field.Visibility);
						if (baseField == null) {
							continue;
						}
						// If a "removed" interface field overrides a "not removed" field, the field was
						// likely moved to a base interface, so don't mark it as removed.
						if (field.ApiRemovedSince > 0 && baseField.ApiRemovedSince == 0) {
							field.ApiRemovedSince = default;
						}
						break;
					}
				}
			}

			// Include accessors that FillProperties moved out of Methods.
			var checkDimOverrideTargets = GetAllMethods ().Where (m => !m.IsStatic && (opt.SupportDefaultInterfaceMethods || m.IsInterfaceDefaultMethod));

			// We need to check all the implemented interfaces of all the base types.
			var allIfaces = new List<InterfaceGen> ();
			var allIfaceNames = new HashSet<string> (StringComparer.Ordinal);

			for (var gen = this; gen != null; gen = gen.BaseGen)
				gen.GetAllDerivedInterfaces (allIfaces, allIfaceNames);

			foreach (var iface in allIfaces)
				if (iface.IsGeneratable)
					iface.FixupMethodOverrides (opt);

			foreach (var m in checkDimOverrideTargets) {
				var property = m.DeclaringType.Properties.FirstOrDefault (p => p.Getter == m || p.Setter == m);
				var jniSignature = string.IsNullOrEmpty (m.ApiJniSignature) ? m.JniSignature : m.ApiJniSignature;
				foreach (var bm in allIfaces.SelectMany (iface => iface.GetAllMethods ())) {
					if (bm.IsStatic)
						continue;

					// Availability follows Java overrides, even when there is no managed override link.
					var baseJniSignature = string.IsNullOrEmpty (bm.ApiJniSignature) ? bm.JniSignature : bm.ApiJniSignature;
					if (m.IsInterfaceDefaultMethod && bm.JavaName == m.JavaName && baseJniSignature == jniSignature && m.ApiAvailableSince < bm.ApiAvailableSince)
						m.ApiAvailableSince = bm.ApiAvailableSince;

					if (!IsGeneratable || bm.Name != m.Name || !ParameterList.Equals (bm.Parameters, m.Parameters) || m.OverriddenInterfaceMethod != null || (!m.IsInterfaceDefaultMethod && bm.IsAbstract))
						continue;

					var baseProperty = bm.DeclaringType.Properties.FirstOrDefault (p => p.Getter == bm || p.Setter == bm);
					bool sameManagedShape = (property == null && baseProperty == null) ||
						(property != null && baseProperty != null && property.Name == baseProperty.Name &&
							(property.Getter == m) == (baseProperty.Getter == bm));
					if (!sameManagedShape)
						continue;

					m.OverriddenInterfaceMethod = bm;
					if (!m.IsInterfaceDefaultMethod)
						break;
				}
			}

			foreach (var m in Methods) {
				var collidesWithProperty = ContainsProperty (m.Name, true) &&
					!(this is ClassGen { IsKotlinInlineClass: true } && m.IsKotlinDeprecatedAlias);
				if (IsGeneratable && (m.Name == Name || collidesWithProperty || HasNestedType (m.Name)))
					m.Name = "Invoke" + m.Name;
				if ((m.Name == "ToString" && m.Parameters.Count == 0) || (BaseGen != null && BaseGen.ContainsMethod (m, false, false)))
					m.IsOverride = true;
			}

			foreach (var nt in NestedTypes)
				nt.FixupMethodOverrides (opt);
		}

		void PreserveShippedReturnTypes (CodeGenerationOptions opt)
		{
			var api = opt.CompatibilityApi;
			if (api == null || this is not ClassGen || !api.ContainsType (this))
				return;

			foreach (var method in Methods.Where (m => !m.IsStatic && !api.ContainsMethod (this, m))) {
				for (var baseType = GetBaseGen (opt); baseType != null; baseType = baseType.GetBaseGen (opt)) {
					var baseMethod = baseType.Methods.FirstOrDefault (m =>
						m.AdjustedName == method.AdjustedName && m.Visibility == method.Visibility &&
						ParameterList.Equals (m.Parameters, method.Parameters) && api.ContainsVirtualMethod (baseType, m));
					if (baseMethod == null)
						continue;
					if (method.RetVal.FullName != baseMethod.RetVal.FullName) {
						if (IsCovariantReturn (method, baseMethod, opt) || CanReturnBaseType (method, baseMethod)) {
							method.RetVal.SetManagedType (baseMethod.RetVal.FullName);
							if (string.IsNullOrEmpty (method.JniSignatureOverride))
								method.JniSignatureOverride = baseMethod.JniSignature;
						} else {
							var name = method.Name + "Typed";
							var adjustedName = method.IsReturnCharSequence ? name + "Formatted" : name;
							if (HasCompatibilityNameCollision (name, adjustedName, method, null, opt))
								throw new InvalidOperationException ($"Cannot preserve {FullName}.{method.AdjustedName}: {name} already exists.");
							method.Name = name;
						}
					}
					break;
				}
			}

			foreach (var property in Properties.Where (p => p.Getter != null && p.Setter == null &&
					!p.Getter.IsStatic && !api.ContainsProperty (this, p))) {
				for (var baseType = GetBaseGen (opt); baseType != null; baseType = baseType.GetBaseGen (opt)) {
					var baseProperty = baseType.Properties.FirstOrDefault (p =>
						p.Getter != null && p.AdjustedName == property.AdjustedName &&
						p.Getter.Visibility == property.Getter.Visibility && api.ContainsVirtualProperty (baseType, p));
					if (baseProperty == null)
						continue;
					if (property.Getter.RetVal.FullName != baseProperty.Getter.RetVal.FullName) {
						if (IsCovariantReturn (property.Getter, baseProperty.Getter, opt) || CanReturnBaseType (property.Getter, baseProperty.Getter)) {
							property.Getter.RetVal.SetManagedType (baseProperty.Getter.RetVal.FullName);
							if (string.IsNullOrEmpty (property.Getter.JniSignatureOverride))
								property.Getter.JniSignatureOverride = baseProperty.Getter.JniSignature;
						} else {
							var name = property.Name + "Typed";
							var adjustedName = property.AdjustedName == property.Name ? name : name + "Formatted";
							if (HasCompatibilityNameCollision (name, adjustedName, null, property, opt))
								throw new InvalidOperationException ($"Cannot preserve {FullName}.{property.AdjustedName}: {name} already exists.");
							prop_hash.Remove (property.Name);
							property.Name = name;
							prop_hash.Add (name, property);
						}
					}
					break;
				}
			}
		}

		void FixupAbstractPropertyReturnTypes (CodeGenerationOptions opt)
		{
			if (this is not ClassGen)
				return;

			foreach (var property in Properties) {
				if (property.Getter == null || property.Setter != null || property.Getter.IsStatic)
					continue;

				for (var baseType = GetBaseGen (opt); baseType != null; baseType = baseType.GetBaseGen (opt)) {
					var baseProperty = baseType.Properties.FirstOrDefault (p =>
						p.Getter != null && p.Setter == null &&
						p.AdjustedName == property.AdjustedName &&
						p.Getter.Visibility == property.Getter.Visibility);
					if (baseProperty == null)
						continue;

					if (baseProperty.Getter.IsAbstract && CanReturnBaseType (property.Getter, baseProperty.Getter))
						property.Getter.RetVal.SetManagedType (baseProperty.Getter.RetVal.FullName);
					break;
				}
			}
		}

		bool HasCompatibilityNameCollision (string name, string adjustedName, Method method, Property property, CodeGenerationOptions opt)
		{
			bool Matches (string candidate) => candidate == name || candidate == adjustedName;
			for (var type = this; type != null; type = type.GetBaseGen (opt)) {
				if (type.Methods.Any (m => m != method && (Matches (m.Name) || Matches (m.AdjustedName))) ||
						type.Properties.Any (p => p != property && (Matches (p.Name) || Matches (p.AdjustedName))) ||
						type.Fields.Any (f => Matches (f.Name)) || type.NestedTypes.Any (t => Matches (t.Name)))
					return true;
			}
			return false;
		}

		internal void FixupInterfaceMethodNullability (CodeGenerationOptions opt)
		{
			if (nullability_fixed)
				return;
			nullability_fixed = true;

			var baseGen = GetBaseGen (opt);
			baseGen?.FixupInterfaceMethodNullability (opt);

			var allIfaces = new List<InterfaceGen> ();
			var allIfaceNames = new HashSet<string> (StringComparer.Ordinal);
			for (var g = this; g != null; g = g.GetBaseGen (opt))
				g.GetAllDerivedInterfaces (allIfaces, allIfaceNames);

			foreach (var iface in allIfaces)
				iface.FixupInterfaceMethodNullability (opt);

			if (this is InterfaceGen) {
				foreach (var method in Methods.Where (m => !m.IsStatic)) {
					if (method.IsInterfaceDefaultMethod && method.OverriddenInterfaceMethod != null) {
						for (var contract = method.OverriddenInterfaceMethod; contract != null; contract = contract.OverriddenInterfaceMethod)
							ReconcileMethodNullability (method, contract);
					}
					foreach (var baseIface in allIfaces) {
						foreach (var bm in baseIface.Methods.Where (mm => !mm.IsStatic &&
								mm.AdjustedName == method.AdjustedName &&
								mm.RetVal.FullName == method.RetVal.FullName &&
								ParameterList.Equals (mm.Parameters, method.Parameters))) {
							ReconcileMethodNullability (method, bm);
						}
					}
				}
				foreach (var prop in Properties.Where (p => p.Getter != null && !p.Getter.IsStatic)) {
					var contracts = allIfaces
						.Select (baseIface => baseIface.Properties.FirstOrDefault (p => p.Getter != null && !p.Getter.IsStatic &&
							p.AdjustedName == prop.AdjustedName &&
							p.Getter.RetVal.FullName == prop.Getter.RetVal.FullName))
						.Where (p => p != null);
					ReconcilePropertyNullability (prop, contracts);
				}
			} else if (this is ClassGen) {
				foreach (var method in Methods.Where (m => !m.IsStatic)) {
					if (!IsManagedOverrideDisabled (method) &&
							(method.IsOverride || string.Equals (method.ManagedOverride, "override", StringComparison.OrdinalIgnoreCase))) {
						var bm = FindOverriddenBaseMethod (method, opt);
						if (bm != null)
							ReconcileMethodNullability (method, bm);
					}
					if (method.Visibility == "public" && string.IsNullOrEmpty (method.ExplicitInterface)) {
						foreach (var iface in allIfaces) {
							foreach (var im in iface.Methods.Where (mm => !mm.IsStatic &&
									mm.AdjustedName == method.AdjustedName &&
									mm.RetVal.FullName == method.RetVal.FullName &&
									ParameterList.Equals (mm.Parameters, method.Parameters))) {
								ReconcileMethodNullability (method, im);
							}
						}
					}
				}
				foreach (var prop in Properties.Where (p => p.Getter != null && !p.Getter.IsStatic)) {
					var contracts = new List<Property> ();
					var baseProp = IsManagedOverrideDisabled (prop.Getter) ? null : BaseSymbol?.GetPropertyByName (prop.Name, true);
					if (baseProp != null && baseProp.Getter != null && !baseProp.Getter.IsInterfaceDefaultMethod &&
							baseProp.Getter.RetVal.FullName == prop.Getter.RetVal.FullName) {
						contracts.Add (baseProp);
					}
					if (string.IsNullOrEmpty (prop.ExplicitInterface)) {
						foreach (var iface in allIfaces) {
							var ifaceProp = iface.Properties.FirstOrDefault (p => p.Getter != null && !p.Getter.IsStatic &&
								p.AdjustedName == prop.AdjustedName &&
								p.Getter.RetVal.FullName == prop.Getter.RetVal.FullName);
							if (ifaceProp != null)
								contracts.Add (ifaceProp);
						}
					}
					ReconcilePropertyNullability (prop, contracts);
				}
			}

			foreach (var nested in NestedTypes)
				nested.FixupInterfaceMethodNullability (opt);
		}

		static bool IsManagedOverrideDisabled (Method method) =>
			string.Equals (method.ManagedOverride, "new", StringComparison.OrdinalIgnoreCase) ||
			(!method.IsAbstract && (
				string.Equals (method.ManagedOverride, "virtual", StringComparison.OrdinalIgnoreCase) ||
				string.Equals (method.ManagedOverride, "none", StringComparison.OrdinalIgnoreCase)));

		static void ReconcileMethodNullability (Method method, Method contract)
		{
			method.ReturnNotNull = method.RetVal.NotNull = method.RetVal.NotNull || contract.RetVal.NotNull;
			for (int i = 0; i < method.Parameters.Count; i++)
				method.Parameters [i].NotNull &= contract.Parameters [i].NotNull;
		}

		static void ReconcilePropertyNullability (Property prop, IEnumerable<Property> contracts)
		{
			var getterNotNull = prop.Getter.RetVal.NotNull;
			var contractRequiresNonNullGetter = false;
			var hasNullableSetterContract = false;

			foreach (var contract in contracts) {
				if (contract.Getter.RetVal.NotNull) {
					getterNotNull = true;
					contractRequiresNonNullGetter = true;
				}
				if (prop.Setter != null && contract.Setter != null &&
						(!contract.Getter.RetVal.NotNull || !contract.Setter.Parameters [0].NotNull))
					hasNullableSetterContract = true;
			}

			if (hasNullableSetterContract) {
				if (contractRequiresNonNullGetter) {
					// Both a non-null getter contract (CS8764/CS8766) and a nullable setter
					// contract (CS8765/CS8767) apply; keep the getter non-null and emit
					// [AllowNull] on the property so its setter still accepts null.
					prop.Getter.ReturnNotNull = prop.Getter.RetVal.NotNull = true;
					prop.Setter.Parameters [0].NotNull = false;
				} else {
					// No contract requires a non-null getter; widen the property to nullable
					// so setter contravariance (CS8765/CS8767) is satisfied cleanly.
					prop.Getter.ReturnNotNull = prop.Getter.RetVal.NotNull = false;
					prop.Setter.Parameters [0].NotNull = false;
				}
			} else {
				prop.Getter.ReturnNotNull = prop.Getter.RetVal.NotNull = getterNotNull;
				if (prop.Setter != null)
					prop.Setter.Parameters [0].NotNull = getterNotNull;
			}
		}

		internal Method FindOverriddenBaseMethod (Method m, CodeGenerationOptions opt)
		{
			bool Matches (Method mm, bool requireExactReturnType) =>
				mm.AdjustedName == m.AdjustedName &&
				(mm.Visibility == m.Visibility || mm.IsAbstract) &&
				(!requireExactReturnType || mm.RetVal.FullName == m.RetVal.FullName) &&
				ParameterList.Equals (mm.Parameters, m.Parameters);

			for (var bt = GetBaseGen (opt); bt != null; bt = bt.GetBaseGen (opt)) {
				var bm = bt.Methods.FirstOrDefault (mm => Matches (mm, requireExactReturnType: true)) ??
					bt.Methods.FirstOrDefault (mm => Matches (mm, requireExactReturnType: false));
				if (bm == null && bt is ClassGen { IsAbstract: true } abstractBase &&
						!bt.ContainsMethod (m, false, false)) {
					bm = bt.GetAllDerivedInterfaces ().SelectMany (iface => iface.Methods).FirstOrDefault (mm =>
						!mm.IsInterfaceDefaultMethod && !mm.IsStatic && !mm.IsGeneric && !mm.RetVal.IsGeneric &&
						string.IsNullOrEmpty (mm.ExplicitInterface) &&
						!abstractBase.SkippedInterfaceMethods.Contains (mm.GetSkipInvokerSignature ()) &&
						!abstractBase.IsCovariantMethod (mm) &&
						Matches (mm, requireExactReturnType: true));
				}
				if (bm != null)
					return bm;
			}
			return null;
		}

		public abstract string FromNative (CodeGenerationOptions opt, string varname, bool owned);

		public string FullName {
			get => support.FullName;
			set => support.FullName = value;
		}

		(object Package, object Name, string Id) javaFullNameIdCache;

		/// <summary>
		/// Fully-qualifed Java name, usable as a C# identifier, by replacing
		/// `.` and `$` with `_`.  Example: java_lang_Object.
		/// </summary>
		public string JavaFullNameId {
			get {
				if (object.ReferenceEquals (javaFullNameIdCache.Package, support.PackageName) &&
						object.ReferenceEquals (javaFullNameIdCache.Name, support.JavaSimpleName))
					return javaFullNameIdCache.Id;
				javaFullNameIdCache.Package = support.PackageName;
				javaFullNameIdCache.Name = support.JavaSimpleName;
				javaFullNameIdCache.Id =
					string.Concat (support.PackageName, support.PackageName == null ? null : "_", support.JavaSimpleName)
					.Replace ('.', '_')
					.Replace ('$', '_');
				return javaFullNameIdCache.Id;
			}
		}

		public abstract void Generate (CodeGenerationOptions opt, GenerationInfo gen_info);

		protected void GenerateAnnotationAttribute (CodeGenerationOptions opt, GenerationInfo gen_info)
		{
			if (ShouldGenerateAnnotationAttribute) {
				var baseName = Namespace.Length > 0 ? FullName.Substring (Namespace.Length + 1) : FullName;
				var attrClassNameBase = baseName.Substring (TypeNamePrefix.Length) + "Attribute";
				var localFullName = Namespace + (Namespace.Length > 0 ? "." : string.Empty) + attrClassNameBase;

				using (var sw = gen_info.OpenStream (opt.GetFileName (localFullName))) {
					sw.WriteLine ("using System;");
					sw.WriteLine ();
					sw.WriteLine ("namespace {0} {{", Namespace);
					sw.WriteLine ();
					sw.WriteLine ("\t[global::Android.Runtime.Annotation (\"{0}\")]", JavaName);
					sw.WriteLine ("\t{0} partial class {1} : Attribute", Visibility, attrClassNameBase);
					sw.WriteLine ("\t{");

					// An Annotation attribute property is generated for each applicable annotation method,
					// where *applicable* means java annotation compatible types. See IsTypeCommensurate().
					foreach (var method in Methods.Where (m => m.Parameters.Count == 0 &&
									      IsTypeCommensurate (opt, opt.SymbolTable.Lookup (m.RetVal.JavaName)))) {
						sw.WriteLine ("\t\t[global::Android.Runtime.Register (\"{0}\"{1})]", method.JavaName, method.AdditionalAttributeString ());
						sw.WriteLine ("\t\tpublic {0} {1} {{ get; set; }}", opt.GetTypeReferenceName (method.RetVal), method.Name);
						sw.WriteLine ();
					}
					sw.WriteLine ("\t}");
					sw.WriteLine ("}");
				}
			}
		}

		public List<InterfaceGen> GetAllDerivedInterfaces ()
		{
			var result = new List<InterfaceGen> ();
			GetAllDerivedInterfaces (result, new HashSet<string> (StringComparer.Ordinal));
			return result;
		}

		void GetAllDerivedInterfaces (List<InterfaceGen> ifaces, HashSet<string> knownNames)
		{
			foreach (var isym in Interfaces) {
				if (!((isym is GenericSymbol ? (isym as GenericSymbol).Gen : isym) is InterfaceGen iface))
					continue;

				if (!knownNames.Add (iface.FullName))
					continue;

				ifaces.Add (iface);
				iface.GetAllDerivedInterfaces (ifaces, knownNames);
			}
		}

		protected internal IEnumerable<InterfaceGen> GetAllImplementedInterfaces ()
		{
			var set = new HashSet<InterfaceGen> ();
			var visited = new HashSet<GenBase> ();

			void visit (ISymbol isym)
			{
				if ((isym is GenericSymbol gsym ? gsym.Gen : isym) is InterfaceGen igen)
					set.Add (igen);

				if (!(isym is GenBase b) || !visited.Add (b))
					return;

				foreach (var i in b.Interfaces)
					visit (i);
			}

			foreach (var i in Interfaces)
				visit (i);

			return set;
		}

		internal IEnumerable<InterfaceGen> GetEmittedBaseInterfaces (CodeGenerationOptions opt)
		{
			var visited = new HashSet<string> (StringComparer.Ordinal);
			var queue = new Queue<GenBase> ();
			queue.Enqueue (this);
			while (queue.Count > 0) {
				var cur = queue.Dequeue ();
				foreach (var isym in cur.Interfaces) {
					var igen = (isym is GenericSymbol gs ? gs.Gen : isym) as InterfaceGen;
					if (igen is null || (opt != null && igen.IsConstSugar (opt)) || igen.RawVisibility != "public")
						continue;
					if (visited.Add (igen.FullName)) {
						yield return igen;
						queue.Enqueue (igen);
					}
				}
			}
		}

		public IEnumerable<Method> GetAllMethods () =>
			Methods.Concat (Properties.Select (p => p.Getter)).Concat (Properties.Select (p => p.Setter)).Where (m => m != null);

		internal GenBase GetBaseGen (CodeGenerationOptions opt)
		{
			if (this is InterfaceGen)
				return null;

			if (BaseGen != null)
				return BaseGen;

			if (BaseSymbol == null || opt?.SymbolTable == null)
				return null;

			if (opt.SymbolTable.Lookup (BaseSymbol.FullName) is GenBase bg && bg != this)
				return bg;

			return null;
		}

		protected virtual bool GetEnumMappedMemberInfo ()
		{
			foreach (var f in Fields)
				if (f.IsEnumified)
					return true;
			foreach (var m in Methods)
				if (m.IsReturnEnumified | m.Parameters.Any (p => p.IsEnumified))
					return true;
			return false;
		}

		public bool GetGenericMappings (InterfaceGen gen, Dictionary<string, string> mappings)
		{
			foreach (var sym in Interfaces) {
				if (sym is GenericSymbol gsym) {
					if (gsym.Gen.FullName == gen.FullName) {
						for (int i = 0; i < gsym.TypeParams.Length; i++)
							mappings [gsym.Gen.TypeParameters [i].Name] = gsym.TypeParams [i].FullName;
						return true;
					} else if (gsym.Gen.GetGenericMappings (gen, mappings)) {
						string [] keys = new string [mappings.Keys.Count];
						mappings.Keys.CopyTo (keys, 0);
						foreach (string tp in keys)
							mappings [tp] = gsym.TypeParams [Array.IndexOf ((from gtp in gsym.Gen.TypeParameters select gtp.Name).ToArray (), mappings [tp])].FullName;
						return true;
					}
				}
			}

			return false;
		}

		public virtual string GetGenericType (Dictionary<string, string> mappings)
		{
			return null;
		}

		public string GetObjectHandleProperty (CodeGenerationOptions opt, string variable)
		{
			var handleType = IsThrowable () ? "Java.Lang.Throwable" : "Java.Lang.Object";

			return $"((global::{handleType}) {variable}).Handle";
		}

		public Property GetPropertyByName (string name, bool check_ifaces) =>
			GetPropertyByName (name, check_ifaces, true);

		public Property GetPropertyByName (string name, bool check_ifaces, bool check_base_ifaces)
		{
			if (prop_hash.TryGetValue (name, out var prop))
				return prop;

			if (check_ifaces) {
				foreach (ISymbol isym in Interfaces) {
					if (!((isym is GenericSymbol ? (isym as GenericSymbol).Gen : isym) is InterfaceGen igen))
						continue;

					var ret = igen.GetPropertyByName (name, true);
					if (ret != null)
						return ret;
				}
			}

			return BaseSymbol?.GetPropertyByName (name, check_base_ifaces, check_base_ifaces);
		}

		public bool HasEnumMappedMembers => GetEnumMappedMemberInfo ();

		protected internal bool HasNestedType (string name) => NestedTypes.Any (g => g.Name == name);

		public IEnumerable<GenBase> Invalidate ()
		{
			IsValid = false;
			validated = true;

			foreach (var nt in NestedTypes) {
				foreach (var sub in nt.Invalidate ())
					yield return sub;
				yield return nt;
			}
		}

		public bool IsAcw => support.IsAcw;

		public bool IsAnnotation =>
			implemented_interfaces.Any (n => n == "Java.Lang.Annotation.Annotation" || n == "java.lang.annotation.Annotation");

		public bool IsArray => false;

		// Returns true when C# can declare `method` as a covariant `override` of `baseMethod`:
		// the managed return type of `method` must convert to the return type of `baseMethod`
		// by an implicit reference conversion.
		internal static bool IsCovariantReturn (Method method, Method baseMethod, CodeGenerationOptions opt)
		{
			if (method.RetVal.FullName == baseMethod.RetVal.FullName)
				return true;
			if (method.RetVal.IsArray || baseMethod.RetVal.IsArray)
				return false;
			// Mono.Android binds generic types with their erased names, e.g. `Future<T>` is `IFuture`.
			static GenBase GetReturnGen (ReturnValue r) => r.Symbol as GenBase ?? (r.Symbol as GenericSymbol)?.Gen;
			var derived = GetReturnGen (method.RetVal);
			var target = GetReturnGen (baseMethod.RetVal);
			if (derived == null || target == null)
				return false;
			if (derived.FullName != method.RetVal.FullName || target.FullName != baseMethod.RetVal.FullName)
				return false;

			if (target is InterfaceGen) {
				for (GenBase t = derived; t != null; t = t.GetBaseGen (opt)) {
					if (t == target || t.GetAllDerivedInterfaces ().Contains (target))
						return true;
				}
				return false;
			}

			if (!(derived is ClassGen))
				return false;
			for (var c = derived; c is ClassGen { InheritsObject: true }; c = c.GetBaseGen (opt)) {
				if (c.GetBaseGen (opt) == target)
					return true;
			}
			return false;
		}

		// Returns true when `method` can return its Java object as the class type that `baseMethod` returns.
		static bool CanReturnBaseType (Method method, Method baseMethod) =>
			method.RetVal.Symbol is InterfaceGen &&
			!baseMethod.RetVal.IsArray &&
			baseMethod.RetVal.FullName == "Java.Lang.Object";

		// TODO: check that method.ReturnType is a superclass of m.ReturnType
		public bool IsCovariantMethod (Method method) =>
			Methods.Any (m => m.Name == method.Name && ParameterList.Equals (m.Parameters, method.Parameters));

		public bool IsDeprecated => support.IsDeprecated;

		public string ExperimentalId => support.ExperimentalId;

		public string ExperimentalMessage => support.ExperimentalMessage;

		public bool IsEnum => false;

		public bool IsGeneratable => support.IsGeneratable;

		public bool IsGeneric => support.IsGeneric;

		// some names are reserved for use by us, e.g. we don't want another
		// Handle property, as that conflicts with Java.Lang.Object.Handle.
		bool IsInfrastructural (string name) => ObjectRequiresNew.Contains (name);

		public bool IsObfuscated => support.IsObfuscated;

		internal protected bool IsThrowable () =>
			FullName == "Java.Lang.Throwable" || Ancestors ().Any (a => a.FullName == "Java.Lang.Throwable");

		// This is not a perfect match with Java language specification http://docs.oracle.com/javase/specs/jls/se5.0/html/interfaces.html#9.7
		// as it does not cover java.lang.Enum. Though C# attributes cannot handle JLE.
		// Class literal (FooBar.class) cannot be supported either.
		// We might be able to support System.Type for JLC and custom generated .NET Enums for JLE in the future.
		static bool IsTypeCommensurate (CodeGenerationOptions opt, ISymbol sym)
		{
			if (sym == null)
				return false;
			if (sym is StringSymbol)
				return true;
			if (sym is SimpleSymbol) {
				switch (sym.JavaName) {
					case "boolean":
					case "char":
					case "byte":
					case "short":
					case "int":
					case "long":
					case "float":
					case "double":
						return true;
				}
			}
			if (sym is ArraySymbol arr)
				return IsTypeCommensurate (opt, opt.SymbolTable.Lookup (arr.ElementType));
			if (sym is GenericSymbol)
				return sym.JavaName == "java.lang.Class";

			// outside Mono.Android.dll they are ManagedClassGen.
			if (sym is ClassGen)
				return sym.JavaName == "java.lang.Class" || sym.JavaName == "java.lang.String";

			return false;
		}

		public IEnumerable<string> ImplementedInterfaces => implemented_interfaces;

		public bool IsValid { get; set; } = true;

		public string JavaName => string.IsNullOrWhiteSpace (PackageName)
			? JavaSimpleName
			: $"{PackageName}.{JavaSimpleName}";

		public string JavaSimpleName => support.JavaSimpleName;

		public string JniName => $"L{RawJniName};";

		public string MetadataXPathReference {
			get {
				string type = null;

				if (this is ClassGen)
					type = "class";
				if (this is InterfaceGen)
					type = "interface";
				if (type == null)
					throw new InvalidOperationException ("Uh...xpath? this is " + GetType ().FullName);

				return $"/api/package[@name='{PackageName}']/{type}[@name='{JavaSimpleName}']";
			}
		}

		public bool MethodValidationFailed { get; set; }

		public string Name {
			get => support.Name;
			set => support.Name = value;
		}

		public string Namespace => support.Namespace;

		public string NativeType { get; set; }

		public bool NeedsPrep => true;

		static readonly HashSet<string> ObjectRequiresNew = new HashSet<string> (
			typeof (object)
				.GetMethods ()
				.Where (m => !m.Attributes.HasFlag (MethodAttributes.SpecialName) &&
						!m.Attributes.HasFlag (MethodAttributes.RTSpecialName))
				.Select (m => m.Name)
				.Concat (new [] { "Handle" }),
			StringComparer.OrdinalIgnoreCase);

		protected virtual bool OnValidate (CodeGenerationOptions opt, GenericParameterDefinitionList type_params, CodeGeneratorContext context)
		{
			if (Name.Length > TypeNamePrefix.Length &&
			    (Name [TypeNamePrefix.Length] == '.' || char.IsDigit (Name [TypeNamePrefix.Length]))) // see bug #5111
				return false;

			if (!support.OnValidate (opt))
				return false;

			List<GenBase> valid_nests = new List<GenBase> ();
			foreach (GenBase gen in NestedTypes) {
				if (gen.Validate (opt, TypeParameters, context))
					valid_nests.Add (gen);
			}
			NestedTypes = valid_nests;

			AdjustNestedTypeFullName (this);

			foreach (string iface_name in implemented_interfaces) {
				ISymbol isym = opt.SymbolTable.Lookup (iface_name);
				if (isym != null && isym.Validate (opt, TypeParameters, context))
					Interfaces.Add (isym);
				else {
					if (isym == null)
						Report.LogCodedWarning (0, Report.WarningBaseInterfaceNotFound, this, FullName, iface_name);
					else
						Report.LogCodedWarning (0, Report.WarningBaseInterfaceInvalid, this, FullName, iface_name);
					iface_validation_failed = true;
				}
			}

			List<Field> valid_fields = new List<Field> ();
			foreach (Field f in Fields) {
				if (!f.Validate (opt, TypeParameters, context))
					continue;
				valid_fields.Add (f);
			}
			Fields = valid_fields;

			// If we can't validate a static or default interface method it's ok to ignore it and still bind the interface
			var method_cnt = Methods.Where (m => !m.IsInterfaceDefaultMethod && !m.IsStatic).Count ();

			Methods = Methods.Where (m => ValidateMethod (opt, m, context)).ToList ();
			MethodValidationFailed = method_cnt != Methods.Where (m => !m.IsInterfaceDefaultMethod && !m.IsStatic).Count ();

			foreach (Method m in Methods) {
				if (m.IsVirtual)
					HasVirtualMethods = true;
				if (m.Name == "HashCode" && m.Parameters.Count == 0) {
					m.IsOverride = true;
					m.Name = "GetHashCode";
				}
				jni_sig_hash [m.JavaName + m.JniSignature] = m;
				if ((m.Name == "ToString" && m.Parameters.Count == 0) || (BaseSymbol != null && BaseSymbol.ContainsMethod (m, false, false)))
					m.IsOverride = true;
			}
			return true;
		}

		public string PackageName {
			get => support.PackageName;
			set => support.PackageName = value;
		}

		public string [] PreCall (CodeGenerationOptions opt, string var_name) => new string [] { };

		public string [] PreCallback (CodeGenerationOptions opt, string var_name, bool owned)
		{
			var rgm = this as IRequireGenericMarshal;

			string format = "{0} {1} = {5}global::Java.Lang.Object.GetObject<{4}> ({2}, {3});";
			string transfer = "JniHandleOwnership.TransferLocalRef";
			string doNotTransfer = "JniHandleOwnership.DoNotTransfer";

			return new string []{
				string.Format (CultureInfo.InvariantCulture, format,
					       "var",
					       opt.GetSafeIdentifier (var_name),
					       opt.GetSafeIdentifier (TypeNameUtilities.GetNativeName (var_name)),
					       owned ? transfer : doNotTransfer,
					       opt.GetOutputName (rgm != null ? (rgm.GetGenericJavaObjectTypeOverride () ?? FullName) : FullName),
					       rgm != null ? "(" + opt.GetOutputName (FullName) + opt.NullableOperator + ")" : string.Empty)
			};
		}

		public string [] PostCall (CodeGenerationOptions opt, string var_name) => new string [] { };

		public string [] PostCallback (CodeGenerationOptions opt, string var_name) => new string [] { };

		public string RawJniName => (string.IsNullOrWhiteSpace (PackageName) ? string.Empty : PackageName.Replace ('.', '/') + "/") + JavaSimpleName.Replace ('.', '$');

		public string RawVisibility => support.Visibility;

		private protected sealed class EmittedMemberTable
		{
			readonly Dictionary<string, List<(string [] Types, bool IsVariadic)>> entries = new (StringComparer.Ordinal);

			public void AddNonMethod (string name)
			{
				if (string.IsNullOrEmpty (name))
					return;
				if (!entries.TryGetValue (name, out var list)) {
					list = new (1);
					entries [name] = list;
				}
				if (!list.Contains ((null, false)))
					list.Add ((null, false));
			}

			public void AddMethod (string name, string [] paramTypes, bool isVariadic = false)
			{
				if (string.IsNullOrEmpty (name))
					return;
				if (!entries.TryGetValue (name, out var list)) {
					list = new (1);
					entries [name] = list;
				}
				list.Add ((paramTypes, isVariadic));
			}

			public bool Matches (string name, string [] paramTypes, (int Min, int Max)? argumentCounts = null)
			{
				if (!entries.TryGetValue (name, out var list))
					return false;
				if (paramTypes == null && argumentCounts == null)
					return true;
				foreach (var (types, isVariadic) in list) {
					if (types == null)
						return true;
					if (argumentCounts is { } counts
						? counts.Max >= types.Length - (isVariadic ? 1 : 0) && (isVariadic || counts.Min <= types.Length)
						: ParameterTypesMatch (types, paramTypes))
						return true;
				}
				return false;
			}
		}

		(bool valid, CodeGenerationOptions options, bool supportDim, bool supportConsts, EmittedMemberTable accessible, EmittedMemberTable privateOnly) emitted_members_cache;

		public bool RequiresNew (Property property) =>
			RequiresNew (property, null);

		public bool RequiresNew (Property property, CodeGenerationOptions opt) =>
			HidesInheritedMember (property.AdjustedName, null, opt);

		public bool RequiresNew (Field field, CodeGenerationOptions opt = null) =>
			HidesInheritedMember (field.Name, null, opt);

		public bool RequiresNew (string memberName, Method method) =>
			RequiresNew (memberName, method, null);

		public bool RequiresNew (string memberName, Method method, CodeGenerationOptions opt) =>
			HidesInheritedMember (memberName, GetParameterTypes (method.Parameters, opt, stringOverload: false), opt);

		internal bool RequiresNewStringOverload (Method method, CodeGenerationOptions opt) =>
			HidesInheritedMember (method.Name, GetParameterTypes (method.Parameters, opt, stringOverload: true), opt);

		internal bool RequiresNewForMemberName (string memberName, CodeGenerationOptions opt) =>
			!string.IsNullOrEmpty (memberName) && HidesInheritedMember (memberName, null, opt);

		internal bool RequiresNewForMethod (string memberName, string [] paramTypes, CodeGenerationOptions opt) =>
			!string.IsNullOrEmpty (memberName) && HidesInheritedMember (memberName, paramTypes, opt);

		internal bool HasOverlappingInheritedMember (string name, ParameterList parameters, CodeGenerationOptions opt)
		{
			var count = parameters.Count;
			var counts = parameters.IsVariadic ? (count - 1, int.MaxValue) : (count, count);
			return HidesInheritedMember (name, null, opt, counts);
		}

		private protected abstract bool HidesInheritedMember (string memberName, string [] paramTypes, CodeGenerationOptions opt, (int Min, int Max)? argumentCounts = null);

		private protected abstract void PopulateEmittedMembers (EmittedMemberTable accessible, EmittedMemberTable privateOnly, CodeGenerationOptions opt);

#nullable enable
		Dictionary<string, List<(int Min, int Max)>>? referenced_method_arities;

		internal void AddReferencedMethodArity (string name, int min, int max)
		{
			referenced_method_arities ??= new (StringComparer.Ordinal);
			if (!referenced_method_arities.TryGetValue (name, out var arities))
				referenced_method_arities.Add (name, arities = []);
			arities.Add ((min, max));
		}
#nullable restore

		internal bool HasEmittedMember (string name, string [] paramTypes, CodeGenerationOptions opt, bool includePrivate, (int Min, int Max)? argumentCounts = null)
		{
			if (argumentCounts is { } counts && referenced_method_arities?.TryGetValue (name, out var arities) == true &&
					arities.Any (arity => counts.Min <= arity.Max && counts.Max >= arity.Min))
				return true;

			bool supportDim = opt?.SupportDefaultInterfaceMethods ?? false;
			bool supportConsts = opt?.SupportInterfaceConstants ?? false;
			if (!emitted_members_cache.valid || emitted_members_cache.options != opt || emitted_members_cache.supportDim != supportDim || emitted_members_cache.supportConsts != supportConsts) {
				var accessible = new EmittedMemberTable ();
				var privateOnly = new EmittedMemberTable ();
				PopulateEmittedMembers (accessible, privateOnly, opt);
				emitted_members_cache = (true, opt, supportDim, supportConsts, accessible, privateOnly);
			}
			return emitted_members_cache.accessible.Matches (name, paramTypes, argumentCounts) ||
				(includePrivate && emitted_members_cache.privateOnly.Matches (name, paramTypes, argumentCounts));
		}

		internal bool MethodEmitsStringOverload (Method m, bool isAbstractDecl = false)
		{
			if (isAbstractDecl)
				return m.IsReturnCharSequence || m.Parameters.HasCharSequence;
			var name_and_jnisig = m.JavaName + m.JniSignature.Replace ("java/lang/CharSequence", "java/lang/String");
			var gen_string_overload = !m.IsOverride && m.Parameters.HasCharSequence && !ContainsMethod (name_and_jnisig);
			return gen_string_overload || m.IsReturnCharSequence;
		}

		internal static bool RequiresNewForSystemObject (string memberName, string [] paramTypes = null) =>
			SystemObjectMembers.Matches (memberName, paramTypes);

		static ClassGen GetValidatedJavaObject (CodeGenerationOptions opt)
		{
			if (opt?.SymbolTable?.Lookup ("java.lang.Object") is not ClassGen jlo)
				return null;
			if (!jlo.validated)
				jlo.Validate (opt, null, new CodeGeneratorContext ());
			return jlo;
		}

		internal static bool RequiresNewForJavaObject (string memberName, string [] paramTypes, CodeGenerationOptions opt)
		{
			if (SystemObjectMembers.Matches (memberName, paramTypes) || JavaObjectHandwrittenMembers.Matches (memberName, paramTypes))
				return true;
			if (GetValidatedJavaObject (opt) is ClassGen jlo)
				return jlo.HasEmittedMember (memberName, paramTypes, opt, includePrivate: false);
			return false;
		}

		internal static bool RequiresNewForJavaObjectMethod (string memberName, Method method, CodeGenerationOptions opt, bool stringOverload = false) =>
			RequiresNewForJavaObject (memberName, GetParameterTypes (method.Parameters, opt, stringOverload), opt);

		internal static Method FindOverriddenJavaObjectMethod (string memberName, Method method, CodeGenerationOptions opt)
		{
			if (method.IsStatic || GetValidatedJavaObject (opt) is not ClassGen jlo)
				return null;

			var paramTypes = GetParameterTypes (method.Parameters, opt, stringOverload: false);
			var retType = NormalizeCSharpType (opt.GetOutputName (method.RetVal.FullName));

			foreach (var m in jlo.Methods) {
				if (!m.IsValid || m.IsStatic || !string.IsNullOrEmpty (m.ExplicitInterface))
					continue;
				if (!string.Equals (m.Visibility, "public", StringComparison.OrdinalIgnoreCase))
					continue;
				if (!m.IsVirtual && !m.IsOverride)
					continue;
				if (m.AdjustedName != memberName)
					continue;
				if (NormalizeCSharpType (opt.GetOutputName (m.RetVal.FullName)) != retType)
					continue;
				if (ParameterTypesMatch (GetParameterTypes (m.Parameters, opt, stringOverload: false), paramTypes))
					return m;
			}

			return null;
		}

		internal static bool CanOverrideJavaObjectMethod (string memberName, Method method, CodeGenerationOptions opt)
		{
			if (method.IsStatic)
				return false;

			var paramTypes = GetParameterTypes (method.Parameters, opt, stringOverload: false);
			var retType = NormalizeCSharpType (opt != null ? opt.GetOutputName (method.RetVal.FullName) : method.RetVal.FullName);

			if (memberName == "GetHashCode" && paramTypes.Length == 0 && retType == "int")
				return true;
			if (memberName == "ToString" && paramTypes.Length == 0 && retType == "string")
				return true;
			if (memberName == "Equals" && paramTypes.Length == 1 && paramTypes [0] == "object" && retType == "bool")
				return true;

			return FindOverriddenJavaObjectMethod (memberName, method, opt) != null;
		}

		internal bool IsEnclosingTypeOf (GenBase candidate)
		{
			if (NestedTypes.Count == 0)
				return false;
			foreach (var nt in NestedTypes) {
				if (ReferenceEquals (nt, candidate) || nt.IsEnclosingTypeOf (candidate))
					return true;
			}
			return false;
		}

		internal static string [] GetParameterTypes (ParameterList parameters, CodeGenerationOptions opt, bool stringOverload)
		{
			if (parameters == null || parameters.Count == 0)
				return [];
			var result = new string [parameters.Count];
			for (int i = 0; i < parameters.Count; i++) {
				var t = opt != null ? opt.GetOutputName (parameters [i].InternalType) : parameters [i].InternalType;
				if (stringOverload)
					t = t.Replace ("Java.Lang.ICharSequence", "string").Replace ("global::string", "string");
				result [i] = NormalizeCSharpType (t);
			}
			return result;
		}

		static bool ParameterTypesMatch (string [] a, string [] b)
		{
			if (a.Length != b.Length)
				return false;
			for (int i = 0; i < a.Length; i++) {
				if (a [i] != b [i])
					return false;
			}
			return true;
		}

		static string NormalizeCSharpType (string typeName)
		{
			if (string.IsNullOrEmpty (typeName))
				return "";
			if (typeName.StartsWith ("params ", StringComparison.Ordinal))
				typeName = typeName.Substring ("params ".Length);
			if (typeName.StartsWith ("global::", StringComparison.Ordinal))
				typeName = typeName.Substring ("global::".Length);
			if (typeName.EndsWith ("[]", StringComparison.Ordinal))
				return NormalizeCSharpType (typeName.Substring (0, typeName.Length - 2)) + "[]";
			switch (typeName) {
				case "System.Boolean": return "bool";
				case "System.Byte": return "byte";
				case "System.SByte": return "sbyte";
				case "System.Char": return "char";
				case "System.Int16": return "short";
				case "System.UInt16": return "ushort";
				case "System.Int32": return "int";
				case "System.UInt32": return "uint";
				case "System.Int64": return "long";
				case "System.UInt64": return "ulong";
				case "System.Single": return "float";
				case "System.Double": return "double";
				case "System.String": return "string";
				case "System.Object": return "object";
				case "System.Void": return "void";
				case "System.IntPtr": return "IntPtr";
				case "System.UIntPtr": return "UIntPtr";
				default: return typeName;
			}
		}

		static EmittedMemberTable BuildSystemObjectMembers ()
		{
			var t = new EmittedMemberTable ();
			t.AddMethod ("GetHashCode", []);
			t.AddMethod ("GetType", []);
			t.AddMethod ("ToString", []);
			t.AddMethod ("MemberwiseClone", []);
			t.AddMethod ("Equals", ["object"]);
			t.AddMethod ("Equals", ["object", "object"]);
			t.AddMethod ("ReferenceEquals", ["object", "object"]);
			return t;
		}

		static EmittedMemberTable BuildJavaInterfaceMembers ()
		{
			var t = new EmittedMemberTable ();
			t.AddNonMethod ("Handle");
			t.AddNonMethod ("PeerReference");
			t.AddNonMethod ("JniPeerMembers");
			t.AddNonMethod ("JniManagedPeerState");
			t.AddNonMethod ("JniIdentityHashCode");
			t.AddNonMethod ("JniObjectReferenceControlBlock");
			t.AddMethod ("Dispose", []);
			t.AddMethod ("SetJniIdentityHashCode", ["int"]);
			t.AddMethod ("SetPeerReference", ["Java.Interop.JniObjectReference"]);
			t.AddMethod ("SetJniManagedPeerState", ["Java.Interop.JniManagedPeerStates"]);
			t.AddMethod ("UnregisterFromRuntime", []);
			t.AddMethod ("DisposeUnlessReferenced", []);
			t.AddMethod ("Disposed", []);
			t.AddMethod ("Finalized", []);
			return t;
		}

		static EmittedMemberTable BuildJavaObjectHandwrittenMembers ()
		{
			var t = new EmittedMemberTable ();
			t.AddNonMethod ("Handle");
			t.AddNonMethod ("PeerReference");
			t.AddNonMethod ("JniPeerMembers");
			t.AddNonMethod ("JniManagedPeerState");
			t.AddNonMethod ("JniIdentityHashCode");
			t.AddNonMethod ("ThresholdClass");
			t.AddNonMethod ("ThresholdType");
			t.AddNonMethod ("InvalidJniObjectReference");
			t.AddMethod ("Dispose", []);
			t.AddMethod ("Dispose", ["bool"]);
			t.AddMethod ("UnregisterFromRuntime", []);
			t.AddMethod ("DisposeUnlessReferenced", []);
			t.AddMethod ("SetHandle", ["IntPtr", "Android.Runtime.JniHandleOwnership"]);
			t.AddMethod ("Construct", ["Java.Interop.JniObjectReference&", "Java.Interop.JniObjectReferenceOptions"]);
			t.AddMethod ("SetPeerReference", ["Java.Interop.JniObjectReference&", "Java.Interop.JniObjectReferenceOptions"]);
			return t;
		}

		static EmittedMemberTable BuildThrowableMembers ()
		{
			var t = new EmittedMemberTable ();
			foreach (var prop in typeof (System.Exception).GetProperties (BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)) {
				var getter = prop.GetMethod;
				if (getter != null && (getter.IsPublic || getter.IsFamily || getter.IsFamilyOrAssembly))
					t.AddNonMethod (prop.Name);
			}
			foreach (var m in typeof (System.Exception).GetMethods (BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)) {
				if (m.Attributes.HasFlag (MethodAttributes.SpecialName) || m.Attributes.HasFlag (MethodAttributes.RTSpecialName))
					continue;
				if (!m.IsPublic && !m.IsFamily && !m.IsFamilyOrAssembly)
					continue;
				var ps = m.GetParameters ();
				var paramTypes = new string [ps.Length];
				for (int i = 0; i < ps.Length; i++)
					paramTypes [i] = NormalizeCSharpType (ps [i].ParameterType.FullName ?? ps [i].ParameterType.Name);
				t.AddMethod (m.Name, paramTypes);
			}
			return t;
		}

		private protected static readonly EmittedMemberTable SystemObjectMembers = BuildSystemObjectMembers ();
		private protected static readonly EmittedMemberTable JavaInterfaceMembers = BuildJavaInterfaceMembers ();
		private protected static readonly EmittedMemberTable JavaObjectHandwrittenMembers = BuildJavaObjectHandwrittenMembers ();
		private protected static readonly EmittedMemberTable ThrowableMembers = BuildThrowableMembers ();

		public virtual void ResetValidation ()
		{
			Interfaces.Clear ();
			iface_validation_failed = false;
			emitted_members_cache = default;

			foreach (var nt in NestedTypes)
				nt.ResetValidation ();
		}

		bool ReturnTypeMatches (Method m, Method mm)
		{
			if (mm.RetVal.FullName == m.RetVal.FullName)
				return true;
			if (BaseSymbol.IsGeneric && mm.RetVal.IsGeneric)
				return true; // sloppy but pass
			return false;
		}

		public bool ShouldGenerateAnnotationAttribute => IsAnnotation;

		public bool IsWarningSuppressed (string code) => support.HasNoWarn && support.NoWarn.Contains (code);

		public HashSet<string> SkippedInvokerMethods => support.SkippedInvokerMethods;

		public void StripNonBindables (CodeGenerationOptions opt)
		{
			// Strip out default interface methods if not desired
			if (!opt.SupportDefaultInterfaceMethods)
				Methods = Methods.Where (m => !m.IsInterfaceDefaultMethod).ToList ();

			NestedTypes = NestedTypes.Where (n => !n.IsObfuscated && n.Visibility != "private").ToList ();

			foreach (var n in NestedTypes)
				n.StripNonBindables (opt);
		}

		public abstract string ToNative (CodeGenerationOptions opt, string varname, Dictionary<string, string> mappings = null);

		public string TypeNamePrefix => support.TypeNamePrefix;

		public GenericParameterDefinitionList TypeParameters => support.TypeParameters;

		// Prior to DIM, interfaces could not contain nested types so we generated them
		// as sibling types.  When DIM is enabled we can now generate them properly nested.
		// However this is an API break for existing bindings.  Setting this property
		// to true opts this interface into the sibling compatibility behavior.
		public bool Unnest { get; set; }

		public virtual void UpdateEnums (CodeGenerationOptions opt, AncestorDescendantCache cache)
		{
			if (enum_updated || !IsGeneratable)
				return;

			enum_updated = true;

			var baseGen = GetBaseGen (opt);

			if (baseGen != null)
				baseGen.UpdateEnums (opt, cache);

			foreach (var m in Methods) {
				m.AutoDetectEnumifiedOverrideParameters (cache);
				m.AutoDetectEnumifiedOverrideReturn (cache);
			}

			foreach (var p in Properties)
				p.AutoDetectEnumifiedOverrideProperties (cache);

			UpdateEnumsInInterfaceImplementation ();

			foreach (var ngen in NestedTypes)
				ngen.UpdateEnums (opt, cache);
		}

		public virtual void UpdateEnumsInInterfaceImplementation ()
		{
		}

		public bool Validate (CodeGenerationOptions opt, GenericParameterDefinitionList type_params, CodeGeneratorContext context)
		{
			context.ContextTypes.Push (this);

			try {
				return IsValid = OnValidate (opt, type_params, context);
			} finally {
				context.ContextTypes.Pop ();
			}
		}

		bool ValidateMethod (CodeGenerationOptions opt, Method m, CodeGeneratorContext context) =>
			m.Validate (opt, TypeParameters, context);

		public string Visibility {
			get => string.IsNullOrEmpty (support.Visibility) ? "public" : support.Visibility;
			set => support.Visibility = value;
		}
	}
}
