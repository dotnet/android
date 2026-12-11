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
}
