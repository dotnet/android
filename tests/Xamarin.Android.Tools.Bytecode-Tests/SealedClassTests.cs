using System.Linq;

using Xamarin.Android.Tools.Bytecode;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Tools.BytecodeTests {

	[TestClass]
	public class SealedClassTests : ClassFileFixture {

		[TestMethod]
		public void PermittedSubclasses ()
		{
			var shape   = LoadClassFile ("SealedShape.class");
			var permits = shape.Attributes.Get<PermittedSubclassesAttribute> ();
			Assert.IsNotNull (permits);
			Assert.AreEqual (
					"com/xamarin/SealedShape$Circle, com/xamarin/SealedShape$Square",
					string.Join (", ", permits.Classes.Select (c => c.Name.Value)));

			Assert.AreEqual ("true", (string) new XmlClassDeclarationBuilder (shape).ToXElement ().Attribute ("sealed"));

			var circle  = LoadClassFile ("SealedShape$Circle.class");
			Assert.IsNull (new XmlClassDeclarationBuilder (circle).ToXElement ().Attribute ("sealed"));
		}
	}
}
