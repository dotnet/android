using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using generator.SourceWriters;
using Java.Interop.Tools.Generator;
using MonoDroid.Generation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Xamarin.SourceWriter;

namespace generatortests
{
	[TestClassAttribute]
	class XAJavaInteropCodeGeneratorTests : CodeGeneratorTests
	{
		[TestMethodAttribute]
		public void WriteMethodJniSignatureOverrides ()
		{
			var api = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='BaseListener' static='false' visibility='public' jni-signature='Lcom/example/BaseListener;' />
				    <interface abstract='true' deprecated='not deprecated' final='false' name='TypedListener' static='false' visibility='public' jni-signature='Lcom/example/TypedListener;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Slider' static='false' visibility='public' jni-signature='Lcom/example/Slider;' />
				  </package>
				</api>
				""";
			var metadata = """
				<metadata>
				  <add-node path="/api/package[@name='com.example']/class[@name='Slider']">
				      <method abstract='false' deprecated='not deprecated' final='false' name='addOnChangeListener' jni-signature='(Lcom/example/BaseListener;)V' return='void' static='false' visibility='public'>
				        <parameter name='listener' type='com.example.TypedListener' jni-type='Lcom/example/BaseListener;' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='false' name='removeOnChangeListener' return='void' static='false' visibility='public'>
				        <parameter name='listener' type='com.example.TypedListener' jni-type='Lcom/example/BaseListener;' />
				      </method>
				  </add-node>
				</metadata>
				""";
			var apiDocument = new ApiXmlDocument (XDocument.Parse (api), "37", 0);
			apiDocument.ApplyFixupFile (new FixupXmlDocument (XDocument.Parse (metadata)));

			var gens = ParseApiDefinition (apiDocument.ApiDocument.ToString ());
			var klass = gens.Single (g => g.Name == "Slider");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var source = writer.ToString ();
			Assert.IsTrue (source.Contains ("addOnChangeListener.(Lcom/example/BaseListener;)V"), source);
			Assert.IsTrue (source.Contains ("removeOnChangeListener.(Lcom/example/BaseListener;)V"), source);
			Assert.IsTrue (source.Contains ("AddOnChangeListener (Com.Example.ITypedListener"), source);
		}

		[TestMethodAttribute]
		public void WriteJavaDeprecatedForRemoval ()
		{
			// `deprecated` values as class-parse writes them for Java `@Deprecated (forRemoval = true, …)`
			var api = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Legacy' static='false' visibility='public' jni-signature='Lcom/example/Legacy;'>
				      <method abstract='false' deprecated='This API is deprecated since 2.0 and will be removed in a future version.' final='false' name='removed' jni-signature='()V' return='void' static='false' visibility='public' />
				      <method abstract='false' deprecated='This API will be removed in a future version.' final='false' name='kept' jni-signature='()V' return='void' static='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";
			var metadata = """
				<metadata>
				  <attr path="/api/package[@name='com.example']/class[@name='Legacy']/method[@name='kept']" name="deprecated">not deprecated</attr>
				</metadata>
				""";
			var apiDocument = new ApiXmlDocument (XDocument.Parse (api), "37", 0);
			apiDocument.ApplyFixupFile (new FixupXmlDocument (XDocument.Parse (metadata)));

			var gens = ParseApiDefinition (apiDocument.ApiDocument.ToString ());
			var klass = gens.Single (g => g.Name == "Legacy");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var source = writer.ToString ();
			Assert.Contains ("[global::System.Obsolete (@\"This API is deprecated since 2.0 and will be removed in a future version.\")]", source);
			Assert.DoesNotContain ("[global::System.Obsolete (@\"This API will be removed in a future version.\")]", source);
			Assert.DoesNotContain ("error: true", source);
		}

		[TestMethodAttribute]
		public void WriteKotlinUnsignedTypeMethodsClass ()
		{
			var @class = new TestClass ("Object", "java.code.MyClass");

			@class.AddMethod (SupportTypeBuilder.CreateMethod (@class, "Echo", options, "uint", false, false, new Parameter ("value", "uint", "uint", false)));
			@class.AddMethod (SupportTypeBuilder.CreateMethod (@class, "Echo", options, "ushort", false, false, new Parameter ("value", "ushort", "ushort", false)));
			@class.AddMethod (SupportTypeBuilder.CreateMethod (@class, "Echo", options, "ulong", false, false, new Parameter ("value", "ulong", "ulong", false)));
			@class.AddMethod (SupportTypeBuilder.CreateMethod (@class, "Echo", options, "ubyte", false, false, new Parameter ("value", "ubyte", "byte", false)));

			// Kotlin methods with unsigned types are name-mangled and don't support virtual
			foreach (var m in @class.Methods)
				m.IsVirtual = false;

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			AssertOriginalTargetExpected (nameof (WriteKotlinUnsignedTypeMethodsClass), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteKotlinUnsignedTypePropertiesClass ()
		{
			var @class = new TestClass ("Object", "java.code.MyClass");

			@class.Properties.Add (SupportTypeBuilder.CreateProperty (@class, "UIntProp", "uint", options, false, false));
			@class.Properties.Add (SupportTypeBuilder.CreateProperty (@class, "UShortProp", "ushort", options, false, false));
			@class.Properties.Add (SupportTypeBuilder.CreateProperty (@class, "ULongProp", "ulong", options, false, false));
			@class.Properties.Add (SupportTypeBuilder.CreateProperty (@class, "UByteProp", "ubyte", options, false, false));

			// Kotlin methods with unsigned types are name-mangled and don't support virtual
			foreach (var m in @class.Properties) {
				m.Getter.IsVirtual = false;
				m.Setter.IsVirtual = false;
			}

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			AssertOriginalTargetExpected (nameof (WriteKotlinUnsignedTypePropertiesClass), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteKotlinUnsignedArrayTypeMethodsClass ()
		{
			var @class = new TestClass ("Object", "java.code.MyClass");

			@class.AddMethod (SupportTypeBuilder.CreateMethod (@class, "Echo", options, "uint[]", false, false, new Parameter ("value", "uint[]", "uint[]", false)));
			@class.AddMethod (SupportTypeBuilder.CreateMethod (@class, "Echo", options, "ushort[]", false, false, new Parameter ("value", "ushort[]", "ushort[]", false)));
			@class.AddMethod (SupportTypeBuilder.CreateMethod (@class, "Echo", options, "ulong[]", false, false, new Parameter ("value", "ulong[]", "ulong[]", false)));
			@class.AddMethod (SupportTypeBuilder.CreateMethod (@class, "Echo", options, "ubyte[]", false, false, new Parameter ("value", "ubyte[]", "byte[]", false)));

			// Kotlin methods with unsigned types are name-mangled and don't support virtual
			foreach (var m in @class.Methods)
				m.IsVirtual = false;

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			AssertOriginalTargetExpected (nameof (WriteKotlinUnsignedArrayTypeMethodsClass), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteKotlinUnsignedArrayTypePropertiesClass ()
		{
			var @class = new TestClass ("Object", "java.code.MyClass");

			@class.Properties.Add (SupportTypeBuilder.CreateProperty (@class, "UIntProp", "uint[]", options, false, false));
			@class.Properties.Add (SupportTypeBuilder.CreateProperty (@class, "UShortProp", "ushort[]", options, false, false));
			@class.Properties.Add (SupportTypeBuilder.CreateProperty (@class, "ULongProp", "ulong[]", options, false, false));
			@class.Properties.Add (SupportTypeBuilder.CreateProperty (@class, "UByteProp", "ubyte[]", options, false, false));

			// Kotlin methods with unsigned types are name-mangled and don't support virtual
			foreach (var m in @class.Properties) {
				m.Getter.IsVirtual = false;
				m.Setter.IsVirtual = false;
			}

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			AssertOriginalTargetExpected (nameof (WriteKotlinUnsignedArrayTypePropertiesClass), writer.ToString ());
		}

		[TestMethodAttribute]
		public void CovariantReturn_OverrideOnlyForImplicitReferenceConversion ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Throwable' static='false' visibility='public' jni-signature='Ljava/lang/Throwable;' />
				  </package>
				  <package name='example' jni-name='example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Closeable' static='false' visibility='public' jni-signature='Lexample/Closeable;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Base' static='false' visibility='public' jni-signature='Lexample/Base;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='copy' native='false' return='example.Base' jni-return='Lexample/Base;' static='false' synchronized='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getParent' native='false' return='example.Base' jni-return='Lexample/Base;' static='false' synchronized='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='open' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='items' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getFailure' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='example.Base' final='false' name='Derived' static='false' visibility='public' jni-signature='Lexample/Derived;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='copy' native='false' return='example.Derived' jni-return='Lexample/Derived;' static='false' synchronized='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getParent' native='false' return='example.Derived' jni-return='Lexample/Derived;' static='false' synchronized='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='open' native='false' return='example.Closeable' jni-return='Lexample/Closeable;' static='false' synchronized='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='items' native='false' return='java.lang.Throwable' jni-return='Ljava/lang/Throwable;' static='false' synchronized='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getFailure' native='false' return='java.lang.Throwable' jni-return='Ljava/lang/Throwable;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Loader' static='false' visibility='public' jni-signature='Lexample/Loader;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='load' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='example.Loader' final='false' name='CloseableLoader' static='false' visibility='public' jni-signature='Lexample/CloseableLoader;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='load' native='false' return='example.Closeable' jni-return='Lexample/Closeable;' static='false' synchronized='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (xml).Output;

			// A class return type converts to its base class: C# covariant override.
			Assert.Contains ("public override Example.Derived Copy ()", output);
			Assert.Contains ("public override Example.Derived Parent {", output);

			// An interface return type does not convert implicitly to Java.Lang.Object: hide with `new`.
			Assert.Contains ("public new virtual Example.ICloseable Open ()", output);

			// `new` can not hide an abstract method: override it with the base return type, and keep the Java signature.
			Assert.Contains ("[Register (\"load\", \"()Lexample/Closeable;\", \"GetLoadHandler\")]", output);
			Assert.Contains ("public override Java.Lang.Object Load ()", output);

			var (compatible, compatibleGens) = KotlinInlineClassEndToEndTests.GenerateCSharp (xml, shippedApi: [
				"Example.Base",
				"Example.Derived",
				"virtual Example.Base.Copy() -> Example.Base!",
				"virtual Example.Base.Parent.get -> Example.Base!",
				"virtual Example.Base.Open() -> Java.Lang.Object!",
				"virtual Example.Base.Items() -> Java.Lang.Object!",
				"virtual Example.Base.Failure.get -> Java.Lang.Object!",
			]);
			var compatibleDerived = compatibleGens.Single (gen => gen.Name == "Derived");
			Assert.Contains ("public override Example.Base Copy ()", compatible);
			Assert.Contains ("public override Example.Base Parent {", compatible);
			Assert.Contains ("public override Java.Lang.Object Open ()", compatible);
			Assert.Contains ("public virtual Java.Lang.Throwable ItemsTyped ()", compatible);
			Assert.Contains ("public virtual Java.Lang.Throwable FailureTyped {", compatible);
			Assert.AreEqual ("()Lexample/Base;", compatibleDerived.Methods.Single (method => method.JavaName == "copy").JniSignature);
			Assert.AreEqual ("()Lexample/Base;", compatibleDerived.Properties.Single (property => property.Name == "Parent").Getter.JniSignature);
			Assert.Contains ("GetObject<Example.ICloseable> (__rm.Handle", compatible);
			KotlinInlineClassEndToEndTests.AssertCompiles (compatible + """

				delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
				public class ExistingSubclass : Example.Derived {
					public ExistingSubclass () : base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer) {}
					public override Example.Base Copy () => null;
					public override Example.Base Parent => null;
					public override Java.Lang.Object Open () => null;
					public override Java.Lang.Object Items () => null;
					public override Java.Lang.Object Failure => null;
				}
				""", "Example");

			var newType = KotlinInlineClassEndToEndTests.GenerateCSharp (xml, shippedApi: [
				"Example.Base",
				"virtual Example.Base.Copy() -> Example.Base!",
			]).Output;
			Assert.Contains ("public override Example.Derived Copy ()", newType);

			var shippedOverride = KotlinInlineClassEndToEndTests.GenerateCSharp (xml, shippedApi: [
				"Example.Base",
				"Example.Derived",
				"virtual Example.Base.Copy() -> Example.Base!",
				"override Example.Derived.Copy() -> Example.Derived!",
			]).Output;
			Assert.Contains ("public override Example.Derived Copy ()", shippedOverride);

			var inheritedCollision = xml.Replace (
				"<method abstract='false' deprecated='not deprecated' final='false' name='items' native='false' return='java.lang.Object'",
				"<method abstract='false' deprecated='not deprecated' final='false' name='itemsTyped' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' visibility='public' />\n" +
				"<method abstract='false' deprecated='not deprecated' final='false' name='items' native='false' return='java.lang.Object'");
			var error = Assert.ThrowsExactly<InvalidOperationException> (() => KotlinInlineClassEndToEndTests.GenerateCSharp (inheritedCollision, shippedApi: [
				"Example.Base",
				"Example.Derived",
				"virtual Example.Base.Items() -> Java.Lang.Object!",
			]));
			Assert.Contains ("ItemsTyped already exists", error.Message);
		}

		[TestMethodAttribute]
		public void CovariantReturn_AbstractAndInherited ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Throwable' static='false' visibility='public' jni-signature='Ljava/lang/Throwable;' />
				  </package>
				  <package name='example' jni-name='example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Result' static='false' visibility='public' jni-signature='Lexample/Result;' />
				    <class abstract='false' deprecated='not deprecated' extends='example.Middle' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lexample/Leaf;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='load' native='false' return='example.Result' jni-return='Lexample/Result;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='example.Loader' final='false' name='Middle' static='false' visibility='public' jni-signature='Lexample/Middle;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='load' native='false' return='example.Result' jni-return='Lexample/Result;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Loader' static='false' visibility='public' jni-signature='Lexample/Loader;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='load' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='true' deprecated='not deprecated' extends='example.Base' final='false' name='Derived' static='false' visibility='public' jni-signature='Lexample/Derived;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='copy' native='false' return='example.Derived' jni-return='Lexample/Derived;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Base' static='false' visibility='public' jni-signature='Lexample/Base;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='copy' native='false' return='example.Base' jni-return='Lexample/Base;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='example.ErrorBase' final='false' name='ErrorDerived' static='false' visibility='public' jni-signature='Lexample/ErrorDerived;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='failure' native='false' return='java.lang.Throwable' jni-return='Ljava/lang/Throwable;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='ErrorBase' static='false' visibility='public' jni-signature='Lexample/ErrorBase;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='failure' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";

			var (output, gens) = KotlinInlineClassEndToEndTests.GenerateCSharp (xml);
			var derived = gens.Single (g => g.Name == "Derived");
			var copy = derived.Methods.Single (m => m.Name == "Copy");
			Assert.IsTrue (copy.IsOverride);
			Assert.Contains ("public override abstract Example.Derived Copy ()", output);
			Assert.Contains ("public new virtual Java.Lang.Throwable Failure ()", output);
			Assert.Contains ("GetObject<Example.IResult> (__rm.Handle", output);
			KotlinInlineClassEndToEndTests.AssertCompiles (output + "\ndelegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);", "Example");
		}

		[TestMethodAttribute]
		[DataRow (false)]
		[DataRow (true)]
		public void CallbacksWithMoreThanSixteenParametersCompile (bool unmanagedCallersOnly)
		{
			// JniMarshal.SafeInvoke* helpers accept at most 16 Java parameters.
			const int parameterCount = 17;
			string[] boundaryLocalNames = ["__envp", "__r", "__e"];
			var parameterNames = boundaryLocalNames.Concat (Enumerable.Range (boundaryLocalNames.Length, parameterCount - boundaryLocalNames.Length).Select (i => $"p{i}"));
			var parameters = string.Concat (parameterNames.Select (name => $"<parameter name='{name}' type='int' jni-type='I' />"));
			var jniParameters = new string ('I', parameterCount);
			var xml = $$"""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Widget' static='false' visibility='public' jni-signature='Lcom/example/Widget;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='run' jni-signature='({{jniParameters}})V' return='void' static='false' visibility='public'>{{parameters}}</method>
				      <method abstract='false' deprecated='not deprecated' final='false' name='sum' jni-signature='({{jniParameters}})I' return='int' static='false' visibility='public'>{{parameters}}</method>
				    </class>
				  </package>
				</api>
				""";

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (xml, addReferences: o => o.UseUnmanagedCallersOnlyCallbacks = unmanagedCallersOnly).Output;
			Assert.AreEqual (2, output.Split ("__r.OnUserUnhandledException (ref __envp, __e);").Length - 1, output);
			Assert.AreEqual (2, output.Split ("[global::System.Diagnostics.DebuggerDisableUserUnhandledExceptions]").Length - 1, output);

			var delegateParameters = string.Concat (Enumerable.Range (0, parameterCount).Select (i => $", int p{i}"));
			KotlinInlineClassEndToEndTests.AssertCompiles (output + $"""

				delegate void _JniMarshal_PP{jniParameters}_V (IntPtr jnienv, IntPtr native__this{delegateParameters});
				delegate int _JniMarshal_PP{jniParameters}_I (IntPtr jnienv, IntPtr native__this{delegateParameters});
				""");
		}

		[TestMethodAttribute]
		public void CovariantReturn_AbstractPropertyWithInterfaceReturn ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='example' jni-name='example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Result' static='false' visibility='public' jni-signature='Lexample/Result;' />
				    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Base' static='false' visibility='public' jni-signature='Lexample/Base;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='example.Base' final='false' name='Derived' static='false' visibility='public' jni-signature='Lexample/Derived;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' native='false' return='example.Result' jni-return='Lexample/Result;' static='false' synchronized='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (xml).Output;

			Assert.Contains ("public override Java.Lang.Object Value {", output);
			Assert.Contains ("GetObject<Example.IResult> (__rm.Handle", output);
			var source = "#nullable enable\nusing System;\nusing Android.Runtime;\nusing Java.Interop;\nnamespace Example {\n" + output + "\ndelegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);\n}";
			Compiler.CompileSources ([source], out var hasErrors, out var compilerOutput, out _, allowWarnings: true);
			Assert.IsFalse (hasErrors, compilerOutput);
		}

		[TestMethodAttribute]
		public void ManagedOverrideMethod_Virtual ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='true' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='virtual'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.IsTrue (writer.ToString ().Contains ("public virtual int DoStuff ()"), $"was: `{writer.ToString ()}`");
		}

		[TestMethodAttribute]
		public void ManagedOverrideMethod_Override ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='true' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='override'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.IsTrue (writer.ToString ().Contains ("public override int DoStuff ()"), $"was: `{writer.ToString ()}`");
		}

		[TestMethodAttribute]
		public void ManagedOverrideAbstractMethod_Override ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='true' deprecated='not deprecated' final='true' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='override'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.IsTrue (writer.ToString ().Contains ("public override abstract int DoStuff ();"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ManagedOverrideMethod_None ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='none'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This would contain 'virtual' if the 'managedOverride' was not working
			Assert.IsTrue (writer.ToString ().Contains ("public int DoStuff ()"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ManagedOverrideInterfaceMethod_Reabstract ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyInterface' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyInterface;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='reabstract'></method>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "IMyInterface");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This would not contain 'abstract' if the 'managedOverride' was not working
			Assert.IsTrue (writer.ToString ().Contains ("abstract int DoStuff ()"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ManagedOverrideProperty_Virtual ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='true' name='getName' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='virtual'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.IsTrue (writer.ToString ().Contains ("public virtual int Name {"), $"was: `{writer.ToString ()}`");
		}

		[TestMethodAttribute]
		public void ManagedOverrideProperty_Override ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='true' name='getName' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='override'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.IsTrue (writer.ToString ().Contains ("public override int Name {"), $"was: `{writer.ToString ()}`");
		}

		[TestMethodAttribute]
		public void ManagedOverrideProperty_None ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='getName' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='none'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This would contain 'virtual' if the 'managedOverride' was not working
			Assert.IsTrue (writer.ToString ().Contains ("public int Name {"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ManagedOverrideInterfaceProperty_Reabstract ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyInterface' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyInterface;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='getName' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='reabstract'></method>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "IMyInterface");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This would not contain 'abstract' if the 'managedOverride' was not working
			Assert.IsTrue (writer.ToString ().Contains ("abstract int Name {"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void SkipInvokerMethodsMetadata ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyBaseClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyBaseClass;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='doStuff' jni-signature='()Lcom/xamarin/android/MyBaseClass;' bridge='false' native='false' return='com.xamarin.android.MyBaseClass' jni-return='Lcom/xamarin/android/MyBaseClass;' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </class>
			    <class abstract='true' deprecated='not deprecated' extends='com.xamarin.android.MyBaseClass' extends-generic-aware='com.xamarin.android.MyBaseClass' jni-extends='Lcom/xamarin/android/MyBaseClass;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;' skipInvokerMethods='com/xamarin/android/MyBaseClass.doStuff()Lcom/xamarin/android/MyBaseClass;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='doStuff' jni-signature='()Lcom/xamarin/android/MyClass;' bridge='false' native='false' return='com.xamarin.android.MyClass' jni-return='Lcom/xamarin/android/MyClass;' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='override' return-not-null='true'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// `override abstract` causes both invoker methods to get generated. We use metadata
			// to suppress the base class's method to prevent a conflict.
			Assert.IsTrue (writer.ToString ().Contains ("public override abstract Com.Xamarin.Android.MyClass DoStuff ();"), $"was: `{writer}`");
			Assert.IsFalse (writer.ToString ().Contains ("public abstract Com.Xamarin.Android.MyBaseClass DoStuff ();"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void SkipInterfaceInvokerMethodsMetadata ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyInterface' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyInterface;' skipInvokerMethods='com/xamarin/android/MyInterface.countAffectedRows()I'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "IMyInterface");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Ensure the invoker for 'countAffectedRows' isn't generated
			Assert.IsFalse (writer.ToString ().Contains ("static Delegate cb_countAffectedRows;"), $"was: `{writer}`");
			Assert.IsFalse (writer.ToString ().Contains ("InvokeAbstractInt32Method"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void SkipInterfaceMethodsMetadata ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyInterface' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyInterface;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </interface>
			    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyBaseClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyBaseClass;' skipInterfaceMethods='com/xamarin/android/MyInterface.countAffectedRows()I'>
			      <implements name='com.xamarin.android.MyInterface' name-generic-aware='com.xamarin.android.MyInterface' jni-type='Lcom/xamarin/android/MyInterface;'></implements>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyBaseClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// The abstract method should not get generated because we are suppressing it with 'skipInterfaceMethods'
			Assert.IsFalse (writer.ToString ().Contains ("public abstract int CountAffectedRows ();"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void CompatVirtualMethod_Class ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='true' deprecated='not deprecated' final='true' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' compatVirtualMethod='true'></method>
			      <method abstract='true' deprecated='not deprecated' final='true' name='DoStuffWithObject' jni-signature='(Ljava/lang/Object;)I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' compatVirtualMethod='true'>
			        <parameter name='value' type='java.lang.Object' jni-type='Ljava/lang/Object;' />
			      </method>
			      <method abstract='true' deprecated='not deprecated' final='true' name='DoStuffWithString' jni-signature='(Ljava/lang/String;)I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' compatVirtualMethod='true'>
			        <parameter name='value' type='java.lang.String' jni-type='Ljava/lang/String;' />
			      </method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var generated = writer.ToString ();
			Assert.IsTrue (generated.NormalizeLineEndings ().Contains ("catch (Java.Lang.NoSuchMethodError) { throw new Java.Lang.AbstractMethodError (__id); }".NormalizeLineEndings ()), $"was: `{writer}`");
			Assert.Contains ("""
				var __result = __rm;
				global::System.GC.KeepAlive (value);
				return __result;
			}
			catch (Java.Lang.NoSuchMethodError) {
				global::System.GC.KeepAlive (value);
				throw new Java.Lang.AbstractMethodError (__id);
			}
			""".NormalizeLineEndings (), generated.NormalizeLineEndings (), generated);
			Assert.Contains ("""
			}
			catch (Java.Lang.NoSuchMethodError) {
				throw new Java.Lang.AbstractMethodError (__id);
			} finally {
			""".NormalizeLineEndings (), generated.NormalizeLineEndings (), generated);
			Assert.Contains ("JNIEnv.DeleteLocalRef (native_value);", generated);
			Assert.AreEqual (generated.Count (c => c == '{'), generated.Count (c => c == '}'), generated);
		}

		[TestMethodAttribute]
		public void PeerConstructorPartialMethod_Class ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated'
			        extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;'
			        peerConstructorPartialMethod='_OnMyClassCreated'
			        jni-signature='Lcom/xamarin/android/MyClass;'
			        name='MyClass'
			        final='false' static='false' visibility='public'>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("partial void _OnMyClassCreated ();".NormalizeLineEndings ()), $"was: `{writer}`");
			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("{ _OnMyClassCreated (); }".NormalizeLineEndings ()), $"was: `{writer}`");
		}
		[TestMethodAttribute]
		public void WriteDuplicateInterfaceEventArgs ()
		{
			// If we have 2 methods that would each create the same EventArgs class,
			// make sure we combine them into 1 class with both members instead.
			var iface = SupportTypeBuilder.CreateEmptyInterface ("java.code.AnimatorListener");

			var method1 = SupportTypeBuilder.CreateMethod (iface, "OnAnimationEnd", options, "boolean", false, true, new Parameter ("param1", "int", "int", false));
			var method2 = SupportTypeBuilder.CreateMethod (iface, "OnAnimationEnd", options, "boolean", false, true, new Parameter ("param1", "int", "int", false), new Parameter ("param2", "int", "int", false));

			iface.Methods.Add (method1);
			iface.Methods.Add (method2);

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			AssertTargetedExpected (nameof (WriteDuplicateInterfaceEventArgs), writer.ToString ());
		}

		[TestMethodAttribute]
		public void InheritedInterfaceAsClass ()
		{
			// This is a somewhat cheating way to repro a real issue.
			// The real issue is:
			// - Binding an interface which implements 'android.provider.BaseColumns'
			// - android.provider.BaseColumns is an interface in android.jar
			// - Mono.Android.dll has both:
			//   - [Register ("android.provider.BaseColumns")] public abstract class BaseColumns
			//   - [Register ("android.provider.BaseColumns")] public interface IBaseColumns
			// Our Java type resolution is "last one wins" and happens to pick the class instead of
			// the interface. So our code is trying to bind an interface that implements a class.
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='MyConsts' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			    <interface abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <implements name='com.xamarin.android.MyConsts' name-generic-aware='com.xamarin.android.MyConsts' jni-type='Lcom/xamarin/android/MyConsts;'></implements>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);

			// Disable "BuildingCoreAssembly"
			(gens.Single (g => g.Name == "Object") as ClassGen).FromXml = false;

			var klass = gens.Single (g => g.Name == "IMyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Console.WriteLine ("WriteType did not NRE");
		}

		[TestMethodAttribute]
		public void ExplicitInterfaceMetadata_InterfaceMethod ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyInterface' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyInterface;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' explicitInterface='IRowCounter'></method>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "IMyInterface");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Ensure explicit interface was written
			Assert.IsTrue (writer.ToString ().Contains ("int IRowCounter.CountAffectedRows ("), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ExplicitInterfaceMetadata_InterfaceProperty ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyInterface' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyInterface;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='getAge' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' explicitInterface='IHasAge'></method>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "IMyInterface");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Ensure explicit interface was written
			Assert.IsTrue (writer.ToString ().Contains ("int IHasAge.Age {"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ExplicitInterfaceMetadata_ClassMethod ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' explicitInterface='IRowCounter'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Ensure explicit interface was written
			Assert.IsTrue (writer.ToString ().Contains ("int IRowCounter.CountAffectedRows ("), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ExplicitInterfaceMetadata_ClassProperty ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='getAge' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' explicitInterface='IHasAge'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Ensure explicit interface was written
			Assert.IsTrue (writer.ToString ().Contains ("int IHasAge.Age {"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ExplicitInterfaceMetadata_AbstractClassMethod ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' explicitInterface='IRowCounter'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Ensure explicit interface was written
			Assert.IsTrue (writer.ToString ().Contains ("abstract int IRowCounter.CountAffectedRows ("), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ExplicitInterfaceMetadata_AbstractClassProperty ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='getAge' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' explicitInterface='IHasAge'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Ensure explicit interface was written
			Assert.IsTrue (writer.ToString ().Contains ("abstract int IHasAge.Age {"), $"was: `{writer}`");
		}

		[TestMethodAttribute]
		public void ObsoleteBoundMethodAbstractDeclaration ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='true' deprecated='This is so old!' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Ensure [Obsolete] was written
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Obsolete (@\"This is so old!\")]"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoletedOSPlatformAttributeSupport ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='This is a class deprecated since 25!' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;' deprecated-since='25'>
			      <field deprecated='This is a field deprecated since 25!' final='true' name='ACCEPT_HANDOVER' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.ACCEPT_HANDOVER&quot;' visibility='public' volatile='false' deprecated-since='25'></field>
			      <constructor deprecated='This is a constructor deprecated since 25!' final='false' name='MyClass' jni-signature='()V' bridge='false' static='false' type='com.xamarin.android.MyClass' synthetic='false' visibility='public' deprecated-since='25'></constructor>
			      <method abstract='true' deprecated='This is a method deprecated since 25!' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' deprecated-since='25'></method>
			      <method abstract='false' deprecated='This is a property getter deprecated since 25!' final='false' name='getCount' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' deprecated-since='25'></method>
			      <method abstract='false' deprecated='This is a property setter deprecated since 25!' final='false' name='setCount' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' deprecated-since='25'>
					<parameter name='count' type='int' jni-type='I'></parameter>
				  </method>
			    </class>
			  </package>
			</api>";

			options.UseObsoletedOSPlatformAttributes = true;

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Ensure [ObsoletedOSPlatform] was written
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Runtime.Versioning.ObsoletedOSPlatform (\"android25.0\", @\"This is a class deprecated since 25!\")]"), writer.ToString ());
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Runtime.Versioning.ObsoletedOSPlatform (\"android25.0\", @\"This is a field deprecated since 25!\")]"), writer.ToString ());
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Runtime.Versioning.ObsoletedOSPlatform (\"android25.0\", @\"This is a constructor deprecated since 25!\")]"), writer.ToString ());
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Runtime.Versioning.ObsoletedOSPlatform (\"android25.0\", @\"This is a method deprecated since 25!\")]"), writer.ToString ());
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Runtime.Versioning.ObsoletedOSPlatform (\"android25.0\", @\"This is a property getter deprecated since 25!\")]"), writer.ToString ());
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Runtime.Versioning.ObsoletedOSPlatform (\"android25.0\", @\"This is a property setter deprecated since 25!\")]"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoletedOSPlatformAttributeUnneededSupport ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='This is a class deprecated since 28!' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;' deprecated-since='28'>
			      <field deprecated='This is a field deprecated since 0!' final='true' name='ACCEPT_HANDOVER' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.ACCEPT_HANDOVER&quot;' visibility='public' volatile='false' deprecated-since='0'></field>
			      <constructor deprecated='This is a constructor deprecated since empty string!' final='false' name='MyClass' jni-signature='()V' bridge='false' static='false' type='com.xamarin.android.MyClass' synthetic='false' visibility='public' deprecated-since=''></constructor>
			      <method abstract='true' deprecated='deprecated' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' deprecated-since='25'></method>
			      <method abstract='true' deprecated='This method has an invalid deprecated-since!' final='false' name='countAffectedRows2' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' deprecated-since='foo'></method>
			      <method abstract='false' deprecated='deprecated' final='false' name='getCount' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' deprecated-since='22'></method>
			      <method abstract='false' deprecated='deprecated' final='false' name='setCount' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' deprecated-since='22'>
					<parameter name='count' type='int' jni-type='I'></parameter>
				  </method>
			    </class>
			  </package>
			</api>";

			options.UseObsoletedOSPlatformAttributes = true;

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// These should use [Obsolete] because they have always been obsolete in all currently supported versions (24+)
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Obsolete (@\"This is a field deprecated since 0!\")]"), writer.ToString ());
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Obsolete (@\"This is a constructor deprecated since empty string!\")]"), writer.ToString ());

			// getCount/setCount were deprecated-since 22, which is below MINIMUM_API_LEVEL (24), so they
			// should use [Obsolete] rather than [ObsoletedOSPlatform] since they have always been obsolete.
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Obsolete (@\"deprecated\")]"), writer.ToString ());

			// This should not have a message because the default "deprecated" message isn't useful
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Runtime.Versioning.ObsoletedOSPlatform (\"android25.0\")]"), writer.ToString ());

			// This should use [Obsolete] because the 'deprecated-since' attribute could not be parsed
			Assert.IsTrue (writer.ToString ().Contains ("[global::System.Obsolete (@\"This method has an invalid deprecated-since!\")]"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoletedOSPlatformAttributeInterfaceInfrastructureSupport ()
		{
			var xml = @"<api>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='false' deprecated='This interface was deprecated in API-25' final='false' name='MyType' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyType;' deprecated-since='25' />
			  </package>
			</api>";

			options.UseObsoletedOSPlatformAttributes = true;

			var gens = ParseApiDefinition (xml);
			var iface = gens.OfType<InterfaceGen> ().Single (g => g.Name == "IMyType");

			generator.Context.ContextTypes.Push (iface);
			var invoker = new InterfaceInvokerClass (iface, options);
			var extensions = new InterfaceExtensionsClass (iface, iface.Name, options);
			generator.Context.ContextTypes.Pop ();

			// Ensure attribute was added to invoker class
			var invoker_attribute = invoker.Attributes.OfType<ObsoletedOSPlatformAttr> ().Single ();
			Assert.AreEqual ("This interface was deprecated in API-25", invoker_attribute.Message);
			Assert.AreEqual (25, invoker_attribute.Version.ApiLevel);

			// Ensure attribute was added to extensions class
			var extensions_attribute = invoker.Attributes.OfType<ObsoletedOSPlatformAttr> ().Single ();
			Assert.AreEqual ("This interface was deprecated in API-25", extensions_attribute.Message);
			Assert.AreEqual (25, extensions_attribute.Version.ApiLevel);
		}

		[TestMethodAttribute]
		public void ObsoleteGetterOnlyProperty ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='deprecated' final='false' name='getCount' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This should use [Obsolete] on the entire property because the getter is obsolete and there is no setter
			Assert.IsTrue (StripRegisterAttributes (writer.ToString ()).NormalizeLineEndings ().Contains ("[global::System.Obsolete (@\"deprecated\")]public virtual int Count".NormalizeLineEndings ()), writer.ToString ());

			// Ensure we don't write getter attribute
			Assert.IsFalse (StripRegisterAttributes (writer.ToString ()).NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"deprecated\")]get"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoletePropertyGetter ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='deprecated' final='false' name='getCount' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			      <method abstract='false' deprecated='not deprecated' final='false' name='setCount' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				<parameter name='count' type='int' jni-type='I'></parameter>
			      </method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This should use [Obsolete] on just the property getter since the setter is not obsolete
			Assert.IsTrue (StripRegisterAttributes (writer.ToString ()).NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"deprecated\")]get"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoletePropertySetter ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='getCount' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			      <method abstract='false' deprecated='deprecated' final='false' name='setCount' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				<parameter name='count' type='int' jni-type='I'></parameter>
			      </method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This should use [Obsolete] on just the property setter since the getter is not obsolete
			Assert.IsTrue (StripRegisterAttributes (writer.ToString ()).NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"deprecated\")]set"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoleteBothPropertyMethods ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='getter_message' final='false' name='getCount' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			      <method abstract='false' deprecated='setter_message' final='false' name='setCount' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				<parameter name='count' type='int' jni-type='I'></parameter>
			      </method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This should use [Obsolete] on both property methods because the deprecation messages are different
			Assert.IsTrue (StripRegisterAttributes (writer.ToString ()).NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"getter_message\")]get"), writer.ToString ());
			Assert.IsTrue (StripRegisterAttributes (writer.ToString ()).NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"setter_message\")]set"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoleteEntireProperty ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='deprecated' final='false' name='getCount' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			      <method abstract='false' deprecated='deprecated' final='false' name='setCount' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				<parameter name='count' type='int' jni-type='I'></parameter>
			      </method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This should use [Obsolete] on the entire property because the getter and setter are both obsoleted with the same message
			Assert.IsTrue (StripRegisterAttributes (writer.ToString ()).NormalizeLineEndings ().Contains ("[global::System.Obsolete (@\"deprecated\")]public virtual int Count".NormalizeLineEndings ()), writer.ToString ());

			// Ensure we don't write getter/setter attributes
			Assert.IsFalse (StripRegisterAttributes (writer.ToString ()).NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"deprecated\")]get"), writer.ToString ());
			Assert.IsFalse (StripRegisterAttributes (writer.ToString ()).NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"deprecated\")]set"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void RestrictToType ()
		{
			options.UseRestrictToAttributes = true;

			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;' annotated-visibility='LIBRARY_GROUP_PREFIX' />
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This should use a special [Obsolete] describing the "internal" nature of this API
			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Obsolete (\"While this type is 'public', Google considers it internal API and reserves the right to modify or delete it in the future. Use at your own risk.\", DiagnosticId = \"XAOBS001\")]".NormalizeLineEndings ()), writer.ToString ());
		}

		[TestMethodAttribute]
		public void RestrictToField ()
		{
			options.UseRestrictToAttributes = true;

			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <field deprecated='not deprecated' name='ACCEPT_HANDOVER' jni-signature='Ljava/lang/String;' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' visibility='public' volatile='false' annotated-visibility='LIBRARY_GROUP_PREFIX'></field>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This should use a special [Obsolete] describing the "internal" nature of this API
			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Obsolete (\"While this member is 'public', Google considers it internal API and reserves the right to modify or delete it in the future. Use at your own risk.\", DiagnosticId = \"XAOBS001\")]".NormalizeLineEndings ()), writer.ToString ());
		}

		[TestMethodAttribute]
		public void RestrictToMethod ()
		{
			options.UseRestrictToAttributes = true;

			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' annotated-visibility='LIBRARY_GROUP_PREFIX'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This should use a special [Obsolete] describing the "internal" nature of this API
			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Obsolete (\"While this member is 'public', Google considers it internal API and reserves the right to modify or delete it in the future. Use at your own risk.\", DiagnosticId = \"XAOBS001\")]".NormalizeLineEndings ()), writer.ToString ());
		}

		[TestMethodAttribute]
		public void RestrictToProperty ()
		{
			options.UseRestrictToAttributes = true;

			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='getCount' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' annotated-visibility='LIBRARY_GROUP_PREFIX'></method>
			      <method abstract='false' deprecated='not deprecated' final='false' name='setCount' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' annotated-visibility='LIBRARY_GROUP_PREFIX'>
				<parameter name='count' type='int' jni-type='I'></parameter>
			      </method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This should use a special [Obsolete] describing the "internal" nature of this API
			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Obsolete (\"While this member is 'public', Google considers it internal API and reserves the right to modify or delete it in the future. Use at your own risk.\", DiagnosticId = \"XAOBS001\")]".NormalizeLineEndings ()), writer.ToString ());
		}

		[TestMethodAttribute]
		public void DoNotWriteObsoleteAndRestrictTo ()
		{
			options.UseRestrictToAttributes = true;

			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method deprecated='deprecated' abstract='false' final='false' name='countAffectedRows' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' annotated-visibility='LIBRARY_GROUP_PREFIX'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// This method is both @Deprecated and @RestrictTo. We cannot write 2 [Obsolete] attributes, so
			// only write the deprecated one.
			Assert.IsTrue (writer.ToString ().Replace (" (@\"deprecated\")", "").NormalizeLineEndings ().Contains ("[global::System.Obsolete]".NormalizeLineEndings ()), writer.ToString ());
			Assert.IsFalse (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Obsolete (\"While this member is 'public', Google considers it internal API and reserves the right to modify or delete it in the future. Use at your own risk.\", DiagnosticId = \"XAOBS001\")]".NormalizeLineEndings ()), writer.ToString ());
		}

		[TestMethodAttribute]
		[DoNotParallelize]     // We are setting a static property on Report
		public void WarnIfTypeNameMatchesNamespace ()
		{
			var @class = new TestClass ("Object", "java.myclass.MyClass");
			var sb = new StringBuilder ();

			var write_output = new Action<TraceLevel, string> ((t, s) => { sb.AppendLine (s); });
			Report.OutputDelegate = write_output;

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Report.OutputDelegate = null;

			// Ensure the warning was raised
			Assert.IsTrue (sb.ToString ().Contains ("warning BG8403"));
		}

		[TestMethodAttribute]
		[DoNotParallelize]     // We are setting a static property on Report
		public void DontWarnIfNestedTypeNameMatchesNamespace ()
		{
			var @class = new TestClass ("Object", "java.myclass.MyParentClass");
			@class.NestedTypes.Add (new TestClass ("Object", "java.myclass.MyParentClass.MyClass"));
			var sb = new StringBuilder ();

			var write_output = new Action<TraceLevel, string> ((t, s) => { sb.AppendLine (s); });
			Report.OutputDelegate = write_output;

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Report.OutputDelegate = null;

			// The warning should not be raised if the nested type matches enclosing namespace
			Assert.IsFalse (sb.ToString ().Contains ("warning BG8403"));
		}

		[TestMethodAttribute]
		[DoNotParallelize]     // We are setting a static property on Report
		public void DontWarnIfBG8403SuppressedViaNoWarn ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='java.myclass' jni-name='java/myclass'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Ljava/myclass/MyClass;' noWarn='BG8403' />
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");
			var sb = new StringBuilder ();

			Report.OutputDelegate = (t, s) => sb.AppendLine (s);
			try {
				generator.Context.ContextTypes.Push (klass);
				generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
				generator.Context.ContextTypes.Pop ();
			} finally {
				Report.OutputDelegate = null;
			}

			Assert.IsFalse (sb.ToString ().Contains ("warning BG8403"), sb.ToString ());
		}

		[TestMethodAttribute]
		[DoNotParallelize]     // We are setting a static property on Report
		public void DontWarnBG8402ForInheritedInterfaceShadowedField ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='BaseColumns' static='false' visibility='public' jni-signature='Lcom/example/BaseColumns;'>
				      <field deprecated='not deprecated' final='true' name='ID' jni-signature='I' static='true' transient='false' type='int' value='1' visibility='public' volatile='false' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='SubColumns' static='false' visibility='public' jni-signature='Lcom/example/SubColumns;'>
				      <implements name='com.example.BaseColumns' name-generic-aware='com.example.BaseColumns' jni-type='Lcom/example/BaseColumns;' />
				      <field deprecated='not deprecated' final='true' name='ID' jni-signature='I' static='true' transient='false' type='int' value='2' visibility='public' volatile='false' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Impl' static='false' visibility='public' jni-signature='Lcom/example/Impl;'>
				      <implements name='com.example.SubColumns' name-generic-aware='com.example.SubColumns' jni-type='Lcom/example/SubColumns;' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			var sb = new StringBuilder ();

			Report.OutputDelegate = (t, s) => sb.AppendLine (s);
			try {
				foreach (var g in gens.Where (g => g.Namespace == "Com.Example")) {
					generator.Context.ContextTypes.Push (g);
					generator.WriteType (g, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
					generator.Context.ContextTypes.Pop ();
				}
			} finally {
				Report.OutputDelegate = null;
			}

			Assert.IsFalse (sb.ToString ().Contains ("warning BG8402"), sb.ToString ());
		}

		[TestMethodAttribute]
		[DoNotParallelize]     // We are setting a static property on Report
		public void WarnBG8402ForUnrelatedParentInterfacesWithCollidingField ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='First' static='false' visibility='public' jni-signature='Lcom/example/First;'>
				      <field deprecated='not deprecated' final='true' name='TIMEOUT' jni-signature='I' static='true' transient='false' type='int' value='1' visibility='public' volatile='false' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Second' static='false' visibility='public' jni-signature='Lcom/example/Second;'>
				      <field deprecated='not deprecated' final='true' name='TIMEOUT' jni-signature='I' static='true' transient='false' type='int' value='2' visibility='public' volatile='false' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Combined' static='false' visibility='public' jni-signature='Lcom/example/Combined;'>
				      <implements name='com.example.First' name-generic-aware='com.example.First' jni-type='Lcom/example/First;' />
				      <implements name='com.example.Second' name-generic-aware='com.example.Second' jni-type='Lcom/example/Second;' />
				      <field deprecated='not deprecated' final='true' name='OWN' jni-signature='I' static='true' transient='false' type='int' value='3' visibility='public' volatile='false' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Impl' static='false' visibility='public' jni-signature='Lcom/example/Impl;'>
				      <implements name='com.example.First' name-generic-aware='com.example.First' jni-type='Lcom/example/First;' />
				      <implements name='com.example.Second' name-generic-aware='com.example.Second' jni-type='Lcom/example/Second;' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			var combined = gens.Single (g => g.Name == "ICombined");
			var impl = gens.Single (g => g.Name == "Impl");

			var combinedWarnings = new StringBuilder ();
			var implWarnings = new StringBuilder ();

			try {
				Report.OutputDelegate = (t, s) => combinedWarnings.AppendLine (s);
				generator.Context.ContextTypes.Push (combined);
				generator.WriteType (combined, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
				generator.Context.ContextTypes.Pop ();

				Report.OutputDelegate = (t, s) => implWarnings.AppendLine (s);
				generator.Context.ContextTypes.Push (impl);
				generator.WriteType (impl, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
				generator.Context.ContextTypes.Pop ();
			} finally {
				Report.OutputDelegate = null;
			}

			Assert.Contains ("warning BG8402", combinedWarnings.ToString ());
			Assert.Contains ("warning BG8402", implWarnings.ToString ());
		}


		[TestMethodAttribute]
		public void AvoidNREOnInvalidBaseMethod ()
		{
			// We copy methods from the package-private base class to the public class, however
			// the copied method is not valid because it doesn't understand the generic argument
			// type. The method is remove from the public class, but we need to ensure the
			// base class method still exists and IsValid.
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>

			  <package name='android.view' jni-name='android/view'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='View' static='false' visibility='public' jni-signature='Landroid/view/View;' />
			  </package>

			  <package name='com.google.android.material.behavior' jni-name='com/google/android/material/behavior'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='ViewOffsetBehavior' static='false' visibility='' jni-signature='Lcom/google/android/material/appbar/ViewOffsetBehavior;'>
			      <typeParameters>
				<typeParameter name='V' classBound='android.view.View' jni-classBound='Landroid/view/View;'>
				  <genericConstraints>
				    <genericConstraint type='android.view.View' />
				  </genericConstraints>
				</typeParameter>
			      </typeParameters>
			      <method abstract='false' deprecated='not deprecated' final='false' name='layoutChild' jni-signature='(Landroid/view/View;)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='protected'>
				<parameter name='child' type='V' jni-type='TV;' not-null='true' />
			      </method>
			    </class>
    
			    <class abstract='false' deprecated='not deprecated' extends='com.google.android.material.behavior.ViewOffsetBehavior' extends-generic-aware='com.google.android.material.behavior.ViewOffsetBehavior&lt;android.view.View&gt;' jni-extends='Lcom/google/android/material/appbar/ViewOffsetBehavior;' final='false' name='Behavior' static='false' visibility='public' jni-signature='Lcom/google/android/material/appbar/Behavior;'>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);

			var public_class = gens.Single (g => g.Name == "Behavior");
			var base_class = gens.Single (g => g.Name == "ViewOffsetBehavior");

			// Method got removed
			Assert.AreEqual (0, public_class.Methods.Count);

			// Method still exists and is valid
			Assert.AreEqual (1, base_class.Methods.Count);
			Assert.AreEqual (true, base_class.Methods [0].IsValid);
		}

		[TestMethodAttribute]
		public void FixupDeprecatedBaseMethods ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;'>
			      <method abstract='false' deprecated='deprecated' final='false' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </class>
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);

			// Override method should not be marked deprecated because it's: deprecated='not deprecated'
			Assert.IsNull (gens.Single (g => g.Name == "MyClass").Methods.Single (m => m.Name == "DoStuff").Deprecated);

			options.FixObsoleteOverrides = true;
			gens = ParseApiDefinition (xml);

			// Override method should be marked deprecated because base method is
			Assert.AreEqual ("deprecated", gens.Single (g => g.Name == "MyClass").Methods.Single (m => m.Name == "DoStuff").Deprecated);
		}

		[TestMethodAttribute]
		[DataRow (false)]
		[DataRow (true)]
		public void InterfaceOnlyAbstractBaseInfersOverrideAndObsoleteUnlessSkipped (bool skip)
		{
			options.FixObsoleteOverrides = true;
			var gens = ParseApiDefinition ($$"""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <interface name='Counter' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='count' jni-signature='()I' return='int' visibility='public' abstract='true' static='false' deprecated='deprecated' deprecated-since='21' />
				    </interface>
				    <class name='Base' extends='java.lang.Object' visibility='public' abstract='true' deprecated='not deprecated'
				        {{(skip ? "skipInterfaceMethods='com/example/Counter.count()I'" : "")}}>
				      <implements name='com.example.Counter' name-generic-aware='com.example.Counter' />
				    </class>
				    <class name='Derived' extends='com.example.Base' visibility='public' abstract='false' deprecated='not deprecated'>
				      <method name='count' return='int' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated' deprecated-since='29' />
				    </class>
				  </package>
				</api>
				""");
			var baseType = gens.Single (g => g.Name == "Base");
			var derived = gens.Single (g => g.Name == "Derived");
			var method = derived.Methods.Single ();
			Assert.IsEmpty (baseType.Methods);
			Assert.AreEqual (!skip, method.IsOverride);
			Assert.AreEqual (skip ? null : "deprecated", method.Deprecated);
			Assert.AreEqual (skip ? 29 : 21, method.DeprecatedSince?.ApiLevel ?? 0);

			var source = GetGeneratedTypeOutput (derived);
			Assert.Contains (skip ? "public virtual int Count ()" : "public override int Count ()", source);
			Assert.AreEqual (!skip, source.Contains ("System.Obsolete"));
		}

		[TestMethodAttribute]
		public void FixupDeprecatedSinceBaseMethods ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;'>
			      <method abstract='false' deprecated='deprecated' final='false' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' deprecated-since='11'></method>
			    </class>
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='DoStuff' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' deprecated-since='21'></method>
			    </class>
			  </package>
			</api>";

			options.FixObsoleteOverrides = true;
			var gens = ParseApiDefinition (xml);

			// Override method should match base method's 'deprecated-since'
			Assert.AreEqual (11, gens.Single (g => g.Name == "MyClass").Methods.Single (m => m.Name == "DoStuff").DeprecatedSince?.ApiLevel ?? 0);
		}

		[TestMethodAttribute]
		public void ScopedObsoleteAndFinalizeWarningSuppressions ()
		{
			options.UseObsoletedOSPlatformAttributes = true;
			var gens = ParseApiDefinition ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='deprecated' deprecated-since='21' final='false' name='LegacyContract' static='false' visibility='public' jni-signature='Lcom/example/LegacyContract;' />
				    <class abstract='false' deprecated='deprecated' deprecated-since='21' extends='java.lang.Object' final='false' name='LegacyType' static='false' visibility='public' jni-signature='Lcom/example/LegacyType;' />
				    <class abstract='false' deprecated='deprecated' deprecated-since='25' extends='java.lang.Object' final='false' name='NewerDeprecatedType' static='false' visibility='public' jni-signature='Lcom/example/NewerDeprecatedType;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='BaseClass' static='false' visibility='public' jni-signature='Lcom/example/BaseClass;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='keepAlive' jni-signature='()V' return='void' static='false' visibility='public' />
				      <method abstract='false' deprecated='deprecated' deprecated-since='21' final='false' name='alreadyOld' jni-signature='()V' return='void' static='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='com.example.BaseClass' final='false' name='DerivedClass' static='false' visibility='public' jni-signature='Lcom/example/DerivedClass;'>
				      <implements name='com.example.LegacyContract' name-generic-aware='com.example.LegacyContract' jni-type='Lcom/example/LegacyContract;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='takeLegacy' jni-signature='(Lcom/example/LegacyType;)V' return='void' static='false' visibility='public'>
				        <parameter name='item' type='com.example.LegacyType' jni-type='Lcom/example/LegacyType;' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='false' name='takeLegacyArray' jni-signature='([Lcom/example/LegacyType;)V' return='void' static='false' visibility='public'>
				        <parameter name='items' type='com.example.LegacyType[]' jni-type='[Lcom/example/LegacyType;' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='false' name='takeLegacyCollection' jni-signature='(Ljava/util/Collection;)V' return='void' static='false' visibility='public'>
				        <parameter name='items' type='java.util.Collection&lt;com.example.LegacyType&gt;' jni-type='Ljava/util/Collection;' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='false' name='takeNewerDeprecated' jni-signature='(Lcom/example/NewerDeprecatedType;)V' return='void' static='false' visibility='public'>
				        <parameter name='item' type='com.example.NewerDeprecatedType' jni-type='Lcom/example/NewerDeprecatedType;' />
				      </method>
				      <method abstract='false' deprecated='deprecated' deprecated-since='21' final='false' name='keepAlive' jni-signature='()V' return='void' static='false' visibility='public' />
				      <method abstract='false' deprecated='deprecated' deprecated-since='21' final='false' name='alreadyOld' jni-signature='()V' return='void' static='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='finalize' jni-signature='()V' return='void' static='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='unrelated' jni-signature='()V' return='void' static='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""");

			var allSource = new StringBuilder ();
			string derivedSource = null;
			foreach (var gen in gens.Where (g => g.Namespace == "Com.Example")) {
				builder.Clear ();
				var typeSource = GetGeneratedTypeOutput (gen);
				allSource.AppendLine (typeSource);
				if (gen.Name == "DerivedClass")
					derivedSource = typeSource;
			}

			Assert.IsNotNull (derivedSource);

			// Compiling with warnings disallowed proves CS0618, CS0809, and CS0465 are eliminated.
			var sourceText = """
				using System;
				using System.Collections.Generic;
				using Android.Runtime;
				using Java.Interop;
				delegate void _JniMarshal_PP_V (IntPtr jnienv, IntPtr klass);
				delegate void _JniMarshal_PPL_V (IntPtr jnienv, IntPtr klass, IntPtr p0);
				namespace Com.Example {
				""" + "\n" + allSource + "\n}";
			Compiler.CompileSources ([sourceText], out var hasErrors, out var output, out _, allowWarnings: false);
			Assert.IsFalse (hasErrors, output + "\n" + sourceText);

			// Verify pragma scoping, restoration, and isolation of unrelated/ObsoletedOSPlatform members.
			var active = new Dictionary<string, int> (StringComparer.Ordinal);
			var memberPragmas = new Dictionary<string, string []> (StringComparer.Ordinal);
			string [] targets = [
				"public partial class DerivedClass :",
				"public virtual void TakeLegacy (",
				"public virtual void TakeLegacyArray (",
				"public virtual void TakeLegacyCollection (",
				"public virtual void TakeNewerDeprecated (",
				"public override void KeepAlive (",
				"public override void AlreadyOld (",
				"public virtual void Finalize (",
				"public virtual void Unrelated (",
			];

			using (var reader = new StringReader (derivedSource)) {
				string line;
				while ((line = reader.ReadLine ()) != null) {
					var trimmed = line.Trim ();
					if (trimmed.StartsWith ("#pragma warning disable ", StringComparison.Ordinal)) {
						foreach (var code in trimmed.Substring ("#pragma warning disable ".Length).Split (',').Select (c => c.Trim ())) {
							if (code != "0169")
								active [code] = active.TryGetValue (code, out var count) ? count + 1 : 1;
						}
					} else if (trimmed.StartsWith ("#pragma warning restore ", StringComparison.Ordinal)) {
						foreach (var code in trimmed.Substring ("#pragma warning restore ".Length).Split (',').Select (c => c.Trim ())) {
							if (code == "0169")
								continue;
							Assert.IsTrue (active.TryGetValue (code, out var count) && count > 0, $"Unmatched pragma restore for {code}");
							if (count == 1)
								active.Remove (code);
							else
								active [code] = count - 1;
						}
					} else {
						foreach (var target in targets) {
							if (trimmed.StartsWith (target, StringComparison.Ordinal))
								memberPragmas [target] = active.Keys.OrderBy (k => k, StringComparer.Ordinal).ToArray ();
						}
					}
				}
			}

			Assert.IsEmpty (active, "All #pragma warning disable directives must be restored.");
			Assert.AreSequenceEqual (new [] { "0618" }, memberPragmas ["public partial class DerivedClass :"]);
			Assert.AreSequenceEqual (new [] { "0618" }, memberPragmas ["public virtual void TakeLegacy ("]);
			Assert.AreSequenceEqual (new [] { "0618" }, memberPragmas ["public virtual void TakeLegacyArray ("]);
			Assert.AreSequenceEqual (new [] { "0618" }, memberPragmas ["public virtual void TakeLegacyCollection ("]);
			Assert.AreSequenceEqual (new [] { "0809" }, memberPragmas ["public override void KeepAlive ("]);
			Assert.AreSequenceEqual (new [] { "0465" }, memberPragmas ["public virtual void Finalize ("]);
			Assert.IsEmpty (memberPragmas ["public virtual void TakeNewerDeprecated ("]);
			Assert.IsEmpty (memberPragmas ["public override void AlreadyOld ("]);
			Assert.IsEmpty (memberPragmas ["public virtual void Unrelated ("]);
		}

		protected static IEnumerable<string> GetLinesThatStartWith (string source, string value)
		{
			using (var reader = new StringReader (source)) {
				string line;
				while ((line = reader.ReadLine ()) != null) {
					if (line.TrimStart ().StartsWith (value, StringComparison.Ordinal))
						yield return line;
				}
			}
		}
		static string StripRegisterAttributes (string str)
		{
			// It is hard to test if the [Obsolete] is on the setter/etc due to the [Register], so remove all [Register]s
			// [global::System.Obsolete (@"setter_message")]
			// [Register ("setCount", "(I)V", "GetSetCount_IHandler")]
			// set {
			int index;

			while ((index = str.IndexOf ("[Register", StringComparison.Ordinal)) > -1)
				str = str.Substring (0, index) + str.Substring (str.IndexOf (']', index) + 1);

			return str;
		}

		[TestMethodAttribute]
		public void WriteClassPeerMembers ()
		{
			options.SymbolTable.AddType (new TestClass (null, "Java.Lang.Object"));

			var @class = SupportTypeBuilder.CreateClass ("java.code.MyClass", options, "Java.Lang.Object");
			@class.Validate (options, new GenericParameterDefinitionList (), generator.Context);

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var result = writer.ToString ().NormalizeLineEndings ();
			Assert.IsTrue (result.Contains ("static readonly JniPeerMembers _members".NormalizeLineEndings ()));
			Assert.IsFalse (result.Contains ("class_ref".NormalizeLineEndings ()));
		}

		[TestMethodAttribute]
		public void WriteFinalClassPeerMembers ()
		{
			options.SymbolTable.AddType (new TestClass (null, "Java.Lang.Object"));

			var @class = SupportTypeBuilder.CreateClass ("java.code.MyClass", options, "Java.Lang.Object");
			@class.IsFinal = true;
			@class.Validate (options, new GenericParameterDefinitionList (), generator.Context);

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var result = writer.ToString ().NormalizeLineEndings ();
			Assert.IsTrue (result.Contains ("static readonly JniPeerMembers _members".NormalizeLineEndings ()));
			Assert.IsFalse (result.Contains ("class_ref".NormalizeLineEndings ()));
		}

		[TestMethodAttribute]
		public void SupportedOSPlatform ()
		{
			var klass = SupportTypeBuilder.CreateClass ("java.code.MyClass", options);
			klass.ApiAvailableSince = new AndroidSdkVersion (30);

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.Contains ("[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android30.0\")]", builder.ToString (), "Should contain SupportedOSPlatform!");
		}

		[TestMethodAttribute]
		public void SupportedOSPlatformConstFields ()
		{
			// Ensure we write [SupportedOSPlatform] for const fields
			var klass = new TestClass ("java.lang.Object", "com.mypackage.foo");
			var field = new TestField ("java.lang.String", "bar").SetConstant ("MY_VALUE");

			field.ApiAvailableSince = new AndroidSdkVersion (30);

			klass.Fields.Add (field);

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.Contains ("[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android30.0\")]", builder.ToString (), "Should contain SupportedOSPlatform!");
		}

		[TestMethodAttribute]
		// CodeGenerationOptions.MinimumApiLevel defaults to 24 (matches $(AndroidMinimumDotNetApiLevel)
		// in Configuration.props), so there's no sense writing [SupportedOSPlatform] for an API
		// available at or below that floor: it's available in every version we support. Only API
		// levels above the floor need it.
		[DataRow (22, false)]
		[DataRow (23, false)]
		[DataRow (24, false)]
		[DataRow (25, true)]
		public void SupportedOSPlatformOmittedAtOrBelowMinimumApiLevel (int apiLevel, bool expectAttribute)
		{
			var klass = SupportTypeBuilder.CreateClass ("java.code.MyClass", options);
			klass.ApiAvailableSince = new AndroidSdkVersion (apiLevel);

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var attribute = $"[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android{apiLevel}.0\")]";

			if (expectAttribute)
				Assert.Contains (attribute, builder.ToString (), $"Should contain SupportedOSPlatform for android{apiLevel}!");
			else
				Assert.DoesNotContain (attribute, builder.ToString (), StringComparison.Ordinal, $"Should NOT contain SupportedOSPlatform for android{apiLevel}!");
		}

		[TestMethodAttribute]
		// Confirms MinimumApiLevel is actually wired through, not just defaulted: overriding it to a
		// non-default value moves the floor below which [SupportedOSPlatform] is omitted.
		[DataRow (21, 22, true)]
		[DataRow (21, 21, false)]
		[DataRow (30, 25, false)]
		[DataRow (30, 31, true)]
		public void SupportedOSPlatformRespectsMinimumApiLevelOverride (int minimumApiLevel, int apiLevel, bool expectAttribute)
		{
			options.MinimumApiLevel = minimumApiLevel;

			var klass = SupportTypeBuilder.CreateClass ("java.code.MyClass", options);
			klass.ApiAvailableSince = new AndroidSdkVersion (apiLevel);

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var attribute = $"[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android{apiLevel}.0\")]";

			if (expectAttribute)
				Assert.Contains (attribute, builder.ToString (), $"Should contain SupportedOSPlatform for android{apiLevel} with MinimumApiLevel={minimumApiLevel}!");
			else
				Assert.DoesNotContain (attribute, builder.ToString (), StringComparison.Ordinal, $"Should NOT contain SupportedOSPlatform for android{apiLevel} with MinimumApiLevel={minimumApiLevel}!");
		}

		[TestMethodAttribute]
		public void UnsupportedOSPlatform ()
		{
			var klass = SupportTypeBuilder.CreateClass ("java.code.MyClass", options);
			klass.ApiRemovedSince = new AndroidSdkVersion (30);

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.Contains ("[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android30.0\")]", builder.ToString (), "Should contain UnsupportedOSPlatform!");
		}

		[TestMethodAttribute]
		public void UnsupportedOSPlatformConstFields ()
		{
			var klass = new TestClass ("java.lang.Object", "com.mypackage.foo");
			var field = new TestField ("java.lang.String", "bar").SetConstant ("MY_VALUE");

			field.ApiRemovedSince = new AndroidSdkVersion (30);

			klass.Fields.Add (field);

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.Contains ("[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android30.0\")]", builder.ToString (), "Should contain UnsupportedOSPlatform!");
		}


		[TestMethodAttribute]
		public void UnsupportedOSPlatformIgnoresMethodOverrides ()
		{
			// Given:
			// Class inheritance scenario:
			// public class TextView {
			//   public Object doThing () { ... }
			// }
			// public class TextView2 : TextView {
			//   public Object doThing () { ... }   // removed-since = 30
			// }
			// Interface inheritance scenario:
			// public interface IFoo {
			//   public Object doSomething () { ... }
			//   public static final String DATE_TAKEN = "datetaken";
			// }
			// public interface IBar : IFoo {
			//   public Object doSomething () { ... }   // removed-since = 30
			//   public static final String DATE_TAKEN = "datetaken";  // removed-since = 30
			// }
			// We should not write [UnsupportedOSPlatform] on overriding methods or fields, because the base methods/fields aren't "removed".
			var xml = @$"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='android.widget' jni-name='android/widget'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='TextView' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='false' name='doThing' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public' />
			     </class>
			    <class abstract='false' deprecated='not deprecated' extends='android.widget.TextView' extends-generic-aware='java.lang.Object' final='false' name='TextView2' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='false' name='doThing' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public' removed-since='30' />
			     </class>
			  </package>
			  <package name='com.example' jni-name='com/example'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Foo' static='false' visibility='public' jni-signature='Lcom/example/Foo;'>
			       <method abstract='true' deprecated='not deprecated' final='false' name='doSomething' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public' />
			       <field deprecated='not deprecated' final='true' name='DATE_TAKEN' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;datetaken&quot;' visibility='public' volatile='false'></field>
			     </interface>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Bar' static='false' visibility='public' jni-signature='Lcom/example/Bar;'>
			       <implements name='com.example.Foo' name-generic-aware='com.example.Foo' jni-type='Lcom/example/Foo;'></implements>
			       <method abstract='true' deprecated='not deprecated' final='false' name='doSomething' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public' removed-since='30' />
			       <field deprecated='not deprecated' final='true' name='DATE_TAKEN' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;datetaken&quot;' visibility='public' volatile='false' removed-since='30'></field>
			     </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			
			// Test class inheritance scenario
			var klass = gens.Single (g => g.Name == "TextView2");
			var actual = GetGeneratedTypeOutput (klass);
			Assert.DoesNotContain ("[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android30.0\")]", actual, StringComparison.Ordinal, "Should not contain UnsupportedOSPlatform on class override!");

			// Test interface inheritance scenario  
			var iface = gens.OfType<InterfaceGen> ().Single (g => g.Name == "IBar");
			var ifaceActual = GetGeneratedTypeOutput (iface);
			Assert.DoesNotContain ("[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android30.0\")]", ifaceActual, StringComparison.Ordinal, "Should not contain UnsupportedOSPlatform on interface override!");
		}

		[TestMethodAttribute]
		public void UnsupportedOSPlatformIgnoresPropertyOverrides ()
		{
			// Given:
			// Class inheritance scenario:
			// public class TextView {
			//   public Object getThing () { ... }
			//   public void setThing (Object value) { ... }
			// }
			// public class TextView2 : TextView {
			//   public Object getThing () { ... }            // removed-since = 30
			//   public void setThing (Object value) { ... }  // removed-since = 30
			// }
			// Interface inheritance scenario:
			// public interface IPropertyProvider {
			//   public Object getSomething () { ... }
			//   public static final String DATE_TAKEN = "datetaken";
			// }
			// public interface IExtendedProvider : IPropertyProvider {
			//   public Object getSomething () { ... }        // removed-since = 30
			//   public static final String DATE_TAKEN = "datetaken";  // removed-since = 30
			// }
			// We should not write [UnsupportedOSPlatform] on overriding properties or fields, because the base methods/fields aren't "removed".
			var xml = @$"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='android.widget' jni-name='android/widget'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='TextView' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='false' name='getThing' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public' />
			       <method abstract='false' deprecated='not deprecated' final='false' name='setThing' bridge='false' native='false' return='void' static='false' synchronized='false' synthetic='false' visibility='public'>
			         <parameter name='value' type='java.lang.Object' />
			       </method>
			     </class>
			    <class abstract='false' deprecated='not deprecated' extends='android.widget.TextView' extends-generic-aware='java.lang.Object' final='false' name='TextView2' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='false' name='getThing' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public' removed-since='30' />
			       <method abstract='false' deprecated='not deprecated' final='false' name='setThing' bridge='false' native='false' return='void' static='false' synchronized='false' synthetic='false' visibility='public' removed-since='30'>
			         <parameter name='value' type='java.lang.Object' />
			       </method>
			     </class>
			  </package>
			  <package name='com.example' jni-name='com/example'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='PropertyProvider' static='false' visibility='public' jni-signature='Lcom/example/PropertyProvider;'>
			       <method abstract='true' deprecated='not deprecated' final='false' name='getSomething' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public' />
			       <field deprecated='not deprecated' final='true' name='DATE_TAKEN' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;datetaken&quot;' visibility='public' volatile='false'></field>
			     </interface>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='ExtendedProvider' static='false' visibility='public' jni-signature='Lcom/example/ExtendedProvider;'>
			       <implements name='com.example.PropertyProvider' name-generic-aware='com.example.PropertyProvider' jni-type='Lcom/example/PropertyProvider;'></implements>
			       <method abstract='true' deprecated='not deprecated' final='false' name='getSomething' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public' removed-since='30' />
			       <field deprecated='not deprecated' final='true' name='DATE_TAKEN' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;datetaken&quot;' visibility='public' volatile='false' removed-since='30'></field>
			     </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			
			// Test class inheritance scenario
			var klass = gens.Single (g => g.Name == "TextView2");
			var actual = GetGeneratedTypeOutput (klass);
			Assert.DoesNotContain ("[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android30.0\")]", actual, StringComparison.Ordinal, "Should not contain UnsupportedOSPlatform on class property override!");

			// Test interface inheritance scenario  
			var iface = gens.OfType<InterfaceGen> ().Single (g => g.Name == "IExtendedProvider");
			var ifaceActual = GetGeneratedTypeOutput (iface);
			Assert.DoesNotContain ("[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android30.0\")]", ifaceActual, StringComparison.Ordinal, "Should not contain UnsupportedOSPlatform on interface property override!");
		}

		[TestMethodAttribute]
		public void UnsupportedOSPlatformIgnoresPropertySetterMovedToStandaloneBaseMethod ()
		{
			var xml = @$"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.example' jni-name='com/example'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='Base' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='false' name='setValue' bridge='false' managedName='SetRawValue' native='false' propertyName='RawValue' return='void' static='false' synchronized='false' synthetic='false' visibility='public'>
			         <parameter name='value' type='java.lang.Object' />
			       </method>
			     </class>
			    <class abstract='false' deprecated='not deprecated' extends='com.example.Base' extends-generic-aware='com.example.Base' final='false' name='Derived' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='false' name='getValue' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public' />
			       <method abstract='false' deprecated='not deprecated' final='false' name='setValue' bridge='false' native='false' return='void' static='false' synchronized='false' synthetic='false' visibility='public' removed-since='15'>
			         <parameter name='value' type='java.lang.Object' />
			       </method>
			     </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "Derived");
			var property = klass.Properties.Single (p => p.Name == "Value");
			var actual = GetGeneratedTypeOutput (klass);

			Assert.IsNotNull (property.Setter, "The removed setter must be tested as a property accessor.");
			Assert.Contains ("public virtual Java.Lang.Object Value {", actual);
			Assert.Contains ("set {", actual);
			Assert.DoesNotContain ("[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android15.0\")]", actual, StringComparison.Ordinal);
		}

		[TestMethodAttribute]
		public void UnsupportedOSPlatformIgnoresSpecializedGenericBasePropertySetter ()
		{
			var xml = @$"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='android.widget' jni-name='android/widget'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Adapter' static='false' visibility='public' />
			    <interface abstract='true' deprecated='not deprecated' final='false' name='ListAdapter' static='false' visibility='public'>
			       <implements name='android.widget.Adapter' name-generic-aware='android.widget.Adapter' />
			     </interface>
			    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='AdapterView' static='false' visibility='public'>
			       <typeParameters>
			         <typeParameter name='T' interfaceBounds='android.widget.Adapter'>
			           <genericConstraints>
			             <genericConstraint type='android.widget.Adapter' />
			           </genericConstraints>
			         </typeParameter>
			       </typeParameters>
			       <method abstract='true' deprecated='not deprecated' final='false' name='getAdapter' bridge='false' native='false' return='T' static='false' synchronized='false' synthetic='false' visibility='public' />
			       <method abstract='true' deprecated='not deprecated' final='false' name='setAdapter' bridge='false' native='false' return='void' static='false' synchronized='false' synthetic='false' visibility='public'>
			         <parameter name='value' type='T' />
			       </method>
			     </class>
			    <class abstract='false' deprecated='not deprecated' extends='android.widget.AdapterView' extends-generic-aware='android.widget.AdapterView&lt;android.widget.ListAdapter&gt;' final='false' name='GridView' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='false' name='getAdapter' bridge='false' native='false' return='android.widget.ListAdapter' static='false' synchronized='false' synthetic='false' visibility='public' />
			       <method abstract='false' deprecated='not deprecated' final='false' name='setAdapter' bridge='false' native='false' return='void' static='false' synchronized='false' synthetic='false' visibility='public' removed-since='15'>
			         <parameter name='value' type='android.widget.ListAdapter' />
			       </method>
			     </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "GridView");
			var property = klass.Properties.Single (p => p.Name == "Adapter");
			var actual = GetGeneratedTypeOutput (klass);

			Assert.IsNotNull (property.Setter, "The specialized setter must be tested as a property accessor.");
			Assert.Contains ("set {", actual);
			Assert.DoesNotContain ("[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android15.0\")]", actual, StringComparison.Ordinal);
		}

		[TestMethodAttribute]
		public void UnsupportedOSPlatformPreservesPropertySetterForDifferentGenericBaseParameter ()
		{
			var xml = @$"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='true' name='String' static='false' visibility='public' />
			  </package>
			  <package name='com.example' jni-name='com/example'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Container' static='false' visibility='public'>
			       <typeParameters>
			         <typeParameter name='E' />
			       </typeParameters>
			     </interface>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='Base' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='false' name='setValue' bridge='false' native='false' return='void' static='false' synchronized='false' synthetic='false' visibility='public'>
			         <parameter name='value' type='com.example.Container&lt;java.lang.String&gt;' />
			       </method>
			     </class>
			    <class abstract='false' deprecated='not deprecated' extends='com.example.Base' extends-generic-aware='com.example.Base' final='false' name='Derived' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='false' name='getValue' bridge='false' native='false' return='java.lang.String' static='false' synchronized='false' synthetic='false' visibility='public' />
			       <method abstract='false' deprecated='not deprecated' final='false' name='setValue' bridge='false' native='false' return='void' static='false' synchronized='false' synthetic='false' visibility='public' removed-since='15'>
			         <parameter name='value' type='java.lang.String' />
			       </method>
			     </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var baseSetter = gens.Single (g => g.Name == "Base").GetAllMethods ().Single (m => m.JavaName == "setValue");
			var klass = gens.Single (g => g.Name == "Derived");
			var property = klass.Properties.Single (p => p.Name == "Value");
			var actual = GetGeneratedTypeOutput (klass);

			Assert.IsTrue (baseSetter.Parameters [0].IsGeneric, $"Expected a concrete generic parameter, but found {baseSetter.Parameters [0].Symbol.GetType ().FullName}.");
			Assert.IsNotNull (property.Setter, "The removed setter must be tested as a property accessor.");
			Assert.Contains ("set {", actual);
			Assert.Contains ("[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android15.0\")]", actual);
		}

		[TestMethodAttribute]
		[CombinatorialData]
		public void StringPropertyOverride ([CombinatorialValues ("true", "false")] string final)
		{
			var xml = @$"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object'
			      final='true' name='String' static='false' visibility='public'>
			    </class>
			  </package>
			  <package name='android.widget' jni-name='android/widget'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='TextView' static='false' visibility='public'>
			       <method abstract='false' deprecated='not deprecated' final='{final}' name='getText' bridge='false' native='false' return='java.lang.CharSequence' static='false' synchronized='false' synthetic='false' visibility='public'>
			       </method>
			       <method abstract='false' deprecated='not deprecated' final='{final}' name='setText' bridge='false' native='false' return='void' static='false' synchronized='false' synthetic='false' visibility='public'>
			         <parameter name='text' type='java.lang.CharSequence'>
			         </parameter>
			       </method>
			     </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "TextView");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// Both accessors call Java directly. Overridable members always make a Java virtual call (`InvokeAbstract*`),
			// which reaches managed overrides through their Java callable wrappers.
			var invoke = final == "true" ? "Nonvirtual" : "Abstract";
			Assert.Contains ($$"""
		get {
			const string __id = "getText.()Ljava/lang/CharSequence;";
			unsafe {
				// SAFETY: __id fixes argument types/count; string arguments, CharSequence results, and array elements are JNI locals that stay on this thread and are released in finally.
				global::Java.Interop.JniObjectReference __rm = default;
				try {
					__rm = _members.InstanceMethods.Invoke{{invoke}}ObjectMethod (__id, this, null);
					return JNIEnv.GetCharSequence (__rm.Handle, JniHandleOwnership.DoNotTransfer);
				} finally {
					global::Java.Interop.JniObjectReference.Dispose (ref __rm);
				}
			}
		}
		set {
			const string __id = "setText.(Ljava/lang/CharSequence;)V";
			unsafe {
				// SAFETY: __id fixes argument types/count; string arguments, CharSequence results, and array elements are JNI locals that stay on this thread and are released in finally.
				global::Java.Interop.JniObjectReference native_text = default;
				try {
					native_text = global::Java.Interop.JniEnvironment.Strings.NewString (value);
					JniArgumentValue* __args = stackalloc JniArgumentValue [1];
					__args [0] = new JniArgumentValue (native_text);
					_members.InstanceMethods.Invoke{{invoke}}VoidMethod (__id, this, __args);
				} finally {
					global::Java.Interop.JniObjectReference.Dispose (ref native_text);
				}
			}
		}
""", writer.ToString ());
		}

		[TestMethodAttribute]
		public void StringOverloadKeepsManagedCallWhenSignatureDiffersFromJava ()
		{
			// `return` disagrees with `jni-signature`, as for `AbstractStringBuilder.append ()`, so the
			// generated `__id` doesn't exist in Java and the overload must call the managed member.
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='Builder' static='false' visibility='public' jni-signature='Ljava/lang/Builder;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='append' jni-signature='(Ljava/lang/CharSequence;)Ljava/lang/Builder;' bridge='false' native='false' return='java.lang.Object' static='false' synchronized='false' synthetic='false' visibility='public'>
			        <parameter name='s' type='java.lang.CharSequence' />
			      </method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "Builder");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var actual = writer.ToString ();
			Assert.Contains ("Java.Lang.Object __result = Append (jls_s);", actual);
			Assert.DoesNotContain ("global::Java.Interop.JniEnvironment.Strings.NewString (s)", actual);
		}

		[TestMethodAttribute]
		public void CallbackVariableNamesShouldntCollide ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Object2' static='false' visibility='public' jni-signature='Ljava/lang/Object2;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyClass;'>
			      <method abstract=""false"" deprecated=""not deprecated"" final=""false"" name=""setDetectorMode"" jni-signature=""(I)Ljava/lang/Object;"" bridge=""false"" native=""false"" return=""java.lang.Object"" jni-return=""Ljava/lang/Object;"" static=""false"" synchronized=""false"" synthetic=""false"" visibility=""public"" return-not-null=""true"">
			        <parameter name=""detectorMode"" type=""int"" jni-type=""I"" />
			      </method>
			      <method abstract=""false"" deprecated=""not deprecated"" final=""false"" name=""setDetectorMode"" jni-signature=""(I)Ljava/lang/Object2;"" bridge=""false"" native=""false"" return=""java.lang.Object2"" jni-return=""Ljava/lang/Object2;"" static=""false"" synchronized=""false"" synthetic=""false"" visibility=""public"" return-not-null=""true"" managedName=""SetDetectorMode2"">
			        <parameter name=""p0"" type=""int"" jni-type=""I"" />
			      </method>
			    </class>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "MyClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();
			var a = writer.ToString ();
			var lines = GetLinesThatStartWith (writer.ToString (), "static Delegate cb_");

			// Ensure that 2 cb_ delegates got written, and they do not have the same name
			Assert.AreEqual (2, lines.Count ());
			Assert.AreNotEqual (lines.ElementAt (0), lines.ElementAt (1));
		}

		[TestMethodAttribute]
		public void ManagedOverride_NewOnFinalOverrideAndAbstractProperty ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='Base' static='false' visibility='public' jni-signature='Lcom/example/Base;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='work' jni-signature='()V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				    <class abstract='true' deprecated='not deprecated' extends='com.example.Base' extends-generic-aware='com.example.Base' final='false' name='Derived' static='false' visibility='public' jni-signature='Lcom/example/Derived;'>
				      <method abstract='false' deprecated='not deprecated' final='true' name='work' jni-signature='()V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='new' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' managedOverride='new' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			var derived = gens.Single (g => g.Name == "Derived");
			var source = GetGeneratedTypeOutput (derived);

			// managedOverride="new" on a final override must not emit `sealed`
			Assert.Contains ("public new void Work ()", source);
			Assert.DoesNotContain ("new sealed", source);

			// managedOverride="new" on an abstract property over an existing base property must emit `new abstract` with callbacks
			Assert.Contains ("public new abstract int Value {", source);
			Assert.DoesNotContain ("public override abstract int Value", source);
			Assert.Contains ("static Delegate GetGetValueHandler ()", source);
		}

		[TestMethodAttribute]
		public void InterfaceInvokerMethod_OverrideAndNewSelection ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='clone' jni-signature='()Ljava/lang/Object;' bridge='false' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='protected' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='equals' jni-signature='(Ljava/lang/Object;)Z' bridge='false' native='false' return='boolean' jni-return='Z' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='obj' type='java.lang.Object' jni-type='Ljava/lang/Object;' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='false' name='hashCode' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='toString' jni-signature='()Ljava/lang/String;' bridge='false' native='false' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Standard' static='false' visibility='public' jni-signature='Lcom/example/Standard;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='equals' jni-signature='(Ljava/lang/Object;)Z' bridge='false' native='false' return='boolean' jni-return='Z' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='o' type='java.lang.Object' jni-type='Ljava/lang/Object;' />
				      </method>
				      <method abstract='true' deprecated='not deprecated' final='false' name='hashCode' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='toString' jni-signature='()Ljava/lang/String;' bridge='false' native='false' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='clone' jni-signature='()Ljava/lang/Object;' bridge='false' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='handle' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='x' type='int' jni-type='I' />
				      </method>
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='MismatchedReturn' static='false' visibility='public' jni-signature='Lcom/example/MismatchedReturn;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='toString' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			var jlo = gens.Single (g => g.FullName == "Java.Lang.Object");
			var standard = gens.Single (g => g.Name == "IStandard");
			var mismatched = gens.Single (g => g.Name == "IMismatchedReturn");

			var jloSource = GetGeneratedTypeOutput (jlo);
			builder.Clear ();
			var standardSource = GetGeneratedTypeOutput (standard);
			builder.Clear ();
			var mismatchedSource = GetGeneratedTypeOutput (mismatched);

			var standardInvoker = standardSource.Substring (standardSource.IndexOf ("internal partial class IStandardInvoker", StringComparison.Ordinal));
			Assert.Contains ("public override bool Equals (Java.Lang.Object o)", standardInvoker);
			Assert.Contains ("public override int GetHashCode ()", standardInvoker);
			Assert.Contains ("public override string ToString ()", standardInvoker);
			Assert.Contains ("public new Java.Lang.Object Clone ()", standardInvoker);
			Assert.Contains ("public new void Handle (int x)", standardInvoker);

			var mismatchedInvoker = mismatchedSource.Substring (mismatchedSource.IndexOf ("internal partial class IMismatchedReturnInvoker", StringComparison.Ordinal));
			Assert.Contains ("public new int ToString ()", mismatchedInvoker);
			Assert.DoesNotContain ("public override int ToString ()", mismatchedInvoker);

			var delegates = string.Join ("\n", options.GetJniMarshalDelegates ().Select (d => {
				var parts = d.Split ('_');
				var ret = parts [3] switch { "V" => "void", "I" => "int", "B" => "sbyte", _ => "IntPtr" };
				var ps = string.Join (", ", parts [2].Select ((c, i) => (c switch { 'I' => "int", 'B' => "sbyte", _ => "IntPtr" }) + $" p{i}"));
				return $"delegate {ret} {d} ({ps});";
			}));

			var assembly = Compiler.CompileSources ([
				"using System; using Android.Runtime; using Java.Interop; namespace Java.Lang {\n" + jloSource + "\n}",
				"using System; using Android.Runtime; using Java.Interop; namespace Com.Example {\n" + standardSource + "\n" + mismatchedSource + "\n}",
				"using System;\n" + delegates,
			], out var hasErrors, out var output, out _, allowWarnings: true);
			Assert.IsFalse (hasErrors, output);

			var standardType = assembly.GetType ("Com.Example.IStandardInvoker", throwOnError: true);
			var jloType = assembly.GetType ("Java.Lang.Object", throwOnError: true);
			Assert.IsFalse (standardType.GetMethod ("Equals", [jloType]).Attributes.HasFlag (System.Reflection.MethodAttributes.NewSlot));
			Assert.IsFalse (standardType.GetMethod ("GetHashCode", Type.EmptyTypes).Attributes.HasFlag (System.Reflection.MethodAttributes.NewSlot));
			Assert.IsFalse (standardType.GetMethod ("ToString", Type.EmptyTypes).Attributes.HasFlag (System.Reflection.MethodAttributes.NewSlot));
			Assert.IsTrue (standardType.GetMethod ("Clone", Type.EmptyTypes).Attributes.HasFlag (System.Reflection.MethodAttributes.NewSlot));
			Assert.IsTrue (standardType.GetMethod ("Handle", [typeof (int)]).Attributes.HasFlag (System.Reflection.MethodAttributes.NewSlot));

			var mismatchedType = assembly.GetType ("Com.Example.IMismatchedReturnInvoker", throwOnError: true);
			Assert.IsTrue (mismatchedType.GetMethod ("ToString", Type.EmptyTypes).Attributes.HasFlag (System.Reflection.MethodAttributes.NewSlot));
		}

		[TestMethodAttribute]
		public void HidingEdgeCases_VarargsInterfaceConstsExternalInternalAndOrder ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='BaseIface' static='false' visibility='public' jni-signature='Lcom/example/BaseIface;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='accept' jni-signature='([I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='values' type='int[]' jni-type='[I' />
				      </method>
				      <method abstract='true' deprecated='not deprecated' final='false' name='iBaseIface' jni-signature='()V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='DerivedIface' static='false' visibility='public' jni-signature='Lcom/example/DerivedIface;'>
				      <implements name='com.example.BaseIface' name-generic-aware='com.example.BaseIface' jni-type='Lcom/example/BaseIface;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='accept' jni-signature='([I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='values' type='int...' jni-type='[I' />
				      </method>
				      <method abstract='true' deprecated='not deprecated' final='false' name='invokeIBaseIface' jni-signature='()V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='ConstsA' static='false' visibility='public' jni-signature='Lcom/example/ConstsA;'>
				      <field deprecated='not deprecated' final='true' name='FOO' jni-signature='I' static='true' transient='false' type='int' value='1' visibility='public' volatile='false' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='ConstsB' static='false' visibility='public' jni-signature='Lcom/example/ConstsB;'>
				      <field deprecated='not deprecated' final='true' name='BAR' jni-signature='I' static='true' transient='false' type='int' value='2' visibility='public' volatile='false' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' final='false' name='BaseWithDupField' static='false' visibility='public' jni-signature='Lcom/example/BaseWithDupField;'>
				      <implements name='com.example.ConstsA' name-generic-aware='com.example.ConstsA' jni-type='Lcom/example/ConstsA;' />
				      <field deprecated='not deprecated' final='true' name='FOO' jni-signature='I' static='true' transient='false' type='int' value='1' visibility='public' volatile='false' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='com.example.BaseWithDupField' extends-generic-aware='com.example.BaseWithDupField' final='false' name='DerivedWithConsts' static='false' visibility='public' jni-signature='Lcom/example/DerivedWithConsts;'>
				      <implements name='com.example.ConstsB' name-generic-aware='com.example.ConstsB' jni-type='Lcom/example/ConstsB;' />
				    </class>
				  </package>
				</api>
				""";

			var doc = XDocument.Parse (xml);
			var gens = XmlApiImporter.Parse (doc, options);
			foreach (var gen in gens)
				options.SymbolTable.AddType (gen);
			foreach (var gen in gens)
				gen.Validate (options, new GenericParameterDefinitionList (), generator.Context);
			foreach (var gen in gens)
				gen.FillProperties ();

			// Generate DerivedIface BEFORE BaseIface (and without FixupMethodOverrides) to verify order independence
			var derivedIface = gens.Single (g => g.Name == "IDerivedIface");
			var derivedIfaceOut = GetGeneratedTypeOutput (derivedIface);
			Assert.Contains ("new void Accept (params int[] values);", derivedIfaceOut);
			Assert.Contains ("new void InvokeIBaseIface ();", derivedIfaceOut);

			// BaseWithDupField already declares Foo, so it emits no InterfaceConsts; DerivedWithConsts must not emit `new` on InterfaceConsts
			builder.Clear ();
			var derivedWithConsts = gens.Single (g => g.Name == "DerivedWithConsts");
			var derivedWithConstsOut = GetGeneratedTypeOutput (derivedWithConsts);
			Assert.Contains ("public static class InterfaceConsts {", derivedWithConstsOut);
			Assert.DoesNotContain ("public new static class InterfaceConsts", derivedWithConstsOut);

			// External (IsGeneratable == false) base class with an internal const field must not trigger `new` on derived class
			var externalBase = new ClassGen (new GenBaseSupport {
				FullName = "Com.Example.ExternalBase",
				IsGeneratable = false,
				JavaSimpleName = "ExternalBase",
				Name = "ExternalBase",
				Namespace = "Com.Example",
				PackageName = "com.example",
				Visibility = "public",
			}) {
				BaseType = "java.lang.Object",
			};
			externalBase.AddField (new Field {
				IsFinal = true,
				IsStatic = true,
				JavaName = "INTERNAL_CONST",
				Name = "InternalConst",
				SetterParameter = new Parameter ("value", "int", "int", false),
				TypeName = "int",
				Value = "1",
				Visibility = "internal",
			});
			options.SymbolTable.AddType (externalBase);
			externalBase.Validate (options, new GenericParameterDefinitionList (), generator.Context);

			var sub = new ClassGen (new GenBaseSupport {
				FullName = "Com.Example.ExternalDerived",
				IsGeneratable = true,
				JavaSimpleName = "ExternalDerived",
				Name = "ExternalDerived",
				Namespace = "Com.Example",
				PackageName = "com.example",
				Visibility = "public",
			}) {
				BaseType = "com.example.ExternalBase",
			};
			sub.AddField (new Field {
				IsFinal = true,
				IsStatic = true,
				JavaName = "INTERNAL_CONST",
				Name = "InternalConst",
				SetterParameter = new Parameter ("value", "int", "int", false),
				TypeName = "int",
				Value = "2",
				Visibility = "public",
			});
			sub.Validate (options, new GenericParameterDefinitionList (), generator.Context);
			builder.Clear ();
			var subOut = GetGeneratedTypeOutput (sub);
			Assert.Contains ("public const int InternalConst = (int) 2;", subOut);
			Assert.DoesNotContain ("public new const int InternalConst", subOut);
		}
	}

	abstract class CodeGeneratorTests : CodeGeneratorTestBase
	{
		[TestMethodAttribute]
		public void WriteClass ()
		{
			var @class = SupportTypeBuilder.CreateClass ("java.code.MyClass", options);

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			AssertTargetedExpected (nameof (WriteClass), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteObjectField ()
		{
			options.SymbolTable.AddType (new TestClass (null, "Java.Lang.Object"));
			var eClass = new TestClass ("Java.Lang.Object", "java.code.Example");
			options.SymbolTable.AddType (eClass);

			var @class = new TestClass ("Object", "java.code.MyClass");

			var field   = SupportTypeBuilder.CreateField ("field", options, "java.code.Example");

			@class.Fields.Add (field);

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			AssertTargetedExpected (nameof (WriteObjectField), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteInterfaceListenerProperty ()
		{
			var iface = SupportTypeBuilder.CreateInterface ("java.code.IMyInterface", options);
			new InterfaceListenerProperty (iface, "MyName", "MyNameSpec", "MyMethodName", "MyFullDelegateName", options).Write (new CodeWriter (writer));

			AssertOriginalExpected (nameof (WriteInterfaceListenerProperty), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ListenerEventUsesConnectorForSameListener ()
		{
			// 'addEventListener' checks the listener type; 'addOtherListener' checks that the paired one-argument remover is used.
			var gens = ParseApiDefinition ("""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='android.os'>
				    <class name='Handler' extends='java.lang.Object' visibility='public' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <interface name='FirstListener' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='onFirst' return='void' visibility='public' abstract='true' static='false' deprecated='not deprecated' />
				    </interface>
				    <interface name='SecondListener' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='onSecond' return='void' visibility='public' abstract='true' static='false' deprecated='not deprecated' />
				    </interface>
				    <class name='Target' extends='java.lang.Object' visibility='public' deprecated='not deprecated'>
				      <method name='addEventListener' return='void' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated'>
				        <parameter name='listener' type='com.example.SecondListener' />
				      </method>
				      <method name='addEventListener' return='void' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated'>
				        <parameter name='listener' type='com.example.FirstListener' />
				        <parameter name='handler' type='android.os.Handler' />
				      </method>
				      <method name='addOtherListener' return='void' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated' kotlin-opt-in='com.example.ExperimentalListenerApi' kotlin-opt-in-message='Listener registration is experimental.'>
				        <parameter name='listener' type='com.example.FirstListener' />
				        <parameter name='handler' type='android.os.Handler' />
				      </method>
				      <method name='addOtherListener' return='void' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated' kotlin-opt-in='com.example.ExperimentalListenerApi' kotlin-opt-in-message='Listener registration is experimental.'>
				        <parameter name='listener' type='com.example.FirstListener' />
				      </method>
				      <method name='removeOtherListener' return='void' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated'>
				        <parameter name='listener' type='com.example.FirstListener' />
				        <parameter name='handler' type='android.os.Handler' />
				      </method>
				      <method name='removeOtherListener' return='void' visibility='public' abstract='false' static='false' final='false' deprecated='Use removeNewListener' kotlin-deprecated-level='ERROR'>
				        <parameter name='listener' type='com.example.FirstListener' />
				      </method>
				      <method name='addWarningListener' return='void' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated'>
				        <parameter name='listener' type='com.example.SecondListener' />
				      </method>
				      <method name='removeWarningListener' return='void' visibility='public' abstract='false' static='false' final='false' deprecated='Deprecated warning remover'>
				        <parameter name='listener' type='com.example.SecondListener' />
				      </method>
				    </class>
				  </package>
				</api>
				""");
			var source = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Target")).Replace ("\t", "");
			var nl = Environment.NewLine;

			Assert.Contains ($"__CreateIFirstListenerImplementor,{nl}AddEventListener_Event_With_Handler_Helper,{nl}", source);
			Assert.Contains ($"__CreateIFirstListenerImplementor,{nl}AddOtherListener,{nl}", source);
			var eventRegionStart = source.IndexOf ("#region \"Event implementation for Com.Example.IFirstListener\"", StringComparison.Ordinal);
			var eventStart = eventRegionStart < 0 ? -1 : source.IndexOf ("public event", eventRegionStart, StringComparison.Ordinal);
			Assert.IsTrue (eventStart >= 0, "Generated listener event was not found.");
			var eventSnippetStart = Math.Max (0, eventStart - 400);
			var eventSnippet = source.Substring (eventSnippetStart, Math.Min (source.Length - eventSnippetStart, eventStart - eventSnippetStart + 100));
			Assert.Contains ("[global::System.Obsolete (@\"Use removeNewListener\", error: true)]", eventSnippet);
			Assert.Contains ("[global::System.Diagnostics.CodeAnalysis.Experimental (\"ExperimentalListenerApi\", Message = @\"Listener registration is experimental.\")]", eventSnippet);
			Assert.Contains ("#pragma warning disable 0618", source);
		}

		[TestMethodAttribute]
		[DataRow (true)]
		[DataRow (false)]
		public void GenericExplicitImplementationChecksNonNullString (bool notNull)
		{
			var gens = ParseApiDefinition ($$"""
				<api>
				  <package name='java.lang'>
				    <class name='Object' visibility='public' deprecated='not deprecated' />
				    <class name='String' extends='java.lang.Object' visibility='public' final='true' deprecated='not deprecated' />
				  </package>
				  <package name='com.example'>
				    <interface name='Sink' visibility='public' abstract='true' deprecated='not deprecated'>
				      <typeParameters><typeParameter name='T' /></typeParameters>
				      <method name='accept' return='void' visibility='public' abstract='true' static='false' deprecated='not deprecated'>
				        <parameter name='value' type='T' not-null='{{(notNull ? "true" : "false")}}' />
				      </method>
				      <method name='getValue' return='T' visibility='public' abstract='true' static='false' deprecated='not deprecated' />
				    </interface>
				    <class name='StringSink' extends='java.lang.Object' visibility='public' deprecated='not deprecated'>
				      <implements name='com.example.Sink' name-generic-aware='com.example.Sink&lt;java.lang.String&gt;' />
				      <method name='accept' return='void' visibility='public' abstract='false' static='false' final='false' deprecated='Use concrete accept' kotlin-deprecated-level='ERROR'>
				        <parameter name='value' type='java.lang.String' />
				      </method>
				      <method name='getValue' return='java.lang.String' visibility='public' abstract='false' static='false' final='false' deprecated='Use concrete getter' kotlin-deprecated-level='ERROR' />
				    </class>
				  </package>
				</api>
				""");
			var source = GetGeneratedTypeOutput (gens.Single (g => g.Name == "StringSink"));

			Assert.Contains ("Accept (value?.ToString ()", source);
			Assert.AreEqual (notNull, source.Contains ("value?.ToString () ?? throw new global::Java.Lang.NullPointerException ()"));
			Assert.AreEqual (2, System.Text.RegularExpressions.Regex.Matches (source, @"\[global::System\.Obsolete \(@""Use concrete accept"", error: true\)\]").Count);
			Assert.AreEqual (2, System.Text.RegularExpressions.Regex.Matches (source, @"\[global::System\.Obsolete \(@""Use concrete getter"", error: true\)\]").Count);
		}

		[TestMethodAttribute]
		public void WriteInterface ()
		{
			var iface = SupportTypeBuilder.CreateInterface ("java.code.IMyInterface", options);
			var gen_info = new GenerationInfo (null, null, null);

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, gen_info);
			generator.Context.ContextTypes.Pop ();

			AssertTargetedExpected (nameof (WriteInterface), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteMethodWithCharSequenceArrays ()
		{
			var gens = ParseApiDefinition (@"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>

			  <package name='com.example' jni-name='com/example'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='MyClass' static='false' visibility='public' jni-signature='Lcom/example/MyClass;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='echo' jni-signature='([Ljava/lang/CharSequence;)[Ljava/lang/CharSequence;' bridge='false' native='false' return='java.lang.CharSequence[]' jni-return='[Ljava/lang/CharSequence;' static='false' synchronized='false' synthetic='false' visibility='public'>
			        <parameter name='messages' type='java.lang.CharSequence[]' jni-type='[Ljava/lang/CharSequence;'>
			        </parameter>
			      </method>
			    </class>
			  </package>
			</api>");

			var @class = gens.OfType<ClassGen> ().First (c => c.Name == "MyClass");

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			AssertOriginalTargetExpected (nameof (WriteMethodWithCharSequenceArrays), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WritePropertyExplicitInterfaceParameterName ()
		{
			// Fix a case where we were not overriding a property setter's parameter name ("p0")
			// to "value", resulting in invalid C#.  Like:
			// public string MyProperty {
			//   set => my_property = p0;
			// }
			var gens = ParseApiDefinition (@"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Long' static='false' visibility='public' jni-signature='Ljava/lang/Long;' />
			  </package>

			  <package name='com.google.android.material.datepicker' jni-name='com/google/android/material/datepicker'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='SingleDateSelector' static='false' visibility='public' jni-signature='Lcom/google/android/material/datepicker/SingleDateSelector;'>
			      <implements name='com.google.android.material.datepicker.DateSelector' name-generic-aware='com.google.android.material.datepicker.DateSelector&lt;java.lang.Long&gt;' jni-type='Lcom/google/android/material/datepicker/DateSelector&lt;Ljava/lang/Long;&gt;;'>
			      </implements>
			      <method abstract='false' deprecated='not deprecated' final='false' name='getSelection' jni-signature='()Ljava/lang/Long;' bridge='false' native='false' return='java.lang.Long' jni-return='Ljava/lang/Long;' static='false' synchronized='false' synthetic='false' visibility='public'>
			      </method>
			      <method abstract='false' deprecated='not deprecated' final='false' name='setSelection' jni-signature='(Ljava/lang/Long;)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				<parameter name='selection' type='java.lang.Long' jni-type='Ljava/lang/Long;'>
				</parameter>
			      </method>
			    </class>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='DateSelector' static='false' visibility='public' jni-signature='Lcom/google/android/material/datepicker/DateSelector;'>
			      <typeParameters>
				<typeParameter name='S' classBound='java.lang.Object' jni-classBound='Ljava/lang/Object;'></typeParameter>
			      </typeParameters>
			      <method abstract='true' deprecated='not deprecated' final='false' name='getSelection' jni-signature='()Ljava/lang/Object;' bridge='false' native='false' return='S' jni-return='TS;' static='false' synchronized='false' synthetic='false' visibility='public'>
			      </method>
			      <method abstract='true' deprecated='not deprecated' final='false' name='setSelection' jni-signature='(Ljava/lang/Object;)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				<parameter name='p0' type='S' jni-type='TS;'>
				</parameter>
			      </method>
			    </interface>
			  </package>
			</api>");

			var @class = gens.OfType<ClassGen> ().First (c => c.Name == "SingleDateSelector");

			generator.Context.ContextTypes.Push (@class);
			generator.WriteType (@class, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var result = writer.ToString ().NormalizeLineEndings ();
			Assert.IsFalse (result.Contains ("p0"));
		}

		[TestMethodAttribute]
		public void WriteBoundMethodAbstractDeclarationWithGenericReturn ()
		{
			// Fix a case where the ReturnType of a class method implementing a generic interface method
			// that has a generic parameter type return (like T) wasn't getting set, resulting in a NRE.
			var gens = ParseApiDefinition (@"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			    <interface abstract='false' deprecated='not deprecated' final='false' name='Comparable' static='false' visibility='public' jni-signature='Ljava/lang/Double;' />
			  </package>

			  <package name='com.example' jni-name='com/example'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='FlowIterator' static='false' visibility='public' jni-signature='Lcom/example/FlowIterator;'>
			      <typeParameters>
			        <typeParameter name='R' classBound='java.lang.Object' jni-classBound='Ljava/lang/Object;'></typeParameter>
			      </typeParameters>
			      <method abstract='true' deprecated='not deprecated' final='false' name='next' jni-signature='()Ljava/lang/Object;' bridge='false' native='false' return='R' jni-return='TR;' static='false' synchronized='false' synthetic='false' visibility='public' />
			    </interface>
			    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='FlowIterator.RangeIterator' static='true' visibility='public' jni-signature='Lcom/example/FlowIterator$RangeIterator;'>
			      <implements name='com.example.FlowIterator' name-generic-aware='com.example.FlowIterator&lt;T&gt;' jni-type='Lcom/example/FlowIterator&lt;TT;&gt;;'></implements>
			      <typeParameters>
			        <typeParameter name='T' interfaceBounds='java.lang.Comparable&lt;T&gt;' jni-interfaceBounds='Ljava/lang/Comparable&lt;TT;&gt;;'>
			          <genericConstraints>
			            <genericConstraint type='java.lang.Comparable&lt;T&gt;'></genericConstraint>
			          </genericConstraints>
			        </typeParameter>
			      </typeParameters>
			      <method abstract='false' deprecated='not deprecated' final='false' name='next' jni-signature='()Ljava/lang/Comparable;' bridge='false' native='false' return='T' jni-return='TT;' static='false' synchronized='false' synthetic='false' visibility='public' />
			    </class>
			  </package>
			</api>");

			var declIface = gens.OfType<InterfaceGen> ().Single (c => c.Name == "IFlowIterator");
			var declClass = options.SupportNestedInterfaceTypes
				? declIface.NestedTypes.OfType<ClassGen> ().Single (c => c.Name == "RangeIterator")
				: declIface.NestedTypes.OfType<ClassGen> ().Single (c => c.Name == "FlowIteratorRangeIterator");
			var method = declClass.Methods.Single ();

			var bmad = new BoundMethodAbstractDeclaration (declClass, method, options, null);
			var source_writer = new CodeWriter (writer);

			bmad.Write (source_writer);

			var expected = options.SupportNestedInterfaceTypes
				? @"Java.Lang.Object Com.Example.IFlowIterator.RangeIterator.Next ()
					{
					  throw new NotImplementedException ();
					}"
				: @"Java.Lang.Object Com.Example.FlowIteratorRangeIterator.Next ()
					{
					  throw new NotImplementedException ();
					}";

			// Ignore nullable operator so this test works on all generators  ;)
			Assert.AreEqual (expected.NormalizeLineEndings (), writer.ToString ().NormalizeLineEndings ().Replace ("?", ""));
		}

		[TestMethodAttribute]
		public void InterfaceInvokerMergesPropertiesFromHiddenAndPublicAncestors ()
		{
			var xml = """
				<api>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()I' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='setValue' jni-signature='(I)V' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='int' jni-type='I' />
				      </method>
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()I' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				    </interface>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			var leaf = gens.Single (g => g.Name == "ILeaf");
			var output = GetGeneratedTypeOutput (leaf);
			var invoker = output.Substring (output.IndexOf ("internal partial class ILeafInvoker", StringComparison.Ordinal));

			Assert.Contains ("Com.Example.IParent", output);
			Assert.Contains ("public int Value {", invoker);
			Assert.Contains ("set {", invoker);
			Assert.Contains ("((Com.Example.IParent) __this).Value = value;", invoker);
			KotlinInlineClassEndToEndTests.AssertCompiles (output + """
				delegate int _JniMarshal_PP_I (IntPtr jnienv, IntPtr native__this);
				delegate void _JniMarshal_PPI_V (IntPtr jnienv, IntPtr native__this, int value);
				""");
		}

		[TestMethodAttribute]
		public void InterfaceInvokerExplicitlyImplementsCovariantAncestorPropertyAndSetter ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Payload' static='false' visibility='public' jni-signature='Lcom/example/Payload;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Base' static='false' visibility='public' jni-signature='Lcom/example/Base;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Name' static='false' visibility='public' jni-signature='Lcom/example/Name;' />
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='setValue' jni-signature='(Ljava/lang/Object;)V' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='java.lang.Object' jni-type='Ljava/lang/Object;' />
				      </method>
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent2' static='false' visibility='public' jni-signature='Lcom/example/Parent2;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='setValue' jni-signature='(Ljava/lang/Object;)V' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='java.lang.Object' jni-type='Ljava/lang/Object;' />
				      </method>
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <implements name='com.example.Parent2' name-generic-aware='com.example.Parent2' jni-type='Lcom/example/Parent2;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <implements name='com.example.Parent2' name-generic-aware='com.example.Parent2' jni-type='Lcom/example/Parent2;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='TextContract' static='false' visibility='public' jni-signature='Lcom/example/TextContract;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getText' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='ItemsContract' static='false' visibility='public' jni-signature='Lcom/example/ItemsContract;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getItems' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='NameContract' static='false' visibility='public' jni-signature='Lcom/example/NameContract;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getName' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Concrete' static='false' visibility='public' jni-signature='Lcom/example/Concrete;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				      <implements name='com.example.TextContract' name-generic-aware='com.example.TextContract' jni-type='Lcom/example/TextContract;' />
				      <implements name='com.example.ItemsContract' name-generic-aware='com.example.ItemsContract' jni-type='Lcom/example/ItemsContract;' />
				      <implements name='com.example.NameContract' name-generic-aware='com.example.NameContract' jni-type='Lcom/example/NameContract;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getText' jni-signature='()Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getItems' jni-signature='()[Ljava/lang/String;' return='java.lang.String[]' jni-return='[Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getName' jni-signature='()Lcom/example/Name;' return='com.example.Name' jni-return='Lcom/example/Name;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='setValue' jni-signature='(Ljava/lang/Object;)V' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='java.lang.Object' jni-type='Ljava/lang/Object;' />
				      </method>
				    </class>
				    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' final='false' name='AbstractConcrete' static='false' visibility='public' jni-signature='Lcom/example/AbstractConcrete;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='com.example.Base' extends-generic-aware='com.example.Base' jni-extends='Lcom/example/Base;' final='false' name='InheritedConcrete' static='false' visibility='public' jni-signature='Lcom/example/InheritedConcrete;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "Payload"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IName"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent2"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "ITextContract"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IItemsContract"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "INameContract"));
			var leafOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "ILeaf"));
			var concreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Concrete"));
			var abstractConcreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "AbstractConcrete"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "Base"));
			var inheritedConcreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "InheritedConcrete"));
			var invoker = leafOutput.Substring (leafOutput.IndexOf ("internal partial class ILeafInvoker", StringComparison.Ordinal));
			var concreteClass = concreteOutput.Substring (concreteOutput.IndexOf ("public partial class Concrete", StringComparison.Ordinal));
			var abstractConcreteClass = abstractConcreteOutput.Substring (abstractConcreteOutput.IndexOf ("public abstract partial class AbstractConcrete", StringComparison.Ordinal));
			var inheritedConcreteClass = inheritedConcreteOutput.Substring (inheritedConcreteOutput.IndexOf ("public partial class InheritedConcrete", StringComparison.Ordinal));

			Assert.Contains ("public Com.Example.Payload", invoker);
			Assert.Contains ("Value {", invoker);
			Assert.Contains ("Com.Example.IParent.Value {", invoker);
			Assert.Contains ("Com.Example.IParent2.Value {", invoker);
			Assert.Contains ("((Com.Example.IParent) __this).Value = value;", invoker);
			Assert.AreEqual (1, invoker.Split ("static unsafe void n_SetValue_Ljava_lang_Object_", StringSplitOptions.None).Length - 1, invoker);
			Assert.MatchesRegex (@"Java\.Lang\.Object\?? Com\.Example\.IParent\.Value", concreteClass);
			Assert.MatchesRegex (@"Java\.Lang\.Object\?? Com\.Example\.IParent2\.Value", concreteClass);
			Assert.MatchesRegex (@"Java\.Lang\.Object\?? Com\.Example\.ITextContract\.Text", concreteClass);
			Assert.MatchesRegex (@"Java\.Lang\.Object\?? Com\.Example\.IItemsContract\.Items", concreteClass);
			Assert.MatchesRegex (@"Java\.Lang\.Object\?? Com\.Example\.INameContract\.Name", concreteClass);
			Assert.MatchesRegex (@"Java\.Lang\.Object\?? Com\.Example\.IParent\.Value", abstractConcreteClass);
			Assert.MatchesRegex (@"Java\.Lang\.Object\?? Com\.Example\.IParent\.Value", inheritedConcreteClass);
			KotlinInlineClassEndToEndTests.AssertCompiles ("#nullable disable\n" + concreteOutput + """
				delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
				delegate void _JniMarshal_PPL_V (IntPtr jnienv, IntPtr native__this, IntPtr value);
				""");
			KotlinInlineClassEndToEndTests.AssertCompiles (abstractConcreteOutput + """
				delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
				delegate void _JniMarshal_PPL_V (IntPtr jnienv, IntPtr native__this, IntPtr value);
				""");
			KotlinInlineClassEndToEndTests.AssertCompiles ("#nullable disable\n" + inheritedConcreteOutput + """
				delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
				delegate void _JniMarshal_PPL_V (IntPtr jnienv, IntPtr native__this, IntPtr value);
				""");
		}

		[TestMethodAttribute]
		public void InterfaceInvokerKeepsDifferentJavaPropertyGettersSeparate ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='isEnabled' jni-signature='()Z' return='boolean' jni-return='Z' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='getIsEnabled' jni-signature='()Z' return='boolean' jni-return='Z' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				  </package>
				</api>
				""";

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (xml).Output;
			var invoker = output.Substring (output.IndexOf ("internal partial class ILeafInvoker", StringComparison.Ordinal));

			Assert.Contains ("getIsEnabled.()Z", invoker);
			Assert.Contains ("isEnabled.()Z", invoker);
			Assert.Contains ("IParent.IsEnabled", invoker);
		}

		[TestMethodAttribute]
		public void InterfaceInvokerExplicitlyImplementsCovariantAncestorMethod ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='clone' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='protected' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='transform' jni-signature='(I)Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='int' jni-type='I' />
				      </method>
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='transform' jni-signature='(I)Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='int' jni-type='I' />
				      </method>
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Concrete' static='false' visibility='public' jni-signature='Lcom/example/Concrete;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='transform' jni-signature='(I)Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='int' jni-type='I' />
				      </method>
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			var leafOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "ILeaf"));
			var concreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Concrete"));
			var invoker = leafOutput.Substring (leafOutput.IndexOf ("internal partial class ILeafInvoker", StringComparison.Ordinal));
			var concreteClass = concreteOutput.Substring (concreteOutput.IndexOf ("public partial class Concrete", StringComparison.Ordinal));

			Assert.Contains ("Com.Example.IParent.Transform (int value)", invoker);
			Assert.MatchesRegex (@"Java\.Lang\.Object\?? Com\.Example\.IParent\.Transform \(int value\)", concreteClass);
			Assert.Contains ("transform.(I)Ljava/lang/Object;", concreteClass);
			KotlinInlineClassEndToEndTests.AssertCompiles (leafOutput + "\ndelegate IntPtr _JniMarshal_PPI_L (IntPtr jnienv, IntPtr native__this, int value);");
			KotlinInlineClassEndToEndTests.AssertCompiles (concreteOutput + "\ndelegate IntPtr _JniMarshal_PPI_L (IntPtr jnienv, IntPtr native__this, int value);");
		}

		[TestMethodAttribute]
		public void BoundClassEmitsCovariantBridgeForErasedGenericInterface ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <typeParameters><typeParameter name='T' classBound='java.lang.Object' interfaceBounds='' /></typeParameters>
				      <method abstract='true' deprecated='not deprecated' final='false' name='transform' jni-signature='(I)Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='int' jni-type='I' />
				      </method>
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Concrete' static='false' visibility='public' jni-signature='Lcom/example/Concrete;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent&lt;java.lang.String&gt;' jni-type='Lcom/example/Parent&lt;Ljava/lang/String;&gt;;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='transform' jni-signature='(I)Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='int' jni-type='I' />
				      </method>
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			var parent = (InterfaceGen) gens.Single (g => g.Name == "IParent");
			Assert.IsFalse (parent.MayHaveManagedGenericArguments);
			GetGeneratedTypeOutput (parent);
			var concreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Concrete"));
			var concreteClass = concreteOutput.Substring (concreteOutput.IndexOf ("public partial class Concrete", StringComparison.Ordinal));

			Assert.Contains ("IParent.Transform", concreteClass);
			KotlinInlineClassEndToEndTests.AssertCompiles (concreteOutput + """
				delegate IntPtr _JniMarshal_PPI_L (IntPtr jnienv, IntPtr native__this, int value);
				""");
		}

		[TestMethodAttribute]
		public void BoundClassDoesNotExplicitlyImplementStaticOrHiddenInterfaceProperties ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Payload' static='false' visibility='public' jni-signature='Lcom/example/Payload;' />
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='true' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Concrete' static='false' visibility='public' jni-signature='Lcom/example/Concrete;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='HiddenConcrete' static='false' visibility='public' jni-signature='Lcom/example/HiddenConcrete;'>
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			var concreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Concrete"));
			var hiddenConcreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "HiddenConcrete"));
			var concreteClass = concreteOutput.Substring (concreteOutput.IndexOf ("public partial class Concrete", StringComparison.Ordinal));
			var hiddenConcreteClass = hiddenConcreteOutput.Substring (hiddenConcreteOutput.IndexOf ("public partial class HiddenConcrete", StringComparison.Ordinal));

			Assert.DoesNotContain ("Com.Example.IParent.Value", concreteClass);
			Assert.DoesNotContain ("Com.Example.IParent.Value", hiddenConcreteClass);
		}

		[TestMethodAttribute]
		public void InterfaceInvokerExplicitCovariantObjectMethodHasNoNewModifier ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='clone' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='protected' />
				    </class>
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Payload' static='false' visibility='public' jni-signature='Lcom/example/Payload;' />
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='clone' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='clone' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='clone' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "Object"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IPayload"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			var leafOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "ILeaf"));
			var invoker = leafOutput.Substring (leafOutput.IndexOf ("internal partial class ILeafInvoker", StringComparison.Ordinal));

			Assert.MatchesRegex (@"Java\.Lang\.Object\?? Com\.Example\.IParent\.Clone \(\)", invoker);
			Assert.DoesNotContain ("new Java.Lang.Object Com.Example.IParent.Clone ()", invoker);
			Assert.DoesNotContain ("new Java.Lang.Object? Com.Example.IParent.Clone ()", invoker);
		}

		[TestMethodAttribute]
		public void BoundClassImplementsCovariantCharSequenceAndArrayMethods ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <interface abstract='true' deprecated='not deprecated' final='false' name='CharSequence' static='false' visibility='public' jni-signature='Ljava/lang/CharSequence;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;'>
				      <implements name='java.lang.CharSequence' name-generic-aware='java.lang.CharSequence' jni-type='Ljava/lang/CharSequence;' />
				    </class>
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='format' jni-signature='()Ljava/lang/CharSequence;' return='java.lang.CharSequence' jni-return='Ljava/lang/CharSequence;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='echo' jni-signature='()[Ljava/lang/Object;' return='java.lang.Object[]' jni-return='[Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='format' jni-signature='()Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='echo' jni-signature='()[Ljava/lang/String;' return='java.lang.String[]' jni-return='[Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Concrete' static='false' visibility='public' jni-signature='Lcom/example/Concrete;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='format' jni-signature='()Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='echo' jni-signature='()[Ljava/lang/String;' return='java.lang.String[]' jni-return='[Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			var leafOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "ILeaf"));
			builder.Clear ();
			var concreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Concrete"));
			var concreteClass = concreteOutput.Substring (concreteOutput.IndexOf ("public partial class Concrete", StringComparison.Ordinal));

			Assert.Contains ("IParent.FormatFormatted", concreteClass);
			Assert.Contains ("IParent.Echo", concreteClass);
			KotlinInlineClassEndToEndTests.AssertCompiles (leafOutput + concreteOutput + """
				delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
				""");
		}

		[TestMethodAttribute]
		public void BoundClassEmitsBridgeForErasedGenericAncestorThroughHiddenInterface ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <typeParameters><typeParameter name='T' classBound='java.lang.Object' interfaceBounds='' /></typeParameters>
				      <method abstract='true' deprecated='not deprecated' final='false' name='read' jni-signature='()Ljava/lang/Object;' return='T' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent&lt;java.lang.String&gt;' jni-type='Lcom/example/Parent&lt;Ljava/lang/String;&gt;;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='reset' jni-signature='()V' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Concrete' static='false' visibility='public' jni-signature='Lcom/example/Concrete;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='read' jni-signature='()Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='reset' jni-signature='()V' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			var parentOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			builder.Clear ();
			var leafOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "ILeaf"));
			builder.Clear ();
			var concreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Concrete"));
			var concreteClass = concreteOutput.Substring (concreteOutput.IndexOf ("partial class Concrete", StringComparison.Ordinal));

			KotlinInlineClassEndToEndTests.AssertCompiles (parentOutput + leafOutput + concreteOutput + """
				delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
				delegate void _JniMarshal_PP_V (IntPtr jnienv, IntPtr native__this);
				""");
			Assert.Contains ("IParent.Read ()", concreteClass);
		}

		[TestMethodAttribute]
		public void BoundClassEmitsExplicitInterfacePropertyWhenGetterNameCollidesWithClass ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='reset' jni-signature='()V' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Value' static='false' visibility='public' jni-signature='Lcom/example/Value;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='reset' jni-signature='()V' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			var parentOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			builder.Clear ();
			var leafOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "ILeaf"));
			builder.Clear ();
			var valueOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Value"));
			var valueClass = valueOutput.Substring (valueOutput.IndexOf ("partial class Value", StringComparison.Ordinal));

			KotlinInlineClassEndToEndTests.AssertCompiles (parentOutput + leafOutput + valueOutput + """
				delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
				delegate void _JniMarshal_PP_V (IntPtr jnienv, IntPtr native__this);
				""");
			Assert.Contains ("GetValue ()", valueClass);
			Assert.Contains ("Com.Example.IParent.Value", valueClass);
		}

		[TestMethodAttribute]
		public void BoundInterfaceDoesNotPromoteGenericContractsThroughHiddenInterfaces ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Root' static='false' visibility='public' jni-signature='Lcom/example/Root;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <typeParameters><typeParameter name='T' classBound='java.lang.Object' interfaceBounds='' /></typeParameters>
				      <implements name='com.example.Root' name-generic-aware='com.example.Root' jni-type='Lcom/example/Root;' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Ljava/lang/Object;' return='T' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent&lt;java.lang.String&gt;' jni-type='Lcom/example/Parent&lt;Ljava/lang/String;&gt;;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Concrete' static='false' visibility='public' jni-signature='Lcom/example/Concrete;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			// Parsed XML fixtures do not set the metadata flag that keeps managed generic arguments.
			((InterfaceGen) gens.Single (g => g.Name == "IParent")).MayHaveManagedGenericArguments = true;
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IRoot"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			var leafOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "ILeaf"));
			var leafDeclaration = leafOutput.Substring (0, leafOutput.IndexOf ("internal partial class ILeafInvoker", StringComparison.Ordinal));
			var concreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Concrete"));

			Assert.DoesNotContain ("IParent<string>", leafDeclaration);
			var concreteClass = concreteOutput.Substring (concreteOutput.IndexOf ("public partial class Concrete", StringComparison.Ordinal));
			Assert.DoesNotContain ("IRoot.Value", concreteClass);
			KotlinInlineClassEndToEndTests.AssertCompiles (concreteOutput + """
				delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
				""");
		}

		[TestMethodAttribute]
		public void InterfaceInvokerKeepsGenericAncestorReachedThroughVisiblePathAfterHiddenPath ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <typeParameters><typeParameter name='T' classBound='java.lang.Object' interfaceBounds='' /></typeParameters>
				      <method abstract='true' deprecated='not deprecated' final='false' name='accept' jni-signature='(Ljava/lang/Object;)V' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='value' type='T' jni-type='Ljava/lang/Object;' />
				      </method>
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent&lt;java.lang.String&gt;' jni-type='Lcom/example/Parent&lt;Ljava/lang/String;&gt;;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Visible' static='false' visibility='public' jni-signature='Lcom/example/Visible;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent&lt;java.lang.String&gt;' jni-type='Lcom/example/Parent&lt;Ljava/lang/String;&gt;;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='PublicMid' static='false' visibility='public' jni-signature='Lcom/example/PublicMid;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent&lt;java.lang.String&gt;' jni-type='Lcom/example/Parent&lt;Ljava/lang/String;&gt;;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='HiddenMid' static='false' visibility='package' jni-signature='Lcom/example/HiddenMid;'>
				      <implements name='com.example.PublicMid' name-generic-aware='com.example.PublicMid' jni-type='Lcom/example/PublicMid;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='MidLeaf' static='false' visibility='public' jni-signature='Lcom/example/MidLeaf;'>
				      <implements name='com.example.HiddenMid' name-generic-aware='com.example.HiddenMid' jni-type='Lcom/example/HiddenMid;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				      <implements name='com.example.Visible' name-generic-aware='com.example.Visible' jni-type='Lcom/example/Visible;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='ReversedLeaf' static='false' visibility='public' jni-signature='Lcom/example/ReversedLeaf;'>
				      <implements name='com.example.Visible' name-generic-aware='com.example.Visible' jni-type='Lcom/example/Visible;' />
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				    </interface>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			((InterfaceGen) gens.Single (g => g.Name == "IParent")).MayHaveManagedGenericArguments = true;
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IHidden"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IVisible"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "ILeaf"));
			var midLeafOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "IMidLeaf"));
			var output = GetGeneratedTypeOutput (gens.Single (g => g.Name == "IReversedLeaf"));
			var leafInvoker = output.Substring (output.IndexOf ("internal partial class ILeafInvoker", StringComparison.Ordinal));
			var reversedLeafInvoker = output.Substring (output.IndexOf ("internal partial class IReversedLeafInvoker", StringComparison.Ordinal));
			var midLeafInvoker = midLeafOutput.Substring (midLeafOutput.IndexOf ("internal partial class IMidLeafInvoker", StringComparison.Ordinal));

			Assert.Contains ("public void Accept (Java.Lang.Object", leafInvoker);
			Assert.Contains ("public void Accept (Java.Lang.Object", reversedLeafInvoker);
			Assert.Contains ("public void Accept (Java.Lang.Object", midLeafInvoker);
		}

		[TestMethodAttribute]
		public void BoundClassImplementsCharSequenceEnumeratorsInheritedThroughHiddenInterface ()
		{
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				    <interface abstract='true' deprecated='not deprecated' final='false' name='CharSequence' managedName='ICharSequence' static='false' visibility='public' jni-signature='Ljava/lang/CharSequence;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='length' jni-signature='()I' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='true' deprecated='not deprecated' final='false' name='charAt' jni-signature='(I)C' return='char' jni-return='C' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='index' type='int' jni-type='I' />
				      </method>
				      <method abstract='true' deprecated='not deprecated' final='false' name='subSequence' jni-signature='(II)Ljava/lang/CharSequence;' return='java.lang.CharSequence' jni-return='Ljava/lang/CharSequence;' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='start' type='int' jni-type='I' />
				        <parameter name='end' type='int' jni-type='I' />
				      </method>
				    </interface>
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Hidden' static='false' visibility='package' jni-signature='Lcom/example/Hidden;'>
				      <implements name='java.lang.CharSequence' name-generic-aware='Java.Lang.ICharSequence' jni-type='Ljava/lang/CharSequence;' />
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Leaf' static='false' visibility='public' jni-signature='Lcom/example/Leaf;'>
				      <implements name='com.example.Hidden' name-generic-aware='com.example.Hidden' jni-type='Lcom/example/Hidden;' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Concrete' static='false' visibility='public' jni-signature='Lcom/example/Concrete;'>
				      <implements name='com.example.Leaf' name-generic-aware='com.example.Leaf' jni-type='Lcom/example/Leaf;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='length' jni-signature='()I' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='charAt' jni-signature='(I)C' return='char' jni-return='C' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='index' type='int' jni-type='I' />
				      </method>
				      <method abstract='false' deprecated='not deprecated' final='false' name='subSequence' jni-signature='(II)Ljava/lang/CharSequence;' return='java.lang.CharSequence' jni-return='Ljava/lang/CharSequence;' static='false' synchronized='false' synthetic='false' visibility='public'>
				        <parameter name='start' type='int' jni-type='I' />
				        <parameter name='end' type='int' jni-type='I' />
				      </method>
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "Object"));
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IHidden"));
			var leafOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "ILeaf"));
			builder.Clear ();
			var concreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Concrete"));
			var concreteClass = concreteOutput.Substring (concreteOutput.IndexOf ("public partial class Concrete", StringComparison.Ordinal));

			Assert.Contains ("System.Collections.IEnumerable.GetEnumerator", concreteClass);
			Assert.Contains ("IEnumerator<char> GetEnumerator ()", concreteClass);
			var source = """
				#nullable enable
				using System;
				using Android.Runtime;
				using Java.Interop;
				namespace Java.Lang {
					public partial interface ICharSequence : System.Collections.Generic.IEnumerable<char> {}
				}
				namespace Com.Example {
				""" + leafOutput + concreteOutput + """
				delegate int _JniMarshal_PP_I (IntPtr jnienv, IntPtr native__this);
				delegate ushort _JniMarshal_PPI_s (IntPtr jnienv, IntPtr native__this, int index);
				delegate IntPtr _JniMarshal_PPII_L (IntPtr jnienv, IntPtr native__this, int start, int end);
				}
				""";
			Compiler.CompileSources ([source], out var hasErrors, out var compilerOutput);
			Assert.IsFalse (hasErrors, compilerOutput);
		}

		[TestMethodAttribute]
		public void BoundClassDoesNotImplementOmittedDefaultInterfaceProperties ()
		{
			options.SupportDefaultInterfaceMethods = false;
			var xml = """
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Payload' static='false' visibility='public' jni-signature='Lcom/example/Payload;' />
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/example/Parent;'>
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Ljava/lang/Object;' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </interface>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Concrete' static='false' visibility='public' jni-signature='Lcom/example/Concrete;'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' jni-type='Lcom/example/Parent;' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='getValue' jni-signature='()Lcom/example/Payload;' return='com.example.Payload' jni-return='Lcom/example/Payload;' static='false' synchronized='false' synthetic='false' visibility='public' />
				    </class>
				  </package>
				</api>
				""";

			var gens = ParseApiDefinition (xml);
			GetGeneratedTypeOutput (gens.Single (g => g.Name == "IParent"));
			var payloadOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Payload"));
			builder.Clear ();
			var concreteOutput = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Concrete"));
			var concreteClass = concreteOutput.Substring (concreteOutput.IndexOf ("public partial class Concrete", StringComparison.Ordinal));

			Assert.DoesNotContain ("IParent.Value", concreteClass);
			KotlinInlineClassEndToEndTests.AssertCompiles (payloadOutput + concreteOutput + """
				delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
				""");
		}
	}
}
