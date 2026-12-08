using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class KotlinOperatorTests : ClassFileFixture
	{
		[TestMethod]
		public void Fixup_SetsKotlinOperator ()
		{
			var klass = LoadClassFile ("OperatorVector.class");
			var extensions = LoadClassFile ("OperatorsKt.class");
			KotlinFixups.Fixup (new List<ClassFile> { klass, extensions });

			foreach (var name in new [] { "plus", "minus", "times", "div", "rem", "unaryMinus", "not", "compareTo", "get", "set" }) {
				var method = klass.Methods.Single (m => m.Name == name && !m.AccessFlags.HasFlag (MethodAccessFlags.Synthetic));
				Assert.AreEqual (name, method.KotlinOperator, name);
			}

			Assert.IsNull (klass.Methods.Single (m => m.Name == "inc").KotlinOperator);
			Assert.IsNull (extensions.Methods.Single (m => m.Name == "times").KotlinOperator);

			var xml = new XmlClassDeclarationBuilder (klass).ToXElement ();
			Assert.AreEqual ("plus", xml.Elements ("method").Single (m => (string) m.Attribute ("name") == "plus").Attribute ("kotlin-operator")?.Value);
		}
	}
}
