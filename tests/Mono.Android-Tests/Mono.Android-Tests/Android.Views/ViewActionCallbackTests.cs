using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Widget;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.RuntimeTests {

	[TestClass]
	public class ViewActionCallbackTests {

		readonly TestContext testContext;

		public ViewActionCallbackTests (TestContext testContext)
		{
			this.testContext = testContext;
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task RemoveCallbacksPreservesSiblingViewPosts ()
		{
			int calls = 0;
			Action action = () => Interlocked.Increment (ref calls);
			await WithActivity (content => {
				var first = new View (content.Context);
				var second = new View (content.Context);
				content.AddView (first);
				content.AddView (second);
				Assert.IsTrue (second.Post (action));
				Assert.IsTrue (first.Post (action));
				Assert.IsTrue (first.Post (action));
				Assert.IsTrue (first.RemoveCallbacks (action));
			}, testContext.CancellationToken);
			Assert.AreEqual (1, calls);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task RemoveCallbacksPreservesDrawableCallbacks (bool primeViewSchedule)
		{
			int calls = 0;
			Action action = () => Interlocked.Increment (ref calls);
			await WithActivity (content => {
				var view = new View (content.Context);
				var background = new ColorDrawable ();
				view.Background = background;
				content.AddView (view);
				long now = SystemClock.UptimeMillis ();
				if (primeViewSchedule) {
					view.ScheduleDrawable (background, action, now);
					view.RemoveCallbacks (action);
				}
				background.ScheduleSelf (action, now);
				Assert.IsTrue (view.Post (action));
				Assert.IsTrue (view.RemoveCallbacks (action));
			}, testContext.CancellationToken);
			Assert.AreEqual (1, calls);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task UnscheduleCancelsViewScheduledDrawable (bool unscheduleSelf)
		{
			int calls = 0;
			Action action = () => Interlocked.Increment (ref calls);
			await WithActivity (content => {
				var view = new View (content.Context);
				var background = new ColorDrawable ();
				view.Background = background;
				content.AddView (view);
				long now = SystemClock.UptimeMillis ();
				view.ScheduleDrawable (background, action, now);
				background.ScheduleSelf (action, now);
				Assert.IsTrue (view.Post (action));
				if (unscheduleSelf)
					background.UnscheduleSelf (action);
				else
					view.UnscheduleDrawable (background, action);
			}, testContext.CancellationToken);
			Assert.AreEqual (1, calls);
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task RemoveCallbacksCancelsScheduledDrawable ()
		{
			int calls = 0;
			Action action = () => Interlocked.Increment (ref calls);
			await WithActivity (content => {
				var view = new View (content.Context);
				var background = new ColorDrawable ();
				view.Background = background;
				var sibling = new View (content.Context);
				var siblingBackground = new ColorDrawable ();
				sibling.Background = siblingBackground;
				content.AddView (sibling);
				content.AddView (view);
				long now = SystemClock.UptimeMillis ();
				view.ScheduleDrawable (background, action, now);
				view.ScheduleDrawable (background, action, now);
				sibling.ScheduleDrawable (siblingBackground, action, now);
				Assert.IsTrue (view.RemoveCallbacks (action));
			}, testContext.CancellationToken);
			Assert.AreEqual (1, calls);
		}

		[TestMethod]
		public void UnscheduleSelfPreservesNestedSiblings ()
		{
			using var first = new ColorDrawable ();
			using var second = new ColorDrawable ();
			using var parent = new LayerDrawable ([first, second]);
			using var callback = new RecordingCallback ();
			parent.Callback = callback;
			Action action = () => {};
			first.ScheduleSelf (action, 0);
			first.ScheduleSelf (action, 0);
			second.ScheduleSelf (action, 0);
			first.UnscheduleSelf (action);
			Assert.AreEqual (1, callback.Pending.Count);
			second.UnscheduleSelf (action);
			Assert.AreEqual (0, callback.Pending.Count);
		}

		static ViewActionCallbackActivity activity;

		// Launching an activity takes most of each test's time, so the tests share one
		// and each attaches its views to a fresh container.
		[ClassInitialize]
		public static async Task StartActivity (TestContext context)
		{
			var ready = new TaskCompletionSource<ViewActionCallbackActivity> (TaskCreationOptions.RunContinuationsAsynchronously);
			ViewActionCallbackActivity.Ready = a => ready.TrySetResult (a);
			try {
				using var intent = new Intent (Application.Context, typeof (ViewActionCallbackActivity));
				intent.AddFlags (ActivityFlags.NewTask);
				Application.Context.StartActivity (intent);
				activity = await ready.Task.WaitAsync (TimeSpan.FromMinutes (1), context.CancellationToken);
			} finally {
				ViewActionCallbackActivity.Ready = null;
			}
		}

		[ClassCleanup]
		public static async Task FinishActivity ()
		{
			var finishing = activity;
			activity = null;
			if (finishing != null)
				await OnMainThread (finishing.Finish, CancellationToken.None);
		}

		static async Task WithActivity (Action<ViewGroup> test, CancellationToken cancellationToken)
		{
			Assert.IsNotNull (activity, "The shared activity was not started.");
			var handlerDone = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
			var animationDone = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
			ViewGroup content = null;
			Java.Lang.Runnable animationSentinel = null;
			try {
				await OnMainThread (() => {
					content = new FrameLayout (activity);
					activity.Content.AddView (content);
					Assert.IsTrue (content.IsAttachedToWindow);
					test (content);
					Assert.IsTrue (content.Post (() => handlerDone.TrySetResult ()));
					animationSentinel = new Java.Lang.Runnable (() => animationDone.TrySetResult ());
					content.PostOnAnimation (animationSentinel);
				}, cancellationToken);
				await Task.WhenAll (handlerDone.Task, animationDone.Task).WaitAsync (cancellationToken);
			} finally {
				await OnMainThread (() => {
					if (animationSentinel != null) {
						content.RemoveCallbacks (animationSentinel);
						animationSentinel.Dispose ();
					}
					if (content != null) {
						activity.Content.RemoveView (content);
						content.Dispose ();
					}
				}, CancellationToken.None);
			}
		}

		static Task OnMainThread (Action action, CancellationToken cancellationToken)
		{
			var context = ExecutionContext.Capture ();
			var done = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
			using var handler = new Handler (Looper.MainLooper);
			Assert.IsTrue (handler.Post (() => {
				try {
					if (context == null)
						action ();
					else
						ExecutionContext.Run (context, _ => action (), null);
					done.TrySetResult ();
				} catch (Exception e) {
					done.TrySetException (e);
				}
			}));
			return done.Task.WaitAsync (cancellationToken);
		}

		sealed class RecordingCallback : Java.Lang.Object, Drawable.ICallback {
			public List<Java.Lang.IRunnable> Pending { get; } = new ();

			public void InvalidateDrawable (Drawable who) {}

			public void ScheduleDrawable (Drawable who, Java.Lang.IRunnable what, long when) => Pending.Add (what);

			public void UnscheduleDrawable (Drawable who, Java.Lang.IRunnable what) =>
				Pending.RemoveAll (r => global::Android.Runtime.JNIEnv.IsSameObject (r.Handle, what.Handle));
		}
	}

	[Activity]
	public class ViewActionCallbackActivity : Activity {
		public static Action<ViewActionCallbackActivity> Ready { get; set; }

		public ViewGroup Content { get; private set; }

		protected override void OnCreate (Bundle savedInstanceState)
		{
			base.OnCreate (savedInstanceState);
			var content = new FrameLayout (this);
			Content = content;
			SetContentView (content);
			content.Post (() => Ready?.Invoke (this));
		}
	}
}
