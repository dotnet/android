using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Schema;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class InterfaceInvokerClass : ClassWriter
	{
		public InterfaceInvokerClass (InterfaceGen iface, CodeGenerationOptions opt)
		{
			Name = $"{iface.Name}Invoker";

			IsInternal = true;
			IsPartial = true;
			UsePriorityOrder = true;

			Inherits = "global::Java.Lang.Object";
			Implements.Add (iface.Name);

			Attributes.Add (new RegisterAttr (iface.RawJniName, noAcw: true, additionalProperties: iface.AdditionalAttributeString ()) {
				UseGlobal       = true,
			});

			SourceWriterExtensions.AddObsolete (Attributes, iface.DeprecatedComment, opt, iface.IsDeprecated, deprecatedSince: iface.DeprecatedSince);

			string members = $"_members_{iface.JavaFullNameId}";

			Properties.Add (new JniPeerMembersGetter (members));

			foreach (var i in GetCompleteImplementedInterfaces (new (), iface).OrderBy (x => x.JavaFullNameId, StringComparer.Ordinal)) {
				var mi = new PeerMembersField (opt, i.RawJniName, $"{iface.Name}Invoker", isInterface:false, name: $"_members_{i.JavaFullNameId}");
				Fields.Add (mi);
			}

			Constructors.Add (new InterfaceInvokerConstructor (opt, iface));

			AddMemberInvokers (iface, new HashSet<string> (), iface.SkippedInvokerMethods, opt);
		}

		static HashSet<InterfaceGen> GetCompleteImplementedInterfaces (HashSet<InterfaceGen> ifaces, InterfaceGen toplevel)
		{
			ifaces.Add (toplevel);
			foreach (var i in toplevel.GetAllImplementedInterfaces ()) {
				GetCompleteImplementedInterfaces (ifaces, i);
			}
			return ifaces;
		}

		void AddMemberInvokers (InterfaceGen iface, HashSet<string> members, HashSet<string> skipInvokers, CodeGenerationOptions opt)
		{
			var propertyInvokers = new Dictionary<string, (int Index, Property Property)> (StringComparer.Ordinal);
			var explicitPropertyInvokers = new HashSet<string> (StringComparer.Ordinal);
			var setterCallbackSignatures = new HashSet<string> (StringComparer.Ordinal);
			AddPropertyInvokers (iface, iface, iface.Properties.Where (p => !p.Getter.IsStatic && !p.Getter.IsInterfaceDefaultMethod), members, propertyInvokers, explicitPropertyInvokers, setterCallbackSignatures, opt);
			AddMethodInvokers (iface, iface.Methods.Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod), members, skipInvokers, opt);
			AddCharSequenceEnumerators (iface);

			foreach (var i in iface.GetAllDerivedInterfaces ()) {
				if (i.RawVisibility != "public" || !IsManagedBaseInterface (iface, i, opt))
					continue;

				AddPropertyInvokers (iface, i, i.Properties.Where (p => !p.Getter.IsStatic && !p.Getter.IsInterfaceDefaultMethod), members, propertyInvokers, explicitPropertyInvokers, setterCallbackSignatures, opt);
				var inheritedMethods = i.Methods.Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod && !(i.FullName.StartsWith ("Java.Lang.ICharSequence", StringComparison.Ordinal) && m.Name.EndsWith ("Formatted", StringComparison.Ordinal))).ToList ();
				AddMethodInvokers (iface, inheritedMethods.Where (m => !iface.IsCovariantMethod (m)), members, skipInvokers, opt);
				foreach (var method in inheritedMethods.Where (iface.IsCovariantMethod)) {
					if (skipInvokers.Contains (method.GetSkipInvokerSignature ()))
						continue;

					var implementation = iface.Methods.FirstOrDefault (m => m.Name == method.Name && ParameterList.Equals (m.Parameters, method.Parameters));
					if (implementation is null || opt.GetTypeReferenceName (implementation.RetVal) == opt.GetTypeReferenceName (method.RetVal))
						continue;

					Methods.Add (new InterfaceInvokerMethod (iface, method, opt, opt.GetOutputName (i.FullName)));
				}

				AddCharSequenceEnumerators (i);
			}
		}

		static bool IsManagedBaseInterface (InterfaceGen iface, InterfaceGen candidate, CodeGenerationOptions opt) =>
			iface.GetPublicAncestorInterfaces (opt).Any (i => i.FullName == candidate.FullName);

		void AddCharSequenceEnumerators (InterfaceGen iface)
		{
			if (iface.FullName == "Java.Lang.ICharSequence") {
				Methods.Add (new CharSequenceEnumeratorMethod ());
				Methods.Add (new CharSequenceGenericEnumeratorMethod ());
			}
		}

		void AddPropertyInvokers (InterfaceGen iface, InterfaceGen propertyIface, IEnumerable<Property> properties, HashSet<string> members, Dictionary<string, (int Index, Property Property)> propertyInvokers, HashSet<string> explicitPropertyInvokers, HashSet<string> setterCallbackSignatures, CodeGenerationOptions opt)
		{
			InterfaceInvokerProperty CreateProperty (Property property, string explicitInterfaceImplementation = null)
			{
				bool emitSetterCallback = property.Setter is null || setterCallbackSignatures.Add (CallbackNameAllocator.GetMethodKey (property.Setter));
				return new InterfaceInvokerProperty (iface, property, opt, explicitInterfaceImplementation, emitSetterCallback);
			}

			foreach (var prop in properties) {
				if (members.Add (prop.Name)) {
					propertyInvokers.Add (prop.Name, (Properties.Count, prop));
					Properties.Add (CreateProperty (prop));
					continue;
				}

				if (!propertyInvokers.TryGetValue (prop.Name, out var existing))
					continue;

				var hasDifferentGetter = existing.Property.Getter.JavaName != prop.Getter.JavaName ||
					existing.Property.Getter.JniSignature != prop.Getter.JniSignature;
				var hasDifferentSetter = existing.Property.Setter != null && prop.Setter != null &&
					(existing.Property.Setter.JavaName != prop.Setter.JavaName ||
					existing.Property.Setter.JniSignature != prop.Setter.JniSignature);
				if (opt.GetTypeReferenceName (existing.Property) != opt.GetTypeReferenceName (prop) ||
						hasDifferentGetter || hasDifferentSetter) {
					if (propertyIface.RawVisibility == "public" && IsManagedBaseInterface (iface, propertyIface, opt)) {
						var explicitName = $"{opt.GetOutputName (propertyIface.FullName)}.{prop.AdjustedName}";
						if (explicitPropertyInvokers.Add (explicitName))
							Properties.Add (CreateProperty (prop, opt.GetOutputName (propertyIface.FullName)));
					}
					continue;
				}

				if (existing.Property.Setter is not null || prop.Setter is null)
					continue;

				var merged = new Property (existing.Property.Name) {
					Getter = existing.Property.Getter,
					Setter = prop.Setter,
				};
				propertyInvokers [prop.Name] = (existing.Index, merged);
				Properties [existing.Index] = CreateProperty (merged);
			}
		}
		
		void AddMethodInvokers (InterfaceGen iface, IEnumerable<Method> methods, HashSet<string> members, HashSet<string> skipInvokers, CodeGenerationOptions opt)
		{
			foreach (var m in methods) {
				if (skipInvokers.Contains (m.GetSkipInvokerSignature ()))
					continue;

				var sig = m.GetSignature ();

				if (members.Contains (sig))
					continue;

				members.Add (sig);

				Methods.Add (new InterfaceInvokerMethod (iface, m, opt));
			}
		}
	}

	public class InterfaceInvokerConstructor : ConstructorWriter
	{
		public InterfaceInvokerConstructor (CodeGenerationOptions opt, InterfaceGen iface)
		{
			Name = iface.Name + "Invoker";

			IsPublic = true;

			Parameters.Add (new MethodParameterWriter ("handle", TypeReferenceWriter.IntPtr));
			Parameters.Add (new MethodParameterWriter ("transfer", new TypeReferenceWriter ("JniHandleOwnership")));
			BaseCall = "base (handle, transfer)";
		}
	}
}
