using System;
using Java.Interop;

namespace Android.Runtime
{
	sealed class JavaStreamBuffer : IDisposable
	{
		// Covers the default Stream.CopyTo request, including ArrayPool rounding.
		internal const int MaxCachedLength = 128 * 1024;

		JavaSByteArray? buffer;
		int capacity;
		bool inUse;
		bool disposed;

		public JniObjectReference Rent (int length)
		{
			if (length <= MaxCachedLength) {
				lock (this) {
					if (!disposed && !inUse) {
						if (buffer is null || capacity < length) {
							var local = JniEnvironment.Arrays.NewByteArray (length);
							try {
								// The wrapper owns the global reference, including finalization if the stream is abandoned.
								var replacement = new JavaSByteArray (ref local, JniObjectReferenceOptions.CopyAndDoNotRegister);
								buffer?.Dispose ();
								buffer = replacement;
								capacity = length;
							} finally {
								JniObjectReference.Dispose (ref local);
							}
						}
						inUse = true;
						return buffer.PeerReference;
					}
				}
			}

			// Don't hold the lock over a Java call: it may block or reenter the invoker.
			return JniEnvironment.Arrays.NewByteArray (length);
		}

		public void Return (ref JniObjectReference reference)
		{
			if (reference.Type != JniObjectReferenceType.Global) {
				JniObjectReference.Dispose (ref reference);
				return;
			}
			lock (this) {
				GC.KeepAlive (buffer);
				inUse = false;
				if (disposed)
					Release ();
			}
		}

		public void Dispose ()
		{
			lock (this) {
				disposed = true;
				if (!inUse)
					Release ();
			}
		}

		void Release ()
		{
			buffer?.Dispose ();
			buffer = null;
		}
	}
}
