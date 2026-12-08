using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	// Drives Operators.kt from tests/Xamarin.Android.Tools.Bytecode-Tests/kotlin-gradle
	// through class-parse, the api.xml adjuster and the generator.
	[TestClassAttribute]
	public class KotlinOperatorTests
	{
		[TestMethodAttribute]
		public void GeneratesOperators ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("OperatorVector.class", "OperatorsKt.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml, nullableReferenceTypes: true).Output;

			Assert.Contains ("public static Xat.Bytecode.Tests.OperatorVector operator + (global::Xat.Bytecode.Tests.OperatorVector left, Xat.Bytecode.Tests.OperatorVector right)", output);
			Assert.Contains ("return left.Plus (right);", output);
			Assert.Contains ("operator - (global::Xat.Bytecode.Tests.OperatorVector value)", output);
			Assert.Contains ("public static bool operator ! (global::Xat.Bytecode.Tests.OperatorVector value)", output);
			Assert.Contains ("public static bool operator <= (global::Xat.Bytecode.Tests.OperatorVector left, Xat.Bytecode.Tests.OperatorVector right)", output);
			Assert.Contains ("return left.CompareTo (right) <= 0;", output);
			Assert.Contains ("public int this [int index]", output);
			Assert.Contains ("this.Set (index, value);", output);
			// An extension operator is not declared in the operand type, so it stays a method.
			Assert.IsFalse (output.Contains ("operator * (global::Xat.Bytecode.Tests.OperatorVector left, Xat.Bytecode.Tests.OperatorVector right)", System.StringComparison.Ordinal), output);

			KotlinInlineClassEndToEndTests.AssertCompiles (output, "Xat.Bytecode.Tests");
		}

		[TestMethodAttribute]
		public void AnnotatedOperatorsPreserveDiagnostics ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"AnnotatedOperatorVector.class", "ExperimentalWidgetApi.class", "ExperimentalLayoutApi.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml).Output;
			var source = "#pragma warning disable ExperimentalWidgetApi, ExperimentalLayoutApi, ExperimentalLayoutApi_AND_ExperimentalWidgetApi\n" + output;
			KotlinInlineClassEndToEndTests.AssertCompiles (source, "Xat.Bytecode.Tests");
			Assert.MatchesRegex (@"\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalWidgetApi""[^\r\n]*\)\]\s*get \{", output);
			Assert.MatchesRegex (@"\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalLayoutApi""[^\r\n]*\)\]\s*set \{", output);

			var binding = "#nullable enable\nusing System;\nusing Android.Runtime;\nusing Java.Interop;\nnamespace Xat.Bytecode.Tests {\n" + source + "\n}";
			Compiler.CompileSources ([binding, """
				using Xat.Bytecode.Tests;
				class Consumer {
					void Use (AnnotatedOperatorVector vector) {
						_ = vector + vector;
						_ = vector - vector;
						_ = vector [0];
						vector [0] = 1;
					}
				}
				"""], out var hasErrors, out var diagnostics);
			Assert.IsTrue (hasErrors);
			Assert.MatchesRegex (@"CS0619: [^\r\n]*Use add\.", diagnostics);
			Assert.MatchesRegex (@"CS0619: [^\r\n]*Use element\.", diagnostics);
			Assert.MatchesRegex (@"CS0619: [^\r\n]*Use update\.", diagnostics);
			Assert.Contains ("ExperimentalWidgetApi:", diagnostics);
			Assert.DoesNotContain ("ExperimentalLayoutApi_AND_ExperimentalWidgetApi:", diagnostics);
		}

		[TestMethodAttribute]
		public void IndexerOptInIsScopedToAccessor ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"SetterExperimentalIndexVector.class", "ExperimentalLayoutApi.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml).Output;
			var source = "#pragma warning disable ExperimentalLayoutApi\n" + output;
			var binding = "#nullable enable\nusing System;\nusing Android.Runtime;\nusing Java.Interop;\nnamespace Xat.Bytecode.Tests {\n" + source + "\n}";

			Compiler.CompileSources ([binding, """
				using Xat.Bytecode.Tests;
				class Reader {
					int Read (SetterExperimentalIndexVector vector) => vector [0];
				}
				"""], out var readHasErrors, out var readDiagnostics);
			Assert.IsFalse (readHasErrors, readDiagnostics);

			Compiler.CompileSources ([binding, """
				using Xat.Bytecode.Tests;
				class Writer {
					void Write (SetterExperimentalIndexVector vector) => vector [0] = 1;
				}
				"""], out var writeHasErrors, out var writeDiagnostics);
			Assert.IsTrue (writeHasErrors);
			Assert.Contains ("ExperimentalLayoutApi:", writeDiagnostics);
		}
	}
}
