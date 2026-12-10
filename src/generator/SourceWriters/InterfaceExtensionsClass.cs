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
		public InterfaceExtensionsClass (InterfaceGen iface, string declaringTypeName, CodeGenerationOptions opt)
		{
			Name = $"{declaringTypeName}{iface.Name}Extensions";

			IsPublic = true;
			IsStatic = true;
			IsPartial = true;

			SourceWriterExtensions.AddObsolete (Attributes, iface.DeprecatedComment, opt, iface.IsDeprecated, deprecatedSince: iface.DeprecatedSince);

			foreach (var method in iface.Methods.Where (m => !m.IsStatic)) {
				if (method.CanHaveStringOverload) {
					// TODO: Don't allow obsolete here to match old generator.
					// Probably should allow this in the future.
					// Keep error-level obsolete, because the overload calls the obsolete method (CS0619).
					var deprecated = method.Deprecated;
					if (!method.IsDeprecatedError)
						method.Deprecated = null;
					Methods.Add (new BoundMethodExtensionStringOverload (method, opt, iface.FullName));
					method.Deprecated = deprecated;
				}

				if (method.Asyncify)
					Methods.Add (new MethodExtensionAsyncWrapper (method, opt, iface.FullName));

				if (KotlinSuspendMethodWrapper.ShouldGenerate (method, iface, opt))
					Methods.Add (new KotlinSuspendMethodWrapper (method, opt, iface.FullName));

				if (EnumerableMethodWrapper.ShouldGenerate (method, iface, opt))
					Methods.Add (new EnumerableMethodWrapper (method, opt, iface.FullName, ownerType: iface));

				foreach (var overload in KotlinFunctionOverload.CreateOverloads (method, iface, opt, iface.FullName))
					Methods.Add (overload);
			}

			foreach (var prop in iface.Properties.Where (p => !p.Getter.IsStatic)) {
				if (EnumerableMethodWrapper.ShouldGenerate (prop.Getter, iface, opt, prop))
					Methods.Add (new EnumerableMethodWrapper (prop.Getter, opt, iface.FullName, prop, iface));
			}
		}

		public bool ShouldGenerate => Methods.Any ();
	}
}
