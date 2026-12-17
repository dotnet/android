using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using Java.Interop.Tools.Generator;
using MonoDroid.Utils;
using Xamarin.Android.Binder;

namespace MonoDroid.Generation {

	public class ReturnValue {

		ISymbol sym;
		string java_type;
		string managed_type;
		string raw_type;
		bool is_enumified;
		Method owner;
		bool unboxed_kotlin_inline_class;
		bool cast_to_managed_type;

		public ReturnValue (Method owner, string java_type, string managed_type, bool isEnumified, bool notNull)
		{
			this.raw_type = this.java_type = java_type;
			this.managed_type = managed_type;
			this.is_enumified = isEnumified;
			this.owner = owner;
			NotNull = notNull;
		}

		public string CallMethodPrefix => TypeNameUtilities.GetCallPrefix (sym);

		// A Kotlin value class projected as a struct, either unboxed (`Foo`) or boxed (`Foo?`).
		public bool IsKotlinInlineClass => sym is KotlinInlineClassBoxedSymbol || !string.IsNullOrEmpty (owner?.KotlinInlineClassReturnJniType);

		public ReturnValue Clone (Method owner)
		{
			return new ReturnValue (owner, java_type, managed_type, is_enumified, NotNull) {
				unboxed_kotlin_inline_class = unboxed_kotlin_inline_class,
				cast_to_managed_type = cast_to_managed_type,
				JavaOptionalElementType = JavaOptionalElementType,
			};
		}

		public string DefaultValue {
			get { return sym.DefaultValue; }
		}

		public string FullName {
			get {
				if (!String.IsNullOrEmpty (managed_type))
					return managed_type;
				return sym.FullName;
				//return sym is GenBase && !String.IsNullOrEmpty ((sym as GenBase).Marshaler) ? (sym as GenBase).Marshaler : sym.FullName;
			}
		}
		
		// Keeps the Java return type, but declares the C# return type as `managedType`.
		internal void SetManagedType (string managedType)
		{
			managed_type = managedType;
			cast_to_managed_type = true;
		}

		public void SetGeneratedEnumType (string enumType)
		{
			sym = new GeneratedEnumSymbol (enumType);
			is_enumified = true;
			managed_type = null;
			java_type = sym.JavaName;
		}

		public string GetGenericType (Dictionary<string, string> mappings)
		{
			return sym.GetGenericType (mappings) ?? FullName;
		}

		public bool IsVoid {
			get { return java_type == "void"; }
		}

		public bool IsArray {
			get { return sym.IsArray; }
		}

		public bool IsEnumified {
			get { return is_enumified; }
		}

		public bool IsGeneric {
			get { return sym is GenericSymbol ? !(sym as GenericSymbol).IsConcrete : !string.IsNullOrEmpty (sym.GetGenericType (null)); }
		}

		public string JavaName {
			get { return sym.JavaName; }
		}

		public string JniName {
			get { return sym.JniName; }
		}

		public string NativeType {
			get { return sym.NativeType; }
		}

		public bool NotNull { get; set; }

		public string RawJavaType {
			get { return raw_type; }
		}

		public string ReturnCast => sym?.ReturnCast ?? string.Empty;

		public ISymbol Symbol => sym;

		public string FromNative (CodeGenerationOptions opt, string var_name, bool owned, bool isMarshal = false)
		{
			if (unboxed_kotlin_inline_class)
				return $"{opt.GetOutputName (managed_type)}.FromJniValue ({sym.FromNative (opt, var_name, owned, isMarshal)})";
			if (cast_to_managed_type)
				return $"({opt.GetOutputName (managed_type)}{opt.NullableOperator}) {sym.FromNative (opt, var_name, owned, isMarshal)}";
			if (!string.IsNullOrEmpty (managed_type) && (sym is ClassGen || sym is InterfaceGen)) {
				return string.Format (CultureInfo.InvariantCulture, "global::Java.Lang.Object.GetObject<{0}> ({1}, {2})",
				                      opt.GetOutputName (managed_type), var_name, owned ? "JniHandleOwnership.TransferLocalRef" : "JniHandleOwnership.DoNotTransfer");
 			}
			return sym.FromNative (opt, var_name, owned, isMarshal);
		}

		public string ToNative (CodeGenerationOptions opt, string var_name)
		{
			return ((sym is GenericTypeParameter) || (sym is GenericSymbol)) ? String.Format (CultureInfo.InvariantCulture, "JNIEnv.ToLocalJniHandle ({0})", var_name) : sym.ToNative (opt, var_name);
		}

		public string GetGenericReturn (CodeGenerationOptions opt, string name, Dictionary<string, string> mappings)
		{
			string targetType = sym.GetGenericType (mappings);
			if (string.IsNullOrEmpty (targetType))
				return name;
			if (targetType == "string")
				return string.Format (CultureInfo.InvariantCulture, "{0}?.ToString ()", name);
			var rgm = opt.SymbolTable.Lookup (targetType) as IRequireGenericMarshal;
			return string.Format (CultureInfo.InvariantCulture, "global::Java.Interop.JavaObjectExtensions.JavaCast<{0}>({1}){2}",
			                      rgm != null ? (rgm.GetGenericJavaObjectTypeOverride () ?? sym.FullName) : sym.FullName,
			                      opt.GetSafeIdentifier (rgm != null ? rgm.ToInteroperableJavaObject (name) : name),
			                      opt.NullForgivingOperator); 
		}

		public bool Validate (CodeGenerationOptions opt, GenericParameterDefinitionList type_params, CodeGeneratorContext context)
		{
			sym = (IsEnumified ? opt.SymbolTable.Lookup (managed_type, type_params) : null) ?? opt.SymbolTable.Lookup (java_type, type_params);
			if (sym == null) {
				Report.LogCodedWarning (0, Report.WarningUnknownReturnType, owner, java_type, context.GetContextTypeMember ());
				return false;
			}
			if (!sym.Validate (opt, type_params, context)) {
				Report.LogCodedWarning (0, Report.WarningInvalidReturnType, owner, java_type, context.GetContextTypeMember ());
				return false;
			}
			ApplyKotlinInlineClassProjection (opt, type_params);
			ValidateJavaOptionalElement (opt, type_params, context);
			return true;
		}

#nullable enable
		internal ISymbol? JavaOptionalElementType { get; private set; }

		void ValidateJavaOptionalElement (CodeGenerationOptions opt, GenericParameterDefinitionList typeParams, CodeGeneratorContext context)
		{
			JavaOptionalElementType = null;
			if (sym.JavaName != "java.util.Optional")
				return;

			// Referenced assemblies erase Java generics; use the original Java signature.
			opt.SymbolTable.GetSymbolInfo (raw_type, out var parameters, out _, out _);
			if (parameters.Contains ("? super ", StringComparison.Ordinal) ||
				parameters.Replace ("? extends ", "", StringComparison.Ordinal).Contains ('?'))
				return;
			var arguments = GenericParameterList.Parse (parameters);
			if (arguments.Length != 1)
				return;
			var element = opt.SymbolTable.Lookup (arguments [0], typeParams);
			if (element != null && element.Validate (opt, typeParams, context))
				JavaOptionalElementType = KotlinInlineClassBoxedSymbol.ProjectTypeArgument (opt, element);
		}
#nullable restore

		// If the owning Method has KotlinInlineClassReturnJniType set, override
		// managed_type with the wrapper struct's full name so the C# return type
		// is the struct, while sym remains the underlying primitive for JNI.
		void ApplyKotlinInlineClassProjection (CodeGenerationOptions opt, GenericParameterDefinitionList type_params)
		{
			var jni = owner?.KotlinInlineClassReturnJniType;
			if (owner != null && !string.IsNullOrEmpty (jni)) {
				var javaName = TypeNameUtilities.JniSignatureToJavaTypeName (jni);
				var wrapper = javaName == null ? null : opt.SymbolTable.Lookup (javaName, type_params) as ClassGen;
				if (wrapper != null && wrapper.IsKotlinInlineClassOf (opt, sym)) {
					if (sym.NativeType == "IntPtr") {
						var backing = sym is ClassGen { IsKotlinInlineClass: true } boxed ? new KotlinInlineClassBoxedSymbol (boxed) : sym;
						sym = new KotlinInlineClassReferenceSymbol (wrapper, backing, owner.KotlinInlineClassReturnNullable);
						managed_type = null;
					} else {
						managed_type = wrapper.FullName;
						unboxed_kotlin_inline_class = true;
					}
					NotNull = true;
					return;
				}
				owner.KotlinInlineClassReturnJniType = null;
			}
			// The JVM returns a nullable value class (Kotlin `Foo?`) boxed; project it as the struct `Foo?`.
			if (sym is ClassGen { IsKotlinInlineClass: true } gen)
				sym = new KotlinInlineClassBoxedSymbol (gen);
		}
	}
}

