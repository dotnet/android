using System;
using Android.Runtime;
using Java.Interop;

namespace Android.Content {

	public sealed partial class ContentValues {

		static JniMethodInfo? getAsBoolean;
		[Register ("getAsBoolean", "(Ljava/lang/String;)Ljava/lang/Boolean;", "")]
		public bool GetAsBoolean (string key) =>
			GetAs<bool> (key, ref getAsBoolean, "getAsBoolean", "(Ljava/lang/String;)Ljava/lang/Boolean;", typeof (Java.Lang.Boolean));

		static JniMethodInfo? getAsByte;
		[Register ("getAsByte", "(Ljava/lang/String;)Ljava/lang/Byte;", "")]
		public sbyte GetAsByte (string key) =>
			GetAs<sbyte> (key, ref getAsByte, "getAsByte", "(Ljava/lang/String;)Ljava/lang/Byte;", typeof (Java.Lang.Byte));

		static JniMethodInfo? getAsDouble;
		[Register ("getAsDouble", "(Ljava/lang/String;)Ljava/lang/Double;", "")]
		public double GetAsDouble (string key) =>
			GetAs<double> (key, ref getAsDouble, "getAsDouble", "(Ljava/lang/String;)Ljava/lang/Double;", typeof (Java.Lang.Double));

		static JniMethodInfo? getAsFloat;
		[Register ("getAsFloat", "(Ljava/lang/String;)Ljava/lang/Float;", "")]
		public float GetAsFloat (string key) =>
			GetAs<float> (key, ref getAsFloat, "getAsFloat", "(Ljava/lang/String;)Ljava/lang/Float;", typeof (Java.Lang.Float));

		static JniMethodInfo? getAsInteger;
		[Register ("getAsInteger", "(Ljava/lang/String;)Ljava/lang/Integer;", "")]
		public int GetAsInteger (string key) =>
			GetAs<int> (key, ref getAsInteger, "getAsInteger", "(Ljava/lang/String;)Ljava/lang/Integer;", typeof (Java.Lang.Integer));

		static JniMethodInfo? getAsLong;
		[Register ("getAsLong", "(Ljava/lang/String;)Ljava/lang/Long;", "")]
		public long GetAsLong (string key) =>
			GetAs<long> (key, ref getAsLong, "getAsLong", "(Ljava/lang/String;)Ljava/lang/Long;", typeof (Java.Lang.Long));

		static JniMethodInfo? getAsShort;
		[Register ("getAsShort", "(Ljava/lang/String;)Ljava/lang/Short;", "")]
		public short GetAsShort (string key) =>
			GetAs<short> (key, ref getAsShort, "getAsShort", "(Ljava/lang/String;)Ljava/lang/Short;", typeof (Java.Lang.Short));

		static JniMethodInfo? putBoolean;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Boolean;)V", "")]
		public void Put (string key, bool value) =>
			Put (key, value, ref putBoolean, "(Ljava/lang/String;Ljava/lang/Boolean;)V");

		static JniMethodInfo? putByte;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Byte;)V", "")]
		public void Put (string key, sbyte value) =>
			Put (key, value, ref putByte, "(Ljava/lang/String;Ljava/lang/Byte;)V");

		static JniMethodInfo? putShort;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Short;)V", "")]
		public void Put (string key, short value) =>
			Put (key, value, ref putShort, "(Ljava/lang/String;Ljava/lang/Short;)V");

		static JniMethodInfo? putInteger;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Integer;)V", "")]
		public void Put (string key, int value) =>
			Put (key, value, ref putInteger, "(Ljava/lang/String;Ljava/lang/Integer;)V");

		static JniMethodInfo? putLong;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Long;)V", "")]
		public void Put (string key, long value) =>
			Put (key, value, ref putLong, "(Ljava/lang/String;Ljava/lang/Long;)V");

		static JniMethodInfo? putFloat;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Float;)V", "")]
		public void Put (string key, float value) =>
			Put (key, value, ref putFloat, "(Ljava/lang/String;Ljava/lang/Float;)V");

		static JniMethodInfo? putDouble;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Double;)V", "")]
		public void Put (string key, double value) =>
			Put (key, value, ref putDouble, "(Ljava/lang/String;Ljava/lang/Double;)V");

		static JniMethodInfo? getObject;

		// Reads the stored box from get () without creating a managed peer for it. getAsXxx () returns
		// ((Number) value).xxxValue () autoboxed into a new Java box for float, double, and integers outside
		// the valueOf () cache; reading the stored box applies the same conversion without that allocation.
		// Other values, such as strings that getAsXxx () parses, still go through getAsXxx ().
		T GetAs<T> (string key, ref JniMethodInfo? cachedMethod, string name, string signature, Type boxType)
			where T : struct
		{
			var get = _members.JniPeerType.GetCachedInstanceMethod (ref getObject, "get", "(Ljava/lang/String;)Ljava/lang/Object;");
			var jkey = JniEnvironment.Strings.NewString (key);
			var jvalue = new JniObjectReference ();
			try {
				unsafe {
					// SAFETY: get and getAsXxx take one String, matching the stack argument slot, which outlives
					// the calls. This peer and the owned key local last until finally; jvalue is an owned local reference.
					JniArgumentValue* args = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (jkey),
					};
					jvalue = JniEnvironment.InstanceMethods.CallObjectMethod (PeerReference, get, args);
					if (JniBoxedValue.TryGetValue (jvalue, out T value))
						return value;
					if (jvalue.IsValid) {
						JniObjectReference.Dispose (ref jvalue);
						var method = _members.JniPeerType.GetCachedInstanceMethod (ref cachedMethod, name, signature);
						jvalue = JniEnvironment.InstanceMethods.CallObjectMethod (PeerReference, method, args);
						if (JniBoxedValue.TryGetValue (jvalue, out value))
							return value;
					}
				}
				// A null result (missing or unconvertible value) used to be read through a peer without a handle.
				throw new ObjectDisposedException (boxType.FullName, "Cannot access disposed object with JniIdentityHashCode=0.");
			} finally {
				JniObjectReference.Dispose (ref jvalue);
				JniObjectReference.Dispose (ref jkey);
				GC.KeepAlive (this);
			}
		}

		// Boxes value with the box type's constructor, as the previous Java.Lang peers did, but without the peer.
		void Put<T> (string key, T value, ref JniMethodInfo? cachedPut, string putSignature)
			where T : struct
		{
			var put = _members.JniPeerType.GetCachedInstanceMethod (ref cachedPut, "put", putSignature);
			var jkey = JniEnvironment.Strings.NewString (key);
			var jvalue = new JniObjectReference ();
			try {
				if (!JniBoxedValue.TryCreateLocalReference (value, out jvalue))
					throw new NotSupportedException (typeof (T).FullName);
				unsafe {
					// SAFETY: put takes the String and box held by the stack argument slots, which outlive the call.
					// This peer and the owned key and box locals last until finally.
					JniArgumentValue* args = stackalloc JniArgumentValue [2] {
						new JniArgumentValue (jkey),
						new JniArgumentValue (jvalue),
					};
					JniEnvironment.InstanceMethods.CallVoidMethod (PeerReference, put, args);
				}
			} finally {
				JniObjectReference.Dispose (ref jvalue);
				JniObjectReference.Dispose (ref jkey);
				GC.KeepAlive (this);
			}
		}
	}
}
