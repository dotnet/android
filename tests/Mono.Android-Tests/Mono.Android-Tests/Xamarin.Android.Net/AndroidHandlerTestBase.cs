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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

using Android.OS;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.NetTests {
	public abstract class HttpClientHandlerTestBase
	{
		protected readonly TestContext testContext;

		protected HttpClientHandlerTestBase (TestContext testContext)
		{
			this.testContext = testContext;
		}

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
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task Disposed ()
		{
			await using var server = LocalHttpServer.Start ();
			var h = CreateHandler ();
			h.Dispose ();
			using var c = new HttpClient (h);
			await Assert.ThrowsExactlyAsync<ObjectDisposedException> (() => c.GetAsync (server.OkUri, testContext.CancellationToken));
		}
	}

	public abstract class AndroidHandlerTestBase : HttpClientHandlerTestBase
	{
		protected AndroidHandlerTestBase (TestContext testContext)
			: base (testContext)
		{
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task Cancel_Client_Works ()
		{
			using var server = UnresponsiveServer.Start ();
			using var cts = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);
			cts.Cancel (); //Cancel immediately
			using var c = new HttpClient (CreateHandler ());
			await Assert.ThrowsAsync<System.OperationCanceledException> (() => c.GetAsync (server.Uri, cts.Token));
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task Token_Timeout_Works ()
		{
			using var server = UnresponsiveServer.Start ();
			using var cts = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);
			cts.CancelAfter (2000); //Cancel after 2000ms through token
			using var c = new HttpClient (CreateHandler ());
			await Assert.ThrowsAsync<System.OperationCanceledException> (() => c.GetAsync (server.Uri, cts.Token));
			Assert.IsTrue (cts.IsCancellationRequested, "The request was canceled before cancellation was requested");
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task Property_Timeout_Works ()
		{
			using var server = UnresponsiveServer.Start ();
			using var c = new HttpClient (CreateHandler ());
			c.Timeout = TimeSpan.FromMilliseconds (2000); //Cancel after 2000ms through Timeout property
			await Assert.ThrowsAsync<System.OperationCanceledException> (() => c.GetAsync (server.Uri, testContext.CancellationToken));
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task Redirect_Without_Protocol_Works ()
		{
			await using var server = LocalHttpServer.Start ();
			var requestURI = $"/redirect-to?url={Uri.EscapeDataString (server.OkUri.ToString ())}";
			var redirectedURI = server.OkUri;
			using (var c = new HttpClient (CreateHandler ())) {
				c.BaseAddress = server.Uri;
				using var response = await c.GetAsync (requestURI, testContext.CancellationToken);
				response.EnsureSuccessStatusCode ();
				Assert.AreEqual (redirectedURI, response.RequestMessage?.RequestUri, "Invalid redirected URI");
			}
			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task Redirect_POST_With_Content_Works ()
		{
			await using var server = LocalHttpServer.Start ();
			var requestURI = $"/redirect-to?url={Uri.EscapeDataString (server.OkUri.ToString ())}";
			var redirectedURI = server.OkUri;
			using (var c = new HttpClient (CreateHandler ())) {
				c.BaseAddress = server.Uri;
				using var request = new HttpRequestMessage (HttpMethod.Post, requestURI);
				request.Content = new StringContent ("{}", Encoding.UTF8, "application/json");
				using var response = await c.SendAsync (request, testContext.CancellationToken);
				response.EnsureSuccessStatusCode ();
				Assert.AreEqual (redirectedURI, response.RequestMessage?.RequestUri, "Invalid redirected URI");
			}
			server.AssertNoUnhandledExceptions ();
		}
	}
}
