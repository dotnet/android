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
				"NamedCompanionHost.class", "NamedCompanionHost$Factory.class",
				"CompanionBase.class", "CompanionBase$Companion.class",
				"CompanionDerived.class", "CompanionDerived$Companion.class",
				"CompanionInterface.class", "CompanionInterface$Companion.class",
				"Singleton.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml, nullableReferenceTypes: true).Output;

			Assert.Contains ("public static Xat.Bytecode.Tests.CompanionHost Create (int value)", output);
			Assert.Contains ("return __Companion.Create (value);", output);
			Assert.Contains ("public static int Count {", output);
			Assert.Contains ("public static string Name {", output);
			Assert.Contains ("return __Factory.Make ();", output);
			Assert.Contains ("public new static int Parse ()", output);

			// `@JvmStatic` is already a static method; it must not get a second one.
			Assert.AreEqual (1, Regex.Matches (output, @"public static int JvmStatic \(\)").Count, output);

			// Interface companions and `object` singletons are already reachable.
			Assert.Contains ("public static Xat.Bytecode.Tests.CompanionInterfaceCompanion Companion {", output);
			Assert.Contains ("public static Xat.Bytecode.Tests.Singleton Instance {", output);

			// The test output has no namespace declarations.
			KotlinInlineClassEndToEndTests.AssertCompiles (output.Replace ("Xat.Bytecode.Tests.", ""));
		}
	}
}
