using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using generator.SourceWriters;
using Java.Interop.Tools.Generator;
using MonoDroid.Generation;
using MonoDroid.Generation.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace generatortests
{
	// dotnet/java-interop#1431 (Phase 2): end-to-end test that drives real
	// Kotlin .class files (compiled by tests/Xamarin.Android.Tools.Bytecode-Tests/
	// kotlin-gradle/) through KotlinFixups -> XmlClassDeclarationBuilder -> JavaTypeSystem adjuster ->
	// XmlApiImporter -> JavaInteropCodeGenerator and asserts the projected C#
	// output uses the generated `readonly partial struct` wrapper types in
	// method signatures while keeping the JNI marshaling on the underlying
	// primitive.
	[TestClassAttribute]
	public class KotlinInlineClassEndToEndTests
	{
		[TestMethod]
		public void GeneratorMarshalsReferenceBackedValueClasses ()
		{
			var xml = BuildApiXmlFromKotlinFixture ("UserId.class", "MaybeName.class", "PayloadId.class", "ReferencePayload.class", "Names.class", "ReferenceValues.class");
			Assert.Contains ("kotlin-inline-class-underlying-jni-type=\"Ljava/lang/String;\"", xml);
			Assert.Contains ("kotlin-inline-class-nullable=\"true\"", xml);
			var output = GenerateCSharp (xml, nullableReferenceTypes: true).Output;
			Assert.Contains ("readonly partial struct UserId", output);
			Assert.Contains ("UserId Echo (Xat.Bytecode.Tests.UserId value)", output);
			Assert.Contains ("UserId? Nullable (Xat.Bytecode.Tests.UserId? value)", output);
			Assert.Contains ("MaybeName Maybe (Xat.Bytecode.Tests.MaybeName value)", output);
			Assert.Contains ("MaybeName? Boxed (Xat.Bytecode.Tests.MaybeName? value)", output);
			Assert.Contains ("PayloadId Payload (Xat.Bytecode.Tests.PayloadId value)", output);
			Assert.Contains ("partial class Names", output);
			Assert.DoesNotContain ("readonly partial struct Names", output);
			Assert.Contains ("int Overload (Xat.Bytecode.Tests.UserId value)", output);
			Assert.Contains ("int Overload (Xat.Bytecode.Tests.UserId? value)", output);
			Assert.Contains ("JNIEnv.NewString (value.Value)", output);
			Assert.Contains ("JNIEnv.NewString (value?.Value)", output);
			Assert.Contains ("\"box-impl\", \"(Ljava/lang/String;)Lxat/bytecode/tests/UserId;\"", output);
			AssertCompiles (output, "Xat.Bytecode.Tests");
		}

		[TestMethod]
		public void GeneratorEmitsBackingDescriptorForStreamValueClass ()
		{
			var output = GenerateCSharp (BuildApiXmlFromKotlinFixture ("InputStreamId.class")).Output;
			Assert.Contains ("const string __KotlinInlineClassUnderlyingJniType = \"Ljava/io/InputStream;\"", output);
		}

		[TestMethod]
		public void GeneratorHandlesNestedValueClassBackingAsBoxedStruct ()
		{
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Inner' static='false' visibility='public' jni-signature='Lcom/example/Inner;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='Ljava/lang/String;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Outer' static='false' visibility='public' jni-signature='Lcom/example/Outer;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='Lcom/example/Inner;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Holder' static='false' visibility='public' jni-signature='Lcom/example/Holder;'>
				      <method abstract='false' deprecated='not deprecated' final='true' name='echo' jni-signature='(Lcom/example/Inner;)Lcom/example/Inner;' native='false' return='com.example.Inner' jni-return='Lcom/example/Inner;' static='false' synchronized='false' visibility='public' kotlin-inline-class-return-jni-type='Lcom/example/Outer;'>
				        <parameter name='value' type='com.example.Inner' jni-type='Lcom/example/Inner;' kotlin-inline-class-jni-type='Lcom/example/Outer;' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			Assert.Contains ("public readonly Com.Example.Inner? Value;", output);
			Assert.Contains ("Com.Example.Inner.ToLocalJniHandle (__value.Value)", output);
			Assert.Contains ("Com.Example.Inner.FromJniHandle", output);
			Assert.Contains ("Com.Example.Outer Echo (Com.Example.Outer value)", output);
			AssertCompiles (output);
		}

		[TestMethodAttribute]
		public void GeneratorKeepsPeerHandlingWhenNoValueClassStructExists ()
		{
			// class-parse may stamp a reference from another library that is not a value class.
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Holder' static='false' visibility='public' jni-signature='Lcom/example/Holder;'>
				      <method abstract='false' deprecated='not deprecated' final='true' name='use' jni-signature='(Lcom/example/Holder;)V' native='false' return='void' jni-return='V' static='false' synchronized='false' visibility='public'>
				        <parameter name='value' type='com.example.Holder' jni-type='Lcom/example/Holder;' kotlin-inline-class-jni-type='Lcom/example/Holder;' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			Assert.Contains ("global::System.GC.KeepAlive (value);", output);
		}

		[TestMethodAttribute]
		public void GeneratorBindsValueClassMembers ()
		{
			var xml = BuildApiXmlFromKotlinFixture ("MemberLength.class", "MemberLength$Companion.class", "MemberCalculator.class");
			var output = GenerateCSharp (xml, nullableReferenceTypes: true).Output;

			Assert.Contains ("MemberLength Doubled ()", output);
			Assert.Contains ("MemberLength Plus (Xat.Bytecode.Tests.MemberLength other)", output);
			Assert.Contains ("MemberLength Plus (double other)", output);
			Assert.Contains ("bool IsZero", output);
			Assert.Contains ("public bool Ready {", output);
			Assert.DoesNotContain ("public void SetReady (", output);
			Assert.Contains ("int Rounded", output);
			Assert.Contains ("MemberLength Checked", output);
			Assert.DoesNotContain ("void SetChecked", output);
			Assert.Contains ("MemberLength OrOther (Xat.Bytecode.Tests.MemberLength? other)", output);
			Assert.Contains ("string Describe (string prefix)", output);
			Assert.Contains ("MemberLength Scale (double __this)", output);
			Assert.Contains ("MemberLength AddReceiver (Xat.Bytecode.Tests.MemberLength obj)", output);
			Assert.Contains ("int Compute ()", output);
			Assert.Contains ("int Compute (double other)", output);
			Assert.DoesNotContain (" Create (", output);
			Assert.DoesNotContain (" Hidden (", output);
			Assert.DoesNotContain (" Secret (", output);
			Assert.DoesNotContain ("Box_impl", output);
			Assert.DoesNotContain (" HashCode (", output);
			AssertCompiles ("delegate int _JniMarshal_PPD_I (IntPtr env, IntPtr obj, double value);\n" + output, "Xat.Bytecode.Tests");
		}

		[TestMethodAttribute]
		public void GeneratorHonorsMetadataPropertyNamesForValueClassMembers ()
		{
			var doc = XDocument.Parse (BuildApiXmlFromKotlinFixture ("MemberLength.class", "MemberLength$Companion.class", "MemberCalculator.class"));
			var klass = doc.Descendants ("class").Single (c => (string) c.Attribute ("name") == "MemberLength");
			var getter = klass.Elements ("method").Single (m => ((string) m.Attribute ("name")).StartsWith ("getChecked", StringComparison.Ordinal));
			var setter = klass.Elements ("method").Single (m => ((string) m.Attribute ("name")).StartsWith ("setChecked", StringComparison.Ordinal));
			getter.SetAttributeValue ("propertyName", "Validated");
			setter.SetAttributeValue ("propertyName", "Validated");
			klass.Elements ("method").Single (m => ((string) m.Attribute ("name")).StartsWith ("isZero", StringComparison.Ordinal)).SetAttributeValue ("propertyName", "");

			var output = GenerateCSharp (doc.ToString (), nullableReferenceTypes: true).Output;

			Assert.Contains ("public Xat.Bytecode.Tests.MemberLength Validated {", output);
			Assert.DoesNotContain ("public void SetChecked (", output);
			Assert.DoesNotContain ("public bool IsZero {", output);
			Assert.Contains ("public bool IsZero ()", output);
		}

		[TestMethodAttribute]
		public void DeprecatedJvmNameDoesNotSuppressInlineClassProperty ()
		{
			var doc = XDocument.Parse (BuildApiXmlFromKotlinFixture ("MemberLength.class", "MemberLength$Companion.class", "MemberCalculator.class"));
			var klass = doc.Descendants ("class").Single (c => (string) c.Attribute ("name") == "MemberLength");
			var getter = klass.Elements ("method").Single (m => ((string) m.Attribute ("name")).StartsWith ("getChecked", StringComparison.Ordinal));
			var alias = new XElement (getter);
			alias.SetAttributeValue ("name", "-deprecated_checked");
			alias.SetAttributeValue ("managedName", "Checked");
			alias.SetAttributeValue ("deprecated", "Use checked");
			alias.SetAttributeValue ("kotlin-deprecated-level", "ERROR");
			klass.Add (alias);

			var output = GenerateCSharp (doc.ToString ()).Output;

			Assert.Contains ("public Xat.Bytecode.Tests.MemberLength Checked {", output);
			Assert.DoesNotContain ("Checked (", output);
		}

		[TestMethodAttribute]
		public void DeprecatedInlineAliasesUseEmittedManagedSignatures ()
		{
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Counter' static='false' visibility='public' jni-signature='Lcom/example/Counter;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='I'>
				      <method abstract='false' deprecated='not deprecated' final='true' name='getCount-impl' managedName='GetCount' jni-signature='(I)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='true' name='invokeCount-impl' managedName='InvokeCount' jni-signature='(II)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				        <parameter name='index' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='Use count' kotlin-deprecated-level='ERROR' final='true' name='-deprecated_count-impl' managedName='Count' jni-signature='(II)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				        <parameter name='index' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='Use echo' kotlin-deprecated-level='ERROR' final='true' name='-deprecated_echo-impl' managedName='Echo' jni-signature='(ILjava/lang/String;)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				        <parameter name='value' type='java.lang.String' jni-type='Ljava/lang/String;' not-null='false' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='true' name='echo-impl' managedName='Echo' jni-signature='(ILjava/lang/String;)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				        <parameter name='value' type='java.lang.String' jni-type='Ljava/lang/String;' not-null='true' />
				      </method>
				    </class>
				  </package>
				</api>
				""", nullableReferenceTypes: true).Output;

			AssertCompiles (output);
			Assert.DoesNotContain ("-deprecated_count-impl", output);
			Assert.DoesNotContain ("-deprecated_echo-impl", output);
			Assert.AreEqual (1, Regex.Matches (output, @"public int InvokeCount \(int index\)").Count);
			Assert.AreEqual (1, Regex.Matches (output, @"public int Echo \(string value\)").Count);
		}

		[TestMethodAttribute]
		public void DeprecatedInlineAliasDoesNotConflictWithRenamedProperty ()
		{
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Counter' static='false' visibility='public' jni-signature='Lcom/example/Counter;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='I'>
				      <method abstract='false' deprecated='not deprecated' final='true' name='getCount-impl' managedName='GetCount' jni-signature='(I)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='true' name='getInvokeCount-impl' managedName='GetInvokeCount' jni-signature='(I)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='Use count' kotlin-deprecated-level='ERROR' final='true' name='-deprecated_count-impl' managedName='Count' jni-signature='(II)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				        <parameter name='index' type='int' jni-type='I' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			AssertCompiles (output);
			Assert.Contains ("public int InvokeCount {", output);
			Assert.DoesNotContain ("-deprecated_count-impl", output);
		}

		[TestMethodAttribute]
		public void DeprecatedInlineAliasUsesAdjustedCharSequenceName ()
		{
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Counter' static='false' visibility='public' jni-signature='Lcom/example/Counter;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='I'>
				      <method abstract='false' deprecated='not deprecated' final='true' name='title-impl' managedName='Title' jni-signature='(I)Ljava/lang/CharSequence;' native='false' return='java.lang.CharSequence' jni-return='Ljava/lang/CharSequence;' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='Use title' kotlin-deprecated-level='ERROR' final='true' name='-deprecated_title-impl' managedName='TitleFormatted' jni-signature='(I)Ljava/lang/String;' native='false' return='java.lang.String' jni-return='Ljava/lang/String;' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			AssertCompiles (output);
			Assert.AreEqual (1, Regex.Matches (output, @"public Java\.Lang\.ICharSequence TitleFormatted \(\)").Count);
			Assert.DoesNotContain ("-deprecated_title-impl", output);
		}

		[TestMethodAttribute]
		public void DeprecatedInlineSetterAliasSurvivesPropertyProjection ()
		{
			const string alias = """
				      <method abstract='false' deprecated='Use setCount' kotlin-deprecated-level='ERROR' final='true' name='-deprecated_setCount-impl' managedName='SetCount' jni-signature='(II)V' native='false' return='void' jni-return='V' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				        <parameter name='value' type='int' jni-type='I' />
				      </method>
				""";
			const string getter = """
				      <method abstract='false' deprecated='not deprecated' final='true' name='getCount-impl' managedName='GetCount' jni-signature='(I)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				""";
			const string setter = """
				      <method abstract='false' deprecated='not deprecated' final='true' name='setCount-impl' managedName='SetCount' jni-signature='(II)V' native='false' return='void' jni-return='V' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				        <parameter name='value' type='int' jni-type='I' />
				      </method>
				""";

			foreach (var methods in new[] { alias + getter + setter, getter + setter + alias }) {
				var output = GenerateCSharp ($"""
					<api>
					  <package name='java.lang' jni-name='java/lang'>
					    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
					  </package>
					  <package name='com.example' jni-name='com/example'>
					    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Counter' static='false' visibility='public' jni-signature='Lcom/example/Counter;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='I'>
					{methods}
					    </class>
					  </package>
					</api>
					""").Output;

				AssertCompiles (output);
				Assert.Contains ("public int Count {", output);
				Assert.Contains ("setCount-impl", output);
				Assert.AreEqual (1, Regex.Matches (output, @"public void SetCount \(int value\)").Count);
				Assert.AreEqual (1, Regex.Matches (output, @"\[global::System\.Obsolete \(@""Use setCount"", error: true\)\]\s+public void SetCount \(int value\)").Count);
			}
		}

		[TestMethodAttribute]
		public void DeprecatedInlineGetterDoesNotReplaceIsStyleProperty ()
		{
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Counter' static='false' visibility='public' jni-signature='Lcom/example/Counter;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='I'>
				      <method abstract='false' deprecated='Use isReady' kotlin-deprecated-level='ERROR' final='true' name='-deprecated_getReady-impl' managedName='GetReady' jni-signature='(I)Z' native='false' return='bool' jni-return='Z' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='true' name='isReady-impl' managedName='IsReady' jni-signature='(I)Z' native='false' return='bool' jni-return='Z' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='true' name='setReady-impl' managedName='SetReady' jni-signature='(IZ)V' native='false' return='void' jni-return='V' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				        <parameter name='value' type='bool' jni-type='Z' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			AssertCompiles (output);
			Assert.Contains ("public bool Ready {", output);
			Assert.DoesNotContain ("public bool IsReady ()", output);
		}

		[TestMethodAttribute]
		public void DeprecatedInlineGetterDoesNotCreateDuplicateProperty ()
		{
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Counter' static='false' visibility='public' jni-signature='Lcom/example/Counter;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='I'>
				      <method abstract='false' deprecated='Use count' kotlin-deprecated-level='ERROR' final='true' name='-deprecated_getCount-impl' managedName='GetCount' jni-signature='(I)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='Use count' kotlin-deprecated-level='ERROR' final='true' name='-deprecated_count-impl' managedName='Count' jni-signature='(I)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			AssertCompiles (output);
			Assert.DoesNotContain ("public int Count {", output);
		}

		[TestMethodAttribute]
		public void DeprecatedInlineAliasIsRemovedBeforeInvokeRenaming ()
		{
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' name='HasCount' static='false' visibility='public' jni-signature='Lcom/example/HasCount;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getCount' managedName='GetCount' jni-signature='()I' native='false' return='int' jni-return='I' static='false' synchronized='false' visibility='public' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Counter' static='false' visibility='public' jni-signature='Lcom/example/Counter;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='I'>
				      <implements name='com.example.HasCount' name-generic-aware='com.example.HasCount' />
				      <method abstract='false' deprecated='not deprecated' final='true' name='getCount' managedName='GetCount' jni-signature='()I' native='false' return='int' jni-return='I' static='false' synchronized='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='true' name='getCount-impl' managedName='GetCount' jni-signature='(I)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='Use count' kotlin-deprecated-level='ERROR' final='true' name='-deprecated_count-impl' managedName='Count' jni-signature='(I)I' native='false' return='int' jni-return='I' static='true' synchronized='false' visibility='public'>
				        <parameter name='self' type='int' jni-type='I' />
				      </method>
				    </class>
				  </package>
				</api>
				""").Output;

			AssertCompiles ("internal delegate int _JniMarshal_PP_I (IntPtr jnienv, IntPtr native__this);\n" + output);
			Assert.DoesNotContain ("public int InvokeCount ()", output);
		}

		[TestMethodAttribute]
		public void GeneratorProjectsRealKotlinInlineClassesAsStructs ()
		{
			var apiXml = BuildApiXmlFromKotlinFixture ();

			// Sanity: api.xml carries the Phase 2 attributes class-parse emits.
			Assert.Contains ("kotlin-inline-class=\"true\"", apiXml);
			Assert.Contains ("kotlin-inline-class-jni-type=\"Lxat/bytecode/tests/MyColor;\"", apiXml);
			Assert.Contains ("kotlin-inline-class-return-jni-type=\"Lxat/bytecode/tests/MyDp;\"", apiXml);

			var (output, gens) = GenerateCSharp (apiXml);

			// MyColor / MyAlpha / MyDp must be projected as readonly partial structs.
			Assert.Contains ("readonly partial struct MyColor", output);
			Assert.Contains ("readonly partial struct MyAlpha", output);
			Assert.Contains ("readonly partial struct MyDp", output);

			// Underlying-primitive marshaling: MyColor/MyAlpha back J (long),
			// MyDp backs F (float).
			Assert.Contains ("public static implicit operator long (MyColor", output);
			Assert.Contains ("public static implicit operator MyColor (long", output);
			Assert.Contains ("public static implicit operator float (MyDp", output);

			// Widgets.tint(MyColor) / tint(MyAlpha) / tint(MyDp) overloads must
			// project the inline-class param in the C# signature. The Kotlin
			// compiler mangles the JVM names for inline-class binary compat
			// (e.g. `tint-Rn_QMJI`); we recover the unmangled name so they
			// emit as plain C# overloads distinguished by struct type.
			Assert.Contains ("Tint (Xat.Bytecode.Tests.MyColor color)", output);
			Assert.Contains ("Tint (Xat.Bytecode.Tests.MyAlpha alpha)", output);
			Assert.Contains ("Tint (Xat.Bytecode.Tests.MyDp dp)", output);

			// Widgets.pad(MyDp): MyDp -> the return type uses MyDp.
			Assert.Contains ("Xat.Bytecode.Tests.MyDp Pad (Xat.Bytecode.Tests.MyDp dp)", output);
			Assert.Contains ("Xat.Bytecode.Tests.MyDp Pad (Xat.Bytecode.Tests.MyDp dp1, Xat.Bytecode.Tests.MyDp dp2)", output);

			// Widgets.tintColor: MyColor -> a Kotlin `var` typed as an inline
			// class projects as a C# property typed as the wrapper struct, with
			// the getter/setter still marshaling the underlying primitive (long)
			// across JNI. This exercises the KotlinFixups.FixupProperty path.
			Assert.Contains ("Xat.Bytecode.Tests.MyColor TintColor", output);

			// And the JVM-mangled hash-suffix names must NOT leak into the
			// generated C# (regression guard for the unmangling path).
			Assert.DoesNotContain ("Tint_", output, StringComparison.Ordinal);
			Assert.DoesNotContain ("Pad_", output, StringComparison.Ordinal);

			// And no `Java.Lang.Object`-derived peer class for the inline classes
			// (the wrapper struct fully replaces the peer-class binding).
			Assert.DoesNotContain ("public partial class MyColor", output, StringComparison.Ordinal);
			Assert.DoesNotContain ("public partial class MyAlpha", output, StringComparison.Ordinal);
			Assert.DoesNotContain ("public partial class MyDp", output, StringComparison.Ordinal);

			// All three inline classes survived as ClassGen entries with the
			// IsKotlinInlineClass flag set.
			Assert.IsTrue (gens.OfType<ClassGen> ().Count (g => g.IsKotlinInlineClass) >= 3,
				$"Expected at least 3 inline-class ClassGens, generator output was:\n{output}");
		}

		[TestMethodAttribute]
		public void GeneratorMarshalsBoxedKotlinInlineClasses ()
		{
			var output = GenerateCSharp (BuildApiXmlFromKotlinFixture (), nullableReferenceTypes: true).Output;

			Assert.Contains ("\"box-impl\", \"(J)Lxat/bytecode/tests/MyColor;\"", output);
			Assert.Contains ("\"unbox-impl\", \"()J\"", output);

			// Only MyDp has an `init` block, so only its constructor calls `constructor-impl`,
			// and its conversion from the primitive is explicit.
			Assert.Contains ("public MyDp (float value) { Value = ConstructorImpl (value); }", output);
			Assert.Contains ("\"constructor-impl\", \"(F)F\"", output);
			Assert.Contains ("public static explicit operator MyDp (float value)", output);
			Assert.Contains ("public MyColor (long value) { Value = value; }", output);
			Assert.DoesNotContain ("\"constructor-impl\", \"(J)J\"", output);

			// Values from Java skip the `init` block, which Kotlin already ran.
			Assert.Contains ("return Xat.Bytecode.Tests.MyDp.FromJniValue (__rm);", output);

			// Kotlin `MyColor?` is passed boxed.
			Assert.Contains ("Xat.Bytecode.Tests.MyColor? MaybeColor (Xat.Bytecode.Tests.MyColor? color)", output);
			Assert.Contains ("Xat.Bytecode.Tests.MyColor.ToLocalJniHandle (color)", output);
			Assert.DoesNotContain ("color!", output);
			Assert.Contains ("Xat.Bytecode.Tests.MyColor.FromJniHandle (__rm.Handle, JniHandleOwnership.TransferLocalRef);", output);

			// Java calls back into C# with a boxed value.
			Assert.Contains ("Xat.Bytecode.Tests.MyColor.ToLocalJniHandle (__this.OnColor (color))", output);
			Assert.Contains ("var dp = Xat.Bytecode.Tests.MyDp.FromJniValue (native_dp);", output);
			Assert.Contains ("return __this.OnDp (dp);", output);

			Assert.Contains ("IList<Xat.Bytecode.Tests.MyColor> Colors (System.Collections.Generic.IList<Xat.Bytecode.Tests.MyColor> colors)", output);
			Assert.Contains ("MyColor.ToLocalJniListHandle (colors)", output);
			Assert.Contains ("MyColor.FromJniListHandle (__rm.Handle, JniHandleOwnership.TransferLocalRef)", output);

			// @JvmName: C# uses the Kotlin name, and JNI uses the @JvmName.
			Assert.MatchesRegex (@"Register \(""computeUInt"", ""\(I\)V"", """"\)\]\s+public void Compute \(uint x\)", output);
			Assert.MatchesRegex (@"Register \(""compute"", ""\(I\)V"", """"\)\]\s+public void Compute \(int x\)", output);
			Assert.MatchesRegex (@"Register \(""tintColor"", ""\(J\)V"", """"\)\]\s+public void TintWith \(Xat.Bytecode.Tests.MyColor color\)", output);
		}

		[TestMethodAttribute]
		public void GeneratorMarshalsValueClassLists ()
		{
			var api = BuildApiXmlFromKotlinFixture ("ListItem.class", "ValueClassLists.class", "ValueClassListCallback.class");
			var output = GenerateCSharp (api, nullableReferenceTypes: true).Output;

			Assert.Contains ("IList<Xat.Bytecode.Tests.ListItem> Echo (System.Collections.Generic.IList<Xat.Bytecode.Tests.ListItem>", output);
			Assert.Contains ("ListItem.ToLocalJniListHandle (values)", output);
			Assert.Contains ("ListItem.FromJniListHandle (__rm.Handle, JniHandleOwnership.TransferLocalRef)", output);
			Assert.Contains ("ListItem.FromJniListHandle (native_values, JniHandleOwnership.DoNotTransfer)", output);
			Assert.Contains ("ListItem.ToLocalJniListHandle (__this.Echo (", output);
			Assert.Contains ("IList<System.Collections.Generic.IList<Java.Lang.Object>> Nested", output);
			Assert.Contains ("IList<Java.Lang.Object>[] Array", output);
			Assert.Contains ("ICollection<Java.Lang.Object> Collection", output);
			AssertCompiles ("delegate global::System.IntPtr _JniMarshal_PPL_L (global::System.IntPtr env, global::System.IntPtr self, global::System.IntPtr values);\n" + output, "Xat.Bytecode.Tests");
		}

		[TestMethodAttribute]
		public void GeneratorHandlesNestedFieldAndArrayKotlinInlineClasses ()
		{
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Outer' static='false' visibility='public' jni-signature='Lcom/example/Outer;'>
				      <field deprecated='not deprecated' final='false' name='color' jni-signature='Lcom/example/Outer$Inner;' static='false' transient='false' type='com.example.Outer.Inner' visibility='public' volatile='false' />
				      <method abstract='false' deprecated='not deprecated' final='true' name='maybe' jni-signature='(Lcom/example/Outer$Inner;)Lcom/example/Outer$Inner;' native='false' return='com.example.Outer.Inner' jni-return='Lcom/example/Outer$Inner;' static='false' synchronized='false' visibility='public'>
				        <parameter name='value' type='com.example.Outer.Inner' jni-type='Lcom/example/Outer$Inner;' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='true' name='all' jni-signature='([Lcom/example/Outer$Inner;)V' native='false' return='void' jni-return='V' static='false' synchronized='false' visibility='public'>
				        <parameter name='values' type='com.example.Outer.Inner[]' jni-type='[Lcom/example/Outer$Inner;' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='true' name='unsigned' jni-signature='()I' native='false' return='uint' jni-return='I' static='false' synchronized='false' visibility='public' kotlin-inline-class-return-jni-type='Lcom/example/Outer$Inner;' />
				      <method abstract='false' deprecated='not deprecated' final='true' name='companion' jni-signature='()Lcom/example/Outer$Inner$Companion;' native='false' return='com.example.Outer.Inner.Companion' jni-return='Lcom/example/Outer$Inner$Companion;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Outer.Inner' static='true' visibility='public' jni-signature='Lcom/example/Outer$Inner;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='I' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Outer.Inner.Companion' static='true' visibility='public' jni-signature='Lcom/example/Outer$Inner$Companion;' />
				  </package>
				</api>
				""", nullableReferenceTypes: true).Output;

			// A nested value class is a struct too.
			Assert.Contains ("readonly partial struct Inner", output);
			Assert.Contains ("Com.Example.Outer.Inner? Maybe (Com.Example.Outer.Inner? value)", output);

			// A Java field of a value-class type is marshaled through the boxing helpers.
			Assert.Contains ("Com.Example.Outer.Inner.FromJniHandle (__v.Handle, JniHandleOwnership.TransferLocalRef);", output);
			Assert.DoesNotContain ("GetObject<Com.Example.Outer.Inner>", output);

			// Arrays of value classes can't be marshaled, so the member is skipped.
			Assert.DoesNotContain (" All (", output);

			// A `uint` (for example from Metadata.xml) is not the struct's `int`, so it is not projected.
			Assert.Contains ("uint Unsigned ()", output);

			// The struct writer emits no nested types, so members that use them are skipped.
			Assert.DoesNotContain ("Companion", output);

			AssertCompiles (output);
		}

		[TestMethodAttribute]
		public void GeneratorFallsBackWhenKotlinInlineClassCannotBeProjected ()
		{
			var output = GenerateCSharp ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Value' static='false' visibility='public' jni-signature='Lcom/example/Value;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='I' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Color' static='false' visibility='public' jni-signature='Lcom/example/Color;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Alpha' static='false' visibility='public' jni-signature='Lcom/example/Alpha;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='Widgets' static='false' visibility='public' jni-signature='Lcom/example/Widgets;'>
				      <method abstract='false' deprecated='not deprecated' final='true' name='tint-aaaaaaa' jni-signature='(J)V' native='false' return='void' jni-return='V' static='false' synchronized='false' visibility='public'>
				        <parameter name='color' type='long' jni-type='J' kotlin-inline-class-jni-type='Lcom/example/Color;' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='true' name='tint-bbbbbbb' jni-signature='(J)V' native='false' return='void' jni-return='V' static='false' synchronized='false' visibility='public'>
				        <parameter name='alpha' type='long' jni-type='J' kotlin-inline-class-jni-type='Lcom/example/Alpha;' />
				      </method>
				    </class>
				  </package>
				</api>
				""", nullableReferenceTypes: true).Output;

			// A struct named `Value` cannot have a `Value` field (CS0542), so it stays a class.
			Assert.Contains ("public sealed partial class Value", output);

			// `Color` and `Alpha` are classes, as from an older binding, so the parameters stay
			// `long`, and the colliding mangled overload is removed as without value classes.
			Assert.AreEqual (1, Regex.Matches (output, @"void Tint \(long").Count, output);

			AssertCompiles (output);
		}

		// The test output has no file headers, so add what generated files start with.
		internal static void AssertCompiles (string output, string ns = "Com.Example")
		{
			var source = "#nullable enable\nusing System;\nusing Android.Runtime;\nusing Java.Interop;\nnamespace " + ns + " {\n" + output + "\n}";
			var streamAdapter = """
				namespace Android.Runtime {
					public static class InputStreamAdapter {
						public static global::System.IntPtr ToLocalJniHandle (global::System.IO.Stream value) => global::System.IntPtr.Zero;
					}
					public static class InputStreamInvoker {
						public static global::System.IO.Stream FromJniHandle (global::System.IntPtr handle, global::Android.Runtime.JniHandleOwnership ownership) => throw new global::System.NotImplementedException ();
					}
				}
				""";
			Compiler.CompileSources (new [] { source, streamAdapter }, out bool hasErrors, out string errors);
			Assert.IsFalse (hasErrors, errors);
		}

		// Run the kotlin-gradle .class files through KotlinFixups and
		// XmlClassDeclarationBuilder to produce the same api.xml the generator
		// would normally consume off disk.
		static string BuildApiXmlFromKotlinFixture ()
			=> BuildApiXmlFromKotlinFixture ("MyColor.class", "MyAlpha.class", "MyDp.class", "Widgets.class", "ColorCallback.class");

		internal static string BuildApiXmlFromKotlinFixture (params string [] resources)
		{
			var classes = resources.Select (LoadClassFile).ToList ();
			Xamarin.Android.Tools.Bytecode.KotlinFixups.Fixup (classes);

			var classPath = new ClassPath { ApiSource = "class-parse" };
			foreach (var c in classes)
				classPath.Add (c);

			var sw = new StringWriter ();
			classPath.SaveXmlDescription (sw);
			var xml = sw.ToString ();

			// XmlApiImporter needs java.lang.Object in the symbol table so the
			// generated peer types (and their RetVal/Parameter symbols) resolve
			// during Validate. Splice a minimal stub package into the api root.
			var doc = XDocument.Parse (xml);
			doc.Root.AddFirst (XElement.Parse (
				"<package name='java.lang' jni-name='java/lang'>" +
				"<class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />" +
				"</package>"));

			// Like CodeGenerator, run class-parse output through the JavaTypeSystem adjuster.
			// These reference types come from the reference API and assemblies in a real build.
			var references = Java.Interop.Tools.JavaTypeSystem.JavaXmlApiImporter.ParseString (
				"<api><package name='java.lang' jni-name='java/lang'>" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />" +
				"<interface deprecated='not deprecated' name='CharSequence' static='false' visibility='public' jni-signature='Ljava/lang/CharSequence;' />" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='Integer' static='false' visibility='public' jni-signature='Ljava/lang/Integer;' />" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='StringBuilder' static='false' visibility='public' jni-signature='Ljava/lang/StringBuilder;' />" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='Long' static='false' visibility='public' jni-signature='Ljava/lang/Long;' />" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='Boolean' static='false' visibility='public' jni-signature='Ljava/lang/Boolean;' />" +
				"</package><package name='java.io' jni-name='java/io'>" +
				"<class abstract='true' deprecated='not deprecated' extends='java.lang.Object' final='false' name='InputStream' static='false' visibility='public' jni-signature='Ljava/io/InputStream;' />" +
				"</package><package name='kotlin.jvm.functions' jni-name='kotlin/jvm/functions'>" +
				"<interface deprecated='not deprecated' name='Function0' static='false' visibility='public' jni-signature='Lkotlin/jvm/functions/Function0;'><typeParameters><typeParameter name='R' /></typeParameters></interface>" +
				"<interface deprecated='not deprecated' name='Function1' static='false' visibility='public' jni-signature='Lkotlin/jvm/functions/Function1;'><typeParameters><typeParameter name='P1' /><typeParameter name='R' /></typeParameters></interface>" +
				"<interface deprecated='not deprecated' name='Function2' static='false' visibility='public' jni-signature='Lkotlin/jvm/functions/Function2;'><typeParameters><typeParameter name='P1' /><typeParameter name='P2' /><typeParameter name='R' /></typeParameters></interface>" +
				"</package><package name='java.util' jni-name='java/util'>" +
				"<interface deprecated='not deprecated' name='List' static='false' visibility='public' jni-signature='Ljava/util/List;'>" +
				"<typeParameters><typeParameter name='E' /></typeParameters>" +
				"</interface>" +
				"<interface deprecated='not deprecated' name='Collection' static='false' visibility='public' jni-signature='Ljava/util/Collection;'>" +
				"<typeParameters><typeParameter name='E' /></typeParameters>" +
				"</interface></package><package name='kotlin' jni-name='kotlin'>" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' />" +
				"</package><package name='kotlin.coroutines' jni-name='kotlin/coroutines'>" +
				"<interface deprecated='not deprecated' name='Continuation' static='false' visibility='public' jni-signature='Lkotlin/coroutines/Continuation;'>" +
				"<typeParameters><typeParameter name='T' /></typeParameters>" +
				"</interface></package></api>");
			var types = new Java.Interop.Tools.JavaTypeSystem.Models.JavaTypeCollection ();
			foreach (var reference in references.TypesFlattened.Values)
				types.AddReferencedType (reference);
			Java.Interop.Tools.JavaTypeSystem.JavaXmlApiImporter.ParseString (doc.ToString (), types);
			types.ResolveCollection ();
			var adjusted = new StringWriter ();
			using (var xw = System.Xml.XmlWriter.Create (adjusted))
				Java.Interop.Tools.JavaTypeSystem.JavaXmlApiExporter.Save (types, xw);
			return adjusted.ToString ();
		}

		static ClassFile LoadClassFile (string resource)
		{
			var assembly = typeof (KotlinInlineClassEndToEndTests).Assembly;
			var name = assembly.GetManifestResourceNames ()
				.FirstOrDefault (n => n.EndsWith ("." + resource, System.StringComparison.OrdinalIgnoreCase))
				?? throw new FileNotFoundException ($"Embedded resource '{resource}' not found.");
			using (var stream = assembly.GetManifestResourceStream (name))
				return new ClassFile (stream);
		}

		// Drive the parsed api.xml through XmlApiImporter + Validate + the
		// JavaInteropCodeGenerator to produce the C# binding text.
		// Returns a tuple rather than using `out`: MSTest.SourceGeneration rejects `out` parameters on members of test classes (AOTSG0005).
		internal static (string Output, List<GenBase> Gens) GenerateCSharp (string apiXml, bool nullableReferenceTypes = false, bool defaultInterfaceMethods = false, bool useGlobal = false, IEnumerable<string> shippedApi = null, bool includeFunctionalInterfaceAdapters = false, Action<CodeGenerationOptions> addReferences = null, bool extensionMembers = false)
		{
			var options = new CodeGenerationOptions { SupportNullableReferenceTypes = nullableReferenceTypes, SupportDefaultInterfaceMethods = defaultInterfaceMethods, UseGlobal = useGlobal, SupportExtensionMembers = extensionMembers };
			if (shippedApi != null)
				options.CompatibilityApi = new ShippedApi (shippedApi);
			addReferences?.Invoke (options);
			var sb = new System.Text.StringBuilder ();
			var writer = new StringWriter (sb);
			var generator = new JavaInteropCodeGenerator (writer, options);

			var doc = XDocument.Parse (apiXml);
			var gens = XmlApiImporter.Parse (doc, options);

			// Like CodeGenerator.AddTypeToTable, include nested types.
			void AddType (GenBase gen)
			{
				options.SymbolTable.AddType (gen);
				foreach (var nested in gen.NestedTypes)
					AddType (nested);
			}
			foreach (var gen in gens)
				AddType (gen);

			foreach (var gen in gens)
				gen.FixupAccessModifiers (options);

			// dotnet/java-interop#1431 (Phase 2): match the real CodeGenerator
			// pipeline (see CodeGenerator.cs line 209), which runs
			// Java.Interop.Tools.Generator.Transformation.KotlinFixups.Fixup
			// (including RemoveCollidingSiblings) before Validate. Without
			// this, the test would mask the interaction between Phase 1's
			// mangled-name dedup and Phase 2's inline-class projection.
			Java.Interop.Tools.Generator.Transformation.KotlinFixups.Fixup (gens, options);

			foreach (var gen in gens)
				gen.Validate (options, new GenericParameterDefinitionList (), generator.Context);

			foreach (var gen in gens)
				gen.FillProperties ();
			Java.Interop.Tools.Generator.Transformation.KotlinFixups.RemoveCollidingDeprecatedPropertyAliases (gens, options);

			var cache = new AncestorDescendantCache (gens);
			foreach (var gen in gens)
				gen.UpdateEnums (options, cache);

			foreach (var gen in gens)
				gen.FixupMethodOverrides (options);
			if (options.SupportNullableReferenceTypes || options.SupportDefaultInterfaceMethods)
				foreach (var gen in gens)
					gen.FixupInterfaceMethodNullability (options);
			foreach (var gen in gens)
				gen.FixupExplicitImplementation ();
			Java.Interop.Tools.Generator.Transformation.SealedProtectedFixups.Fixup (gens);
			Java.Interop.Tools.Generator.Transformation.KotlinFixups.RemoveCollidingDeprecatedAliases (gens, options);

			var info = new GenerationInfo ("", "", "MyAssembly");
			foreach (var gen in gens) {
				generator.Context.ContextTypes.Push (gen);
				generator.WriteType (gen, string.Empty, info);
				generator.Context.ContextTypes.Pop ();
			}

			if (includeFunctionalInterfaceAdapters && options.FunctionalInterfaces.Count > 0) {
				var path = Path.Combine (Path.GetTempPath (), $"FunctionalInterfaceTests-{Guid.NewGuid ():N}");
				try {
					var adapterInfo = new GenerationInfo (path, "", "MyAssembly");
					FunctionalInterfaceAdapter.Generate (options, adapterInfo);
					sb.AppendLine (File.ReadAllText (Path.Combine (path, options.GetFileName ("__FunctionalInterfaces__") + ".cs")));
				} finally {
					if (Directory.Exists (path))
						Directory.Delete (path, recursive: true);
				}
			}

			return (sb.ToString (), gens);
		}
	}
}
