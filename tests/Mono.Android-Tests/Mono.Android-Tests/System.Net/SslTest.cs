#nullable enable

using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xamarin.Android.NetTests;

namespace System.NetTests {
	[TestClass]
	public class SslTest
	{
		readonly TestContext testContext;

		public SslTest (TestContext testContext)
		{
			this.testContext = testContext;
		}

		// https://xamarin.desk.com/agent/case/35534
		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task SslWithinTasksShouldWork ()
		{
			await using var server = LocalHttpsServer.Start ();
			using var handler = new HttpClientHandler {
				ServerCertificateCustomValidationCallback = (message, certificate, chain, errors) => true,
			};
			using var client = new HttpClient (handler);

			// Start the request on a dedicated (non-thread-pool) thread.
			var content = await Task.Factory.StartNew (
				() => client.GetByteArrayAsync (server.OkUri, testContext.CancellationToken),
				testContext.CancellationToken,
				TaskCreationOptions.LongRunning,
				TaskScheduler.Default).Unwrap ();

			Assert.IsNotEmpty (content);
			server.AssertNoUnhandledExceptions ();
		}
	}
}
