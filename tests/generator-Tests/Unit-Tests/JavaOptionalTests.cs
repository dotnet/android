#nullable enable

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClass]
	public class JavaOptionalTests
	{
		const string Dependencies = """
			<package name='java.lang'>
				<class name='Object' visibility='public' />
				<class name='String' extends='java.lang.Object' visibility='public' final='true' />
			</package>
			<package name='java.util'>
				<class name='Optional' extends='java.lang.Object' visibility='public' final='true' />
				<class name='OptionalInt' extends='java.lang.Object' visibility='public' final='true' />
				<class name='OptionalLong' extends='java.lang.Object' visibility='public' final='true' />
				<class name='OptionalDouble' extends='java.lang.Object' visibility='public' final='true' />
			</package>
			""";

		[TestMethod]
		public void GeneratesNullableOptionalMethods ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Values' extends='java.lang.Object' visibility='public' final='true'>
						<method name='name' return='java.util.Optional&lt;java.lang.String&gt;' visibility='public' static='false' final='true'>
							<parameter name='__optional' type='int' />
						</method>
						<method name='raw' return='java.util.Optional' visibility='public' static='true' final='true' />
						<method name='count' return='java.util.OptionalInt' visibility='public' static='false' final='true' />
						<method name='count' return='java.util.OptionalInt' visibility='public' static='false' final='true'>
							<parameter name='Count' type='int' />
						</method>
						<method name='distance' return='java.util.OptionalLong' visibility='public' static='false' final='true' />
						<method name='ratio' return='java.util.OptionalDouble' visibility='public' static='false' final='true' api-since='35' />
						<method name='getProperty' return='java.util.OptionalInt' visibility='public' static='false' final='true' />
						<method name='conflict' return='java.util.OptionalInt' visibility='public' static='false' final='true' />
						<method name='conflictOrNull' return='int' visibility='public' static='false' final='true' />
						<method name='field' return='java.util.OptionalInt' visibility='public' static='false' final='true' />
						<field name='field_or_null' type='int' visibility='public' static='true' final='true' />
						<method name='marker' return='java.util.Optional&lt;example.Marker&gt;' visibility='public' static='false' final='true' />
						<method name='markers' return='java.util.Optional&lt;example.Marker[]&gt;' visibility='public' static='false' final='true' />
						<method name='secrets' return='java.util.Optional&lt;example.Secret[]&gt;' visibility='public' static='false' final='true' />
						<method name='generic' return='java.util.Optional&lt;T&gt;' visibility='public' static='false' final='true'>
							<typeParameters><typeParameter name='T' /></typeParameters>
						</method>
						<method name='wildcard' return='java.util.Optional&lt;?&gt;' visibility='public' static='false' final='true'>
							<typeParameters><typeParameter name='T' /></typeParameters>
						</method>
						<method name='lowerBound' return='java.util.Optional&lt;? super java.lang.String&gt;' visibility='public' static='false' final='true' />
						<method name='upperBound' return='java.util.Optional&lt;? extends java.lang.String&gt;' visibility='public' static='false' final='true' />
						<method name='lowerList' return='java.util.Optional&lt;java.util.List&lt;? super java.lang.String&gt;&gt;' visibility='public' static='false' final='true' />
						<method name='bytes' return='java.util.Optional&lt;byte[]&gt;' visibility='public' static='false' final='true' />
						<method name='text' return='java.util.Optional&lt;java.lang.CharSequence&gt;' visibility='public' static='false' final='true' />
						<method name='input' return='java.util.Optional&lt;java.io.InputStream&gt;' visibility='public' static='false' final='true' />
						<method name='inputs' return='java.util.Optional&lt;java.util.List&lt;java.io.InputStream&gt;&gt;' visibility='public' static='false' final='true' />
						<method name='parsers' return='java.util.Optional&lt;java.util.Map&lt;java.lang.String, java.util.List&lt;org.xmlpull.v1.XmlPullParser&gt;&gt;&gt;' visibility='public' static='false' final='true' />
						<method name='names' return='java.util.Optional&lt;java.util.List&lt;java.lang.String&gt;&gt;' visibility='public' static='false' final='true' />
					</class>
					<interface name='Marker' visibility='public' />
					<class name='Secret' extends='java.lang.Object' visibility='internal' />
					<interface name='Source' visibility='public' kotlin-opt-in='PreviewFeature'>
						<method name='find' return='java.util.Optional&lt;java.lang.String&gt;' visibility='public' abstract='true' />
						<method name='preview' return='java.util.Optional&lt;java.lang.String&gt;' visibility='public' abstract='true' />
					</interface>
				</package></api>
				""", nullableReferenceTypes: true).Output;

			Assert.Contains ("public string? NameOrNull (int __optional)", output);
			Assert.Contains ("var ___optional = this.Name (__optional);", output);
			Assert.Contains ("JNIEnv.GetString (__value.Handle, JniHandleOwnership.DoNotTransfer)", output);
			Assert.Contains ("JniObjectReference.Dispose (ref __value);", output);
			Assert.Contains ("public static Java.Lang.Object? RawOrNull ()", output);
			Assert.Contains ("public int? CountOrNull ()", output);
			Assert.Contains ("return __optional.AsInt;", output);
			Assert.Contains ("var __optional = this.Count (Count);", output);
			Assert.Contains ("public long? DistanceOrNull ()", output);
			Assert.Contains ("public double? RatioOrNull ()", output);
			Assert.Contains ("public static string? FindOrNull (this Example.ISource self)", output);
			Assert.Contains ("SupportedOSPlatformAttribute (\"android35.0\")", output);
			Assert.DoesNotContain ("PropertyOrNull", output);
			Assert.DoesNotContain ("int? ConflictOrNull", output);
			Assert.DoesNotContain ("FieldOrNull ()", output);
			Assert.Contains ("Example.IMarker? MarkerOrNull ()", output);
			Assert.Contains ("Java.Lang.Object? MarkersOrNull ()", output);
			Assert.Contains ("Java.Lang.Object? SecretsOrNull ()", output);
			Assert.Contains ("Java.Lang.Object? GenericOrNull ()", output);
			Assert.Contains ("Java.Lang.Object? WildcardOrNull ()", output);
			Assert.Contains ("Java.Lang.Object? LowerBoundOrNull ()", output);
			Assert.Contains ("string? UpperBoundOrNull ()", output);
			Assert.Contains ("Java.Lang.Object? LowerListOrNull ()", output);
			Assert.Contains ("byte[]? BytesOrNull ()", output);
			Assert.Contains ("Java.Lang.ICharSequence? TextOrNull ()", output);
			Assert.Contains ("System.IO.Stream? InputOrNull ()", output);
			Assert.Contains ("Java.Lang.Object? InputsOrNull ()", output);
			Assert.Contains ("Java.Lang.Object? ParsersOrNull ()", output);
			Assert.Contains ("System.Collections.Generic.IList<string>? NamesOrNull ()", output);
			var experimentalMarker = "Experimental (\"PreviewFeature\")";
			var firstExperimentalMarker = output.IndexOf (experimentalMarker, System.StringComparison.Ordinal);
			Assert.IsTrue (firstExperimentalMarker >= 0);
			Assert.IsTrue (output.IndexOf (experimentalMarker, firstExperimentalMarker + experimentalMarker.Length, System.StringComparison.Ordinal) >= 0);
		}

		[TestMethod]
		public void RenamesParametersThatShadowMarshalingTypes ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Values' extends='java.lang.Object' visibility='public'>
						<method name='name' return='java.util.Optional&lt;java.lang.String&gt;' visibility='public' static='true'>
							<parameter name='JNIEnv' type='int' />
						</method>
						<method name='bytes' return='java.util.Optional&lt;byte[]&gt;' visibility='public' static='true'>
							<parameter name='JNIEnv' type='int' />
						</method>
					</class>
				</package></api>
				""").Output;

			Assert.Contains ("string NameOrNull (int _JNIEnv)", output);
			Assert.Contains ("Values.Name (_JNIEnv)", output);
			Assert.Contains ("JNIEnv.GetString (__value.Handle, JniHandleOwnership.DoNotTransfer)", output);
			Assert.Contains ("byte[] BytesOrNull (int _JNIEnv)", output);
			Assert.Contains ("Values.Bytes (_JNIEnv)", output);
			Assert.Contains ("JNIEnv.GetArray (__value.Handle, JniHandleOwnership.DoNotTransfer", output);
		}

		[TestMethod]
		public void SkipsMethodsOfOptionalTypes ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ("""
				<api>
				<package name='java.lang'>
					<class name='Object' visibility='public' />
				</package>
				<package name='java.util'>
					<class name='Optional' extends='java.lang.Object' visibility='public' final='true' />
					<class name='OptionalLong' extends='java.lang.Object' visibility='public' final='true'>
						<method name='of' return='java.util.OptionalLong' visibility='public' static='true'>
							<parameter name='value' type='long' />
						</method>
					</class>
					<class name='ServiceLoader' extends='java.lang.Object' visibility='public' final='true'>
						<method name='findFirst' return='java.util.Optional' visibility='public' />
					</class>
				</package></api>
				""").Output;

			Assert.DoesNotContain ("OfOrNull", output);
			Assert.Contains ("Java.Lang.Object FindFirstOrNull ()", output);
		}

		[TestMethod]
		public void SkipsNamesOfInheritedInterfaceFields ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<interface name='Parent' visibility='public'>
						<field name='COUNT_OR_NULL' type='int' value='1' visibility='public' static='true' final='true' />
					</interface>
					<interface name='Child' visibility='public'>
						<implements name='example.Parent' name-generic-aware='example.Parent' />
						<method name='count' return='java.util.OptionalInt' visibility='public' static='true' />
					</interface>
				</package></api>
				""").Output;

			Assert.DoesNotContain ("CountOrNull ()", output);
		}

		[TestMethod]
		public void DoesNotHideInheritedMembers ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Parent' extends='java.lang.Object' visibility='public'>
						<method name='countOrNull' return='int' visibility='public'>
							<parameter name='index' type='int' />
						</method>
						<method name='findOrNull' return='int' visibility='public'>
							<parameter name='indices' type='int...' />
						</method>
					</class>
					<class name='Child' extends='example.Parent' visibility='public'>
						<method name='count' return='java.util.OptionalInt' visibility='public' />
						<method name='count' return='java.util.OptionalInt' visibility='public'>
							<parameter name='index' type='long' />
						</method>
						<method name='count' return='java.util.OptionalInt' visibility='public'>
							<parameter name='index' type='int' />
						</method>
						<method name='find' return='java.util.OptionalInt' visibility='public' />
					</class>
				</package></api>
				""").Output;

			Assert.DoesNotContain ("int? CountOrNull (long index)", output);
			Assert.DoesNotContain ("int? CountOrNull (int index)", output);
			Assert.DoesNotContain ("int? FindOrNull ()", output);
			Assert.Contains ("int? CountOrNull ()", output);
		}

		[TestMethod]
		public void DoesNotHideInheritedKotlinDefaultOverloads ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Parent' extends='java.lang.Object' visibility='public'>
						<method name='countOrNull' return='int' visibility='public' kotlin-default-parameters='0'
								kotlin-default-jni-signature='(Lexample/Parent;IILjava/lang/Object;)I'>
							<parameter name='index' type='int' />
						</method>
					</class>
					<class name='Child' extends='example.Parent' visibility='public'>
						<method name='count' return='java.util.OptionalInt' visibility='public' />
						<method name='count' return='java.util.OptionalInt' visibility='public'>
							<parameter name='start' type='int' />
							<parameter name='end' type='int' />
						</method>
					</class>
				</package></api>
				""").Output;

			Assert.Contains ("int CountOrNull ()", output);
			Assert.DoesNotContain ("int? CountOrNull ()", output);
			Assert.Contains ("int? CountOrNull (int start, int end)", output);
		}

		[TestMethod]
		[DataRow ("<class name='ISourceExtensions' extends='java.lang.Object' visibility='public' />", "partial class ISourceExtensions")]
		[DataRow ("<interface name='IISourceExtensions' visibility='public'><method name='create' return='int' visibility='public' static='true' /></interface>", "abstract class ISourceExtensions")]
		public void DoesNotEmitExtensionContainerOverExistingType (string otherType, string declaration)
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<interface name='Source' visibility='public'>
						<method name='find' return='java.util.OptionalInt' visibility='public' abstract='true' />
					</interface>
					{otherType}
				</package></api>
				""").Output;

			Assert.Contains (declaration + " : Java.Lang.Object", output);
			Assert.DoesNotContain ("static partial class ISourceExtensions", output);
		}

		[TestMethod]
		public void DoesNotEmitOptionalExtensionOverKotlinExtensionFacade ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Outer' extends='java.lang.Object' visibility='public' />
					<interface name='Outer.SourceKt' visibility='public' static='true'>
						<method name='find' return='java.util.OptionalInt' visibility='public' abstract='true' />
					</interface>
					<class name='OuterISourceKt' extends='java.lang.Object' visibility='public'>
						<method name='findOrNull' return='int' visibility='public' static='true' kotlin-extension='true'>
							<parameter name='receiver' type='example.Outer.SourceKt' />
						</method>
					</class>
				</package></api>
				""").Output;

			Assert.Contains ("static int FindOrNull (this Example.Outer.ISourceKt receiver)", output);
			Assert.DoesNotContain ("int? FindOrNull (this Example.Outer.ISourceKt self)", output);
		}

		[TestMethod]
		public void RestrictedExtensionsHaveOneObsoleteAttribute ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<interface name='Source' visibility='public' annotated-visibility='LIBRARY'>
						<method name='find' return='java.util.OptionalInt' visibility='public' abstract='true' annotated-visibility='LIBRARY_GROUP' />
						<method name='tryFind' return='java.util.OptionalInt' visibility='public' abstract='true' />
					</interface>
				</package></api>
				""", addReferences: options => options.UseRestrictToAttributes = true).Output;

			var start = output.IndexOf ("static partial class ISourceExtensions", System.StringComparison.Ordinal);
			var end = output.IndexOf ("\n}", start, System.StringComparison.Ordinal);
			var extensions = output [start..end];
			Assert.Contains ("int? FindOrNull (this Example.ISource self)", extensions);
			Assert.Contains ("int? TryFindOrNull (this Example.ISource self)", extensions);
			Assert.HasCount (3, extensions.Split ("DiagnosticId = \"XAOBS001\""));
		}

		[TestMethod]
		public void SkipsNamesOfGeneratedEvents ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Values' extends='java.lang.Object' visibility='public'>
						<method name='count' return='java.util.OptionalInt' visibility='public' />
						<method name='setOnCountOrNullListener' return='void' visibility='public'>
							<parameter name='listener' type='example.OnCountOrNullListener' />
						</method>
					</class>
					<interface name='OnCountOrNullListener' visibility='public'>
						<method name='onChanged' return='void' visibility='public' eventName='Changed' />
					</interface>
				</package></api>
				""").Output;

			Assert.DoesNotContain ("CountOrNull ()", output);
			Assert.Contains ("EventHandler CountOrNull", output);
		}

		[TestMethod]
		public void SkipsNamesOfGeneratedDelegateProperties ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Values' extends='java.lang.Object' visibility='public'>
						<method name='count' return='java.util.OptionalInt' visibility='public' />
						<method name='setOnCountOrNullListener' return='void' visibility='public'>
							<parameter name='listener' type='example.OnCountOrNullListener' />
						</method>
					</class>
					<interface name='OnCountOrNullListener' visibility='public'>
						<method name='onChanged' return='int' visibility='public' eventName='Changed' />
					</interface>
				</package></api>
				""").Output;

			Assert.DoesNotContain ("CountOrNull ()", output);
			Assert.Contains (" CountOrNull {", output);
		}

		[TestMethod]
		public void SkipsNamesOfNestedInterfaceCompanions ()
		{
			var generated = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Values' extends='java.lang.Object' visibility='public'>
						<method name='find' return='java.util.OptionalInt' visibility='public' />
					</class>
					<interface name='Values.FindOrNull' visibility='public' static='true'>
						<method name='create' return='example.Values.FindOrNull' visibility='public' static='true' />
					</interface>
				</package></api>
				""");
			var output = generated.Output;

			Assert.DoesNotContain ("public int? FindOrNull ()", output);
			Assert.Contains ("public abstract class FindOrNull", output);
		}

		[TestMethod]
		public void SkipsNamesOfSynthesizedAbstractInterfaceMethods ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<interface name='Values' visibility='public'>
						<method name='count' return='java.util.OptionalInt' visibility='public' abstract='true' />
						<method name='countOrNull' return='int' visibility='public' abstract='true' />
						<method name='distance' return='java.util.OptionalLong' visibility='public' abstract='true' />
						<method name='getDistanceOrNull' return='int' visibility='public' abstract='true' />
					</interface>
					<class name='AbstractValues' extends='java.lang.Object' visibility='public' abstract='true'>
						<implements name='example.Values' name-generic-aware='example.Values' />
					</class>
				</package></api>
				""").Output;

			Assert.DoesNotContain ("public abstract int? CountOrNull ()", output);
			Assert.Contains ("public abstract int CountOrNull ()", output);
			Assert.DoesNotContain ("public abstract long? DistanceOrNull ()", output);
			Assert.Contains ("public abstract int DistanceOrNull {", output);
		}

		[TestMethod]
		public void SkipsNamesOfKotlinCompanionMethods ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Values' extends='java.lang.Object' visibility='public'>
						<field name='Companion' type='example.Values.Companion' visibility='public' static='true' final='true' />
						<method name='count' return='java.util.OptionalInt' visibility='public' />
					</class>
					<class name='Values.Companion' extends='java.lang.Object' visibility='public' kotlin-companion='true'>
						<method name='countOrNull' return='int' visibility='public' />
					</class>
				</package></api>
				""").Output;

			Assert.DoesNotContain ("public int? CountOrNull ()", output);
			Assert.Contains ("public static int CountOrNull ()", output);
		}

		[TestMethod]
		public void SkipsNamesOfKotlinCompanionProperties ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Values' extends='java.lang.Object' visibility='public'>
						<field name='Companion' type='example.Values.Companion' visibility='public' static='true' final='true' />
						<method name='count' return='java.util.OptionalInt' visibility='public' />
					</class>
					<class name='Values.Companion' extends='java.lang.Object' visibility='public' kotlin-companion='true'>
						<method name='getCountOrNull' return='int' visibility='public' />
					</class>
				</package></api>
				""").Output;

			Assert.DoesNotContain ("public int? CountOrNull ()", output);
			Assert.Contains ("public static int CountOrNull {", output);
		}

		[TestMethod]
		public void SkipsNamesOfListenerImplementorProperties ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Values' extends='java.lang.Object' visibility='public'>
						<method name='implCount' return='java.util.OptionalInt' visibility='public' />
						<method name='setOnCountOrNullListener' return='void' visibility='public'>
							<parameter name='listener' type='example.OnCountOrNullListener' />
						</method>
					</class>
					<interface name='OnCountOrNullListener' visibility='public'>
						<method name='onChanged' return='int' visibility='public' eventName='Changed' />
					</interface>
				</package></api>
				""").Output;

			Assert.DoesNotContain ("public int? ImplCountOrNull ()", output);
			Assert.Contains (" ImplCountOrNull {", output);
		}

		[TestMethod]
		public void DoesNotExposeInaccessibleTypes ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"""
				<api>{Dependencies}
				<package name='example'>
					<class name='Outer' extends='java.lang.Object' visibility='public'>
						<method name='value' return='java.util.Optional&lt;example.Outer.Hidden.Value&gt;' visibility='public' />
						<method name='marker' return='java.util.Optional&lt;example.Outer.Hidden.Marker&gt;' visibility='public' />
					</class>
					<class name='Outer.Hidden' extends='java.lang.Object' visibility='protected' static='true' />
					<class name='Outer.Hidden.Value' extends='java.lang.Object' visibility='public' static='true' />
					<interface name='Outer.Hidden.Marker' visibility='public' />
					<interface name='Source' visibility='internal'>
						<method name='find' return='java.util.OptionalInt' visibility='public' abstract='true' />
					</interface>
				</package></api>
				""", nullableReferenceTypes: true).Output;

			Assert.Contains ("Java.Util.OptionalInt? Find ()", output);
			Assert.DoesNotContain ("FindOrNull", output);
			Assert.Contains ("Java.Lang.Object? ValueOrNull ()", output);
			Assert.Contains ("Java.Lang.Object? MarkerOrNull ()", output);
		}
	}
}
