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
	}
}
