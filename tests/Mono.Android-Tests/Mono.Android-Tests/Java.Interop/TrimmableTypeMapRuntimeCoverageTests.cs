using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Threading;

using Android.Bluetooth;
using Android.Text;
using Android.Runtime;
using Android.Views;

using Java.Interop;

using Microsoft.Android.Runtime;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Java.InteropTests
{
	[TestClass]
	[TestCategory ("TrimmableTypeMapRuntimeCoverage")]
	public class TrimmableTypeMapRuntimeCoverageTests
	{
		[TestMethod]
		public void LegacyConnector_ThrowsWhenInvokedDirectly ()
		{
			var connector = typeof (LegacyConnectorPeer).GetMethod ("GetGetHashCodeHandler", BindingFlags.NonPublic | BindingFlags.Static)
				?? throw new AssertFailedException ("The legacy connector must remain available.");
			var exception = Assert.ThrowsExactly<TargetInvocationException> (() => connector.Invoke (null, null));

			Assert.IsInstanceOfType<NotSupportedException> (exception?.InnerException);
			Assert.Contains ("Trimmable typemaps", exception?.InnerException?.Message);
		}

		[TestMethod]
		public void LegacyConnector_IsBypassedByTrimmableTypeMap ()
		{
			using var peer = new LegacyConnectorPeer ();
			using var klass = peer.Class;
			var method = JNIEnv.GetMethodID (klass.Handle, "hashCode", "()I");

			Assert.AreEqual (42, JNIEnv.CallIntMethod (peer.Handle, method));
		}

		[TestMethod]
		public void RuntimeFeatureSwitchesAreDefinedInMonoAndroid ()
		{
			Assert.AreEqual (typeof (AndroidEnvironment).Assembly, typeof (RuntimeFeature).Assembly);
		}

		[TestMethod]
		public void JavaToManagedCallback_RaisesUnhandledExceptionFromMonoAndroid ()
		{
			using var peer = new TrimmableRuntimeThrowingPeer ();
			using var klass = peer.Class;
			var method = JNIEnv.GetMethodID (klass.Handle, "run", "()V");
			Exception exception = null;
			EventHandler<RaiseThrowableEventArgs> handler = (sender, args) => {
				exception = args.Exception;
				args.Handled = true;
			};

			AndroidEnvironment.UnhandledExceptionRaiser += handler;
			try {
				JNIEnv.CallVoidMethod (peer.Handle, method);
				Assert.IsInstanceOfType<InvalidOperationException> (exception);
				Assert.AreEqual ("Callback failure", exception.Message);
			} finally {
				AndroidEnvironment.UnhandledExceptionRaiser -= handler;
			}
		}

		[TestMethod]
		public void JavaToManagedTextWatcherCallback_MarshalsStringAndPrimitiveParameters ()
		{
			TrimmableRuntimeTextWatcher.Reset ();

			using var watcher = new TrimmableRuntimeTextWatcher ();
			using var klass = watcher.Class;
			using var text = new Java.Lang.String ("managed");

			var method = JNIEnv.GetMethodID (klass.Handle, "onTextChanged", "(Ljava/lang/CharSequence;III)V");
			JNIEnv.CallVoidMethod (
				watcher.Handle,
				method,
				new JValue (text.Handle),
				new JValue (2),
				new JValue (3),
				new JValue (4));

			Assert.AreEqual (1, TrimmableRuntimeTextWatcher.OnTextChangedInvocations);
			Assert.AreEqual ("managed", watcher.TextValue);
			Assert.AreEqual (2, watcher.StartValue);
			Assert.AreEqual (3, watcher.BeforeValue);
			Assert.AreEqual (4, watcher.CountValue);
		}

		[TestMethod]
		public void JavaToManagedClickCallback_MarshalsObjectParameter ()
		{
			TrimmableRuntimeClickListener.Reset ();

			using var listener = new TrimmableRuntimeClickListener ();
			using var klass = listener.Class;
			using var view = new View (Android.App.Application.Context);

			var method = JNIEnv.GetMethodID (klass.Handle, "onClick", "(Landroid/view/View;)V");
			JNIEnv.CallVoidMethod (listener.Handle, method, new JValue (view.Handle));

			Assert.AreEqual (1, TrimmableRuntimeClickListener.OnClickInvocations);
			Assert.AreEqual (view.Handle, listener.ViewHandle);
		}

		[TestMethod]
		public void JavaToManagedLongClickCallback_MarshalsBooleanReturn ()
		{
			TrimmableRuntimeClickListener.Reset ();

			using var listener = new TrimmableRuntimeClickListener ();
			using var klass = listener.Class;
			using var view = new View (Android.App.Application.Context);

			var method = JNIEnv.GetMethodID (klass.Handle, "onLongClick", "(Landroid/view/View;)Z");
			var handled = JNIEnv.CallBooleanMethod (listener.Handle, method, new JValue (view.Handle));

			Assert.IsTrue (handled);
			Assert.AreEqual (1, TrimmableRuntimeClickListener.OnLongClickInvocations);
			Assert.AreEqual (view.Handle, listener.ViewHandle);
		}

		[TestMethod]
		public void JavaToManagedGattCallback_UsesCompatibilityConnector ()
		{
			using var callback = new TrimmableRuntimeLegacyGattCallback ();
			using var klass = callback.Class;
			using var uuid = Java.Util.UUID.RandomUUID ();
			using var service = new BluetoothGattService (uuid, GattServiceType.Primary);
			const GattStatus status = GattStatus.Failure;

			var method = JNIEnv.GetMethodID (klass.Handle, "onServiceAdded", "(ILandroid/bluetooth/BluetoothGattService;)V");
			JNIEnv.CallVoidMethod (callback.Handle, method, new JValue ((int) status), new JValue (service.Handle));

			Assert.AreEqual (1, callback.Invocations);
			Assert.AreEqual (status, callback.Status);
			Assert.AreEqual (service.Handle, callback.ServiceHandle);
		}

		[TestMethod]
		public void JavaToManagedInvocationHandlerCallback_MarshalsObjectArrayParameter ()
		{
			TrimmableRuntimeInvocationHandler.Reset ();

			using var handler = new TrimmableRuntimeInvocationHandler ();
			using var klass = handler.Class;
			using var first = new Java.Lang.String ("first");
			using var second = new Java.Lang.String ("second");
			var args = JNIEnv.NewArray (new Java.Lang.Object [] { first, second });

			try {
				var method = JNIEnv.GetMethodID (klass.Handle, "invoke", "(Ljava/lang/Object;Ljava/lang/reflect/Method;[Ljava/lang/Object;)Ljava/lang/Object;");
				var result = JNIEnv.CallObjectMethod (handler.Handle, method, JValue.Zero, JValue.Zero, new JValue (args));
				JNIEnv.DeleteLocalRef (result);

				Assert.AreEqual (1, TrimmableRuntimeInvocationHandler.InvokeInvocations);
				Assert.AreEqual (2, handler.ArgumentCount);
				Assert.AreEqual ("first", handler.FirstArgument);
				Assert.AreEqual ("second", handler.SecondArgument);
			} finally {
				JNIEnv.DeleteLocalRef (args);
			}
		}

		[TestMethod]
		public void JavaActivatedPeer_DisposeCanAccessThisAndInvokeVirtualMember ()
		{
			TrimmableRuntimeDisposePeer.Reset ();

			using (var peer = CreateFromJava<TrimmableRuntimeDisposePeer> ()) {
				Assert.AreEqual (1, TrimmableRuntimeDisposePeer.ConstructorInvocations);
				peer.Dispose ();
			}

			Assert.AreEqual (1, TrimmableRuntimeDisposePeer.DisposeInvocations);
			Assert.AreEqual (1, TrimmableRuntimeDisposePeer.VirtualInvocationsDuringDispose);
			Assert.AreNotEqual (0, TrimmableRuntimeDisposePeer.DisposeIdentityHashCode);
		}

		[TestMethod]
		public void JavaListAliasGroup_TargetHintSelectsGenericAndNonGenericManagedTypes ()
		{
			var targetTypes = new List<Type> ();
			foreach (var targetType in TrimmableTypeMap.Instance.GetTargetTypes ("java/util/ArrayList")) {
				targetTypes.Add (targetType);
			}
			Assert.IsNotEmpty (targetTypes, "The java/util/ArrayList alias group was not generated.");
			Assert.Contains (typeof (JavaList), targetTypes);
			Assert.Contains (typeof (JavaList<>), targetTypes);
			Assert.IsTrue (TrimmableTypeMap.Instance.TryGetTargetType ("java/util/ArrayList", out var firstTargetType));
			Assert.AreEqual (targetTypes [0], firstTargetType);

			var arrayListClass = JniEnvironment.Types.FindClass ("java/util/ArrayList");
			try {
				var constructor = JNIEnv.GetMethodID (arrayListClass.Handle, "<init>", "()V");
				var genericHandle = JNIEnv.NewObject (arrayListClass.Handle, constructor);
				using (var genericList = Java.Lang.Object.GetObject<JavaList<string>> (genericHandle, JniHandleOwnership.TransferLocalRef)) {
					Assert.IsNotNull (genericList);
					Assert.AreEqual (typeof (JavaList<string>), genericList.GetType ());

					genericList.Add ("alpha");
					Assert.AreEqual ("alpha", genericList [0]);
				}

				var nonGenericHandle = JNIEnv.NewObject (arrayListClass.Handle, constructor);
				using (var nonGenericList = Java.Lang.Object.GetObject<JavaList> (nonGenericHandle, JniHandleOwnership.TransferLocalRef)) {
					Assert.IsNotNull (nonGenericList);
					Assert.AreEqual (typeof (JavaList), nonGenericList.GetType ());

					nonGenericList.Add ("beta");
					Assert.AreEqual ("beta", nonGenericList [0]?.ToString ());
				}
			} finally {
				JniObjectReference.Dispose (ref arrayListClass);
			}
		}

		[TestMethod]
		public void JavaListAliasGroup_ActivatesDerivedGenericType ()
		{
			AssertGenericListAlias<TrimmableDerivedJavaList<string>> ();
			AssertGenericListAlias<TrimmableDerivedJavaList<int>> ();
		}

		[TestMethod]
		public void JavaListSuperclassAlias_ActivatesDerivedGenericType ()
		{
			AssertGenericListAlias<TrimmableDerivedAbstractList<string>> ();
		}

		[TestMethod]
		public void JavaListInterfaceAlias_ActivatesDerivedGenericType ()
		{
			AssertGenericListAlias<TrimmableDerivedListInterface<string>> ();
		}

		[TestMethod]
		public void JavaListAlias_RejectsIncompatibleJavaObject ()
		{
			using var value = new Java.Util.ArrayList ();
			Assert.IsTrue (TrimmableTypeMap.Instance.TryGetJniNameForManagedType (typeof (TrimmableDerivedLinkedList<string>), out var jniName));
			Assert.AreEqual ("java/util/LinkedList", jniName);
			var peer = TrimmableTypeMap.Instance.CreateInstance (value.Handle, typeof (TrimmableDerivedLinkedList<string>));
			try {
				Assert.IsNull (peer);
			} finally {
				peer?.Dispose ();
			}
		}

		[TestMethod]
		public void JavaCreatedHandle_UsesJavaInteropStyleActivationConstructor ()
		{
			TrimmableRuntimeJavaInteropPeer.Reset ();

			var handle = JNIEnv.CreateInstance ("net/dot/android/test/TrimmableRuntimeJavaInteropPeer", "()V");
			using (var peer = Java.Lang.Object.GetObject<TrimmableRuntimeJavaInteropPeer> (handle, JniHandleOwnership.TransferLocalRef)) {
				Assert.IsNotNull (peer);
				Assert.AreEqual (typeof (TrimmableRuntimeJavaInteropPeer), peer.GetType ());
				Assert.AreEqual (1, TrimmableRuntimeJavaInteropPeer.ConstructorInvocations);
				Assert.AreEqual (JniObjectReferenceOptions.CopyAndDoNotRegister, TrimmableRuntimeJavaInteropPeer.Options);
				Assert.IsTrue (peer.PeerReference.IsValid);
			}
		}

		[TestMethod]
		public void NonGenericCollection_CopyTo_ViewArray_UsesTrimmableTypeMapForArrayElementConversion ()
		{
			using (var arrayList = new Java.Util.ArrayList ()) {
				var viewClass = JniEnvironment.Types.FindClass ("android/view/View");
				var viewHandle = IntPtr.Zero;
				try {
					var constructor = JNIEnv.GetMethodID (viewClass.Handle, "<init>", "(Landroid/content/Context;)V");
					viewHandle = JNIEnv.NewObject (viewClass.Handle, constructor, new JValue (Android.App.Application.Context.Handle));
					AddToJavaCollection (arrayList, viewHandle);

					var values = new View [1];
					CopyToJavaCollection (arrayList, values);
					Assert.IsTrue (JNIEnv.IsSameObject (viewHandle, values [0].Handle));
					GC.KeepAlive (values [0]);

					values = new View [1];
					CopyToJavaList (arrayList, values);
					Assert.IsTrue (JNIEnv.IsSameObject (viewHandle, values [0].Handle));
					GC.KeepAlive (values [0]);
				} finally {
					JNIEnv.DeleteLocalRef (viewHandle);
					JniObjectReference.Dispose (ref viewClass);
				}
			}
		}

		[TestMethod]
		public void NonGenericCollection_CopyTo_ObjectArray_PreservesNullElement ()
		{
			using (var arrayList = new Java.Util.ArrayList ()) {
				arrayList.Add (42);
				arrayList.Add (null);

				var values = new object [2];
				CopyToJavaCollection (arrayList, values);
				Assert.AreEqual (42, values [0]);
				Assert.IsNull (values [1]);

				values = new object [2];
				CopyToJavaList (arrayList, values);
				Assert.AreEqual (42, values [0]);
				Assert.IsNull (values [1]);
			}
		}

		[TestMethod]
		public void NonGenericCollection_CopyTo_StringArray_ConvertsJavaString ()
		{
			using (var arrayList = new Java.Util.ArrayList ()) {
				arrayList.Add ("alpha");

				var values = new string [1];
				CopyToJavaCollection (arrayList, values);
				Assert.AreEqual ("alpha", values [0]);

				values = new string [1];
				CopyToJavaList (arrayList, values);
				Assert.AreEqual ("alpha", values [0]);
			}
		}

		[TestMethod]
		public void JavaAnnotation_LongValueOutsideIntRange_UsesJavaLongLiteral ()
		{
			using var peer = new TrimmableRuntimeLongAnnotationPeer ();
			using var peerClass = peer.Class;
			using var annotationType = Java.Lang.Class.ForName ("net.dot.android.test.LongValueAnnotation", false, peerClass.ClassLoader);
			using var annotation = peerClass.GetAnnotation (annotationType)
				?? throw new AssertFailedException ("The generated Java type must have the runtime annotation.");
			var value = JNIEnv.GetMethodID (annotationType.Handle, "value", "()J");

			Assert.AreEqual (long.MaxValue, JNIEnv.CallLongMethod (annotation.Handle, value));
		}

		static void CopyToJavaCollection (Java.Util.ArrayList arrayList, Array values)
		{
			using (var collection = new JavaCollection (arrayList.Handle, JniHandleOwnership.DoNotTransfer)) {
				collection.CopyTo (values, 0);
			}
			GC.KeepAlive (arrayList);
		}

		static void CopyToJavaList (Java.Util.ArrayList arrayList, Array values)
		{
			using (var list = new JavaList (arrayList.Handle, JniHandleOwnership.DoNotTransfer)) {
				list.CopyTo (values, 0);
			}
			GC.KeepAlive (arrayList);
		}

		static void AddToJavaCollection (Java.Util.ArrayList arrayList, IntPtr handle)
		{
			using var klass = arrayList.Class;
			var add = JNIEnv.GetMethodID (klass.Handle, "add", "(Ljava/lang/Object;)Z");
			JNIEnv.CallBooleanMethod (arrayList.Handle, add, new JValue (handle));
			GC.KeepAlive (arrayList);
		}

		static void AssertGenericListAlias<
			[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
			T> ()
			where T : Java.Lang.Object
		{
			var arrayListClass = JniEnvironment.Types.FindClass ("java/util/ArrayList");
			try {
				var constructor = JNIEnv.GetMethodID (arrayListClass.Handle, "<init>", "()V");
				var handle = JNIEnv.NewObject (arrayListClass.Handle, constructor);
				try {
					using var peer = Java.Lang.Object.GetObject<T> (handle, JniHandleOwnership.DoNotTransfer);
					Assert.IsNotNull (peer);
					Assert.AreEqual (typeof (T), peer.GetType ());
				} finally {
					JNIEnv.DeleteLocalRef (handle);
				}
			} finally {
				JniObjectReference.Dispose (ref arrayListClass);
			}
		}

		static T CreateFromJava<
			[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
			T> ()
			where T : Java.Lang.Object
		{
			var instance = JNIEnv.AllocObject (typeof (T));
			// SAFETY: The literal is terminated and the allocated local peer takes no arguments.
			unsafe {
				JNIEnv.FinishCreateInstance (instance, "()V"u8);
			}
			var result = Java.Lang.Object.GetObject<T> (instance, JniHandleOwnership.TransferLocalRef);
			Assert.IsNotNull (result);
			return result;
		}
	}

	[Register ("java/util/ArrayList", DoNotGenerateAcw = true)]
	class TrimmableDerivedJavaList<
		[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
		T> : JavaList<T>
	{
		public TrimmableDerivedJavaList (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer)
		{
		}
	}

	[Register ("java/util/AbstractList", DoNotGenerateAcw = true)]
	class TrimmableDerivedAbstractList<
		[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
		T> : JavaList<T>
	{
		public TrimmableDerivedAbstractList (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer)
		{
		}
	}

	[Register ("java/util/LinkedList", DoNotGenerateAcw = true)]
	class TrimmableDerivedLinkedList<
		[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
		T> : JavaList<T>
	{
		public TrimmableDerivedLinkedList (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer)
		{
		}
	}

	[Register ("java/util/List", DoNotGenerateAcw = true)]
	class TrimmableBaseListInterface<
		[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
		T> : JavaList<T>
	{
		public TrimmableBaseListInterface (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer)
		{
		}
	}

	[Register ("java/util/List", DoNotGenerateAcw = true)]
	class TrimmableDerivedListInterface<
		[DynamicallyAccessedMembers (DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)]
		T> : TrimmableBaseListInterface<T>
	{
		public TrimmableDerivedListInterface (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer)
		{
		}
	}

	[Register ("net/dot/android/test/LegacyConnectorPeer")]
	class LegacyConnectorPeer : Java.Lang.Object
	{
		public LegacyConnectorPeer ()
		{
		}

		[Register ("hashCode", "()I", "GetGetHashCodeHandler")]
		public override int GetHashCode () => 42;

		[Obsolete ("Legacy binding connector fixture.", error: true)]
		static Delegate GetGetHashCodeHandler ()
		{
			return JNINativeWrapper.CreateDelegate (new Func<IntPtr, IntPtr, int> (n_GetHashCode));
		}

		static int n_GetHashCode (IntPtr jnienv, IntPtr nativeThis)
		{
			// SAFETY: JNI supplies the current-thread environment and live receiver for this matching connector.
			return unsafe (JniMarshal.SafeInvokeFunc (jnienv, nativeThis, &InvokeCallback));
		}

		static int InvokeCallback (IntPtr jnienv, IntPtr nativeThis)
		{
			var peer = Java.Lang.Object.GetObject<LegacyConnectorPeer> (jnienv, nativeThis, JniHandleOwnership.DoNotTransfer)
				?? throw new InvalidOperationException ("The legacy callback peer was not found.");
			return peer.GetHashCode ();
		}
	}

	[Register ("net/dot/android/test/TrimmableRuntimeLongAnnotationPeer")]
	[LongValueAnnotation (Value = long.MaxValue)]
	class TrimmableRuntimeLongAnnotationPeer : Java.Lang.Object
	{
	}

	[Annotation ("net.dot.android.test.LongValueAnnotation")]
	[AttributeUsage (AttributeTargets.Class)]
	sealed class LongValueAnnotationAttribute : Attribute
	{
		[Register ("value")]
		public long Value { get; set; }
	}

	[Register ("net/dot/android/test/TrimmableRuntimeThrowingPeer")]
	class TrimmableRuntimeThrowingPeer : Java.Lang.Object, Java.Lang.IRunnable
	{
		[Register ("run", "()V", "n_ThrowCallback:Java.InteropTests.TrimmableRuntimeThrowingPeer, Mono.Android.NET-Tests")]
		public void Run ()
		{
		}

		static void n_ThrowCallback (IntPtr jnienv, IntPtr nativeThis)
		{
			throw new InvalidOperationException ("Callback failure");
		}
	}

	class TrimmableRuntimeTextWatcher : Java.Lang.Object, ITextWatcher
	{
		public static int OnTextChangedInvocations;

		public string TextValue;
		public int StartValue;
		public int BeforeValue;
		public int CountValue;

		public void AfterTextChanged (IEditable s)
		{
		}

		public void BeforeTextChanged (Java.Lang.ICharSequence s, int start, int count, int after)
		{
		}

		public void OnTextChanged (Java.Lang.ICharSequence s, int start, int before, int count)
		{
			OnTextChangedInvocations++;
			TextValue = s?.ToString ();
			StartValue = start;
			BeforeValue = before;
			CountValue = count;
		}

		public static void Reset ()
		{
			OnTextChangedInvocations = 0;
		}
	}

	class TrimmableRuntimeClickListener : Java.Lang.Object, View.IOnClickListener, View.IOnLongClickListener
	{
		public static int OnClickInvocations;
		public static int OnLongClickInvocations;

		public IntPtr ViewHandle;

		public void OnClick (View v)
		{
			OnClickInvocations++;
			ViewHandle = v.Handle;
		}

		public bool OnLongClick (View v)
		{
			OnLongClickInvocations++;
			ViewHandle = v.Handle;
			return true;
		}

		public static void Reset ()
		{
			OnClickInvocations = 0;
			OnLongClickInvocations = 0;
		}
	}

#nullable enable
	class TrimmableRuntimeGattCallback : BluetoothGattServerCallback
	{
		public int Invocations;
		public GattStatus Status;
		public IntPtr ServiceHandle;

		public override void OnServiceAdded (GattStatus status, BluetoothGattService? service)
		{
			Invocations++;
			Status = status;
			ServiceHandle = service?.Handle ?? IntPtr.Zero;
		}
	}

	class TrimmableRuntimeLegacyGattCallback : TrimmableRuntimeGattCallback
	{
		// The legacy connector dispatches to the GattStatus overload.
		[Obsolete]
		public override void OnServiceAdded (ProfileState status, BluetoothGattService service) =>
			throw new InvalidOperationException ("The compatibility connector must call the GattStatus overload.");
	}
#nullable restore

	class TrimmableRuntimeInvocationHandler : Java.Lang.Object, Java.Lang.Reflect.IInvocationHandler
	{
		public static int InvokeInvocations;

		public int ArgumentCount;
		public string FirstArgument;
		public string SecondArgument;

		public Java.Lang.Object Invoke (Java.Lang.Object proxy, Java.Lang.Reflect.Method method, Java.Lang.Object [] args)
		{
			InvokeInvocations++;
			ArgumentCount = args.Length;
			FirstArgument = args [0].ToString ();
			SecondArgument = args [1].ToString ();
			return null;
		}

		public static void Reset ()
		{
			InvokeInvocations = 0;
		}
	}

	[Register ("net/dot/android/test/TrimmableRuntimeDisposePeer")]
	class TrimmableRuntimeDisposePeer : Java.Lang.Object
	{
		public static int ConstructorInvocations;
		public static int DisposeInvocations;
		public static int VirtualInvocationsDuringDispose;
		public static int DisposeIdentityHashCode;

		public TrimmableRuntimeDisposePeer ()
		{
			ConstructorInvocations++;
		}

		protected virtual int GetDisposeIdentityHashCodeCore ()
		{
			VirtualInvocationsDuringDispose++;
			return Java.Lang.JavaSystem.IdentityHashCode (this);
		}

		protected override void Dispose (bool disposing)
		{
			if (disposing && Handle != IntPtr.Zero) {
				DisposeInvocations++;
				DisposeIdentityHashCode = GetDisposeIdentityHashCodeCore ();
			}

			base.Dispose (disposing);
		}

		public static void Reset ()
		{
			ConstructorInvocations = 0;
			DisposeInvocations = 0;
			VirtualInvocationsDuringDispose = 0;
			DisposeIdentityHashCode = 0;
		}
	}

	[Register ("net/dot/android/test/TrimmableRuntimeJavaInteropPeer", DoNotGenerateAcw = true)]
	sealed class TrimmableRuntimeJavaInteropPeer : Java.Lang.Object
	{
		public static int ConstructorInvocations;
		public static int DisposeInvocations;
		public static JniObjectReferenceOptions Options;
		public static volatile Barrier ActivationBarrier;
		public static Action<TrimmableRuntimeJavaInteropPeer> PeerCreated;

		public TrimmableRuntimeJavaInteropPeer (ref JniObjectReference reference, JniObjectReferenceOptions options)
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			// ActivationBarrier deliberately puts two threads inside this constructor
			// at once, so the counter must be updated atomically.
			Interlocked.Increment (ref ConstructorInvocations);
			Options = options;
			Construct (ref reference, options);
			PeerCreated?.Invoke (this);
			var barrier = ActivationBarrier;
			if (barrier != null && !barrier.SignalAndWait (TimeSpan.FromSeconds (10))) {
				throw new TimeoutException ("Timed out waiting for concurrent peer activation.");
			}
		}

		protected override void Dispose (bool disposing)
		{
			if (disposing) {
				Interlocked.Increment (ref DisposeInvocations);
			}
			base.Dispose (disposing);
		}

		public static void Reset ()
		{
			ConstructorInvocations = 0;
			DisposeInvocations = 0;
			Options = JniObjectReferenceOptions.None;
			ActivationBarrier = null;
			PeerCreated = null;
		}
	}
}
