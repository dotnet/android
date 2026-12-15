using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Android.Runtime {

	public static class CharSequence {

		[return: NotNullIfNotNull (parameterName: "val")]
		public static Java.Lang.ICharSequence[]? ArrayFromStringArray (string[]? val)
		{
			if (val == null)
				return null;

			Java.Lang.ICharSequence[] ret = new Java.Lang.ICharSequence [val.Length];
			for (int i = 0; i < val.Length; i++)
				ret [i] = new Java.Lang.String (val [i]);

			return ret;
		}

		[return: NotNullIfNotNull (parameterName: "val")]
		public static string[]? ArrayToStringArray (Java.Lang.ICharSequence[]? val)
		{
			if (val == null)
				return null;

			string[] ret = new string [val.Length];
			for (int i = 0; i < val.Length; i++)
				ret [i] = val [i].ToString ();

			return ret;
		}

		/// <summary>
		/// Reads each element of a Java <c>CharSequence[]</c> with <c>toString ()</c>, without creating managed peers.
		/// </summary>
		/// <safety>
		/// <paramref name="array"/> must be null, or a live JNI reference to a Java object array usable on the current thread.
		/// <paramref name="transfer"/> must describe ownership the caller holds; the reference is released after conversion.
		/// </safety>
		public static string?[]? ArrayToStringArray (IntPtr array, JniHandleOwnership transfer)
		{
			if (array == IntPtr.Zero)
				return null;

			unsafe {
				// SAFETY: the caller retains array as an object array until DeleteRef in finally; each element local is converted before release.
				try {
					var result = new string? [JNIEnv.GetArrayLength (array)];
					for (int i = 0; i < result.Length; i++) {
						IntPtr element = JNIEnv.GetObjectArrayElement (array, i);
						try {
							result [i] = JNIEnv.GetCharSequence (element, JniHandleOwnership.DoNotTransfer);
						} finally {
							JNIEnv.DeleteLocalRef (element);
						}
					}
					return result;
				} finally {
					JNIEnv.DeleteRef (array, transfer);
				}
			}
		}

		public static IntPtr ToLocalJniHandle (string? value)
		{
			return JNIEnv.NewString (value);
		}

		/// <summary>
		/// Creates a Java <c>CharSequence[]</c> local reference of <c>java.lang.String</c> elements, without creating managed peers.
		/// </summary>
		public static IntPtr ToLocalJniHandle (string?[]? value)
		{
			if (value == null)
				return IntPtr.Zero;

			unsafe {
				// SAFETY: Java.Lang.Class.CharSequence is a retained global class; the new array has value.Length slots,
				// each String local is released after its synchronous store, and a failed fill releases the array.
				IntPtr array = JNIEnv.NewObjectArray (value.Length, Java.Lang.Class.CharSequence, IntPtr.Zero);
				try {
					for (int i = 0; i < value.Length; i++) {
						IntPtr element = JNIEnv.NewString (value [i]);
						try {
							JNIEnv.SetObjectArrayElement (array, i, element);
						} finally {
							JNIEnv.DeleteLocalRef (element);
						}
					}
					return array;
				} catch {
					JNIEnv.DeleteLocalRef (array);
					throw;
				}
			}
		}

		public static IntPtr ToLocalJniHandle (Java.Lang.ICharSequence? value)
		{
			return value == null ? IntPtr.Zero : JNIEnv.ToLocalJniHandle (value);
		}

		public static IntPtr ToLocalJniHandle (IEnumerable<char>? value)
		{
			if (value == null) {
				return IntPtr.Zero;
			} else if (value is string s) {
				return JNIEnv.NewString (s);
			} else if (value is Java.Lang.ICharSequence) {
				return JNIEnv.ToLocalJniHandle ((Java.Lang.ICharSequence) value);
			} else {
				return ToLocalJniHandle (string.Concat (value));
			}
		}

	}
}

