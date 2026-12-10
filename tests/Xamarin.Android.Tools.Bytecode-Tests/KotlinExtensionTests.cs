using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class KotlinExtensionTests : ClassFileFixture
	{
		[TestMethod]
		public void Fixup_SetsKotlinExtension ()
		{
			var klass = LoadClassFile ("ExtensionsKt.class");
			KotlinFixups.Fixup (new List<ClassFile> { klass });

			MethodInfo Get (string name) => klass.Methods.Single (m => m.Name == name || m.Name.StartsWith (name + "-"));

			foreach (var name in new [] { "bar", "describe", "lighten", "getLabel", "setLabel", "shadowed", "load" }) {
				var method = Get (name);
				Assert.IsTrue (method.KotlinExtension, name);
				Assert.AreEqual ("obj", method.GetParameters () [0].Name, name);
			}

			Assert.IsTrue (Get ("getLabel").KotlinReturnNotNull);
			Assert.AreEqual ("label", Get ("getLabel").KotlinExtensionProperty);
			Assert.AreEqual ("label", Get ("setLabel").KotlinExtensionProperty);
			Assert.IsNull (Get ("bar").KotlinExtensionProperty);
			Assert.IsTrue (Get ("setLabel").GetParameters () [1].KotlinNotNull);
			// A type parameter receiver cannot be a C# extension method on a non-generic class.
			Assert.IsFalse (Get ("generic").KotlinExtension);
			Assert.IsFalse (Get ("notExtension").KotlinExtension);
		}

		[TestMethod]
		public void Fixup_DoesNotTreatJvmFieldAsAnAccessor ()
		{
			var klass = LoadClassFile ("ExtensionsKt.class");
			KotlinFixups.Fixup (new List<ClassFile> { klass });

			var getter = klass.Methods.Single (m => m.Name == "getClash");
			Assert.IsFalse (getter.KotlinReturnNotNull);
		}
	}
}
