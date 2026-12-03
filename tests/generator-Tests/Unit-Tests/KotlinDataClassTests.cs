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
	}
}
