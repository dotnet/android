using System;
using Java.Interop.Tools.JavaTypeSystem.Models;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Holds the JVM backing value and calls Kotlin's construction and boxing helpers.
	public class KotlinInlineClassStruct : TypeWriter
	{
		readonly ClassGen klass;
		readonly string underlying_csharp_type;
		readonly string underlying_call_type;
		readonly string nullable;
		readonly ISymbol underlying;
		readonly CodeGenerationOptions opt;
		readonly bool reference;

		public KotlinInlineClassStruct (ClassGen klass, CodeGenerationOptions opt)
		{
			this.klass = klass;
			this.opt = opt;
			var backing = opt.SymbolTable.Lookup (JniTypeName.ParseExact (klass.KotlinInlineClassUnderlyingJniType).Type, null);
			underlying = backing is ClassGen { IsKotlinInlineClass: true } gen ? new KotlinInlineClassBoxedSymbol (gen) : backing;
			reference = underlying.NativeType == "IntPtr";
			underlying_csharp_type = opt.GetOutputName (underlying.FullName);
			if (reference && !underlying.FullName.EndsWith ("?", StringComparison.Ordinal))
				underlying_csharp_type += opt.NullableOperator;
			underlying_call_type = TypeNameUtilities.GetCallPrefix (underlying);
			nullable = opt.NullableOperator;

			Name = klass.Name;
			SetVisibility (klass.Visibility);

			klass.JavadocInfo?.AddJavadocs (Comments);
			Comments.Add ($"// Metadata.xml XPath class reference: path=\"{klass.MetadataXPathReference}\"");
			Comments.Add ("// Kotlin @JvmInline value class wrapper.");

			// Lets referenced binding projects, the typemap and R8 rules find the value class.
			Attributes.Add (new RegisterAttr (klass.RawJniName, noAcw: true) {
				UseGlobal       = true,
				UseShortForm    = true,
			});
		}

		public override void WriteSignature (CodeWriter writer)
		{
			if (IsPublic)
				writer.Write ("public ");
			if (IsProtected)
				writer.Write ("protected ");
			if (IsInternal)
				writer.Write ("internal ");
			if (IsPrivate)
				writer.Write ("private ");

			writer.Write ("readonly partial struct ");
			writer.Write (Name + " ");
			writer.WriteLine (": global::System.IEquatable<" + Name + "> {");
			writer.Indent ();
		}

		public override void WriteMembers (CodeWriter writer)
		{
			var t = underlying_csharp_type;
			var n = Name;
			var q = nullable;

			var has_init = klass.KotlinInlineClassHasInit;
			writer.WriteLine ($"const string __KotlinInlineClassUnderlyingJniType = \"{klass.KotlinInlineClassUnderlyingJniType}\";");
			writer.WriteLine ();
			writer.WriteLine ($"public readonly {t} Value;");
			writer.WriteLine ();
			if (has_init) {
				writer.WriteLine ("// Calls Kotlin's `constructor-impl`, which runs the `init` block checks.");
				writer.WriteLine ($"public {n} ({t} value) {{ Value = ConstructorImpl (value); }}");
				writer.WriteLine ();
				writer.WriteLine ($"{n} ({t} value, bool raw) {{ Value = value; }}");
			} else {
				writer.WriteLine ($"public {n} ({t} value) {{ Value = value; }}");
			}
			writer.WriteLine ();
			writer.WriteLine ("// For values from Java, which already ran the `init` block.");
			writer.WriteLine ("[global::System.ComponentModel.EditorBrowsable (global::System.ComponentModel.EditorBrowsableState.Never)]");
			writer.WriteLine ($"public static {n} FromJniValue ({t} value) => new {n} (value{(has_init ? ", raw: true" : "")});");
			writer.WriteLine ();
			if (!reference || underlying is StringSymbol or ClassGen) {
				writer.WriteLine ($"public static implicit operator {t} ({n} value) => value.Value;");
				// Implicit conversions must not throw, and the `init` block can.
				writer.WriteLine ($"public static {(has_init ? "explicit" : "implicit")} operator {n} ({t} value) => new {n} (value);");
			}
			writer.WriteLine ();
			writer.WriteLine ($"public static bool operator == ({n} left, {n} right) => left.Equals (right);");
			writer.WriteLine ($"public static bool operator != ({n} left, {n} right) => !left.Equals (right);");
			writer.WriteLine ();
			writer.WriteLine (reference
				? $"public bool Equals ({n} other) => global::System.Collections.Generic.EqualityComparer<{t}>.Default.Equals (Value, other.Value);"
				: $"public bool Equals ({n} other) => Value.Equals (other.Value);");
			writer.WriteLine ($"public override bool Equals (object{q} obj) => obj is {n} other && Equals (other);");
			writer.WriteLine (reference ? "public override int GetHashCode () => Value?.GetHashCode () ?? 0;" : "public override int GetHashCode () => Value.GetHashCode ();");
			writer.WriteLine ($"public override string{q} ToString () => Value{(reference ? "?" : "")}.ToString ();");

			WriteJniHelpers (writer);
		}

		// Kotlin always generates `box-impl`, `unbox-impl` and `constructor-impl` for a
		// value class. They let values cross positions where the JVM passes the boxed
		// value class (e.g. `Foo?`) instead of its backing value.
		void WriteJniHelpers (CodeWriter writer)
		{
			var t = underlying_csharp_type;
			var n = Name;
			var q = nullable;
			var u = klass.KotlinInlineClassUnderlyingJniType;

			writer.WriteLine ();
			writer.WriteLine ($"static global::Java.Interop.JniType{q} __jniType;");
			writer.WriteLine ($"static global::Java.Interop.JniMethodInfo{q} __boxImpl;");
			writer.WriteLine ($"static global::Java.Interop.JniMethodInfo{q} __unboxImpl;");
			writer.WriteLine ($"static global::Java.Interop.JniType __GetJniType () => global::Java.Interop.JniType.GetCachedJniType (ref __jniType, \"{klass.RawJniName}\");");

			if (klass.KotlinInlineClassHasInit) {
				writer.WriteLine ();
				writer.WriteLine ($"static global::Java.Interop.JniMethodInfo{q} __constructorImpl;");
				writer.WriteLine ($"static {t} ConstructorImpl ({t} value)");
				writer.WriteLine ("{");
				WriteReferenceArgument (writer, "value");
				writer.WriteLine ("\tunsafe {");
				writer.WriteLine ("\t\t// SAFETY: The cached method ID matches the one-argument signature, and the stack argument stays live for the synchronous call.");
				writer.WriteLine ($"\t\tvar __m = __GetJniType ().GetCachedStaticMethod (ref __constructorImpl, \"constructor-impl\", \"({u}){u}\");");
				writer.WriteLine ("\t\tglobal::Java.Interop.JniArgumentValue* __args = stackalloc global::Java.Interop.JniArgumentValue [1];");
				writer.WriteLine ($"\t\t__args [0] = new global::Java.Interop.JniArgumentValue ({(reference ? "native_value" : "value")});");
				var result = $"global::Java.Interop.JniEnvironment.StaticMethods.CallStatic{underlying_call_type}Method (__GetJniType ().PeerReference, __m, __args)";
				writer.WriteLine ($"\t\treturn {(reference ? underlying.FromNative (opt, result + ".Handle", true) : result)};");
				writer.WriteLine ("\t}");
				WriteReferenceArgumentCleanup (writer);
				writer.WriteLine ("}");
			}

			writer.WriteLine ();
			writer.WriteLine ("// Calls Kotlin's `box-impl`. The caller owns the returned JNI local reference.");
			writer.WriteLine ($"public static global::System.IntPtr ToLocalJniHandle ({n}? value)");
			writer.WriteLine ("{");
			writer.WriteLine ($"\tif (value is not {n} __value)");
			writer.WriteLine ("\t\treturn global::System.IntPtr.Zero;");
			WriteReferenceArgument (writer, "__value.Value");
			writer.WriteLine ("\tunsafe {");
			writer.WriteLine ("\t\t// SAFETY: The cached method ID matches the one-argument signature, and the stack argument stays live for the synchronous call.");
			writer.WriteLine ($"\t\tvar __m = __GetJniType ().GetCachedStaticMethod (ref __boxImpl, \"box-impl\", \"({u})L{klass.RawJniName};\");");
			writer.WriteLine ("\t\tglobal::Java.Interop.JniArgumentValue* __args = stackalloc global::Java.Interop.JniArgumentValue [1];");
			writer.WriteLine ($"\t\t__args [0] = new global::Java.Interop.JniArgumentValue ({(reference ? "native_value" : "__value.Value")});");
			writer.WriteLine ("\t\treturn global::Java.Interop.JniEnvironment.StaticMethods.CallStaticObjectMethod (__GetJniType ().PeerReference, __m, __args).Handle;");
			writer.WriteLine ("\t}");
			WriteReferenceArgumentCleanup (writer);
			writer.WriteLine ("}");

			writer.WriteLine ();
			writer.WriteLine ("// Calls Kotlin's `unbox-impl` on a boxed value, then releases `handle` as `transfer` specifies.");
			writer.WriteLine ($"public static {n}? FromJniHandle (global::System.IntPtr handle, global::Android.Runtime.JniHandleOwnership transfer)");
			writer.WriteLine ("{");
			writer.WriteLine ("\tif (handle == global::System.IntPtr.Zero)");
			writer.WriteLine ("\t\treturn null;");
			writer.WriteLine ("\tunsafe {");
			writer.WriteLine ("\t\t// SAFETY: `handle` is a live reference to the boxed value class, released at most once below.");
			writer.WriteLine ("\t\ttry {");
			writer.WriteLine ($"\t\t\tvar __m = __GetJniType ().GetCachedInstanceMethod (ref __unboxImpl, \"unbox-impl\", \"(){u}\");");
			var unboxed = $"global::Java.Interop.JniEnvironment.InstanceMethods.Call{underlying_call_type}Method (new global::Java.Interop.JniObjectReference (handle), __m)";
			writer.WriteLine ($"\t\t\treturn FromJniValue ({(reference ? underlying.FromNative (opt, unboxed + ".Handle", true) : unboxed)});");
			writer.WriteLine ("\t\t} finally {");
			writer.WriteLine ("\t\t\tif (transfer == global::Android.Runtime.JniHandleOwnership.TransferLocalRef)");
			writer.WriteLine ("\t\t\t\tglobal::Android.Runtime.JNIEnv.DeleteLocalRef (handle);");
			writer.WriteLine ("\t\t\telse if (transfer == global::Android.Runtime.JniHandleOwnership.TransferGlobalRef)");
			writer.WriteLine ("\t\t\t\tglobal::Android.Runtime.JNIEnv.DeleteGlobalRef (handle);");
			writer.WriteLine ("\t\t}");
			writer.WriteLine ("\t}");
			writer.WriteLine ("}");
		}

		void WriteReferenceArgument (CodeWriter writer, string value)
		{
			if (!reference)
				return;
			writer.WriteLine ($"\tvar native_value = {underlying.ToNative (opt, value)};");
			writer.WriteLine ("\ttry {");
			writer.Indent ();
		}

		void WriteReferenceArgumentCleanup (CodeWriter writer)
		{
			if (!reference)
				return;
			writer.Unindent ();
			writer.WriteLine ("\t} finally {");
			writer.WriteLine ("\t\tglobal::Android.Runtime.JNIEnv.DeleteLocalRef (native_value);");
			writer.WriteLine ("\t}");
		}
	}
}
