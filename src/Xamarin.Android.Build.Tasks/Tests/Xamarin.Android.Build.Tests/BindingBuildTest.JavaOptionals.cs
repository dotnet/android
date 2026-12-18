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
			var reference = new XamarinAndroidBindingProject {
				ProjectName = "OptionalReference",
				OtherBuildItems = {
					new AndroidItem.AndroidJavaSource ("Outer.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example;
							public class Outer {
								protected static class Hidden {
									public static class Value { }
								}
								public static class Visible { }
							}
							""",
						Metadata = { { "Bind", "True" } },
					},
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
							}
							""",
					},
				},
				OtherBuildItems = {
					new AndroidItem.AndroidJavaSource ("Values.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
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
								public Optional<String> name() { return Optional.of("name"); }
								public Optional<Values> peer() { return Optional.of(this); }
								public Optional<Marker> marker() { return Optional.empty(); }
								public Optional<Outer.Hidden.Value> hiddenValue() { return Optional.empty(); }
								public Optional<Outer.Visible> visibleValue() { return Optional.empty(); }
								public Optional<OldValue> oldValue() { return Optional.empty(); }
								public Optional<Secret[]> secrets() { return Optional.empty(); }
								public Optional<List<Secret>> secretList() { return Optional.empty(); }
								public Optional<java.io.InputStream[]> inputArray() { return Optional.empty(); }
								public Optional<List<String>[]> listArray() { return Optional.empty(); }
								public Optional<org.xmlpull.v1.XmlPullParser[]> parserArray() { return Optional.empty(); }
								public Optional<? super String> lowerBound() { return Optional.empty(); }
								public Optional<List<? super String>> lowerList() { return Optional.empty(); }
								public Optional<byte[]> bytes() { return Optional.empty(); }
								public Optional<CharSequence> text() { return Optional.empty(); }
								public Optional<java.io.InputStream> input() { return Optional.empty(); }
								public OptionalInt collision() { return OptionalInt.empty(); }
								public static final int COLLISION_OR_NULL = 1;
								public OptionalInt count() { return OptionalInt.of(42); }
								public OptionalInt count(int Count) { return OptionalInt.of(Count); }
								public OptionalLong distance() { return OptionalLong.empty(); }
								public OptionalDouble ratio() { return OptionalDouble.of(0.5); }
							}
							class Secret { }
							""",
						Metadata = { { "Bind", "True" } },
					},
					new AndroidItem.AndroidJavaSource ("IFindOrNull.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example;
							import java.util.OptionalInt;
							public interface IFindOrNull {
								static OptionalInt find() { return OptionalInt.empty(); }
							}
							""",
						Metadata = { { "Bind", "True" } },
					},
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
			Assert.Contains ("string NameOrNull ()", code);
			Assert.Contains ("global::Com.Example.Values PeerOrNull ()", code);
			Assert.Contains ("global::Com.Example.Values.IMarker MarkerOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object HiddenValueOrNull ()", code);
			Assert.Contains ("global::Com.Example.Outer.Visible VisibleValueOrNull ()", code);
			Assert.Contains ("global::Com.Example.Values.OldValue InvokeOldValueOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object SecretsOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object SecretListOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object InputArrayOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object ListArrayOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object ParserArrayOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object LowerBoundOrNull ()", code);
			Assert.Contains ("global::Java.Lang.Object LowerListOrNull ()", code);
			Assert.Contains ("byte[] BytesOrNull ()", code);
			Assert.Contains ("Java.Lang.ICharSequence TextOrNull ()", code);
			Assert.Contains ("System.IO.Stream InputOrNull ()", code);
			Assert.DoesNotContain ("CollisionOrNull ()", code);
			Assert.Contains ("int? CountOrNull ()", code);
			Assert.Contains ("long? DistanceOrNull ()", code);
			Assert.Contains ("double? RatioOrNull ()", code);
			Assert.Contains ("this.Count (p0)", code);
			Assert.Contains ("global::Com.Example.Values.Factory.Count ()", code);
			Assert.DoesNotContain ("string FindOrNull ()", code);
		}
	}
}
