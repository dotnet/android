using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	// Drives real Kotlin .class files (compiled from
	// tests/Xamarin.Android.Tools.Bytecode-Tests/kotlin-gradle/src/main/kotlin/Annotations.kt)
	// through class-parse, the api.xml adjuster and the generator.
	[TestClassAttribute]
	public class KotlinAnnotationsTests
	{
		[TestMethodAttribute]
		public void DeprecatedAndOptInAnnotations ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("DeprecatedMembers.class", "ExperimentalWidget.class", "ExperimentalWidgetApi.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml).Output;

			Assert.Contains ("[global::System.Obsolete (@\"Use newWarning\")]", output);
			Assert.Contains ("[global::System.Obsolete (@\"Use newError\", error: true)]", output);
			Assert.Contains ("[global::System.Obsolete (@\"Use newProperty\", error: true)]", output);
			Assert.DoesNotContain ("DeprecatedHidden", output);
			// The ExperimentalWidget class, experimental () and experimentalProperty.
			Assert.AreEqual (3, System.Text.RegularExpressions.Regex.Matches (output, @"\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalWidgetApi"", Message = @""This API is experimental\.""\)\]").Count);
		}
	}
}
