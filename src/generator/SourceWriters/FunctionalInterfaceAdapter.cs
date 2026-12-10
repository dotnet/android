#nullable enable

using System;
using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	internal sealed class FunctionalInterfaceAdapter
	{
		public InterfaceGen Interface { get; }
		public Method Method { get; }
		public string DelegateType { get; }
		public string Name { get; set; } = "";

		FunctionalInterfaceAdapter (InterfaceGen iface, Method method, string delegateType)
		{
			Interface = iface;
			Method = method;
			DelegateType = delegateType;
		}

		public static FunctionalInterfaceAdapter? Create (Parameter parameter, CodeGenerationOptions opt)
		{
			// A `Callback<String>` parameter has a GenericSymbol; the delegate uses the erased interface method types.
			var symbol = parameter.Symbol is GenericSymbol generic ? generic.Gen : parameter.Symbol;
			// `*Listener` interfaces get C# events from `setOnXListener` methods instead.
			if (!parameter.NotNull || symbol is not InterfaceGen iface || !iface.IsFunctionalInterface || iface.Name.EndsWith ("Listener", StringComparison.Ordinal) || iface.Properties.Count != 0)
				return null;
			// The adapter's Java peer is in another package, so it can only implement a public interface.
			for (GenBase type = iface; type != null; type = type.DeclaringType)
				if (type.Visibility != "public")
					return null;
			// Mono.Android has its own `Action` overloads for `Runnable`, for example `Handler.Post (Action)`.
			// `Handler.RemoveCallbacks (Action)` only finds the runnables that those overloads create.
			if (iface.FullName == "Java.Lang.IRunnable")
				return null;

			var methods = iface.Methods.Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod && !IsObjectMethod (m)).ToList ();
			if (methods.Count != 1)
				return null;
			// The adapter's Java peer declares every instance method of the interface, including default methods.
			// A Kotlin name such as `accept-V5j3Lk8` (a value class parameter) is not a Java identifier.
			if (iface.Methods.Any (m => !m.IsStatic && m.JavaName.Contains ('-')))
				return null;

			var method = methods [0];
			// A generic interface is fine (`T` binds as `Java.Lang.Object`), but a generic method cannot be a lambda.
			if (!method.IsValid || method.GenericArguments?.Count > 0 || method.KotlinSuspendReturnType != null || method.Parameters.Count > 16)
				return null;

			var types = method.Parameters.Select (p => opt.GetTypeReferenceName (p).Replace ("params ", "")).ToList ();
			var result = opt.GetTypeReferenceName (method.RetVal);
			var delegate_type = result == "void"
				? "global::System.Action" + (types.Count > 0 ? $"<{string.Join (", ", types)}>" : "")
				: $"global::System.Func<{string.Join (", ", types.Append (result))}>";
			// Some referenced generic types, for example `IList<T>`, do not have a C# name here.
			if (delegate_type.Contains ('`'))
				return null;
			return new FunctionalInterfaceAdapter (iface, method, delegate_type);
		}

		// `Java.Lang.Object` implements the `equals`, `hashCode`, and `toString` methods that an interface can declare.
		static bool IsObjectMethod (Method m) =>
			(m.JavaName, m.Parameters.Count) is ("hashCode", 0) or ("toString", 0) ||
			(m.JavaName == "equals" && m.Parameters.Count == 1 && m.Parameters [0].JavaType == "java.lang.Object");

		public static void Generate (CodeGenerationOptions opt, GenerationInfo genInfo)
		{
			using var stream = genInfo.OpenStream (opt.GetFileName ("__FunctionalInterfaces__"));
			stream.WriteLine ("// Generated for Java functional interface and Kotlin fun interface parameters.");
			stream.WriteLine (opt.SupportNullableReferenceTypes ? "#nullable enable" : "#nullable disable");
			stream.WriteLine ("static class __FunctionalInterfaces");
			stream.WriteLine ("{");
			using (var writer = new CodeWriter (stream)) {
				writer.Indent ();
				foreach (var adapter in opt.FunctionalInterfaces.Values) {
					var suppress_obsolete = SourceWriterExtensions.IsTypeObsolete (adapter.Interface, opt) ||
						SourceWriterExtensions.ReferencesObsoleteType (adapter.Method, opt);
					if (suppress_obsolete)
						writer.WriteLineNoIndent ("#pragma warning disable 0618");
					writer.WriteLine ($"internal sealed class {adapter.Name} : global::Java.Lang.Object, {opt.GetOutputName (adapter.Interface.FullName)}");
					writer.WriteLine ("{");
					writer.Indent ();
					// The same delegate gets the same Java object, so `RemoveListener (handler)` finds what `AddListener (handler)` added.
					writer.WriteLine ($"static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<{adapter.DelegateType}, {adapter.Name}> instances = new global::System.Runtime.CompilerServices.ConditionalWeakTable<{adapter.DelegateType}, {adapter.Name}> ();");
					writer.WriteLine ($"readonly {adapter.DelegateType} invoke;");
					writer.WriteLine ($"{adapter.Name} ({adapter.DelegateType} invoke) => this.invoke = invoke;");
					writer.WriteLine ($"public static {adapter.Name} From ({adapter.DelegateType} invoke)");
					writer.WriteLine ("{");
					writer.Indent ();
					// Do not return a disposed adapter: Java code can return it, and C# code can dispose it.
					// The lock makes sure that all callers get the same replacement.
					writer.WriteLine ("lock (instances) {");
					writer.Indent ();
					writer.WriteLine ("if (!instances.TryGetValue (invoke, out var adapter) || !adapter.PeerReference.IsValid)");
					writer.WriteLine ($"\tinstances.AddOrUpdate (invoke, adapter = new {adapter.Name} (invoke));");
					writer.WriteLine ("return adapter;");
					writer.Unindent ();
					writer.WriteLine ("}");
					writer.Unindent ();
					writer.WriteLine ("}");
					var method = new MethodWriter {
						Name = adapter.Method.AdjustedName,
						ExplicitInterfaceImplementation = opt.GetOutputName (adapter.Interface.FullName),
						ReturnType = new TypeReferenceWriter (opt.GetTypeReferenceName (adapter.Method.RetVal)),
					};
					method.AddMethodParameters (adapter.Method.Parameters, opt);
					var args = string.Join (", ", adapter.Method.Parameters.Select (p => opt.GetSafeIdentifier (p.Name)));
					method.Body.Add ((method.ReturnType.Name == "void" ? "" : "return ") + $"this.invoke ({args});");
					method.Write (writer);
					writer.Unindent ();
					writer.WriteLine ("}");
					if (suppress_obsolete)
						writer.WriteLineNoIndent ("#pragma warning restore 0618");
				}
				writer.Unindent ();
				writer.WriteLine ("}");
			}
		}
	}
}
