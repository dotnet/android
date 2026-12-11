//
// HttpClientHandlerTestBase.cs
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

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

using Android.OS;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.NetTests {
	public abstract class HttpClientHandlerTestBase
	{
		protected abstract HttpMessageHandler CreateHandler ();

		class Proxy : IWebProxy
		{
			public ICredentials Credentials {
				get {
					throw new NotImplementedException ();
				}
				set {
					throw new NotImplementedException ();
				}
			}

			public Uri GetProxy (Uri destination)
			{
				throw new NotImplementedException ();
			}

			public bool IsBypassed (Uri host)
			{
				throw new NotImplementedException ();
			}
		}

		[TestMethod]
		public void Disposed ()
		{
			using var server = LocalHttpServer.Start ();
			var h = CreateHandler ();
			h.Dispose ();
			var c = new HttpClient (h);
			try {
				var t = c.GetAsync (server.OkUri);
				t.Wait ();
				Assert.Fail ("#1");
			} catch (AggregateException e) {
				Assert.IsTrue (e.InnerException is ObjectDisposedException, "#2");
			}
		}
	}

	public abstract class AndroidHandlerTestBase : HttpClientHandlerTestBase
	{
		[TestMethod]
		public void Cancel_Client_Works ()
		{
			using var server = UnresponsiveServer.Start ();
			var cts = new CancellationTokenSource ();
			cts.Cancel (); //Cancel immediately
			using (var c = new HttpClient (CreateHandler ())) {
				var ex = Assert.ThrowsExactly<AggregateException> (() => c.GetAsync (server.Uri, cts.Token).Wait ());
				Assert.IsTrue (ex.InnerExceptions.Any (ie => ie is System.OperationCanceledException), $"Request did not throw cancellation exception; threw: {ex}");
			}
		}

		[TestMethod]
		public void Token_Timeout_Works ()
		{
			using var server = UnresponsiveServer.Start ();
			var cts = new CancellationTokenSource (2000); //Cancel after 2000ms through token
			using (var c = new HttpClient (CreateHandler ())) {
				var ex = Assert.ThrowsExactly<AggregateException> (() => c.GetAsync (server.Uri, cts.Token).Wait ());
				Assert.IsTrue (ex.InnerExceptions.Any (ie => ie is System.OperationCanceledException), $"Request did not throw cancellation exception; threw: {ex}");
				Assert.IsTrue (cts.IsCancellationRequested, "The request was canceled before cancellation was requested");
			}
		}

		[TestMethod]
		public void Property_Timeout_Works ()
		{
			using var server = UnresponsiveServer.Start ();
			using (var c = new HttpClient (CreateHandler ())) {
				c.Timeout = TimeSpan.FromMilliseconds (2000); //Cancel after 2000ms through Timeout property
				var ex = Assert.ThrowsExactly<AggregateException> (() => c.GetAsync (server.Uri).Wait ());
				Assert.IsTrue (ex.InnerExceptions.Any (ie => ie is System.OperationCanceledException), $"Request did not throw cancellation exception; threw: {ex}");
			}
		}

		[TestMethod]
		public void Redirect_Without_Protocol_Works ()
		{
			using var server = LocalHttpServer.Start ();
			var requestURI = $"/redirect-to?url={Uri.EscapeDataString (server.OkUri.ToString ())}";
			var redirectedURI = server.OkUri;
			using (var c = new HttpClient (CreateHandler ())) {
				c.BaseAddress = server.Uri;
				var response = c.GetAsync (requestURI).Result;
				response.EnsureSuccessStatusCode ();
				Assert.AreEqual (redirectedURI, response.RequestMessage.RequestUri, "Invalid redirected URI");
			}
			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		public void Redirect_POST_With_Content_Works ()
		{
			using var server = LocalHttpServer.Start ();
			var requestURI = $"/redirect-to?url={Uri.EscapeDataString (server.OkUri.ToString ())}";
			var redirectedURI = server.OkUri;
			using (var c = new HttpClient (CreateHandler ())) {
				c.BaseAddress = server.Uri;
				var request = new HttpRequestMessage (HttpMethod.Post, requestURI);
				request.Content = new StringContent ("{}", Encoding.UTF8, "application/json");
				var response = c.SendAsync (request).Result;
				response.EnsureSuccessStatusCode ();
				Assert.AreEqual (redirectedURI, response.RequestMessage.RequestUri, "Invalid redirected URI");
			}
			server.AssertNoUnhandledExceptions ();
		}

		// Accepts connections but never responds, so requests stall until they are canceled.
		sealed class UnresponsiveServer : IDisposable
		{
			readonly TcpListener listener;

			UnresponsiveServer (TcpListener listener)
			{
				this.listener = listener;
			}

			public Uri Uri => new Uri ($"http://127.0.0.1:{((IPEndPoint) listener.LocalEndpoint).Port}/");

			public static UnresponsiveServer Start ()
			{
				var listener = new TcpListener (IPAddress.Loopback, 0);
				listener.Start ();
				return new UnresponsiveServer (listener);
			}

			public void Dispose () => listener.Stop ();
		}
	}
}
