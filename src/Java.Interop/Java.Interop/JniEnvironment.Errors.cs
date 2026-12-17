#nullable enable

using System;
using System.Globalization;

namespace Java.Interop {
	partial class JniEnvironment {

		partial class Exceptions {

			public static void Throw (JniObjectReference toThrow)
			{
				if (!toThrow.IsValid)
					throw new ArgumentException ("The JNI reference must be valid.", nameof (toThrow));

				int r = _Throw (toThrow);
				if (r != 0)
					throw new InvalidOperationException (string.Format (CultureInfo.InvariantCulture, "Could not raise an exception; JNIEnv::Throw() returned {0}.", r));
			}


			public static void ThrowNew (JniObjectReference klass, string message)
			{
				if (!klass.IsValid)
					throw new ArgumentException ("The JNI reference must be valid.", nameof (klass));
				ArgumentNullException.ThrowIfNull (message);

				int r = _ThrowNew (klass, message);
				if (r != 0)
					throw new InvalidOperationException (string.Format (CultureInfo.InvariantCulture, "Could not raise an exception; JNIEnv::ThrowNew() returned {0}.", r));
			}

			public static void Throw (Exception e)
			{
				ArgumentNullException.ThrowIfNull (e);
				Runtime.RaisePendingException (e);
			}
		}
	}
}
