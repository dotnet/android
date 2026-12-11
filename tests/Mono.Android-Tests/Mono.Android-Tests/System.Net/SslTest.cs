using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xamarin.Android.NetTests;

namespace System.NetTests {
	[TestClass]
	public class SslTest
	{
		// https://xamarin.desk.com/agent/case/35534
#pragma warning disable SYSLIB0014 // Regression coverage for WebClient and ServicePointManager.
		[TestMethod]
		public void SslWithinTasksShouldWork ()
		{
			using var server = LocalHttpsServer.Start ();
			var cb = ServicePointManager.ServerCertificateValidationCallback;
			ServicePointManager.ServerCertificateValidationCallback = (s, cert, chain, policy) => {
					Console.WriteLine ("# ServerCertificateValidationCallback");
					return true;
			};

			TaskStatus status     = 0;
			Exception  exception  = null;

			var thread = new Thread (() => {
				var downloadTask = new WebClient ().DownloadDataTaskAsync (server.OkUri);
				var completeTask = downloadTask.ContinueWith (t => {
						Console.WriteLine ("# DownloadDataTaskAsync complete; status={0}; exception={1}", t.Status, t.Exception);
						status    = t.Status;
						exception = t.Exception;
				});
				completeTask.Wait ();
			});
			thread.Start ();
			thread.Join ();

			ServicePointManager.ServerCertificateValidationCallback = cb;
			var wex = (exception as AggregateException)?.InnerException as WebException;
			if (wex != null) {
				throw wex;
			}

			if (exception != null)
				throw exception;

			Assert.AreEqual (TaskStatus.RanToCompletion, status);
			server.AssertNoUnhandledExceptions ();
		}
#pragma warning restore SYSLIB0014

#pragma warning disable SYSLIB0014 // Regression coverage for HttpWebRequest and ServicePointManager.
		[TestMethod]
		public void HttpsShouldWork ()
		{
			if (!OperatingSystem.IsAndroidVersionAtLeast (24)) {
				Assert.Inconclusive ("Not supported on API 23 and lower.");
			}

			using var server = LocalHttpsServer.Start ();
			var callback = ServicePointManager.ServerCertificateValidationCallback;

			try {
				ServicePointManager.ServerCertificateValidationCallback = (sender, certificate, chain, errors) => true;

				HttpWebRequest request = (HttpWebRequest) WebRequest.Create (server.OkUri);
				request.Method = "GET";
				using HttpWebResponse response = (HttpWebResponse) request.GetResponse ();

				Assert.AreEqual (HttpStatusCode.OK, response.StatusCode);
				int len = 0;
				using (var reader = new StreamReader (response.GetResponseStream ())) {
					char[] buf = new char [4096];
					int n;
					while ((n = reader.Read (buf, 0, buf.Length)) > 0) {
						len += n;
					}
				}

				Assert.IsTrue (len > 0);
				server.AssertNoUnhandledExceptions ();
			} finally {
				ServicePointManager.ServerCertificateValidationCallback = callback;
			}
		}
#pragma warning restore SYSLIB0014
	}
}
