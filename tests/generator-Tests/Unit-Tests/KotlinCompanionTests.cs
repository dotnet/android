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
			Assert.Contains ("return global::Xat.Bytecode.Tests.CompanionHost.__Companion.Create (value);", output);
			Assert.Contains ("public static int Count {", output);
			Assert.Contains ("public static string Name {", output);
			Assert.Contains ("return global::Xat.Bytecode.Tests.NamedCompanionHost.__Factory.Make ();", output);
			Assert.Contains ("public new static int Parse ()", output);
			Assert.Contains ("return global::Xat.Bytecode.Tests.AccessorParameterCollision.__Companion.Create (__Companion);", output);
			Assert.Contains ("public static int Accept (Xat.Bytecode.Tests.MyColor color)", output);
			Assert.Contains ("public static int Accept (Xat.Bytecode.Tests.MyColor? color)", output);

			// `@JvmStatic` is already a static method; it must not get a second one.
			Assert.AreEqual (1, Regex.Matches (output, @"public static int JvmStatic \(\)").Count, output);

			// Interface companions and `object` singletons are already reachable.
			Assert.Contains ("public static Xat.Bytecode.Tests.CompanionInterfaceCompanion Companion {", output);
			Assert.Contains ("public static Xat.Bytecode.Tests.Singleton Instance {", output);

			// The test output has no namespace declarations.
			KotlinInlineClassEndToEndTests.AssertCompiles (output
				.Replace ("global::Xat.Bytecode.Tests.", "global::Com.Example.")
				.Replace ("Xat.Bytecode.Tests.", ""));
		}

		[TestMethod]
		public void CompanionForwardersCompileWithGlobalNames ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"CompanionHost.class", "CompanionHost$Companion.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml, useGlobal: true).Output;

			Assert.Contains ("return global::Xat.Bytecode.Tests.CompanionHost.__Companion.Create (value);", output);
			KotlinInlineClassEndToEndTests.AssertCompiles (output
				.Replace ("global::Xat.Bytecode.Tests.", "global::Com.Example.")
				.Replace ("Xat.Bytecode.Tests.", ""));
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
		public void CompanionForwarderDoesNotHideInheritedAbstractMethod ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"AbstractMethodCompanionBase.class", "AbstractMethodCompanionBase$Companion.class",
				"AbstractMethodCompanionMiddle.class",
				"AbstractMethodCompanionDerived.class", "AbstractMethodCompanionDerived$Companion.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml).Output;

			Assert.DoesNotContain ("public new static int Parse ()", output);
			var source = "#nullable enable\nusing System;\nusing Android.Runtime;\nusing Java.Interop;\nnamespace Com.Example {\n#pragma warning disable CS8618\ndelegate int _JniMarshal_PP_I (IntPtr jnienv, IntPtr klass);\n" + output
				.Replace ("global::Xat.Bytecode.Tests.", "global::Com.Example.")
				.Replace ("Xat.Bytecode.Tests.", "") + "\n}";
			Compiler.CompileSources (new [] { source }, out bool hasErrors, out string errors);
			Assert.IsFalse (hasErrors, errors);
		}

		[TestMethod]
		public void CompanionPropertiesDoNotHideInheritedAbstractProperties ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"AbstractPropertyBase.class",
				"AbstractPropertyMiddle.class", "AbstractPropertyMiddle$Companion.class",
				"AbstractPropertyDerived.class", "AbstractPropertyDerived$Companion.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml).Output;

			Assert.DoesNotContain ("public static int Count {", output);
			Assert.DoesNotContain ("public new static int Count {", output);
			var source = "#nullable enable\nusing System;\nusing Android.Runtime;\nusing Java.Interop;\nnamespace Com.Example {\n#pragma warning disable CS8618\ndelegate int _JniMarshal_PP_I (IntPtr jnienv, IntPtr klass);\n" + output.Replace ("Xat.Bytecode.Tests.", "") + "\n}";
			Compiler.CompileSources (new [] { source }, out bool hasErrors, out string errors);
			Assert.IsFalse (hasErrors, errors);
		}

		[TestMethod]
		public void CompanionAccessorIsNotShadowedByClassNamedParameter ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"AccessorTypeNameCollision.class", "AccessorTypeNameCollision$Companion.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml).Output;

			Assert.Contains ("return global::Xat.Bytecode.Tests.AccessorTypeNameCollision.__Companion.Create (AccessorTypeNameCollision);", output);
			var compilationOutput = output
				.Replace ("global::Xat.Bytecode.Tests.", "global::Com.Example.")
				.Replace ("Xat.Bytecode.Tests.", "");
			KotlinInlineClassEndToEndTests.AssertCompiles (compilationOutput);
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
