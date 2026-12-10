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

		static JniType? booleanType;
		static JniMethodInfo? booleanValueOf;
		static JniMethodInfo? putBoolean;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Boolean;)V", "")]
		[System.Diagnostics.CodeAnalysis.SuppressMessage ("Interoperability", "CA1422:Validate platform compatibility", Justification = "Suggested replacement uses instance sharing")]
		public void Put (string key, bool value) =>
			Put (key, new JniArgumentValue (value), ref putBoolean, "(Ljava/lang/String;Ljava/lang/Boolean;)V", ref booleanType, "java/lang/Boolean", ref booleanValueOf, "(Z)Ljava/lang/Boolean;");

		static JniType? byteType;
		static JniMethodInfo? byteValueOf;
		static JniMethodInfo? putByte;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Byte;)V", "")]
		[System.Diagnostics.CodeAnalysis.SuppressMessage ("Interoperability", "CA1422:Validate platform compatibility", Justification = "Suggested replacement uses instance sharing")]
		public void Put (string key, sbyte value) =>
			Put (key, new JniArgumentValue (value), ref putByte, "(Ljava/lang/String;Ljava/lang/Byte;)V", ref byteType, "java/lang/Byte", ref byteValueOf, "(B)Ljava/lang/Byte;");

		static JniType? shortType;
		static JniMethodInfo? shortValueOf;
		static JniMethodInfo? putShort;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Short;)V", "")]
		[System.Diagnostics.CodeAnalysis.SuppressMessage ("Interoperability", "CA1422:Validate platform compatibility", Justification = "Suggested replacement uses instance sharing")]
		public void Put (string key, short value) =>
			Put (key, new JniArgumentValue (value), ref putShort, "(Ljava/lang/String;Ljava/lang/Short;)V", ref shortType, "java/lang/Short", ref shortValueOf, "(S)Ljava/lang/Short;");

		static JniType? integerType;
		static JniMethodInfo? integerValueOf;
		static JniMethodInfo? putInteger;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Integer;)V", "")]
		[System.Diagnostics.CodeAnalysis.SuppressMessage ("Interoperability", "CA1422:Validate platform compatibility", Justification = "Suggested replacement uses instance sharing")]
		public void Put (string key, int value) =>
			Put (key, new JniArgumentValue (value), ref putInteger, "(Ljava/lang/String;Ljava/lang/Integer;)V", ref integerType, "java/lang/Integer", ref integerValueOf, "(I)Ljava/lang/Integer;");

		static JniType? longType;
		static JniMethodInfo? longValueOf;
		static JniMethodInfo? putLong;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Long;)V", "")]
		[System.Diagnostics.CodeAnalysis.SuppressMessage ("Interoperability", "CA1422:Validate platform compatibility", Justification = "Suggested replacement uses instance sharing")]
		public void Put (string key, long value) =>
			Put (key, new JniArgumentValue (value), ref putLong, "(Ljava/lang/String;Ljava/lang/Long;)V", ref longType, "java/lang/Long", ref longValueOf, "(J)Ljava/lang/Long;");

		static JniType? floatType;
		static JniMethodInfo? floatValueOf;
		static JniMethodInfo? putFloat;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Float;)V", "")]
		[System.Diagnostics.CodeAnalysis.SuppressMessage ("Interoperability", "CA1422:Validate platform compatibility", Justification = "Suggested replacement uses instance sharing")]
		public void Put (string key, float value) =>
			Put (key, new JniArgumentValue (value), ref putFloat, "(Ljava/lang/String;Ljava/lang/Float;)V", ref floatType, "java/lang/Float", ref floatValueOf, "(F)Ljava/lang/Float;");

		static JniType? doubleType;
		static JniMethodInfo? doubleValueOf;
		static JniMethodInfo? putDouble;
		[Register ("put", "(Ljava/lang/String;Ljava/lang/Double;)V", "")]
		[System.Diagnostics.CodeAnalysis.SuppressMessage ("Interoperability", "CA1422:Validate platform compatibility", Justification = "Suggested replacement uses instance sharing")]
		public void Put (string key, double value) =>
			Put (key, new JniArgumentValue (value), ref putDouble, "(Ljava/lang/String;Ljava/lang/Double;)V", ref doubleType, "java/lang/Double", ref doubleValueOf, "(D)Ljava/lang/Double;");

		// Reads the boxed result without creating a managed peer for it.
		T GetAs<T> (string key, ref JniMethodInfo? cachedMethod, string name, string signature, Type boxType)
			where T : struct
		{
			var method = _members.JniPeerType.GetCachedInstanceMethod (ref cachedMethod, name, signature);
			var jkey = JniEnvironment.Strings.NewString (key);
			var jvalue = new JniObjectReference ();
			try {
				unsafe {
					// SAFETY: method takes one String, matching the stack argument slot, which outlives the call.
					// This peer and the owned key local last until finally; jvalue is an owned local reference.
					JniArgumentValue* args = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (jkey),
					};
					jvalue = JniEnvironment.InstanceMethods.CallObjectMethod (PeerReference, method, args);
					if (JniBoxedValue.TryGetValue (jvalue, out T value))
						return value;
				}
				// A null result (missing or unconvertible value) used to be read through a peer without a handle.
				throw new ObjectDisposedException (boxType.FullName, "Cannot access disposed object with JniIdentityHashCode=0.");
			} finally {
				JniObjectReference.Dispose (ref jvalue);
				JniObjectReference.Dispose (ref jkey);
				GC.KeepAlive (this);
			}
		}

		// Boxes value with the box type's valueOf () without creating a managed peer for the box.
		void Put (string key, JniArgumentValue value, ref JniMethodInfo? cachedPut, string putSignature,
				ref JniType? cachedBoxType, string boxClassName, ref JniMethodInfo? cachedValueOf, string valueOfSignature)
		{
			var boxType = JniType.GetCachedJniType (ref cachedBoxType, boxClassName);
			var valueOf = boxType.GetCachedStaticMethod (ref cachedValueOf, "valueOf", valueOfSignature);
			var put = _members.JniPeerType.GetCachedInstanceMethod (ref cachedPut, "put", putSignature);
			var jkey = JniEnvironment.Strings.NewString (key);
			var jvalue = new JniObjectReference ();
			try {
				unsafe {
					// SAFETY: valueOf takes the primitive held by value, and put takes the String and box held by
					// the stack argument slots, which outlive the calls. This peer and the owned key and box locals
					// last until finally.
					jvalue = JniEnvironment.StaticMethods.CallStaticObjectMethod (boxType.PeerReference, valueOf, &value);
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
