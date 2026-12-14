using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.Views;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Java.LangTests;

namespace Android.RuntimeTests {

	[TestClass]
	public class JnienvArrayMarshaling {

		[TestMethod]
		public void MarshalInt32ArrayArray ()
		{
			var states = new []{
				new[]{1, 2, 3},
				new[]{4, 5, 6},
			};
			var colors = new[]{7, 8};
			var list = new global::Android.Content.Res.ColorStateList (states, colors);
			Assert.AreEqual (7, list.GetColorForState (states [0], Color.Transparent));
			Assert.AreEqual (8, list.GetColorForState (states [1], Color.Transparent));
		}

		[TestMethod]
		public void CopyArray_JavaToSystemByteArray ()
		{
			using (var byteArray = new Java.Lang.Object (JNIEnv.NewArray (new byte[]{1,2,3}), JniHandleOwnership.TransferLocalRef)) {
				var copy = new byte [3];
				JNIEnv.CopyArray (byteArray.Handle, copy, typeof (byte));
				AssertArrays ("CopyArray(Handle, byte[])", copy, (byte) 1, (byte) 2, (byte) 3);
			}
		}

		[TestMethod]
		public void CopyArray_Byte_JavaToGenericArrayT ()
		{
			using (var byteArray = new Java.Lang.Object (JNIEnv.NewArray (new byte[]{1,2,3}), JniHandleOwnership.TransferLocalRef)) {
				var copy = new byte [3];
				JNIEnv.CopyArray<byte> (byteArray.Handle, copy);
				AssertArrays ("CopyArray<byte>(Handle, byte[])", copy, (byte) 1, (byte) 2, (byte) 3);
			}
		}

		[TestMethod]
		public void CopyArray_JavaToSystemArray ()
		{
			using (var byteArray = new Java.Lang.Object (JNIEnv.NewArray (new byte[]{1,2,3}), JniHandleOwnership.TransferLocalRef)) {
				var copy = new byte [3];
				JNIEnv.CopyArray (byteArray.Handle, (Array) copy);
				AssertArrays ("CopyArray(Handle, Array)", copy, (byte) 1, (byte) 2, (byte) 3);
			}
		}

		[TestMethod]
		public void CopyArray_SystemByteArrayToJava ()
		{
			using (var byteArray = new Java.Lang.Object (JNIEnv.NewArray (new byte[]{1,2,3}), JniHandleOwnership.TransferLocalRef)) {
				var orig = new byte[]{ 4, 5, 6 };
				JNIEnv.CopyArray (orig, byteArray.Handle);
				var copy = JNIEnv.GetArray<byte> (byteArray.Handle);
				AssertArrays ("CopyArray(byte[], Handle)", copy, orig);
			}
		}
		
		[TestMethod]
		public void CopyArray_GenericByteArrayToJava ()
		{
			using (var byteArray = new Java.Lang.Object (JNIEnv.NewArray (new byte[]{1,2,3}), JniHandleOwnership.TransferLocalRef)) {
				var orig = new byte[]{ 4, 5, 6 };
				JNIEnv.CopyArray<byte> (orig, byteArray.Handle);
				var copy = JNIEnv.GetArray<byte> (byteArray.Handle);
				AssertArrays ("CopyArray<byte>(byte[], Handle)", copy, orig);
			}
		}

		[TestMethod]
		public void CopyArray_JavaLangStringArrayArrayToSystemStringArrayArray ()
		{
			using (var stringArray = new Java.Lang.Object (JNIEnv.NewArray (new[]{new[]{"a", "b"}, new[]{"c", "d"}}), JniHandleOwnership.TransferLocalRef)) {
				var values = new[]{new string [2], new string [2]};
				JNIEnv.CopyArray (stringArray.Handle, values);
				AssertArrays ("GetArray<string[]>", values, new string[]{"a", "b"}, new string[]{"c", "d"});
			}
		}

		[TestMethod]
		public void CopyArray_JavaLangObjectArrayToJavaLangStringArray ()
		{
			using (var stringArray = new Java.Lang.Object (JNIEnv.NewArray (new[]{"a", "b"}), JniHandleOwnership.TransferLocalRef)) {
				Java.Lang.Object[] values = (Java.Lang.Object[]) JNIEnv.GetArray (stringArray.Handle, JniHandleOwnership.DoNotTransfer, typeof(Java.Lang.Object));
				values [0] = new Java.Lang.String ("c");
				JNIEnv.CopyArray (values, stringArray.Handle);
				Assert.AreEqual ("c", JNIEnv.GetArrayItem<string> (stringArray.Handle, 0));
				Assert.AreEqual ("c", JNIEnv.GetArrayItem<Java.Lang.String> (stringArray.Handle, 0).ToString ());
			}
		}

		[TestMethod]
		public void ByteArrayArray_IsConvertibleTo_JavaLangObjectArray ()
		{
			/*
			 * Yay, Java array covariance allows this:
			 *   byte[][] a = new byte[][]{new byte[]{1,2}};
			 *   Object[] o = a;
			 *   byte[]   c = (byte[]) o [0];
			 */
			IntPtr x = JNIEnv.NewArray<byte[]>(new byte[][]{new byte[]{11, 12}, new byte[]{21, 22}});
			Assert.AreEqual ("[[B", JNIEnv.GetClassNameFromInstance (x));
			var items = JNIEnv.GetArray<Java.Lang.Object>(x);
			JNIEnv.DeleteLocalRef (x);

			Assert.AreEqual (2, items.Length);
			Assert.AreEqual (typeof (Java.Lang.Object), items [0].GetType ());

			var bytes = new byte[2];
			JNIEnv.CopyArray (items [0].Handle, bytes);
			AssertArrays ("CopyArray<byte>", bytes, (byte) 11, (byte) 12);
		}

		[TestMethod]
		public void NewArray_JavaLangString()
		{
			using (var stringArray = new Java.Lang.Object (JNIEnv.NewArray (new[] { new Java.Lang.String ("a"), new Java.Lang.String ("b") }), JniHandleOwnership.TransferLocalRef)) {
				Assert.AreEqual ("[Ljava/lang/String;", JNIEnv.GetClassNameFromInstance (stringArray.Handle));
			}
		}

		[TestMethod]
		public void CopyObjectArray ()
		{
			IntPtr p = JNIEnv.NewObjectArray (new byte[]{1, 2, 3});
			byte[] dest = new byte [3];
			JNIEnv.CopyObjectArray (p, dest);
			AssertArrays ("CopyObjectArray: java->C#", dest, (byte)1, (byte)2, (byte)3);
			dest = new byte[] { 42 };
			JNIEnv.CopyObjectArray (dest, p);
			byte written;
			using (var b = JNIEnv.GetArrayItem<Java.Lang.Byte>(p, 0))
				written = (byte) b.ByteValue ();
			Assert.AreEqual (42, written);
			JNIEnv.DeleteLocalRef (p);
		}

		[TestMethod]
		public void GetArray_Byte ()
		{
			using (var byteArray = new Java.Lang.Object (JNIEnv.NewArray (new byte[]{1,2,3}), JniHandleOwnership.TransferLocalRef)) {
				var copy = JNIEnv.GetArray<byte> (byteArray.Handle);
				AssertArrays ("GetArray<byte>", copy, (byte) 1, (byte) 2, (byte) 3);
			}
		}

		[TestMethod]
		public void GetArray_ByteArrayArray ()
		{
			byte[][] data = new byte[][]{
				new byte[]{11, 12, 13},
				new byte[]{21, 22, 23},
				new byte[]{31, 32, 33},
			};
			using (var byteArrayArray = new Java.Lang.Object (JNIEnv.NewArray (data), JniHandleOwnership.TransferLocalRef)) {
				Assert.AreEqual ("[[B", JNIEnv.GetClassNameFromInstance (byteArrayArray.Handle));
				byte[][] data2 = JNIEnv.GetArray<byte[]> (byteArrayArray.Handle);
				Assert.IsTrue (global::Java.Interop.JniMarshal.RecursiveEquals (data, data2));
				byte[][] data3 = (byte[][]) JNIEnv.GetArray (byteArrayArray.Handle, JniHandleOwnership.DoNotTransfer, typeof (byte[]));
				Assert.IsTrue (global::Java.Interop.JniMarshal.RecursiveEquals (data, data3));
				JNIEnv.CopyArray (data3, byteArrayArray.Handle);
			}
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void NewAndGetArray_SByteJaggedArrays (bool generic)
		{
			AssertArrayRoundTrip (
				new sbyte[]{sbyte.MinValue, -1, 0, sbyte.MaxValue},
				new sbyte[]{1, 2, -2, -3},
				generic);
			AssertArrayRoundTrip (new [] {
				new sbyte[]{sbyte.MinValue, -1},
				new sbyte[]{0, sbyte.MaxValue},
			}, new [] {
				new sbyte[]{1, -2},
				new sbyte[]{3, -4},
			}, generic);
			AssertArrayRoundTrip (new [] {
				new [] {
					new sbyte[]{sbyte.MinValue, -1},
					new sbyte[]{0, sbyte.MaxValue},
				},
				new [] {
					new sbyte[]{sbyte.MaxValue, 0},
					new sbyte[]{-1, sbyte.MinValue},
				},
			}, new [] {
				new [] {
					new sbyte[]{1, -2},
					new sbyte[]{3, -4},
				},
				new [] {
					new sbyte[]{5, -6},
					new sbyte[]{7, -8},
				},
			}, generic);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void NewAndGetArray_ByteJaggedArraysPreserveHighBits (bool generic)
		{
			AssertArrayRoundTrip (
				new byte[]{0, 127, 128, byte.MaxValue},
				new byte[]{1, 126, 129, 254},
				generic);
			AssertArrayRoundTrip (new [] {
				new byte[]{0, 127},
				new byte[]{128, byte.MaxValue},
			}, new [] {
				new byte[]{1, 126},
				new byte[]{129, 254},
			}, generic);
			AssertArrayRoundTrip (new [] {
				new [] {
					new byte[]{0, 127},
					new byte[]{128, byte.MaxValue},
				},
				new [] {
					new byte[]{byte.MaxValue, 128},
					new byte[]{127, 0},
				},
			}, new [] {
				new [] {
					new byte[]{1, 126},
					new byte[]{129, 254},
				},
				new [] {
					new byte[]{253, 130},
					new byte[]{125, 2},
				},
			}, generic);
		}

		static void AssertArrayRoundTrip<T> (T[] created, T[] copied, bool generic)
		{
			int rank = 1;
			Type elementType = typeof (T);
			while (elementType.IsArray) {
				rank++;
				elementType = elementType.GetElementType ();
			}

			IntPtr array = generic ? JNIEnv.NewArray<T> (created) : JNIEnv.NewArray ((Array) created);

			try {
				Assert.AreEqual (new string ('[', rank) + "B", JNIEnv.GetClassNameFromInstance (array));
				Array actual = generic
					? JNIEnv.GetArray<T> (array)
					: JNIEnv.GetArray (array, JniHandleOwnership.DoNotTransfer, typeof (T));
				Assert.IsTrue (global::Java.Interop.JniMarshal.RecursiveEquals (created, actual));

				if (generic)
					JNIEnv.CopyArray<T> (copied, array);
				else
					JNIEnv.CopyArray (copied, typeof (T), array);
				actual = generic
					? JNIEnv.GetArray<T> (array)
					: JNIEnv.GetArray (array, JniHandleOwnership.DoNotTransfer, typeof (T));
				Assert.IsTrue (global::Java.Interop.JniMarshal.RecursiveEquals (copied, actual));
			} finally {
				JNIEnv.DeleteLocalRef (array);
			}
		}

		[TestMethod]
		public void GetArray_JavaLangByteArrayToSystemByteArray ()
		{
			var byteObjectArray = new Java.Lang.Byte[]{
#pragma warning disable CA1422 // Byte(byte) constructor is obsolete since API 31.
				new Java.Lang.Byte (1),
				new Java.Lang.Byte (2),
				new Java.Lang.Byte (3),
#pragma warning restore CA1422
			};
			byte[] byteArray = JNIEnv.GetArray<byte>(byteObjectArray);
			AssertArrays ("GetArray: Java.Lang.Byte[]->byte[]", byteArray, (byte) 1, (byte) 2, (byte) 3);
		}

		[TestMethod]
		public void GetArray_JavaLangStringArrayArrayToSystemStringArrayArray ()
		{
			using (var stringArray = new Java.Lang.Object (JNIEnv.NewArray (new[]{new[]{"a", "b"}, new[]{"c", "d"}}), JniHandleOwnership.TransferLocalRef)) {
				string[][] values = JNIEnv.GetArray<string[]>(stringArray.Handle);
				AssertArrays ("GetArray<string[]>", values, new string[]{"a", "b"}, new string[]{"c", "d"});
			}
		}

		[TestMethod]
		public void GetArray_KeycodeEnum ()
		{
			using (var enumArray = new Java.Lang.Object (JNIEnv.NewArray (new[]{Keycode.A}), JniHandleOwnership.TransferLocalRef)) {
				var copy = JNIEnv.GetArray<Keycode>(enumArray.Handle);
				AssertArrays ("GetArray<Keycode>", copy, Keycode.A);
			}
		}

		[TestMethod]
		public void GetArray_NullableInt32 ()
		{
			var values = new int? [] { 1, null, 3 };
			using (var array = new Java.Lang.Object (JNIEnv.NewArray (values), JniHandleOwnership.TransferLocalRef)) {
				Assert.AreEqual ("[Ljava/lang/Integer;", JNIEnv.GetClassNameFromInstance (array.Handle));

				var copy = JNIEnv.GetArray<int?> (array.Handle);
				AssertArrays ("GetArray<int?>", copy, values);

				Assert.IsNull (JNIEnv.GetArrayItem<int?> (array.Handle, 1));
				JNIEnv.SetArrayItem<int?> (array.Handle, 1, 2);
				Assert.AreEqual ((int?) 2, JNIEnv.GetArrayItem<int?> (array.Handle, 1));
			}
		}

		[TestMethod]
		public void GetArray_NullableByte ()
		{
			var values = new byte? [] { 1, null, 200 };
			using (var array = new Java.Lang.Object (JNIEnv.NewArray (values), JniHandleOwnership.TransferLocalRef)) {
				Assert.AreEqual ("[Ljava/lang/Byte;", JNIEnv.GetClassNameFromInstance (array.Handle));

				var copy = JNIEnv.GetArray<byte?> (array.Handle);
				AssertArrays ("GetArray<byte?>", copy, values);

				Assert.IsNull (JNIEnv.GetArrayItem<byte?> (array.Handle, 1));
				JNIEnv.SetArrayItem<byte?> (array.Handle, 1, 255);
				Assert.AreEqual ((byte?) 255, JNIEnv.GetArrayItem<byte?> (array.Handle, 1));

				var replacement = new byte? [] { 128, 129, null };
				JNIEnv.CopyArray (replacement, array.Handle);
				AssertArrays ("CopyArray<byte?>", JNIEnv.GetArray<byte?> (array.Handle), replacement);
			}
		}

		[TestMethod]
		public void GetArray_NullableByteArrayArray ()
		{
			var values = new [] {
				new byte? [] { 1, null, 200 },
				new byte? [] { 255, 128 },
			};
			using (var array = new Java.Lang.Object (JNIEnv.NewArray (values), JniHandleOwnership.TransferLocalRef)) {
				Assert.AreEqual ("[[Ljava/lang/Byte;", JNIEnv.GetClassNameFromInstance (array.Handle));

				var copy = JNIEnv.GetArray<byte?[]> (array.Handle);
				Assert.AreEqual (values.Length, copy.Length);
				for (int i = 0; i < values.Length; i++) {
					AssertArrays ($"GetArray<byte?[]>[{i}]", copy [i], values [i]);
				}
			}
		}

		[TestMethod]
		public void GetArray_NullableByteArrayArrayArray ()
		{
			var values = new [] {
				new [] {
					new byte? [] { 1, null, 200 },
					new byte? [] { 255, 128 },
				},
				new [] {
					new byte? [] { null, 42 },
				},
			};
			using (var array = new Java.Lang.Object (JNIEnv.NewArray (values), JniHandleOwnership.TransferLocalRef)) {
				Assert.AreEqual ("[[[Ljava/lang/Byte;", JNIEnv.GetClassNameFromInstance (array.Handle));

				var copy = JNIEnv.GetArray<byte?[][]> (array.Handle);
				Assert.AreEqual (values.Length, copy.Length);
				for (int i = 0; i < values.Length; i++) {
					Assert.AreEqual (values [i].Length, copy [i].Length);
					for (int j = 0; j < values [i].Length; j++) {
						AssertArrays ($"GetArray<byte?[][]>[{i}][{j}]", copy [i][j], values [i][j]);
					}
				}
			}
		}

		[TestMethod]
		public void GetArray_JavaLangStringArrayToJavaLangObjectArray ()
		{
			using (var stringArray = new Java.Lang.Object (JNIEnv.NewArray (new[]{"a", "b"}), JniHandleOwnership.TransferLocalRef)) {
				Java.Lang.Object[] values = (Java.Lang.Object[]) JNIEnv.GetArray (stringArray.Handle, JniHandleOwnership.DoNotTransfer, typeof(Java.Lang.Object));
				Assert.AreEqual (2, values.Length);
				Assert.AreEqual (typeof(Java.Lang.String), values [0].GetType ());
				Assert.AreEqual ("a", values [0].ToString ());
				Assert.AreEqual (typeof(Java.Lang.String), values [1].GetType ());
				Assert.AreEqual ("b", values [1].ToString ());
			}
		}

		[TestMethod]
		public void GetArrayItem ()
		{
			using (var byteArray = new Java.Lang.Object (JNIEnv.NewArray (new byte[]{1,2,3}), JniHandleOwnership.TransferLocalRef)) {
				Assert.AreEqual (2, JNIEnv.GetArrayItem<byte> (byteArray.Handle, 1));
				JNIEnv.SetArrayItem (byteArray.Handle, 1, (byte) 42);
				Assert.AreEqual (42, JNIEnv.GetArrayItem<byte> (byteArray.Handle, 1));
			}
		}

		[TestMethod]
		public void GetArrayItem_Int32ArrayArray ()
		{
			IntPtr array = JNIEnv.NewObjectArray (1, Java.Lang.Class.Object);
			Assert.AreEqual ("[Ljava/lang/Object;", JNIEnv.GetClassNameFromInstance (array));
			int[] seq = new int[]{1, 2, 3};
			JNIEnv.SetArrayItem (array, 0, seq);
			int[] oArray = JNIEnv.GetArrayItem<int[]> (array, 0);
			AssertArrays ("GetArrayItem_Int32ArrayArray", seq, oArray);
			JNIEnv.DeleteLocalRef (array);
		}

		[TestMethod]
		public void SetArrayItem ()
		{
			using (var byteArray = new Java.Lang.Object (JNIEnv.NewArray (new byte[]{1,2,3}), JniHandleOwnership.TransferLocalRef)) {
				JNIEnv.SetArrayItem (byteArray.Handle, 1, (byte) 42);

				var copy = new byte [3];
				JNIEnv.CopyArray (byteArray.Handle, copy);
				AssertArrays ("CopyArray<byte>", copy, (byte) 1, (byte) 42, (byte) 3);
			}
		}

		[TestMethod]
		public void SetArrayItem_JavaLangString ()
		{
			using (var stringArray = new Java.Lang.Object (JNIEnv.NewArray (new[]{"a", "b"}), JniHandleOwnership.TransferLocalRef)) {
				using (var v = new Java.Lang.String ("d"))
					JNIEnv.SetArrayItem (stringArray.Handle, 1, v);
				Assert.AreEqual ("d", JNIEnv.GetArrayItem<string> (stringArray.Handle, 1));
			}
		}

		[TestMethod]
		[TestCategory ("JNIObjectArray")]
		public void GetObjectArray ()
		{
			using (var byteArray = new Java.Lang.Object (JNIEnv.NewArray (new byte[]{1,2,3}), JniHandleOwnership.TransferLocalRef)) {
				object[] data = JNIEnv.GetObjectArray (byteArray.Handle, new[]{typeof (byte), typeof (byte), typeof (byte)});
				AssertArrays ("GetObjectArray", data, (object) (byte) 1, (object) (byte) 2, (object) (byte) 3);
			}
			var context = Application.Context;
			using (var objectArray =
					new Java.Lang.Object (
							JNIEnv.NewArray (
								new Java.Lang.Object[]{context, 42L, "string"},
								typeof (Java.Lang.Object)),
						JniHandleOwnership.TransferLocalRef)) {
				object[] values = JNIEnv.GetObjectArray (objectArray.Handle, new[]{typeof(Context), typeof (int)});
				Assert.AreEqual (3, values.Length);
				Assert.AreSame (context, values [0], $"Expected existing Context peer, got {values [0]?.GetType ()}.");
				Assert.IsInstanceOfType<int> (values [1], $"Expected converted Int32, got {values [1]?.GetType ()}: {values [1]}.");
				Assert.AreEqual (42, (int)values [1]);
				Assert.AreEqual ("string", values [2].ToString ());
			}
			// Only an element's own box skips the peer; cross-type conversions keep Convert.ChangeType () rounding.
			using var boxedShort = Java.Lang.Short.ValueOf ((short) -3);
			Assert.IsNotNull (boxedShort);
			using (var boxedArray =
					new Java.Lang.Object (
							JNIEnv.NewArray (
								new Java.Lang.Object[]{1.75f, 1.75f, boxedShort},
								typeof (Java.Lang.Object)),
						JniHandleOwnership.TransferLocalRef)) {
				object[] values = JNIEnv.GetObjectArray (boxedArray.Handle, new[]{typeof (float), typeof (int), typeof (short)});
				Assert.AreEqual (1.75f, (float) values [0]);
				Assert.AreEqual (2, (int) values [1]);
				Assert.AreEqual ((short) -3, (short) values [2]);
			}
			using (var negativeByteArray =
					new Java.Lang.Object (
							JNIEnv.NewArray (new Java.Lang.Object[]{(sbyte) -1}, typeof (Java.Lang.Object)),
						JniHandleOwnership.TransferLocalRef)) {
				Assert.ThrowsExactly<OverflowException> (() => JNIEnv.GetObjectArray (negativeByteArray.Handle, new[]{typeof (byte)}));
			}
		}

		[TestMethod]
		[TestCategory ("JNIObjectArray")]
		public void GetObjectArray_AfterStalePeerLookup ()
		{
			var manager = Java.Interop.JniRuntime.CurrentRuntime.ValueManager;
			IntPtr constructor = JNIEnv.GetMethodID (Java.Lang.Class.Object, "<init>", "()V");
			IntPtr handle = JNIEnv.NewObject (Java.Lang.Class.Object, constructor);
			Java.Lang.Object first = null;
			Java.Lang.Object second = null;
			try {
				var firstReference = new Java.Interop.JniObjectReference (handle);
				if (manager.CreatePeer (ref firstReference, Java.Interop.JniObjectReferenceOptions.Copy, typeof (Java.Lang.Object)) is not Java.Lang.Object firstPeer)
					throw new InvalidOperationException ("Could not create the first Java.Lang.Object peer.");
				first = firstPeer;

				// A concurrent GetPeer() caller can observe the same initial registry miss,
				// then enter CreatePeer() after the first caller has registered its result.
				var staleReference = new Java.Interop.JniObjectReference (handle);
				if (manager.CreatePeer (ref staleReference, Java.Interop.JniObjectReferenceOptions.Copy, typeof (Java.Lang.Object)) is not Java.Lang.Object secondPeer)
					throw new InvalidOperationException ("Could not create the second Java.Lang.Object peer.");
				second = secondPeer;

				Assert.AreNotSame (first, second, "CreatePeer() should create a distinct replaceable peer.");

				using (var objectArray = new Java.Lang.Object (
						JNIEnv.NewArray (new [] { first }, typeof (Java.Lang.Object)),
						JniHandleOwnership.TransferLocalRef)) {
					object[] values = JNIEnv.GetObjectArray (objectArray.Handle, new [] { typeof (Java.Lang.Object) });
					Assert.AreSame (first, values [0],
						"GetObjectArray() should return the first peer which a caller may have cached.");
				}
			} finally {
				second?.Dispose ();
				first?.Dispose ();
				JNIEnv.DeleteLocalRef (handle);
			}
		}

		[TestMethod]
		[TestCategory ("JNIObjectArray")]
		public async Task GetPeer_ConcurrentLookup_ReturnsRegisteredPeer ()
		{
			var manager = Java.Interop.JniRuntime.CurrentRuntime.ValueManager;
			Java.InteropTests.TrimmableRuntimeJavaInteropPeer.Reset ();
			var reference = CreateTrimmableRuntimeJavaInteropPeerReference ();

			Java.InteropTests.TrimmableRuntimeJavaInteropPeer first = null;
			Java.InteropTests.TrimmableRuntimeJavaInteropPeer second = null;
			var createdPeers = new ConcurrentQueue<Java.InteropTests.TrimmableRuntimeJavaInteropPeer> ();
			using var activationBarrier = new Barrier (2);
			Java.InteropTests.TrimmableRuntimeJavaInteropPeer.ActivationBarrier = activationBarrier;
			Java.InteropTests.TrimmableRuntimeJavaInteropPeer.PeerCreated = createdPeers.Enqueue;
			try {
				var firstTask = Task.Factory.StartNew (
					() => manager.GetPeer (reference, typeof (Java.InteropTests.TrimmableRuntimeJavaInteropPeer)),
					CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
				var secondTask = Task.Factory.StartNew (
					() => manager.GetPeer (reference, typeof (Java.InteropTests.TrimmableRuntimeJavaInteropPeer)),
					CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
				var peers = await Task.WhenAll (firstTask, secondTask);
				if (peers [0] is not Java.InteropTests.TrimmableRuntimeJavaInteropPeer firstPeer ||
						peers [1] is not Java.InteropTests.TrimmableRuntimeJavaInteropPeer secondPeer)
					throw new InvalidOperationException ("Could not create concurrent Java.Interop-style peers.");
				first = firstPeer;
				second = secondPeer;

				// CreatePeer() still constructs distinct replaceable peers, but GetPeer()
				// must return the peer which won registration to both callers.
				Assert.AreSame (first, second, "Both GetPeer() callers should receive the registered peer.");
				Assert.IsTrue (first.PeerReference.IsValid, "The returned registered peer must remain usable.");
				Assert.AreEqual (2, Java.InteropTests.TrimmableRuntimeJavaInteropPeer.ConstructorInvocations,
					"Both callers should have raced through peer activation.");
				Assert.AreEqual (1, Java.InteropTests.TrimmableRuntimeJavaInteropPeer.DisposeInvocations,
					"The losing alias should receive its managed disposal callback.");

				var registered = Java.Interop.JniRuntime.CurrentRuntime.ValueManager.PeekPeer (reference);
				Assert.IsNotNull (registered, "One of the racing peers should have won registration.");
				Assert.AreSame (registered, first, "GetPeer() should return the peer which won registration.");
				Assert.AreEqual (2, createdPeers.Count);
				foreach (var peer in createdPeers) {
					Assert.AreEqual (ReferenceEquals (peer, registered), peer.PeerReference.IsValid,
						"Only the returned registered peer should retain a JNI reference.");
				}

				using (var objectArray = new Java.Lang.Object (
						JNIEnv.NewArray (new [] { first }, typeof (Java.Lang.Object)),
						JniHandleOwnership.TransferLocalRef)) {
					object[] values = JNIEnv.GetObjectArray (objectArray.Handle, new [] { typeof (Java.InteropTests.TrimmableRuntimeJavaInteropPeer) });
					Assert.AreSame (registered, values [0],
						"GetObjectArray() should return the peer which won registration.");
				}
			} finally {
				Java.InteropTests.TrimmableRuntimeJavaInteropPeer.ActivationBarrier = null;
				Java.InteropTests.TrimmableRuntimeJavaInteropPeer.PeerCreated = null;
				foreach (var peer in createdPeers)
					peer.Dispose ();
				Java.Interop.JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		[TestCategory ("JNIObjectArray")]
		public async Task GetObjectArray_DuringConcurrentPeerLookup ()
		{
			Java.InteropTests.TrimmableRuntimeJavaInteropPeer.Reset ();
			var reference = CreateTrimmableRuntimeJavaInteropPeerReference ();
			var arrayReference = CreateObjectArrayReference (reference);

			Java.InteropTests.TrimmableRuntimeJavaInteropPeer first = null;
			Java.InteropTests.TrimmableRuntimeJavaInteropPeer second = null;
			var createdPeers = new ConcurrentQueue<Java.InteropTests.TrimmableRuntimeJavaInteropPeer> ();
			using var activationBarrier = new Barrier (2);
			Java.InteropTests.TrimmableRuntimeJavaInteropPeer.ActivationBarrier = activationBarrier;
			// Retain both peers to check that the losing alias is released without waiting for GC.
			Java.InteropTests.TrimmableRuntimeJavaInteropPeer.PeerCreated = createdPeers.Enqueue;
			try {
				var firstTask = Task.Factory.StartNew (
					() => JNIEnv.GetObjectArray (arrayReference.Handle, new [] { typeof (Java.InteropTests.TrimmableRuntimeJavaInteropPeer) }) [0],
					CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
				var secondTask = Task.Factory.StartNew (
					() => JNIEnv.GetObjectArray (arrayReference.Handle, new [] { typeof (Java.InteropTests.TrimmableRuntimeJavaInteropPeer) }) [0],
					CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
				var peers = await Task.WhenAll (firstTask, secondTask);
				if (peers [0] is not Java.InteropTests.TrimmableRuntimeJavaInteropPeer firstPeer ||
						peers [1] is not Java.InteropTests.TrimmableRuntimeJavaInteropPeer secondPeer)
					throw new InvalidOperationException ("Could not convert concurrent Java object array elements.");
				first = firstPeer;
				second = secondPeer;

				// Both callers create peers, but high-level lookup must return the registered
				// peer rather than handing the losing caller an unregistered alias.
				Assert.AreSame (first, second, "Both converting callers should receive the registered peer.");
				Assert.AreEqual (2, Java.InteropTests.TrimmableRuntimeJavaInteropPeer.ConstructorInvocations,
					"Both callers should have raced through peer activation.");
				Assert.AreEqual (1, Java.InteropTests.TrimmableRuntimeJavaInteropPeer.DisposeInvocations,
					"The losing alias should receive its managed disposal callback.");

				// The race must not corrupt the registry: exactly one peer keeps the Java
				// instance's identity. Before the fix the peer created second registered
				// itself before it was marked Replaceable, so it evicted the first.
				var registered = Java.Interop.JniRuntime.CurrentRuntime.ValueManager.PeekPeer (reference);
				Assert.IsNotNull (registered, "One of the racing peers should have won registration.");
				Assert.AreSame (registered, first, "Array marshaling should return the peer which won registration.");
				Assert.AreEqual (2, createdPeers.Count);
				foreach (var peer in createdPeers) {
					Assert.AreEqual (ReferenceEquals (peer, registered), peer.PeerReference.IsValid,
						"Only the returned registered peer should retain a JNI reference.");
				}
			} finally {
				Java.InteropTests.TrimmableRuntimeJavaInteropPeer.ActivationBarrier = null;
				Java.InteropTests.TrimmableRuntimeJavaInteropPeer.PeerCreated = null;
				foreach (var peer in createdPeers)
					peer.Dispose ();
				Java.Interop.JniObjectReference.Dispose (ref arrayReference);
				Java.Interop.JniObjectReference.Dispose (ref reference);
			}
		}

		static Java.Interop.JniObjectReference CreateTrimmableRuntimeJavaInteropPeerReference ()
		{
			using var type = new Java.Interop.JniType ("net/dot/android/test/TrimmableRuntimeJavaInteropPeer");
			var constructor = type.GetConstructor ("()V");
			// SAFETY: constructor belongs to the live type and takes no arguments.
			var localReference = unsafe (type.NewObject (constructor, null));
			var reference = localReference.NewGlobalRef ();
			Java.Interop.JniObjectReference.Dispose (ref localReference);
			return reference;
		}

		static Java.Interop.JniObjectReference CreateObjectArrayReference (Java.Interop.JniObjectReference element)
		{
			var localReference = new Java.Interop.JniObjectReference (
				JNIEnv.NewObjectArray (1, Java.Lang.Class.Object, element.Handle));
			var reference = localReference.NewGlobalRef ();
			Java.Interop.JniObjectReference.Dispose (ref localReference);
			return reference;
		}

		[TestMethod]
		public void NewArray_Int32ArrayArray ()
		{
			IntPtr x = JNIEnv.NewArray<int[]>(new int[][]{new[]{11, 12}, new []{21, 22}});
			string t = JNIEnv.GetClassNameFromInstance (x);
			JNIEnv.DeleteLocalRef (x);
			Assert.AreEqual ("[[I", t);
		}

		[TestMethod]
		public void NewArray_Int32ArrayArray_ArrayOverload ()
		{
			Array array = new int[][]{new[]{11, 12}, new []{21, 22}};
			IntPtr x = JNIEnv.NewArray(array);
			string t = JNIEnv.GetClassNameFromInstance (x);
			JNIEnv.DeleteLocalRef (x);
			Assert.AreEqual ("[[I", t);
		}

		// http://bugzilla.xamarin.com/show_bug.cgi?id=12479
		[TestMethod]
		public void NewArray_Int32ArrayArray_ShouldNotLeak ()
		{
			int[][] array = new int[][]{
				new int[]{1,2,3,4},
				new int[]{5,6,7,8},
			};

			// 600 chosen as LREF table is 512 entries, so if this leaks it should overflow
			for (int i = 0; i < 600; ++i) {
				IntPtr l = JNIEnv.NewArray (array);
				JNIEnv.DeleteLocalRef (l);
			}
		}

		[TestMethod]
		public void NewArray_UseJcwTypeWhenRenamed ()
		{
			IntPtr lref = JNIEnv.NewArray<CreateInstance_OverrideAbsListView_Adapter>(new CreateInstance_OverrideAbsListView_Adapter[0]);
			Assert.AreEqual (
					"[Lcom/xamarin/android/runtimetests/CreateInstance_OverrideAbsListView_Adapter;",
					JNIEnv.GetClassNameFromInstance (lref));
			JNIEnv.DeleteLocalRef (lref);
		}

		[TestMethod]
		public void NewObjectArray_SystemByteArrayToJavaLangByteArray ()
		{
			IntPtr p = JNIEnv.NewObjectArray (new byte[]{1, 2, 3});
			string t = JNIEnv.GetClassNameFromInstance (p);
			JNIEnv.DeleteLocalRef (p);
			Assert.AreEqual ("[Ljava/lang/Byte;", t);
		}

		// http://bugzilla.xamarin.com/show_bug.cgi?id=360
		[TestMethod]
		public void BoundArrayPropertiesHaveSetters ()
		{
			using (var opt = new BitmapFactory.Options ()) {
				opt.InTempStorage = new byte [] {1, 3, 5};
				var inTempStorage = opt.InTempStorage;
				Assert.AreEqual (3, inTempStorage.Count);
				AssertArrays ("BoundArrayPropertiesHaveSetters", inTempStorage, (byte) 1, (byte) 3, (byte) 5);
				global::Xamarin.Android.UnitTests.AndroidTestAssert.DoesNotThrow (() => ((IDisposable)inTempStorage).Dispose ());
			}
		}

		static void AssertArrays<T> (string message, IList<T> actual, params T[] expected)
		{
			Assert.AreEqual (expected.Length, actual.Count, message);
			for (int i = 0; i < expected.Length; ++i)
				Assert.IsTrue (global::Java.Interop.JniMarshal.RecursiveEquals (expected [i], actual [i]), message);
		}
	}
}
