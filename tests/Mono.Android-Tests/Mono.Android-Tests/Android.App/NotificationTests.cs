#nullable enable

using System;

using Android.Runtime;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Android.AppTests;

[TestClass]
[TestCategory ("HandwrittenJniBindings")]
public class NotificationTests
{
	[TestMethod]
	public void VibrateRoundTrips ()
	{
		using var notification = new Android.App.Notification ();
		long [] pattern = [0, 100, 50, 200];
		notification.Vibrate = pattern;
		Assert.AreSequenceEqual (pattern, notification.Vibrate);
		notification.Vibrate = [];
		Assert.IsEmpty (notification.Vibrate);
	}

	[TestMethod]
	public void VibrateReleasesArrayWhenSetFieldThrows ()
	{
		var notification = new Android.App.Notification ();
		notification.Vibrate = [];
		notification.Dispose ();
		Assert.AreEqual (IntPtr.Zero, notification.Handle);
		var localReferences = Java.Interop.JniEnvironment.LocalReferenceCount;

		// A disposed receiver is rejected by the managed JNI guard, before native dispatch.
		var exception = Assert.ThrowsExactly<ArgumentException> (() => notification.Vibrate = [0, 100]);
		Assert.AreEqual ("instance", exception.ParamName);
		Assert.AreEqual (localReferences, Java.Interop.JniEnvironment.LocalReferenceCount,
			"The temporary vibration array must be released even when SetField throws.");
	}
}
