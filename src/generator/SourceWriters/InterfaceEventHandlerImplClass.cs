using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class InterfaceEventHandlerImplClass : ClassWriter
	{
		public InterfaceEventHandlerImplClass (InterfaceGen iface, CodeGenerationOptions opt, CodeGeneratorContext context)
		{
			var raw_jni_name = iface.RawJniName.Replace ('$', '_');
			var jni_class = (raw_jni_name.StartsWith ("android/", StringComparison.Ordinal) ? "net/dot/" : "net/dot/android/") + raw_jni_name + "Implementor";

			Name = iface.Name + "Implementor";
			Inherits = "global::Java.Lang.Object";
			Implements.Add (iface.Name);

			IsInternal = true;
			IsSealed = true;
			IsPartial = true;

			if (iface.NeedsSender) {
				var type = TypeReferenceWriter.Object;
				type.Nullable = opt.SupportNullableReferenceTypes;
				Fields.Add (new FieldWriter { Name = "sender", Type = type });
			}
			Attributes.Add (new RegisterAttr (jni_class, additionalProperties: iface.AdditionalAttributeString ()) { UseGlobal = true });
			SourceWriterExtensions.AddObsolete (Attributes, iface.DeprecatedComment, opt, iface.IsDeprecated, deprecatedSince: iface.DeprecatedSince);

			AddConstructor (iface);
			AddMethods (iface, opt);
		}

		void AddConstructor (InterfaceGen iface)
		{
			var ctor = new ConstructorWriter {
				Name = iface.Name + "Implementor",
				IsPublic = true
			};

			if (iface.NeedsSender)
				ctor.Parameters.Add (new MethodParameterWriter ("sender", TypeReferenceWriter.Object));

			ctor.BaseCall = "base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)";

			ctor.Body.Add ("const string __id = \"()V\";");
			ctor.Body.Add ("if (((global::Java.Lang.Object) this).Handle != IntPtr.Zero)");
			ctor.Body.Add ("\treturn;");
			ctor.Body.Add ("unsafe {");
			ctor.Body.Add ("\t// SAFETY: ()V needs no arguments; SetHandle takes the new local peer before FinishCreateInstance.");
			ctor.Body.Add ("\tvar h = JniPeerMembers.InstanceMethods.StartCreateInstance (__id, ((object) this).GetType (), null);");
			ctor.Body.Add ("\tSetHandle (h.Handle, JniHandleOwnership.TransferLocalRef);");
			ctor.Body.Add ("\tJniPeerMembers.InstanceMethods.FinishCreateInstance (__id, this, null);");
			ctor.Body.Add ("}");

			if (iface.NeedsSender)
				ctor.Body.Add ("this.sender = sender;");

			Constructors.Add (ctor);
		}

		void AddMethods (InterfaceGen iface, CodeGenerationOptions opt)
		{
			var handlers = new List<string> ();

			foreach (var m in iface.Methods)
				Methods.Add (new InterfaceEventHandlerImplMethod (iface, m, handlers, opt));

			var is_empty_method = new MethodWriter {
				Name = "__IsEmpty",
				IsInternal = true,
				IsStatic = true,
				ReturnType = TypeReferenceWriter.Bool
			};

			is_empty_method.Parameters.Add (new MethodParameterWriter ("value", new TypeReferenceWriter (iface.Name + "Implementor")));

			if (!iface.Methods.Any (m => m.EventName != string.Empty) || handlers.Count == 0)
				is_empty_method.Body.Add ("return true;");
			else
				is_empty_method.Body.Add ($"return {string.Join (" && ", handlers.Select (e => string.Format ("value.{0}Handler == null", e)))};");

			Methods.Add (is_empty_method);
		}
	}

	public class InterfaceEventHandlerImplMethod : MethodWriter
	{
		readonly InterfaceGen iface;
		readonly Method method;
		readonly CodeGenerationOptions opt;
		readonly bool needs_sender;
		readonly string method_spec;
		readonly string args_name;
		readonly bool suppress_obsolete_warning;

		public InterfaceEventHandlerImplMethod (InterfaceGen iface, Method method, List<string> handlers, CodeGenerationOptions opt)
		{
			this.iface = iface;
			this.method = method;
			this.opt = opt;
			needs_sender = iface.NeedsSender;

			method_spec = iface.Methods.Count > 1 ? method.AdjustedName : string.Empty;
			args_name = iface.GetArgsName (method);

			handlers.Add (method_spec);

			Name = method.Name;
			ReturnType = new TypeReferenceWriter (opt.GetTypeReferenceName (method.RetVal));

			IsPublic = true;

			this.AddMethodParameters (method.Parameters, opt);

			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (iface, opt) && SourceWriterExtensions.ReferencesObsoleteType (method, opt);
		}

		protected override void WriteBody (CodeWriter writer)
		{
			// generate nothing
			if (method.EventName == string.Empty)
				return;

			if (method.IsVoid) {
				writer.WriteLine ($"var __h = {method_spec}Handler;");
				writer.WriteLine ($"if (__h != null)");
				writer.WriteLine ($"\t__h ({(needs_sender ? "sender" : method.Parameters.SenderName)}, new {args_name} ({method.Parameters.CallDropSender}));");
				return;
			}

			if (method.IsEventHandlerWithHandledProperty) {
				writer.WriteLine ($"var __h = {method_spec}Handler;");
				writer.WriteLine ($"if (__h == null)");
				writer.WriteLine ($"\treturn {method.RetVal.DefaultValue};");

				var call = method.Parameters.CallDropSender;
				writer.WriteLine ($"var __e = new {args_name} (true{(call.Length != 0 ? ", " : "")}{call});");
				writer.WriteLine ($"__h ({(needs_sender ? "sender" : method.Parameters.SenderName)}, __e);");
				writer.WriteLine ($"return __e.Handled;");
				return;
			}

			writer.WriteLine ($"var __h = {method_spec}Handler;");
			var nullForgive = opt.IsNonNullableReferenceType (method.RetVal) ? opt.NullForgivingOperator : string.Empty;
			writer.WriteLine ($"return __h != null ? __h ({method.Parameters.GetCall (opt)}) : default ({opt.GetTypeReferenceName (method.RetVal)}){nullForgive};");
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => {
				if (method.EventName != string.Empty) {
					writer.WriteLine ("#pragma warning disable 0649");
					writer.WriteLine ($"public {iface.GetEventDelegateName (method)}{opt.NullableOperator} {method_spec}Handler;");
					writer.WriteLine ("#pragma warning restore 0649");
					writer.WriteLine ();
				}

				base.Write (writer);
			});
		}
	}
}
