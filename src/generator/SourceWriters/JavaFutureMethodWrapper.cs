using System;
using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Exposes a method or property that returns a Java `ListenableFuture<T>` or `CompletableFuture<T>` as a `Task`-returning `*Async` method.
	// The generated `__JavaFutures` type (see JavaFuturesHelper) waits for the future at run time.
	public class JavaFutureMethodWrapper : MethodWriter
	{
		readonly bool suppress_obsolete_warning;

		public static bool ShouldGenerate (Method method, GenBase type, CodeGenerationOptions opt, Property property = null) =>
			method.IsValid &&
			JavaFuturesHelper.GetFutureType (method, opt) != null &&
			!AsyncEnumerableMethodWrapper.IsMethodOrPropertyOverride (method, type, property) &&
			(opt.SupportDefaultInterfaceMethods || !method.IsInterfaceDefaultMethod) &&
			string.IsNullOrEmpty (method.ExplicitInterface) &&
			!method.Asyncify &&
			!type.ContainsName (GetName (method, property)) &&
			!type.Fields.Any (f => f.Name == GetName (method, property));

		// True when the interface extensions class has a wrapper for an instance member.
		// The extensions class is public, so the interface and its declaring types must be public.
		public static bool HasExtensions (InterfaceGen iface, CodeGenerationOptions opt) =>
			IsPubliclyVisible (iface) && (
				iface.Methods.Any (m => !m.IsStatic && ShouldGenerate (m, iface, opt)) ||
				iface.Properties.Any (p => !p.Getter.IsStatic && ShouldGenerate (p.Getter, iface, opt, p)));

		internal static bool IsPubliclyVisible (GenBase type)
		{
			for (; type != null; type = type.DeclaringType)
				if (type.RawVisibility != "public")
					return false;
			return true;
		}

		internal static string GetName (Method method, Property property) =>
			(property?.AdjustedName ?? (method.IsPropertyAccessor ? method.PropertyName : method.AdjustedName)) + "Async";

		public JavaFutureMethodWrapper (Method method, CodeGenerationOptions opt, string selfType = null, Property property = null, GenBase ownerType = null)
		{
			JavaFuturesHelper.MarkUsed (JavaFuturesHelper.GetFutureType (method, opt), opt);

			Name = GetName (method, property);
			IsStatic = method.IsStatic || selfType != null;
			ownerType ??= method.DeclaringType;
			if (selfType == null)
				IsShadow = ownerType.RequiresNewForMethod (Name, AsyncEnumerableMethodWrapper.GetParameterTypes (method, opt), opt);

			SetVisibility (method.Visibility);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);
			SourceWriterExtensions.AddObsolete (Attributes, method, opt);
			SourceWriterExtensions.AddExperimental (Attributes, method);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, method.AnnotatedVisibility, false, opt);

			var names = KotlinSuspendMethodWrapper.GetNameAllocator (method.Parameters, opt);
			var self = names ("self");
			var token = names ("cancellationToken");
			var value = names ("__value");

			var target = AsyncEnumerableMethodWrapper.AddParameters (this, method, opt, selfType, self, token, property);

			var result = GetResult (method.RetVal.RawJavaType, value, opt);
			if (result.Type == null) {
				ReturnType = new TypeReferenceWriter ("global::System.Threading.Tasks.Task");
				Body.Add ($"return {JavaFuturesHelper.TypeName}.AsTask (() => {target}, {token});");
			} else {
				ReturnType = new TypeReferenceWriter ($"global::System.Threading.Tasks.Task<{result.Type}>");
				Body.Add ($"return {JavaFuturesHelper.TypeName}.AsTask<{result.Type}> (() => {target}, {value} => {result.Convert}, {token});");
			}

			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (method.DeclaringType, opt) &&
				SourceWriterExtensions.ReferencesObsoleteType (method, opt);
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
		}

		// Maps the type argument of a future type such as `ListenableFuture<java.lang.Integer>` to a C# type.
		// Java does not tell if the value can be null, so the C# type is nullable. Returns a null type for `Void`.
		internal static (string Type, string Convert) GetResult (string futureType, string value, CodeGenerationOptions opt)
		{
			var start = futureType.IndexOf ('<');
			var end = futureType.LastIndexOf ('>');
			var argument = start >= 0 && end > start ? futureType.Substring (start + 1, end - start - 1).Trim () : "?";
			if (argument.StartsWith ("? extends ", StringComparison.Ordinal))
				argument = argument.Substring ("? extends ".Length).Trim ();

			// The symbol table finds the element type of an array, and the erased type of a generic type.
			// The wrapper is public, so a type in a type that is not public cannot be its result type.
			if (argument.StartsWith ("?", StringComparison.Ordinal) || argument.IndexOfAny (new [] { '<', '[' }) >= 0 || argument == "java.lang.Object" ||
					opt.SymbolTable.Lookup (argument) is GenBase gen && !IsPubliclyVisible (gen))
				return ("global::Java.Lang.Object" + opt.NullableOperator, value);

			// KotlinSuspendMethodWrapper.GetResult uses Kotlin type names; a nullable Kotlin type matches a Java type.
			var type = argument switch {
				"java.lang.Void"      => "kotlin/Unit",
				"java.lang.Boolean"   => "kotlin/Boolean?",
				"java.lang.Byte"      => "kotlin/Byte?",
				"java.lang.Character" => "kotlin/Char?",
				"java.lang.Short"     => "kotlin/Short?",
				"java.lang.Integer"   => "kotlin/Int?",
				"java.lang.Long"      => "kotlin/Long?",
				"java.lang.Float"     => "kotlin/Float?",
				"java.lang.Double"    => "kotlin/Double?",
				"java.lang.String"    => "kotlin/String?",
				_                     => argument + "?",
			};
			var result = KotlinSuspendMethodWrapper.GetResult (type, value, opt);
			return (result.Type, result.Convert);
		}
	}
}
