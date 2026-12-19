#nullable enable

using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest
	{
		[TestMethod]
		public void JavaOptionalNullableMethods ()
		{
			static AndroidItem.AndroidJavaSource JavaSource (string path, string source) => new (path) {
				Encoding = Encoding.ASCII,
				TextContent = () => source,
				Metadata = { { "Bind", "True" } },
			};

			var reference = new XamarinAndroidBindingProject {
				ProjectName = "OptionalReference",
				// Use Kotlin's JVM method shape and metadata so the binding emits the real default overload.
				MetadataXml = """
					<metadata>
						<attr path="/api/package[@name='com.example']/class[@name='Outer']/method[@name='sizeOrNull']" name="kotlin-default-parameters">0</attr>
						<attr path="/api/package[@name='com.example']/class[@name='Outer']/method[@name='sizeOrNull']" name="kotlin-default-jni-signature">(Lcom/example/Outer;IILjava/lang/Object;)I</attr>
						<remove-node path="/api/package[@name='com.example']/class[@name='Outer']/method[@name='sizeOrNull$default']" />
					</metadata>
					""",
				OtherBuildItems = {
					JavaSource ("Outer.java", """
						package com.example;
						public class Outer {
							public int sizeOrNull(int index) { return index; }
							public static int sizeOrNull$default(Outer self, int index, int mask, Object marker) {
								return self.sizeOrNull((mask & 1) != 0 ? 42 : index);
							}
							protected static class Hidden {
								public static class Value { }
							}
							public static class Visible { }
						}
						"""),
				},
			};
			var project = new XamarinAndroidBindingProject {
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							using Com.Example;

							static class Usage
							{
								static int ReadCount (Values.Child child, int index) => child.CountOrNull (index);
								static int ReadSize (Values.Derived derived) => derived.SizeOrNull ();
								static int? ReadSize (Values.Derived derived, int start, int end) => derived.SizeOrNull (start, end);
							}
							""",
					},
				},
				OtherBuildItems = {
					JavaSource ("Values.java", """
						package com.example;
						import java.util.*;
						public final class Values {
							public interface Marker { }
							public interface IFactory {
								static OptionalInt count() { return OptionalInt.of(7); }
							}
							@Deprecated public static class OldValue { }
							public static final class FindOrNull {
								public Optional<String> find() { return Optional.of("name"); }
							}
							public static class Parent {
								public int countOrNull(int index) { return index; }
							}
							public static class Child extends Parent {
								public OptionalInt count(long index) { return OptionalInt.empty(); }
							}
							public static class Derived extends Outer {
								public OptionalInt size() { return OptionalInt.empty(); }
								public OptionalInt size(int start, int end) { return OptionalInt.empty(); }
							}
							public Optional<Marker> marker() { return Optional.empty(); }
							public Optional<Outer.Hidden.Value> hiddenValue() { return Optional.empty(); }
							public Optional<Outer.Visible> visibleValue() { return Optional.empty(); }
							public Optional<OldValue> oldValue() { return Optional.empty(); }
							public Optional<List<Secret>> secretList() { return Optional.empty(); }
							public Optional<java.io.InputStream[]> inputArray() { return Optional.empty(); }
							public Optional<List<String>[]> listArray() { return Optional.empty(); }
							public Optional<org.xmlpull.v1.XmlPullParser[]> parserArray() { return Optional.empty(); }
							public Optional<List<? super String>> lowerList() { return Optional.empty(); }
							public Optional<byte[]> bytes() { return Optional.empty(); }
							public Optional<CharSequence> text() { return Optional.empty(); }
							public Optional<java.io.InputStream> input() { return Optional.empty(); }
							public OptionalInt count(int Count) { return OptionalInt.of(Count); }
						}
						class Secret { }
						"""),
					JavaSource ("IFindOrNull.java", """
						package com.example;
						import java.util.OptionalInt;
						public interface IFindOrNull {
							static OptionalInt find() { return OptionalInt.empty(); }
						}
						"""),
				},
			};
			project.SetProperty ("WarningsAsErrors", "0618");
			project.AddReference (reference);
			var path = Path.Combine ("temp", TestName);
			using var referenceBuilder = CreateDllBuilder (Path.Combine (path, reference.ProjectName));
			using var builder = CreateDllBuilder (Path.Combine (path, project.ProjectName));
			Assert.IsTrue (referenceBuilder.Build (reference), "Reference binding should build.");
			Assert.IsTrue (builder.Build (project), "Binding build should succeed.");
			var code = File.ReadAllText (builder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Com.Example.Values.cs")));
			Assert.Contains ("global::Com.Example.Values.IMarker MarkerOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object HiddenValueOrNull ()", code);
			Assert.Contains ("global::Com.Example.Outer.Visible VisibleValueOrNull ()", code);
			Assert.Contains ("global::Com.Example.Values.OldValue InvokeOldValueOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object SecretListOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object InputArrayOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object ListArrayOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object ParserArrayOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object LowerListOrNull ()", code);
			Assert.Contains ("byte[] BytesOrNull ()", code);
			Assert.Contains ("Java.Lang.ICharSequence TextOrNull ()", code);
			Assert.Contains ("System.IO.Stream InputOrNull ()", code);
			Assert.Contains ("this.Count (p0)", code);
			Assert.Contains ("global::Com.Example.Values.Factory.Count ()", code);
			Assert.DoesNotContain ("string FindOrNull ()", code);
		}
	}
}
