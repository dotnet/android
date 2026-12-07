#nullable enable

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	// Calls Kotlin extension functions in tests/Mono.Android-Tests.Gradle as C# extension methods.
	[TestClass]
	public class KotlinExtensionMethodTests {

		[TestMethod]
		public void ExtensionFunction ()
		{
			var greeter = new Greeter ("Kotlin");
			Assert.AreEqual ("Hello, Kotlin", greeter.Greet ("Hello"));
			Assert.AreEqual ("Hello, Kotlin", Greeters.Greet (greeter, "Hello"));
		}

		[TestMethod]
		public void NullableReceiver ()
		{
			Greeter? greeter = null;
			Assert.AreEqual ("", greeter.NameOrEmpty ());
			Assert.AreEqual ("Kotlin", new Greeter ("Kotlin").NameOrEmpty ());
		}

		[TestMethod]
		public void ExtensionProperty ()
		{
			var greeter = new Greeter ("Kotlin");
			greeter.SetLabel ("label");
			Assert.AreEqual ("label", greeter.GetLabel ());
		}

		[TestMethod]
		public void ValueClassReceiver ()
		{
			Assert.AreEqual (new Meters (4), new Meters (2).Doubled ());
		}

		[TestMethod]
		public void UnsignedReceivers ()
		{
			Assert.AreEqual ("4294967295", uint.MaxValue.DescribeUnsigned ());
			Assert.AreEqual ("4294967295", Greeters.DescribeUnsigned (-1));

			uint[] values = [uint.MaxValue];
			values.IncrementFirst ();
			Assert.AreEqual (0u, values [0]);

			Assert.AreEqual ("4294967295", uint.MaxValue.GetUnsignedLabel ());
			Assert.AreEqual ("4294967295", Greeters.GetUnsignedLabel (-1));
			uint.MaxValue.SetUnsignedLabel ("label");
			Greeters.SetUnsignedLabel (-1, "label");
		}
	}
}
