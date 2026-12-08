#nullable enable

using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	internal sealed class KotlinFunInterfaceAdapter
	{
		public InterfaceGen Interface { get; }
		public Method Method { get; }
		public string DelegateType { get; }
		public string Name { get; set; } = "";

		KotlinFunInterfaceAdapter (InterfaceGen iface, Method method, string delegateType)
		{
			Interface = iface;
			Method = method;
			DelegateType = delegateType;
		}

		public static KotlinFunInterfaceAdapter? Create (Parameter parameter, CodeGenerationOptions opt)
		{
			if (!parameter.NotNull || parameter.Symbol is not InterfaceGen iface || !iface.IsKotlinFunInterface ||
				iface.IsGeneric || iface.Interfaces.Count != 0 || iface.Properties.Count != 0)
				return null;

			var methods = iface.Methods.Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod).ToList ();
			if (methods.Count != 1)
				return null;

			var method = methods [0];
			if (!method.IsValid || method.IsGeneric || method.KotlinSuspendReturnType != null || method.Parameters.Count > 16)
				return null;

			var types = method.Parameters.Select (p => opt.GetTypeReferenceName (p).Replace ("params ", "")).ToList ();
			var result = opt.GetTypeReferenceName (method.RetVal);
			var delegate_type = result == "void"
				? "global::System.Action" + (types.Count > 0 ? $"<{string.Join (", ", types)}>" : "")
				: $"global::System.Func<{string.Join (", ", types.Append (result))}>";
			return new KotlinFunInterfaceAdapter (iface, method, delegate_type);
		}

		public static void Generate (CodeGenerationOptions opt, GenerationInfo genInfo)
		{
			using var stream = genInfo.OpenStream (opt.GetFileName ("__KotlinFunInterfaces__"));
			stream.WriteLine ("// Generated for Kotlin fun interface parameters.");
			stream.WriteLine (opt.SupportNullableReferenceTypes ? "#nullable enable" : "#nullable disable");
			stream.WriteLine ("static class __KotlinFunInterfaces");
			stream.WriteLine ("{");
			using (var writer = new CodeWriter (stream)) {
				writer.Indent ();
				foreach (var adapter in opt.KotlinFunInterfaces.Values) {
					var suppress_obsolete = SourceWriterExtensions.IsTypeObsolete (adapter.Interface, opt) ||
						SourceWriterExtensions.ReferencesObsoleteType (adapter.Method, opt);
					if (suppress_obsolete)
						writer.WriteLineNoIndent ("#pragma warning disable 0618");
					writer.WriteLine ($"internal sealed class {adapter.Name} : global::Java.Lang.Object, {opt.GetOutputName (adapter.Interface.FullName)}");
					writer.WriteLine ("{");
					writer.Indent ();
					writer.WriteLine ($"readonly {adapter.DelegateType} invoke;");
					writer.WriteLine ($"public {adapter.Name} ({adapter.DelegateType} invoke) => this.invoke = invoke;");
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
