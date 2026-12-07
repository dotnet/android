#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class KotlinAnnotationTests : ClassFileFixture
	{
		static readonly Dictionary<string, string> Markers = new () { ["xat/bytecode/tests/ExperimentalWidgetApi"] = "This API is experimental." };

		XElement ToXElement (string classFile)
		{
			var klass = LoadClassFile (classFile);
			KotlinFixups.Fixup (new List<ClassFile> { klass });
			return new XmlClassDeclarationBuilder (klass) { OptInMarkers = Markers }.ToXElement ();
		}

		[TestMethod]
		public void KotlinDeprecated ()
		{
			var xml = ToXElement ("DeprecatedMembers.class");
			XElement Method (string name) => xml.Elements ("method").Single (m => (string?) m.Attribute ("name") == name);

			Assert.AreEqual ("Use newWarning", (string?) Method ("deprecatedWarning").Attribute ("deprecated"));
			Assert.IsNull (Method ("deprecatedWarning").Attribute ("kotlin-deprecated-level"));

			Assert.AreEqual ("Use newError", (string?) Method ("deprecatedError").Attribute ("deprecated"));
			Assert.AreEqual ("ERROR", (string?) Method ("deprecatedError").Attribute ("kotlin-deprecated-level"));

			// Property annotations are on the synthetic `get<Name>$annotations` method.
			foreach (var accessor in new [] { "getDeprecatedProperty", "setDeprecatedProperty" }) {
				Assert.AreEqual ("Use newProperty", (string?) Method (accessor).Attribute ("deprecated"), accessor);
				Assert.AreEqual ("ERROR", (string?) Method (accessor).Attribute ("kotlin-deprecated-level"), accessor);
			}

			// HIDDEN members are synthetic, so the binding drops them.
			Assert.AreEqual ("HIDDEN", (string?) Method ("deprecatedHidden").Attribute ("kotlin-deprecated-level"));
			Assert.AreEqual ("true", (string?) Method ("deprecatedHidden").Attribute ("synthetic"));
		}

		[TestMethod]
		public void KotlinOptIn ()
		{
			var xml = ToXElement ("DeprecatedMembers.class");
			string? OptIn (string name) => (string?) xml.Elements ("method").Single (m => (string?) m.Attribute ("name") == name).Attribute ("kotlin-opt-in");

			Assert.AreEqual ("xat.bytecode.tests.ExperimentalWidgetApi", OptIn ("experimental"));
			Assert.AreEqual ("This API is experimental.", (string?) xml.Elements ("method").Single (m => (string?) m.Attribute ("name") == "experimental").Attribute ("kotlin-opt-in-message"));
			Assert.AreEqual ("xat.bytecode.tests.ExperimentalWidgetApi", OptIn ("getExperimentalProperty"));
			Assert.AreEqual ("xat.bytecode.tests.ExperimentalWidgetApi", OptIn ("setExperimentalProperty"));
			Assert.IsNull (OptIn ("deprecatedWarning"));

			Assert.AreEqual ("xat.bytecode.tests.ExperimentalWidgetApi", (string?) ToXElement ("ExperimentalWidget.class").Attribute ("kotlin-opt-in"));
		}

		[TestMethod]
		public void GetOptInMarkers ()
		{
			var classPath = new ClassPath ();
			classPath.Add (LoadClassFile ("ExperimentalWidgetApi.class"));
			classPath.Add (LoadClassFile ("ExperimentalWidget.class"));
			var marker = classPath.GetOptInMarkers ().Single ();
			Assert.AreEqual ("xat/bytecode/tests/ExperimentalWidgetApi", marker.Key);
			Assert.AreEqual ("This API is experimental.", marker.Value);
		}
	}
}
