#nullable enable

using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace generatortests
{
	[TestClass]
	public class KotlinChannelTests
	{
		const string Channels = """
			<package name='kotlinx.coroutines.channels' jni-name='kotlinx/coroutines/channels'>
				<interface abstract='true' deprecated='not deprecated' name='ReceiveChannel' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/channels/ReceiveChannel;'>
					<typeParameters><typeParameter name='E' /></typeParameters>
				</interface>
				<interface abstract='true' deprecated='not deprecated' name='Channel' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/channels/Channel;'>
					<typeParameters><typeParameter name='E' /></typeParameters>
					<implements name='kotlinx.coroutines.channels.ReceiveChannel' name-generic-aware='kotlinx.coroutines.channels.ReceiveChannel&lt;E&gt;' jni-type='Lkotlinx/coroutines/channels/ReceiveChannel;' />
				</interface>
				<interface abstract='true' deprecated='not deprecated' name='ChannelIterator' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/channels/ChannelIterator;' />
			</package>
			""";

		[TestMethod]
		public void GeneratesChannelWrappersFromMetadata ()
		{
			var assembly = typeof (KotlinChannelTests).Assembly;
			using var stream = assembly.GetManifestResourceStream (assembly.GetManifestResourceNames ().Single (n => n.EndsWith (".ReceiveChannels.class")));
			Assert.IsNotNull (stream);
			var klass = new ClassFile (stream);
			KotlinFixups.Fixup ([klass]);
			var classPath = new ClassPath { ApiSource = "class-parse" };
			classPath.Add (klass);
			using var xml = new StringWriter ();
			classPath.SaveXmlDescription (xml);
			var api = XDocument.Parse (xml.ToString ());
			Assert.IsNotNull (api.Root);
			api.Root.Add (XElement.Parse (Channels));
			var dependencies = XElement.Parse ($"<dependencies>{KotlinFlowTests.Dependencies}</dependencies>");
			foreach (var package in dependencies.Elements ())
				api.Root.Add (package);
			api.Root.Elements ("package").Single (p => (string?) p.Attribute ("name") == "java.lang").Add (XElement.Parse ("<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Integer' static='false' visibility='public' jni-signature='Ljava/lang/Integer;' />"));

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
			Assert.Contains ("IAsyncEnumerable<string> NamesAsAsyncEnumerable", output);
			Assert.Contains ("(Names, __value => __value?.ToString (), cancellationToken)", output);
			Assert.Contains ("IAsyncEnumerable<int> NumbersAsAsyncEnumerable", output);
			Assert.Contains ("(Numbers (), __value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value).IntValue (), cancellationToken)", output);
			Assert.Contains ("IAsyncEnumerable<global::Java.Lang.Object> GenericAsAsyncEnumerable", output);
			Assert.Contains ("IAsyncEnumerable<global::Java.Lang.Object> ProjectedAsAsyncEnumerable", output);
			Assert.DoesNotContain ("NullableAsAsyncEnumerable", output);
			Assert.Contains ("EventsAsAsyncEnumerable", output);
			Assert.DoesNotContain ("IAsyncEnumerable<int> EventsAsAsyncEnumerable", output);
		}
	}
}
