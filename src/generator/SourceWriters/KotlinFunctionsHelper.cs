using System.Linq;
using MonoDroid.Generation;

namespace generator.SourceWriters
{
	// Writes `__KotlinFunctions`, which the overloads from KotlinFunctionOverload use to wrap C# delegates
	// as Kotlin function types (`kotlin.jvm.functions.FunctionN`).
	public static class KotlinFunctionsHelper
	{
		public const string TypeName = "global::__KotlinFunctions";

		public static bool IsSupported (CodeGenerationOptions opt, int arity) =>
			GetTypeName (opt, "kotlin.Unit") != null &&
			GetTypeName (opt, "kotlin.jvm.functions.Function" + arity) != null;

		internal static string GetTypeName (CodeGenerationOptions opt, string javaName) =>
			opt.SymbolTable.Lookup (javaName) is GenBase gen ? "global::" + gen.FullName : null;

		public static void Generate (CodeGenerationOptions opt, GenerationInfo gen_info)
		{
			using var sw = gen_info.OpenStream (opt.GetFileName ("__KotlinFunctions__"));
			sw.Write ($$"""
				// Generated for Kotlin function type parameters.
				#nullable disable

				using System;

				static class __KotlinFunctions
				{
					public static global::Java.Lang.Object Unit => {{GetTypeName (opt, "kotlin.Unit")}}.Instance;

				""");

			foreach (var arity in opt.KotlinFunctionArities) {
				var types = string.Join (", ", Enumerable.Repeat ("global::Java.Lang.Object", arity + 1));
				var parameters = string.Join (", ", Enumerable.Range (0, arity).Select (i => $"global::Java.Lang.Object p{i}"));
				var args = string.Join (", ", Enumerable.Range (0, arity).Select (i => $"p{i}"));
				sw.Write ($$"""

						internal sealed class Function{{arity}} : global::Java.Lang.Object, {{GetTypeName (opt, "kotlin.jvm.functions.Function" + arity)}}
						{
							readonly Func<{{types}}> invoke;

							public Function{{arity}} (Func<{{types}}> invoke) => this.invoke = invoke;

							public global::Java.Lang.Object Invoke ({{parameters}}) => invoke ({{args}});
						}

					""");
			}

			sw.Write ("}\n");
		}
	}
}
