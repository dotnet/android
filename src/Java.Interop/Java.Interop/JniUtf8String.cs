#nullable enable

using System;
using System.Buffers;
using System.Text;

namespace Java.Interop {

	readonly ref struct JniUtf8String {
		internal const int StackBufferSize = 512;

		readonly byte[]? rented;

		internal ReadOnlySpan<byte> Bytes { get; }

		internal JniUtf8String (scoped ReadOnlySpan<char> value, Span<byte> scratch)
		{
			// Match StringToCoTaskMemUTF8: standard UTF-8 with replacement, and an appended NUL.
			int length = checked (Encoding.UTF8.GetByteCount (value) + 1);
			rented = length > scratch.Length ? ArrayPool<byte>.Shared.Rent (length) : null;
			try {
				Span<byte> buffer = rented == null ? scratch : rented;
				int written = Encoding.UTF8.GetBytes (value, buffer.Slice (0, length - 1));
				buffer [written] = 0;
				Bytes = buffer.Slice (0, written + 1);
			} catch {
				Dispose ();
				throw;
			}
		}

		public void Dispose ()
		{
			if (rented != null)
				ArrayPool<byte>.Shared.Return (rented, clearArray: true);
		}
	}
}
