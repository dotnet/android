#nullable enable

using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class KotlinFunInterfaceTests : ClassFileFixture
	{
		[TestMethod]
		public void ExportsFunInterfaceFlag ()
		{
			var sam = LoadClassFile ("SamAction.class");
			var ordinary = LoadClassFile ("OrdinarySam.class");
			KotlinFixups.Fixup (new List<ClassFile> { sam, ordinary });

			Assert.IsTrue (sam.IsKotlinFunInterface);
			Assert.IsFalse (ordinary.IsKotlinFunInterface);
			Assert.AreEqual ("true", new XmlClassDeclarationBuilder (sam).ToXElement ().Attribute ("kotlin-fun-interface")?.Value);
			Assert.IsNull (new XmlClassDeclarationBuilder (ordinary).ToXElement ().Attribute ("kotlin-fun-interface"));
		}
	}
}
