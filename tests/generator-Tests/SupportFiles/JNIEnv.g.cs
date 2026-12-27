
// Generated file; DO NOT EDIT!
//
// To make changes, edit monodroid/tools/jnienv-gen and rerun
using System;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Android.Runtime {

	public static partial class JNIEnv {

		internal delegate int IntPtr_int_Delegate (IntPtr env);
		internal static int GetVersion ()
		{
			throw new NotImplementedException ();
		}

		internal delegate IntPtr IntPtr_string_IntPtr_IntPtr_int_IntPtr_Delegate (IntPtr env, string name, IntPtr loader, IntPtr buf, int bufLen);

		internal delegate IntPtr IntPtr_string_IntPtr_Delegate (IntPtr env, string classname);
		internal static IntPtr _FindClass (string classname)
		{
			throw new NotImplementedException ();
		}

		internal delegate IntPtr IntPtr_IntPtr_IntPtr_Delegate (IntPtr env, IntPtr method);


		internal delegate IntPtr IntPtr_IntPtr_IntPtr_bool_IntPtr_Delegate (IntPtr env, IntPtr cls, IntPtr jmethod, bool isStatic);

		public static IntPtr GetSuperclass (IntPtr jclass)
		{
			throw new NotImplementedException ();
		}

		internal delegate bool IntPtr_IntPtr_IntPtr_bool_Delegate (IntPtr env, IntPtr clazz1, IntPtr clazz2);
		public static bool IsAssignableFrom (IntPtr clazz1, IntPtr clazz2)
		{
			throw new NotImplementedException ();
		}


		internal delegate int IntPtr_IntPtr_int_Delegate (IntPtr env, IntPtr obj);

		internal delegate int IntPtr_IntPtr_string_int_Delegate (IntPtr env, IntPtr clazz, string message);

		internal delegate IntPtr IntPtr_IntPtr_Delegate (IntPtr env);
		public static IntPtr ExceptionOccurred ()
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_void_Delegate (IntPtr env);
		public static void ExceptionDescribe ()
		{
			throw new NotImplementedException ();
		}

		public static void ExceptionClear ()
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_string_void_Delegate (IntPtr env, string msg);

		internal delegate int IntPtr_int_int_Delegate (IntPtr env, int capacity);

		public static IntPtr PopLocalFrame (IntPtr result)
		{
			throw new NotImplementedException ();
		}


		internal delegate void IntPtr_IntPtr_void_Delegate (IntPtr env, IntPtr jobject);


		public static bool IsSameObject (IntPtr ref1, IntPtr ref2)
		{
			throw new NotImplementedException ();
		}



		public static IntPtr AllocObject (IntPtr jclass)
		{
			throw new NotImplementedException ();
		}

		internal delegate IntPtr IntPtr_IntPtr_IntPtr_IntPtr_Delegate (IntPtr env, IntPtr jclass, IntPtr jmethod);


		internal delegate IntPtr IntPtr_IntPtr_IntPtr_JValueArray_IntPtr_Delegate (IntPtr env, IntPtr jclass, IntPtr jmethod, JValue[] parms);

		public static IntPtr GetObjectClass (IntPtr jobject)
		{
			throw new NotImplementedException ();
		}

		public static bool IsInstanceOf (IntPtr obj, IntPtr clazz)
		{
			throw new NotImplementedException ();
		}

		internal delegate IntPtr IntPtr_IntPtr_string_string_IntPtr_Delegate (IntPtr env, IntPtr kls, string name, string signature);
		public static IntPtr GetMethodID (IntPtr kls, string name, string signature)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr CallObjectMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe IntPtr CallObjectMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr CallObjectMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static bool CallBooleanMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe bool CallBooleanMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate bool IntPtr_IntPtr_IntPtr_JValueArray_bool_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod, JValue[] parms);
		public static bool CallBooleanMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate sbyte IntPtr_IntPtr_IntPtr_sbyte_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod);
		public static sbyte CallByteMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe sbyte CallByteMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate sbyte IntPtr_IntPtr_IntPtr_JValueArray_sbyte_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod, JValue[] parms);
		public static sbyte CallByteMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate char IntPtr_IntPtr_IntPtr_char_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod);
		public static char CallCharMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe char CallCharMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate char IntPtr_IntPtr_IntPtr_JValueArray_char_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod, JValue[] parms);
		public static char CallCharMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate short IntPtr_IntPtr_IntPtr_short_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod);
		public static short CallShortMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe short CallShortMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate short IntPtr_IntPtr_IntPtr_JValueArray_short_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod, JValue[] parms);
		public static short CallShortMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate int IntPtr_IntPtr_IntPtr_int_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod);
		public static int CallIntMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe int CallIntMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate int IntPtr_IntPtr_IntPtr_JValueArray_int_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod, JValue[] parms);
		public static int CallIntMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate long IntPtr_IntPtr_IntPtr_long_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod);
		public static long CallLongMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe long CallLongMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate long IntPtr_IntPtr_IntPtr_JValueArray_long_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod, JValue[] parms);
		public static long CallLongMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate float IntPtr_IntPtr_IntPtr_float_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod);
		public static float CallFloatMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe float CallFloatMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate float IntPtr_IntPtr_IntPtr_JValueArray_float_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod, JValue[] parms);
		public static float CallFloatMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate double IntPtr_IntPtr_IntPtr_double_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod);
		public static double CallDoubleMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe double CallDoubleMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate double IntPtr_IntPtr_IntPtr_JValueArray_double_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod, JValue[] parms);
		public static double CallDoubleMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod);
		public static void CallVoidMethod (IntPtr jobject, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe void CallVoidMethod (IntPtr jobject, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_JValueArray_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jmethod, JValue[] parms);
		public static void CallVoidMethod (IntPtr jobject, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate IntPtr IntPtr_IntPtr_IntPtr_IntPtr_IntPtr_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static IntPtr CallNonvirtualObjectMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe IntPtr CallNonvirtualObjectMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate IntPtr IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_IntPtr_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static IntPtr CallNonvirtualObjectMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate bool IntPtr_IntPtr_IntPtr_IntPtr_bool_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static bool CallNonvirtualBooleanMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe bool CallNonvirtualBooleanMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate bool IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_bool_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static bool CallNonvirtualBooleanMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate sbyte IntPtr_IntPtr_IntPtr_IntPtr_sbyte_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static sbyte CallNonvirtualByteMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe sbyte CallNonvirtualByteMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate sbyte IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_sbyte_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static sbyte CallNonvirtualByteMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate char IntPtr_IntPtr_IntPtr_IntPtr_char_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static char CallNonvirtualCharMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe char CallNonvirtualCharMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate char IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_char_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static char CallNonvirtualCharMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate short IntPtr_IntPtr_IntPtr_IntPtr_short_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static short CallNonvirtualShortMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe short CallNonvirtualShortMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate short IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_short_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static short CallNonvirtualShortMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate int IntPtr_IntPtr_IntPtr_IntPtr_int_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static int CallNonvirtualIntMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe int CallNonvirtualIntMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate int IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_int_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static int CallNonvirtualIntMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate long IntPtr_IntPtr_IntPtr_IntPtr_long_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static long CallNonvirtualLongMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe long CallNonvirtualLongMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate long IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_long_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static long CallNonvirtualLongMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate float IntPtr_IntPtr_IntPtr_IntPtr_float_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static float CallNonvirtualFloatMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe float CallNonvirtualFloatMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate float IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_float_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static float CallNonvirtualFloatMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate double IntPtr_IntPtr_IntPtr_IntPtr_double_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static double CallNonvirtualDoubleMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe double CallNonvirtualDoubleMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate double IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_double_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static double CallNonvirtualDoubleMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_IntPtr_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod);
		public static void CallNonvirtualVoidMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe void CallNonvirtualVoidMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_IntPtr_JValueArray_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jclass, IntPtr jmethod, JValue[] parms);
		public static void CallNonvirtualVoidMethod (IntPtr jobject, IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr GetFieldID (IntPtr jclass, string name, string sig)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr GetObjectField (IntPtr jobject, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static bool GetBooleanField (IntPtr jobject, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static sbyte GetByteField (IntPtr jobject, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static char GetCharField (IntPtr jobject, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static short GetShortField (IntPtr jobject, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static int GetIntField (IntPtr jobject, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static long GetLongField (IntPtr jobject, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static float GetFloatField (IntPtr jobject, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static double GetDoubleField (IntPtr jobject, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static void SetField (IntPtr jobject, IntPtr jfieldID, IntPtr val)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_bool_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jfieldID, bool val);
		public static void SetField (IntPtr jobject, IntPtr jfieldID, bool val)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_sbyte_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jfieldID, sbyte val);
		public static void SetField (IntPtr jobject, IntPtr jfieldID, sbyte val)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_char_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jfieldID, char val);
		public static void SetField (IntPtr jobject, IntPtr jfieldID, char val)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_short_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jfieldID, short val);
		public static void SetField (IntPtr jobject, IntPtr jfieldID, short val)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_int_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jfieldID, int val);
		public static void SetField (IntPtr jobject, IntPtr jfieldID, int val)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_long_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jfieldID, long val);
		public static void SetField (IntPtr jobject, IntPtr jfieldID, long val)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_float_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jfieldID, float val);
		public static void SetField (IntPtr jobject, IntPtr jfieldID, float val)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_IntPtr_double_void_Delegate (IntPtr env, IntPtr jobject, IntPtr jfieldID, double val);
		public static void SetField (IntPtr jobject, IntPtr jfieldID, double val)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr GetStaticMethodID (IntPtr jclass, string name, string sig)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr CallStaticObjectMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe IntPtr CallStaticObjectMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr CallStaticObjectMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static bool CallStaticBooleanMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe bool CallStaticBooleanMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static bool CallStaticBooleanMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static sbyte CallStaticByteMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe sbyte CallStaticByteMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static sbyte CallStaticByteMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static char CallStaticCharMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe char CallStaticCharMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static char CallStaticCharMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static short CallStaticShortMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe short CallStaticShortMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static short CallStaticShortMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static int CallStaticIntMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe int CallStaticIntMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static int CallStaticIntMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static long CallStaticLongMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe long CallStaticLongMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static long CallStaticLongMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static float CallStaticFloatMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe float CallStaticFloatMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static float CallStaticFloatMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static double CallStaticDoubleMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe double CallStaticDoubleMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static double CallStaticDoubleMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static void CallStaticVoidMethod (IntPtr jclass, IntPtr jmethod)
		{
			throw new NotImplementedException ();
		}

		public static unsafe void CallStaticVoidMethod (IntPtr jclass, IntPtr jmethod, JValue* parms)
		{
			throw new NotImplementedException ();
		}

		public static void CallStaticVoidMethod (IntPtr jclass, IntPtr jmethod, params JValue[] parms)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr GetStaticFieldID (IntPtr jclass, string name, string sig)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr GetStaticObjectField (IntPtr jclass, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static bool GetStaticBooleanField (IntPtr jclass, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static sbyte GetStaticByteField (IntPtr jclass, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static char GetStaticCharField (IntPtr jclass, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static short GetStaticShortField (IntPtr jclass, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static int GetStaticIntField (IntPtr jclass, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static long GetStaticLongField (IntPtr jclass, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static float GetStaticFloatField (IntPtr jclass, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static double GetStaticDoubleField (IntPtr jclass, IntPtr jfieldID)
		{
			throw new NotImplementedException ();
		}

		public static void SetStaticField (IntPtr jclass, IntPtr jfieldID, IntPtr val)
		{
			throw new NotImplementedException ();
		}

		public static void SetStaticField (IntPtr jclass, IntPtr jfieldID, bool val)
		{
			throw new NotImplementedException ();
		}

		public static void SetStaticField (IntPtr jclass, IntPtr jfieldID, sbyte val)
		{
			throw new NotImplementedException ();
		}

		public static void SetStaticField (IntPtr jclass, IntPtr jfieldID, char val)
		{
			throw new NotImplementedException ();
		}

		public static void SetStaticField (IntPtr jclass, IntPtr jfieldID, short val)
		{
			throw new NotImplementedException ();
		}

		public static void SetStaticField (IntPtr jclass, IntPtr jfieldID, int val)
		{
			throw new NotImplementedException ();
		}

		public static void SetStaticField (IntPtr jclass, IntPtr jfieldID, long val)
		{
			throw new NotImplementedException ();
		}

		public static void SetStaticField (IntPtr jclass, IntPtr jfieldID, float val)
		{
			throw new NotImplementedException ();
		}

		public static void SetStaticField (IntPtr jclass, IntPtr jfieldID, double val)
		{
			throw new NotImplementedException ();
		}

		[UnmanagedFunctionPointerAttribute (CallingConvention.Cdecl, CharSet=CharSet.Unicode)]
		internal delegate IntPtr IntPtr_IntPtr_int_IntPtr_Delegate (IntPtr env, IntPtr unicodeChars, int len);

		internal static int GetStringLength (IntPtr @string)
		{
			throw new NotImplementedException ();
		}

		internal static IntPtr GetStringChars (IntPtr @string, IntPtr isCopy)
		{
			throw new NotImplementedException ();
		}

		internal static void ReleaseStringChars (IntPtr @string, IntPtr chars)
		{
			throw new NotImplementedException ();
		}



		internal delegate string IntPtr_IntPtr_IntPtr_string_Delegate (IntPtr env, IntPtr @string, IntPtr isCopy);

		internal delegate void IntPtr_IntPtr_string_void_Delegate (IntPtr env, IntPtr @string, string utf);


		internal delegate IntPtr IntPtr_int_IntPtr_IntPtr_IntPtr_Delegate (IntPtr env, int length, IntPtr elementClass, IntPtr initialElement);

		public static IntPtr GetObjectArrayElement (IntPtr array, int index)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_int_IntPtr_void_Delegate (IntPtr env, IntPtr array, int index, IntPtr value);
		public static void SetObjectArrayElement (IntPtr array, int index, IntPtr value)
		{
			throw new NotImplementedException ();

		}

		internal delegate IntPtr IntPtr_int_IntPtr_Delegate (IntPtr env, int length);

		public static IntPtr NewArray (byte[] array)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr NewArray (char[] array)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr NewArray (short[] array)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr NewArray (int[] array)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr NewArray (long[] array)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr NewArray (float[] array)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr NewArray (double[] array)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_int_int_byteArray_void_Delegate (IntPtr env, IntPtr array, int start, int len, byte[] buf);
		internal static void GetBooleanArrayRegion (IntPtr array, int start, int len, byte[] buf)
		{
			throw new NotImplementedException ();
		}

		public static void CopyArray (IntPtr src, byte[] dest)
		{
			throw new NotImplementedException ();
		}

		[UnmanagedFunctionPointerAttribute (CallingConvention.Cdecl, CharSet=CharSet.Unicode)]
		internal delegate void IntPtr_IntPtr_int_int_charArray_void_Delegate (IntPtr env, IntPtr array, int start, int len, char[] buf);
		public static void CopyArray (IntPtr src, char[] dest)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_int_int_shortArray_void_Delegate (IntPtr env, IntPtr array, int start, int len, short[] buf);
		public static void CopyArray (IntPtr src, short[] dest)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_int_int_intArray_void_Delegate (IntPtr env, IntPtr array, int start, int len, int[] buf);
		public static void CopyArray (IntPtr src, int[] dest)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_int_int_longArray_void_Delegate (IntPtr env, IntPtr array, int start, int len, long[] buf);
		public static void CopyArray (IntPtr src, long[] dest)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_int_int_floatArray_void_Delegate (IntPtr env, IntPtr array, int start, int len, float[] buf);
		public static void CopyArray (IntPtr src, float[] dest)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_int_int_doubleArray_void_Delegate (IntPtr env, IntPtr array, int start, int len, double[] buf);
		public static void CopyArray (IntPtr src, double[] dest)
		{
			throw new NotImplementedException ();
		}

		internal static void SetBooleanArrayRegion (IntPtr array, int start, int len, byte[] buf)
		{
			throw new NotImplementedException ();
		}

		public static void CopyArray (byte[] src, IntPtr dest)
		{
			throw new NotImplementedException ();
		}

		public static void CopyArray (char[] src, IntPtr dest)
		{
			throw new NotImplementedException ();
		}

		public static void CopyArray (short[] src, IntPtr dest)
		{
			throw new NotImplementedException ();
		}

		public static void CopyArray (int[] src, IntPtr dest)
		{
			throw new NotImplementedException ();
		}

		public static void CopyArray (long[] src, IntPtr dest)
		{
			throw new NotImplementedException ();
		}

		public static void CopyArray (float[] src, IntPtr dest)
		{
			throw new NotImplementedException ();
		}

		public static void CopyArray (double[] src, IntPtr dest)
		{
			throw new NotImplementedException ();
		}

		internal delegate int IntPtr_IntPtr_JNINativeMethodArray_int_int_Delegate (IntPtr env, IntPtr jclass, JNINativeMethod [] methods, int nMethods);
		internal static int RegisterNatives (IntPtr jclass, JNINativeMethod [] methods, int nMethods)
		{
			throw new NotImplementedException ();
		}




		internal delegate int IntPtr_outIntPtr_int_Delegate (IntPtr env, out IntPtr vm);
		internal static int GetJavaVM (out IntPtr vm)
		{
			throw new NotImplementedException ();
		}

		internal delegate void IntPtr_IntPtr_int_int_IntPtr_void_Delegate (IntPtr env, IntPtr str, int start, int len, IntPtr buf);

		internal delegate bool IntPtr_bool_Delegate (IntPtr env);

		internal delegate IntPtr IntPtr_IntPtr_long_IntPtr_Delegate (IntPtr env, IntPtr address, long capacity);
		public static IntPtr NewDirectByteBuffer (IntPtr address, long capacity)
		{
			throw new NotImplementedException ();
		}

		public static IntPtr GetDirectBufferAddress (IntPtr buf)
		{
			throw new NotImplementedException ();
		}

		internal delegate long IntPtr_IntPtr_long_Delegate (IntPtr env, IntPtr buf);
		public static long GetDirectBufferCapacity (IntPtr buf)
		{
			throw new NotImplementedException ();
		}

	}
}
