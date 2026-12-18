using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

using Android.Runtime;
using Xamarin.Android.Net;

using Microsoft.VisualStudio.TestTools.UnitTesting;

#pragma warning disable CS0618 // These tests intentionally exercise the obsolete AndroidMessageHandler.

namespace Xamarin.Android.NetTests
{
	[TestClass]
	public class AndroidMessageHandlerTests : AndroidHandlerTestBase
	{
		public AndroidMessageHandlerTests (TestContext testContext)
			: base (testContext)
		{
		}

		protected override HttpMessageHandler CreateHandler ()
		{
			return new AndroidMessageHandler ();
		}

		// We can't test `deflate` for now because S.I.Compression.DeflateStream doesn't recognize the compression
		// method previously used by the external test server.
		public static readonly object [][] DecompressionSource = {
			new object[] {
				"gzip", // urlPath
				"gzip", // encoding
				"gzipped", // jsonFieldName
			},

			new object[] {
				"brotli", // urlPath
				"br", // encoding
				"brotli", // jsonFieldName
			},
		};

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		[DynamicData (nameof (DecompressionSource))]
		public async Task Decompression (string urlPath, string encoding, string jsonFieldName)
		{
			var handler = new AndroidMessageHandler {
				AutomaticDecompression = DecompressionMethods.All
			};

			await using var server = LocalHttpServer.Start ();
			using var client = new HttpClient (handler);
			using HttpResponseMessage response = await client.GetAsync (server.GetUri (urlPath), testContext.CancellationToken);
			response.EnsureSuccessStatusCode ();

			foreach (string enc in response.Content.Headers.ContentEncoding) {
				if (string.Equals (enc, encoding, StringComparison.Ordinal)) {
					Assert.Fail ($"Encoding '{encoding}' should have been removed from the Content-Encoding header");
				}
			}

			string responseBody = await response.Content.ReadAsStringAsync (testContext.CancellationToken);

			Console.WriteLine ("-- Retrieved JSON start");
			Console.WriteLine (responseBody);
			Console.WriteLine ("-- Retrieved JSON end");

			Assert.IsTrue (responseBody.Length > 0, "Response was empty");
			Assert.AreEqual (response.Content.Headers.ContentLength, responseBody.Length, "Retrieved data length is different than the one specified in the Content-Length header");
			Assert.IsTrue (responseBody.Contains ($"\"{jsonFieldName}\"", StringComparison.OrdinalIgnoreCase), $"\"{jsonFieldName}\" should have been in the response JSON");

			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task CopiesMultiValueResponseAndContentHeaders ()
		{
			await using var server = LocalHttpServer.Start ();
			using var client = new HttpClient (new AndroidMessageHandler ());
			using HttpResponseMessage response = await client.GetAsync (server.GetUri ("headers"), testContext.CancellationToken);
			response.EnsureSuccessStatusCode ();

			Assert.AreEqual ("a|b", string.Join ("|", response.Headers.GetValues ("X-Multi")));
			Assert.AreEqual ("single", string.Join ("|", response.Headers.GetValues ("X-Single")));
			Assert.AreEqual ("en|de", string.Join ("|", response.Content.Headers.ContentLanguage));
			Assert.AreEqual ("text/plain", response.Content.Headers.ContentType?.MediaType);
			Assert.AreEqual (0, response.Content.Headers.ContentLength);

			server.AssertNoUnhandledExceptions ();
		}

		static int GetAvailablePort ()
		{
			using var tcpListener = new TcpListener (IPAddress.Any, 0);
			tcpListener.Start ();
			int port = ((IPEndPoint) tcpListener.LocalEndpoint).Port;
			tcpListener.Stop ();
			return port;
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task DoesNotDisposeContentStream()
		{
			int port = GetAvailablePort ();
			using var listener = new HttpListener ();
			listener.Prefixes.Add ($"http://+:{port}/");
			listener.Start ();
			listener.BeginGetContext (ar => {
				var ctx = listener.EndGetContext (ar);
				ctx.Response.StatusCode = 204;
				ctx.Response.ContentLength64 = 0;
				ctx.Response.Close ();
			}, null);

			var jsonContent = new StringContent ("hello");
			var request = new HttpRequestMessage (HttpMethod.Post, $"http://localhost:{port}/") { Content = jsonContent };

			var response = await new HttpClient (new AndroidMessageHandler ()).SendAsync (request, testContext.CancellationToken);
			Assert.IsTrue (response.IsSuccessStatusCode);

			var contentValue = await jsonContent.ReadAsStringAsync (testContext.CancellationToken);
			Assert.AreEqual ("hello", contentValue);

			listener.Close ();
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		[DataRow (false, false)]
		[DataRow (false, true)]
		[DataRow (true, false)]
		[DataRow (true, true)]
		public async Task CheckCertificateRevocationList_ValidatesCertificate (bool checkRevocation, bool revoked)
		{
			await using var revocationServer = LocalRevocationServer.Start (revoked);
			await using var server = LocalHttpsServer.Start (revocationServer.ServerCertificate);
			using var handler = CreateRevocationHandler (revocationServer, checkRevocation);
			using var client = new HttpClient (handler);

			if (checkRevocation && revoked) {
				await AssertRejectsRemoteCertificate (() => client.GetStringAsync (server.OkUri, testContext.CancellationToken));
			} else {
				Assert.AreEqual ("OK", await client.GetStringAsync (server.OkUri, testContext.CancellationToken));
				server.AssertNoUnhandledExceptions ();
			}
			revocationServer.AssertNoUnhandledExceptions ();
			if (checkRevocation) {
				Assert.IsGreaterThan (0, revocationServer.CrlRequests, "The PKIX checker should retrieve the CRL.");
			} else {
				Assert.AreEqual (0, revocationServer.CrlRequests, "Revocation checking is disabled.");
			}
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		[DataRow (true)]
		[DataRow (false)]
		[DoNotParallelize]
		public async Task CheckCertificateRevocationList_RejectsWhenUnhandledExceptionIsHandled (bool trustedIssuer)
		{
			await using var revocationServer = LocalRevocationServer.Start (revoked: trustedIssuer);
			using var handler = CreateRevocationHandler (revocationServer, checkRevocation: true);
			if (!trustedIssuer) {
				handler.TrustedCerts = null;
			}

			var listener = new TcpListener (IPAddress.Loopback, 0);
			listener.Start ();
			int port = ((IPEndPoint) listener.LocalEndpoint).Port;
			var receivedTask = Task.Run (async () => {
				using var connection = await listener.AcceptTcpClientAsync (testContext.CancellationToken);
				using var ssl = new SslStream (connection.GetStream (), leaveInnerStreamOpen: false);
				try {
					await ssl.AuthenticateAsServerAsync (revocationServer.ServerCertificate, clientCertificateRequired: false, enabledSslProtocols: System.Security.Authentication.SslProtocols.None, checkCertificateRevocation: false);
					return await ssl.ReadAsync (new byte [1], testContext.CancellationToken);
				} catch (System.Security.Authentication.AuthenticationException) {
					return 0;
				} catch (IOException) {
					return 0;
				}
			});
			using var client = new HttpClient (handler);
			using var request = new HttpRequestMessage (HttpMethod.Post, $"https://localhost:{port}/probe") { Content = new StringContent ("body") };
			request.Headers.TryAddWithoutValidation ("Authorization", "Bearer REVOCATION-HEADER-PROBE");
			request.Headers.TryAddWithoutValidation ("X-Padding", new string ('A', 16384));
			EventHandler<RaiseThrowableEventArgs> markHandled = (sender, args) => args.Handled = true;

			AndroidEnvironment.UnhandledExceptionRaiser += markHandled;
			try {
				await Assert.ThrowsAsync<HttpRequestException> (() => client.SendAsync (request, testContext.CancellationToken));
				listener.Stop ();
				Assert.AreEqual (0, await receivedTask.WaitAsync (testContext.CancellationToken), "The rejected server must not receive any HTTP request bytes.");
				if (trustedIssuer) {
					Assert.IsGreaterThan (0, revocationServer.CrlRequests, "The revoked certificate must reach the revocation checker.");
				}
			} finally {
				AndroidEnvironment.UnhandledExceptionRaiser -= markHandled;
				listener.Stop ();
			}
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task CheckCertificateRevocationList_RejectsRevokedIntermediate ()
		{
			if (!OperatingSystem.IsAndroidVersionAtLeast (24)) {
				Assert.Inconclusive ("PKIX revocation checking requires Android API 24 or later.");
			}
			await using var revocationServer = LocalRevocationServer.Start (revoked: false);
			using var intermediateKey = RSA.Create (2048);
			var intermediateRequest = new CertificateRequest ("CN=Revoked intermediate", intermediateKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			intermediateRequest.CertificateExtensions.Add (new X509BasicConstraintsExtension (true, false, 0, true));
			intermediateRequest.CertificateExtensions.Add (new X509KeyUsageExtension (X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
			intermediateRequest.CertificateExtensions.Add (CertificateRevocationListBuilder.BuildCrlDistributionPointExtension (new [] { revocationServer.GetUri ("crl").AbsoluteUri }));
			var now = DateTimeOffset.UtcNow;
			using var intermediate = intermediateRequest.Create (revocationServer.IssuerCertificate, now.AddDays (-1), now.AddDays (1), new byte[] { 2 });
			using var signingCertificate = intermediate.CopyWithPrivateKey (intermediateKey);
			revocationServer.Revoke (intermediate);

			using var leafKey = RSA.Create (2048);
			var leafRequest = new CertificateRequest ("CN=localhost", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			using var leaf = leafRequest.Create (signingCertificate, now.AddHours (-1), now.AddHours (1), new byte[] { 3 });
			using var javaLeaf = ToJavaCertificate (leaf);
			using var javaIntermediate = ToJavaCertificate (intermediate);
			using var javaRoot = ToJavaCertificate (revocationServer.IssuerCertificate);
			using var store = Java.Security.KeyStore.GetInstance (Java.Security.KeyStore.DefaultType)
				?? throw new InvalidOperationException ("Failed to create the test key store.");
			store.Load (null, null);
			store.SetCertificateEntry ("root", javaRoot);
			using var factory = Javax.Net.Ssl.TrustManagerFactory.GetInstance (Javax.Net.Ssl.TrustManagerFactory.DefaultAlgorithm)
				?? throw new InvalidOperationException ("Failed to create the test trust manager factory.");
			factory.Init (store);
			using var request = new HttpRequestMessage (HttpMethod.Get, "https://localhost/");
			var managers = ServerCertificateCustomValidator.ReplaceX509TrustManager (factory.GetTrustManagers (), request, true, null);
			if (Array.Find (managers, m => m is Javax.Net.Ssl.IX509TrustManager) is not Javax.Net.Ssl.IX509TrustManager manager) {
				throw new InvalidOperationException ("The test X.509 trust manager was not available.");
			}

			var exception = await Task.Run (() => Assert.ThrowsExactly<Java.Security.Cert.CertificateException> (() =>
				manager.CheckServerTrusted (new [] { javaLeaf, javaIntermediate, javaRoot }, "RSA"))).WaitAsync (testContext.CancellationToken);
			Assert.IsNotNull (exception);
			var cause = exception.Cause as Java.Security.Cert.CertPathValidatorException;
			Assert.IsNotNull (cause);
			Assert.AreEqual (1, cause.Index, "The intermediate certificate should be rejected.");
			Assert.IsTrue (Java.Security.Cert.CertPathValidatorException.BasicReason.Revoked.Equals (cause.Reason));
			Assert.IsGreaterThan (0, revocationServer.CrlRequests);
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task CheckCertificateRevocationList_RejectsUnknownStatus ()
		{
			await using var revocationServer = LocalRevocationServer.Start (revoked: false, publishRevocationInformation: false);
			await using var server = LocalHttpsServer.Start (revocationServer.ServerCertificate);
			using var handler = CreateRevocationHandler (revocationServer, checkRevocation: true);
			using var client = new HttpClient (handler);

			await AssertRejectsRemoteCertificate (() => client.GetStringAsync (server.OkUri, testContext.CancellationToken));
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		[DataRow (false, false, false)]
		[DataRow (false, false, true)]
		[DataRow (false, true, false)]
		[DataRow (false, true, true)]
		[DataRow (true, false, false)]
		[DataRow (true, false, true)]
		[DataRow (true, true, false)]
		[DataRow (true, true, true)]
		public async Task CheckCertificateRevocationList_CustomCallback (bool checkRevocation, bool revoked, bool accept)
		{
			await using var revocationServer = LocalRevocationServer.Start (revoked);
			await using var server = LocalHttpsServer.Start (revocationServer.ServerCertificate);
			using var handler = CreateRevocationHandler (revocationServer, checkRevocation);
			bool called = false;
			handler.ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) => {
				called = true;
				Assert.AreEqual (checkRevocation && revoked ? SslPolicyErrors.RemoteCertificateChainErrors : SslPolicyErrors.None, errors);
				Assert.IsNotNull (chain);
				Assert.AreEqual (X509RevocationMode.Online, chain.ChainPolicy.RevocationMode);
				return accept;
			};
			using var client = new HttpClient (handler);

			if (accept) {
				Assert.AreEqual ("OK", await client.GetStringAsync (server.OkUri, testContext.CancellationToken));
			} else {
				await AssertRejectsRemoteCertificate (() => client.GetStringAsync (server.OkUri, testContext.CancellationToken));
			}
			Assert.IsTrue (called, "custom validation callback hasn't been called");
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task CheckCertificateRevocationList_CallbackCanOverrideUnknownStatus ()
		{
			await using var revocationServer = LocalRevocationServer.Start (revoked: false, publishRevocationInformation: false);
			await using var server = LocalHttpsServer.Start (revocationServer.ServerCertificate);
			using var handler = CreateRevocationHandler (revocationServer, checkRevocation: true);
			bool called = false;
			handler.ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) => {
				called = true;
				Assert.AreEqual (SslPolicyErrors.RemoteCertificateChainErrors, errors);
				return true;
			};
			using var client = new HttpClient (handler);

			Assert.AreEqual ("OK", await client.GetStringAsync (server.OkUri, testContext.CancellationToken));
			Assert.IsTrue (called, "custom validation callback hasn't been called");
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task CheckCertificateRevocationList_ExcludesDirectlyTrustedCertificate ()
		{
			if (!OperatingSystem.IsAndroidVersionAtLeast (24)) {
				Assert.Inconclusive ("PKIX revocation checking requires Android API 24 or later.");
			}
			await using var server = LocalHttpsServer.Start ();
			using var stream = new MemoryStream (server.CertificateData);
			using var factory = Java.Security.Cert.CertificateFactory.GetInstance ("X.509")
				?? throw new InvalidOperationException ("Failed to create the X.509 certificate factory.");
			var certificate = factory.GenerateCertificate (stream)
				?? throw new InvalidOperationException ("Failed to load the test certificate.");
			using var handler = new AndroidMessageHandler {
				TrustedCerts = new [] { certificate },
				CheckCertificateRevocationList = true,
			};
			using var client = new HttpClient (handler);

			Assert.AreEqual ("OK", await client.GetStringAsync (server.OkUri, testContext.CancellationToken));
			server.AssertNoUnhandledExceptions ();
		}

		sealed class CustomSocketFactoryHandler : AndroidMessageHandler
		{
			protected override Javax.Net.Ssl.SSLSocketFactory ConfigureCustomSSLSocketFactory (Javax.Net.Ssl.HttpsURLConnection connection)
			{
				return Javax.Net.Ssl.HttpsURLConnection.DefaultSSLSocketFactory
					?? throw new InvalidOperationException ("The default SSL socket factory was not available.");
			}
		}

		sealed class StandardOnlyTrustManager : Java.Lang.Object, Javax.Net.Ssl.IX509TrustManager
		{
			public void CheckClientTrusted (Java.Security.Cert.X509Certificate[] chain, string authType)
			{
			}

			public void CheckServerTrusted (Java.Security.Cert.X509Certificate[] chain, string authType)
			{
			}

			public Java.Security.Cert.X509Certificate[] GetAcceptedIssuers () => [];
		}

		[TestMethod]
		public async Task CheckCertificateRevocationList_RejectsUnsupportedCustomTrustManager ()
		{
			await using var server = LocalHttpsServer.Start ();
			using var stream = new MemoryStream (server.CertificateData);
			using var factory = Java.Security.Cert.CertificateFactory.GetInstance ("X.509")
				?? throw new InvalidOperationException ("Failed to create the test X.509 certificate factory.");
			using var certificate = factory.GenerateCertificate (stream)?.JavaCast<Java.Security.Cert.X509Certificate> ()
				?? throw new InvalidOperationException ("Failed to load the test certificate.");
			using var request = new HttpRequestMessage (HttpMethod.Get, server.OkUri);
			using var trustManager = new StandardOnlyTrustManager ();
			var trustManagers = ServerCertificateCustomValidator.ReplaceX509TrustManager (
				new Javax.Net.Ssl.ITrustManager[] { trustManager }, request, true, null);
			if (Array.Find (trustManagers, manager => manager is Javax.Net.Ssl.IX509TrustManager) is not Javax.Net.Ssl.IX509TrustManager wrappedManager) {
				throw new InvalidOperationException ("The test X.509 trust manager was not available.");
			}

			var exception = Assert.ThrowsExactly<InvalidOperationException> (() => wrappedManager.CheckServerTrusted ([certificate], "RSA"));
			Assert.Contains ("hostname-aware checkServerTrusted", exception.Message);
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task CheckCertificateRevocationList_RejectsCustomSocketFactory ()
		{
			if (!OperatingSystem.IsAndroidVersionAtLeast (24)) {
				Assert.Inconclusive ("PKIX revocation checking requires Android API 24 or later.");
			}
			await using var server = LocalHttpsServer.Start ();
			using var handler = new CustomSocketFactoryHandler { CheckCertificateRevocationList = true };
			using var client = new HttpClient (handler);

			await Assert.ThrowsExactlyAsync<InvalidOperationException> (async () => await client.GetStringAsync (server.OkUri, testContext.CancellationToken));
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task CheckCertificateRevocationList_PreservesHostnameValidation ()
		{
			await using var revocationServer = LocalRevocationServer.Start (revoked: false, certificateHost: "wrong.host.test");
			await using var server = LocalHttpsServer.Start (revocationServer.ServerCertificate);
			using var handler = CreateRevocationHandler (revocationServer, checkRevocation: true);
			using var client = new HttpClient (handler);

			await AssertRejectsRemoteCertificate (() => client.GetStringAsync (server.OkUri, testContext.CancellationToken));
		}

		static AndroidMessageHandler CreateRevocationHandler (LocalRevocationServer server, bool checkRevocation)
		{
			if (checkRevocation && !OperatingSystem.IsAndroidVersionAtLeast (24)) {
				Assert.Inconclusive ("PKIX revocation checking requires Android API 24 or later.");
			}
			return new AndroidMessageHandler {
				TrustedCerts = new [] { ToJavaCertificate (server.IssuerCertificate) },
				CheckCertificateRevocationList = checkRevocation,
			};
		}

		static Java.Security.Cert.X509Certificate ToJavaCertificate (X509Certificate2 certificate)
		{
			using var stream = new MemoryStream (certificate.RawData);
			using var factory = Java.Security.Cert.CertificateFactory.GetInstance ("X.509")
				?? throw new InvalidOperationException ("Failed to create the X.509 certificate factory.");
			return factory.GenerateCertificate (stream)?.JavaCast<Java.Security.Cert.X509Certificate> ()
				?? throw new InvalidOperationException ("Failed to load the test certificate.");
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ServerCertificateCustomValidationCallback_ApproveRequest ()
		{
			bool callbackHasBeenCalled = false;
			await using var server = LocalHttpsServer.Start ();

			var handler = new AndroidMessageHandler {
				ServerCertificateCustomValidationCallback = (request, cert, chain, errors) => {
					Assert.IsNotNull (request, "request");
					Assert.AreEqual ("localhost", request.RequestUri.Host);
					Assert.IsNotNull (cert, "cert");
					Assert.IsTrue (cert.Subject.Contains ("localhost"), $"Unexpected certificate subject {cert.Subject}");
					Assert.IsNotNull (chain, "chain");

					callbackHasBeenCalled = true;
					return true;
				}
			};

			var client = new HttpClient (handler);
			Assert.AreEqual ("OK", await client.GetStringAsync (server.OkUri, testContext.CancellationToken));

			Assert.IsTrue (callbackHasBeenCalled, "custom validation callback hasn't been called");
			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ServerCertificateCustomValidationCallback_RejectRequest ()
		{
			bool callbackHasBeenCalled = false;
			await using var server = LocalHttpsServer.Start ();

			var handler = new AndroidMessageHandler {
				ServerCertificateCustomValidationCallback = (request, cert, chain, errors) => {
					callbackHasBeenCalled = true;
					return false;
				}
			};
			var client = new HttpClient (handler);

			await AssertRejectsRemoteCertificate (() => client.GetStringAsync (server.OkUri, testContext.CancellationToken));

			Assert.IsTrue (callbackHasBeenCalled, "custom validation callback hasn't been called");
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task NoServerCertificateCustomValidationCallback_ThrowsWhenThereIsCertificateHostnameMismatch ()
		{
			await using var server = LocalHttpsServer.Start ();
			using var certificateStream = new MemoryStream (server.CertificateData);
			using var certificateFactory = Java.Security.Cert.CertificateFactory.GetInstance ("X.509")
				?? throw new InvalidOperationException ("Failed to create the X.509 certificate factory.");
			using var trustedCertificate = certificateFactory.GenerateCertificate (certificateStream)
				?? throw new InvalidOperationException ("Failed to load the local HTTPS server certificate.");
			var handler = new AndroidMessageHandler {
				TrustedCerts = new [] { trustedCertificate },
			};
			var client = new HttpClient (handler);

			Assert.AreEqual ("OK", await client.GetStringAsync (server.OkUri, testContext.CancellationToken));

			Uri mismatchedUri = new UriBuilder (server.OkUri) {
				Host = "127.0.0.1",
			}.Uri;
			await AssertRejectsRemoteCertificate (() => client.GetStringAsync (mismatchedUri, testContext.CancellationToken));
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ServerCertificateCustomValidationCallback_IgnoresCertificateHostnameMismatch ()
		{
			bool callbackHasBeenCalled = false;
			SslPolicyErrors reportedErrors = SslPolicyErrors.None;
			await using var server = LocalHttpsServer.Start (certificateHost: "wrong.host.test");

			var handler = new AndroidMessageHandler {
				ServerCertificateCustomValidationCallback = (request, cert, chain, errors) => {
					callbackHasBeenCalled = true;
					reportedErrors = errors;
					return true;
				}
			};

			var client = new HttpClient (handler);
			await client.GetStringAsync (server.OkUri, testContext.CancellationToken);

			Assert.IsTrue (callbackHasBeenCalled, "custom validation callback hasn't been called");
			Assert.AreEqual (SslPolicyErrors.RemoteCertificateNameMismatch, reportedErrors & SslPolicyErrors.RemoteCertificateNameMismatch);
			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ServerCertificateCustomValidationCallback_Redirects ()
		{
			int callbackCounter = 0;
			await using var server = LocalHttpsServer.Start ();

			var handler = new AndroidMessageHandler {
				ServerCertificateCustomValidationCallback = (request, cert, chain, errors) => {
					callbackCounter++;
					Assert.AreNotEqual (SslPolicyErrors.None, errors, "Local self-signed certificates should report policy errors.");
					return true;
				}
			};

			var client = new HttpClient (handler) {
				BaseAddress = server.Uri
			};
			using var result = await client.GetAsync ($"/redirect-to?url={Uri.EscapeDataString (server.OkUri.ToString ())}", testContext.CancellationToken);
			result.EnsureSuccessStatusCode ();
			Assert.AreEqual (2, callbackCounter);
			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task AndroidMessageHandlerFollows308PermanentRedirect ()
		{
			await using var server = LocalHttpServer.Start ();

			var handler = new AndroidMessageHandler ();

			var client = new HttpClient (handler) {
				BaseAddress = server.Uri
			};
			using var result = await client.GetAsync ($"/redirect-to?url={Uri.EscapeDataString (server.OkUri.ToString ())}&status_code=308", testContext.CancellationToken);
			result.EnsureSuccessStatusCode ();
			Assert.AreEqual (server.OkUri.ToString (), result.RequestMessage.RequestUri.ToString ());
			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task AndroidMessageHandlerPreservesHeadMethodOnRedirect ()
		{
			await using var server = LocalHttpServer.Start ();
			Uri redirectUri = server.GetUri ("head");
			Uri requestUri = server.GetUri ($"redirect-to?url={Uri.EscapeDataString (redirectUri.ToString ())}&status_code=302");

			using var handler = new AndroidMessageHandler ();
			using var client = new HttpClient (handler);
			using var request = new HttpRequestMessage (HttpMethod.Head, requestUri);
			using HttpResponseMessage response = await client.SendAsync (request, testContext.CancellationToken);

			Assert.AreEqual (HttpStatusCode.OK, response.StatusCode);
			Assert.AreEqual (HttpMethod.Head, response.RequestMessage.Method);
			Assert.AreEqual (redirectUri, response.RequestMessage.RequestUri);
			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		[Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial.CombinatorialData]
		public async Task AndroidMessageHandlerSendsClientCertificate ([Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial.CombinatorialValues(true, false)] bool setClientCertificateOptionsExplicitly)
		{
			using X509Certificate2 certificate = BuildClientCertificate ();
			await using var server = LocalHttpsServer.Start (clientCertificateRequired: true);

			using var handler = new AndroidMessageHandler {
				ServerCertificateCustomValidationCallback = (request, cert, chain, errors) => true,
			};
			if (setClientCertificateOptionsExplicitly) {
				handler.ClientCertificateOptions = ClientCertificateOption.Manual;
			}
			handler.ClientCertificates.Add (certificate);

			using var client = new HttpClient (handler);
			var response = await client.GetAsync (server.GetUri ("echo-client-certificate"), testContext.CancellationToken);
			var content = await response.EnsureSuccessStatusCode ().Content.ReadAsStringAsync (testContext.CancellationToken);

			using X509Certificate2 certificate2 = X509CertificateLoader.LoadCertificate (global::System.Convert.FromBase64String (content));
			Assert.AreEqual (certificate.Thumbprint, certificate2.Thumbprint);
			server.AssertNoUnhandledExceptions ();
		}

		[TestMethod]
		public void AndroidMessageHandlerRejectsClientCertificateOptionsAutomatic ()
		{
			var handler = new AndroidMessageHandler
			{
				ClientCertificateOptions = ClientCertificateOption.Automatic,
			};

			Assert.ThrowsExactly<InvalidOperationException>(() => handler.ClientCertificates.Add (BuildClientCertificate ()));
		}

		private async Task AssertRejectsRemoteCertificate (Func<Task> makeRequest)
		{
			// there is a difference between the exception that's thrown in the .NET build and the legacy Xamarin
			// because there's a difference in the $(AndroidBoundExceptionType) property value (legacy: Java, .NET: System)
			try {
				await makeRequest();
				Assert.Fail ("The request wasn't rejected");
			}
			catch (System.Net.Http.HttpRequestException) {}
		}

		// Adapted from https://github.com/dotnet/runtime/blob/e8b89a3fde2911c6cbac0488bf82c74329a7224a/src/libraries/Common/tests/System/Security/Cryptography/X509Certificates/CertificateAuthority.cs#L797
		private static X509Certificate2 BuildClientCertificate ()
		{
			DateTimeOffset start = DateTimeOffset.UtcNow;
			DateTimeOffset end = start.AddMonths (3);

			using RSA rootKey = RSA.Create (keySizeInBits: 2048);
			using RSA clientKey = RSA.Create (keySizeInBits: 2048);

			var rootReq = new CertificateRequest ("CN=Test Root, O=Test Root Organization", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			rootReq.CertificateExtensions.Add (new X509BasicConstraintsExtension (certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
			rootReq.CertificateExtensions.Add (new X509SubjectKeyIdentifierExtension (rootReq.PublicKey, critical: false));
			X509Certificate2 rootCert = rootReq.CreateSelfSigned (start.AddDays (-2), end.AddDays (2));

			var clientReq = new CertificateRequest ("CN=Test End Entity, O=Test End Entity Organization", clientKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			clientReq.CertificateExtensions.Add (new X509BasicConstraintsExtension (certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: false));
			clientReq.CertificateExtensions.Add (new X509KeyUsageExtension (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment, critical: false));
			clientReq.CertificateExtensions.Add (new X509EnhancedKeyUsageExtension (enhancedKeyUsages: new OidCollection { new Oid ("1.3.6.1.5.5.7.3.2", null) }, critical: false)); // TLS client EKU
			clientReq.CertificateExtensions.Add (new X509SubjectKeyIdentifierExtension (clientReq.PublicKey, critical: false));

			var serial = new byte [sizeof (long)];
			RandomNumberGenerator.Fill (serial);

			X509Certificate2 clientCert = clientReq.Create (rootCert, start, end, serial);

			var tmp = clientCert;
			clientCert = clientCert.CopyWithPrivateKey (clientKey);
			tmp.Dispose ();

			return clientCert;
		}


		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		[TestCategory ("AndroidMessageHandlerExceptions")]
		public async global::System.Threading.Tasks.Task ConnectionFailureThrowsHttpRequestException ()
		{
			// https://github.com/dotnet/android/issues/5761
			// HttpClient.SendAsync is documented to throw HttpRequestException when there is a problem
			// connecting to the server. It must not surface the legacy WebException as the primary exception.
			int unusedPort = GetAvailablePort ();
			using var client = new HttpClient (new AndroidMessageHandler ());

			var ex = await Assert.ThrowsAsync<global::System.Exception> (async () => await client.GetAsync ($"http://localhost:{unusedPort}/", testContext.CancellationToken));
			Assert.IsInstanceOfType<HttpRequestException> (ex, $"Expected HttpRequestException but got {ex?.GetType ()}: {ex?.Message}");
			var inner = ex?.InnerException as WebException;
			Assert.IsNotNull (inner, $"Expected inner WebException but got {ex?.InnerException?.GetType ()}");
			Assert.AreEqual (WebExceptionStatus.ConnectFailure, inner.Status, "Inner WebException should preserve ConnectFailure status");
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		[TestCategory ("AndroidMessageHandlerExceptions")]
		public async global::System.Threading.Tasks.Task ExceedingMaxAutomaticRedirectionsThrowsHttpRequestException ()
		{
			// https://github.com/dotnet/android/issues/5761
			// Failures in the request path must be surfaced as HttpRequestException (per the HttpClient.SendAsync
			// contract). For back-compat with code migrated from classic Xamarin.Android, the legacy WebException
			// (and its WebExceptionStatus) is preserved as the inner exception.
			int port = GetAvailablePort ();
			using var listener = new HttpListener ();
			listener.Prefixes.Add ($"http://+:{port}/");
			listener.Start ();
			listener.BeginGetContext (ar => {
				var ctx = listener.EndGetContext (ar);
				ctx.Response.StatusCode = 302;
				ctx.Response.RedirectLocation = $"http://localhost:{port}/";
				ctx.Response.Close ();
			}, null);

			var handler = new AndroidMessageHandler { MaxAutomaticRedirections = 1 };
			using var client = new HttpClient (handler);

			var ex = await Assert.ThrowsAsync<global::System.Exception> (async () => await client.GetAsync ($"http://localhost:{port}/", testContext.CancellationToken));
			listener.Close ();

			Assert.IsInstanceOfType<HttpRequestException> (ex, $"Expected HttpRequestException but got {ex?.GetType ()}: {ex?.Message}");
			var inner = ex?.InnerException as WebException;
			Assert.IsNotNull (inner, $"Expected inner WebException but got {ex?.InnerException?.GetType ()}");
			Assert.AreEqual (WebExceptionStatus.UnknownError, inner.Status, "Inner WebException should preserve UnknownError status");
		}

	}
}
