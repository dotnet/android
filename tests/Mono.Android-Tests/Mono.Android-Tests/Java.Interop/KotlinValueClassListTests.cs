#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	[TestClass]
	[TestCategory ("KotlinValueClasses")]
	public class KotlinValueClassListTests {

		[TestMethod]
		public void TypedListRoundTrip ()
		{
			var values = ValueClasses.Lengths (3);
			try {
				Assert.AreEqual (new Meters (2), values [2]);
				values [0] = new Meters (4);
				values.Add (new Meters (5));
				values.Insert (1, new Meters (6));
				Assert.AreEqual (new Meters (4), ValueClassLists.FirstLength (values));
				Assert.IsTrue (values.Contains (new Meters (6)));
				Assert.AreEqual (1, values.IndexOf (new Meters (6)));
				var actual = new List<Meters> ();
				foreach (var value in values)
					actual.Add (value);
				Assert.IsTrue (actual.SequenceEqual (new [] { new Meters (4), new Meters (6), new Meters (1), new Meters (2), new Meters (5) }));
				Assert.IsTrue (values.Remove (new Meters (6)));
				values.RemoveAt (0);
				Assert.AreEqual (3, values.Count);
				Assert.AreSame (values, ValueClassLists.EchoLengths (values));
				values.Clear ();
				Assert.AreEqual (0, values.Count);
			} finally {
				(values as IDisposable)?.Dispose ();
			}

			var copy = ValueClassLists.EchoLengths (new List<Meters> { new Meters (7) });
			Assert.IsNotNull (copy);
			try {
				Assert.AreEqual (new Meters (7), copy [0]);
			} finally {
				(copy as IDisposable)?.Dispose ();
			}
			Assert.IsNull (ValueClassLists.EchoLengths (null));
		}
	}
}
