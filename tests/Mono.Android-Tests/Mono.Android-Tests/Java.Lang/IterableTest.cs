#nullable enable

using System;
using System.Linq;
using Android.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Java.LangTests
{
	// The generator makes `Java.Lang.IIterable` implement `IEnumerable<Java.Lang.Object>`, so `foreach` and LINQ
	// work on all bound types that implement `java.lang.Iterable`.
	[TestClass]
	public class IterableTest
	{
		[TestMethod]
		public void ForeachOnBoundCollection ()
		{
			using var list = new Java.Util.ArrayList ();
			list.Add (new Java.Lang.String ("a"));
			list.Add (new Java.Lang.String ("b"));

			var items = new System.Collections.Generic.List<string?> ();
			foreach (var item in list)
				items.Add (item?.ToString ());
			Assert.AreEqual ("a,b", string.Join (",", items));
			// Each enumeration calls `iterator ()` again.
			Assert.AreEqual ("a,b", string.Join (",", list.Select (i => i?.ToString ())));
			// `string.Join` selects its `IEnumerable<T>` overload.
			Assert.AreEqual ("a,b", string.Join (",", list));
		}

		[TestMethod]
		public void ForeachOnBoundSubtype ()
		{
			// `Names` and its base types are bound in Mono.Android-Test.Library, which references Mono.Android.
			using var names = new global::Net.Dot.Android.Test.Kotlin.Names ();
			Assert.AreEqual ("a,b", string.Join (",", names.Select (n => n?.ToString ())));
		}

		[TestMethod]
		public void ForeachDoesNotDisposeSelfIterator ()
		{
			// `SimpleStringSplitter.iterator ()` returns `this`.
			using var splitter = new TextUtils.SimpleStringSplitter (',');
			splitter.SetString ("a,b");
			Assert.AreEqual ("a,b", string.Join (",", splitter.Select (s => s?.ToString ())));
			Assert.AreNotEqual (IntPtr.Zero, splitter.Handle);
		}
	}
}
