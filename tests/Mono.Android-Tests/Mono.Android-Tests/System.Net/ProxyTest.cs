#nullable enable

using System;
using System.Net.Http;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xamarin.Android.NetTests;

namespace System.NetTests {

	[TestClass]
	public class ProxyTest {

		// https://bugzilla.xamarin.com/show_bug.cgi?id=14968
		[TestMethod]
		public void QuoteInvalidQuoteUrlsShouldWork ()
		{
			using var server = LocalHttpServer.Start ();
			using var client = new HttpClient ();
			using var response = client.GetAsync ($"{server.Url}ok?query&foo|bar").GetAwaiter ().GetResult ();
			response.EnsureSuccessStatusCode ();
			Assert.IsNotEmpty (response.Content.ReadAsStringAsync ().GetAwaiter ().GetResult ());

			server.AssertNoUnhandledExceptions ();
		}
	}
}
