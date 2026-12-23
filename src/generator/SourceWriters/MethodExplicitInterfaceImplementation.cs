using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class MethodExplicitInterfaceImplementation : MethodWriter
	{
		readonly Method method;
		readonly CodeGenerationOptions opt;
		readonly bool invokeJavaMethod;

		public MethodExplicitInterfaceImplementation (GenBase iface, Method method, CodeGenerationOptions opt, bool invokeJavaMethod = false)
		{
			this.method = method;
			this.opt = opt;
			this.invokeJavaMethod = invokeJavaMethod;

			Name = method.AdjustedName;

			ReturnType = new TypeReferenceWriter (opt.GetTypeReferenceName (method.RetVal));
			ExplicitInterfaceImplementation = opt.GetOutputName (iface.FullName);

			SourceWriterExtensions.AddMethodCustomAttributes (Attributes, method);
			SourceWriterExtensions.AddObsoleteIfError (Attributes, method, opt);

			this.AddMethodParameters (method.Parameters, opt);

			if (invokeJavaMethod)
				SourceWriterExtensions.AddMethodBody (Body, method, opt);
		}

		protected override void WriteBody (CodeWriter writer)
		{
			if (invokeJavaMethod) {
				base.WriteBody (writer);
				return;
			}

			writer.WriteLine ($"return {Name} ({method.Parameters.GetCall (opt)})");
		}
	}
}
