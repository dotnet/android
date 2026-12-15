#nullable enable

using Android.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Java;

namespace Java.InteropTests;

[TestClass]
[TestCategory ("HighArityCallback")]
public class HighArityCallbackTests
{
	[TestMethod]
	public void JavaInvokesManagedCallbacksWithMoreThanSixteenParameters ()
	{
		using var callback = new HighArityCallbackImpl ();

		Assert.AreEqual (153, HighArityCallbacks.Invoke (callback));
		Assert.AreEqual (1, callback.RecordCallCount);
	}

	[Register ("net/dot/android/test/java/HighArityCallbackImpl")]
	sealed class HighArityCallbackImpl : Java.Lang.Object, IHighArityCallback
	{
		public int RecordCallCount { get; private set; }

		public void Record (
			int p0, int p1, int p2, int p3, int p4, int p5, int p6, int p7, int p8,
			int p9, int p10, int p11, int p12, int p13, int p14, int p15, int p16)
		{
			RecordCallCount++;
		}

		public int Sum (
			int p0, int p1, int p2, int p3, int p4, int p5, int p6, int p7, int p8,
			int p9, int p10, int p11, int p12, int p13, int p14, int p15, int p16)
			=> p0 + p1 + p2 + p3 + p4 + p5 + p6 + p7 + p8 + p9 + p10 + p11 + p12 + p13 + p14 + p15 + p16;
	}
}
