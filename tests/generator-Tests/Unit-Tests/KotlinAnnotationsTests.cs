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
		[DataRow ("ERROR", "WARNING", "int", "int", "I", "Client", "certificatePinner")]
		[DataRow ("HIDDEN", "ERROR", "long", "long", "J", "Container.Client", "certificatePinner-1234567")]
		public void DeprecatedJvmNameDoesNotHideReplacement (string level, string replacementLevel, string aliasReturn, string replacementReturn, string replacementJniReturn, string type, string replacementName)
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
				      <method name='{{replacementName}}' return='{{replacementReturn}}' visibility='public' final='true' deprecated='Use a newer certificatePinner' kotlin-deprecated-level='{{replacementLevel}}' />
				      <method name='-deprecated_certificatePinner' managedName='CertificatePinner' return='int' visibility='public' final='true' deprecated='Use certificatePinner' kotlin-deprecated-level='{{level}}'>
				        <parameter name='index' type='int' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (output);
			Assert.Contains ($"{replacementName}.(){replacementJniReturn}", output);
			Assert.DoesNotContain ("-deprecated_certificatePinner.()", output);
			Assert.Contains ("-deprecated_certificatePinner.(I)I", output);
		}

		[TestMethodAttribute]
		[DataRow ("java.lang.CharSequence", "java.lang.String")]
		[DataRow ("java.lang.String", "java.lang.CharSequence")]
		public void DeprecatedJvmNameDoesNotDuplicateStringOverload (string replacementParameterType, string aliasParameterType)
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($$"""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				    <class name='String' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated' />
				    <interface name='CharSequence' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='length' return='int' visibility='public' abstract='true' deprecated='not deprecated' />
				    </interface>
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated'>
				      <method name='-deprecated_certificatePinner' managedName='CertificatePinner' return='int' visibility='public' final='true' deprecated='Use certificatePinner' kotlin-deprecated-level='ERROR'>
				        <parameter name='value' type='{{aliasParameterType}}' />
				      </method>
				      <method name='certificatePinner' return='int' visibility='public' final='true' deprecated='not deprecated'>
				        <parameter name='value' type='{{replacementParameterType}}' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			Assert.Contains ("CertificatePinner (string value)", output);
			Assert.DoesNotContain ("-deprecated_certificatePinner", output);
			Assert.AreEqual (1, System.Text.RegularExpressions.Regex.Matches (output, @"public int CertificatePinner \(string value\)").Count);
		}

		[TestMethodAttribute]
		public void DeprecatedJvmNameDoesNotRemovePropertyOverload ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated'>
				      <method name='getCount' return='int' visibility='public' final='true' deprecated='not deprecated' />
				      <method name='-deprecated_count' managedName='Count' return='int' visibility='public' final='true' deprecated='Use count' kotlin-deprecated-level='ERROR'>
				        <parameter name='index' type='int' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (output);
			Assert.Contains ("public int Count {", output);
			Assert.Contains ("InvokeCount (int index)", output);
		}

		[TestMethodAttribute]
		public void DeprecatedJvmNameDoesNotInventAPropertyForSetterOnlyMethod ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated'>
				      <method name='setCount' return='void' visibility='public' final='true' deprecated='not deprecated'>
				        <parameter name='value' type='int' />
				      </method>
				      <method name='-deprecated_count' managedName='Count' return='int' visibility='public' final='true' deprecated='Use count' kotlin-deprecated-level='ERROR' />
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (output);
			Assert.Contains ("public int Count ()", output);
			Assert.DoesNotContain ("public int Count {", output);
		}

		[TestMethodAttribute]
		public void DeprecatedJvmNameDoesNotDuplicateErasedGenericSignature ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				    <class name='String' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated'>
				      <method name='-deprecated_tag' managedName='Tag' return='java.lang.Object' visibility='public' final='true' deprecated='Use tag' kotlin-deprecated-level='ERROR'>
				        <parameter name='value' type='java.lang.String' />
				      </method>
				      <method name='tag' return='java.lang.Object' visibility='public' final='true' deprecated='not deprecated'>
				        <typeParameters><typeParameter name='T' /></typeParameters>
				        <parameter name='value' type='java.lang.String' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (output);
			Assert.DoesNotContain ("-deprecated_tag", output);
			Assert.AreEqual (1, System.Text.RegularExpressions.Regex.Matches (output, @"public Java\.Lang\.Object Tag \(string value\)").Count);
		}

		[TestMethodAttribute]
		public void NestedMangledMethodsPreserveDispatch ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Outer' extends='java.lang.Object' visibility='public' deprecated='not deprecated' />
				    <class name='Outer.Base' extends='java.lang.Object' static='true' abstract='true' visibility='public' deprecated='not deprecated'>
				      <method name='compute-AbCd123' return='int' visibility='public' abstract='true' final='false' deprecated='not deprecated' />
				      <method name='measure-AbCd123' return='int' visibility='public' final='false' deprecated='not deprecated' />
				      <method name='-deprecated_measure' managedName='Measure' return='int' visibility='public' final='true' deprecated='Use measure' kotlin-deprecated-level='ERROR' />
				    </class>
				    <class name='Outer.Derived' extends='com.example.Outer.Base' static='true' abstract='true' visibility='public' deprecated='not deprecated'>
				      <method name='measure-AbCd123' return='int' visibility='public' final='false' deprecated='not deprecated' />
				    </class>
				  </package>
				</api>
				""").Output;

			Assert.Contains ("public abstract int Compute ()", output);
			Assert.Contains ("public virtual int Measure ()", output);
			Assert.Contains ("public override int Measure ()", output);
			Assert.MatchesRegex (@"compute-AbCd123\.\(\)I"";[\s\S]*?InvokeAbstractInt32Method", output);
			Assert.MatchesRegex (@"measure-AbCd123\.\(\)I"";[\s\S]*?InvokeVirtualInt32Method", output);
			Assert.DoesNotContain ("InvokeNonvirtualInt32Method", output);
			Assert.DoesNotContain ("-deprecated_measure", output);
			KotlinInlineClassEndToEndTests.AssertCompiles ("internal delegate int _JniMarshal_PP_I (IntPtr jnienv, IntPtr native__this);\n" + output);
		}

		[TestMethodAttribute]
		public void DeprecatedAliasDoesNotAffectDerivedObsoleteStatus ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Base' extends='java.lang.Object' visibility='public' deprecated='not deprecated'>
				      <method name='-deprecated_measure' managedName='Measure' return='int' visibility='public' final='true' deprecated='Use measure' kotlin-deprecated-level='ERROR' />
				      <method name='measure' return='int' visibility='public' final='false' deprecated='not deprecated' />
				    </class>
				    <class name='Derived' extends='com.example.Base' visibility='public' deprecated='not deprecated'>
				      <method name='measure' return='int' visibility='public' final='false' deprecated='not deprecated' />
				    </class>
				  </package>
				</api>
				""", addReferences: options => options.FixObsoleteOverrides = true).Output;

			Assert.Contains ("public virtual int Measure ()", output);
			Assert.Contains ("public override int Measure ()", output);
			Assert.DoesNotContain ("-deprecated_measure", output);
			Assert.DoesNotContain ("Use measure", output);
			KotlinInlineClassEndToEndTests.AssertCompiles ("internal delegate int _JniMarshal_PP_I (IntPtr jnienv, IntPtr native__this);\n" + output);
		}

		[TestMethodAttribute]
		public void DeprecatedJvmNameDoesNotReplacePropertySetter ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated'>
				      <method name='getCount' return='int' visibility='public' final='true' deprecated='not deprecated' />
				      <method name='-deprecated_setCount' managedName='SetCount' return='void' visibility='public' final='true' deprecated='Use setCount' kotlin-deprecated-level='ERROR'>
				        <parameter name='value' type='int' />
				      </method>
				      <method name='setCount' return='void' visibility='public' final='true' deprecated='not deprecated'>
				        <parameter name='value' type='int' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (output);
			Assert.Contains ("public int Count {", output);
			Assert.Contains ("[global::System.Obsolete (@\"Use setCount\", error: true)]", output);
			Assert.Contains ("getCount.()I", output);
			Assert.Contains ("setCount.(I)V", output);
		}

		[TestMethodAttribute]
		public void DeprecatedJvmNameDoesNotCreatePropertySetter ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated'>
				      <method name='getCount' return='int' visibility='public' final='true' deprecated='not deprecated' />
				      <method name='-deprecated_setCount' managedName='SetCount' return='void' visibility='public' final='true' deprecated='Use setCount' kotlin-deprecated-level='ERROR'>
				        <parameter name='value' type='int' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (output);
			Assert.Contains ("public int Count {", output);
			Assert.Contains ("public void SetCount (int value)", output);
		}

		[TestMethodAttribute]
		public void DeprecatedJvmNameDoesNotReplaceIsStyleProperty ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='-deprecated_getReady' managedName='GetReady' return='bool' visibility='public' abstract='true' deprecated='Use isReady' kotlin-deprecated-level='ERROR' />
				      <method name='isReady' return='bool' visibility='public' abstract='true' deprecated='not deprecated' />
				      <method name='setReady' return='void' visibility='public' abstract='true' deprecated='not deprecated'>
				        <parameter name='value' type='bool' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (
				"#pragma warning disable CS8618\n" +
				"internal delegate sbyte _JniMarshal_PP_B (IntPtr jnienv, IntPtr native__this);\n" +
				"internal delegate void _JniMarshal_PPB_V (IntPtr jnienv, IntPtr native__this, sbyte value);\n" +
				output);
			Assert.Contains ("public abstract bool Ready {", output);
			Assert.Contains ("public abstract bool GetReady ()", output);
			Assert.DoesNotContain ("public abstract bool IsReady {", output);
			Assert.DoesNotContain ("SetReady (bool value)", output);
		}

		[TestMethodAttribute]
		public void IsStyleSetterMustMatchGetterAbstractness ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='isReady' return='bool' visibility='public' abstract='true' deprecated='not deprecated' />
				      <method name='setReady' return='void' visibility='public' abstract='false' deprecated='not deprecated'>
				        <parameter name='value' type='bool' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (
				"#pragma warning disable CS8618\n" +
				"internal delegate sbyte _JniMarshal_PP_B (IntPtr jnienv, IntPtr native__this);\n" +
				output);
			Assert.Contains ("public abstract bool IsReady {", output);
			Assert.Contains ("public void SetReady (bool value)", output);
		}

		[TestMethodAttribute]
		public void DeprecatedIsStyleSetterDoesNotRenameReadOnlyProperty ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated'>
				      <method name='isReady' return='bool' visibility='public' final='true' deprecated='not deprecated' />
				      <method name='-deprecated_setReady' managedName='SetReady' return='void' visibility='public' final='true' deprecated='Use setReady' kotlin-deprecated-level='ERROR'>
				        <parameter name='value' type='bool' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (
				"internal delegate sbyte _JniMarshal_PP_B (IntPtr jnienv, IntPtr native__this);\n" +
				"internal delegate void _JniMarshal_PPB_V (IntPtr jnienv, IntPtr native__this, sbyte value);\n" +
				output);
			Assert.Contains ("public bool IsReady {", output);
			Assert.DoesNotContain ("public bool Ready {", output);
		}

		[TestMethodAttribute]
		public void DeprecatedJvmNameDoesNotConflictWithInterfaceExtensionOverload ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				    <class name='String' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated' />
				    <interface name='CharSequence' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='length' return='int' visibility='public' abstract='true' deprecated='not deprecated' />
				    </interface>
				  </package>
				  <package name='com.example'>
				    <interface name='Parser' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='parse' return='int' visibility='public' abstract='true' deprecated='not deprecated'>
				        <parameter name='input' type='java.lang.CharSequence' />
				      </method>
				      <method name='-deprecated_parse' managedName='Parse' return='int' visibility='public' static='true' final='true' deprecated='Use parse' kotlin-deprecated-level='ERROR'>
				        <parameter name='input' type='java.lang.String' />
				      </method>
				    </interface>
				  </package>
				</api>
				""", defaultInterfaceMethods: true).Output;

			Assert.Contains ("static int Parse (string input)", output);
		}

		[TestMethodAttribute]
		public void DeprecatedAliasDoesNotDuplicateSynthesizedInterfaceMethod ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <interface name='Worker' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='doWork' return='int' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated' />
				    </interface>
				    <class name='Client' extends='java.lang.Object' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.Worker' name-generic-aware='com.example.Worker' jni-type='Lcom/example/Worker;' />
				      <method name='-deprecated_doWork' managedName='DoWork' return='int' visibility='public' final='true' deprecated='Use doWork' kotlin-deprecated-level='ERROR' />
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (
				"internal delegate int _JniMarshal_PP_I (IntPtr jnienv, IntPtr native__this);\n" +
				output);
			Assert.DoesNotContain ("Use doWork", output);
		}

		[TestMethodAttribute]
		public void DeprecatedJvmNameDoesNotReplacePropertyGetter ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <class name='Client' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated'>
				      <method name='getCount' return='int' visibility='public' final='true' deprecated='not deprecated' />
				      <method name='-deprecated_count' managedName='Count' return='int' visibility='public' final='true' deprecated='Use count' kotlin-deprecated-level='ERROR' />
				    </class>
				  </package>
				</api>
				""").Output;

			KotlinInlineClassEndToEndTests.AssertCompiles (output);
			Assert.Contains ("public int Count", output);
			Assert.DoesNotContain ("-deprecated_count", output);
		}

		[TestMethodAttribute]
		public void DeprecatedStaticMethodDoesNotCollideWithAbstractStringProperty ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				    <interface name='CharSequence' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='length' return='int' visibility='public' abstract='true' deprecated='not deprecated' />
				    </interface>
				  </package>
				  <package name='com.example'>
				    <interface name='Parser' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='getTitle' return='java.lang.CharSequence' visibility='public' abstract='true' deprecated='not deprecated' />
				      <method name='-deprecated_title' managedName='Title' return='int' visibility='public' static='true' final='true' deprecated='Use title' kotlin-deprecated-level='ERROR' />
				    </interface>
				  </package>
				</api>
				""", defaultInterfaceMethods: true).Output;

			Assert.Contains ("static int InvokeTitle ()", output);
			Assert.Contains ("-deprecated_title.()I", output);
		}

		[TestMethodAttribute]
		public void DeprecatedAliasDoesNotCollideWithAbstractRedeclarationOfDefaultMethod ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				    <class name='String' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated' />
				    <interface name='CharSequence' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='length' return='int' visibility='public' abstract='true' deprecated='not deprecated' />
				    </interface>
				  </package>
				  <package name='com.example'>
				    <interface name='Root' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='title' return='java.lang.CharSequence' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated' />
				    </interface>
				    <interface name='Child' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.Root' name-generic-aware='com.example.Root' jni-type='Lcom/example/Root;' />
				      <method name='title' return='java.lang.CharSequence' visibility='public' abstract='true' static='false' final='false' deprecated='not deprecated' />
				      <method name='-deprecated_title' managedName='TitleFormatted' return='java.lang.String' visibility='public' abstract='true' static='false' final='false' deprecated='Use title' kotlin-deprecated-level='ERROR' />
				    </interface>
				  </package>
				</api>
				""", defaultInterfaceMethods: true).Output;

			Assert.Contains ("TitleFormatted ()", output);
			Assert.DoesNotContain ("-deprecated_title", output);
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
