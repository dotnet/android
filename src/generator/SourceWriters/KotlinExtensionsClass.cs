using System.Collections.Generic;
using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Exposes static Kotlin extension functions (e.g. `fun Foo.bar()`, bound as
	// `FooKt.Bar (Foo obj)`) as C# extension methods, so callers can write `foo.Bar ()`.
	// C# extension methods must be in a non-generic static class, and `FooKt` is a
	// Java.Lang.Object subclass, so they go in a sibling `FooKtExtensions` class.
	public class KotlinExtensionsClass : ClassWriter
	{
		public static bool ShouldGenerate (ClassGen klass) =>
			!klass.IsGeneric && klass.Visibility == "public" && GetMethods (klass).Any ();

		static IEnumerable<Method> GetMethods (ClassGen klass) =>
			klass.Methods.Where (m => m.IsKotlinExtension && m.IsStatic && m.IsValid && m.Visibility == "public" && m.Parameters.Count > 0);

		public KotlinExtensionsClass (ClassGen klass, CodeGenerationOptions opt)
		{
			Name = GetExtensionsClassName (klass, opt);

			IsPublic = true;
			IsStatic = true;
			IsPartial = true;

			SourceWriterExtensions.AddObsolete (Attributes, klass.DeprecatedComment, opt, forceDeprecate: klass.IsDeprecated, deprecatedSince: klass.DeprecatedSince);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, klass.AnnotatedVisibility, true, opt);
			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, klass, opt);

			var owner = opt.GetOutputName (klass.FullName);
			foreach (var method in GetMethods (klass)) {
				Methods.Add (new ExtensionMethod (klass, method, owner, opt));

				if (KotlinSuspendMethodWrapper.ShouldGenerate (method, klass, opt))
					Methods.Add (new KotlinSuspendMethodWrapper (method, opt, staticOwner: owner));
			}

			static string GetExtensionsClassName (ClassGen klass, CodeGenerationOptions opt)
			{
				var name = klass.Name + "Extensions";
				int suffix = 2;
				string GetJavaName (string typeName) => string.IsNullOrEmpty (klass.PackageName) ? typeName : $"{klass.PackageName}.{typeName}";
				while (opt.SymbolTable.Lookup (GetJavaName (name)) != null)
					name = $"{klass.Name}Extensions{suffix++}";
				return name;
			}
		}

		class ExtensionMethod : MethodWriter
		{
			readonly bool suppress_obsolete_warning;

			public ExtensionMethod (ClassGen klass, Method method, string owner, CodeGenerationOptions opt)
			{
				Name = method.AdjustedName;
				IsPublic = true;
				IsStatic = true;
				ReturnType = new TypeReferenceWriter (opt.GetTypeReferenceName (method.RetVal));

				SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);
				SourceWriterExtensions.AddObsolete (Attributes, method.Deprecated, opt, deprecatedSince: method.DeprecatedSince);
				SourceWriterExtensions.AddRestrictToWarning (Attributes, method.AnnotatedVisibility, false, opt);

				this.AddMethodParameters (method.Parameters, opt);
				Parameters [0].IsExtension = true;

				var call = $"{owner}.{method.AdjustedName} ({method.Parameters.GetCall (opt)});";
				Body.Add (method.IsVoid ? call : "return " + call);

				suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (klass, opt) &&
					SourceWriterExtensions.ReferencesObsoleteType (method, opt);
			}

			public override void Write (CodeWriter writer)
			{
				SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
			}
		}
	}
}
