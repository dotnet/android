using System;

using Android.Runtime;

using NUnit.Framework;

namespace Java.InteropTests
{
	[TestFixture]
	[Category ("DisposedListenerRepro")]
	public class DisposedListenerCallbackTests
	{
		// https://github.com/dotnet/android/issues/13807
		[Test]
		public void DisposedListenerWithoutActivationConstructor_Throws ()
		{
			var listener = new RunnableWithoutActivationConstructor ();
			var e = Assert.Throws<NotSupportedException> (() => CallRunFromJava (listener, "java/lang/Runnable"));
			StringAssert.Contains (nameof (RunnableWithoutActivationConstructor), e?.Message);
		}

		[Test]
		public void DisposedListenerWithConstructableSuperclass_CreatesSuperclassPeer ()
		{
			if (!Microsoft.Android.Runtime.RuntimeFeature.IsCoreClrRuntime || Microsoft.Android.Runtime.RuntimeFeature.TrimmableTypeMap)
				Assert.Ignore ("The reflection-based CoreCLR value manager is required.");

			RunnableWithActivationConstructor.Runs = 0;
			var listener = new RunnableWithoutActivationConstructorWithBase ();
			using var peer = CallRunFromJava (listener, "java/lang/Runnable");
			Assert.IsNotNull (peer);
			Assert.AreEqual (typeof (RunnableWithActivationConstructor), peer?.GetType ());
			Assert.AreEqual (1, RunnableWithActivationConstructor.Runs);
		}

		[Test]
		public void DisposedThreadOverrideWithoutActivationConstructor_Throws ()
		{
			var listener = new ThreadWithoutActivationConstructor ();
			var e = Assert.Throws<NotSupportedException> (() => CallRunFromJava (listener, "java/lang/Thread"));
			StringAssert.Contains (nameof (ThreadWithoutActivationConstructor), e?.Message);
		}

		static Java.Lang.Object? CallRunFromJava (Java.Lang.Object listener, string declaringClass)
		{
			IntPtr runnableClass = JNIEnv.FindClass (declaringClass);
			IntPtr gref = JNIEnv.NewGlobalRef (listener.Handle);
			try {
				IntPtr run = JNIEnv.GetMethodID (runnableClass, "run", "()V");
				listener.Dispose ();
				JNIEnv.CallVoidMethod (gref, run);
				return Java.Lang.Object.GetObject<Java.Lang.Object> (gref, JniHandleOwnership.DoNotTransfer);
			} finally {
				JNIEnv.DeleteGlobalRef (gref);
				JNIEnv.DeleteGlobalRef (runnableClass);
			}
		}
	}

	public class RunnableWithoutActivationConstructor : Java.Lang.Object, Java.Lang.IRunnable
	{
		public void Run ()
		{
		}
	}

	public class RunnableWithActivationConstructor : Java.Lang.Object, Java.Lang.IRunnable
	{
		public static int Runs;

		public void Run () => Runs++;

		public RunnableWithActivationConstructor ()
		{
		}

		protected RunnableWithActivationConstructor (IntPtr handle, JniHandleOwnership transfer)
			: base (handle, transfer)
		{
		}
	}

	public class RunnableWithoutActivationConstructorWithBase : RunnableWithActivationConstructor
	{
	}

	public class ThreadWithoutActivationConstructor : Java.Lang.Thread
	{
		public override void Run ()
		{
		}
	}
}
