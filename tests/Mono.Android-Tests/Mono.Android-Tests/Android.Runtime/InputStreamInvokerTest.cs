using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Android.Runtime;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Android.RuntimeTests
{
        [TestClass]
        [TestCategory ("StreamInvoker")]
        public class InputStreamInvokerTest
        {
		[TestMethod]
		public void Disposing_Shared_Data_Does_Not_Throw_IOE ()
		{
			var javaInputStream = new Java.IO.ByteArrayInputStream (new byte[]{0x1, 0x2, 0x3, 0x4});
			var invoker = new InputStreamInvoker (javaInputStream);
			javaInputStream.Dispose ();
			invoker.Dispose ();
		}

		[TestMethod]
		public void Read_And_Write_Copy_Only_The_Requested_Range ()
		{
			var javaOutput = new Java.IO.ByteArrayOutputStream ();
			using (var output = new OutputStreamInvoker (javaOutput)) {
				output.Write (new byte [] { 9, 1, 2, 3, 9 }, 1, 3);
				output.Write (new byte [] { 4 }.AsSpan ());
				Assert.AreEqual ("1,2,3,4", string.Join (",", javaOutput.ToByteArray () ?? []));
			}

			var buffer = new byte [] { 9, 9, 9, 9, 9, 9, 9 };
			using (var input = new InputStreamInvoker (new Java.IO.ByteArrayInputStream (new byte [] { 1, 2, 3, 4, 5 }))) {
				Assert.AreEqual (1, input.Read (buffer.AsSpan (1, 1)));
				Assert.AreEqual (2, input.Read (buffer, 2, 2));
				Assert.AreEqual (1, input.Read (buffer.AsSpan (4, 1)));
				// Only one byte remains; the rest of the requested range must keep its contents.
				Assert.AreEqual (1, input.Read (buffer, 5, 2));
				Assert.AreEqual (0, input.Read (buffer.AsSpan (6, 1)));
			}
			Assert.AreEqual ("9,1,2,3,4,5,9", string.Join (",", buffer));
		}

		[TestMethod]
		public async Task Close_Does_Not_Wait_For_InFlight_Read ()
		{
			using var readCanFinish = new ManualResetEventSlim ();
			using var stream = new BlockingReadStream (readCanFinish);
			// Use a bound Java stream so the read goes through the JNI buffer path.
			using var invoker = new InputStreamInvoker (new Java.IO.DataInputStream (stream));
			var timeout = TimeSpan.FromSeconds (10);
			var buffer = new byte [1];
			var read = Task.Run (() => invoker.Read (buffer.AsSpan ()));
			int result;
			try {
				await stream.ReadStarted.Task.WaitAsync (timeout);
				await Task.Run (invoker.Close).WaitAsync (timeout);
			} finally {
				readCanFinish.Set ();
				result = await read.WaitAsync (timeout);
			}
			Assert.AreEqual (1, result);
			Assert.AreEqual ((byte) 42, buffer [0]);
		}

		sealed class BlockingReadStream (ManualResetEventSlim readCanFinish) : MemoryStream
		{
			public readonly TaskCompletionSource ReadStarted = new (TaskCreationOptions.RunContinuationsAsynchronously);

			public override int Read (byte[] buffer, int offset, int count)
			{
				ReadStarted.SetResult ();
				readCanFinish.Wait ();
				buffer [offset] = 42;
				return 1;
			}
		}

		[TestMethod]
		public void Span_Overloads_Call_Array_Overrides_In_Subclasses ()
		{
			using (var input = new CountingInputStreamInvoker (new Java.IO.ByteArrayInputStream (new byte [] { 1, 2 }))) {
				Assert.AreEqual (2, input.Read (new byte [2].AsSpan ()));
				Assert.AreEqual (1, input.Calls);
			}
			using (var output = new CountingOutputStreamInvoker (new Java.IO.ByteArrayOutputStream ())) {
				output.Write (new byte [] { 1 }.AsSpan ());
				Assert.AreEqual (1, output.Calls);
			}
		}

		sealed class CountingInputStreamInvoker (Java.IO.InputStream stream) : InputStreamInvoker (stream)
		{
			public int Calls;

			public override int Read (byte[] buffer, int offset, int count)
			{
				Calls++;
				return base.Read (buffer, offset, count);
			}
		}

		sealed class CountingOutputStreamInvoker (Java.IO.OutputStream stream) : OutputStreamInvoker (stream)
		{
			public int Calls;

			public override void Write (byte[] buffer, int offset, int count)
			{
				Calls++;
				base.Write (buffer, offset, count);
			}
		}

                [TestMethod]
                public void InputStreamTest ()
                {
                        string path = Path.GetTempFileName ();
                        string text = "Your're so good looking!";
                        File.WriteAllText (path, text);
                        Java.IO.FileInputStream fileStream = new Java.IO.FileInputStream (path);
                        Java.IO.ByteArrayInputStream byteStream = new Java.IO.ByteArrayInputStream (Encoding.ASCII.GetBytes (text));

                        using (var stream = new InputStreamInvoker (fileStream)) {
                                byte[] bytes = new byte[text.Length];
                                Assert.IsTrue (stream.CanRead);
                                Assert.IsTrue (stream.CanSeek);
                                Assert.IsFalse (stream.CanTimeout);
                                Assert.IsFalse (stream.CanWrite);
                                Assert.AreEqual (24, stream.Length);
                                Assert.AreEqual (8, stream.Seek (8, SeekOrigin.Begin));
                                Assert.AreEqual (8, stream.Position);
                                Assert.AreEqual (7, stream.Read (bytes, 0, 7));
                                Assert.AreEqual ("so good", Encoding.ASCII.GetString (bytes, 0, 7));
                                Assert.AreEqual (16, stream.Seek (1, SeekOrigin.Current));
                                Assert.AreEqual (7, stream.Read (bytes, 0, 7));
                                Assert.AreEqual ("looking", Encoding.ASCII.GetString (bytes, 0, 7));
                                Assert.AreEqual (0, stream.Seek (-text.Length, SeekOrigin.End));
                                Assert.AreEqual (7, stream.Read (bytes, 0, 7));
                                Assert.AreEqual ("Your're", Encoding.ASCII.GetString (bytes, 0, 7));
                                stream.Position = text.Length - 1;
                                Assert.AreEqual (1, stream.Read (bytes, 0, 1));
                                Assert.AreEqual ("!", Encoding.ASCII.GetString (bytes, 0, 1));
                        }

                        using (var stream = new InputStreamInvoker (byteStream)) {
                                byte[] bytes = new byte[text.Length];
                                Assert.IsTrue (stream.CanRead);
                                Assert.IsFalse (stream.CanSeek);
                                Assert.IsFalse (stream.CanTimeout);
                                Assert.IsFalse (stream.CanWrite);
                                Assert.ThrowsExactly<NotSupportedException> (() => { var _ = stream.Length; });
                                Assert.ThrowsExactly<NotSupportedException> (() => { var _ = stream.Position; });
                                Assert.ThrowsExactly<NotSupportedException> (() => { stream.Position = 1; });
                                Assert.ThrowsExactly<NotSupportedException> (() => { stream.Seek (1, SeekOrigin.Begin); });
                                Assert.AreEqual (text.Length, stream.Read (bytes, 0, text.Length));
                                Assert.AreEqual (text, Encoding.ASCII.GetString (bytes, 0, text.Length));
                        }

                        File.Delete (path);
                }
        }
}
