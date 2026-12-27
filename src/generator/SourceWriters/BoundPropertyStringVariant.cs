using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MonoDroid.Generation;
using Xamarin.SourceWriter;
using Xamarin.Android.Binder;

namespace generator.SourceWriters
{
	// When a property has a type of 'Java.Lang.ICharSequence' we usually generate
	// an overload with type 'string' as a convenience for the user.
	public class BoundPropertyStringVariant : PropertyWriter
	{
		readonly bool suppress_obsolete_warning;

		public BoundPropertyStringVariant (Property property, CodeGenerationOptions opt, BoundAbstractProperty original, GenBase declaringType = null)
			: this (property, opt, original.IsVirtual, declaringType, false)
		{ }

		public BoundPropertyStringVariant (Property property, CodeGenerationOptions opt, BoundProperty original, GenBase declaringType = null)
			: this (property, opt, original.IsVirtual, declaringType,
				original.Attributes.OfType<ObsoleteAttr> ().Any () ||
				original.GetterAttributes.OfType<ObsoleteAttr> ().Any () ||
				original.SetterAttributes.OfType<ObsoleteAttr> ().Any ())
		{ }

		private BoundPropertyStringVariant (Property property, CodeGenerationOptions opt, bool isOriginalVirtual, GenBase declaringType, bool originalIsObsolete)
		{
			var is_array = property.Getter.RetVal.IsArray;

			Name = property.Name;
			suppress_obsolete_warning = originalIsObsolete && !SourceWriterExtensions.IsTypeObsolete (declaringType ?? property.Getter?.DeclaringType, opt);

			PropertyType = new TypeReferenceWriter ("string" + (is_array ? "[]" : string.Empty)) {
				Nullable = opt.SupportNullableReferenceTypes
			};

			SetVisibility ((property.Setter ?? property.Getter).Visibility);
			if (declaringType != null && declaringType.RequiresNewForMemberName (property.Name, opt))
				IsShadow = true;

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, property.Getter, opt);
			SourceWriterExtensions.AddObsoleteIfError (GetterAttributes, property.Getter, opt);
			SourceWriterExtensions.AddObsoleteIfError (SetterAttributes, property.Setter, opt);
			SourceWriterExtensions.AddExperimental (Attributes, property);

			string arrayConvertMethod = opt.GetStringArrayToCharSequenceArrayMethodName ();

			// Class members can call Java directly; interface members must dispatch through the interface.
			var isClassMember = declaringType is ClassGen;

			HasGet = true;

			if (is_array)
				GetBody.Add ($"return {arrayConvertMethod} ({property.AdjustedName});");
			else if (isClassMember && SourceWriterExtensions.CanWriteDirectStringOverloadBody (property.Getter))
				SourceWriterExtensions.AddDirectStringOverloadBody (GetBody, property.Getter, opt);
			else
				GetBody.Add ($"return {property.AdjustedName}?.ToString ();");

			if (property.Setter is null)
				return;

			HasSet = true;

			if (is_array) {
				SetBody.Add ($"global::Java.Lang.ICharSequence[] jlsa = {arrayConvertMethod} (value);");
				SetBody.Add ($"{property.AdjustedName} = jlsa;");
				SetBody.Add ($"foreach (var jls in jlsa) if (jls != null) jls.Dispose ();");
			} else {
				if (isClassMember && SourceWriterExtensions.CanWriteDirectStringOverloadBody (property.Setter)) {
					SourceWriterExtensions.AddDirectStringOverloadBody (SetBody, property.Setter, opt, valueName: "value");
				} else if (isOriginalVirtual) {
					SetBody.Add ($"global::Java.Lang.String{opt.NullableOperator} jls;");
					SetBody.Add ("unsafe {");
					SetBody.Add ("\t// SAFETY: The constructor copies a managed string into a new Java peer; no raw reference is supplied.");
					SetBody.Add ("\tjls = value == null ? null : new global::Java.Lang.String (value);");
					SetBody.Add ("}");
					SetBody.Add ($"{property.AdjustedName} = jls;");
					SetBody.Add ($"if (jls != null) jls.Dispose ();");
				} else {
					// Emit a "fast" path if the property is non-virtual
					var method = property.Setter;
					var parameter = method.Parameters [0];

					SetBody.Add ($"const string __id = \"{method.JavaName}.{method.JniSignature}\";");
					SetBody.Add ($"global::Java.Interop.JniObjectReference {parameter.ToNative (opt)} = global::Java.Interop.JniEnvironment.Strings.NewString (value);");

					SetBody.Add ("try {");
					SetBody.Add ("\tunsafe {");
					SetBody.Add ("\t\t// SAFETY: __id takes one string reference; the initialized argument slot is synchronous and finally releases the local.");

					var unsafeBodyStart = SetBody.Count;
					SourceWriterExtensions.AddMethodBodyTryBlock (SetBody, method, opt);
					for (var i = unsafeBodyStart; i < SetBody.Count; i++)
						SetBody [i] = "\t" + SetBody [i];

					SetBody.Add ("\t}");
					SetBody.Add ("} finally {");
					SetBody.Add ($"\tglobal::Java.Interop.JniObjectReference.Dispose (ref {parameter.ToNative (opt)});");
					SetBody.Add ("}");
				}
			}
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
		}
	}
}
