using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

using Android.App;
using Android.Content;
using Android.Runtime;

using Java.Interop;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xamarin.Android.RuntimeTests;

namespace Java.InteropTests
{
	[TestClass]
	[TestCategory ("JavaConvert")]
	public class JavaConvertTest
	{
		[TestMethod]
		public void Conversions ()
		{
			var entries = new []{
				new {Key = "b",   Value = (object) (byte) 0x01},
				new {Key = "c",   Value = (object) 'c'},
				new {Key = "d",   Value = (object) 1.0 },
				new {Key = "f",   Value = (object) 2.0f },
				new {Key = "i",   Value = (object) 3},
				new {Key = "j",   Value = (object) 4L},
				new {Key = "s",   Value = (object) (short) 5},
				new {Key = "z",   Value = (object) false },
				new {Key = "_",   Value = (object) "string" },
				new {Key = "nil", Value = (object) null },
#pragma warning disable CA1422 // Boxed primitive constructors are obsolete since API 31 (Byte/Short), API 33 (Double/Float/Integer/Long/Boolean), and API 34 (Character).
				new {Key = "jlb", Value = (object) new Java.Lang.Byte (10)},
				new {Key = "jlc", Value = (object) new Java.Lang.Character ('d')},
				new {Key = "jld", Value = (object) new Java.Lang.Double (12.01)},
				new {Key = "jlf", Value = (object) new Java.Lang.Float (13.02f)},
				new {Key = "jli", Value = (object) new Java.Lang.Integer (14)},
				new {Key = "jlj", Value = (object) new Java.Lang.Long (15L)},
				new {Key = "jls", Value = (object) new Java.Lang.Short (16)},
				new {Key = "jlz", Value = (object) new Java.Lang.Boolean (true)},
#pragma warning restore CA1422
				new {Key = "jl_", Value = (object) new Java.Lang.String ("JavaString")},
				new {Key = "njo", Value = (object) new NonJavaObject ()},
				new {Key = "jo",  Value = (object) new MyIntent ()},
			};
			Action<object, object, string> compare = (e, a, m) => {
					if (a != null)
						Assert.AreEqual (e.GetType (), a.GetType (), m);
					Assert.IsTrue (object.Equals (e, a), m);
			};

			using (var d = new JavaDictionary<string, object>()) {
				foreach (var e in entries)
					d.Add (e.Key, e.Value);
				foreach (var e in entries) {
					object v;
					Assert.IsTrue (d.TryGetValue (e.Key, out v), "JavaDictionary<string, object>.TryGetValue: " + e.Key);
					compare (e.Value, v, "JavaDictionary<string, object>: " + e.Key);
				}
			}

			using (var d = new JavaDictionary ()) {
				foreach (var e in entries)
					d.Add (e.Key, e.Value);
				foreach (var e in entries) {
					object v = d [e.Key];
					if (v == null && e.Value != null)
						Assert.Fail ("JavaDictionary.this[] returned unexpected value.");
					compare (e.Value, v, "JavaDictionary: " + e.Key);
				}
			}

			using (var l = new JavaList<object> (entries.Select (e => e.Value))) {
				for (int i = 0; i < entries.Length; ++i) {
					compare (entries [i].Value, l [i], "JavaList<object>: " + entries [i].Key);
				}
			}

			using (var l = new JavaList (entries.Select (e => e.Value))) {
				for (int i = 0; i < entries.Length; ++i) {
					compare (entries [i].Value, l [i], "JavaList: " + entries [i].Key);
				}
			}

			do {
				var c = JavaCollection<object>.FromJniHandle (
							JavaCollection<object>.ToLocalJniHandle (entries.Select (e => e.Value).ToArray ()),
							JniHandleOwnership.TransferLocalRef);
				int i = 0;
				foreach (object v in c) {
					compare (entries [i].Value, v, "JavaCollection<object> through lref: " + entries [i].Key);
					i++;
				}
				((IDisposable) c).Dispose ();
			} while (false);

			do {
				var c = JavaCollection.FromJniHandle (
							JavaCollection.ToLocalJniHandle (entries.Select (e => e.Value).ToArray ()),
							JniHandleOwnership.TransferLocalRef);
				int i = 0;
				foreach (object v in c) {
					compare (entries [i].Value, v, "JavaCollection through lref: " + entries [i].Key);
					i++;
				}
				((IDisposable) c).Dispose ();
			} while (false);
		}

		[TestMethod]
		public void NullStringMarshalsAsIntPtrZero ()
		{
			var list = new JavaList<string> ();
			list.Add (null);
			Assert.AreEqual (null, list [0]);
		}

		[TestMethod]
		public void StringElementsConvertNonStringsThroughToString ()
		{
			using (var source = new JavaList ())
			using (var builder = new Java.Lang.StringBuilder ("builder")) {
				source.Add ("string");
				source.Add (builder);
				using (var list = new JavaList<string> (source.Handle, JniHandleOwnership.DoNotTransfer)) {
					int initialLocalReferenceCount = Java.Interop.Runtime.LocalReferenceCount;

					Assert.AreEqual ("string", list [0]);
					Assert.AreEqual ("builder", list [1]);
					Assert.AreEqual (initialLocalReferenceCount, Java.Interop.Runtime.LocalReferenceCount);
				}
			}
		}

		[TestMethod]
		public void MarshalInt23Array ()
		{
			using (var values = new JavaList<int[]>(
						CreateList (new[]{1,2,3}, new[]{4,5,6}, new[]{7,8,9}).Handle,
						JniHandleOwnership.DoNotTransfer)) {
				Assert.AreEqual (3, values.Count);

				Assert.IsTrue (values [0].SequenceEqual (new[]{1, 2, 3}));
				Assert.IsTrue (values [1].SequenceEqual (new[]{4, 5, 6}));
				Assert.IsTrue (values [2].SequenceEqual (new[]{7, 8, 9}));
			}
		}

		[TestMethod]
		public void ValueManagerConvertsJavaListToPrimitiveIList ()
		{
			using (var values = new Java.Util.ArrayList ())
#pragma warning disable CA1422 // Boolean(bool) constructor is obsolete since API 33.
			using (var first = new Java.Lang.Boolean (true))
			using (var second = new Java.Lang.Boolean (false)) {
#pragma warning restore CA1422
				values.Add (first);
				values.Add (second);

				var reference = values.PeerReference;
				var converted = JniEnvironment.Runtime.ValueManager.GetValue<IList<bool>> (ref reference, JniObjectReferenceOptions.Copy);

				Assert.AreSequenceEqual (new [] { true, false }, converted.ToArray ());
			}
		}

		[TestMethod]
		public void FromJniHandle_IListNullableInt32 ()
		{
			using (var source = new JavaList<int?> ()) {
				source.Add (1);
				source.Add (null);
				source.Add (3);

				var converted = Helpers.InvokeJavaConvertFromJniHandle (typeof (IList<int?>), source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					Assert.AreEqual (typeof (JavaList<int?>), converted.GetType ());

					var list = (IList<int?>) converted;
					Assert.AreEqual (3, list.Count);
					Assert.AreEqual ((int?) 1, list [0]);
					Assert.IsNull (list [1]);
					Assert.AreEqual ((int?) 3, list [2]);
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_Boolean () => AssertJavaBox (true, "java/lang/Boolean");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_Byte () => AssertJavaBox ((byte) 0xFF, "java/lang/Byte");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_SByte () => AssertJavaBox ((sbyte) -2, "java/lang/Byte");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_Char () => AssertJavaBox ('c', "java/lang/Character");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_Int16 () => AssertJavaBox ((short) -3, "java/lang/Short");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_Int32 () => AssertJavaBox (int.MinValue, "java/lang/Integer");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_Int64 () => AssertJavaBox (long.MaxValue, "java/lang/Long");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_Single () => AssertJavaBox (1.5f, "java/lang/Float");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_Double () => AssertJavaBox (2.5, "java/lang/Double");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_NullableDouble () => AssertJavaBox<double?> (3.5, "java/lang/Double");

		[TestMethod]
		public void TypedPrimitiveBecomesJavaBox_NullInt32 () => AssertJavaBox<int?> (null, null);

		[TestMethod]
		public void CachedPrimitiveBoxesShareJavaIdentity ()
		{
			AssertCachedJavaBox (true);
			AssertCachedJavaBox ((byte) 255);
			AssertCachedJavaBox ((sbyte) -2);
			AssertCachedJavaBox ('c');
			AssertCachedJavaBox ((short) -3);
			AssertCachedJavaBox (42);
			AssertCachedJavaBox (42L);
			AssertCachedJavaBox<int?> (42);
			AssertCachedJavaBox<object> (42);
		}

		[TestMethod]
		public void UntypedReadOfCachedBoxWithLivePeerReturnsPrimitive ()
		{
			// valueOf () returns the cached box, which this peer keeps surfaced while the value round-trips.
			using var peer = Java.Lang.Integer.ValueOf (42);
			using var list = new Android.Runtime.JavaList ();
			// The object overload; Add (42) binds to Add (Java.Lang.Object), which creates its own box.
			list.Add ((object) 42);
			Assert.AreEqual ((object) 42, list [0]);

			unsafe {
				Assert.AreEqual ((object) 42, JavaConvert.FromJniHandle<object> (peer.Handle, JniHandleOwnership.DoNotTransfer));
				Assert.AreEqual ((object) 42, JavaConvert.FromJniHandle (peer.Handle, JniHandleOwnership.DoNotTransfer));
			}
			GC.KeepAlive (peer);
		}

		static void AssertCachedJavaBox<T> (T value)
		{
			var array = new JniObjectReference (JNIEnv.NewObjectArray (value, value), JniObjectReferenceType.Local);
			JniObjectReference first = default;
			JniObjectReference second = default;
			try {
				first = JniEnvironment.Arrays.GetObjectArrayElement (array, 0);
				second = JniEnvironment.Arrays.GetObjectArrayElement (array, 1);
				Assert.IsTrue (JniEnvironment.Types.IsSameObject (first, second), typeof (T).Name);
			} finally {
				JniObjectReference.Dispose (ref second);
				JniObjectReference.Dispose (ref first);
				JniObjectReference.Dispose (ref array);
			}
		}

		static void AssertJavaBox<
				[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
				T
		> (T value, string javaClass)
		{
			using (var list = new JavaList<T> ())
			using (var boxes = new JavaList<Java.Lang.Object> (list.Handle, JniHandleOwnership.DoNotTransfer)) {
				list.Add (value);
				Assert.AreEqual (value, list [0], typeof (T).Name);
				using (var box = boxes [0])
					Assert.AreEqual (javaClass, box == null ? null : JNIEnv.GetClassNameFromInstance (box.Handle), typeof (T).Name);
			}
		}

		[TestMethod]
		public void ValueManagerConvertsPrimitiveArrayToIList ()
		{
			var reference = new JniObjectReference (JNIEnv.NewArray (new [] { true, false }), JniObjectReferenceType.Local);
			var converted = JniEnvironment.Runtime.ValueManager.GetValue<IList<bool>> (ref reference, JniObjectReferenceOptions.CopyAndDispose);

			Assert.AreSequenceEqual (new [] { true, false }, converted.ToArray ());
		}

		[TestMethod]
		[DataRow (JniObjectReferenceOptions.Copy, true)]
		[DataRow (JniObjectReferenceOptions.CopyAndDispose, false)]
		public void ValueManagerRejectsNonListForPrimitiveIListAndHonorsOwnership (
			JniObjectReferenceOptions options,
			bool remainsValid)
		{
			var reference = new JniObjectReference (JNIEnv.NewString ("not a list"), JniObjectReferenceType.Local);
			try {
				Assert.ThrowsExactly<InvalidCastException> (() =>
					JniEnvironment.Runtime.ValueManager.GetValue<IList<bool>> (ref reference, options));
				Assert.AreEqual (remainsValid, reference.IsValid);
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		[DataRow (JniObjectReferenceOptions.Copy, true)]
		[DataRow (JniObjectReferenceOptions.CopyAndDispose, false)]
		public void ValueManagerRejectsMismatchedPrimitiveAndHonorsOwnership (
			JniObjectReferenceOptions options,
			bool remainsValid)
		{
			// The java.lang.String is not a java.lang.Number, so conversion reads it through a peer and then throws.
			var reference = new JniObjectReference (JNIEnv.NewString ("not a number"), JniObjectReferenceType.Local);
			try {
				Assert.ThrowsExactly<InvalidCastException> (() =>
					JniEnvironment.Runtime.ValueManager.GetValue<int> (ref reference, options));
				Assert.AreEqual (remainsValid, reference.IsValid);
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		public void ValueManagerRejectsMismatchedPrimitiveArrayAndDisposesReference ()
		{
			var reference = new JniObjectReference (JNIEnv.NewArray (new [] { 1, 2 }), JniObjectReferenceType.Local);
			try {
				Assert.ThrowsExactly<InvalidCastException> (() =>
					JniEnvironment.Runtime.ValueManager.GetValue<IList<bool>> (ref reference, JniObjectReferenceOptions.CopyAndDispose));
				Assert.IsFalse (reference.IsValid);
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		[TestCategory ("NativeAOTTrimmable")]
		public void FromJniHandle_ValueTypeDictionariesCoverFullPrimitiveProduct ()
		{
			AssertValueTypeDictionaryConversion<bool, bool> ();
			AssertValueTypeDictionaryConversion<bool, byte> ();
			AssertValueTypeDictionaryConversion<bool, sbyte> ();
			AssertValueTypeDictionaryConversion<bool, char> ();
			AssertValueTypeDictionaryConversion<bool, short> ();
			AssertValueTypeDictionaryConversion<bool, int> ();
			AssertValueTypeDictionaryConversion<bool, long> ();
			AssertValueTypeDictionaryConversion<bool, float> ();
			AssertValueTypeDictionaryConversion<bool, double> ();
			AssertValueTypeDictionaryConversion<bool, bool?> ();
			AssertValueTypeDictionaryConversion<bool, byte?> ();
			AssertValueTypeDictionaryConversion<bool, sbyte?> ();
			AssertValueTypeDictionaryConversion<bool, char?> ();
			AssertValueTypeDictionaryConversion<bool, short?> ();
			AssertValueTypeDictionaryConversion<bool, int?> ();
			AssertValueTypeDictionaryConversion<bool, long?> ();
			AssertValueTypeDictionaryConversion<bool, float?> ();
			AssertValueTypeDictionaryConversion<bool, double?> ();

			AssertValueTypeDictionaryConversion<byte, bool> ();
			AssertValueTypeDictionaryConversion<byte, byte> ();
			AssertValueTypeDictionaryConversion<byte, sbyte> ();
			AssertValueTypeDictionaryConversion<byte, char> ();
			AssertValueTypeDictionaryConversion<byte, short> ();
			AssertValueTypeDictionaryConversion<byte, int> ();
			AssertValueTypeDictionaryConversion<byte, long> ();
			AssertValueTypeDictionaryConversion<byte, float> ();
			AssertValueTypeDictionaryConversion<byte, double> ();
			AssertValueTypeDictionaryConversion<byte, bool?> ();
			AssertValueTypeDictionaryConversion<byte, byte?> ();
			AssertValueTypeDictionaryConversion<byte, sbyte?> ();
			AssertValueTypeDictionaryConversion<byte, char?> ();
			AssertValueTypeDictionaryConversion<byte, short?> ();
			AssertValueTypeDictionaryConversion<byte, int?> ();
			AssertValueTypeDictionaryConversion<byte, long?> ();
			AssertValueTypeDictionaryConversion<byte, float?> ();
			AssertValueTypeDictionaryConversion<byte, double?> ();

			AssertValueTypeDictionaryConversion<sbyte, bool> ();
			AssertValueTypeDictionaryConversion<sbyte, byte> ();
			AssertValueTypeDictionaryConversion<sbyte, sbyte> ();
			AssertValueTypeDictionaryConversion<sbyte, char> ();
			AssertValueTypeDictionaryConversion<sbyte, short> ();
			AssertValueTypeDictionaryConversion<sbyte, int> ();
			AssertValueTypeDictionaryConversion<sbyte, long> ();
			AssertValueTypeDictionaryConversion<sbyte, float> ();
			AssertValueTypeDictionaryConversion<sbyte, double> ();
			AssertValueTypeDictionaryConversion<sbyte, bool?> ();
			AssertValueTypeDictionaryConversion<sbyte, byte?> ();
			AssertValueTypeDictionaryConversion<sbyte, sbyte?> ();
			AssertValueTypeDictionaryConversion<sbyte, char?> ();
			AssertValueTypeDictionaryConversion<sbyte, short?> ();
			AssertValueTypeDictionaryConversion<sbyte, int?> ();
			AssertValueTypeDictionaryConversion<sbyte, long?> ();
			AssertValueTypeDictionaryConversion<sbyte, float?> ();
			AssertValueTypeDictionaryConversion<sbyte, double?> ();

			AssertValueTypeDictionaryConversion<char, bool> ();
			AssertValueTypeDictionaryConversion<char, byte> ();
			AssertValueTypeDictionaryConversion<char, sbyte> ();
			AssertValueTypeDictionaryConversion<char, char> ();
			AssertValueTypeDictionaryConversion<char, short> ();
			AssertValueTypeDictionaryConversion<char, int> ();
			AssertValueTypeDictionaryConversion<char, long> ();
			AssertValueTypeDictionaryConversion<char, float> ();
			AssertValueTypeDictionaryConversion<char, double> ();
			AssertValueTypeDictionaryConversion<char, bool?> ();
			AssertValueTypeDictionaryConversion<char, byte?> ();
			AssertValueTypeDictionaryConversion<char, sbyte?> ();
			AssertValueTypeDictionaryConversion<char, char?> ();
			AssertValueTypeDictionaryConversion<char, short?> ();
			AssertValueTypeDictionaryConversion<char, int?> ();
			AssertValueTypeDictionaryConversion<char, long?> ();
			AssertValueTypeDictionaryConversion<char, float?> ();
			AssertValueTypeDictionaryConversion<char, double?> ();

			AssertValueTypeDictionaryConversion<short, bool> ();
			AssertValueTypeDictionaryConversion<short, byte> ();
			AssertValueTypeDictionaryConversion<short, sbyte> ();
			AssertValueTypeDictionaryConversion<short, char> ();
			AssertValueTypeDictionaryConversion<short, short> ();
			AssertValueTypeDictionaryConversion<short, int> ();
			AssertValueTypeDictionaryConversion<short, long> ();
			AssertValueTypeDictionaryConversion<short, float> ();
			AssertValueTypeDictionaryConversion<short, double> ();
			AssertValueTypeDictionaryConversion<short, bool?> ();
			AssertValueTypeDictionaryConversion<short, byte?> ();
			AssertValueTypeDictionaryConversion<short, sbyte?> ();
			AssertValueTypeDictionaryConversion<short, char?> ();
			AssertValueTypeDictionaryConversion<short, short?> ();
			AssertValueTypeDictionaryConversion<short, int?> ();
			AssertValueTypeDictionaryConversion<short, long?> ();
			AssertValueTypeDictionaryConversion<short, float?> ();
			AssertValueTypeDictionaryConversion<short, double?> ();

			AssertValueTypeDictionaryConversion<int, bool> ();
			AssertValueTypeDictionaryConversion<int, byte> ();
			AssertValueTypeDictionaryConversion<int, sbyte> ();
			AssertValueTypeDictionaryConversion<int, char> ();
			AssertValueTypeDictionaryConversion<int, short> ();
			AssertValueTypeDictionaryConversion<int, int> ();
			AssertValueTypeDictionaryConversion<int, long> ();
			AssertValueTypeDictionaryConversion<int, float> ();
			AssertValueTypeDictionaryConversion<int, double> ();
			AssertValueTypeDictionaryConversion<int, bool?> ();
			AssertValueTypeDictionaryConversion<int, byte?> ();
			AssertValueTypeDictionaryConversion<int, sbyte?> ();
			AssertValueTypeDictionaryConversion<int, char?> ();
			AssertValueTypeDictionaryConversion<int, short?> ();
			AssertValueTypeDictionaryConversion<int, int?> ();
			AssertValueTypeDictionaryConversion<int, long?> ();
			AssertValueTypeDictionaryConversion<int, float?> ();
			AssertValueTypeDictionaryConversion<int, double?> ();

			AssertValueTypeDictionaryConversion<long, bool> ();
			AssertValueTypeDictionaryConversion<long, byte> ();
			AssertValueTypeDictionaryConversion<long, sbyte> ();
			AssertValueTypeDictionaryConversion<long, char> ();
			AssertValueTypeDictionaryConversion<long, short> ();
			AssertValueTypeDictionaryConversion<long, int> ();
			AssertValueTypeDictionaryConversion<long, long> ();
			AssertValueTypeDictionaryConversion<long, float> ();
			AssertValueTypeDictionaryConversion<long, double> ();
			AssertValueTypeDictionaryConversion<long, bool?> ();
			AssertValueTypeDictionaryConversion<long, byte?> ();
			AssertValueTypeDictionaryConversion<long, sbyte?> ();
			AssertValueTypeDictionaryConversion<long, char?> ();
			AssertValueTypeDictionaryConversion<long, short?> ();
			AssertValueTypeDictionaryConversion<long, int?> ();
			AssertValueTypeDictionaryConversion<long, long?> ();
			AssertValueTypeDictionaryConversion<long, float?> ();
			AssertValueTypeDictionaryConversion<long, double?> ();

			AssertValueTypeDictionaryConversion<float, bool> ();
			AssertValueTypeDictionaryConversion<float, byte> ();
			AssertValueTypeDictionaryConversion<float, sbyte> ();
			AssertValueTypeDictionaryConversion<float, char> ();
			AssertValueTypeDictionaryConversion<float, short> ();
			AssertValueTypeDictionaryConversion<float, int> ();
			AssertValueTypeDictionaryConversion<float, long> ();
			AssertValueTypeDictionaryConversion<float, float> ();
			AssertValueTypeDictionaryConversion<float, double> ();
			AssertValueTypeDictionaryConversion<float, bool?> ();
			AssertValueTypeDictionaryConversion<float, byte?> ();
			AssertValueTypeDictionaryConversion<float, sbyte?> ();
			AssertValueTypeDictionaryConversion<float, char?> ();
			AssertValueTypeDictionaryConversion<float, short?> ();
			AssertValueTypeDictionaryConversion<float, int?> ();
			AssertValueTypeDictionaryConversion<float, long?> ();
			AssertValueTypeDictionaryConversion<float, float?> ();
			AssertValueTypeDictionaryConversion<float, double?> ();

			AssertValueTypeDictionaryConversion<double, bool> ();
			AssertValueTypeDictionaryConversion<double, byte> ();
			AssertValueTypeDictionaryConversion<double, sbyte> ();
			AssertValueTypeDictionaryConversion<double, char> ();
			AssertValueTypeDictionaryConversion<double, short> ();
			AssertValueTypeDictionaryConversion<double, int> ();
			AssertValueTypeDictionaryConversion<double, long> ();
			AssertValueTypeDictionaryConversion<double, float> ();
			AssertValueTypeDictionaryConversion<double, double> ();
			AssertValueTypeDictionaryConversion<double, bool?> ();
			AssertValueTypeDictionaryConversion<double, byte?> ();
			AssertValueTypeDictionaryConversion<double, sbyte?> ();
			AssertValueTypeDictionaryConversion<double, char?> ();
			AssertValueTypeDictionaryConversion<double, short?> ();
			AssertValueTypeDictionaryConversion<double, int?> ();
			AssertValueTypeDictionaryConversion<double, long?> ();
			AssertValueTypeDictionaryConversion<double, float?> ();
			AssertValueTypeDictionaryConversion<double, double?> ();

			AssertValueTypeDictionaryConversion<bool?, bool> ();
			AssertValueTypeDictionaryConversion<bool?, byte> ();
			AssertValueTypeDictionaryConversion<bool?, sbyte> ();
			AssertValueTypeDictionaryConversion<bool?, char> ();
			AssertValueTypeDictionaryConversion<bool?, short> ();
			AssertValueTypeDictionaryConversion<bool?, int> ();
			AssertValueTypeDictionaryConversion<bool?, long> ();
			AssertValueTypeDictionaryConversion<bool?, float> ();
			AssertValueTypeDictionaryConversion<bool?, double> ();
			AssertValueTypeDictionaryConversion<bool?, bool?> ();
			AssertValueTypeDictionaryConversion<bool?, byte?> ();
			AssertValueTypeDictionaryConversion<bool?, sbyte?> ();
			AssertValueTypeDictionaryConversion<bool?, char?> ();
			AssertValueTypeDictionaryConversion<bool?, short?> ();
			AssertValueTypeDictionaryConversion<bool?, int?> ();
			AssertValueTypeDictionaryConversion<bool?, long?> ();
			AssertValueTypeDictionaryConversion<bool?, float?> ();
			AssertValueTypeDictionaryConversion<bool?, double?> ();

			AssertValueTypeDictionaryConversion<byte?, bool> ();
			AssertValueTypeDictionaryConversion<byte?, byte> ();
			AssertValueTypeDictionaryConversion<byte?, sbyte> ();
			AssertValueTypeDictionaryConversion<byte?, char> ();
			AssertValueTypeDictionaryConversion<byte?, short> ();
			AssertValueTypeDictionaryConversion<byte?, int> ();
			AssertValueTypeDictionaryConversion<byte?, long> ();
			AssertValueTypeDictionaryConversion<byte?, float> ();
			AssertValueTypeDictionaryConversion<byte?, double> ();
			AssertValueTypeDictionaryConversion<byte?, bool?> ();
			AssertValueTypeDictionaryConversion<byte?, byte?> ();
			AssertValueTypeDictionaryConversion<byte?, sbyte?> ();
			AssertValueTypeDictionaryConversion<byte?, char?> ();
			AssertValueTypeDictionaryConversion<byte?, short?> ();
			AssertValueTypeDictionaryConversion<byte?, int?> ();
			AssertValueTypeDictionaryConversion<byte?, long?> ();
			AssertValueTypeDictionaryConversion<byte?, float?> ();
			AssertValueTypeDictionaryConversion<byte?, double?> ();

			AssertValueTypeDictionaryConversion<sbyte?, bool> ();
			AssertValueTypeDictionaryConversion<sbyte?, byte> ();
			AssertValueTypeDictionaryConversion<sbyte?, sbyte> ();
			AssertValueTypeDictionaryConversion<sbyte?, char> ();
			AssertValueTypeDictionaryConversion<sbyte?, short> ();
			AssertValueTypeDictionaryConversion<sbyte?, int> ();
			AssertValueTypeDictionaryConversion<sbyte?, long> ();
			AssertValueTypeDictionaryConversion<sbyte?, float> ();
			AssertValueTypeDictionaryConversion<sbyte?, double> ();
			AssertValueTypeDictionaryConversion<sbyte?, bool?> ();
			AssertValueTypeDictionaryConversion<sbyte?, byte?> ();
			AssertValueTypeDictionaryConversion<sbyte?, sbyte?> ();
			AssertValueTypeDictionaryConversion<sbyte?, char?> ();
			AssertValueTypeDictionaryConversion<sbyte?, short?> ();
			AssertValueTypeDictionaryConversion<sbyte?, int?> ();
			AssertValueTypeDictionaryConversion<sbyte?, long?> ();
			AssertValueTypeDictionaryConversion<sbyte?, float?> ();
			AssertValueTypeDictionaryConversion<sbyte?, double?> ();

			AssertValueTypeDictionaryConversion<char?, bool> ();
			AssertValueTypeDictionaryConversion<char?, byte> ();
			AssertValueTypeDictionaryConversion<char?, sbyte> ();
			AssertValueTypeDictionaryConversion<char?, char> ();
			AssertValueTypeDictionaryConversion<char?, short> ();
			AssertValueTypeDictionaryConversion<char?, int> ();
			AssertValueTypeDictionaryConversion<char?, long> ();
			AssertValueTypeDictionaryConversion<char?, float> ();
			AssertValueTypeDictionaryConversion<char?, double> ();
			AssertValueTypeDictionaryConversion<char?, bool?> ();
			AssertValueTypeDictionaryConversion<char?, byte?> ();
			AssertValueTypeDictionaryConversion<char?, sbyte?> ();
			AssertValueTypeDictionaryConversion<char?, char?> ();
			AssertValueTypeDictionaryConversion<char?, short?> ();
			AssertValueTypeDictionaryConversion<char?, int?> ();
			AssertValueTypeDictionaryConversion<char?, long?> ();
			AssertValueTypeDictionaryConversion<char?, float?> ();
			AssertValueTypeDictionaryConversion<char?, double?> ();

			AssertValueTypeDictionaryConversion<short?, bool> ();
			AssertValueTypeDictionaryConversion<short?, byte> ();
			AssertValueTypeDictionaryConversion<short?, sbyte> ();
			AssertValueTypeDictionaryConversion<short?, char> ();
			AssertValueTypeDictionaryConversion<short?, short> ();
			AssertValueTypeDictionaryConversion<short?, int> ();
			AssertValueTypeDictionaryConversion<short?, long> ();
			AssertValueTypeDictionaryConversion<short?, float> ();
			AssertValueTypeDictionaryConversion<short?, double> ();
			AssertValueTypeDictionaryConversion<short?, bool?> ();
			AssertValueTypeDictionaryConversion<short?, byte?> ();
			AssertValueTypeDictionaryConversion<short?, sbyte?> ();
			AssertValueTypeDictionaryConversion<short?, char?> ();
			AssertValueTypeDictionaryConversion<short?, short?> ();
			AssertValueTypeDictionaryConversion<short?, int?> ();
			AssertValueTypeDictionaryConversion<short?, long?> ();
			AssertValueTypeDictionaryConversion<short?, float?> ();
			AssertValueTypeDictionaryConversion<short?, double?> ();

			AssertValueTypeDictionaryConversion<int?, bool> ();
			AssertValueTypeDictionaryConversion<int?, byte> ();
			AssertValueTypeDictionaryConversion<int?, sbyte> ();
			AssertValueTypeDictionaryConversion<int?, char> ();
			AssertValueTypeDictionaryConversion<int?, short> ();
			AssertValueTypeDictionaryConversion<int?, int> ();
			AssertValueTypeDictionaryConversion<int?, long> ();
			AssertValueTypeDictionaryConversion<int?, float> ();
			AssertValueTypeDictionaryConversion<int?, double> ();
			AssertValueTypeDictionaryConversion<int?, bool?> ();
			AssertValueTypeDictionaryConversion<int?, byte?> ();
			AssertValueTypeDictionaryConversion<int?, sbyte?> ();
			AssertValueTypeDictionaryConversion<int?, char?> ();
			AssertValueTypeDictionaryConversion<int?, short?> ();
			AssertValueTypeDictionaryConversion<int?, int?> ();
			AssertValueTypeDictionaryConversion<int?, long?> ();
			AssertValueTypeDictionaryConversion<int?, float?> ();
			AssertValueTypeDictionaryConversion<int?, double?> ();

			AssertValueTypeDictionaryConversion<long?, bool> ();
			AssertValueTypeDictionaryConversion<long?, byte> ();
			AssertValueTypeDictionaryConversion<long?, sbyte> ();
			AssertValueTypeDictionaryConversion<long?, char> ();
			AssertValueTypeDictionaryConversion<long?, short> ();
			AssertValueTypeDictionaryConversion<long?, int> ();
			AssertValueTypeDictionaryConversion<long?, long> ();
			AssertValueTypeDictionaryConversion<long?, float> ();
			AssertValueTypeDictionaryConversion<long?, double> ();
			AssertValueTypeDictionaryConversion<long?, bool?> ();
			AssertValueTypeDictionaryConversion<long?, byte?> ();
			AssertValueTypeDictionaryConversion<long?, sbyte?> ();
			AssertValueTypeDictionaryConversion<long?, char?> ();
			AssertValueTypeDictionaryConversion<long?, short?> ();
			AssertValueTypeDictionaryConversion<long?, int?> ();
			AssertValueTypeDictionaryConversion<long?, long?> ();
			AssertValueTypeDictionaryConversion<long?, float?> ();
			AssertValueTypeDictionaryConversion<long?, double?> ();

			AssertValueTypeDictionaryConversion<float?, bool> ();
			AssertValueTypeDictionaryConversion<float?, byte> ();
			AssertValueTypeDictionaryConversion<float?, sbyte> ();
			AssertValueTypeDictionaryConversion<float?, char> ();
			AssertValueTypeDictionaryConversion<float?, short> ();
			AssertValueTypeDictionaryConversion<float?, int> ();
			AssertValueTypeDictionaryConversion<float?, long> ();
			AssertValueTypeDictionaryConversion<float?, float> ();
			AssertValueTypeDictionaryConversion<float?, double> ();
			AssertValueTypeDictionaryConversion<float?, bool?> ();
			AssertValueTypeDictionaryConversion<float?, byte?> ();
			AssertValueTypeDictionaryConversion<float?, sbyte?> ();
			AssertValueTypeDictionaryConversion<float?, char?> ();
			AssertValueTypeDictionaryConversion<float?, short?> ();
			AssertValueTypeDictionaryConversion<float?, int?> ();
			AssertValueTypeDictionaryConversion<float?, long?> ();
			AssertValueTypeDictionaryConversion<float?, float?> ();
			AssertValueTypeDictionaryConversion<float?, double?> ();

			AssertValueTypeDictionaryConversion<double?, bool> ();
			AssertValueTypeDictionaryConversion<double?, byte> ();
			AssertValueTypeDictionaryConversion<double?, sbyte> ();
			AssertValueTypeDictionaryConversion<double?, char> ();
			AssertValueTypeDictionaryConversion<double?, short> ();
			AssertValueTypeDictionaryConversion<double?, int> ();
			AssertValueTypeDictionaryConversion<double?, long> ();
			AssertValueTypeDictionaryConversion<double?, float> ();
			AssertValueTypeDictionaryConversion<double?, double> ();
			AssertValueTypeDictionaryConversion<double?, bool?> ();
			AssertValueTypeDictionaryConversion<double?, byte?> ();
			AssertValueTypeDictionaryConversion<double?, sbyte?> ();
			AssertValueTypeDictionaryConversion<double?, char?> ();
			AssertValueTypeDictionaryConversion<double?, short?> ();
			AssertValueTypeDictionaryConversion<double?, int?> ();
			AssertValueTypeDictionaryConversion<double?, long?> ();
			AssertValueTypeDictionaryConversion<double?, float?> ();
			AssertValueTypeDictionaryConversion<double?, double?> ();
		}

		// Keep the source and expected wrapper type open so NativeAOT must root the
		// JavaDictionary<int?, __Canon> template through ValueTypeFactory's mixed-value exemplar.
		[TestMethod]
		[TestCategory ("NativeAOTTrimmable")]
		public void FromJniHandle_IDictionaryNullableInt32String ()
		{
			using (var source = new JavaDictionary ()) {
				source.Add (1, "one");
				source.Add (null, "null");

				var converted = Helpers.InvokeJavaConvertFromJniHandle (typeof (IDictionary<int?, string>), source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					var convertedType = converted.GetType ();
					Assert.AreEqual (typeof (JavaDictionary<,>), convertedType.GetGenericTypeDefinition ());
					Assert.AreSequenceEqual (new [] { typeof (int?), typeof (string) }, convertedType.GetGenericArguments ());

					var dictionary = (IDictionary<int?, string>) converted;
					Assert.AreEqual ("one", dictionary [1]);
					Assert.AreEqual ("null", dictionary [null]);
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		// Cover conversion and constructor mapping for a reference key and value-type value.
		[TestMethod]
		[TestCategory ("NativeAOTTrimmable")]
		public void FromJniHandle_IDictionaryStringInt32 ()
		{
			using (var source = new JavaDictionary ()) {
				source.Add ("one", 1);
				source.Add ("two", 2);

				var converted = Helpers.InvokeJavaConvertFromJniHandle (typeof (IDictionary<string, int>), source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					var convertedType = converted.GetType ();
					Assert.AreEqual (typeof (JavaDictionary<,>), convertedType.GetGenericTypeDefinition ());
					Assert.AreSequenceEqual (new [] { typeof (string), typeof (int) }, convertedType.GetGenericArguments ());

					var dictionary = (IDictionary<string, int>) converted;
					Assert.AreEqual (1, dictionary ["one"]);
					Assert.AreEqual (2, dictionary ["two"]);
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		// JavaDictionaryTest independently roots the reference-key int template;
		// keep the bool? wrapper open to exercise the mixed-key exemplar instead.
		[TestMethod]
		[TestCategory ("NativeAOTTrimmable")]
		public void FromJniHandle_IDictionaryStringNullableBoolean ()
		{
			using (var source = new JavaDictionary ()) {
				source.Add ("present", true);
				source.Add ("null", null);

				var converted = Helpers.InvokeJavaConvertFromJniHandle (typeof (IDictionary<string, bool?>), source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					var convertedType = converted.GetType ();
					Assert.AreEqual (typeof (JavaDictionary<,>), convertedType.GetGenericTypeDefinition ());
					Assert.AreSequenceEqual (new [] { typeof (string), typeof (bool?) }, convertedType.GetGenericArguments ());

					var dictionary = (IDictionary<string, bool?>) converted;
					Assert.AreEqual ((bool?) true, dictionary ["present"]);
					Assert.IsNull (dictionary ["null"]);
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		// The non-generic source and assertions intentionally avoid referencing
		// JavaDictionary<int, long>, so NativeAOT must root that exact wrapper through
		// the hand-written value-type dictionary universe.
		[TestMethod]
		[TestCategory ("NativeAOTTrimmable")]
		public void FromJniHandle_IDictionaryInt32Int64 ()
		{
			using (var source = new JavaDictionary ()) {
				source.Add (1, 100L);
				source.Add (2, 200L);

				var converted = Helpers.InvokeJavaConvertFromJniHandle (typeof (IDictionary<int, long>), source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					var dictionary = (IDictionary<int, long>) converted;
					Assert.AreEqual (100L, dictionary [1]);
					Assert.AreEqual (200L, dictionary [2]);
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		[TestMethod]
		[TestCategory ("NativeAOTTrimmable")]
		public void FromJniHandle_IDictionaryNullableDoubleNullableBoolean ()
		{
			using (var source = new JavaDictionary ()) {
				source.Add (1.5, true);
				source.Add (null, null);

				var converted = Helpers.InvokeJavaConvertFromJniHandle (typeof (IDictionary<double?, bool?>), source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					var dictionary = (IDictionary<double?, bool?>) converted;
					Assert.AreEqual ((bool?) true, dictionary [1.5]);
					Assert.IsNull (dictionary [null]);
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		[TestMethod]
		[TestCategory ("NativeAOTTrimmable")]
		public void FromJniHandle_JavaDictionaryNullableByteInt16 ()
		{
			using (var source = new JavaDictionary ()) {
				source.Add ((byte) 200, (short) -2);

				var converted = Helpers.InvokeJavaConvertFromJniHandle (typeof (JavaDictionary<byte?, short>), source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					var dictionary = (JavaDictionary<byte?, short>) converted;
					Assert.AreEqual ((short) -2, dictionary [(byte) 200]);
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		// Regression: byte-element collections must stay supported on the trimmable typemap path
		// (ValueTypeFactory maps byte alongside sbyte). byte marshals to java.lang.Byte bitwise, so
		// values above 127 round-trip through the signed Java byte.
		[TestMethod]
		public void FromJniHandle_IListByte ()
		{
			using (var source = new JavaList<byte> ()) {
				source.Add ((byte) 1);
				source.Add ((byte) 200);

				var converted = Helpers.InvokeJavaConvertFromJniHandle (typeof (IList<byte>), source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					Assert.AreEqual (typeof (JavaList<byte>), converted.GetType ());

					var list = (IList<byte>) converted;
					Assert.AreEqual (2, list.Count);
					Assert.AreEqual ((byte) 1, list [0]);
					Assert.AreEqual ((byte) 200, list [1]);
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		// Keep the expected wrapper types open so NativeAOT must construct the closed reference-type
		// wrappers through SafeJavaCollectionFactory's rooted canonical templates.
		[TestMethod]
		[TestCategory ("NativeAOTTrimmable")]
		[DataRow (typeof (IList<string>), typeof (JavaList<>), false)]
		[DataRow (typeof (ICollection<string>), typeof (JavaCollection<>), false)]
		[DataRow (typeof (IDictionary<string, string>), typeof (JavaDictionary<,>), true)]
		public void FromJniHandle_ReferenceArgumentsUseCanonicalTemplate (
			Type targetType, Type expectedWrapperDefinition, bool dictionary)
		{
			Java.Lang.Object source = dictionary ? new JavaDictionary () : new JavaList ();
			using (source) {
				var converted = Helpers.InvokeJavaConvertFromJniHandleForKnownTarget (targetType, source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					var convertedType = converted.GetType ();
					Assert.AreEqual (expectedWrapperDefinition, convertedType.GetGenericTypeDefinition ());
					Assert.AreSequenceEqual (targetType.GetGenericArguments (), convertedType.GetGenericArguments ());
					Assert.IsTrue (targetType.IsInstanceOfType (converted));
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		[TestMethod]
		[DataRow (typeof (IList<DateTime>), false)]
		[DataRow (typeof (ICollection<DateTime>), false)]
		[DataRow (typeof (IDictionary<DateTime, string>), true)]
		[DataRow (typeof (IDictionary<string, DateTime>), true)]
		[DataRow (typeof (IList<UnsupportedValueType>), false)]
		[DataRow (typeof (ICollection<UnsupportedValueType>), false)]
		[DataRow (typeof (IDictionary<UnsupportedValueType, string>), true)]
		[DataRow (typeof (IDictionary<string, UnsupportedValueType>), true)]
		[TestCategory ("NativeAOTTrimmable")]
		public void FromJniHandle_UnsupportedValueTypeUsesRuntimeSpecificPath (
			Type targetType, bool dictionary)
		{
			Java.Lang.Object source = dictionary ? new JavaDictionary () : new JavaList ();
			using (source) {
				var converted = Helpers.InvokeJavaConvertFromJniHandleForKnownTarget (targetType, source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					if (Microsoft.Android.Runtime.RuntimeFeature.UseTypeMapAttributesForJavaDictionaryValueTypeLookups) {
						Assert.AreEqual (dictionary ? typeof (JavaDictionary) : typeof (JavaList), converted.GetType ());
						Assert.IsFalse (targetType.IsInstanceOfType (converted));
					} else {
						Assert.IsTrue (targetType.IsInstanceOfType (converted));
						var targetDefinition = targetType.GetGenericTypeDefinition ();
						var expectedDefinition = dictionary
							? typeof (JavaDictionary<,>)
							: targetDefinition == typeof (ICollection<>) ? typeof (JavaCollection<>) : typeof (JavaList<>);
						Assert.AreEqual (expectedDefinition, converted.GetType ().GetGenericTypeDefinition ());
					}
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}
		}

		readonly struct UnsupportedValueType
		{
		}

		static void AssertValueTypeDictionaryConversion<
			[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
			TKey,
			[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
			TValue> ()
		{
			using (var source = new JavaDictionary ()) {
				Helpers.AssertValueTypeDictionaryConversion<TKey, TValue> (
					source,
					typeof (IDictionary<TKey, TValue>));
				Helpers.AssertValueTypeDictionaryConversion<TKey, TValue> (
					source,
					typeof (JavaDictionary<TKey, TValue>));
			}
		}

		static Java.Util.ArrayList CreateList (params int[][] items)
		{
			var list = new Java.Util.ArrayList ();
			foreach (int[] values in items) {
				using (var v = new Java.Lang.Object (
							JNIEnv.NewArray (values),
							JniHandleOwnership.TransferLocalRef))
					list.Add (v);
			}
			return list;
		}

		static class Helpers
		{
			internal static void AssertValueTypeDictionaryConversion<
				[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
				TKey,
				[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
				TValue> (
				JavaDictionary source,
				[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
				Type targetType)
			{
				var converted = InvokeJavaConvertFromJniHandle (targetType, source.Handle, JniHandleOwnership.DoNotTransfer);
				try {
					Assert.AreEqual (
						typeof (JavaDictionary<TKey, TValue>),
						converted.GetType (),
						$"Unexpected wrapper for '{targetType}'.");
					Assert.IsTrue (
						targetType.IsInstanceOfType (converted),
						$"Converted wrapper is not assignable to '{targetType}'.");
				} finally {
					(converted as IDisposable)?.Dispose ();
				}
			}

			internal static object InvokeJavaConvertFromJniHandleForKnownTarget (Type targetType, IntPtr handle, JniHandleOwnership transfer)
			{
				if (targetType == typeof (IList<string>))
					return InvokeJavaConvertFromJniHandle (typeof (IList<string>), handle, transfer);
				if (targetType == typeof (ICollection<string>))
					return InvokeJavaConvertFromJniHandle (typeof (ICollection<string>), handle, transfer);
				if (targetType == typeof (IDictionary<string, string>))
					return InvokeJavaConvertFromJniHandle (typeof (IDictionary<string, string>), handle, transfer);
				if (targetType == typeof (IList<DateTime>))
					return InvokeJavaConvertFromJniHandle (typeof (IList<DateTime>), handle, transfer);
				if (targetType == typeof (ICollection<DateTime>))
					return InvokeJavaConvertFromJniHandle (typeof (ICollection<DateTime>), handle, transfer);
				if (targetType == typeof (IDictionary<DateTime, string>))
					return InvokeJavaConvertFromJniHandle (typeof (IDictionary<DateTime, string>), handle, transfer);
				if (targetType == typeof (IDictionary<string, DateTime>))
					return InvokeJavaConvertFromJniHandle (typeof (IDictionary<string, DateTime>), handle, transfer);
				if (targetType == typeof (IList<UnsupportedValueType>))
					return InvokeJavaConvertFromJniHandle (typeof (IList<UnsupportedValueType>), handle, transfer);
				if (targetType == typeof (ICollection<UnsupportedValueType>))
					return InvokeJavaConvertFromJniHandle (typeof (ICollection<UnsupportedValueType>), handle, transfer);
				if (targetType == typeof (IDictionary<UnsupportedValueType, string>))
					return InvokeJavaConvertFromJniHandle (typeof (IDictionary<UnsupportedValueType, string>), handle, transfer);
				if (targetType == typeof (IDictionary<string, UnsupportedValueType>))
					return InvokeJavaConvertFromJniHandle (typeof (IDictionary<string, UnsupportedValueType>), handle, transfer);
				throw new ArgumentOutOfRangeException (nameof (targetType), targetType, "Unexpected collection target type.");
			}

			internal static object InvokeJavaConvertFromJniHandle (
				[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
				Type targetType, IntPtr handle, JniHandleOwnership transfer)
			{
				// SAFETY: Each test retains its source wrapper in a using scope and passes DoNotTransfer.
				var value = unsafe (JavaConvert.FromJniHandle (handle, transfer, targetType));
				Assert.IsNotNull (value);
				return value;
			}
		}
	}
}
