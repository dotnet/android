using System;
using System.IO;
using System.Linq;
using System.Xml;
using Java.Interop.Tools.JavaTypeSystem.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Java.Interop.Tools.JavaTypeSystem.Tests
{
	[TestClass]
	public class JavaTypeModelsTests
	{
		static JavaTypeCollection api;
		
		[ClassInitialize]
		public static void SetupFixture (TestContext context)
		{
			api = JavaApiTestHelper.GetLoadedApi ();
		}
		
		[TestMethod]
		public void TestToString ()
		{
			var pkg = api.Packages["android.database"];
			Assert.AreEqual ("[Package] android.database", pkg.ToString ());

			var kls = pkg.Types.First (t => t.FullName == "android.database.ContentObservable");
			Assert.AreEqual ("[Class] android.database.ContentObservable", kls.ToString ());
		}

		[TestMethod]
		public void AnnotatedVisibility ()
		{
			// Ensure the 'annotated-visibility' attribute gets passed through
			using var sw = new StringWriter ();

			using (var xml = XmlWriter.Create (sw))
				JavaXmlApiExporter.Save (api, xml);

			var doc = new XmlDocument { XmlResolver = null };
			using var sreader = new StringReader (sw.ToString ());
			using var reader = XmlReader.Create (sreader, new XmlReaderSettings { XmlResolver = null });
			doc.Load (reader);

			var annotated_class = doc.SelectSingleNode ("/api/package/class[@name='StateListAnimator']");
			Assert.AreEqual ("TESTS", annotated_class.Attributes ["annotated-visibility"].InnerText);

			var annotated_ctor = annotated_class ["constructor"];
			Assert.AreEqual ("TESTS", annotated_ctor.Attributes ["annotated-visibility"].InnerText);

			var annotated_method = annotated_class ["method"];
			Assert.AreEqual ("TESTS", annotated_method.Attributes ["annotated-visibility"].InnerText);

			var annotated_interface = doc.SelectSingleNode ("/api/package/interface[@name='DrmStore.ConstraintsColumns']");
			Assert.AreEqual ("TESTS", annotated_interface.Attributes ["annotated-visibility"].InnerText);

			var annotated_field = annotated_interface ["field"];
			Assert.AreEqual ("TESTS", annotated_field.Attributes ["annotated-visibility"].InnerText);
		}

		[TestMethod]
		public void SealedInterfaceAttribute ()
		{
			var xml = "<api api-source='class-parse'><package name='test' jni-name='test'>" +
				"<interface abstract='true' deprecated='not deprecated' final='false' name='Sealed' static='false' visibility='public' sealed='true' />" +
				"</package></api>";
			var types = JavaXmlApiImporter.ParseString (xml);
			using var sw = new StringWriter ();
			using (var writer = XmlWriter.Create (sw))
				JavaXmlApiExporter.Save (types, writer);

			var doc = new XmlDocument { XmlResolver = null };
			doc.LoadXml (sw.ToString ());
			var iface = doc.SelectSingleNode ("/api/package/interface[@name='Sealed']");

			Assert.AreEqual ("true", iface.Attributes ["sealed"].InnerText);
		}
	}
}
