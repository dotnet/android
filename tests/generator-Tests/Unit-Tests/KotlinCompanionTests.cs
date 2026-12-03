using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClass]
	public class KotlinCompanionTests
	{
		[TestMethod]
		public void CompanionMembersAreForwardedAsStatics ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"CompanionHost.class", "CompanionHost$Companion.class",
				"MyColor.class",
				"AccessorParameterCollision.class", "AccessorParameterCollision$Companion.class",
				"InlineCompanionHost.class", "InlineCompanionHost$Companion.class",
				"NamedCompanionHost.class", "NamedCompanionHost$Factory.class",
				"CompanionBase.class", "CompanionBase$Companion.class",
				"CompanionDerived.class", "CompanionDerived$Companion.class",
				"CompanionInterface.class", "CompanionInterface$Companion.class",
				"Singleton.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml, nullableReferenceTypes: true).Output;

			Assert.Contains ("public static Xat.Bytecode.Tests.CompanionHost Create (int value)", output);
			Assert.Contains ("return CompanionHost.__Companion.Create (value);", output);
			Assert.Contains ("public static int Count {", output);
			Assert.Contains ("public static string Name {", output);
			Assert.Contains ("return NamedCompanionHost.__Factory.Make ();", output);
			Assert.Contains ("public new static int Parse ()", output);
			Assert.Contains ("return AccessorParameterCollision.__Companion.Create (__Companion);", output);
			Assert.Contains ("public static int Accept (Xat.Bytecode.Tests.MyColor color)", output);
			Assert.Contains ("public static int Accept (Xat.Bytecode.Tests.MyColor? color)", output);

			// `@JvmStatic` is already a static method; it must not get a second one.
			Assert.AreEqual (1, Regex.Matches (output, @"public static int JvmStatic \(\)").Count, output);

			// Interface companions and `object` singletons are already reachable.
			Assert.Contains ("public static Xat.Bytecode.Tests.CompanionInterfaceCompanion Companion {", output);
			Assert.Contains ("public static Xat.Bytecode.Tests.Singleton Instance {", output);

			// The test output has no namespace declarations.
			KotlinInlineClassEndToEndTests.AssertCompiles (output.Replace ("Xat.Bytecode.Tests.", ""));
		}

		[TestMethod]
		public void CompanionForwarderNamesAvoidCollisions ()
		{
			var accessorOutput = KotlinInlineClassEndToEndTests.GenerateCSharp (
				KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
					"AccessorNameCollision.class", "AccessorNameCollision$Companion.class")).Output;
			Assert.DoesNotContain ("public static int __Companion ()", accessorOutput);

			var inheritanceOutput = KotlinInlineClassEndToEndTests.GenerateCSharp (
				KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
					"InstanceAndCompanionBase.class", "InstanceAndCompanionBase$Companion.class",
					"InstanceAndCompanionDerived.class", "InstanceAndCompanionDerived$Companion.class")).Output;
			Assert.DoesNotContain ("public new static int Parse ()", inheritanceOutput);
		}

		[TestMethod]
		public void CompanionForwarderSignaturesIncludeNamespaces ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"NamespaceCompanionHost.class", "NamespaceCompanionHost$Companion.class",
				"WidgetA.class", "WidgetB.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml, nullableReferenceTypes: true).Output;

			Assert.Contains ("public static int Choose (Xat.Bytecode.Tests.A.Widget widget)", output);
			Assert.Contains ("public static int Choose (Xat.Bytecode.Tests.B.Widget widget)", output);
		}
	}
}
