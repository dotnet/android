#nullable enable

using System;
using System.Net.Http;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xamarin.Android.NetTests;

namespace System.NetTests {

	[TestClass]
	public class ProxyTest {

		readonly TestContext testContext;

		public ProxyTest (TestContext testContext)
		{
			this.testContext = testContext;
		}

		// https://bugzilla.xamarin.com/show_bug.cgi?id=14968
		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task QuoteInvalidQuoteUrlsShouldWork ()
		{
			await using var server = LocalHttpServer.Start ();
			using var client = new HttpClient ();
			using var response = await client.GetAsync ($"{server.Url}ok?query&foo|bar", testContext.CancellationToken);
			response.EnsureSuccessStatusCode ();
			Assert.IsNotEmpty (await response.Content.ReadAsStringAsync (testContext.CancellationToken));

			server.AssertNoUnhandledExceptions ();
		}
	}
}
