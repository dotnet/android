using System;
using System.Collections.Generic;

using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Android.AppTests
{
	[TestClass]
	public class ApplicationTest
	{
		[TestMethod]
		public void ApplicationContextIsApp ()
		{
			Assert.IsTrue (Application.Context is App);
			Assert.IsTrue (App.Created);
		}

		[TestMethod]
		public void SynchronizationContext_Is_ThreadingSynchronizationContextCurrent ()
		{
			bool same = false;
			Application.SynchronizationContext.Send (_ => {
					var c = System.Threading.SynchronizationContext.Current;
					same = object.ReferenceEquals (c, Application.SynchronizationContext);
			}, null);
			Assert.IsTrue (same);
		}

		[TestMethod]
		public void SynchronizationContext_Post_DoesNotBlock ()
		{
			// To ensure we're on the main thread:
			bool sendFinishedBeforePost = false;
			Application.SynchronizationContext.Send (_ => {
					bool postWasExecuted  = false;
					Application.SynchronizationContext.Post (_2 => {
							postWasExecuted = true;
					}, null);
					if (!postWasExecuted)
						sendFinishedBeforePost = true;
			}, null);
			Assert.IsTrue (sendFinishedBeforePost);
		}

		[TestMethod]
		public void EnsureAndroidManifestIsUpdated ()
		{
			var klass	  = Java.Lang.Class.FromType (typeof (RenamedActivity));
			var context = Application.Context;
			using (var n = new ComponentName (context, klass)) {
				var activityInfo  = context.PackageManager.GetActivityInfo (n, 0);
				var configChanges = activityInfo.ConfigChanges;
				Assert.AreEqual (ConfigChanges.KeyboardHidden, configChanges & ConfigChanges.KeyboardHidden);
			}
		}

#nullable enable
		[TestMethod]
		[TestCategory ("PackageManager")]
		public void QueryIntentActivityOptionsAcceptsIntentLists ()
		{
			if (!OperatingSystem.IsAndroidVersionAtLeast (33)) {
				Assert.Inconclusive ("The list overload requires Android API 33.");
				return;
			}

			var context = Application.Context;
			var manager = context.PackageManager;
			Assert.IsNotNull (manager);
			using var intent = new Intent ("net.dot.android.tests.NO_MATCH").SetPackage (context.PackageName);
			using var specific = new Intent (context, typeof (RenamedActivity));
			var component = specific.Component;
			Assert.IsNotNull (component);
			IList<Intent> specifics = new List<Intent> { specific };
			const PackageInfoFlags packageInfoFlags = PackageInfoFlags.MatchDefaultOnly;
			using var flags = PackageManager.ResolveInfoFlags.Of ((long) packageInfoFlags);

			var array = manager.QueryIntentActivityOptions (null, [specific], intent, packageInfoFlags);
			var compatible = manager.QueryIntentActivityOptions (null, specifics, intent, packageInfoFlags);
			var bound = manager.QueryIntentActivityOptions (null, specifics, intent, flags);

			Assert.HasCount (1, array);
			Assert.HasCount (1, compatible);
			Assert.HasCount (1, bound);
			Assert.AreEqual (component.ClassName, array [0].ActivityInfo?.Name);
			Assert.AreEqual (array [0].ActivityInfo?.Name, compatible [0].ActivityInfo?.Name);
			Assert.AreEqual (array [0].ActivityInfo?.Name, bound [0].ActivityInfo?.Name);
		}
#nullable restore
	}

	public class App : Application {

		public static bool            Created;

		public App (IntPtr handle, JniHandleOwnership transfer)
			: base (handle, transfer)
		{
			Created = true;
		}

		public override void OnCreate ()
		{
			base.OnCreate ();
		}
	}

	[Activity]
	public class RenamedActivity : Activity {

		protected override void OnCreate (Bundle bundle)
		{
			base.OnCreate (bundle);

			Finish ();
		}
	}
}
