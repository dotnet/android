using System;
using System.IO;
using Java.Interop;

namespace Android.Runtime
{
	public class OutputStreamInvoker : Stream
	{
		public Java.IO.OutputStream BaseOutputStream {get; private set;}

		readonly JavaStreamBuffer javaBuffer = new ();

		// False for C# subclasses of Java.IO.OutputStream, whose Write () overrides must keep being called directly.
		readonly bool isBoundPeer;

		// Subclasses of OutputStreamInvoker may override only Write (byte[], int, int), which Stream.Write (ReadOnlySpan<byte>) calls.
		bool CanWriteSpanToJava => isBoundPeer && GetType () == typeof (OutputStreamInvoker);

		public OutputStreamInvoker (Java.IO.OutputStream stream)
		{
			ArgumentNullException.ThrowIfNull (stream);

			this.BaseOutputStream = stream;
			isBoundPeer = stream.GetType () == stream.JniPeerMembers.ManagedPeerType;
		}

		internal void ReleaseCachedBuffer () => javaBuffer.Dispose ();

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.io.OutputStream.close()` throws an exception, see:
		//
		//     https://developer.android.com/reference/java/io/OutputStream?hl=en#close()
		//
		public override void Close ()
		{
			base.Close ();
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.io.OutputStream.close()` throws an exception, see:
		//
		//     https://developer.android.com/reference/java/io/OutputStream?hl=en#close()
		//
		protected override void Dispose (bool disposing)
		{
			if (disposing && BaseOutputStream != null) {
				ReleaseCachedBuffer ();
				try {
					if (BaseOutputStream.PeerReference.IsValid) {
						BaseOutputStream.Close ();
					}
					BaseOutputStream.Dispose ();
				} catch (Java.IO.IOException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
					throw new IOException (ex.Message, ex);
				}
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.io.OutputStream.flush()` throws an exception, see:
		//
		//     https://developer.android.com/reference/java/io/OutputStream?hl=en#flush()
		//
		public override void Flush ()
		{
			try {
				BaseOutputStream.Flush ();
			} catch (Java.IO.IOException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new IOException (ex.Message, ex);
			}
		}

		public override int Read (byte[] buffer, int offset, int count)
		{
			throw new NotSupportedException ();
		}

		public override long Seek (long offset, SeekOrigin origin)
		{
			throw new NotSupportedException ();
		}

		public override void SetLength (long value)
		{
			throw new NotSupportedException ();
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.io.OutputStream.write(byte[],int,int)` throws an exception, see:
		//
		//     https://developer.android.com/reference/java/io/OutputStream?hl=en#write(byte%5B%5D)
		//
		public override void Write (byte[] buffer, int offset, int count)
		{
			if (isBoundPeer) {
				ValidateBufferArguments (buffer, offset, count);
				WriteCore (new ReadOnlySpan<byte> (buffer, offset, count));
				return;
			}

			try {
				BaseOutputStream.Write (buffer, offset, count);
			} catch (Java.IO.IOException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new IOException (ex.Message, ex);
			}
		}

		public override void Write (ReadOnlySpan<byte> buffer)
		{
			if (!CanWriteSpanToJava) {
				base.Write (buffer);
				return;
			}
			WriteCore (buffer);
		}

		void WriteCore (ReadOnlySpan<byte> buffer)
		{
			try {
				WriteToJava (buffer);
			} catch (Java.IO.IOException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new IOException (ex.Message, ex);
			}
		}

		// The generated `OutputStream.Write (byte[], int, int)` copies the whole managed array to Java and back.
		// Copy only the bytes being written, and don't copy them back.
		void WriteToJava (ReadOnlySpan<byte> buffer)
		{
			var array = javaBuffer.Rent (buffer.Length);
			try {
				unsafe {
					// SAFETY: the rented array holds at least buffer.Length elements and stays live until the
					// finally block; the span is pinned for the copy, and write.([BII)V matches the initialized stack arguments.
					if (!buffer.IsEmpty) {
						fixed (byte* p = buffer)
							JniEnvironment.Arrays.SetByteArrayRegion (array, 0, buffer.Length, (sbyte*) p);
					}
					JniArgumentValue* args = stackalloc JniArgumentValue [3];
					args [0] = new JniArgumentValue (array);
					args [1] = new JniArgumentValue (0);
					args [2] = new JniArgumentValue (buffer.Length);
					BaseOutputStream.JniPeerMembers.InstanceMethods.InvokeVirtualVoidMethod ("write.([BII)V", BaseOutputStream, args);
				}
			} finally {
				javaBuffer.Return (ref array);
			}
		}

		public override bool CanRead { get { return false; } }
		public override bool CanSeek { get { return false; } }
		public override bool CanWrite { get { return true; } }

		public override long Length { get { throw new NotSupportedException (); } }

		public override long Position {
			get { throw new NotSupportedException (); }
			set { throw new NotSupportedException (); }
		}
		
		public static Stream? FromJniHandle (IntPtr handle, JniHandleOwnership transfer)
		{
			return FromNative (handle, transfer);
		}

		internal static Stream? FromNative (IntPtr handle, JniHandleOwnership transfer)
		{
			var inst = Java.Lang.Object.GetObject<Java.IO.OutputStream> (handle, transfer);
			if (inst is null)
				return null;
			return new OutputStreamInvoker (inst);
		}
	}
}
