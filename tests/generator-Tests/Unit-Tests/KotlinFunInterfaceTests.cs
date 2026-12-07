#nullable enable

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClass]
	public class KotlinFunInterfaceTests
	{
		[TestMethod]
		public void GeneratesDelegateOverloadsForNonNullableFunInterfaces ()
		{
			var api = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"SamAction.class", "SamTransform.class", "OtherSamAction.class", "OrdinarySam.class", "FunInterfaces.class", "SamCaller.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api).Output;

			Assert.Contains ("public void Run (global::System.Action<int> action)", output);
			Assert.Contains ("public string Map (global::System.Func<int, string, string> transform)", output);
			Assert.Contains ("new global::__KotlinFunInterfaces.Interface", output);
			Assert.Contains ("public static void Run (this Xat.Bytecode.Tests.ISamCaller self, global::System.Action<int> action)", output);
			Assert.DoesNotContain ("Optional (global::System.Action", output);
			Assert.DoesNotContain ("Ordinary (global::System.Action", output);
			Assert.DoesNotContain ("Collide (global::System.Action", output);
		}
	}
}
