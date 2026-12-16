#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Binder;

namespace generatortests
{
	// Drives real Kotlin .class files (compiled from
	// tests/Xamarin.Android.Tools.Bytecode-Tests/kotlin-gradle/src/main/kotlin/Annotations.kt)
	// through class-parse, the api.xml adjuster and the generator.
	[TestClassAttribute]
	public class KotlinAnnotationsTests
	{
		[TestMethod]
		public void ReferencedOptInDoesNotPreventBindingCompilation ()
		{
			var dir = Directory.CreateTempSubdirectory ("generator-opt-in-");
			try {
				Compiler.CompileSources (["""
					namespace Com.Example;

					[Android.Runtime.Register ("com/example/ExperimentalBase")]
					[System.Diagnostics.CodeAnalysis.Experimental ("ExperimentalBaseApi")]
					public class ExperimentalBase : Java.Lang.Object
					{
						protected ExperimentalBase (System.IntPtr handle, Android.Runtime.JniHandleOwnership transfer)
							: base (handle, transfer) { }
					}
					"""], out var hasErrors, out var diagnostics, out var referenceImage);
				Assert.IsFalse (hasErrors, diagnostics);
				Assert.IsNotNull (referenceImage);

				var reference = Path.Combine (dir.FullName, "Reference.dll");
				File.WriteAllBytes (reference, referenceImage);
				var api = Path.Combine (dir.FullName, "api.xml");
				File.WriteAllText (api, """
					<api>
					  <package name='com.example' jni-name='com/example'>
					    <class abstract='false' deprecated='not deprecated' extends='com.example.ExperimentalBase' extends-generic-aware='com.example.ExperimentalBase' jni-extends='Lcom/example/ExperimentalBase;' final='false' name='Derived' static='false' visibility='public' jni-signature='Lcom/example/Derived;' />
					  </package>
					</api>
					""");

				var options = new CodeGeneratorOptions {
					ApiDescriptionFile = api,
					AssemblyQualifiedName = "DependentBinding",
					ManagedCallableWrapperSourceOutputDirectory = Path.Combine (dir.FullName, "generated"),
				};
				options.LibraryPaths.Add (RuntimeEnvironment.GetRuntimeDirectory ());
				options.LibraryPaths.Add (AppContext.BaseDirectory);
				options.AssemblyReferences.Add (reference);
				CodeGenerator.Run (options);

				var generated = Directory.GetFiles (options.ManagedCallableWrapperSourceOutputDirectory, "*.cs").Select (File.ReadAllText).ToArray ();
				Assert.IsTrue (generated.Any (source => source.Contains ("partial class Derived")));
				Compiler.CompileSources (generated, out hasErrors, out diagnostics, out _, referenceWithSupportFiles: reference);
				Assert.IsFalse (hasErrors, diagnostics);

				Compiler.CompileSources (generated.Append ("class Consumer { Com.Example.ExperimentalBase value; }"),
					out hasErrors, out diagnostics, out _, referenceWithSupportFiles: reference);
				Assert.IsTrue (hasErrors);
				Assert.IsNotNull (diagnostics);
				Assert.Contains ("ExperimentalBaseApi:", diagnostics);
			} finally {
				dir.Delete (recursive: true);
			}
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
