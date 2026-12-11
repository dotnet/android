//
// AndroidMessageHandlerIntegrationTests.cs
//
// Authors:
//	Marek Safar  <marek.safar@gmail.com>
//
// Copyright (C) 2011 Xamarin Inc (http://www.xamarin.com)
//
// Permission is hereby granted, free of charge, to any person obtaining
// a copy of this software and associated documentation files (the
// "Software"), to deal in the Software without restriction, including
// without limitation the rights to use, copy, modify, merge, publish,
// distribute, sublicense, and/or sell copies of the Software, and to
// permit persons to whom the Software is furnished to do so, subject to
// the following conditions:
//
// The above copyright notice and this permission notice shall be
// included in all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
// EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
// MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
// NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
// LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
// OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
// WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
//
#pragma warning disable CS0618 // These tests intentionally exercise the obsolete AndroidMessageHandler.

using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Linq;
using System.IO;

namespace Xamarin.Android.NetTests {
	[TestClass]
	public sealed class AndroidMessageHandlerIntegrationTests
	{
		class CustomStream : Stream
		{
			public override void Flush ()
			{
				throw new NotImplementedException ();
			}

			int pos;

			public override int Read (byte[] buffer, int offset, int count)
			{
				++pos;
				if (pos > 4)
					return 0;

				return 11;
			}

			public override long Seek (long offset, SeekOrigin origin)
			{
				throw new NotImplementedException ();
			}

			public override void SetLength (long value)
			{
				throw new NotImplementedException ();
			}

			public override void Write (byte[] buffer, int offset, int count)
			{
				throw new NotImplementedException ();
			}

			public override bool CanRead {
				get {
					return true;
				}
			}

			public override bool CanSeek {
				get {
					return false;
				}
			}

			public override bool CanWrite {
				get {
					throw new NotImplementedException ();
				}
			}

			public override long Length {
				get {
					throw new NotImplementedException ();
				}
			}

			public override long Position {
				get {
					throw new NotImplementedException ();
				}
				set {
					throw new NotImplementedException ();
				}
			}
		}

		readonly TestContext testContext;

		public AndroidMessageHandlerIntegrationTests (TestContext testContext)
		{
			this.testContext = testContext;
		}

		string port, TestHost, LocalServer;

		[TestInitialize]
		public void SetupFixture ()
		{
			if (Environment.OSVersion.Platform == PlatformID.Win32NT) {
				port = "810";
			} else {
				port = "8810";
			}

			TestHost = "localhost:" + port;
			LocalServer = string.Format ("http://{0}/", TestHost);
		}

		[TestMethod]
		public void Ctor_Default ()
		{
			using (var handler = new Xamarin.Android.Net.AndroidMessageHandler ()) {
				var client = new HttpClient (handler);
				Assert.IsNull (client.BaseAddress, "#1");
				Assert.IsNotNull (client.DefaultRequestHeaders, "#2");  // TODO: full check
				Assert.AreEqual (int.MaxValue, client.MaxResponseContentBufferSize, "#3");
				Assert.AreEqual (TimeSpan.FromSeconds (100), client.Timeout, "#4");
			}
		}


		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task CancelRequestViaProxy ()
		{
			using var proxy = UnresponsiveServer.Start ();
			using (var handler = new Xamarin.Android.Net.AndroidMessageHandler ()) {
				handler.Proxy = new WebProxy (proxy.Uri);
				handler.UseProxy = true;
				handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

				using var httpClient = new HttpClient (handler) {
					BaseAddress = new Uri ("https://localhost/"),
					Timeout = TimeSpan.FromMilliseconds (1)
				};

				using var restRequest = new HttpRequestMessage {
					Method = HttpMethod.Post,
					RequestUri = new Uri ("foo", UriKind.Relative),
					Content = new StringContent ("", null, "application/json")
				};

				await Assert.ThrowsAsync<TaskCanceledException> (() => httpClient.PostAsync (restRequest.RequestUri, restRequest.Content, testContext.CancellationToken));
			}
		}

		[TestMethod]
		public void Properties ()
		{
			using (var handler = new Xamarin.Android.Net.AndroidMessageHandler ()) {
				var client = new HttpClient (handler);
				client.BaseAddress = null;
				client.MaxResponseContentBufferSize = int.MaxValue;
				client.Timeout = Timeout.InfiniteTimeSpan;

				Assert.IsNull (client.BaseAddress, "#1");
				Assert.AreEqual (int.MaxValue, client.MaxResponseContentBufferSize, "#2");
				Assert.AreEqual (Timeout.InfiniteTimeSpan, client.Timeout, "#3");
			}
		}

		[TestMethod]
		public void Properties_Invalid ()
		{
			using (var handler = new Xamarin.Android.Net.AndroidMessageHandler ()) {
				var client = new HttpClient (handler);
				try {
					client.MaxResponseContentBufferSize = 0;
					Assert.Fail ("#1");
				} catch (ArgumentOutOfRangeException) {
				}

				try {
					client.Timeout = TimeSpan.MinValue;
					Assert.Fail ("#2");
				} catch (ArgumentOutOfRangeException) {
				}
			}
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task UrlEscaping_Bug43411 ()
		{
			await UrlEscaping_TestUrl ($"http://{TestHost}/?example=value%20_value", "#1");
			await UrlEscaping_TestUrl ($"http://{TestHost}/?query=anna%20%26%20lotte&param2=true", "#2");
		}

		async Task UrlEscaping_TestUrl (string url, string messagePrefix)
		{
			var expectedPathAndQuery = new Uri (url).PathAndQuery;
			string receivedRawUrl = null;

			var listener = CreateListener (l => {
					receivedRawUrl = l.Request.RawUrl;
				});

			using (listener) {
				try {
					var client = new HttpClient ();
					var request = new HttpRequestMessage (HttpMethod.Get, url);

					using var response = await client.SendAsync (request, HttpCompletionOption.ResponseHeadersRead, testContext.CancellationToken);
					// Use AbsoluteUri rather than ToString(): ToString() returns the
					// "human-readable" form and unescapes safe characters like %20,
					// while AbsoluteUri preserves the canonical percent-encoding.
					Assert.AreEqual (url, request.RequestUri.AbsoluteUri, $"{messagePrefix}-1");
					Assert.AreEqual (expectedPathAndQuery, receivedRawUrl, $"{messagePrefix}-2");
				} finally {
					listener.Abort ();
					listener.Close ();
				}
			}
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task Send_Invalid ()
		{
			using var client = new HttpClient (new Xamarin.Android.Net.AndroidMessageHandler ());
			await Assert.ThrowsExactlyAsync<ArgumentNullException> (() => client.SendAsync (null, testContext.CancellationToken));

			using var request = new HttpRequestMessage ();
			await Assert.ThrowsExactlyAsync<InvalidOperationException> (() => client.SendAsync (request, testContext.CancellationToken));
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task GetString_Many ()
		{
			await using var server = LocalHttpServer.Start ();
			using var client = new HttpClient (new Xamarin.Android.Net.AndroidMessageHandler ());
			var t1 = client.GetStringAsync (server.OkUri, testContext.CancellationToken);
			var t2 = client.GetStringAsync (server.OkUri, testContext.CancellationToken);
			await Task.WhenAll (t1, t2);
			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task DisallowAutoRedirect ()
		{
			var listener = CreateListener (l => {
					using (var response = l.Response)
					{
						response.Redirect("http://localhost/");
					}
				});

			using (listener) {
				try {
					var chandler = new Xamarin.Android.Net.AndroidMessageHandler ();
					chandler.AllowAutoRedirect = false;
					using var client = new HttpClient (chandler);

					await Assert.ThrowsAsync<HttpRequestException> (() => client.GetStringAsync (LocalServer, testContext.CancellationToken), "#1: HttpRequestException wasn't thrown.");
				} finally {
					listener.Abort ();
					listener.Close ();
				}
			}
		}

		HttpListener CreateListener (Action<HttpListenerContext> contextAssert)
		{
			var l = new HttpListener ();
			l.Prefixes.Add (string.Format ("http://+:{0}/", port));
			l.Start ();
			l.BeginGetContext (ar => {
					var ctx = l.EndGetContext (ar);
					try {
						if (contextAssert != null)
							contextAssert (ctx);
					} finally {
						ctx.Response.Close ();
					}
				}, null);

			return l;
		}
	}
}
