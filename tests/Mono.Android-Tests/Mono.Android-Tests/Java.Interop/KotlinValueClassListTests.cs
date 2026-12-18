#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Android.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	[TestClass]
	[TestCategory ("KotlinValueClasses")]
	public class KotlinValueClassListTests {

		sealed class IndexOfOverrideList : JavaList<int> {
			public IndexOfOverrideList () : base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer) {}

			public override int IndexOf (object? item) => 42;
		}

		static Meters FromListItem (IntPtr handle, JniHandleOwnership transfer)
			=> Meters.FromJniHandle (handle, transfer) ?? throw new InvalidOperationException ("A value-class list cannot contain null.");

		static IntPtr ToListItem (Meters value)
			=> Meters.ToLocalJniHandle (value);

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

		[TestMethod]
		public void NonGenericListOperationsUseValueClassConverters ()
		{
			var values = ValueClasses.Lengths (2);
			try {
				var list = (IList) values;
				Assert.AreEqual (new Meters (0), list [0]);
				Assert.AreEqual (2, list.Add (new Meters (3)));
				list [0] = new Meters (4);
				list.Insert (1, new Meters (5));
				Assert.IsTrue (list.Contains (new Meters (5)));
				Assert.AreEqual (1, list.IndexOf (new Meters (5)));

				var copy = new Meters [list.Count + 2];
				copy [0] = new Meters (9);
				copy [^1] = new Meters (9);
				((ICollection) list).CopyTo (copy, 1);
				Assert.AreEqual (new Meters (9), copy [0]);
				Assert.AreEqual (new Meters (4), copy [1]);
				Assert.AreEqual (new Meters (5), copy [2]);
				Assert.AreEqual (new Meters (9), copy [^1]);
				Assert.ThrowsExactly<ArgumentException> (() => ((ICollection) list).CopyTo (copy, int.MaxValue));
				Assert.AreEqual (new Meters (4), ValueClassLists.FirstLength (values));
				list.Remove (new Meters (5));
				Assert.AreEqual (3, list.Count);
			} finally {
				(values as IDisposable)?.Dispose ();
			}
		}

		[TestMethod]
		public void ConverterMismatchCopiesJavaList ()
		{
			var values = ValueClasses.Lengths (2);
			try {
				var handle = JNIEnv.ToLocalJniHandle ((IJavaObject) values);
				var differentlyConverted = JavaList<Meters>.FromJniHandle (
					handle,
					JniHandleOwnership.TransferLocalRef,
					FromListItem,
					ToListItem);
				Assert.IsNotNull (differentlyConverted);
				try {
					var echoed = ValueClassLists.EchoLengths (differentlyConverted);
					Assert.IsNotNull (echoed);
					try {
						Assert.AreEqual (new Meters (0), echoed [0]);
					} finally {
						(echoed as IDisposable)?.Dispose ();
					}
				} finally {
					(differentlyConverted as IDisposable)?.Dispose ();
				}
			} finally {
				(values as IDisposable)?.Dispose ();
			}
		}

		[TestMethod]
		public void NonGenericIndexOfPreservesVirtualDispatch ()
		{
			using var list = new IndexOfOverrideList ();
			Assert.AreEqual (42, ((IList) list).IndexOf (1));
		}
	}
}
