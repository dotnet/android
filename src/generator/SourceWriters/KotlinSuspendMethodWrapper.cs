using System;
using System.Collections.Generic;
using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Exposes a Kotlin `suspend` function as a `Task`-returning `*Async` method.
	// The bound method keeps its trailing `Continuation` parameter;
	// the generated `__KotlinCoroutines` type (see KotlinCoroutinesHelper) supplies it at run time.
	public class KotlinSuspendMethodWrapper : MethodWriter
	{
		readonly bool suppress_obsolete_warning;
		const string CancellationTokenType = "System.Threading.CancellationToken";

		static ParameterList GetParameters (Method method)
		{
			var parameters = new ParameterList ();
			foreach (var p in method.Parameters.Take (method.Parameters.Count - 1))
				parameters.Add (p);
			return parameters;
		}

		internal static string [] GetParameterTypes (Method method, CodeGenerationOptions opt) =>
			GenBase.GetParameterTypes (GetParameters (method), opt, stringOverload: false)
				.Append (CancellationTokenType)
				.ToArray ();

		public static bool ShouldGenerate (Method method, GenBase type, CodeGenerationOptions opt) =>
			method.KotlinSuspendReturnType != null &&
			method.IsValid &&
			!method.IsOverride &&
			string.IsNullOrEmpty (method.ExplicitInterface) &&
			method.Parameters.Count > 0 &&
			!method.Asyncify &&
			!type.ContainsName (method.AdjustedName + "Async") &&
			KotlinCoroutinesHelper.IsSupported (opt);

		// `staticOwner` exposes a static Kotlin extension function as a C# extension method that calls `staticOwner.Method`.
		public KotlinSuspendMethodWrapper (Method method, CodeGenerationOptions opt, string selfType = null, string staticOwner = null)
			: this (method, opt, selfType, staticOwner, null)
		{
		}

		internal KotlinSuspendMethodWrapper (Method method, CodeGenerationOptions opt, string selfType, string staticOwner, string targetMethodName, string visibility = null)
		{
			opt.UsesKotlinCoroutines = true;

			Name = method.AdjustedName + "Async";
			IsStatic = method.IsStatic || selfType != null || staticOwner != null;

			SetVisibility (visibility ?? method.Visibility);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);
			SourceWriterExtensions.AddObsolete (Attributes, method, opt);
			SourceWriterExtensions.AddExperimental (Attributes, method);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, method.AnnotatedVisibility, false, opt);

			var parameters = GetParameters (method);

			// The generated names must not collide with Kotlin parameter names.
			var names = GetNameAllocator (parameters, opt);
			var self = names ("self");
			var token = names ("cancellationToken");
			var continuation = names ("__continuation");
			var value = names ("__value");

			if (selfType != null)
				Parameters.Add (new MethodParameterWriter (self, new TypeReferenceWriter (selfType)) { IsExtension = true });
			this.AddMethodParameters (parameters, opt);
			if (staticOwner != null)
				Parameters [0].IsExtension = true;
			Parameters.Add (new MethodParameterWriter (token, new TypeReferenceWriter ("global::" + CancellationTokenType)) { DefaultValue = "default" });

			var args = parameters.GetCall (opt);
			if (args.Length > 0)
				args += ", ";
			args += continuation;
			var target = selfType != null ? $"{self}.{method.AdjustedName}" : staticOwner != null ? $"{staticOwner}.{targetMethodName ?? method.AdjustedName}" : method.AdjustedName;
			var invoke = $"{continuation} => {target} ({args})";

			var result = GetResult (method.KotlinSuspendReturnType, value, opt);
			if (result.Type == null) {
				ReturnType = new TypeReferenceWriter ("global::System.Threading.Tasks.Task");
				Body.Add ($"return {KotlinCoroutinesHelper.TypeName}.InvokeAsync ({invoke}, {token});");
			} else {
				ReturnType = new TypeReferenceWriter ($"global::System.Threading.Tasks.Task<{result.Type}>");
				Body.Add ($"return {KotlinCoroutinesHelper.TypeName}.InvokeAsync<{result.Type}> ({invoke}, {value} => {result.Convert}, {token});");
			}

			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (method.DeclaringType, opt) &&
				SourceWriterExtensions.ReferencesObsoleteType (method, opt);
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
		}

		// Returns a function that gives names that do not collide with the parameter names, or with each other.
		internal static Func<string, string> GetNameAllocator (IEnumerable<Parameter> parameters, CodeGenerationOptions opt)
		{
			var names = new HashSet<string> (parameters.Select (p => opt.GetSafeIdentifier (p.Name)));
			return name => {
				while (!names.Add (name))
					name = "_" + name;
				return name;
			};
		}

		// Maps a Kotlin type (e.g. `kotlin/Int?`) to a C# type. `Convert` converts the `Java.Lang.Object` named `value`
		// to the C# type, and `ToJava` converts the C# value named `value` back to a `Java.Lang.Object`.
		// Returns a null type for `kotlin/Unit`, which becomes a non-generic `Task`.
		internal static (string Type, string Convert, string ToJava) GetResult (string kotlinType, string value, CodeGenerationOptions opt, bool unitAsType = false)
		{
			var nullable = kotlinType.EndsWith ("?", StringComparison.Ordinal);
			var name = nullable ? kotlinType.Substring (0, kotlinType.Length - 1) : kotlinType;
			var deref = nullable ? "?" : opt.NullForgivingOperator;

			(string type, string box, string getter) primitive = name switch {
				"kotlin/Boolean" => ("bool",   "Boolean",   "BooleanValue"),
				"kotlin/Byte"    => ("sbyte",  "Byte",      "ByteValue"),
				"kotlin/Char"    => ("char",   "Character", "CharValue"),
				"kotlin/Short"   => ("short",  "Short",     "ShortValue"),
				"kotlin/Int"     => ("int",    "Integer",   "IntValue"),
				"kotlin/Long"    => ("long",   "Long",      "LongValue"),
				"kotlin/Float"   => ("float",  "Float",     "FloatValue"),
				"kotlin/Double"  => ("double", "Double",    "DoubleValue"),
				_                => default,
			};
			if (primitive.type != null)
				return (nullable ? primitive.type + "?" : primitive.type,
					$"{JavaCast ($"global::Java.Lang.{primitive.box}", value)}{deref}.{primitive.getter} ()",
					nullable ? $"{value}.HasValue ? new global::Java.Lang.{primitive.box} ({value}.Value) : null" : $"new global::Java.Lang.{primitive.box} ({value})");

			if (name == "kotlin/Unit" && !nullable) {
				if (!unitAsType)
					return (null, null, null);
				var type = KotlinFunctionsHelper.GetTypeName (opt, "kotlin.Unit");
				return (type, JavaCast (type, value), value);
			}

			var reference_nullable = nullable ? opt.NullableOperator : "";
			if (name == "kotlin/String")
				return ("string" + reference_nullable, $"{value}{deref}.ToString ()" + (nullable ? "" : opt.NullForgivingOperator), $"(global::Java.Lang.Object{opt.NullableOperator}) {value}");

			// Inline classes are boxed in this position; generic, invalid or non-public types are not generated.
			if (opt.SymbolTable.Lookup (name.Replace ('/', '.')) is GenBase { IsValid: true, IsGeneric: false } gen &&
					JavaFutureMethodWrapper.IsPubliclyVisible (gen) && gen is not ClassGen { IsKotlinInlineClass: true }) {
				var type = opt.GetOutputName (gen.FullName);
				// Interfaces and `Throwable` subclasses do not inherit `Java.Lang.Object`.
				return (type + reference_nullable, JavaCast (type, value) + (nullable ? "" : opt.NullForgivingOperator),
					gen is InterfaceGen || gen.IsThrowable () ? JavaCast ("global::Java.Lang.Object", value) + (nullable ? "" : opt.NullForgivingOperator) : value);
			}

			return ("global::Java.Lang.Object" + reference_nullable, value, value);
		}

		static string JavaCast (string type, string value) => $"global::Android.Runtime.Extensions.JavaCast<{type}> ({value})";
	}
}
