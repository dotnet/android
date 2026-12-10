#nullable enable

using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class JavaOptionalTests : ClassFileFixture
	{
		[TestMethod]
		public void PreservesOptionalElementType ()
		{
			var classPath = new ClassPath ();
			classPath.Add (LoadClassFile ("JavaOptionals.class"));
			using var writer = new StringWriter ();
			classPath.SaveXmlDescription (writer);
			var methods = XDocument.Parse (writer.ToString ()).Descendants ("method").ToArray ();
			Assert.AreEqual ("java.util.Optional<java.lang.String>", methods.Single (m => (string?) m.Attribute ("name") == "name").Attribute ("return")?.Value);
			Assert.AreEqual ("java.util.OptionalInt", methods.Single (m => (string?) m.Attribute ("name") == "count").Attribute ("return")?.Value);
		}
	}
}
