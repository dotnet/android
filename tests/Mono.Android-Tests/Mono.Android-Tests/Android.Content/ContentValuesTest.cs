using System;

using Android.Content;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Android.ContentTests
{
	[TestClass]
	public class ContentValuesTest
	{
		[TestMethod]
		public void PutAndGetAsPrimitives ()
		{
			using var values = new ContentValues ();
			values.Put ("bool", true);
			values.Put ("sbyte", (sbyte) -2);
			values.Put ("short", (short) -300);
			values.Put ("int", int.MinValue);
			values.Put ("long", long.MaxValue);
			values.Put ("float", 1.5f);
			values.Put ("double", -2.25);
			values.Put ("text", "42");

			Assert.IsTrue (values.GetAsBoolean ("bool"));
			Assert.AreEqual ((sbyte) -2, values.GetAsByte ("sbyte"));
			Assert.AreEqual ((short) -300, values.GetAsShort ("short"));
			Assert.AreEqual (int.MinValue, values.GetAsInteger ("int"));
			Assert.AreEqual (long.MaxValue, values.GetAsLong ("long"));
			Assert.AreEqual (1.5f, values.GetAsFloat ("float"));
			Assert.AreEqual (-2.25, values.GetAsDouble ("double"));
			// Java converts between boxes and parses strings.
			Assert.AreEqual (-300L, values.GetAsLong ("short"));
			Assert.AreEqual (42, values.GetAsInteger ("text"));
			Assert.IsTrue (values.GetAsBoolean ("short"));

			// Java returns null for a missing key; reading it has always thrown ObjectDisposedException.
			var ex = Assert.ThrowsExactly<ObjectDisposedException> (() => values.GetAsInteger ("missing"));
			Assert.AreEqual ("Java.Lang.Integer", ex.ObjectName);
			// Java returns null for values it cannot convert.
			Assert.ThrowsExactly<ObjectDisposedException> (() => values.GetAsInteger ("bool"));
		}
	}
}
