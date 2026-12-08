using System;
using Java.Interop;
using Android.Runtime;

namespace Android.Animation
{
	public partial class ValueAnimator
	{
		/// <summary>Gets the default property's animated Boolean value without creating a managed Java peer.</summary>
		/// <exception cref="InvalidCastException">The animated value is null or cannot be read as <see cref="bool"/>.</exception>
		public bool GetAnimatedBooleanValue ()
			=> GetAnimatedValue (static (JniObjectReference r, out bool v) => unsafe (JniBoxedValue.TryGetBooleanValue (r, out v)));

		/// <summary>Gets the default property's animated Byte value without creating a managed Java peer.</summary>
		/// <exception cref="InvalidCastException">The animated value is null or cannot be read as <see cref="byte"/>.</exception>
		public byte GetAnimatedByteValue ()
			=> GetAnimatedValue (static (JniObjectReference r, out byte v) => unsafe (JniBoxedValue.TryGetByteValue (r, out v)));

		/// <summary>Gets the default property's animated signed byte value without creating a managed Java peer.</summary>
		/// <exception cref="InvalidCastException">The animated value is null or cannot be read as <see cref="sbyte"/>.</exception>
		public sbyte GetAnimatedSByteValue ()
			=> GetAnimatedValue (static (JniObjectReference r, out sbyte v) => unsafe (JniBoxedValue.TryGetSByteValue (r, out v)));

		/// <summary>Gets the default property's animated Char value without creating a managed Java peer.</summary>
		/// <exception cref="InvalidCastException">The animated value is null or cannot be read as <see cref="char"/>.</exception>
		public char GetAnimatedCharValue ()
			=> GetAnimatedValue (static (JniObjectReference r, out char v) => unsafe (JniBoxedValue.TryGetCharValue (r, out v)));

		/// <summary>Gets the default property's animated 16-bit integer value without creating a managed Java peer.</summary>
		/// <exception cref="InvalidCastException">The animated value is null or cannot be read as <see cref="short"/>.</exception>
		public short GetAnimatedShortValue ()
			=> GetAnimatedValue (static (JniObjectReference r, out short v) => unsafe (JniBoxedValue.TryGetShortValue (r, out v)));

		/// <summary>Gets the default property's animated 32-bit integer value without creating a managed Java peer.</summary>
		/// <exception cref="InvalidCastException">The animated value is null or cannot be read as <see cref="int"/>.</exception>
		/// <remarks>Numeric results use java.lang.Number conversions. Use AnimatedFraction when only animation progress is needed.</remarks>
		public int GetAnimatedIntValue ()
			=> GetAnimatedValue (static (JniObjectReference r, out int v) => unsafe (JniBoxedValue.TryGetIntValue (r, out v)));

		/// <summary>Gets the default property's animated 64-bit integer value without creating a managed Java peer.</summary>
		/// <exception cref="InvalidCastException">The animated value is null or cannot be read as <see cref="long"/>.</exception>
		public long GetAnimatedLongValue ()
			=> GetAnimatedValue (static (JniObjectReference r, out long v) => unsafe (JniBoxedValue.TryGetLongValue (r, out v)));

		/// <summary>Gets the default property's animated single-precision value without creating a managed Java peer.</summary>
		/// <exception cref="InvalidCastException">The animated value is null or cannot be read as <see cref="float"/>.</exception>
		public float GetAnimatedFloatValue ()
			=> GetAnimatedValue (static (JniObjectReference r, out float v) => unsafe (JniBoxedValue.TryGetFloatValue (r, out v)));

		/// <summary>Gets the default property's animated double-precision value without creating a managed Java peer.</summary>
		/// <exception cref="InvalidCastException">The animated value is null or cannot be read as <see cref="double"/>.</exception>
		public double GetAnimatedDoubleValue ()
			=> GetAnimatedValue (static (JniObjectReference r, out double v) => unsafe (JniBoxedValue.TryGetDoubleValue (r, out v)));

		delegate bool TryGetBoxedValue<T> (JniObjectReference reference, out T value);

		T GetAnimatedValue<T> (TryGetBoxedValue<T> tryGetValue)
		{
			// SAFETY: the peer-members wrapper retains this and preserves virtual dispatch.
			var reference = unsafe (_members.InstanceMethods.InvokeVirtualObjectMethod ("getAnimatedValue.()Ljava/lang/Object;", this, null));
			try {
				if (tryGetValue (reference, out var value))
					return value;
				throw new InvalidCastException ($"The animated value cannot be converted to '{typeof (T)}'.");
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		static Delegate? cb_setDuration_SetDuration_J_Landroid_animation_Animator_;
		
		[Register ("setDuration", "(J)Landroid/animation/Animator;", "GetSetDuration_JHandler")]
		public override Android.Animation.Animator SetDuration (long duration)
		{
			const string __id = "setDuration.(J)Landroid/animation/Animator;";
			unsafe {
				// SAFETY: setDuration takes one JNI long and returns Animator; the one-element argument buffer remains live for the call.
				JniArgumentValue* __args = stackalloc JniArgumentValue [1];
				__args [0] = new JniArgumentValue (duration);
				var __rm = _members.InstanceMethods.InvokeVirtualObjectMethod (__id, this, __args);
				var __ret = global::Java.Lang.Object.GetObject<Android.Animation.Animator> (__rm.Handle, JniHandleOwnership.TransferLocalRef);
				return __ret ?? throw new InvalidOperationException ("Unable to marshal the return value to a managed Android.Animation.Animator instance.");
			}
		}
		
#pragma warning disable 0169
		static Delegate GetSetDuration_JHandler ()
		{
			return cb_setDuration_SetDuration_J_Landroid_animation_Animator_ ??= new _JniMarshal_PPJ_L (n_SetDuration_J);
		}

		[global::System.Diagnostics.DebuggerDisableUserUnhandledExceptions]
		static IntPtr n_SetDuration_J (IntPtr jnienv, IntPtr native__this, long duration)
		{
			unsafe {
				// SAFETY: the VM supplies this callback's live current-thread environment and ValueAnimator receiver; JNI long matches the managed duration argument.
				if (!global::Java.Interop.JniEnvironment.BeginMarshalMethod (jnienv, out var __envp, out var __r))
					return default;

				try {
					var __this = global::Java.Lang.Object.GetObject<Android.Animation.ValueAnimator> (jnienv, native__this, JniHandleOwnership.DoNotTransfer);
					if (__this is null)
						throw new InvalidOperationException ("Unable to marshal the native handle to a managed Android.Animation.ValueAnimator instance.");
					return JNIEnv.ToLocalJniHandle (__this.SetDuration (duration));
				} catch (global::System.Exception __e) {
					__r.OnUserUnhandledException (ref __envp, __e);
					return default;
				} finally {
					global::Java.Interop.JniEnvironment.EndMarshalMethod (ref __envp);
				}
			}
		}
#pragma warning restore 0169
	}
}
