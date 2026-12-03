using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	// Deconstructs the Kotlin data classes of the library in tests/Mono.Android-Tests.Gradle.
	[TestClass]
	public class KotlinDataClassTests {

		[TestMethod]
		public void Deconstruct ()
		{
			var (x, label) = new Point (1, "one");
			Assert.AreEqual (1, x);
			Assert.AreEqual ("one", label);

			(_, label) = new Point (2, null);
			Assert.IsNull (label);
		}

		[TestMethod]
		public void PositionalPattern ()
		{
			Assert.IsTrue (new Point (3, "three") is (3, "three"));
			Assert.IsFalse (new Point (3, "three") is (4, _));
		}

		[TestMethod]
		public void DeconstructValueClass ()
		{
			var ((x, label), length) = DataClasses.Segment (new Point (4, "four"), new Meters (2.5));
			Assert.AreEqual (4, x);
			Assert.AreEqual ("four", label);
			Assert.AreEqual (new Meters (2.5), length);
		}
	}
}
