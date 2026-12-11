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
		readonly TestContext testContext;

		public AndroidMessageHandlerIntegrationTests (TestContext testContext)
		{
			this.testContext = testContext;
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
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task UrlEscaping_Bug43411 ()
		{
			await using var server = LocalHttpServer.Start ();
			using var client = new HttpClient ();
			await AssertRequestTargetIsPreserved (client, $"{server.Url}echo-target?example=value%20_value");
			await AssertRequestTargetIsPreserved (client, $"{server.Url}echo-target?query=anna%20%26%20lotte&param2=true");
			// https://bugzilla.xamarin.com/show_bug.cgi?id=14968
			await AssertRequestTargetIsPreserved (client, $"{server.Url}echo-target?query&foo|bar");
			server.AssertNoUnhandledExceptions ();
		}

		async Task AssertRequestTargetIsPreserved (HttpClient client, string url)
		{
			string receivedTarget = await client.GetStringAsync (url, testContext.CancellationToken);
			Assert.AreEqual (new Uri (url).PathAndQuery, receivedTarget, url);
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
			await using var server = LocalHttpServer.Start ();
			using var handler = new Xamarin.Android.Net.AndroidMessageHandler {
				AllowAutoRedirect = false,
			};
			using var client = new HttpClient (handler);

			using var response = await client.GetAsync (server.GetUri ($"redirect-to?url={Uri.EscapeDataString (server.OkUri.ToString ())}"), testContext.CancellationToken);
			Assert.AreEqual (HttpStatusCode.Redirect, response.StatusCode);
			Assert.AreEqual (server.OkUri, response.Headers.Location);
			server.AssertNoUnhandledExceptions ();
		}
	}
}
