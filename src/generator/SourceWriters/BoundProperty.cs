using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class BoundProperty : PropertyWriter
	{
		readonly MethodCallback getter_callback;
		readonly MethodCallback setter_callback;
		List<string> disabled_warnings;

		public BoundProperty (GenBase gen, Property property, CodeGenerationOptions opt, bool withCallbacks = true, bool forceOverride = false, bool omitObsolete = false, bool? isObsoleteContext = null, bool errorOnlyObsolete = false, string explicitInterfaceImplementation = null, bool registerVirtualConnector = true)
		{
			Name = property.AdjustedName;
			ExplicitInterfaceImplementation = explicitInterfaceImplementation ?? property.ExplicitInterface;
			PropertyType = new TypeReferenceWriter (opt.GetTypeReferenceName (property.Getter.RetVal));

			var isExplicit = !string.IsNullOrEmpty (ExplicitInterfaceImplementation);
			if (!isExplicit)
				SetVisibility (gen is InterfaceGen ? string.Empty : property.Getter.IsAbstract && property.Getter.RetVal.IsGeneric ? "protected" : (property.Setter ?? property.Getter).Visibility);

			HasGet = true;

			var is_virtual = property.Getter.IsVirtual && (property.Setter == null || property.Setter.IsVirtual);

			if (is_virtual && withCallbacks) {
				IsVirtual = true;

				getter_callback = new MethodCallback (gen, property.Getter, opt, property.AdjustedName, false);

				if (property.Setter != null)
					setter_callback = new MethodCallback (gen, property.Setter, opt, property.AdjustedName, false);
			}

			var forced_adapter_override = !isExplicit && !forceOverride && ShouldForceOverride (property);
			if (!isExplicit) {
				if (forceOverride || forced_adapter_override) {
					IsVirtual = false;
					IsOverride = true;
				}

				if ((property.Getter ?? property.Setter).IsStatic) {
					IsStatic = true;
					IsVirtual = false;
					IsOverride = false;
				}  else if (gen.BaseSymbol != null) {
					var base_prop = gen.BaseSymbol.GetPropertyByName (property.Name, true);

					// If the matching base getter we found is a DIM, we do not override it, it should stay virtual
					if (base_prop != null && !base_prop.Getter.IsInterfaceDefaultMethod && OverridesBaseProperty (property, base_prop, opt)) {
						IsVirtual = false;
						IsOverride = true;
					}
				}

				// Allow user to override our virtual/override logic
				if (!forceOverride && string.Equals ((property.Getter ?? property.Setter).ManagedOverride, "virtual", StringComparison.OrdinalIgnoreCase)) {
					IsVirtual = true;
					IsOverride = false;
				} else if (!forceOverride && string.Equals ((property.Getter ?? property.Setter).ManagedOverride, "override", StringComparison.OrdinalIgnoreCase)) {
					IsVirtual = false;
					IsOverride = true;
				} else if (!forceOverride && string.Equals ((property.Getter ?? property.Setter).ManagedOverride, "none", StringComparison.OrdinalIgnoreCase)) {
					IsVirtual = false;
					IsOverride = false;
				} else if (!forceOverride && string.Equals ((property.Getter ?? property.Setter).ManagedOverride, "new", StringComparison.OrdinalIgnoreCase)) {
					IsVirtual = false;
					IsOverride = false;
					IsShadow = true;
				}
			}

			if (!IsOverride && !ExplicitInterfaceImplementation.HasValue () && gen.RequiresNew (property, opt))
				IsShadow = true;

			// Add [Obsolete] or [ObsoletedOSPlatform]
			if (!omitObsolete) {
				if (property.IsWholePropertyDeprecated) {
					// This case applies [Obsolete] to the entire property
					if (errorOnlyObsolete)
						SourceWriterExtensions.AddObsoleteIfError (Attributes, property.Getter, opt);
					else
						SourceWriterExtensions.AddObsolete (Attributes, property.Getter.Deprecated.Trim (), opt, isError: property.Getter.IsDeprecatedError, deprecatedSince: property.Getter.DeprecatedSince);
				} else {
					// This case applies [Obsolete] to just the getter
					if (property.Getter?.Deprecated != null && !errorOnlyObsolete)
						SourceWriterExtensions.AddObsolete (GetterAttributes, property.Getter.Deprecated.Trim (), opt, isError: property.Getter.IsDeprecatedError, deprecatedSince: property.Getter?.DeprecatedSince);
					else
						SourceWriterExtensions.AddObsoleteIfError (GetterAttributes, property.Getter, opt);

					// This case applies [Obsolete] to just the setter
					if (property.Setter?.Deprecated != null && !errorOnlyObsolete)
						SourceWriterExtensions.AddObsolete (SetterAttributes, property.Setter.Deprecated.Trim (), opt, isError: property.Setter.IsDeprecatedError, deprecatedSince: property.Setter?.DeprecatedSince);
					else
						SourceWriterExtensions.AddObsoleteIfError (SetterAttributes, property.Setter, opt);
				}
			}

			SourceWriterExtensions.AddExperimental (Attributes, property);

			SourceWriterExtensions.AddRestrictToWarning (GetterAttributes, property.Getter.AnnotatedVisibility, false, opt);
			SourceWriterExtensions.AddRestrictToWarning (SetterAttributes, property.Setter?.AnnotatedVisibility, false, opt);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, property.Getter, opt);
			SourceWriterExtensions.AddAllowNull (Attributes, property, opt);

			SourceWriterExtensions.AddMethodCustomAttributes (GetterAttributes, property.Getter);

			if (gen.IsGeneratable)
				GetterComments.Add ($"// Metadata.xml XPath method reference: path=\"{gen.MetadataXPathReference}/method[@name='{property.Getter.JavaName}'{property.Getter.Parameters.GetMethodXPathPredicate ()}]\"");

			GetterAttributes.Add (new RegisterAttr (property.Getter.JavaName, property.Getter.JniSignature, property.Getter.IsVirtual && registerVirtualConnector ? UnmanagedCallbackSupport.GetPropertyConnectorNameFull (gen, property, property.Getter, opt) : string.Empty, additionalProperties: property.Getter.AdditionalAttributeString ()));

			SourceWriterExtensions.AddMethodBody (GetBody, property.Getter, opt);

			if (property.Setter != null) {
				HasSet = true;

				if (gen.IsGeneratable)
					SetterComments.Add ($"// Metadata.xml XPath method reference: path=\"{gen.MetadataXPathReference}/method[@name='{property.Setter.JavaName}'{property.Setter.Parameters.GetMethodXPathPredicate ()}]\"");

				SourceWriterExtensions.AddSupportedOSPlatform (SetterAttributes, property.Setter, opt);

				SourceWriterExtensions.AddMethodCustomAttributes (SetterAttributes, property.Setter);
				SetterAttributes.Add (new RegisterAttr (property.Setter.JavaName, property.Setter.JniSignature, property.Setter.IsVirtual && registerVirtualConnector ? UnmanagedCallbackSupport.GetPropertyConnectorNameFull (gen, property, property.Setter, opt) : string.Empty, additionalProperties: property.Setter.AdditionalAttributeString ()));

				var pname = property.Setter.Parameters [0].Name;
				property.Setter.Parameters [0].Name = "value";
				SourceWriterExtensions.AddMethodBody (SetBody, property.Setter, opt);
				property.Setter.Parameters [0].Name = pname;

			} else if (property.GenerateDispatchingSetter) {
				HasSet = true;
				SetterComments.Add ("// This is a dispatching setter");
				SetBody.Add ($"Set{property.Name} (value);");
				if (!omitObsolete)
					SourceWriterExtensions.AddObsoleteIfError (SetterAttributes, gen.Methods.FirstOrDefault (m => m.Name == $"Set{property.Name}" && m.IsDeprecatedError), opt);
			}

			AddJavadocs (property);

			var hasObsoleteAttr = Attributes.OfType<ObsoleteAttr> ().Any ();
			var hasAccessorObsoleteAttr = GetterAttributes.OfType<ObsoleteAttr> ().Any () || SetterAttributes.OfType<ObsoleteAttr> ().Any ();
			var inObsoleteContext = isObsoleteContext ?? SourceWriterExtensions.IsTypeObsolete (gen, opt);

			if (!inObsoleteContext && !hasObsoleteAttr && SourceWriterExtensions.ReferencesObsoleteType (property, opt))
				SourceWriterExtensions.AddDisabledWarning (ref disabled_warnings, "0618");

			if (IsOverride && string.IsNullOrEmpty (ExplicitInterfaceImplementation) && (hasObsoleteAttr || hasAccessorObsoleteAttr) &&
					!SourceWriterExtensions.WillBasePropertyEmitObsolete (gen, property, opt))
				SourceWriterExtensions.AddDisabledWarning (ref disabled_warnings, "0809");

			if (opt.SupportNullableReferenceTypes && forced_adapter_override)
				SourceWriterExtensions.AddDisabledWarning (ref disabled_warnings, "8764");
		}

		public override void Write (CodeWriter writer)
		{
			// Need to write our property callbacks first
			getter_callback?.Write (writer);
			setter_callback?.Write (writer);

			SourceWriterExtensions.WriteWithWarningsDisabled (writer, disabled_warnings, () => base.Write (writer));
		}

		// A property overrides the base property only when both have the same C# name
		// (including the "Formatted" suffix) and C# accepts the return type.
		// A different return type is accepted only for a covariant get-only property.
		static bool OverridesBaseProperty (Property property, Property baseProperty, CodeGenerationOptions opt)
		{
			if (property.AdjustedName != baseProperty.AdjustedName)
				return false;
			if (property.Getter.RetVal.FullName == baseProperty.Getter.RetVal.FullName ||
					baseProperty.Getter.RetVal.IsGeneric || baseProperty.Getter.IsAbstract)
				return true;
			return property.Setter == null && baseProperty.Setter == null &&
				GenBase.IsCovariantReturn (property.Getter, baseProperty.Getter, opt);
		}

		internal static bool ShouldForceOverride (Property property)
		{
			// <TechnicalDebt>
			// This is a special workaround for AdapterView inheritance.
			// (How it is special? They have hand-written bindings AND brings generic
			// version of AdapterView<T> in the inheritance, also added by metadata!)
			//
			// They are on top of fragile hand-bound code, and when we are making changes
			// in generator, they bite. Since we are not going to bring API breakage
			// right now, we need special workarounds to get things working.
			//
			// So far, what we need here is to have AbsSpinner.Adapter compile.
			//
			// > platforms/*/src/generated/Android.Widget.AbsSpinner.cs(156,56): error CS0533:
			// > `Android.Widget.AbsSpinner.Adapter' hides inherited abstract member
			// > `Android.Widget.AdapterView<Android.Widget.ISpinnerAdapter>.Adapter
			//
			// It is because the AdapterView<T>.Adapter is hand-bound and cannot be
			// detected by generator!
			//
			// So, we explicitly treat it as a special-case.
			//
			// Then, Spinner, ListView and GridView instantiate them, so they are also special cases.
			// </TechnicalDebt>
			if (property.Name == "Adapter" &&
			    (property.Getter.DeclaringType.BaseGen.FullName == "Android.Widget.AdapterView" ||
			     property.Getter.DeclaringType.BaseGen.BaseGen != null && property.Getter.DeclaringType.BaseGen.BaseGen.FullName == "Android.Widget.AdapterView"))
				return true;
			// ... and the above breaks generator tests...
			if (property.Name == "Adapter" &&
			    (property.Getter.DeclaringType.BaseGen.FullName == "Xamarin.Test.AdapterView" ||
			     property.Getter.DeclaringType.BaseGen.BaseGen != null && property.Getter.DeclaringType.BaseGen.BaseGen.FullName == "Xamarin.Test.AdapterView"))
				return true;

			return false;
		}

		void AddJavadocs (Property property)
		{
			if (property.Getter?.JavadocInfo == null && property.Setter?.JavadocInfo == null)
				return;

			var memberDocs = new XElement ("member");
			XElement[] copyrightExtra = null;

			if (property.Getter?.JavadocInfo != null) {
				memberDocs.Add (property.Getter.JavadocInfo.ParseJavadoc ());
				copyrightExtra = property.Getter.JavadocInfo.Copyright;
			}

			if (property.Setter?.JavadocInfo != null) {
				var setterDocs  = new XElement ("member", property.Setter.JavadocInfo.ParseJavadoc ());
				if (copyrightExtra == null) {
					copyrightExtra = property.Setter.JavadocInfo.Copyright;
				}

				MergeSummary (memberDocs, setterDocs);
				MergeRemarks (memberDocs, setterDocs);
				MergeReturns (memberDocs, setterDocs);

				memberDocs.Add (setterDocs.Nodes ());
			}

			if (copyrightExtra != null) {
				var remarks = memberDocs.Element ("remarks");
				remarks?.Add (copyrightExtra);
			}

			JavadocInfo.AddComments (Comments, memberDocs.Elements ());
		}

		static void MergeSummary (XElement mergeInto, XElement mergeFrom)
		{
			var toContent   = mergeInto.Element ("summary");
			var fromContent = mergeFrom.Element ("summary");

			if (toContent == null && fromContent != null) {
				fromContent.Remove ();
				mergeInto.Add (fromContent);
			}
			else if (toContent != null && fromContent != null) {
				fromContent.Remove ();
				toContent.Add (" -or- ");
				toContent.Add (fromContent.Nodes ());
			}
		}

		static void MergeRemarks (XElement mergeInto, XElement mergeFrom)
		{
			var toContent   = mergeInto.Element ("remarks");
			var fromContent = mergeFrom.Element ("remarks");

			if (toContent == null && fromContent != null) {
				fromContent.Remove ();
				mergeInto.Add (fromContent);
			}
			else if (toContent != null && fromContent != null) {
				fromContent.Remove ();
				toContent.AddFirst (new XElement ("para", "Property getter documentation:"));
				toContent.Add (new XElement ("para", "Property setter documentation:"));
				toContent.Add (fromContent.Nodes ());
			}
		}

		static void MergeReturns (XElement mergeInto, XElement mergeFrom)
		{
			var toContent = mergeInto.Element ("returns");
			var fromContent = mergeFrom.Element ("returns");

			if (toContent != null && fromContent != null) {
				if (toContent.Value == fromContent.Value) {
					fromContent.Remove ();
				} else {
					toContent.Add (" ");
					toContent.Add (fromContent.Nodes ());
				}
			}
		}
	}
}
