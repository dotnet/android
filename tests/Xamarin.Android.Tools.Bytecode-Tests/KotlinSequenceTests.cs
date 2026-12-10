#nullable enable

using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class KotlinSequenceTests : ClassFileFixture
	{
		[TestMethod]
		public void ExportsSequenceAndStreamElementTypes ()
		{
			var klass = LoadClassFile ("Sequences.class");
			KotlinFixups.Fixup (new List<ClassFile> { klass });

			string? ElementType (string name) => klass.Methods.Single (m => m.Name == name).KotlinSequenceElementType;

			Assert.AreEqual ("kotlin/String", ElementType ("getNames"));
			Assert.AreEqual ("kotlin/Int", ElementType ("numbers"));
			Assert.IsNull (ElementType ("maybeNumbers"));
			Assert.AreEqual ("kotlin/String?", ElementType ("lines"));

			var xml = new XmlClassDeclarationBuilder (klass).ToXElement ();
			Assert.AreEqual ("kotlin/Int", xml.Elements ("method").Single (m => m.Attribute ("name")?.Value == "numbers").Attribute ("kotlin-sequence-element-type")?.Value);
		}
	}
}
