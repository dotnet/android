using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Records;

namespace Java.InteropTests {

	// Uses the Java record of the library in tests/Mono.Android-Tests.Gradle.
	[TestClass]
	public class JavaRecordTests {

		[TestMethod]
		public void Properties ()
		{
			var point = new Point (1, "one");
			Assert.AreEqual (1, point.X);
			Assert.AreEqual ("one", point.Label);
		}

		[TestMethod]
		public void Deconstruct ()
		{
			var (x, label) = new Point (2, "two");
			Assert.AreEqual (2, x);
			Assert.AreEqual ("two", label);

			Assert.IsTrue (new Point (3, null) is (3, null));
		}
	}
}
