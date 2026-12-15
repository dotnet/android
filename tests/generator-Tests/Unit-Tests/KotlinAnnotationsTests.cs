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
		[DataRow ("ERROR", "int", "I", "Client")]
		[DataRow ("HIDDEN", "long", "J", "Container.Client")]
		public void DeprecatedJvmNameDoesNotHideReplacement (string level, string aliasReturn, string aliasJniReturn, string type)
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($$"""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Container' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated' />
				    <class name='{{type}}' extends='java.lang.Object' visibility='public' static='true' final='true' deprecated='not deprecated'>
				      <method name='-deprecated_certificatePinner' managedName='CertificatePinner' return='{{aliasReturn}}' visibility='public' final='true' deprecated='Use certificatePinner' kotlin-deprecated-level='{{level}}' />
				      <method name='certificatePinner' return='int' visibility='public' final='true' deprecated='not deprecated' />
				      <method name='-deprecated_certificatePinner' managedName='CertificatePinner' return='int' visibility='public' final='true' deprecated='Use certificatePinner' kotlin-deprecated-level='{{level}}'>
				        <parameter name='index' type='int' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (output);
			Assert.Contains ("certificatePinner.()I", output);
			Assert.DoesNotContain ($"-deprecated_certificatePinner.(){aliasJniReturn}", output);
			Assert.Contains ("-deprecated_certificatePinner.(I)I", output);
		}

		[TestMethodAttribute]
		public void DeprecatedAndOptInAnnotations ()
		{
			var apiXml = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"DeprecatedMembers.class", "DeprecatedAbstractMembers.class", "WarningDeprecatedAbstractMembers.class",
				"ErrorDeprecatedAbstractOverride.class", "MixedDeprecatedAbstractMembers.class", "DeprecatedInterfaceMembers.class",
				"ExperimentalWidget.class", "ExperimentalWidgetApi.class", "ExperimentalLayoutApi.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (apiXml).Output;

			Assert.Contains ("[global::System.Obsolete (@\"Use newWarning\")]", output);
			Assert.Contains ("[global::System.Obsolete (@\"Use newError\", error: true)]", output);
			Assert.Contains ("[global::System.Obsolete (@\"Use newProperty\", error: true)]", output);
			Assert.Contains ("[global::System.Obsolete (@\"Use newAbstractProperty\", error: true)]", output);
			Assert.Contains ("[global::System.Obsolete (@\"Use newInterfaceProperty\", error: true)]", output);
			Assert.Contains ("#pragma warning disable 0809", output);
			Assert.DoesNotContain ("[global::System.Obsolete (@\"A warning getter\")]", output);
			Assert.DoesNotContain ("DeprecatedHidden", output);
			Assert.Contains ("[global::System.Diagnostics.CodeAnalysis.Experimental (\"ExperimentalLayoutApi_AND_ExperimentalWidgetApi\", Message = @\"ExperimentalLayoutApi: The layout API is experimental.; ExperimentalWidgetApi: This API is experimental.\")]", output);
			Assert.AreEqual (2, System.Text.RegularExpressions.Regex.Matches (output, @"\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalLayoutApi_AND_ExperimentalWidgetApi"", Message = @""ExperimentalLayoutApi: The layout API is experimental\.; ExperimentalWidgetApi: This API is experimental\.""\)\]").Count);
			Assert.AreEqual (2, System.Text.RegularExpressions.Regex.Matches (output, @"\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalWidgetApi"", Message = @""This API is experimental\.""\)\]").Count);

			// The end-to-end harness omits shared callback delegates generated in a real binding.
			var source = "#pragma warning disable ExperimentalLayoutApi, ExperimentalWidgetApi, ExperimentalLayoutApi_AND_ExperimentalWidgetApi, CS8618\n" +
				"internal delegate int _JniMarshal_PP_I (IntPtr jnienv, IntPtr native__this);\n" +
				"internal delegate void _JniMarshal_PPI_V (IntPtr jnienv, IntPtr native__this, int p0);\n" + output;
			KotlinInlineClassEndToEndTests.AssertCompiles (source, "Xat.Bytecode.Tests");
		}

		[TestMethodAttribute]
		public void JavaOptInFields ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='JavaOptIn' static='false' visibility='public' jni-signature='Lcom/example/JavaOptIn;'>
				      <field deprecated='not deprecated' kotlin-opt-in='com.example.ExperimentalJavaApi' final='true' name='EXPERIMENTAL_CONSTANT' jni-signature='I' static='true' transient='false' type='int' value='1' visibility='public' volatile='false' />
				      <field deprecated='not deprecated' kotlin-opt-in='com.example.ExperimentalJavaApi' final='false' name='experimentalField' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' visibility='public' volatile='false' />
				    </class>
				  </package>
				</api>
				""").Output;

			Assert.MatchesRegex (@"\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalJavaApi""\)\]\s+public const int ExperimentalConstant", output);
			Assert.MatchesRegex (@"\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalJavaApi""\)\]\s+public static string\?? ExperimentalField", output);
		}

		[TestMethodAttribute]
		public void JavaOptInInterfaceConstantsCopiedToUnmarkedType ()
		{
			// The marker is on the interface (for example, from its package), not on the field.
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example.exp' jni-name='com/example/exp'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='ExperimentalConstants' static='false' visibility='public' jni-signature='Lcom/example/exp/ExperimentalConstants;' kotlin-opt-in='com.example.ExperimentalJavaApi'>
				      <field deprecated='not deprecated' final='true' name='LIMIT' jni-signature='I' static='true' transient='false' type='int' value='10' visibility='public' volatile='false' />
				    </interface>
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='StableImpl' static='false' visibility='public' jni-signature='Lcom/example/StableImpl;'>
				      <implements name='com.example.exp.ExperimentalConstants' name-generic-aware='com.example.exp.ExperimentalConstants' jni-type='Lcom/example/exp/ExperimentalConstants;' />
				    </class>
				  </package>
				</api>
				""").Output;

			// StableImpl.InterfaceConsts.Limit and the ExperimentalConstants alternative class.
			Assert.MatchesRegex (@"public static class InterfaceConsts \{[^}]*\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalJavaApi""\)\]\s+public const int Limit", output);
			Assert.MatchesRegex (@"\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalJavaApi""\)\]\s+(\[[^\]]+\]\s+)*public abstract class ExperimentalConstants :", output);
		}
	}
}
