using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	// Drives the real Kotlin `Extensions.kt` file facade through class-parse, the adjuster and the generator.
	[TestClass]
	public class KotlinExtensionMethodTests
	{
		const string Target = "Xat.Bytecode.Tests.ExtensionTarget";
		const string Owner = "Xat.Bytecode.Tests.ExtensionsKt";

		[TestMethod]
		public void GeneratesExtensionMethods ()
		{
			var api = BuildApiXml ();
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api).Output;
			var nullableOutput = KotlinInlineClassEndToEndTests.GenerateCSharp (api, nullableReferenceTypes: true).Output;

			// The static methods stay, so `ExtensionsKt.Bar (target, 1)` still compiles.
			Assert.Contains ($"public static int Bar ({Target} obj, int x)", output);

			Assert.Contains ("public static partial class ExtensionsKtExtensions2", output);
			Assert.Contains ($"public static int Bar (this {Target} obj, int x)", output);
			Assert.Contains ($"return {Owner}.Bar (obj, x);", output);
			Assert.Contains ($"public static string Describe (this {Target}? obj)", nullableOutput);
			Assert.Contains ("public static Xat.Bytecode.Tests.MyColor Lighten (this Xat.Bytecode.Tests.MyColor obj)", output);
			Assert.Contains ($"public static string GetLabel (this {Target} obj)", nullableOutput);
			Assert.Contains ($"public static void SetLabel (this {Target} obj, string value)", nullableOutput);
			Assert.Contains ($"{Owner}.SetLabel (obj, value);", output);

			Assert.DoesNotContain ("Generic (this", output);
			Assert.DoesNotContain ("NotExtension (this", output);

			KotlinInlineClassEndToEndTests.AssertCompiles (output, "Xat.Bytecode.Tests");
		}

		[TestMethod]
		public void GeneratesSuspendExtensionMethods ()
		{
			var api = XDocument.Parse (BuildApiXml ());
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinSuspendTests.KotlinStdLib + "</x>").Elements ());
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ($"public static global::System.Threading.Tasks.Task<int> LoadAsync (this {Target} obj, global::System.Threading.CancellationToken cancellationToken = default)", output);
			Assert.Contains ($"(__continuation => {Owner}.Load (obj, __continuation), ", output);
		}

		static string BuildApiXml () =>
			KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("ExtensionsKt.class", "ExtensionTarget.class", "ExtensionsKtExtensions.class", "MyColor.class");
	}
}
