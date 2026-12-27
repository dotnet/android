#nullable enable

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	[TestClass]
	public class KotlinValueClassMemberTests {

		[TestMethod]
		[TestCategory ("KotlinValueClassMembers")]
		public void MembersCallKotlinImplementation ()
		{
			var length = new MemberLength (2);
			Assert.AreEqual (new MemberLength (4), length.Doubled ());
			Assert.AreEqual (new MemberLength (5), length.Plus (new MemberLength (3)));
			Assert.IsFalse (length.IsZero);
			Assert.IsTrue (new MemberLength (0).IsZero);
			Assert.AreEqual (length, length.Checked);
			length.Checked = length;
			Assert.ThrowsExactly<Java.Lang.IllegalArgumentException> (() => length.Checked = new MemberLength (3));
			Assert.AreEqual (length, length.OrOther (null));
			Assert.AreEqual (new MemberLength (7), length.OrOther (new MemberLength (7)));
		}
	}
}
