using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	// Passes C# delegates to Kotlin function type parameters in tests/Mono.Android-Tests.Gradle.
	[TestClass]
	public class KotlinFunctionTypeTests {

		[TestMethod]
		public void UnitReturnAsAction ()
		{
			using var lambdas = new Lambdas ();
			int calls = 0;
			lambdas.Run (() => calls++);
			Assert.AreEqual (1, calls);
		}

		[TestMethod]
		public void ParametersAndReturnAsFunc ()
		{
			using var lambdas = new Lambdas ();
			Assert.AreEqual ("x2", lambdas.Map (2, (i, s) => $"{s}{i}"));
		}

		[TestMethod]
		public void ReceiverAsFirstParameter ()
		{
			using var lambdas = new Lambdas ();
			Assert.AreEqual ("hi", lambdas.Build (sb => sb.Append ("hi")));
		}
	}
}
