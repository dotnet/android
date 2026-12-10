#nullable enable

using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests
{
	[TestClass]
	[TestCategory ("KotlinSequences")]
	public class KotlinSequenceTests
	{
		[TestMethod]
		public void SequencesAreEnumerables ()
		{
			using var sequences = new Sequences ();

			var names = sequences.NamesAsEnumerable ();
			Assert.AreEqual ("a,b,c", string.Join (",", names));
			// A sequence can be enumerated again.
			Assert.AreEqual ("a,b,c", string.Join (",", names));

			// The sequence is infinite, so the enumeration must be lazy.
			Assert.AreEqual ("5,6,7", string.Join (",", sequences.NumbersAsEnumerable (5).Take (3)));

			var once = sequences.OnceAsEnumerable ();
			Assert.AreEqual (3, once.Sum ());
			Assert.ThrowsExactly<Java.Lang.IllegalStateException> (() => once.Sum ());
		}
	}
}
