using System.IO;
using System.Linq;
using System.Xml.Linq;

using Xamarin.Android.Tools.Bytecode;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Tools.BytecodeTests {

	// java/com/xamarin/JavaRecord.java: `public record JavaRecord (int x, String label) { }`
	[TestClass]
	public class JavaRecordTests : ClassFileFixture {

		[TestMethod]
		public void RecordAttribute ()
		{
			var c       = LoadClassFile ("JavaRecord.class");
			var record  = c.Attributes.Get<RecordAttribute> ();
			Assert.IsNotNull (record);
			Assert.AreEqual ("x:I, label:Ljava/lang/String;", string.Join (", ", record.Components.Select (r => $"{r.Name}:{r.Descriptor}")));
		}

		[TestMethod]
		public void RecordComponentsXml ()
		{
			var classPath = new ClassPath ();
			classPath.Add (LoadClassFile ("JavaRecord.class"));
			var sw = new StringWriter ();
			classPath.SaveXmlDescription (sw);

			var klass = XDocument.Parse (sw.ToString ()).Descendants ("class").Single ();
			Assert.AreEqual ("x,label", klass.Attribute ("record-components")?.Value);
		}
	}
}
