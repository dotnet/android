using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	// Drives a real Kotlin data class (compiled from
	// tests/Xamarin.Android.Tools.Bytecode-Tests/kotlin-gradle/src/main/kotlin/DataClasses.kt)
	// through class-parse, the api.xml adjuster and the generator.
	[TestClassAttribute]
	public class KotlinDataClassTests
	{
		[TestMethodAttribute]
		public void GeneratesDeconstruct ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("DataPoint.class", "MyColor.class");
			Assert.Contains ("kotlin-data-class-components=\"x,label,color\"", apiXml);

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml, nullableReferenceTypes: true).Output;

			// `color` is a value class, so the JVM name of component3 is mangled.
			Assert.Contains ("public void Deconstruct (out int x, out string? label, out Xat.Bytecode.Tests.MyColor color)", output);
			Assert.Contains ("color = this.Component3 ();", output);
		}

		[TestMethodAttribute]
		public void DoesNotGenerateDeconstructForUnsupportedComponents ()
		{
			var unitXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("DataUnit.class");
			var unitOutput = KotlinInlineClassEndToEndTests.GenerateCSharp (unitXml).Output;
			Assert.IsFalse (unitOutput.Contains ("void Deconstruct", System.StringComparison.Ordinal), unitOutput);

			var fieldXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("DataDeconstruct.class");
			var fieldOutput = KotlinInlineClassEndToEndTests.GenerateCSharp (fieldXml).Output;
			Assert.IsFalse (fieldOutput.Contains ("void Deconstruct", System.StringComparison.Ordinal), fieldOutput);
		}

		[TestMethodAttribute]
		public void DeconstructRequiresAllComponentOptIns ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("DataPoint.class", "MyColor.class");
			var doc = XDocument.Parse (apiXml);
			var dataClass = doc.Descendants ("class").Single (e => (string) e.Attribute ("kotlin-data-class-components") == "x,label,color");
			var component1 = dataClass.Elements ("method").Single (e => (string) e.Attribute ("name") == "component1");
			component1.SetAttributeValue ("kotlin-opt-in", "com.example.ExperimentalFirstApi");
			component1.SetAttributeValue ("kotlin-opt-in-message", "The first component is experimental.");
			var component2 = dataClass.Elements ("method").Single (e => (string) e.Attribute ("name") == "component2");
			component2.SetAttributeValue ("kotlin-opt-in", "com.example.ExperimentalSecondApi");
			component2.SetAttributeValue ("kotlin-opt-in-message", "The second component is experimental.");

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (doc.ToString ()).Output;
			Assert.Contains ("[global::System.Diagnostics.CodeAnalysis.Experimental (\"ExperimentalFirstApi_AND_ExperimentalSecondApi\", Message = @\"The first component is experimental.; The second component is experimental.\")]", output);
		}

		[TestMethodAttribute]
		public void DeconstructUsesComponentApiAvailability ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("DataPoint.class", "MyColor.class");
			var doc = XDocument.Parse (apiXml);
			var dataClass = doc.Descendants ("class").Single (e => (string) e.Attribute ("kotlin-data-class-components") == "x,label,color");
			dataClass.SetAttributeValue ("api-since", "30");
			dataClass.SetAttributeValue ("removed-since", "45");
			var methodNames = string.Join (", ", dataClass.Elements ("method").Select (e => (string)e.Attribute ("name")));
			var component2 = dataClass.Elements ("method").FirstOrDefault (e => (string)e.Attribute ("name") == "component2");
			Assert.IsNotNull (component2, methodNames);
			component2.SetAttributeValue ("api-since", "35");
			var component3 = dataClass.Elements ("method").FirstOrDefault (e => ((string)e.Attribute ("name")).StartsWith ("component3", System.StringComparison.Ordinal));
			Assert.IsNotNull (component3, methodNames);
			component3.SetAttributeValue ("removed-since", "40");

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (doc.ToString ()).Output;
			var deconstruct = Regex.Match (output, @"(?m)(?<attributes>(?:^[ \t]*\[global::System\.Runtime\.Versioning\.(?:Supported|Unsupported)OSPlatformAttribute \(""android[0-9.]+""\)\]\r?\n)+)^[ \t]*public void Deconstruct");
			Assert.IsTrue (deconstruct.Success, output);
			Assert.Contains ("SupportedOSPlatformAttribute (\"android35.0\")", deconstruct.Groups ["attributes"].Value);
			Assert.Contains ("UnsupportedOSPlatformAttribute (\"android40.0\")", deconstruct.Groups ["attributes"].Value);

			component2.SetAttributeValue ("removed-since", "35");
			output = KotlinInlineClassEndToEndTests.GenerateCSharp (doc.ToString ()).Output;
			Assert.IsFalse (output.Contains ("public void Deconstruct", System.StringComparison.Ordinal), output);
		}
	}
}
