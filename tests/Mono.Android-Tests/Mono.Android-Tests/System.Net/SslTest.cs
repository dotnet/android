#nullable enable

using System;
using System.Net.Http;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xamarin.Android.NetTests;

namespace System.NetTests {
	[TestClass]
	public class SslTest
	{
		// https://xamarin.desk.com/agent/case/35534
		[TestMethod]
		public void SslWithinTasksShouldWork ()
		{
			using var server = LocalHttpsServer.Start ();
			using var handler = new HttpClientHandler {
				ServerCertificateCustomValidationCallback = (message, certificate, chain, errors) => true,
			};
			using var client = new HttpClient (handler);

			byte[]? content = null;
			Exception? exception = null;

			var thread = new Thread (() => {
				try {
					content = client.GetByteArrayAsync (server.OkUri).GetAwaiter ().GetResult ();
				} catch (Exception e) {
					exception = e;
				}
			});
			thread.Start ();
			thread.Join ();

			if (exception != null)
				throw exception;

			Assert.IsNotNull (content);
			Assert.IsNotEmpty (content);
			server.AssertNoUnhandledExceptions ();
		}
	}
}
