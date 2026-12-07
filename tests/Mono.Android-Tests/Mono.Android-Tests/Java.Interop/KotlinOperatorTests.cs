using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	// Uses the C# operators of the Kotlin `operator fun` members in tests/Mono.Android-Tests.Gradle.
	[TestClass]
	[TestCategory ("KotlinOperators")]
	public class KotlinOperatorTests {

		[TestMethod]
		public void ArithmeticOperators ()
		{
			var v = -(new Vec (1, 2) + new Vec (3, 4)) * 2;
			Assert.AreEqual (-8, v.GetX ());
			Assert.AreEqual (-12, v.GetY ());
			Assert.IsTrue (!new Vec (0, 0));
			Assert.IsFalse (!v);
		}

		[TestMethod]
		public void ComparisonOperators ()
		{
			Assert.IsTrue (new Vec (1, 0) < new Vec (0, 2));
			Assert.IsTrue (new Vec (3, 4) >= new Vec (4, 3));
			Assert.IsFalse (new Vec (3, 4) > new Vec (4, 3));
		}

		[TestMethod]
		public void Indexer ()
		{
			var v = new Vec (0, 0);
			v [1] = "one";
			Assert.AreEqual ("one", v [1]);
			Assert.AreEqual ("one", v.Get (1));
			Assert.IsNull (v [0]);
		}
	}
}
