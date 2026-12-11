using System;
using System.IO;
using Java.Interop;

namespace Android.Runtime
{
	public class InputStreamInvoker : Stream
	{
		public Java.IO.InputStream BaseInputStream {get; private set;}

		protected Java.Nio.Channels.FileChannel? BaseFileChannel {get; private set;}

		// False for C# subclasses of Java.IO.InputStream, whose Read () overrides must keep being called directly.
		readonly bool isBoundPeer;

		// Subclasses of InputStreamInvoker may override only Read (byte[], int, int), which Stream.Read (Span<byte>) calls.
		bool CanReadSpanFromJava => isBoundPeer && GetType () == typeof (InputStreamInvoker);

		public InputStreamInvoker (Java.IO.InputStream stream)
		{
			ArgumentNullException.ThrowIfNull (stream);

			BaseInputStream = stream;
			isBoundPeer = stream.GetType () == stream.JniPeerMembers.ManagedPeerType;

			Java.IO.FileInputStream? fileStream = stream as Java.IO.FileInputStream;
			if (fileStream != null)
				BaseFileChannel = fileStream.Channel;
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.io.InputStream.close()` throws an exception, see:
		//
		//     https://developer.android.com/reference/java/io/InputStream?hl=en
		//
		protected override void Dispose (bool disposing)
		{
			if (disposing && BaseInputStream != null) {
				try {
					BaseFileChannel = null;
					if (BaseInputStream.PeerReference.IsValid) {
						BaseInputStream.Close ();
					}
					BaseInputStream.Dispose ();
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
		//    `java.io.InputStream.close()` throws an exception, see:
		//
		//     https://developer.android.com/reference/java/io/InputStream?hl=en
		//
		public override void Close ()
		{
			base.Close ();
		}

		public override void Flush ()
		{
			// No need to flush an input stream
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.io.InputStream.read(byte[], int, int)` throws an exception, see:
		//
		//     https://developer.android.com/reference/java/io/InputStream?hl=en#read(byte%5B%5D,%20int,%20int)
		//
		public override int Read (byte[] buffer, int offset, int count)
		{
			if (isBoundPeer) {
				ValidateBufferArguments (buffer, offset, count);
				return ReadCore (buffer.AsSpan (offset, count));
			}

			int res;

			try {
				res = BaseInputStream.Read (buffer, offset, count);
			} catch (Java.IO.IOException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new IOException (ex.Message, ex);
			}

			if (res == -1)
				return 0;
			return res;
		}

		public override int Read (Span<byte> buffer)
		{
			if (!CanReadSpanFromJava)
				return base.Read (buffer);
			return ReadCore (buffer);
		}

		int ReadCore (Span<byte> buffer)
		{
			int res;

			try {
				res = ReadFromJava (buffer);
			} catch (Java.IO.IOException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new IOException (ex.Message, ex);
			}

			if (res == -1)
				return 0;
			return res;
		}

		// The generated `InputStream.Read (byte[], int, int)` copies the whole managed array to Java and back.
		// Read into a Java array of buffer.Length bytes instead, and copy back only the bytes that were read.
		int ReadFromJava (Span<byte> buffer)
		{
			var array = JniEnvironment.Arrays.NewByteArray (buffer.Length);
			try {
				unsafe {
					// SAFETY: read.([BII)I matches the initialized stack arguments, and the local array reference stays live on
					// this thread until the finally block. Java rejects results beyond its buffer.Length-element array, so
					// GetByteArrayRegion copies at most buffer.Length bytes into the pinned span.
					JniArgumentValue* args = stackalloc JniArgumentValue [3];
					args [0] = new JniArgumentValue (array);
					args [1] = new JniArgumentValue (0);
					args [2] = new JniArgumentValue (buffer.Length);
					int read = BaseInputStream.JniPeerMembers.InstanceMethods.InvokeVirtualInt32Method ("read.([BII)I", BaseInputStream, args);
					if (read > 0) {
						fixed (byte* p = buffer)
							JniEnvironment.Arrays.GetByteArrayRegion (array, 0, read, (sbyte*) p);
					}
					return read;
				}
			} finally {
				JniObjectReference.Dispose (ref array);
			}
		}

		public override long Seek (long offset, SeekOrigin origin)
		{
			if (BaseFileChannel == null)
				throw new NotSupportedException ();

			switch (origin) {
			case SeekOrigin.Begin:
				BaseFileChannel.Position (offset);
				break;
			case SeekOrigin.Current:
				BaseFileChannel.Position (BaseFileChannel.Position() + offset);
				break;
			case SeekOrigin.End:
				BaseFileChannel.Position (BaseFileChannel.Size() + offset);
				break;
			}
			return BaseFileChannel.Position ();
		}

		public override void SetLength (long value)
		{
			throw new NotSupportedException ();
		}

		public override void Write (byte[] buffer, int offset, int count)
		{
			throw new NotSupportedException ();
		}

		public override bool CanRead { get { return true; } }
		public override bool CanSeek { get { return (BaseFileChannel != null); } }
		public override bool CanWrite { get { return false; } }

		public override long Length {
			get {
				if (BaseFileChannel != null)
					return BaseFileChannel.Size ();
				else
					throw new NotSupportedException ();
			}
		}

		public override long Position {
			get {
				if (BaseFileChannel != null)
					return BaseFileChannel.Position ();
				else
					throw new NotSupportedException ();
			}
			set {
				if (BaseFileChannel != null)
					BaseFileChannel.Position (value);
				else
					throw new NotSupportedException ();
			}
		}
		
		public static Stream? FromJniHandle (IntPtr handle, JniHandleOwnership transfer)
		{
			var inst = Java.Lang.Object.GetObject<Java.IO.InputStream> (handle, transfer);
			if (inst is null)
				return null;
			return new InputStreamInvoker (inst);
		}
	}
}
