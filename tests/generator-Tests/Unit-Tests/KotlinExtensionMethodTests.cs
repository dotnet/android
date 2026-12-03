using System.Linq;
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

		[TestMethod]
		public void GeneratesUnsignedReceiver ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (BuildApiXml ()).Output;

			Assert.Contains ("public static string DescribeUnsigned (this uint obj)", output);
			Assert.Contains ("public static string DescribeUnsigned (int obj)", output);
			Assert.Contains ("public static int UnsignedLength (this uint[] obj)", output);
			Assert.Contains ("public static int UnsignedLength (int[] obj)", output);
			Assert.Contains ("public static string GetUnsignedLabel (this uint obj)", output);
			Assert.Contains ("public static string GetUnsignedLabel (int obj)", output);
			Assert.Contains ("public static void SetUnsignedLabel (this uint obj, string value)", output);
			Assert.Contains ("public static void SetUnsignedLabel (int obj, string value)", output);
			KotlinInlineClassEndToEndTests.AssertCompiles (output + """
				public class UnsignedReceiverCalls {
					public string Extension (uint value) => value.DescribeUnsigned ();
					public string Original (int value) => ExtensionsKt.DescribeUnsigned (value);
					public int ArrayExtension (uint[] value) => value.UnsignedLength ();
					public int OriginalArray (int[] value) => ExtensionsKt.UnsignedLength (value);
					public string PropertyExtension (uint value) => value.GetUnsignedLabel ();
					public string OriginalProperty (int value) => ExtensionsKt.GetUnsignedLabel (value);
					public void SetPropertyExtension (uint value) => value.SetUnsignedLabel ("label");
					public void SetOriginalProperty (int value) => ExtensionsKt.SetUnsignedLabel (value, "label");
				}
				""", "Xat.Bytecode.Tests");

			var api = XDocument.Parse (BuildApiXml ());
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinSuspendTests.KotlinStdLib + "</x>").Elements ());
			var asyncOutput = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
			Assert.Contains ("public static global::System.Threading.Tasks.Task<int> LoadUnsignedAsync (this uint obj,", asyncOutput);
			Assert.Contains ("=> Xat.Bytecode.Tests.ExtensionsKt.__KotlinUnsignedReceiver", asyncOutput);
		}

		[TestMethod]
		public void AvoidsManagedTypeNameCollision ()
		{
			var api = XDocument.Parse (BuildApiXml ());
			var package = api.Root.Elements ("package").Single (p => (string) p.Attribute ("name") == "xat.bytecode.tests");
			package.Elements ("class").Single (c => (string) c.Attribute ("name") == "ExtensionsKtExtensions").Remove ();
			package.Elements ("class").Single (c => (string) c.Attribute ("name") == "ExtensionTarget").SetAttributeValue ("managedName", "ExtensionsKtExtensions");

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ("public static partial class ExtensionsKtExtensions2", output);
			KotlinInlineClassEndToEndTests.AssertCompiles (output, "Xat.Bytecode.Tests");

			api = XDocument.Parse (BuildApiXml ());
			package = api.Root.Elements ("package").Single (p => (string) p.Attribute ("name") == "xat.bytecode.tests");
			var renamed = package.Elements ("class").Single (c => (string) c.Attribute ("name") == "ExtensionsKtExtensions");
			renamed.Remove ();
			renamed.SetAttributeValue ("name", "Other");
			renamed.SetAttributeValue ("jni-signature", "Lother/Other;");
			renamed.SetAttributeValue ("managedName", "ExtensionsKtExtensions");
			api.Root.Add (new XElement ("package", new XAttribute ("name", "other"), new XAttribute ("jni-name", "other"),
				new XAttribute ("managedName", "Xat.Bytecode.Tests"), renamed));

			output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
			Assert.Contains ("public static partial class ExtensionsKtExtensions2", output);
			KotlinInlineClassEndToEndTests.AssertCompiles (output, "Xat.Bytecode.Tests");
		}

		static string BuildApiXml () =>
			KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("ExtensionsKt.class", "ExtensionTarget.class", "ExtensionsKtExtensions.class", "MyColor.class");
	}
}
