#nullable enable
using Android.Runtime;
using Java.Lang;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	[TestClass]
	[TestCategory ("KotlinReferenceValues")]
	public class KotlinReferenceValueClassTests {
		[TestMethod]
		public void ReferenceValuesRoundTrip ()
		{
			var id = new UserId ("hello");
			Assert.AreEqual (id, ReferenceValues.Echo (id));
			Assert.AreEqual (id, ReferenceValues.Nullable (id));
			Assert.IsNull (ReferenceValues.Nullable (null));
			Assert.ThrowsExactly<IllegalArgumentException> (() => new UserId (""));
			Assert.AreEqual (new MaybeName (null), ReferenceValues.Maybe (new MaybeName (null)));
			Assert.AreEqual (new MaybeName (null), ReferenceValues.Boxed (new MaybeName (null)));
			Assert.IsNull (ReferenceValues.Boxed (null));
			Assert.AreEqual (0, default (MaybeName).GetHashCode ());
			using var payload = new ReferencePayload ("payload");
			Assert.AreEqual ("payload", ReferenceValues.Payload (new PayloadId (payload)).Value?.Text);
			Assert.AreEqual (id, UserId.FromJniHandle (UserId.ToLocalJniHandle (id), JniHandleOwnership.TransferLocalRef));
		}
	}
}
