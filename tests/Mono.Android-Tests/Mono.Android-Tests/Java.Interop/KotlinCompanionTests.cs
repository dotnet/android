using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	// Calls the Kotlin companion object members of the library in tests/Mono.Android-Tests.Gradle
	// through the static forwarders on the outer class.
	[TestClass]
	public class KotlinCompanionTests {

		[TestMethod]
		public void Members ()
		{
			var created = CompanionCounter.Created;
			Assert.AreEqual (5, CompanionCounter.Create (5).Value);
			Assert.AreEqual (created + 1, CompanionCounter.Created);

			CompanionCounter.Created = 0;
			Assert.AreEqual (0, CompanionCounter.Created);

			Assert.AreEqual ("counter", CompanionCounter.Label);
			Assert.AreEqual (6, CompanionCounter.Twice (3));
			Assert.AreEqual (42, NamedCompanionCounter.Make ());
		}

		[TestMethod]
		[TestCategory ("GradleNuGet")]
		public void GradleNuGetDependency ()
		{
			Assert.AreEqual ("NuGet", NamedCompanionCounter.NugetDependency ());
		}
	}
}
