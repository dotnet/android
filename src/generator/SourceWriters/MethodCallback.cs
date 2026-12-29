using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MonoDroid.Generation;
using Xamarin.Android.Binder;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class MethodCallback : MethodWriter
	{
		readonly GenBase type;
		readonly Method method;
		readonly string property_name;
		readonly bool is_formatted;
		readonly CodeGenerationOptions opt;
		readonly string target_name;
		readonly string declaring_type;
		readonly string dispatch_interface;

		readonly FieldWriter delegate_field;
		readonly MethodWriter delegate_getter;
		readonly UnmanagedCallbackKind kind;
		readonly TypedCallbackShape typed_shape;
		readonly bool marshal_target_is_shadow;
		readonly bool suppress_obsolete_warning;

		// static sbyte n_ByteValueExact (IntPtr jnienv, IntPtr native__this)
		// {
		// 	var __this = global::Java.Lang.Object.GetObject<Android.Icu.Math.BigDecimal> (jnienv, native__this, JniHandleOwnership.DoNotTransfer);
		// 	return __this.ByteValueExact ();
		// }
		public MethodCallback (GenBase type, Method method, CodeGenerationOptions options, string propertyName, bool isFormatted, string declaringType = null, string dispatchInterface = null)
		{
			this.type = type;
			this.method = method;
			dispatch_interface = dispatchInterface;

			property_name = propertyName;
			is_formatted = isFormatted;
			opt = options;

			kind = UnmanagedCallbackSupport.GetCallbackKind (type, method, options, propertyName, isFormatted);
			if (kind == UnmanagedCallbackKind.UnmanagedTyped)
				UnmanagedCallbackSupport.TryGetTypedShape (type, method, options, propertyName, isFormatted, out typed_shape);

			Name = UnmanagedCallbackSupport.GetCallbackName (type, method, options);
			target_name = UnmanagedCallbackSupport.GetCallbackTargetName (type, method, options);

			bool hidesDelegateField = false;
			bool hidesDelegateGetter = false;
			bool hidesCallbackMethod = false;
			bool hidesMarshalTarget = false;

			if (declaringType == null && type is ClassGen cls && cls.HasEnclosingAncestor (options)) {
				foreach (var (ancOwner, ancMethod, ancPropName, ancIsFormatted) in cls.GetEnclosingAncestorCallbackEntries (options)) {
					var ancKind = UnmanagedCallbackSupport.GetCallbackKind (ancOwner, ancMethod, options, ancPropName, ancIsFormatted);
					if (kind == UnmanagedCallbackKind.Legacy && ancKind == UnmanagedCallbackKind.Legacy) {
						if (ancMethod.EscapedCallbackName == method.EscapedCallbackName)
							hidesDelegateField = true;
						if (ancMethod.ConnectorName == method.ConnectorName)
							hidesDelegateGetter = true;
					}
					if (UnmanagedCallbackSupport.GetCallbackName (ancOwner, ancMethod, options) == Name && NativeParametersMatch (ancMethod, method))
						hidesCallbackMethod = true;
					if (typed_shape == null && ancKind != UnmanagedCallbackKind.UnmanagedTyped &&
							UnmanagedCallbackSupport.GetCallbackTargetName (ancOwner, ancMethod, options) == target_name &&
							NativeParametersMatch (ancMethod, method))
						hidesMarshalTarget = true;
				}
			}

			if (kind == UnmanagedCallbackKind.Legacy) {
				delegate_field = new MethodCallbackDelegateField (method, options) { IsShadow = hidesDelegateField };
				delegate_getter = new GetDelegateHandlerMethod (method, options) { IsShadow = hidesDelegateGetter };
			} else {
				// Keep the shared _JniMarshal_* delegate declarations for hand-written
				// and legacy generated callbacks even when this callback has no connector.
				method.GetDelegateType (options);
			}

			// Interface invokers marshal an interface peer but declare the target on the invoker.
			declaring_type = opt.GetOutputName (declaringType ?? type.FullName);
			ReturnType = new TypeReferenceWriter (method.RetVal.NativeType);

			IsShadow = hidesCallbackMethod;
			marshal_target_is_shadow = hidesMarshalTarget;
			IsStatic = true;
			IsPrivate = method.IsInterfaceDefaultMethod;
			IsUnsafe = true;
			Comments.Add ("/// <safety>");
			Comments.Add ("/// Use the registered JNI ABI on jnienv's attached thread. Receiver/reference arguments");
			Comments.Add ("/// must match the registered types and stay live without concurrent deletion for this call;");
			Comments.Add ("/// permitted nulls stay null. JNI retains borrowed ownership. The helper reports managed");
			Comments.Add ("/// failures and may return default; invalid addresses are not validated.");
			Comments.Add ("/// </safety>");

			if (kind != UnmanagedCallbackKind.Legacy)
				Attributes.Add (new CustomAttr ("[global::System.Runtime.InteropServices.UnmanagedCallersOnly]"));
			if (UsesInlineMarshalBoundary)
				Attributes.Add (new CustomAttr ("[global::System.Diagnostics.DebuggerDisableUserUnhandledExceptions]"));

			SourceWriterExtensions.AddObsolete (Attributes, null, opt, forceDeprecate: !string.IsNullOrWhiteSpace (method.Deprecated), deprecatedSince: method.DeprecatedSince);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);

			Parameters.Add (new MethodParameterWriter ("jnienv", TypeReferenceWriter.IntPtr));
			Parameters.Add (new MethodParameterWriter ("native__this", TypeReferenceWriter.IntPtr));

			// Positional names keep Java parameters from colliding with inline boundary locals.
			for (int i = 0; i < method.Parameters.Count; i++) {
				var p = method.Parameters [i];
				var name = UsesInlineMarshalBoundary ? $"arg{i}" : options.GetSafeIdentifier (p.UnsafeNativeName);
				Parameters.Add (new MethodParameterWriter (name, new TypeReferenceWriter (p.NativeType)));
			}

			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (type, options) &&
				!Attributes.OfType<ObsoleteAttr> ().Any () &&
				SourceWriterExtensions.ReferencesObsoleteType (method, options);
		}

		// The largest Java parameter count which the JniMarshal.SafeInvokeAction/SafeInvokeFunc helpers
		// accept; see src/Java.Interop/Java.Interop/JniMarshal.SafeInvoke.tt.
		const int MaxSafeInvokeParameterCount = 16;

		// Callbacks with more parameters than the helpers accept emit the same JNI boundary inline.
		bool UsesInlineMarshalBoundary => typed_shape == null && method.Parameters.Count > MaxSafeInvokeParameterCount;

		protected override void WriteBody (CodeWriter writer)
		{
			if (UsesInlineMarshalBoundary) {
				WriteInlineMarshalBoundary (writer);
				return;
			}

			string call;
			if (typed_shape != null) {
				call = typed_shape.GetHelperInvocation (declaring_type, target_name);
			} else {
				var paramArgs = string.Join ("", method.Parameters.Select (p => $", {opt.GetSafeIdentifier (p.UnsafeNativeName)}"));
				var target = kind == UnmanagedCallbackKind.Legacy ? target_name : declaring_type + "." + target_name;
				call = $"global::Java.Interop.JniMarshal.{(method.IsVoid ? "SafeInvokeAction" : "SafeInvokeFunc")} (jnienv, native__this{paramArgs}, &{target})";
			}

			writer.WriteLine ("unsafe {");
			writer.Indent ();
			writer.WriteLine ("// SAFETY: JNI supplies this thread's environment and live typed references; the static target pointer is synchronous.");
			writer.WriteLine (method.IsVoid ? call + ";" : "return " + call + ";");
			writer.Unindent ();
			writer.WriteLine ("}");
		}

		// Mirrors JniMarshal.SafeInvokeAction/SafeInvokeFunc.
		void WriteInlineMarshalBoundary (CodeWriter writer)
		{
			var arguments = string.Join ("", Parameters.Skip (2).Select (p => $", {p.Name}"));
			var target = kind == UnmanagedCallbackKind.Legacy ? target_name : declaring_type + "." + target_name;
			var call = $"{target} (jnienv, native__this{arguments});";

			writer.WriteLine ("unsafe {");
			writer.Indent ();
			writer.WriteLine ("// SAFETY: JNI supplies this thread's environment and live typed references; the static target call is synchronous.");
			writer.WriteLine ("if (!global::Java.Interop.JniEnvironment.BeginMarshalMethod (jnienv, out var __envp, out var __r))");
			writer.WriteLine (method.IsVoid ? "\treturn;" : "\treturn default;");
			writer.WriteLine ();
			writer.WriteLine ("try {");
			writer.WriteLine (method.IsVoid ? "\t" + call : "\treturn " + call);
			writer.WriteLine ("} catch (global::System.Exception __e) {");
			writer.WriteLine ("\t__r.OnUserUnhandledException (ref __envp, __e);");
			if (!method.IsVoid)
				writer.WriteLine ("\treturn default;");
			writer.WriteLine ("} finally {");
			writer.WriteLine ("\tglobal::Java.Interop.JniEnvironment.EndMarshalMethod (ref __envp);");
			writer.WriteLine ("}");
			writer.Unindent ();
			writer.WriteLine ("}");
		}

		void WriteMarshalBody (CodeWriter writer)
		{
			if (typed_shape == null) {
				writer.WriteLine ("/// <safety>");
				writer.WriteLine ("/// Requires the entry point's live, type-correct borrowed references in its active JNI");
				writer.WriteLine ("/// frame/thread, without concurrent deletion. Copy-back occurs on normal return only;");
				writer.WriteLine ("/// failures propagate to the marshal helper.");
				writer.WriteLine ("/// </safety>");
			}
			var attributes = new List<AttributeWriter> ();
			SourceWriterExtensions.AddObsolete (attributes, null, opt, forceDeprecate: !string.IsNullOrWhiteSpace (method.Deprecated), deprecatedSince: method.DeprecatedSince);
			SourceWriterExtensions.AddSupportedOSPlatform (attributes, method, opt);
			foreach (var attribute in attributes)
				attribute.WriteAttribute (writer);

			if (typed_shape != null)
				writer.WriteLine (typed_shape.GetTargetSignature (opt.GetOutputName (type.FullName), target_name, opt.NullableOperator));
			else
				writer.WriteLine ($"private {(marshal_target_is_shadow ? "new " : "")}static unsafe {method.RetVal.NativeType} {target_name} (IntPtr jnienv, IntPtr native__this{method.Parameters.GetCallbackSignature (opt)})");
			writer.WriteLine ("{");

			writer.Indent ();
			if (typed_shape == null) {
				writer.WriteLine ("unsafe {");
				writer.Indent ();
				writer.WriteLine ("// SAFETY: The marshal frame keeps typed JNI references live on this thread through conversion and normal-return copy-back.");
			}
			if (typed_shape == null)
				writer.WriteLine ($"var __this = global::Java.Lang.Object.GetObject<{opt.GetOutputName (type.FullName)}> (jnienv, native__this, JniHandleOwnership.DoNotTransfer){opt.NullForgivingOperator};");

			foreach (var s in typed_shape != null ? GetTypedCallbackPrep () : method.Parameters.GetCallbackPrep (opt).Cast<string> ())
				writer.WriteLine (s);

			// The typed helper owns the JNI conversion of a peer return value, and no typed shape
			// has a parameter requiring post-call cleanup, so the `__ret` dance is unnecessary.
			var useRetTemporary = typed_shape == null && method.Parameters.HasCleanup;
			string ToReturn (string call) => typed_shape != null && typed_shape.ReturnsPeer ? call : method.RetVal.ToNative (opt, call);
			var arguments = method.Parameters.GetCall (opt);
			if (opt.SupportNullableReferenceTypes && method.IsInterfaceDefaultMethod && method.OverriddenInterfaceMethod != null) {
				var contract = method.OverriddenInterfaceMethod;
				while (contract.OverriddenInterfaceMethod != null)
					contract = contract.OverriddenInterfaceMethod;
				arguments = string.Join (", ", method.Parameters.Select ((p, index) => {
					var argument = opt.GetSafeIdentifier (p.Name);
					if (p.NativeType != "IntPtr" || p.Type == "IntPtr" || p.Symbol.IsEnum || p.IsKotlinInlineClass)
						return argument;
					// Dispatch binds to the original interface signature, but a DIM may explicitly accept null.
					return argument + (p.NotNull
						? " ?? throw new global::Java.Lang.NullPointerException ()"
						: opt.GetNullForgiveness (contract.Parameters [index]));
				}));
			}

			var managedTarget = string.IsNullOrEmpty (dispatch_interface) ? "__this" : $"(({dispatch_interface}) __this)";
			if (string.IsNullOrEmpty (property_name)) {
				var call = managedTarget + "." + method.Name + (is_formatted ? "Formatted" : string.Empty) + " (" + arguments + ")";
				if (method.IsVoid)
					writer.WriteLine (call + ";");
				else
					writer.WriteLine ("{0} {1};", useRetTemporary ? method.RetVal.NativeType + " __ret =" : "return", ToReturn (call));
			} else {
				if (method.IsVoid)
					writer.WriteLine ("{0}.{1} = {2};", managedTarget, property_name, arguments);
				else
					writer.WriteLine ("{0} {1};", useRetTemporary ? method.RetVal.NativeType + " __ret =" : "return", ToReturn (managedTarget + "." + property_name));
			}

			if (typed_shape == null) {
				foreach (var cleanup in method.Parameters.GetCallbackCleanup (opt))
					writer.WriteLine (cleanup);
			}

			if (!method.IsVoid && useRetTemporary)
				writer.WriteLine ("return __ret;");

			if (typed_shape == null) {
				writer.Unindent ();
				writer.WriteLine ("}");
			}
			writer.Unindent ();
			writer.WriteLine ("}");
		}

		static bool NativeParametersMatch (Method a, Method b)
		{
			if (a.Parameters.Count != b.Parameters.Count)
				return false;
			for (int i = 0; i < a.Parameters.Count; i++) {
				if (a.Parameters [i].NativeType != b.Parameters [i].NativeType)
					return false;
			}
			return true;
		}

		// Object parameters are marshaled by the shared typed helper and arrive already converted;
		// only the pure scalar projections (bool, char, enums) remain for the target method.
		IEnumerable<string> GetTypedCallbackPrep ()
		{
			foreach (var p in method.Parameters) {
				if (p.NeedsPrep)
					continue;
				foreach (var line in p.GetPreCallback (opt))
					yield return line;
			}
		}

		public override void Write (CodeWriter writer)
		{
			delegate_field?.Write (writer);

			var pragma = suppress_obsolete_warning ? "0169, 0618" : "0169";
			writer.WriteLineNoIndent ($"#pragma warning disable {pragma}");

			if (delegate_getter != null) {
				delegate_getter.Write (writer);
				writer.WriteLine ();
			}

			base.Write (writer);
			WriteMarshalBody (writer);

			writer.WriteLineNoIndent ($"#pragma warning restore {pragma}");
			writer.WriteLine ();
		}
	}

	public class MethodCallbackDelegateField : FieldWriter
	{
		// static Delegate cb_byteValueExact;
		public MethodCallbackDelegateField (Method method, CodeGenerationOptions options)
		{
			Name = method.EscapedCallbackName;
			Type = TypeReferenceWriter.Delegate;

			IsStatic = true;
			IsPrivate = method.IsInterfaceDefaultMethod;

			if (!string.IsNullOrEmpty (options.NullableOperator))
				Type.Nullable = true;
		}
	}

	public class GetDelegateHandlerMethod : MethodWriter
	{
		readonly Method method;
		readonly CodeGenerationOptions opt;

		// static Delegate GetByteValueExactHandler ()
		// {
		// 	if (cb_byteValueExact == null)
		// 		cb_byteValueExact = new _JniMarshal_PP_B (n_ByteValueExact);
		// 	return cb_byteValueExact;
		// }
		public GetDelegateHandlerMethod (Method method, CodeGenerationOptions opt)
		{
			this.method = method;
			this.opt = opt;

			Name = method.ConnectorName;
			ReturnType = TypeReferenceWriter.Delegate;
			HasUnsafeBody = true;

			IsStatic = true;
			IsPrivate = method.IsInterfaceDefaultMethod;

			SourceWriterExtensions.AddObsolete (Attributes, null, opt, forceDeprecate: !string.IsNullOrWhiteSpace (method.Deprecated), deprecatedSince: method.DeprecatedSince);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);
		}

		protected override void WriteBody (CodeWriter writer)
		{
			var callback_name = method.EscapedCallbackName;
			writer.WriteLine ("// SAFETY: The delegate matches the registered callback signature; JNI, not this connector, supplies its arguments.");
			writer.WriteLine ($"return {callback_name} ??= new {method.GetDelegateType (opt)} (n_{method.Name + method.IDSignature});");
		}
	}
}
