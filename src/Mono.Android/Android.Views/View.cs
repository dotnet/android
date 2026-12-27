using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Android.AccessibilityServices;
using Android.OS;
using Android.Runtime;

namespace Android.Views {


	public partial class View {
		[Obsolete ("This method uses wrong enum type. Please use PerformAccessibilityAction(Action) instead.")]
		public bool PerformAccessibilityAction (GlobalAction action, Bundle arguments)
		{
			return PerformAccessibilityAction ((Android.Views.Accessibility.Action) (int) action, arguments);
		}

		public T? FindViewById<
				[DynamicallyAccessedMembers (Constructors)]
				T
		> (int id)
			where T : Android.Views.View
		{
			return this.FindViewById (id).JavaCast<T> ();
		}

		// See: https://cs.android.com/android/platform/superproject/+/master:frameworks/base/core/java/android/view/View.java;l=25322
		public T RequireViewById<
				[DynamicallyAccessedMembers (Constructors)]
				T
		> (int id)
			where T : Android.Views.View
		{
			var view = FindViewById<T> (id);
			if (view == null) {
				throw new Java.Lang.IllegalArgumentException ($"Parameter 'id' of value 0x{id:X} does not reference a View of type '{typeof (T)}' inside this View");
			}
			return view;
		}

		/// <summary>
		/// Queues an action to run on the user interface thread.
		/// </summary>
		/// <param name="action">The action to execute.</param>
		/// <returns><see langword="true"/> if the action was added to the message queue; otherwise, <see langword="false"/>.</returns>
		/// <seealso href="https://developer.android.com/reference/android/view/View#post(java.lang.Runnable)">Android documentation for <c>android.view.View.post</c></seealso>
		public bool Post (Action action)
		{
			return Post (Java.Lang.Thread.RunnableImplementor.GetOrCreate (this, action));
		}

		public bool PostDelayed (Action action, long delayMillis)
		{
			return PostDelayed (Java.Lang.Thread.RunnableImplementor.GetOrCreate (this, action), delayMillis);
		}

		public bool RemoveCallbacks (Action action)
		{
			bool removed = false;
			var runnable = Java.Lang.Thread.RunnableImplementor.Find (this, action);
			if (runnable != null)
				removed = RemoveCallbacks (runnable);
			// Also cancel drawable callbacks scheduled through this View's ScheduleDrawable (who, Action, long).
			foreach (var scheduled in Java.Lang.Thread.RunnableImplementor.FindAllScheduled (this, action))
				removed |= RemoveCallbacks (scheduled);
			return removed;
		}

		public void ScheduleDrawable (Android.Graphics.Drawables.Drawable who, Action what, long when)
		{
			ScheduleDrawable (who, Java.Lang.Thread.RunnableImplementor.GetOrCreateScheduled (this, who, what), when);
		}

		public void UnscheduleDrawable (Android.Graphics.Drawables.Drawable who, Action what)
		{
			var scheduled = Java.Lang.Thread.RunnableImplementor.FindScheduled (this, who, what);
			if (scheduled != null)
				UnscheduleDrawable (who, scheduled);
			var runnable = Java.Lang.Thread.RunnableImplementor.Find (who, what);
			if (runnable != null)
				UnscheduleDrawable (who, runnable);
		}

		[Obsolete ("Please Use DispatchSystemUiVisibilityChanged(SystemUiFlags)")]
		[global::System.Runtime.Versioning.ObsoletedOSPlatform ("android30.0")]
		public void DispatchSystemUiVisibilityChanged (int visibility)
		{
			DispatchSystemUiVisibilityChanged ((SystemUiFlags) visibility);
		}

		[global::System.Runtime.Versioning.ObsoletedOSPlatform ("android30.0", "These flags are deprecated. Use WindowInsetsController instead.")]
		public SystemUiFlags SystemUiFlags {
#pragma warning disable CS0618 // Access the legacy property while exposing the correctly enumified replacement.
			get => (SystemUiFlags) SystemUiVisibility;
			set => SystemUiVisibility = (Android.Views.StatusBarVisibility) value;
#pragma warning restore CS0618
		}
	}
}
