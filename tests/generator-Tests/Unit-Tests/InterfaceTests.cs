using System;
using System.Collections.Generic;
using MonoDroid.Generation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClassAttribute]
	public class InterfaceTests
	{
#nullable enable
		[TestMethod]
		[DataRow (true)]
		[DataRow (false)]
		public void FixupAccessModifiersChecksAllBaseInterfaces (bool publicFirst)
		{
			var options = new CodeGenerationOptions ();
			var publicBase = SupportTypeBuilder.CreateEmptyInterface ("My.Test.PublicBase");
			var hiddenBase = SupportTypeBuilder.CreateEmptyInterface ("My.Test.HiddenBase");
			hiddenBase.Visibility = "";
			hiddenBase.Methods.Add (SupportTypeBuilder.CreateMethod (hiddenBase, "HiddenMethod", options));
			options.SymbolTable.AddType (publicBase);
			options.SymbolTable.AddType (hiddenBase);
			var iface = SupportTypeBuilder.CreateEmptyInterface ("My.Test.Derived");
			iface.AddImplementedInterface (publicFirst ? publicBase.JavaName : hiddenBase.JavaName);
			iface.AddImplementedInterface (publicFirst ? hiddenBase.JavaName : publicBase.JavaName);

			iface.FixupAccessModifiers (options);

			Assert.AreEqual (1, iface.Methods.Count);
			Assert.AreEqual ("HiddenMethod", iface.Methods [0].Name);
		}
#nullable restore

		[TestMethodAttribute]
		public void ValidateInterfaceMethods ()
		{
			var options = new CodeGenerationOptions { SupportDefaultInterfaceMethods = true };
			var iface = SupportTypeBuilder.CreateEmptyInterface ("My.Test.Interface");

			iface.Methods.Add (SupportTypeBuilder.CreateMethod (iface, "DoAbstractThing", options));
			iface.Methods.Add (SupportTypeBuilder.CreateMethod (iface, "DoDefaultThing", options).SetDefaultInterfaceMethod ());

			// The interface should be valid
			Assert.IsTrue (iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()));

			Assert.AreEqual (2, iface.Methods.Count);
		}

		[TestMethodAttribute]
		public void ValidateInvalidDefaultInterfaceMethods ()
		{
			var options = new CodeGenerationOptions { SupportDefaultInterfaceMethods = true };
			var iface = SupportTypeBuilder.CreateEmptyInterface ("My.Test.Interface");

			iface.Methods.Add (SupportTypeBuilder.CreateMethod (iface, "DoAbstractThing", options));
			iface.Methods.Add (SupportTypeBuilder.CreateMethod (iface, "DoDefaultThing", options, "potato").SetDefaultInterfaceMethod ());

			// The interface should still be valid despite the default method being invalid
			Assert.IsTrue (iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()));

			// The invalid default method should be removed, leaving just the valid abstract method
			Assert.AreEqual (1, iface.Methods.Count);
		}

		[TestMethodAttribute]
		public void ValidateInvalidAbstractInterfaceMethods ()
		{
			var options = new CodeGenerationOptions { SupportDefaultInterfaceMethods = true };
			var iface = SupportTypeBuilder.CreateEmptyInterface ("My.Test.Interface");

			iface.Methods.Add (SupportTypeBuilder.CreateMethod (iface, "DoAbstractThing", options, "potato"));
			iface.Methods.Add (SupportTypeBuilder.CreateMethod (iface, "DoDefaultThing", options).SetDefaultInterfaceMethod ());

			// The interface should be invalid because an abstract method is invalid
			Assert.IsFalse (iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()));

			// The invalid abstract method should be removed, leaving just the valid default method
			Assert.AreEqual (1, iface.Methods.Count);
		}
	}
}
