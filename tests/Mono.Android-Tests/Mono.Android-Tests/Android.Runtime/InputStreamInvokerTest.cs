using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Android.Runtime;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Android.RuntimeTests
{
        [TestClass]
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

			var buffer = new byte [] { 9, 9, 9, 9, 9, 9 };
			using (var input = new InputStreamInvoker (new Java.IO.ByteArrayInputStream (new byte [] { 1, 2, 3 }))) {
				Assert.AreEqual (2, input.Read (buffer, 1, 2));
				// Only one byte remains; the rest of the requested range must keep its contents.
				Assert.AreEqual (1, input.Read (buffer.AsSpan (3)));
				Assert.AreEqual (0, input.Read (buffer, 0, buffer.Length));
			}
			Assert.AreEqual ("9,1,2,3,9,9", string.Join (",", buffer));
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
