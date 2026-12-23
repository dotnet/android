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

		[TestMethod]
		public void GeneratesExtensionProperties ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"ExtensionPropertiesKt.class", "PropertyTarget.class", "PropertyShape.class", "MyColor.class",
				"MemberLength.class", "MemberLength$Companion.class", "MemberCalculator.class"));
			api.Descendants ("method")
				.Single (m => (string) m.Attribute ("name") == "getNullableEmpty")
				.SetAttributeValue ("propertyName", "NullableEmpty");
			const string Owner = "Xat.Bytecode.Tests.ExtensionPropertiesKt";
			const string Target = "Xat.Bytecode.Tests.PropertyTarget";

			// C# 13 and earlier have no extension properties, so only the accessor methods exist.
			var methodsOnly = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), nullableReferenceTypes: true).Output;
			Assert.Contains ($"public static string GetLabel (this {Target} obj)", methodsOnly);
			Assert.DoesNotContain ("extension (", methodsOnly);

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), nullableReferenceTypes: true, extensionMembers: true).Output;
			// The property replaces the `GetLabel ()` and `SetLabel ()` extension methods.
			Assert.DoesNotContain ("GetLabel (this", output);
			Assert.DoesNotContain ("SetLabel (this", output);
			Assert.Contains ($"extension ({Target} obj) {{", output);
			Assert.Contains ("public string Label {", output);
			Assert.Contains ($"get {{ return {Owner}.GetLabel (obj!); }}", output);
			Assert.Contains ($"set {{ {Owner}.SetLabel (obj!, value!); }}", output);
			Assert.Contains ("public bool IsEnabled {", output);
			Assert.Contains ($"extension ({Target}? obj) {{", output);
			Assert.Contains ("extension (Xat.Bytecode.Tests.IPropertyShape obj) {", output);
			Assert.Contains ("extension (Xat.Bytecode.Tests.MyColor obj) {", output);
			Assert.Contains ("extension (uint obj) {", output);
			Assert.Contains ("public bool Empty {", output);
			Assert.Contains ("public bool NullableEmpty {", output);
			Assert.DoesNotContain ("set {", GetProperty (output, "NullableEmpty"));
			Assert.Contains ($"SetEmpty (obj!, value);", GetProperty (output, "Empty"));

			var missingPropertyIdApi = XDocument.Parse (api.ToString ());
			missingPropertyIdApi.Descendants ("method").Single (m => (string) m.Attribute ("name") == "getNullableEmpty")
				.SetAttributeValue ("kotlin-extension-property-id", null);
			var missingPropertyIdOutput = KotlinInlineClassEndToEndTests.GenerateCSharp (
				missingPropertyIdApi.ToString (), nullableReferenceTypes: true, extensionMembers: true).Output;
			Assert.DoesNotContain ("set {", GetProperty (missingPropertyIdOutput, "NullableEmpty"));

			// Projected CLR members hide extension properties, so keep the accessors as extension methods.
			Assert.DoesNotContain ("public int Length {", output);
			Assert.DoesNotContain ("public int Count {", output);
			Assert.DoesNotContain ("public bool HasValue {", output);
			Assert.DoesNotContain ("public int TextFormatted {", GetTypeBody (output, "PropertyTarget"));
			Assert.Contains ("public static int GetLength (this string? obj)", output);
			Assert.Contains ("public static int GetLength (this string[] obj)", output);
			Assert.Contains ("public static int GetCount (this System.Collections.Generic.IList<string> obj)", output);
			Assert.Contains ("public static long GetLength (this System.IO.Stream obj)", output);
			Assert.Contains ("public static bool GetHasValue (this Xat.Bytecode.Tests.MyColor? obj)", output);
			Assert.Contains ($"public static int GetTextFormatted (this {Target} obj)", output);
			Assert.Contains ($"public static string GetHandle (this {Target} obj)", output);
			Assert.Contains ("public static string GetHandle (this Java.Lang.ICharSequence obj)", output);
			Assert.DoesNotContain ("public string Handle {", output);
			Assert.Contains ("public static string GetGetType (this Xat.Bytecode.Tests.MyColor obj)", output);
			Assert.Contains ("public static int GetRounded (this Xat.Bytecode.Tests.MemberLength obj)", output);
			Assert.Contains ("public static string GetToString (this int obj)", output);
			Assert.Contains ("public static bool GetEmpty (this string obj)", output);

			// The `Count ()` extension method and the `Shadowed` member keep their names; a generic receiver keeps only the methods.
			Assert.DoesNotContain ($"get {{ return {Owner}.GetCount", output);
			Assert.DoesNotContain ($"get {{ return {Owner}.GetShadowed", output);
			Assert.DoesNotContain ("Second {", output);
			// `PropertyTarget.empty` and `PropertyTarget?.empty` have the same CLR receiver; CS9326 forbids `PropertyTarget`.
			Assert.DoesNotContain ("public int PropertyTarget {", output);
			// `private set` gives a read-only property.
			Assert.DoesNotContain (".SetTitle (obj", output);
			// Only the deprecated setter is obsolete.
			Assert.Contains ("[global::System.Obsolete (@\"Use label\", error: true)]\n\t\t\tset {", output.Replace ("\r\n", "\n"));

			KotlinInlineClassEndToEndTests.AssertCompiles ("delegate int _JniMarshal_PPD_I (IntPtr env, IntPtr obj, double value);\n" + output + """
				public class ExtensionPropertyCalls {
					public string Read (PropertyTarget target, PropertyTarget? maybe, IPropertyShape shape, MyColor color, uint number) =>
						$"{target.Label}{target.Size}{target.IsEnabled}{target.Title}{maybe.NameOrEmpty}{shape.Area}{color.Brightness}{number.UnsignedText}{target.IsReady}{shape.IsReady}";
					public void Write (PropertyTarget target, uint number)
					{
						target.Label = "label";
						target.IsEnabled = false;
						number.UnsignedText = "text";
						ExtensionPropertiesKt.SetLabel (target, ExtensionPropertiesKt.GetLabel (target));
						target.GetCount ();
					}
				}

				public class ProjectedMemberExtensionCalls {
					public int ReadStringLength (string? value) => value?.Length ?? 0;
					public int ReadArrayLength (string[] value) => value.Length;
					public int ReadListCount (System.Collections.Generic.IList<string> value) => value.Count;
					public long ReadStreamLength (System.IO.Stream value) => value.Length;
					public bool ReadNullableValueClassHasValue (MyColor? value) => value.HasValue;
					public Java.Lang.ICharSequence ReadFormattedText (PropertyTarget value) => value.TextFormatted;
					public int ReadStringLengthExtension (string? value) => value.GetLength ();
					public int ReadArrayLengthExtension (string[] value) => value.GetLength ();
					public int ReadListCountExtension (System.Collections.Generic.IList<string> value) => value.GetCount ();
					public long ReadStreamLengthExtension (System.IO.Stream value) => value.GetLength ();
					public bool ReadNullableValueClassExtension (MyColor? value) => value.GetHasValue ();
					public int ReadFormattedTextExtension (PropertyTarget value) => value.GetTextFormatted ();
					public string ReadInheritedHandleExtension (PropertyTarget value) => value.GetHandle ();
					public string ReadInheritedInterfaceHandleExtension (IPropertyShape value) => value.GetHandle ();
					public string ReadInheritedCharSequenceHandleExtension (Java.Lang.ICharSequence value) => value.GetHandle ();
					public string ReadInheritedObjectMemberExtension (MyColor value) => value.GetGetType ();
					public int ReadRoundedExtension (MemberLength value) => value.GetRounded ();
					public string ReadIntExtension (int value) => value.GetToString ();
					public bool ReadStringExtension (string value) => value.GetEmpty ();
				}
				""", "Xat.Bytecode.Tests");
		}

		[TestMethod]
		public void KeepsExtensionMethodWhenReceiverHasSynthesizedSuspendWrapper ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"ExtensionPropertiesKt.class", "PropertyTarget.class", "PropertyShape.class", "MyColor.class", "SuspendFunctions.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinSuspendTests.KotlinStdLib + "</x>").Elements ());
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), extensionMembers: true).Output;

			Assert.Contains ("public static int GetGetIntAsync (this Xat.Bytecode.Tests.SuspendFunctions obj)", output);
			Assert.DoesNotContain ("public int GetIntAsync {", output);
		}

		[TestMethod]
		public void KeepsExtensionMethodWhenReceiverHasSynthesizedListenerEvent ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"ExtensionPropertiesKt.class", "PropertyTarget.class", "PropertyShape.class", "MyColor.class"));
			var facade = api.Descendants ("class").Single (c => (string) c.Attribute ("name") == "ExtensionPropertiesKt");
			var extension = new XElement (facade.Elements ("method").Single (m => (string) m.Attribute ("name") == "getLabel"));
			extension.SetAttributeValue ("name", "getClick");
			extension.SetAttributeValue ("return", "boolean");
			extension.SetAttributeValue ("kotlin-extension-receiver-type", "android.view.View");
			extension.SetAttributeValue ("kotlin-extension-property", "click");
			extension.SetAttributeValue ("kotlin-extension-property-id", "click");
			extension.Elements ("parameter").Single ().SetAttributeValue ("type", "android.view.View");
			facade.Add (extension);

			api.Root.Add (XElement.Parse ("""
				<package name="android.view" managedName="Android.Views">
				  <class abstract="false" deprecated="not deprecated" extends="java.lang.Object" extends-generic-aware="java.lang.Object" final="false" name="View" static="false" visibility="public">
				    <method abstract="false" deprecated="not deprecated" final="false" name="setOnClickListener" native="false" return="void" static="false" synchronized="false" visibility="public">
				      <parameter name="listener" type="android.view.View.OnClickListener" />
				    </method>
				  </class>
				  <interface abstract="true" deprecated="not deprecated" final="false" name="View.OnClickListener" static="true" visibility="public">
				    <method abstract="true" deprecated="not deprecated" final="false" name="onClick" native="false" return="void" static="false" synchronized="false" visibility="public">
				      <parameter name="view" type="android.view.View" sender="true" />
				    </method>
				  </interface>
				</package>
				"""));

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), extensionMembers: true).Output;

			Assert.Contains (" Click {", GetTypeBody (output, "View"));
			Assert.Contains ("public static bool GetClick (this Android.Views.View obj)", output);
			Assert.DoesNotContain ("public bool Click {", output);
		}

		static string GetProperty (string output, string name)
		{
			var start = output.IndexOf ($"public bool {name} {{", System.StringComparison.Ordinal);
			Assert.IsGreaterThanOrEqualTo (0, start);
			var end = output.IndexOf ("\n\t\t}", start, System.StringComparison.Ordinal);
			Assert.IsGreaterThanOrEqualTo (0, end);
			return output.Substring (start, end - start);
		}

		static string GetTypeBody (string output, string name)
		{
			var start = output.IndexOf ($"class {name}", System.StringComparison.Ordinal);
			Assert.IsGreaterThanOrEqualTo (0, start);
			var end = output.IndexOf ("\n}", start, System.StringComparison.Ordinal);
			Assert.IsGreaterThanOrEqualTo (0, end);
			return output.Substring (start, end - start);
		}

		[TestMethod]
		public void SkipsGenericReceiverExtensionProperties ()
		{
			var api = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("GenericExtensionPropertiesKt.class", "GenericBox.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api, extensionMembers: true).Output;

			Assert.DoesNotContain ("extension (Xat.Bytecode.Tests.GenericBox obj)", output);
			Assert.DoesNotContain ("extension (Xat.Bytecode.Tests.GenericBox[] obj)", output);
			Assert.Contains ("public static string GetLabel (this Xat.Bytecode.Tests.GenericBox obj)", output);
			Assert.Contains ("public static int GetLabelsCount (this Xat.Bytecode.Tests.GenericBox[] obj)", output);
			KotlinInlineClassEndToEndTests.AssertCompiles (output, "Xat.Bytecode.Tests");
		}

		static string BuildApiXml () =>
			KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("ExtensionsKt.class", "ExtensionTarget.class", "ExtensionsKtExtensions.class", "MyColor.class");
	}
}
