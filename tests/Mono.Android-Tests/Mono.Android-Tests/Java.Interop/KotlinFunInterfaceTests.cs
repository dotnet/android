#nullable enable

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests
{
	[TestClass]
	public class KotlinFunInterfaceTests
	{
		[TestMethod]
		public void DelegatesImplementFunInterfaces ()
		{
			using var callbacks = new FunInterfaces ();
			int result = 0;
			callbacks.Retain (value => result = value);
			callbacks.Deliver (7);
			Assert.AreEqual (7, result);
			Assert.AreEqual ("null2", callbacks.Map ((value, text) => $"{text ?? "null"}{value}"));
		}
	}
}
