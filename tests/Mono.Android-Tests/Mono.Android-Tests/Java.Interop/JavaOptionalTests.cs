#nullable enable

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests
{
	[TestClass]
	[TestCategory ("JavaOptional")]
	public class JavaOptionalTests
	{
		[TestMethod]
		public void PresentAndEmptyValues ()
		{
			using var values = new OptionalValues ();
			Assert.AreEqual ("name", values.NameOrNull (true));
			Assert.IsNull (values.NameOrNull (false));
			Assert.AreSame (values, values.PeerOrNull (true));
			Assert.IsNull (values.PeerOrNull (false));
			Assert.AreEqual (42, values.CountOrNull (true));
			Assert.IsNull (values.CountOrNull (false));
			Assert.AreEqual (12345678900L, values.DistanceOrNull (true));
			Assert.IsNull (values.DistanceOrNull (false));
			Assert.AreEqual (0.5, values.RatioOrNull (true));
			Assert.IsNull (values.RatioOrNull (false));
		}

		[TestMethod]
		public void CharSequenceArrayCanContainAStringArray ()
		{
			using var value = new OptionalValues ();
			using var array = value.TextArrayOrNull ();
			Assert.IsNotNull (array);
			Assert.AreEqual ("[Ljava.lang.String;", array.Class?.Name);
		}

		[TestMethod]
		public void PreservesInheritedKotlinDefaultOverload ()
		{
			using var child = new OptionalChild ();
			int count = child.CountOrNull ();
			Assert.AreEqual (42, count);
		}

		[TestMethod]
		public void PlatformMethodWithoutValue ()
		{
			if (!OperatingSystem.IsAndroidVersionAtLeast (34)) {
				Assert.Inconclusive ("ServiceLoader.findFirst() requires Android API 34.");
				return;
			}
			using var loader = OptionalValues.Runnables ();
			Assert.IsNotNull (loader);
			Assert.IsNull (loader.FindFirstOrNull ());
		}
	}
}
