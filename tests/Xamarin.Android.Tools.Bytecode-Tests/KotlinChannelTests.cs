#nullable enable

using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class KotlinChannelTests : ClassFileFixture
	{
		[TestMethod]
		public void ChannelElementTypes ()
		{
			var klass = LoadClassFile ("ReceiveChannels.class");
			KotlinFixups.Fixup (new List<ClassFile> { klass });

			string? Element (string name) => klass.Methods.Single (m => m.Name == name).KotlinChannelElementType;

			Assert.AreEqual ("kotlin/String?", Element ("getNames"));
			Assert.AreEqual ("kotlin/Int", Element ("numbers"));
			Assert.IsNull (Element ("nullable"));
			Assert.AreEqual ("kotlin/Any?", Element ("generic"));
			Assert.AreEqual ("kotlin/Any?", Element ("projected"));
			Assert.AreEqual ("kotlin/Int", klass.Methods.Single (m => m.Name == "numbers").KotlinReturnTypeArguments);
			Assert.AreEqual ("kotlin/String?", klass.Methods.Single (m => m.Name == "getNames").KotlinReturnTypeArguments);
		}
	}
}
