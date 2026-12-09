using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class KotlinFunctionTypeTests : ClassFileFixture
	{
		[TestMethod]
		public void Fixup_SetsKotlinFunctionType ()
		{
			var klass = LoadClassFile ("FunctionTypes.class");
			KotlinFixups.Fixup (new List<ClassFile> { klass });

			string GetFunctionType (string name) => klass.Methods.Single (m => m.Name == name).GetParameters ().Last (p => p.Type.BinaryName.StartsWith ("Lkotlin/jvm/functions/")).KotlinFunctionType;

			Assert.AreEqual ("() -> kotlin/Unit", GetFunctionType ("run"));
			Assert.AreEqual ("(kotlin/Int, kotlin/String?) -> kotlin/String", GetFunctionType ("map"));
			Assert.AreEqual ("(java/lang/StringBuilder) -> kotlin/Unit", GetFunctionType ("withReceiver"));
			Assert.AreEqual ("(kotlin/Any?) -> kotlin/Any?", GetFunctionType ("generic"));
			Assert.AreEqual ("suspend (kotlin/Long) -> kotlin/Boolean", GetFunctionType ("edit"));
			Assert.IsNull (GetFunctionType ("optional"));
		}

		[TestMethod]
		public void Fixup_SuspendLambdaTypes ()
		{
			var klass = LoadClassFile ("AsyncLambdas.class");
			KotlinFixups.Fixup (new List<ClassFile> { klass });

			Assert.AreEqual ("suspend (kotlin/Int) -> kotlin/String", klass.Methods.Single (m => m.Name == "map").GetParameters ().First ().KotlinFunctionType);
			Assert.AreEqual ("suspend () -> kotlin/Unit", klass.Methods.Single (m => m.Name == "run").GetParameters ().First ().KotlinFunctionType);
		}
	}
}
