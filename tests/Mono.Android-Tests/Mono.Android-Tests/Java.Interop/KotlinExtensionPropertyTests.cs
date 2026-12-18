#nullable enable

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	// Uses Kotlin extension properties in tests/Mono.Android-Tests.Gradle as C# 14 extension properties.
	[TestClass]
	[TestCategory ("KotlinExtensionProperties")]
	public class KotlinExtensionPropertyTests {

		[TestMethod]
		public void ReadWrite ()
		{
			var greeter = new Greeter ("Kotlin");
			greeter.Label = "label";
			Assert.AreEqual ("label", greeter.Label);
			Assert.AreEqual ("label", Greeters.GetLabel (greeter));
		}

		[TestMethod]
		public void ReadOnly ()
		{
			Assert.AreEqual ("KOTLIN", new Greeter ("Kotlin").Shout);
		}

		[TestMethod]
		public void NullableReceiver ()
		{
			Greeter? greeter = null;
			Assert.IsTrue (greeter.IsAnonymous);
			Assert.IsFalse (new Greeter ("Kotlin").IsAnonymous);
		}

		[TestMethod]
		public void ValueClassReceiver ()
		{
			Assert.AreEqual (200.0, new Meters (2).Centimeters);
		}

		[TestMethod]
		public void UnsignedReceiver ()
		{
			uint.MaxValue.UnsignedLabel = "label";
			Assert.AreEqual ("4294967295", uint.MaxValue.UnsignedLabel);
			Assert.AreEqual ("4294967295", Greeters.GetUnsignedLabel (-1));
		}
	}
}
