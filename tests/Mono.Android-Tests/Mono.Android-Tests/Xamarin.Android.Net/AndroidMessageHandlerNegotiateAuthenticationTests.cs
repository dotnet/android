#nullable enable

#pragma warning disable CS0618 // These tests intentionally exercise the obsolete AndroidMessageHandler.

using System;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xamarin.Android.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.NetTests {
	// Important: We expect the Negotiate authentication feature to be enabled in all of these tests because we set $(AndroidUseNegotiateAuthentication)=true
	// in the Mono.Android.NET-Tests.csproj file.
	[TestClass]
	[TestCategory ("InetAccess"), TestCategory ("NTLM")] // TODO: https://github.com/dotnet/android/issues/10069
	public sealed class AndroidMessageHandlerNegotiateAuthenticationTests
	{
		// Negotiate authentication is available for Android since .NET 7
		public static bool ShouldBeAvailable => Environment.Version.Major >= 7;

		[TestMethod]
		public void NegotiateAuthenticationIsEnabled ()
		{
			const string propertyName = "NegotiateAuthenticationIsEnabled";
			var property = typeof (AndroidMessageHandler).GetProperty (propertyName, BindingFlags.NonPublic | BindingFlags.Static);

			if (!ShouldBeAvailable) {
				Assert.IsNull (property, $"The {nameof (AndroidMessageHandler)}.{propertyName} property exists in the Monodroid build");
				return;
			}

			Assert.IsNotNull (property, $"The {nameof (AndroidMessageHandler)}.{propertyName} property is missing in the .NET build");
			Assert.IsTrue (property!.GetValue (null) as bool? ?? false, "Negotiate authentication is not enabled");
		}

		[TestMethod]
		public async Task RequestWithoutCredentialsFails ()
		{
			if (!ShouldBeAvailable) {
				Assert.Inconclusive ("Negotiate authentication is only available in .NET 7+");
			}

			using var server = new FakeNtlmServer (port: 47662);
			var handler = new AndroidMessageHandler ();
			var client = new HttpClient (handler);

			var response = await client.GetAsync (server.Uri);

			Assert.IsFalse (response.IsSuccessStatusCode);
			Assert.AreEqual (HttpStatusCode.Unauthorized, response.StatusCode);
		}

		[TestMethod]
		public async Task RequestWithCredentialsSucceeds ()
		{
			if (!ShouldBeAvailable) {
				Assert.Inconclusive ("Negotiate authentication is only available in .NET 7+");
			}

			using var server = new FakeNtlmServer (port: 47663);
			var cache = new CredentialCache ();
			cache.Add (server.Uri, "NTLM", FakeNtlmServer.Credentials);
			var handler = new AndroidMessageHandler { Credentials = cache };
			var client = new HttpClient (handler);

			var response = await client.GetAsync (server.Uri);
			var content = await response.Content.ReadAsStringAsync ();

			Assert.IsTrue (response.IsSuccessStatusCode);
			Assert.AreEqual (FakeNtlmServer.SecretContent, content);
		}

		[TestMethod]
		[TestCategory ("AndroidNegotiateCancellation")]
		public async Task CancellationInterruptsChallengeBodyDrain ()
		{
			using var server = new FakeNtlmServer (port: 47664, stallChallenge: true);
			var cache = new CredentialCache ();
			cache.Add (server.Uri, "NTLM", FakeNtlmServer.Credentials);
			using var handler = new AndroidMessageHandler { Credentials = cache };
			using var client = new HttpClient (handler);
			using var cancellation = new CancellationTokenSource ();
			var request = client.GetAsync (server.Uri, cancellation.Token);

			if (await Task.WhenAny (server.ChallengeBodyStarted, Task.Delay (5000)).ConfigureAwait (false) != server.ChallengeBodyStarted) {
				cancellation.Cancel ();
				Assert.Fail ("The authentication challenge did not start.");
			}
			await Task.Delay (250).ConfigureAwait (false);
			cancellation.Cancel ();
			if (await Task.WhenAny (request, Task.Delay (3000)).ConfigureAwait (false) != request) {
				server.ReleaseChallenge ();
				await Task.WhenAny (request, Task.Delay (3000)).ConfigureAwait (false);
				Assert.Fail ("Cancellation did not interrupt the challenge body drain.");
			}

			try {
				using var response = await request.ConfigureAwait (false);
				Assert.Fail ("The request completed successfully after cancellation.");
			} catch (OperationCanceledException) {
			}
		}

		sealed class FakeNtlmServer : IDisposable
		{
			public static readonly NetworkCredential Credentials = new NetworkCredential ("User", "Password", "Domain");
			public static readonly string SecretContent = "SECRET";

			HttpListener? _listener = new HttpListener ();
			Task? _loop;
			readonly bool stallChallenge;
			readonly TaskCompletionSource<bool> challengeStarted = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			readonly TaskCompletionSource<bool> releaseChallenge = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);

			public FakeNtlmServer (int port, bool stallChallenge = false)
			{
				this.stallChallenge = stallChallenge;
				Uri = new Uri ($"http://localhost:{port}/");

				var listener = _listener ?? throw new InvalidOperationException ("The listener was not initialized.");
				listener.Prefixes.Add ($"http://+:{port}/");
				listener.Start ();
				_loop = Task.Run (() => Loop (listener));
			}

			public Uri Uri { get; }
			public Task ChallengeBodyStarted => challengeStarted.Task;

			public void ReleaseChallenge () => releaseChallenge.TrySetResult (true);

			public void Dispose ()
			{
				ReleaseChallenge ();
				_listener?.Close ();
				_listener = null;

				_loop?.GetAwaiter ().GetResult ();
				_loop = null;
			}

			async Task Loop (HttpListener listener)
			{
				try {
					while (true) {
						var ctx = await listener.GetContextAsync ();
						var authorization = ctx.Request.Headers.Get ("Authorization");
						if (stallChallenge && authorization == initiation) {
							await SendStalledChallenge (ctx.Response).ConfigureAwait (false);
							continue;
						}
						var fakeResponse = Handle (authorization);
						fakeResponse.ConfigureAndClose (ctx.Response);
					}
				} catch (ObjectDisposedException) {
					// this exception is expected when the listener is closed
				} catch (HttpListenerException) {
					// shut down the listener
				}
			}

			async Task SendStalledChallenge (HttpListenerResponse response)
			{
				response.StatusCode = (int) HttpStatusCode.Unauthorized;
				response.AddHeader ("WWW-Authenticate", challenge);
				response.ContentLength64 = 2;
				await response.OutputStream.WriteAsync (new byte [] { 1 }, 0, 1).ConfigureAwait (false);
				await response.OutputStream.FlushAsync ().ConfigureAwait (false);
				challengeStarted.TrySetResult (true);
				await releaseChallenge.Task.ConfigureAwait (false);
				response.Abort ();
			}

			const string ntlm = "NTLM";
			const string initiation = "NTLM TlRMTVNTUAABAAAAFYKIYgAAAAAAAAAAAAAAAAAAAAAGAbAdAAAADw==";
			const string challenge = "NTLM TlRMTVNTUAACAAAADAAMADgAAAAVgoliASNFZ4mrze8AAAAAAAAAADAAMABEAAAABgBwFwAAAA9EAG8AbQBhAGkAbgACAAwARABvAG0AYQBpAG4AAQAMAFMAZQByAHYAZQByAAcACADffWrlcGTYAQAAAAA=";
			const string challengeResponsePrefix = "NTLM TlRMTVNTUAADAAAAGAAYAFgAAACcAJwAcAAAAAwADAAUAQAACAAIAAwBAAASABIAIAEAABAAEAAyAQAAFYKIYgYBsB0AAAAP";

			// 1. the client makes an unauthenticated request
			//     -> the server responds to with the "WWW-Authenticate: NTLM" header
			// 2. the client sends a request with the "Authorization: NTLM <initiation>" header
			//     -> the server responds with the "WWW-Authenticate: NTLM <challenge>" header
			// 3. the client responds with the "Authorization: NTLM <challenge response prefix><variable suffix>" header
			//     -> the server returns 200
			static FakeResponse Handle (string? authorization)
				=> authorization switch {
					initiation => new (HttpStatusCode.Unauthorized, challenge, string.Empty),
					string challengeResponse when challengeResponse.StartsWith (challengeResponsePrefix) => new (HttpStatusCode.OK, null, SecretContent),
					_ => new (HttpStatusCode.Unauthorized, ntlm, string.Empty)
				};

			class FakeResponse
			{
				private HttpStatusCode _statusCode;
				private string? _header;
				private string _body;

				public FakeResponse (HttpStatusCode statusCode, string? header, string body)
				{
					_statusCode = statusCode;
					_header = header;
					_body = body;
				}

				public void ConfigureAndClose (HttpListenerResponse res)
				{
					res.StatusCode = (int)_statusCode;
					if (_header != null) res.AddHeader ("WWW-Authenticate", _header);
					res.Close (Encoding.UTF8.GetBytes (_body), false);
				}
			}
		}
	}
}
