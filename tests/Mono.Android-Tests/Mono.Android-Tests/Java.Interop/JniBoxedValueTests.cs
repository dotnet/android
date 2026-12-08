#nullable enable

using System;
using System.Linq;

using Android.Animation;
using Java.Interop;
using Microsoft.Android.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.RuntimeTests;

namespace Java.InteropTests {

	[TestClass]
	[TestCategory ("PeerlessPrimitives")]
	public class JniBoxedValueTests {
		[TestMethod]
		public void UnboxingBooleanDoesNotCreatePeerOrPerValueGlobalReference ()
			=> AssertUnboxed ("java/lang/Boolean", "(Z)V", new JniArgumentValue (true), true);

		[TestMethod]
		public void UnboxingCharacterDoesNotCreatePeerOrPerValueGlobalReference ()
			=> AssertUnboxed ("java/lang/Character", "(C)V", new JniArgumentValue ('\uffff'), '\uffff');

		[TestMethod]
		public void UnboxingSignedByteDoesNotCreatePeerOrPerValueGlobalReference ()
			=> AssertUnboxed ("java/lang/Byte", "(B)V", new JniArgumentValue ((sbyte) -1), (sbyte) -1);

		[TestMethod]
		public void UnboxingUnsignedByteDoesNotCreatePeerOrPerValueGlobalReference ()
			=> AssertUnboxed ("java/lang/Byte", "(B)V", new JniArgumentValue ((sbyte) -1), byte.MaxValue);

		[TestMethod]
		public void UnboxingShortDoesNotCreatePeerOrPerValueGlobalReference ()
			=> AssertUnboxed ("java/lang/Short", "(S)V", new JniArgumentValue (short.MinValue), short.MinValue);

		[TestMethod]
		public void UnboxingIntegerDoesNotCreatePeerOrPerValueGlobalReference ()
			=> AssertUnboxed ("java/lang/Integer", "(I)V", new JniArgumentValue (int.MaxValue), int.MaxValue);

		[TestMethod]
		public void UnboxingLongDoesNotCreatePeerOrPerValueGlobalReference ()
			=> AssertUnboxed ("java/lang/Long", "(J)V", new JniArgumentValue (long.MaxValue), long.MaxValue);

		[TestMethod]
		public void UnboxingSingleDoesNotCreatePeerOrPerValueGlobalReference ()
			=> AssertUnboxed ("java/lang/Float", "(F)V", new JniArgumentValue (1.25f), 1.25f);

		[TestMethod]
		public void UnboxingDoubleDoesNotCreatePeerOrPerValueGlobalReference ()
			=> AssertUnboxed ("java/lang/Double", "(D)V", new JniArgumentValue (double.NaN), double.NaN);

		[TestMethod]
		public void UnboxingFloatAsDoubleUsesNumberMethod ()
			=> AssertUnboxed ("java/lang/Float", "(F)V", new JniArgumentValue (1.25f), 1.25);

		[TestMethod]
		public void UnboxingDoubleAsIntegerUsesNumberMethod ()
			=> AssertUnboxed ("java/lang/Double", "(D)V", new JniArgumentValue (-3.75), -3);

		[TestMethod]
		public void UnboxingIntegerAsByteUsesNumberMethod ()
			=> AssertUnboxed ("java/lang/Integer", "(I)V", new JniArgumentValue (257), (byte) 1);

		static void AssertUnboxed<T> (string className, string signature, JniArgumentValue argument, T expected)
			where T : unmanaged
		{
			using var type = new JniType (className);
			var constructor = type.GetConstructor (signature);
			JniObjectReference reference;
			unsafe {
				// SAFETY: the initialized single argument matches this fixture's constructor descriptor.
				reference = type.NewObject (constructor, &argument);
			}
			try {
				Assert.IsNull (JniEnvironment.Runtime.ValueManager.PeekPeer (reference));
				// Warm class/method caches before observing per-value reference creation.
				Assert.AreEqual<object> (expected, Read<T> (reference));

				using var listener = new ManagedObjectReferenceManagerTests.ReferenceListener (RuntimeEventSource.GlobalReferenceKeyword);
				int localCount = Java.Interop.Runtime.LocalReferenceCount;
				Assert.AreEqual<object> (expected, Read<T> (reference));
				Assert.IsTrue (reference.IsValid, "TryGet*Value must borrow the reference.");
				Assert.AreEqual (localCount, Java.Interop.Runtime.LocalReferenceCount);
				Assert.IsNull (JniEnvironment.Runtime.ValueManager.PeekPeer (reference));
				Assert.IsFalse (listener.GetEvents ().Any (e =>
					e.Id == RuntimeEventSource.GlobalReferenceCreatedEventId && e.ThreadId == Environment.CurrentManagedThreadId),
					"Unboxing must not create even a temporary peer global reference.");
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		public void IncompatibleReferenceReturnsFalseAndKeepsReference ()
		{
			var reference = JniEnvironment.Strings.NewString ("not a boxed primitive");
			try {
				Assert.IsFalse (unsafe (JniBoxedValue.TryGetIntValue (reference, out int value)));
				Assert.AreEqual (0, value);
				Assert.IsFalse (unsafe (JniBoxedValue.TryGetIntValue (default, out _)));
				Assert.IsTrue (reference.IsValid);
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		public void JavaListOfIntReadsBoxedElementsWithoutPeers ()
		{
			using var list = new Android.Runtime.JavaList<int> (new [] { 1, 2, 3 });
			using (var untyped = new Android.Runtime.JavaList (list.Handle, Android.Runtime.JniHandleOwnership.DoNotTransfer))
				untyped.Add (4L);
			Assert.AreEqual (1, list [0]);

			using var listener = new ManagedObjectReferenceManagerTests.ReferenceListener (RuntimeEventSource.GlobalReferenceKeyword);
			var values = Enumerable.Range (0, list.Count).Select (i => list [i]).ToArray ();
			Assert.IsTrue (values.SequenceEqual (new [] { 1, 2, 3, 4 }), string.Join (", ", values));
			Assert.IsFalse (listener.GetEvents ().Any (e =>
				e.Id == RuntimeEventSource.GlobalReferenceCreatedEventId && e.ThreadId == Environment.CurrentManagedThreadId),
				"Reading boxed java.lang.Integer/Long elements must not create peers.");
		}

		[TestMethod]
		public void AnimatedPrimitiveValuesBypassObjectMarshaling ()
		{
			using var floats = ValueAnimator.OfFloat (1.25f, 3.75f);
			using var integers = ValueAnimator.OfInt (42, 100);
			Assert.IsNotNull (floats);
			Assert.IsNotNull (integers);
			floats.CurrentPlayTime = 0;
			integers.CurrentPlayTime = 0;
			Assert.AreEqual (1.25f, floats.GetAnimatedFloatValue ());
			Assert.AreEqual (42, integers.GetAnimatedIntValue ());

			using var listener = new ManagedObjectReferenceManagerTests.ReferenceListener (RuntimeEventSource.GlobalReferenceKeyword);
			for (int i = 0; i < 100; i++) {
				Assert.AreEqual (1.25f, floats.GetAnimatedFloatValue ());
				Assert.AreEqual (42, integers.GetAnimatedIntValue ());
			}
			Assert.IsFalse (listener.GetEvents ().Any (e =>
				e.Id == RuntimeEventSource.GlobalReferenceCreatedEventId && e.ThreadId == Environment.CurrentManagedThreadId));

			// Positive control: the unchanged property still creates a Float peer and emits a gref event.
			using var peer = floats.AnimatedValue;
			Assert.IsInstanceOfType<Java.Lang.Float> (peer);
			Assert.IsTrue (listener.GetEvents ().Any (e =>
				e.Id == RuntimeEventSource.GlobalReferenceCreatedEventId && e.ThreadId == Environment.CurrentManagedThreadId));
		}

		static object Read<T> (JniObjectReference reference)
			where T : unmanaged
		{
			if (typeof (T) == typeof (bool))
				return Unboxed (unsafe (JniBoxedValue.TryGetBooleanValue (reference, out bool v)), v);
			if (typeof (T) == typeof (byte))
				return Unboxed (unsafe (JniBoxedValue.TryGetByteValue (reference, out byte v)), v);
			if (typeof (T) == typeof (sbyte))
				return Unboxed (unsafe (JniBoxedValue.TryGetSByteValue (reference, out sbyte v)), v);
			if (typeof (T) == typeof (char))
				return Unboxed (unsafe (JniBoxedValue.TryGetCharValue (reference, out char v)), v);
			if (typeof (T) == typeof (short))
				return Unboxed (unsafe (JniBoxedValue.TryGetShortValue (reference, out short v)), v);
			if (typeof (T) == typeof (int))
				return Unboxed (unsafe (JniBoxedValue.TryGetIntValue (reference, out int v)), v);
			if (typeof (T) == typeof (long))
				return Unboxed (unsafe (JniBoxedValue.TryGetLongValue (reference, out long v)), v);
			if (typeof (T) == typeof (float))
				return Unboxed (unsafe (JniBoxedValue.TryGetFloatValue (reference, out float v)), v);
			if (typeof (T) == typeof (double))
				return Unboxed (unsafe (JniBoxedValue.TryGetDoubleValue (reference, out double v)), v);
			throw new NotSupportedException ($"No boxed value reader exists for {typeof (T)}.");
		}

		static object Unboxed (bool read, object value)
		{
			Assert.IsTrue (read, "Expected the reference to be readable as the requested primitive.");
			return value;
		}
	}
}
