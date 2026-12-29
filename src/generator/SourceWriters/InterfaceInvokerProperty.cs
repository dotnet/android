using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	public class InterfaceInvokerProperty : PropertyWriter
	{
		readonly MethodCallback getter_callback;
		readonly MethodCallback setter_callback;
		readonly CodeGenerationOptions opt;

		public InterfaceInvokerProperty (InterfaceGen iface, Property property, CodeGenerationOptions opt, string explicitInterfaceImplementation = null, bool emitSetterCallback = true)
		{
			this.opt = opt;

			Name = property.AdjustedName;
			PropertyType = new TypeReferenceWriter (opt.GetTypeReferenceName (property));

			ExplicitInterfaceImplementation = explicitInterfaceImplementation;
			if (string.IsNullOrEmpty (explicitInterfaceImplementation)) {
				IsPublic = true;
				if (GenBase.RequiresNewForJavaObject (Name, null, opt))
					IsShadow = true;
			}

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, property.Getter, opt);
			SourceWriterExtensions.AddAllowNull (Attributes, property, opt);

			HasGet = property.Getter != null;

			if (property.Getter != null) {
				HasGet = true;
				if (string.IsNullOrEmpty (explicitInterfaceImplementation))
					getter_callback = new MethodCallback (iface, property.Getter, opt, property.AdjustedName, false, iface.FullName + "Invoker", GetDispatchInterface (iface, property.Getter));
			}

			if (property.Setter != null) {
				HasSet = true;
				SourceWriterExtensions.AddSupportedOSPlatform (SetterAttributes, property.Setter, opt);
				if (emitSetterCallback)
					setter_callback = new MethodCallback (iface, property.Setter, opt, property.AdjustedName, false, iface.FullName + "Invoker", GetDispatchInterface (iface, property.Setter));
			}

			if (HasGet) {
				SourceWriterExtensions.AddMethodBody (GetBody, property.Getter, opt, $"_members_{property.Getter.DeclaringType.JavaFullNameId}");
			}
			if (HasSet) {
				var pname = property.Setter.Parameters [0].Name;
				property.Setter.Parameters [0].Name = "value";
				SourceWriterExtensions.AddMethodBody (SetBody, property.Setter, opt, $"_members_{property.Setter.DeclaringType.JavaFullNameId}");
				property.Setter.Parameters [0].Name = pname;
			}
		}

		string GetDispatchInterface (InterfaceGen invokerInterface, Method method)
		{
			if (!string.IsNullOrEmpty (ExplicitInterfaceImplementation))
				return ExplicitInterfaceImplementation;

			if (method.DeclaringType is InterfaceGen iface && iface.RawVisibility == "public" && iface.FullName != invokerInterface.FullName)
				return opt.GetOutputName (iface.FullName);

			return null;
		}

		public override void Write (CodeWriter writer)
		{
			getter_callback?.Write (writer);
			setter_callback?.Write (writer);

			base.Write (writer);
		}
	}
}
