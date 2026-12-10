using System;

using Java.Interop;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Java.InteropTests
{
	[TestClass]
	public class JavaExceptionTests
	{
		[TestMethod]
		public void StackTrace ()
		{
			void AssertMembers (string message, string stackTraceMember, string stackTrace) {
				var containsMessage = message.Replace ('/', '.');
				Assert.IsTrue (
						containsMessage.IndexOf ("this.type.had.better.not.exist", StringComparison.OrdinalIgnoreCase) >= 0,
						$"Message: {message}");
				Assert.IsTrue (
						// ART
						(stackTrace.IndexOf ("java.lang.ClassNotFoundException: ", StringComparison.Ordinal) >= 0) ||
						// Dalvik, JVM
						(stackTrace.IndexOf ("java.lang.NoClassDefFoundError: this/type/had/better/not/exist", StringComparison.Ordinal) >= 0),
						$"{stackTraceMember}: {stackTrace}");
			}

			try {
				new JniType ("this/type/had/better/not/exist");
			}
			catch (Java.Lang.Throwable e) {
				AssertMembers (e.Message, "Throwable.StackTrace", e.StackTrace);
				e.Dispose ();
			}
			catch (JavaException e) {
				AssertMembers (e.Message, "JavaException.JavaStackTrace", e.JavaStackTrace);
				e.Dispose ();
			}
		}

		[TestMethod]
		public void InnerException ()
		{
			using (var t = new JniType ("java/lang/Throwable")) {
				var outer = CreateThrowable (t, "Outer Exception");
				SetThrowableCause (t, outer, "Inner Exception");
				using (var e = new JavaException (ref outer, JniObjectReferenceOptions.CopyAndDispose)) {
					Assert.IsNotNull (e.InnerException);
					Assert.AreEqual ("Inner Exception", e.InnerException.Message);
					Assert.AreEqual ("Outer Exception", e.Message);
				}
			}
		}

		[TestMethod]
		[TestCategory ("DisposalLifecycle")]
		[DataRow (false)]
		[DataRow (true)]
		public void DisposingOuterKeepsJavaCauseUsable (bool finalize)
		{
			using var type = new JniType ("java/lang/Throwable");
			var reference = CreateThrowable (type, "outer");
			SetThrowableCause (type, reference, "inner");
			var outer = new JavaException (ref reference, JniObjectReferenceOptions.CopyAndDispose);
			using var inner = outer.InnerException as JavaException
				?? throw new InvalidOperationException ("Expected a Java exception cause.");
			try {
				if (finalize)
					JniEnvironment.Runtime.ValueManager.FinalizePeer (outer);
				else
					outer.Dispose ();

				Assert.IsFalse (outer.PeerReference.IsValid);
				Assert.IsTrue (inner.PeerReference.IsValid);
				Assert.IsNotNull (inner.GetJniTypeName ());
			} finally {
				outer.Dispose ();
				GC.SuppressFinalize (outer);
			}
		}

		static JniObjectReference CreateThrowable (JniType type, string message)
		{
			var c = type.GetConstructor ("(Ljava/lang/String;)V");
			var s = JniEnvironment.Strings.NewString (message);
			try {
				// SAFETY: The one-element buffer and live string reference match the constructor signature.
				unsafe {
					var args = stackalloc JniArgumentValue [1];
					args [0] = new JniArgumentValue (s);
					return type.NewObject (c, args);
				}
			} finally {
				JniObjectReference.Dispose (ref s);
			}
		}

		static void SetThrowableCause (JniType type, JniObjectReference outer, string message)
		{
			var cause = CreateThrowable (type, message);
			SetThrowableCause (type, outer, cause);
			JniObjectReference.Dispose (ref cause);
		}

		static void SetThrowableCause (JniType type, JniObjectReference outer, JniObjectReference inner)
		{
			var i = type.GetInstanceMethod ("initCause", "(Ljava/lang/Throwable;)Ljava/lang/Throwable;");
			JniObjectReference l;
			// SAFETY: Both peers are live; the one-element buffer matches initCause's Throwable argument.
			unsafe {
				var a = stackalloc JniArgumentValue [1];
				a [0] = new JniArgumentValue (inner);
				l = JniEnvironment.InstanceMethods.CallObjectMethod (outer, i, a);
			}
			JniObjectReference.Dispose (ref l);
		}

	}
}
