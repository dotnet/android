#nullable enable

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

using Android.Runtime;
using Java.Interop;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.RuntimeTests {

	[TestClass]
	public class ExceptionTest {

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void ExceptionProxyLookupPreservesRequestedType (bool generic)
		{
			var expected = new InvalidOperationException ("proxy value");
			using var proxy = JavaProxyThrowable.Create (expected);
			AssertProxyLookup<Java.Lang.Throwable> (proxy, proxy, generic);
			AssertProxyLookup<JavaException> (proxy, proxy, generic);
			AssertProxyLookup<IJavaPeerable> (proxy, proxy, generic);
			AssertProxyLookup<Exception> (proxy, expected, generic);
			AssertProxyLookup<object> (proxy, expected, generic);
		}

		static void AssertProxyLookup<[DynamicallyAccessedMembers (
			DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)] T> (
			Java.Lang.Throwable proxy, object expected, bool generic)
		{
			var reference = proxy.PeerReference.NewLocalRef ();
			try {
				var manager = JniEnvironment.Runtime.ValueManager;
				object? actual = generic
					? manager.GetValue<T> (ref reference, JniObjectReferenceOptions.CopyAndDispose)
					: manager.GetValue (ref reference, JniObjectReferenceOptions.CopyAndDispose, typeof (T));
				Assert.AreSame (expected, actual, $"Lookup as {typeof (T)} should preserve the requested peer/value identity.");
				Assert.IsFalse (reference.IsValid);
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void ExceptionProxyCreateValueReturnsOriginalManagedException (bool generic)
		{
			var expected = new InvalidOperationException ("created proxy value");
			using var proxy = JavaProxyThrowable.Create (expected);
			var reference = proxy.PeerReference.NewLocalRef ();
			try {
				var manager = JniEnvironment.Runtime.ValueManager;
				object? actual = generic
					? manager.CreateValue<Exception> (ref reference, JniObjectReferenceOptions.CopyAndDispose)
					: manager.CreateValue (ref reference, JniObjectReferenceOptions.CopyAndDispose, typeof (Exception));
				Assert.AreSame (expected, actual);
				Assert.IsFalse (reference.IsValid);
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		public void ThrowableArrayLookupPreservesProxyPeer ()
		{
			var expected = new InvalidOperationException ("array proxy value");
			using var proxy = JavaProxyThrowable.Create (expected);
			using var peers = new JavaObjectArray<Java.Lang.Throwable> (1);
			peers [0] = proxy;
			Assert.AreSame (proxy, peers [0]);
		}

		[TestMethod]
		[TestCategory ("JniLocalReferenceAccounting")]
		[DataRow (false)]
		[DataRow (true)]
		public void ManagedExceptionRoundTripPreservesIdentity (bool directThrow)
		{
			var expected = new InvalidOperationException ("original managed exception");
			var reference = GetPendingThrowable (expected, directThrow);
			try {
				Assert.IsTrue (reference.IsValid);
				Assert.AreEqual ("android/runtime/JavaProxyThrowable", JNIEnv.GetClassNameFromInstance (reference.Handle));
				Assert.IsTrue (Java.Interop.Runtime.IsGCUserPeer (reference.Handle));
				Assert.AreSame (expected, JniEnvironment.Runtime.ValueManager.PeekValue (reference));
				var actual = JniEnvironment.Runtime.GetExceptionForThrowable (
					ref reference, JniObjectReferenceOptions.CopyAndDispose);
				Assert.AreSame (expected, actual);
				Assert.IsFalse (reference.IsValid, "The owned local throwable reference should be consumed.");
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		[TestCategory ("JniLocalReferenceAccounting")]
		[DataRow (false)]
		[DataRow (true)]
		public void JavaThrowableRoundTripPreservesIdentity (bool directThrow)
		{
			using var expected = new Java.Lang.IllegalStateException ("original Java exception");
			var reference = GetPendingThrowable (expected, directThrow);
			try {
				Assert.IsTrue (JniEnvironment.Types.IsSameObject (expected.PeerReference, reference));
				Assert.AreSame (expected, JniEnvironment.Runtime.GetExceptionForThrowable (
					ref reference, JniObjectReferenceOptions.CopyAndDispose));
				Assert.IsFalse (reference.IsValid);
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		public void UnregisteredJavaThrowableCreatesAndroidException ()
		{
			using var type = new JniType ("java/lang/IllegalStateException");
			var message = JniEnvironment.Strings.NewString ("unregistered throwable");
			JniObjectReference reference = default;
			try {
				// SAFETY: The one-element stack buffer and live string reference match the constructor.
				unsafe {
					JniArgumentValue* arguments = stackalloc JniArgumentValue [1];
					arguments [0] = new JniArgumentValue (message);
					reference = type.NewObject (type.GetConstructor ("(Ljava/lang/String;)V"), arguments);
				}
				Assert.IsNull (JniEnvironment.Runtime.ValueManager.PeekPeer (reference));
				var actual = JniEnvironment.Runtime.GetExceptionForThrowable (
					ref reference, JniObjectReferenceOptions.CopyAndDispose);
				Assert.IsFalse (reference.IsValid);
				Assert.IsInstanceOfType<Java.Lang.IllegalStateException> (actual);
				if (actual is not Java.Lang.IllegalStateException throwable)
					throw new AssertFailedException ("The Java throwable should use its Android exception binding.");
				using (throwable) {
					Assert.AreEqual ("unregistered throwable", throwable.Message);
				}
			} finally {
				JniObjectReference.Dispose (ref reference);
				JniObjectReference.Dispose (ref message);
			}
		}

		[TestMethod]
		public void InnerExceptionIsNotAProxy ()
		{
			var expected = new InvalidOperationException ("managed cause");
			using var proxy = JavaProxyThrowable.Create (expected);
			using var outer = new Java.Lang.Throwable ("outer exception", proxy);
			var reference = outer.PeerReference.NewLocalRef ();
			try {
				using var actual = new JavaException (ref reference, JniObjectReferenceOptions.CopyAndDispose);
				Assert.AreEqual ("outer exception", actual.Message);
				Assert.AreSame (expected, actual.InnerException);
				using var cause = outer.Cause;
				Assert.IsNotNull (cause);
				if (cause == null)
					throw new AssertFailedException ("The Java cause is missing.");
				var causeReference = cause.PeerReference.NewLocalRef ();
				try {
					Assert.AreSame (expected, JniEnvironment.Runtime.GetExceptionForThrowable (
						ref causeReference, JniObjectReferenceOptions.CopyAndDispose));
				} finally {
					JniObjectReference.Dispose (ref causeReference);
				}
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}

		[TestMethod]
		public void ManagedInnerExceptionIsJavaCause ()
		{
			var expected = new ArgumentException ("managed inner exception");
			using var proxy = JavaProxyThrowable.Create (new InvalidOperationException ("managed outer exception", expected));
			using var cause = proxy.Cause;
			Assert.IsNotNull (cause, "The managed InnerException should be the Java cause.");
			if (cause == null)
				throw new AssertFailedException ("The Java cause is missing.");
			var causeReference = cause.PeerReference.NewLocalRef ();
			try {
				Assert.AreSame (expected, JniEnvironment.Runtime.GetExceptionForThrowable (
					ref causeReference, JniObjectReferenceOptions.CopyAndDispose));
			} finally {
				JniObjectReference.Dispose (ref causeReference);
			}
		}

		[TestMethod]
		public void JavaInnerExceptionIsAttachedAsExistingJavaCause ()
		{
			using var expected = new JavaException ("Java inner exception");
			using var proxy = JavaProxyThrowable.Create (new InvalidOperationException ("managed outer exception", expected));
			using var cause = proxy.Cause;
			Assert.IsNotNull (cause, "The Java InnerException should be the Java cause.");
			if (cause == null)
				throw new AssertFailedException ("The Java cause is missing.");
			var causeReference = cause.PeerReference.NewLocalRef ();
			try {
				Assert.AreSame (expected, JniEnvironment.Runtime.GetExceptionForThrowable (
					ref causeReference, JniObjectReferenceOptions.CopyAndDispose));
			} finally {
				JniObjectReference.Dispose (ref causeReference);
			}
		}

		[TestMethod]
		public void DeepManagedInnerExceptionChainDoesNotOverflow ()
		{
			const int maxCauseDepth = 64;
			const int innerExceptionCount = 8192;
			Exception inner = new InvalidOperationException ("deepest managed inner exception");
			for (int i = 0; i < innerExceptionCount; i++) {
				inner = new InvalidOperationException ("managed inner exception", inner);
			}

			using var proxy = JavaProxyThrowable.Create (inner);
			Java.Lang.Throwable current = proxy;
			bool ownsCurrent = false;
			try {
				for (int i = 0; i < maxCauseDepth; i++) {
					var cause = current.Cause;
					Assert.IsNotNull (cause, "The managed InnerException should be the Java cause.");
					if (cause == null)
						throw new AssertFailedException ("The Java cause is missing.");

					if (ownsCurrent)
						current.Dispose ();
					current = cause;
					ownsCurrent = true;
				}

				using var terminalCause = current.Cause;
				Assert.IsNull (terminalCause, "The Java cause chain should be bounded.");
				Assert.Contains ("remaining managed InnerException chain omitted", current.Message);
			} finally {
				if (ownsCurrent)
					current.Dispose ();
			}
		}

		[TestMethod]
		public void DisposedJavaInnerExceptionIsTranslatedAsManagedCause ()
		{
			var expected = new Java.Lang.Throwable ("disposed Java inner exception");
			var inner = new InvalidOperationException ("managed inner exception", expected);
			expected.Dispose ();

			using var proxy = JavaProxyThrowable.Create (new InvalidOperationException ("managed outer exception", inner));
			using var cause = proxy.Cause;
			Assert.IsNotNull (cause, "The managed InnerException should be the Java cause.");
			if (cause == null)
				throw new AssertFailedException ("The Java cause is missing.");
			using var disposedCause = cause.Cause;
			Assert.IsNotNull (disposedCause, "A disposed Java Throwable should be translated as a managed cause.");
			if (disposedCause == null)
				throw new AssertFailedException ("The disposed Java Throwable was not translated.");
			using var terminalCause = disposedCause.Cause;
			Assert.IsNull (terminalCause, "The translated managed cause should be the end of the Java cause chain.");
			var disposedCauseReference = disposedCause.PeerReference.NewLocalRef ();
			try {
				Assert.AreSame (expected, JniEnvironment.Runtime.GetExceptionForThrowable (
					ref disposedCauseReference, JniObjectReferenceOptions.CopyAndDispose));
			} finally {
				JniObjectReference.Dispose (ref disposedCauseReference);
			}
		}

		static JniObjectReference GetPendingThrowable (Exception exception, bool directThrow)
		{
			try {
				if (directThrow)
					JniEnvironment.Exceptions.Throw (exception);
				else
					JniEnvironment.Runtime.RaisePendingException (exception);
				return JniEnvironment.Exceptions.ExceptionOccurred ();
			} finally {
				JniEnvironment.Exceptions.ExceptionClear ();
			}
		}

		[TestMethod]
		[TestCategory ("NativeAOTIgnore")] // NativeAOT has very limited stack traces
		[RequiresUnreferencedCode ("Tests trimming unsafe features")]
		public void InnerExceptionIsSet ()
		{
			var ex = CreateThrownException ();

			using Java.Lang.Throwable proxy = JavaProxyThrowable.Create (ex);
			using var source = new Java.Lang.Throwable ("detailMessage", proxy);
			using var alias  = new Java.Lang.Throwable (source.Handle, JniHandleOwnership.DoNotTransfer);

			CompareStackTraces (ex, proxy);
			Assert.AreEqual ("detailMessage", alias.Message);
			Assert.AreSame (ex, alias.InnerException);
		}

		[TestMethod]
		public void ManagedExceptionProxyContainsManagedStackTrace ()
		{
			var exception = CreateThrownException ();
			using var proxy = JavaProxyThrowable.Create (exception);
			var frames = proxy.GetStackTrace ();
			try {
				Assert.IsNotNull (frames);
				if (frames == null)
					throw new AssertFailedException ("The proxy stack trace is missing.");
				Assert.IsTrue (frames.Length > 0);
				Assert.Contains (nameof (CreateThrownException), frames [0].MethodName);
				Assert.Contains (nameof (ExceptionTest), frames [0].ClassName);
			} finally {
				if (frames != null) {
					foreach (var frame in frames)
						frame.Dispose ();
				}
			}
		}

		[MethodImpl (MethodImplOptions.NoInlining)]
		static Exception CreateThrownException ()
		{
			try {
				throw new InvalidOperationException ("boo!");
			} catch (Exception exception) {
				return exception;
			}
		}

		[RequiresUnreferencedCode ("Tests trimming unsafe features")]
		void CompareStackTraces (Exception ex, Java.Lang.Throwable throwable)
		{
			var managedTrace = new StackTrace (ex, fNeedFileInfo: true);
			StackFrame[] managedFrames = managedTrace.GetFrames ();
			Java.Lang.StackTraceElement[] javaFrames = throwable.GetStackTrace ();

			// Java
			Assert.IsTrue (javaFrames.Length >= managedFrames.Length,
					$"Java should have at least as many frames as .NET does; java({javaFrames.Length}) < managed({managedFrames.Length})");
			for (int i = 0; i < managedFrames.Length; i++) {
				var mf = managedFrames[i];
				var jf = javaFrames[i];

				// Unknown line locations are -1 on the Java side if they're managed, -2 if they're native
				int managedLine = mf.GetFileLineNumber ();
				if (managedLine == 0) {
					managedLine = mf.HasNativeImage () ? -2 :  -1;
				}

				Console.WriteLine ("# jonp: CompareStackTraces: managedFrame[{0}]: {1}", i, mf);
				Console.WriteLine ("# jonp: CompareStackTraces:    javaFrame[{0}]: {1}", i, jf);
				var managedMethod = mf.GetMethod ();
				var managedDeclaringType = managedMethod?.DeclaringType;
				if (managedMethod != null && managedDeclaringType == null)
					throw new AssertFailedException ($"Frame {i}: managed declaring type is missing");
				var javaMethodName = jf.MethodName;
				if (managedLine > 0) {
					Assert.AreEqual (managedMethod?.Name,                    javaMethodName, $"Frame {i}: method names differ");
				} else {
					string managedMethodName = managedMethod?.Name ?? "";
					if (javaMethodName == null)
						throw new AssertFailedException ($"Frame {i}: Java method name is missing");
					Assert.IsTrue (javaMethodName.StartsWith ($"{managedMethodName} + 0x"),
						$"Frame {i}: method name should start with: '{managedMethodName} + 0x'; was `{javaMethodName}`; ");
				}
				Assert.AreEqual (managedDeclaringType?.FullName,          jf.ClassName,
					$"Frame {i}: class names differ: `{managedDeclaringType?.FullName}` != `{jf.ClassName}`");
				Assert.AreEqual (mf.GetFileName (),                       jf.FileName,
					$"Frame {i}: file names differ: `{mf.GetFileName ()}` != `{jf.FileName}`");
				Assert.AreEqual (managedLine,                             jf.LineNumber,
					$"Frame {i}: line numbers differ: {managedLine} != {jf.LineNumber}");
			}
		}
	}
}
