#nullable enable
using System.Collections.Generic;

namespace MonoDroid.Generation {

	// An unboxed reference-backed value class. A null reference can mean either
	// a null wrapper or a non-null wrapper containing null, as specified by Kotlin metadata.
	internal sealed class KotlinInlineClassReferenceSymbol : ISymbol {
		readonly ClassGen gen;
		readonly ISymbol underlying;
		readonly bool nullable;

		public KotlinInlineClassReferenceSymbol (ClassGen gen, ISymbol underlying, bool nullable)
		{
			this.gen = gen;
			this.underlying = underlying;
			this.nullable = nullable;
		}

		public string DefaultValue => "default";
		public string FullName => gen.FullName + (nullable ? "?" : "");
		public string JavaName => underlying.JavaName;
		public string JniName => underlying.JniName;
		public string NativeType => "IntPtr";
		public bool IsEnum => false;
		public bool IsArray => false;
		public string? ElementType => null;
		public string ReturnCast => "";
		public bool NeedsPrep => true;
		public string GetObjectHandleProperty (CodeGenerationOptions opt, string variable) => variable;
		public string? GetGenericType (Dictionary<string, string> mappings) => null;
		public bool Validate (CodeGenerationOptions opt, GenericParameterDefinitionList type_params, CodeGeneratorContext context) => underlying.Validate (opt, type_params, context);

		public string FromNative (CodeGenerationOptions opt, string var_name, bool owned)
		{
			var value = $"{opt.GetOutputName (gen.FullName)}.FromJniValue ({underlying.FromNative (opt, var_name, owned)})";
			return nullable ? $"({var_name} == IntPtr.Zero ? ({opt.GetOutputName (gen.FullName)}?) null : {value})" : value;
		}

		public string ToNative (CodeGenerationOptions opt, string var_name, Dictionary<string, string>? mappings = null)
		{
			var value = $"{var_name}{(nullable ? "?" : "")}.Value";
			return underlying is GenericSymbol generic
				? generic.ToNative (opt, value)
				: underlying.ToNative (opt, value, mappings);
		}

		public string [] PreCallback (CodeGenerationOptions opt, string var_name, bool owned) =>
			new [] { $"var {opt.GetSafeIdentifier (var_name)} = {FromNative (opt, opt.GetSafeIdentifier (TypeNameUtilities.GetNativeName (var_name)), owned)};" };

		public string [] PostCallback (CodeGenerationOptions opt, string var_name) => [];

		public string [] PreCall (CodeGenerationOptions opt, string var_name) =>
			new [] { $"IntPtr {opt.GetSafeIdentifier (TypeNameUtilities.GetNativeName (var_name))} = {ToNative (opt, opt.GetSafeIdentifier (var_name))};" };

		public string Call (CodeGenerationOptions opt, string var_name) => opt.GetSafeIdentifier (TypeNameUtilities.GetNativeName (var_name));

		public string [] PostCall (CodeGenerationOptions opt, string var_name) =>
			new [] { $"JNIEnv.DeleteLocalRef ({Call (opt, var_name)});" };
	}
}
