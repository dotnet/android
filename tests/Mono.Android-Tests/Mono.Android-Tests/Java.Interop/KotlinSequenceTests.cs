#nullable enable

using System.Linq;
using Android.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

using ISequence = Xamarin.Android.RuntimeTests.KotlinSequences.ISequence;

namespace Java.InteropTests
{
	// `ISequence` comes from tests/Mono.Android-Tests/KotlinSequenceBinding, which binds `kotlin.sequences.Sequence`
	// with this repository's generator. The `Sequences` members return the `ISequence` of the Xamarin.Kotlin.StdLib package,
	// so cast each value to the test `ISequence`.
	[TestClass]
	public class KotlinSequenceTests
	{
		[TestMethod]
		public void ForeachAndLinq ()
		{
			using var sequences = new Sequences ();

			var names = sequences.Names.JavaCast<ISequence> ();
			var items = new System.Collections.Generic.List<string?> ();
			foreach (var name in names)
				items.Add (name?.ToString ());
			Assert.AreEqual ("a,b,c", string.Join (",", items));
			// Each enumeration calls `iterator ()` again.
			Assert.AreEqual ("a,b,c", string.Join (",", names.Select (n => n?.ToString ())));
		}

		[TestMethod]
		public void CurrentDoesNotAdvance ()
		{
			using var sequences = new Sequences ();

			using var enumerator = sequences.Names.JavaCast<ISequence> ().GetEnumerator ();
			Assert.IsTrue (enumerator.MoveNext ());
			Assert.AreEqual ("a", enumerator.Current?.ToString ());
			Assert.AreEqual ("a", enumerator.Current?.ToString ());
			Assert.IsTrue (enumerator.MoveNext ());
			Assert.AreEqual ("b", enumerator.Current?.ToString ());
		}

		[TestMethod]
		public void SequenceThatCanBeEnumeratedOnce ()
		{
			using var sequences = new Sequences ();

			var once = sequences.Once ().JavaCast<ISequence> ();
			Assert.AreEqual (2, once.Count ());
			Assert.ThrowsExactly<Java.Lang.IllegalStateException> (() => once.Count ());
		}

		[TestMethod]
		public void BorrowedIteratorRemainsUsable ()
		{
			using var fixture = new IteratorSequence ();
			using var iterator = fixture.RetainedIterator;
			var sequence = fixture.Sequence.JavaCast<ISequence> ();

			Assert.AreEqual ("a", sequence.Take (1).Single ()?.ToString ());
			Assert.IsTrue (iterator.HasNext);
			Assert.AreEqual ("b", iterator.Next ()?.ToString ());
		}
	}
}
