using System.Linq;
using System.Xml.Linq;

using Xamarin.Android.Tools.Bytecode;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class DeprecatedForRemovalTests : ClassFileFixture
	{
		[TestMethod]
		public void DeprecatedValues ()
		{
			var xml = new XmlClassDeclarationBuilder (LoadClassFile ("DeprecatedForRemoval.class")).ToXElement ();

			string Deprecated (string element, string name) =>
				xml.Elements (element).Single (e => e.Attribute ("name")?.Value == name).Attribute ("deprecated")?.Value;

			Assert.AreEqual ("This API will be removed in a future version.", xml.Attribute ("deprecated")?.Value);
			Assert.AreEqual ("This API is deprecated since 2.0 and will be removed in a future version.", Deprecated ("field", "removedField"));
			Assert.AreEqual ("deprecated", Deprecated ("method", "plain"));
			Assert.AreEqual ("deprecated", Deprecated ("method", "since"));
			Assert.AreEqual ("deprecated", Deprecated ("method", "notForRemoval"));
			Assert.AreEqual ("This API will be removed in a future version.", Deprecated ("method", "forRemoval"));
			Assert.AreEqual ("This API is deprecated since 2.0 and will be removed in a future version.", Deprecated ("method", "forRemovalSince"));
		}

		[TestMethod]
		public void ForRemovalWithoutDeprecatedAttribute ()
		{
			// Shrinkers can remove the optional class-file `Deprecated` attribute and keep the annotation.
			var c = LoadClassFile ("DeprecatedForRemoval.class");
			foreach (var m in c.Methods)
				m.Attributes.Remove (m.Attributes.Get<DeprecatedAttribute> ());
			var xml = new XmlClassDeclarationBuilder (c).ToXElement ();

			string Deprecated (string name) =>
				xml.Elements ("method").Single (e => e.Attribute ("name")?.Value == name).Attribute ("deprecated")?.Value;

			Assert.AreEqual ("This API will be removed in a future version.", Deprecated ("forRemoval"));
			Assert.AreEqual ("not deprecated", Deprecated ("plain"));
		}
	}
}
