using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class InterfaceExtensionsClass : ClassWriter
	{
		internal static string GetName (InterfaceGen iface, string declaringTypeName) => $"{declaringTypeName}{iface.Name}Extensions";

		public InterfaceExtensionsClass (InterfaceGen iface, string declaringTypeName, CodeGenerationOptions opt)
		{
			Name = GetName (iface, declaringTypeName);

			IsPublic = true;
			IsStatic = true;
			IsPartial = true;

			SourceWriterExtensions.AddObsolete (Attributes, iface.DeprecatedComment, opt, iface.IsDeprecated, deprecatedSince: iface.DeprecatedSince);

			var self_type = opt.GetOutputName (iface.FullName);

			foreach (var method in iface.Methods.Where (m => !m.IsStatic)) {
				if (method.CanHaveStringOverload) {
					// TODO: Don't allow obsolete here to match old generator.
					// Probably should allow this in the future.
					// Keep error-level obsolete, because the overload calls the obsolete method (CS0619).
					var deprecated = method.Deprecated;
					if (!method.IsDeprecatedError)
						method.Deprecated = null;
					Methods.Add (new BoundMethodExtensionStringOverload (method, opt, self_type));
					method.Deprecated = deprecated;
				}

				if (method.Asyncify)
					Methods.Add (new MethodExtensionAsyncWrapper (method, opt, self_type));

				if (KotlinSuspendMethodWrapper.ShouldGenerate (method, iface, opt))
					Methods.Add (new KotlinSuspendMethodWrapper (method, opt, self_type));

				if (JavaFutureMethodWrapper.IsPubliclyVisible (iface) && AsyncEnumerableMethodWrapper.ShouldGenerate (method, iface, opt))
					Methods.Add (new AsyncEnumerableMethodWrapper (method, opt, self_type, ownerType: iface));
				if (JavaFutureMethodWrapper.IsPubliclyVisible (iface) && JavaOptionalMethodWrapper.ShouldGenerate (method, iface, opt, Name) &&
						!JavaOptionalMethodWrapper.HasKotlinExtensionFacade (iface, declaringTypeName, opt))
					Methods.Add (new JavaOptionalMethodWrapper (method, iface, opt, self_type));

				if (JavaFutureMethodWrapper.IsPubliclyVisible (iface) && JavaFutureMethodWrapper.ShouldGenerate (method, iface, opt))
					Methods.Add (new JavaFutureMethodWrapper (method, opt, self_type, ownerType: iface));

				foreach (var overload in KotlinFunctionOverload.CreateOverloads (method, iface, opt, self_type))
					Methods.Add (overload);
			}

			foreach (var prop in iface.Properties.Where (p => !p.Getter.IsStatic)) {
				if (JavaFutureMethodWrapper.IsPubliclyVisible (iface) && AsyncEnumerableMethodWrapper.ShouldGenerate (prop.Getter, iface, opt, prop))
					Methods.Add (new AsyncEnumerableMethodWrapper (prop.Getter, opt, self_type, prop, iface));

				if (JavaFutureMethodWrapper.IsPubliclyVisible (iface) && JavaFutureMethodWrapper.ShouldGenerate (prop.Getter, iface, opt, prop))
					Methods.Add (new JavaFutureMethodWrapper (prop.Getter, opt, self_type, prop, iface));
			}
		}

		public bool ShouldGenerate => Methods.Any ();
	}
}
