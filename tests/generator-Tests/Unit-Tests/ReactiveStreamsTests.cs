#nullable enable

using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClass]
	public class ReactiveStreamsTests
	{
		[TestMethod]
		public void GeneratesPublisherWrappersThroughGenericHierarchy ()
		{
			var api = XElement.Parse ("""
				<api>
					<package name='java.lang' jni-name='java/lang'>
						<class abstract='false' deprecated='not deprecated' name='Object' visibility='public' />
						<class abstract='false' deprecated='not deprecated' name='Integer' extends='java.lang.Object' visibility='public' />
					</package>
					<package name='org.reactivestreams' jni-name='org/reactivestreams'>
						<interface abstract='true' deprecated='not deprecated' name='Publisher' visibility='public'>
							<typeParameters><typeParameter name='T' /></typeParameters>
						</interface>
						<interface abstract='true' deprecated='not deprecated' name='Subscriber' visibility='public'>
							<method abstract='true' deprecated='not deprecated' name='onSubscribe' return='void' visibility='public'>
								<parameter name='subscription' type='org.reactivestreams.Subscription' />
							</method>
							<method abstract='true' deprecated='not deprecated' name='onNext' return='void' visibility='public'>
								<parameter name='value' type='java.lang.Object' />
							</method>
							<method abstract='true' deprecated='not deprecated' name='onError' return='void' visibility='public'>
								<parameter name='error' type='java.lang.Throwable' />
							</method>
							<method abstract='true' deprecated='not deprecated' name='onComplete' return='void' visibility='public' />
						</interface>
						<interface abstract='true' deprecated='not deprecated' name='Subscription' visibility='public'>
							<method abstract='true' deprecated='not deprecated' name='request' return='void' visibility='public'>
								<parameter name='count' type='long' />
							</method>
							<method abstract='true' deprecated='not deprecated' name='cancel' return='void' visibility='public' />
						</interface>
					</package>
					<package name='example' jni-name='example'>
						<class abstract='false' deprecated='not deprecated' name='Flowable' extends='java.lang.Object' visibility='public'>
							<typeParameters><typeParameter name='K' /><typeParameter name='V' /></typeParameters>
							<implements name='org.reactivestreams.Publisher' name-generic-aware='org.reactivestreams.Publisher&lt;V&gt;' />
						</class>
						<class abstract='false' deprecated='not deprecated' name='NamedFlowable' extends='java.lang.Object' visibility='public'>
							<typeParameters><typeParameter name='Tag' /></typeParameters>
							<implements name='org.reactivestreams.Publisher' name-generic-aware='org.reactivestreams.Publisher&lt;java.lang.String&gt;' />
						</class>
						<class abstract='false' deprecated='not deprecated' name='Outer' extends='java.lang.Object' visibility='public'>
							<typeParameters><typeParameter name='T' /></typeParameters>
							<implements name='org.reactivestreams.Publisher' name-generic-aware='org.reactivestreams.Publisher&lt;T&gt;' />
						</class>
						<class abstract='false' deprecated='not deprecated' name='Outer.Inner' extends='java.lang.Object' jni-signature='Lexample/Outer$Inner;' visibility='public'>
							<implements name='org.reactivestreams.Publisher' name-generic-aware='org.reactivestreams.Publisher&lt;java.lang.String&gt;' />
						</class>
						<class abstract='false' deprecated='not deprecated' name='Names' extends='example.Flowable' extends-generic-aware='example.Flowable&lt;java.lang.Object, java.lang.String&gt;' visibility='public' />
						<class abstract='false' deprecated='not deprecated' name='Streams' extends='java.lang.Object' visibility='public' />
						<class abstract='false' deprecated='not deprecated' name='Hidden' extends='java.lang.Object' visibility='' />
						<class abstract='false' deprecated='not deprecated' name='Hidden.Item' extends='java.lang.Object' jni-signature='Lexample/Hidden$Item;' static='true' visibility='public' />
						<class abstract='false' deprecated='not deprecated' name='Streams.HiddenItem' extends='java.lang.Object' jni-signature='Lexample/Streams$HiddenItem;' static='true' visibility='' />
						<interface abstract='true' deprecated='not deprecated' name='Source' visibility='public' />
						<interface abstract='true' deprecated='not deprecated' name='HiddenPublisher' visibility=''>
							<implements name='org.reactivestreams.Publisher' name-generic-aware='org.reactivestreams.Publisher&lt;java.lang.String&gt;' />
						</interface>
						<class abstract='false' deprecated='not deprecated' name='PublicImplementation' extends='java.lang.Object' visibility='public'>
							<implements name='example.HiddenPublisher' name-generic-aware='example.HiddenPublisher' />
						</class>
						<interface abstract='true' deprecated='not deprecated' name='PublicPublisher' visibility='public'>
							<implements name='example.HiddenPublisher' name-generic-aware='example.HiddenPublisher' />
						</interface>
						<class abstract='false' deprecated='not deprecated' name='Observable' extends='java.lang.Object' visibility='public'>
							<typeParameters><typeParameter name='T' /></typeParameters>
						</class>
					</package>
					<package name='java.util.concurrent' jni-name='java/util/concurrent'>
						<class abstract='false' deprecated='not deprecated' name='Flow' extends='java.lang.Object' visibility='public' />
						<interface abstract='true' deprecated='not deprecated' name='Flow.Publisher' visibility='public'>
							<typeParameters><typeParameter name='T' /></typeParameters>
						</interface>
					</package>
				</api>
				""");
			var example = api.Elements ("package").Single (p => (string?) p.Attribute ("name") == "example");
			var klass = example.Elements ("class").Single (c => (string?) c.Attribute ("name") == "Streams");
			void Add (string name, string returns, string? metadata = null, bool nullable = false) =>
				klass.Add (new XElement ("method",
					new XAttribute ("abstract", "false"), new XAttribute ("deprecated", "not deprecated"),
					new XAttribute ("final", "true"), new XAttribute ("name", name),
					new XAttribute ("native", "false"), new XAttribute ("return", returns),
					new XAttribute ("static", "false"), new XAttribute ("synchronized", "false"), new XAttribute ("visibility", "public"),
					metadata == null ? null : new XAttribute ("kotlin-return-type-arguments", metadata),
					nullable ? new XAttribute ("kotlin-return-type-nullable", "true") : null,
					metadata == null ? null : new XAttribute ("return-not-null", "true")));
			Add ("numbers", "org.reactivestreams.Publisher<java.lang.Integer>");
			Add ("names", "example.Flowable<java.lang.Object, java.lang.String>");
			Add ("inherited", "example.Names");
			Add ("kotlin", "example.Flowable<java.lang.Object, java.lang.Integer>", "kotlin/Any?|kotlin/Int");
			Add ("kotlinFixed", "example.NamedFlowable<java.lang.Integer>", "kotlin/Int");
			Add ("nestedGenericOwner", "example.Outer<java.lang.Integer>.Inner", "kotlin/Int");
			Add ("wildcard", "org.reactivestreams.Publisher<? super java.lang.String>");
			Add ("nested", "org.reactivestreams.Publisher<example.Flowable<java.lang.Object, java.lang.String>>");
			Add ("raw", "org.reactivestreams.Publisher");
			Add ("getEvents", "org.reactivestreams.Publisher<java.lang.String>");
			Add ("clash", "org.reactivestreams.Publisher<java.lang.String>");
			Add ("clashAsAsyncEnumerable", "void");
			Add ("observable", "example.Observable<java.lang.String>");
			Add ("javaFlow", "java.util.concurrent.Flow.Publisher<java.lang.String>");
			Add ("hiddenImplementation", "example.PublicImplementation");
			Add ("hiddenInterface", "example.PublicPublisher");
			Add ("platform", "org.reactivestreams.Publisher<java.lang.Integer>", "kotlin/Int");
			Add ("nullable", "org.reactivestreams.Publisher<java.lang.Integer>", "kotlin/Int", nullable: true);
			Add ("nullableNames", "example.Names", nullable: true);
			(string Name, string Type) [] hiddenResults = [
				("PackagePrivate", "example.Hidden"),
				("NestedPackagePrivate", "example.Streams.HiddenItem"),
				("PublicInPackagePrivate", "example.Hidden.Item"),
			];
			foreach (var (name, type) in hiddenResults) {
				Add (name + "Publisher", $"org.reactivestreams.Publisher<{type}>");
				Add (name + "Future", $"java.util.concurrent.CompletableFuture<{type}>");
			}
			klass.Elements ("method").Single (m => (string?) m.Attribute ("name") == "nullableNames").SetAttributeValue ("return-not-null", "false");
			klass.Elements ("method").Single (m => (string?) m.Attribute ("name") == "platform").SetAttributeValue ("return-not-null", "false");
			var source = example.Elements ("interface").Single (i => (string?) i.Attribute ("name") == "Source");
			var sourceMethod = new XElement (klass.Elements ("method").First ());
			sourceMethod.SetAttributeValue ("abstract", "true");
			source.Add (sourceMethod);

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), useGlobal: true, addReferences: JavaFutureTests.AddFutures).Output;
			Assert.Contains ("IAsyncEnumerable<int?> NumbersAsAsyncEnumerable", output);
			Assert.Contains ("return global::__ReactiveStreams.AsAsyncEnumerable<int?> (Numbers (),", output);
			Assert.Contains ("IAsyncEnumerable<string> NamesAsAsyncEnumerable", output);
			Assert.Contains ("IAsyncEnumerable<string> InheritedAsAsyncEnumerable", output);
			Assert.Contains ("IAsyncEnumerable<int> KotlinAsAsyncEnumerable", output);
			Assert.Contains ("IAsyncEnumerable<string> KotlinFixedAsAsyncEnumerable", output);
			Assert.Contains ("IAsyncEnumerable<string> NestedGenericOwnerAsAsyncEnumerable", output);
			Assert.Contains ("IAsyncEnumerable<int> PlatformAsAsyncEnumerable", output);
			Assert.Contains ("IAsyncEnumerable<global::Java.Lang.Object> WildcardAsAsyncEnumerable", output);
			Assert.Contains ("IAsyncEnumerable<global::Java.Lang.Object> NestedAsAsyncEnumerable", output);
			Assert.Contains ("IAsyncEnumerable<global::Java.Lang.Object> RawAsAsyncEnumerable", output);
			Assert.Contains ("(Events, __value =>", output);
			Assert.Contains ("NumbersAsAsyncEnumerable (this global::Example.ISource self,", output);
			Assert.DoesNotContain ("IAsyncEnumerable<string> ClashAsAsyncEnumerable", output);
			Assert.Contains (" Observable ()", output);
			Assert.Contains (" JavaFlow ()", output);
			Assert.DoesNotContain ("ObservableAsAsyncEnumerable", output);
			Assert.DoesNotContain ("JavaFlowAsAsyncEnumerable", output);
			Assert.Contains (" HiddenImplementation ()", output);
			Assert.Contains (" HiddenInterface ()", output);
			Assert.DoesNotContain ("HiddenImplementationAsAsyncEnumerable", output);
			Assert.DoesNotContain ("HiddenInterfaceAsAsyncEnumerable", output);
			Assert.DoesNotContain ("NullableAsAsyncEnumerable", output);
			Assert.DoesNotContain ("NullableNamesAsAsyncEnumerable", output);
			foreach (var (name, _) in hiddenResults) {
				Assert.Contains ($"IAsyncEnumerable<global::Java.Lang.Object> {name}PublisherAsAsyncEnumerable", output);
				Assert.Contains ($"Task<global::Java.Lang.Object> {name}FutureAsync", output);
			}
		}
	}
}
