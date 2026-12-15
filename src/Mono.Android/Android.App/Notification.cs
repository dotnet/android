using System;
using System.Collections.Generic;

using Android.Runtime;

namespace Android.App {

	partial class Notification {

		public Notification (int icon, string tickerText) : this (icon, tickerText, Java.Lang.JavaSystem.CurrentTimeMillis ()) {}

#pragma warning disable CS0618 // Preserve the legacy ICharSequence constructor.
		public Notification (int icon, Java.Lang.ICharSequence tickerText) : this (icon, tickerText, Java.Lang.JavaSystem.CurrentTimeMillis ()) {}
#pragma warning restore CS0618

		static IntPtr vibrate_jfieldId;
		[Register ("vibrate")]
		public long[] Vibrate {
			get {
				if (vibrate_jfieldId == IntPtr.Zero)
					vibrate_jfieldId = JNIEnv.GetFieldID (class_ref, "vibrate", "[J");
				try {
					return (long[]) JNIEnv.GetArray (JNIEnv.GetObjectField (Handle, vibrate_jfieldId), JniHandleOwnership.TransferLocalRef, typeof (long))!;
				} finally {
					GC.KeepAlive (this);
				}
			}
			set {
				if (vibrate_jfieldId == IntPtr.Zero)
					vibrate_jfieldId = JNIEnv.GetFieldID (class_ref, "vibrate", "[J");
				IntPtr native_pattern = JNIEnv.NewArray (value);
				try {
					JNIEnv.SetField (Handle, vibrate_jfieldId, native_pattern);
				} finally {
					JNIEnv.DeleteLocalRef (native_pattern);
					GC.KeepAlive (this);
				}
			}
		}
	}
}

