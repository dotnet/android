#nullable enable

using System;
using System.Linq;
using System.Xml.Linq;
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
				"SamAction.class", "SamTransform.class", "OtherSamAction.class", "SamVarargs.class", "AnySamAction.class", "OrdinarySam.class", "FunInterfaces.class", "SamCaller.class");
			var document = XDocument.Parse (api);
			var root = document.Root ?? throw new InvalidOperationException ("The fixture API must have a root element.");
			root.Add (
				new XElement ("package",
					new XAttribute ("name", "kotlin"),
					new XAttribute ("jni-name", "kotlin"),
					new XElement ("class",
						new XAttribute ("abstract", "false"),
						new XAttribute ("deprecated", "not deprecated"),
						new XAttribute ("final", "true"),
						new XAttribute ("name", "Unit"),
						new XAttribute ("static", "false"),
						new XAttribute ("visibility", "public"),
						new XAttribute ("jni-signature", "Lkotlin/Unit;"))),
				new XElement ("package",
					new XAttribute ("name", "kotlin.jvm.functions"),
					new XAttribute ("jni-name", "kotlin/jvm/functions"),
					new XElement ("interface",
						new XAttribute ("abstract", "true"),
						new XAttribute ("deprecated", "not deprecated"),
						new XAttribute ("final", "false"),
						new XAttribute ("name", "Function1"),
						new XAttribute ("static", "false"),
						new XAttribute ("visibility", "public"),
						new XAttribute ("jni-signature", "Lkotlin/jvm/functions/Function1;"))));
			var type = document.Descendants ("class").Single (c => c.Attribute ("name")?.Value == "FunInterfaces");
			type.Add (new XElement ("method",
				new XAttribute ("abstract", "false"),
				new XAttribute ("deprecated", "not deprecated"),
				new XAttribute ("final", "true"),
				new XAttribute ("jni-signature", "(Lkotlin/jvm/functions/Function1;)V"),
				new XAttribute ("name", "runAny"),
				new XAttribute ("native", "false"),
				new XAttribute ("return", "void"),
				new XAttribute ("jni-return", "V"),
				new XAttribute ("static", "false"),
				new XAttribute ("synchronized", "false"),
				new XAttribute ("visibility", "public"),
				new XElement ("parameter",
					new XAttribute ("name", "action"),
					new XAttribute ("type", "kotlin.jvm.functions.Function1"),
					new XAttribute ("jni-type", "Lkotlin/jvm/functions/Function1;"),
					new XAttribute ("kotlin-function-type", "(kotlin/Any) -> kotlin/Unit"))));
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (document.ToString (), includeKotlinFunInterfaceAdapters: true).Output;

			Assert.Contains ("public void Run (global::System.Action<int> action)", output);
			Assert.Contains ("public string Map (global::System.Func<int, string, string> transform)", output);
			Assert.Contains ("new global::__KotlinFunInterfaces.Interface", output);
			Assert.Contains ("public static void Run (this Xat.Bytecode.Tests.ISamCaller self, global::System.Action<int> action)", output);
			Assert.Contains ("public void RunVarargs (global::System.Action<int[]> action)", output);
			Assert.Contains ("void Xat.Bytecode.Tests.ISamVarargs.Accept (params int[] values)", output);
			Assert.Contains ("public void RunAny (Xat.Bytecode.Tests.IAnySamAction action)", output);
			Assert.DoesNotContain ("RunAny (global::System.Action<Java.Lang.Object>", output);
			Assert.DoesNotContain ("RunAny (global::System.Action<global::Java.Lang.Object>", output);
			Assert.DoesNotContain ("Optional (global::System.Action", output);
			Assert.DoesNotContain ("Ordinary (global::System.Action", output);
			Assert.DoesNotContain ("Collide (global::System.Action", output);
		}

		[TestMethod]
		public void GeneratesFunInterfaceAdaptersWithNullableAnnotationsEnabled ()
		{
			var api = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"SamAction.class", "SamTransform.class", "OtherSamAction.class", "SamVarargs.class", "AnySamAction.class", "OrdinarySam.class", "FunInterfaces.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (
				api, nullableReferenceTypes: true, includeKotlinFunInterfaceAdapters: true).Output;

			Assert.Contains ("#nullable enable", output);
			Assert.Contains ("global::System.Func<int, string?, string>", output);
			Assert.Contains ("Transform (int value, string? text)", output);
		}
	}
}
