using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class KotlinSuspendTests : ClassFileFixture
	{
		[TestMethod]
		public void Fixup_SetsKotlinSuspendReturnType ()
		{
			var klass = LoadClassFile ("SuspendFunctions.class");
			KotlinFixups.Fixup (new List<ClassFile> { klass });

			string GetReturnType (string name) => klass.Methods.Single (m => m.Name == name).KotlinSuspendReturnType;

			Assert.AreEqual ("kotlin/Int", GetReturnType ("getInt"));
			Assert.AreEqual ("kotlin/String?", GetReturnType ("getNullableString"));
			Assert.AreEqual ("kotlin/Unit", GetReturnType ("doWork"));
			Assert.AreEqual ("kotlin/Any?", GetReturnType ("echo"));
			Assert.IsNull (GetReturnType ("notSuspend"));
		}
	}
}
