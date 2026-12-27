using System.Globalization;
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
	public class BoundConstructor : ConstructorWriter
	{
		protected Ctor constructor;
		protected CodeGenerationOptions opt;
		protected CodeGeneratorContext context;
		readonly string context_this;
		readonly bool references_obsolete_type;

		public BoundConstructor (ClassGen klass, Ctor constructor, bool useBase, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			this.constructor = constructor;
			this.opt = opt;
			this.context = context;

			Name = klass.Name;

			constructor.JavadocInfo?.AddJavadocs (Comments);
			Comments.Add (string.Format (CultureInfo.InvariantCulture, "// Metadata.xml XPath constructor reference: path=\"{0}/constructor[@name='{1}'{2}]\"", klass.MetadataXPathReference, klass.JavaSimpleName, constructor.Parameters.GetMethodXPathPredicate ()));

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, constructor, opt);

			Attributes.Add (new RegisterAttr (".ctor", constructor.JniSignature, string.Empty, additionalProperties: constructor.AdditionalAttributeString ()));

			SourceWriterExtensions.AddObsolete (Attributes, constructor, opt);
			SourceWriterExtensions.AddExperimental (Attributes, constructor);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, constructor.AnnotatedVisibility, false, opt);

			if (constructor.CustomAttributes != null)
				Attributes.Add (new CustomAttr (constructor.CustomAttributes));

			if (constructor.Annotation != null)
				Attributes.Add (new CustomAttr (constructor.Annotation));

			SetVisibility (constructor.Visibility);

			BaseCall = SourceWriterExtensions.UsesDeferredThrowableConstructor (klass)
				? $"{(useBase ? "base" : "this")} (global::Java.Interop.JniObjectReferenceOptions.None)"
				: $"{(useBase ? "base" : "this")} (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)";
			context_this = context.ContextType.GetObjectHandleProperty (opt, "this");

			this.AddMethodParameters (constructor.Parameters, opt);

			references_obsolete_type = !SourceWriterExtensions.IsTypeObsolete (klass, opt) &&
				SourceWriterExtensions.ReferencesObsoleteType (constructor, opt);
		}

		public override void Write (CodeWriter writer)
		{
			var suppress = references_obsolete_type && !Attributes.OfType<ObsoleteAttr> ().Any ();
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress, "0618", () => base.Write (writer));
		}

		protected override void WriteBody (CodeWriter writer)
		{
			writer.WriteLine ("{0}string __id = \"{1}\";",
						constructor.IsNonStaticNestedType ? "" : "const ",
						constructor.IsNonStaticNestedType
						? "(" + constructor.Parameters.GetJniNestedDerivedSignature (opt) + ")V"
						: constructor.JniSignature);
			writer.WriteLine ();
			writer.WriteLine ($"if ({context_this} != IntPtr.Zero)");
			writer.WriteLine ("\treturn;");
			writer.WriteLine ();

			writer.WriteLine ("unsafe {");
			writer.Indent ();
			writer.WriteLine ("// SAFETY: __id fixes initialized argument slots; synchronous JNI construction transfers the new local peer to SetHandle.");
			foreach (var prep in constructor.Parameters.GetCallPrep (opt))
				writer.WriteLine (prep);

			var needsFinally = SourceWriterExtensions.HasCallCleanup (constructor.Parameters, opt);

			if (needsFinally) {
				writer.WriteLine ("try {");
				writer.Indent ();
			}

			WriteParamterListCallArgs (writer, constructor.Parameters, false, opt);
			writer.WriteLine ("var __r = _members.InstanceMethods.StartCreateInstance (__id, ((object) this).GetType (){0});", constructor.Parameters.GetCallArgs (opt, invoker: false));
			writer.WriteLine ("SetHandle (__r.Handle, JniHandleOwnership.TransferLocalRef);");
			writer.WriteLine ("_members.InstanceMethods.FinishCreateInstance (__id, this{0});", constructor.Parameters.GetCallArgs (opt, invoker: false));

			if (needsFinally) {
				writer.Unindent ();
				writer.WriteLine ("} finally {");
				writer.Indent ();

				SourceWriterExtensions.WriteCallCleanup (writer, constructor.Parameters, opt);

				SourceWriterExtensions.WriteKeepAlive (writer, constructor.Parameters, opt);

				writer.Unindent ();
				writer.WriteLine ("}");
			} else {
				SourceWriterExtensions.WriteKeepAlive (writer, constructor.Parameters, opt);
			}
			writer.Unindent ();
			writer.WriteLine ("}");
		}

		void WriteParamterListCallArgs (CodeWriter writer, ParameterList parameters, bool invoker, CodeGenerationOptions opt)
		{
			if (parameters.Count == 0)
				return;

			string JValue = invoker ? "JValue" : "JniArgumentValue";

			writer.WriteLine ("{0}* __args = stackalloc {0} [{1}];", JValue, parameters.Count);

			for (var i = 0; i < parameters.Count; ++i) {
				var p = parameters [i];
				writer.WriteLine ("__args [{0}] = new {1} ({2});", i, JValue, p.GetCall (opt));
			}
		}
	}

	public class StringOverloadConstructor : BoundConstructor
	{
		public StringOverloadConstructor (ClassGen klass, Ctor constructor, bool useBase, CodeGenerationOptions opt, CodeGeneratorContext context) :
			base (klass, constructor, useBase, opt, context)
		{
			Comments.Clear ();
			Parameters.Clear ();

			// TODO: This is likely incorrect but done for compat with old generator.
			// A string overload for an obsolete ctor will not be marked obsolete.
			var obsolete_attr = Attributes.OfType<ObsoleteAttr> ().FirstOrDefault ();

			if (obsolete_attr != null && !constructor.IsDeprecatedError)
				Attributes.Remove (obsolete_attr);

			this.AddMethodParametersStringOverloads (constructor.Parameters, opt);
		}
	}
}
