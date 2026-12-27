#nullable enable

using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	// Java declarations that use an androidx `@RequiresOptIn` marker, see java/com/xamarin/optin/.
	[TestClass]
	public class JavaOptInTests : ClassFileFixture
	{
		[TestMethod]
		public void JavaOptIn ()
		{
			var classPath = new ClassPath ();
			foreach (var resource in new [] { "ExperimentalJavaApi.class", "JavaOptIn.class", "JavaOptIn$ExperimentalNested.class", "PackageOptIn.class", "optin-package-info.class" })
				classPath.Add (LoadClassFile (resource));
			var api = classPath.ToXElement ();

			XElement Type (string name) => api.Descendants ().Single (e => (e.Name == "class" || e.Name == "interface") && (string?) e.Attribute ("name") == name);
			XElement Member (string element, string name, string jniSignature) => Type ("JavaOptIn").Elements (element)
				.Single (e => (string?) e.Attribute ("name") == name && (string?) e.Attribute ("jni-signature") == jniSignature);
			string? OptIn (XElement e) => (string?) e.Attribute ("kotlin-opt-in");

			const string Marker = "com.xamarin.optin.ExperimentalJavaApi";
			Assert.AreEqual (Marker, OptIn (Member ("method", "experimentalMethod", "()I")));
			Assert.AreEqual (Marker, OptIn (Member ("constructor", "JavaOptIn", "(I)V")));
			Assert.AreEqual (Marker, OptIn (Member ("field", "EXPERIMENTAL_CONSTANT", "I")));
			Assert.AreEqual (Marker, OptIn (Member ("field", "experimentalField", "Ljava/lang/String;")));
			Assert.AreEqual (Marker, OptIn (Type ("JavaOptIn.ExperimentalNested")));
			Assert.AreEqual (Marker, OptIn (Type ("PackageOptIn")));

			// androidx `@RequiresOptIn` has no message.
			Assert.IsNull (Member ("method", "experimentalMethod", "()I").Attribute ("kotlin-opt-in-message"));

			Assert.IsNull (OptIn (Type ("JavaOptIn")));
			Assert.IsNull (OptIn (Member ("method", "stableMethod", "()I")));
			Assert.IsNull (OptIn (Member ("constructor", "JavaOptIn", "()V")));
		}
	}
}
