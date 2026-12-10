using System;
using System.Collections.Generic;
using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Adds C# delegate overloads for Kotlin function type (`IFunctionN`) and functional interface parameters.
	// For a `suspend` function, the overload is added to the `*Async` method from KotlinSuspendMethodWrapper.
	// The generated `__KotlinFunctions` and `__FunctionalInterfaces` adapters wrap the delegates.
	public class KotlinFunctionOverload : MethodWriter
	{
		// `Func<>` takes at most 16 parameters; the `FunctionN` adapter uses one `Func<>`.
		const int MaxArity = 16;

		readonly bool suppress_obsolete_warning;

		public static bool HasOverloads (Method method, GenBase type, CodeGenerationOptions opt) =>
			ShouldGenerate (method, type, opt) || ShouldGenerate (method, type, opt, asyncCallbacks: true);

		public static bool ShouldGenerate (Method method, GenBase type, CodeGenerationOptions opt, bool asyncCallbacks = false) =>
			method.IsValid &&
			!method.IsOverride &&
			string.IsNullOrEmpty (method.ExplicitInterface) &&
			(method.KotlinSuspendReturnType == null || KotlinSuspendMethodWrapper.ShouldGenerate (method, type, opt)) &&
			method.Parameters.Any (p => GetFunction (p, opt, asyncCallbacks) is Function f && (!asyncCallbacks || f.IsSuspend)) &&
			(!asyncCallbacks || KotlinCoroutinesHelper.IsSupported (opt)) &&
			// Different Kotlin overloads can give the same delegate overload, e.g. `() -> Unit` and `suspend () -> Unit`.
			// On a class, static and instance methods share one C# signature space.
			!GetMethods (type).Any (m => m != method && m.AdjustedName == method.AdjustedName && (type is ClassGen || m.IsStatic == method.IsStatic) && GetSignature (m, opt, asyncCallbacks) == GetSignature (method, opt, asyncCallbacks));

		public static IEnumerable<KotlinFunctionOverload> CreateOverloads (Method method, GenBase type, CodeGenerationOptions opt, string selfType = null)
		{
			if (ShouldGenerate (method, type, opt))
				yield return new KotlinFunctionOverload (method, opt, selfType);
			if (ShouldGenerate (method, type, opt, asyncCallbacks: true))
				yield return new KotlinFunctionOverload (method, opt, selfType, asyncCallbacks: true);
		}

		static IEnumerable<Method> GetMethods (GenBase type)
		{
			if (type is ClassGen klass)
				return klass.Methods.Concat (klass.GetAbstractInterfaceMethods ().Select (i => i.method));
			return type.Methods;
		}

		// `?` and `params` are not part of a C# signature. Removing `?` from `int?` can only suppress an overload, not cause CS0111.
		static string GetSignature (Method method, CodeGenerationOptions opt, bool asyncCallbacks)
		{
			var is_async = method.KotlinSuspendReturnType != null;
			var parameters = method.Parameters.Take (method.Parameters.Count - (is_async ? 1 : 0));
			var signature = method.AdjustedName + (is_async ? "Async" : "") + " (" +
				string.Join (", ", parameters.Select (p => GetFunction (p, opt, asyncCallbacks)?.DelegateType ?? opt.GetTypeReferenceName (p))) + ")";
			return signature.Replace ("?", "").Replace ("params ", "").Replace ("global::", "");
		}

		public KotlinFunctionOverload (Method method, CodeGenerationOptions opt, string selfType = null, bool asyncCallbacks = false)
		{
			var is_async = method.KotlinSuspendReturnType != null;

			Name = method.AdjustedName + (is_async ? "Async" : "");
			IsStatic = method.IsStatic || selfType != null;

			SetVisibility (method.Visibility);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);
			SourceWriterExtensions.AddObsolete (Attributes, method, opt);
			SourceWriterExtensions.AddExperimental (Attributes, method);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, method.AnnotatedVisibility, false, opt);

			// The `*Async` method has no trailing `Continuation` parameter.
			var parameters = method.Parameters.Take (method.Parameters.Count - (is_async ? 1 : 0)).ToList ();

			// The generated names must not collide with Kotlin parameter names.
			var names = new HashSet<string> (parameters.Select (p => opt.GetSafeIdentifier (p.Name)));
			string GetFreeName (string name)
			{
				while (!names.Add (name))
					name = "_" + name;
				return name;
			}
			var self = GetFreeName ("self");
			var token = is_async ? GetFreeName ("cancellationToken") : null;

			if (selfType != null)
				Parameters.Add (new MethodParameterWriter (self, new TypeReferenceWriter (selfType)) { IsExtension = true });

			var args = new List<string> ();
			var references_obsolete_types = SourceWriterExtensions.ReferencesObsoleteType (method, opt);
			foreach (var p in parameters) {
				var name = opt.GetSafeIdentifier (p.Name);
				var function = GetFunction (p, opt, asyncCallbacks);
				if (function == null) {
					var list = new ParameterList ();
					list.Add (p);
					this.AddMethodParameters (list, opt);
					args.Add (list.GetCall (opt));
					continue;
				}

				Parameters.Add (new MethodParameterWriter (name, new TypeReferenceWriter (function.DelegateType)));
				if (function.FunInterface != null) {
					var adapter = function.FunInterface;
					references_obsolete_types |= SourceWriterExtensions.ReferencesObsoleteType (adapter.Method, opt);
					if (!opt.FunctionalInterfaces.TryGetValue (adapter.Interface, out var registered)) {
						registered = adapter;
						registered.Name = "Interface" + opt.FunctionalInterfaces.Count;
						opt.FunctionalInterfaces.Add (adapter.Interface, registered);
					}
					args.Add ($"({opt.GetOutputName (adapter.Interface.FullName)}) global::__FunctionalInterfaces.{registered.Name}.From ({name})");
					continue;
				}
				opt.KotlinFunctionArities.Add (function.Arity);

				var lambda_parameters = Enumerable.Range (0, function.Arity).Select (i => GetFreeName ($"__p{i}")).ToList ();
				var call_args = function.Parameters.Select ((t, i) => KotlinSuspendMethodWrapper.GetResult (t, lambda_parameters [i], opt, unitAsType: true).Convert).ToList ();
				var callback_token = GetFreeName ("__cancellationToken");
				if (asyncCallbacks && function.IsSuspend)
					call_args.Add (callback_token);
				var call = $"{name} ({string.Join (", ", call_args)})";
				if (asyncCallbacks && function.IsSuspend)
					call = $"await {call}.ConfigureAwait (false)";

				var result = GetFreeName ("__result");
				var to_java = KotlinSuspendMethodWrapper.GetResult (function.Return, result, opt).ToJava;
				string body;
				if (to_java == null)
					body = $"{{ {call}; return {KotlinFunctionsHelper.TypeName}.Unit; }}";
				else if (to_java == result)
					body = call;
				else
					body = $"{{ var {result} = {call}; return {to_java}; }}";

				if (asyncCallbacks && function.IsSuspend) {
					opt.UsesKotlinCoroutines = true;
					opt.UsesKotlinSuspendLambdas = true;
					var continuation = KotlinFunctionsHelper.GetTypeName (opt, "kotlin.coroutines.Continuation");
					body = $"{KotlinCoroutinesHelper.TypeName}.InvokeSuspend (global::Android.Runtime.Extensions.JavaCast<{continuation}> ({lambda_parameters.Last ()}), async {callback_token} => {body})";
				}

				// Cast to `IFunctionN`, so a `Java.Lang.Object` overload of the same method is not ambiguous.
				var function_type = KotlinFunctionsHelper.GetTypeName (opt, "kotlin.jvm.functions.Function" + function.Arity);
				args.Add ($"({function_type}) new {KotlinFunctionsHelper.TypeName}.Function{function.Arity} (({string.Join (", ", lambda_parameters)}) => {body})");
			}

			if (is_async) {
				var result = KotlinSuspendMethodWrapper.GetResult (method.KotlinSuspendReturnType, "", opt);
				ReturnType = new TypeReferenceWriter (result.Type == null ? "global::System.Threading.Tasks.Task" : $"global::System.Threading.Tasks.Task<{result.Type}>");
				Parameters.Add (new MethodParameterWriter (token, new TypeReferenceWriter ("global::System.Threading.CancellationToken")) { DefaultValue = "default" });
				args.Add (token);
			} else {
				ReturnType = new TypeReferenceWriter (opt.GetTypeReferenceName (method.RetVal));
			}

			var target = selfType != null ? $"{self}.{Name}" :
				method.IsStatic ? $"{opt.GetOutputName (method.DeclaringType.FullName)}.{Name}" :
				$"this.{Name}";
			var invoke = $"{target} ({string.Join (", ", args)});";
			Body.Add (ReturnType.Name == "void" && ReturnType.Namespace == null ? invoke : "return " + invoke);

			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (method.DeclaringType, opt) &&
				references_obsolete_types;
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
		}

		sealed class Function
		{
			public string DelegateType;
			// Number of `IFunctionN.Invoke` parameters; a `suspend` lambda has an extra `Continuation` parameter.
			public int Arity;
			public string [] Parameters;
			public string Return;
			public bool IsSuspend;
			public FunctionalInterfaceAdapter FunInterface;
		}

		// Parses `Parameter.KotlinFunctionType`, e.g. `(kotlin/Int, kotlin/String?) -> kotlin/Unit` or `suspend (kotlin/Long) -> kotlin/Boolean`.
		// Keep the synchronous delegate; the async delegate adds a token to separate the lambda arities.
		static Function GetFunction (Parameter p, CodeGenerationOptions opt, bool asyncCallbacks)
		{
			if (FunctionalInterfaceAdapter.Create (p, opt) is { } adapter)
				return new Function { DelegateType = adapter.DelegateType, FunInterface = adapter };

			const string suspend = "suspend ";
			const string arrow = ") -> ";

			var type = p.KotlinFunctionType;
			if (type == null)
				return null;

			var is_suspend = type.StartsWith (suspend, StringComparison.Ordinal);
			if (is_suspend)
				type = type.Substring (suspend.Length);

			var index = type.IndexOf (arrow, StringComparison.Ordinal);
			if (!type.StartsWith ("(", StringComparison.Ordinal) || index < 0)
				return null;

			var list = type.Substring (1, index - 1);
			var parameters = list.Length == 0 ? Array.Empty<string> () : list.Split (", ");
			var arity = parameters.Length + (is_suspend ? 1 : 0);
			if (arity > MaxArity || !KotlinFunctionsHelper.IsSupported (opt, arity))
				return null;

			var types = parameters.Select (t => KotlinSuspendMethodWrapper.GetResult (t, "", opt, unitAsType: true).Type).ToList ();
			if (types.Any (t => t == null))
				return null;

			var return_type = type.Substring (index + arrow.Length);
			var result = KotlinSuspendMethodWrapper.GetResult (return_type, "", opt).Type;
			if (asyncCallbacks && is_suspend) {
				types.Add ("global::System.Threading.CancellationToken");
				result = result == null ? "global::System.Threading.Tasks.Task" : $"global::System.Threading.Tasks.Task<{result}>";
			}
			var delegate_type = result == null
				? "global::System.Action" + (types.Count > 0 ? $"<{string.Join (", ", types)}>" : "")
				: $"global::System.Func<{string.Join (", ", types.Append (result))}>";

			return new Function {
				DelegateType = delegate_type,
				Arity = arity,
				Parameters = parameters,
				Return = return_type,
				IsSuspend = is_suspend,
			};
		}
	}
}
