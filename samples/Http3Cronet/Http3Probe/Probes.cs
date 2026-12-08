using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Xamarin.Android.Net;
using Xamarin.Chromium.CroNet;

namespace Http3Probe;

public sealed class ProbeLog (Action<string> onLine)
{
	public int Failures { get; private set; }

	public void Info (string message) => Write ("INFO", message);
	public void Observe (string message) => Write ("OBSERVE", message);
	public void Pass (string message) => Write ("PASS", message);
	public void Fail (string message)
	{
		Failures++;
		Write ("FAIL", message);
	}

	void Write (string kind, string message)
	{
		var line = $"{kind} {message}";
		global::Android.Util.Log.Info ("Http3Probe", line);
		onLine (line);
	}
}

public static class ProbeOptions
{
	// adb shell am start -n net.dot.android.http3cronet/.MainActivity --es server https://localhost:8443
	public static string LocalServer { get; private set; } = "https://localhost:8443";
	public static bool RunLocal { get; private set; } = true;
	public static bool RunInternet { get; private set; } = true;

	public static void FromIntent (global::Android.Content.Intent? intent)
	{
		if (intent?.GetStringExtra ("server") is { Length: > 0 } server)
			LocalServer = server.TrimEnd ('/');
		if (intent?.GetStringExtra ("local") == "false")
			RunLocal = false;
		if (intent?.GetStringExtra ("internet") == "false")
			RunInternet = false;
	}
}

public static class Probes
{
	enum TrustMode { Platform, Accept, Reject }

	static TrustMode trustMode;
	static int observedNameMismatch;
	static SslPolicyErrors lastPolicyErrors;

	public static async Task RunAsync (ProbeLog log)
	{
		try {
			await RunCoreAsync (log);
		} catch (Exception e) {
			log.Fail ($"probe crashed: {e}");
		}
		log.Info ($"DONE failures={log.Failures}");
	}

	static async Task RunCoreAsync (ProbeLog log)
	{
		log.Info ($"device api={(global::Android.OS.Build.VERSION.SdkInt)} model={(global::Android.OS.Build.Model)} runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
		log.Info ($"packaged: embedded={IsDefined ("CRONET_EMBEDDED")} playServices={IsDefined ("CRONET_PLAY_SERVICES")}");

		// Process-wide; must run before the first Cronet certificate verification.
		CronetServerCertificateValidation.Install (OnValidateServerCertificate);
		log.Info ($"trust hook installed={CronetServerCertificateValidation.IsInstalled}");

		var sw = Stopwatch.StartNew ();
		var providers = CronetProviders.GetProviders ();
		log.Observe ($"provider presence check took {sw.Elapsed.TotalMilliseconds:F1} ms");
		LogProviders (log, providers);

#if CRONET_PLAY_SERVICES
		await InstallPlayServicesProviderAsync (log);
		providers = CronetProviders.GetProviders ();
		LogProviders (log, providers);
#endif

		var candidates = providers.Where (p => p.CanNegotiateHttp3).Select (p => p.Name).Distinct ().ToList ();
		if (candidates.Count == 0)
			log.Observe ("no QUIC-capable Cronet provider is enabled");

		foreach (var name in candidates)
			await RunForProviderAsync (log, name);

		await NoProviderAsync (log, providers);
	}

	static void LogProviders (ProbeLog log, IReadOnlyList<CronetProviderInfo> providers)
	{
		foreach (var p in providers)
			log.Observe ($"provider name='{p.Name}' version={p.Version} enabled={p.IsEnabled} kind={p.Kind} canHttp3={p.CanNegotiateHttp3}");
		if (providers.Count == 0)
			log.Observe ("provider list is empty");
	}

#if CRONET_PLAY_SERVICES
	static async Task InstallPlayServicesProviderAsync (ProbeLog log)
	{
		log.Observe ($"Play Services Cronet installed before install call={(global::Android.Gms.Net.CronetProviderInstaller.IsInstalled)}");
		var sw = Stopwatch.StartNew ();
		var tcs = new TaskCompletionSource<string> (TaskCreationOptions.RunContinuationsAsynchronously);
		var task = global::Android.Gms.Net.CronetProviderInstaller.InstallProvider (global::Android.App.Application.Context);
		task.AddOnCompleteListener (new GmsCompletion (t => tcs.TrySetResult (t.IsSuccessful ? "success" : $"failed: {t.Exception?.Message}")));
		var completed = await Task.WhenAny (tcs.Task, Task.Delay (TimeSpan.FromSeconds (30)));
		var result = completed == tcs.Task ? tcs.Task.Result : "timed out after 30 s";
		log.Observe ($"Play Services InstallProvider {result} in {sw.Elapsed.TotalMilliseconds:F0} ms; installed={(global::Android.Gms.Net.CronetProviderInstaller.IsInstalled)}");
	}

	sealed class GmsCompletion (Action<global::Android.Gms.Tasks.Task> onComplete) : Java.Lang.Object, global::Android.Gms.Tasks.IOnCompleteListener
	{
		public void OnComplete (global::Android.Gms.Tasks.Task task) => onComplete (task);
	}
#endif

	static CronetMessageHandler CreateHandler (string provider, Action<CronetMessageHandler>? configure = null)
	{
		var handler = new CronetMessageHandler {
			ProviderPreference = [provider],
			AllowFallbackProvider = false,
		};
		configure?.Invoke (handler);
		return handler;
	}

	static async Task RunForProviderAsync (ProbeLog log, string provider)
	{
		log.Info ($"===== provider {provider} =====");

		using (var handler = CreateHandler (provider)) {
			var sw = Stopwatch.StartNew ();
			try {
				await handler.PrepareAsync ();
			} catch (Exception e) {
				log.Fail ($"[{provider}] PrepareAsync failed after {sw.Elapsed.TotalMilliseconds:F0} ms: {e.Message}");
				return;
			}
			log.Observe ($"[{provider}] PrepareAsync took {sw.Elapsed.TotalMilliseconds:F0} ms; engine provider='{handler.Provider?.Name}' version={handler.EngineVersion}");
			if (handler.Provider?.Name != provider) {
				log.Fail ($"[{provider}] engine was created by '{handler.Provider?.Name}' instead");
				return;
			}
		}

		if (ProbeOptions.RunInternet) {
			await Http3Async (log, provider, "https://cloudflare-quic.com/", expectHttp3: true);
			await Http3Async (log, provider, "https://www.dot.net/", expectHttp3: false);
		}
		if (ProbeOptions.RunLocal)
			await LocalServerAsync (log, provider);
	}

	static async Task Http3Async (ProbeLog log, string provider, string url, bool expectHttp3)
	{
		var uri = new Uri (url);
		using var handler = CreateHandler (provider, h => h.QuicHints.Add (new CronetQuicHint (uri.Host)));
		using var client = new HttpClient (handler) { DefaultRequestVersion = HttpVersion.Version30 };
		var protocols = new List<string> ();
		try {
			// Without a cached Alt-Svc entry the first request may race TCP; keep trying a few times.
			for (int i = 0; i < 4; i++) {
				using var response = await client.GetAsync (uri);
				var body = await response.Content.ReadAsStringAsync ();
				var protocol = CronetMessageHandler.GetNegotiatedProtocol (response) ?? "(none)";
				protocols.Add (protocol);
				log.Observe ($"[{provider}] GET {url} #{i + 1}: status={(int) response.StatusCode} negotiated='{protocol}' Version={response.Version} bytes={body.Length} alt-svc='{Header (response, "alt-svc")}'");
				if (protocol == "h3")
					break;
			}
		} catch (Exception e) {
			log.Fail ($"[{provider}] GET {url} failed: {Describe (e)}");
			return;
		}
		if (protocols.Contains ("h3"))
			log.Pass ($"[{provider}] HTTP/3 VERIFIED for {uri.Host} (negotiated 'h3')");
		else if (expectHttp3)
			log.Fail ($"[{provider}] {uri.Host} did not negotiate h3: {string.Join (",", protocols)}");
		else
			log.Observe ($"[{provider}] {uri.Host} did not negotiate h3: {string.Join (",", protocols)}");
	}

	static async Task LocalServerAsync (ProbeLog log, string provider)
	{
		var server = ProbeOptions.LocalServer;
		var serverUri = new Uri (server);

		await Check (log, provider, "GET over custom NSC trust anchor", async () => {
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			trustMode = TrustMode.Platform;
			int before = CronetServerCertificateValidation.InvocationCount;
			using var response = await client.GetAsync ($"{server}/hello");
			var body = await response.Content.ReadAsStringAsync ();
			Require (response.StatusCode == HttpStatusCode.OK && body == "hello", $"status={response.StatusCode} body='{body}'");
			return $"negotiated='{CronetMessageHandler.GetNegotiatedProtocol (response)}' callbackInvocations={CronetServerCertificateValidation.InvocationCount - before} lastPolicyErrors={lastPolicyErrors}";
		});

		await Check (log, provider, "request/response headers, user agent, gzip", async () => {
			using var handler = CreateHandler (provider, h => h.UserAgent = "Http3Probe/1.0");
			using var client = new HttpClient (handler);
			using var request = new HttpRequestMessage (HttpMethod.Get, $"{server}/headers");
			request.Headers.Add ("X-Probe", "value");
			request.Headers.Add ("Accept-Encoding", "gzip");
			using var response = await client.SendAsync (request);
			var body = await response.Content.ReadAsStringAsync ();
			Require (body.Contains ("x-probe: value") && body.Contains ("user-agent: Http3Probe/1.0"), body);
			return $"server saw: {body.Replace ('\n', ';')} contentEncodingExposed='{string.Join (",", response.Content.Headers.ContentEncoding)}'";
		});

		await Check (log, provider, "POST upload (known length) and chunked upload", async () => {
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			var payload = new byte [300_000];
			Random.Shared.NextBytes (payload);
			var expected = Convert.ToHexString (SHA256.HashData (payload)).ToLowerInvariant ();
			using var response = await client.PostAsync ($"{server}/sha256", new ByteArrayContent (payload) { Headers = { ContentType = new ("application/octet-stream") } });
			var hash = await response.Content.ReadAsStringAsync ();
			Require (hash == expected, $"known-length hash mismatch: {hash}");

			var chunked = new StreamContent (new NonSeekableStream (payload)) { Headers = { ContentType = new ("application/octet-stream") } };
			using var chunkedResponse = await client.PostAsync ($"{server}/sha256", chunked);
			var chunkedHash = await chunkedResponse.Content.ReadAsStringAsync ();
			Require (chunkedHash == expected, $"chunked hash mismatch: {chunkedHash}");
			return "server hashes match";
		});

		await Check (log, provider, "upload without Content-Type", async () => {
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			var content = new ByteArrayContent ([1, 2, 3]);
			try {
				using var response = await client.PostAsync ($"{server}/sha256", content);
				return $"unexpectedly accepted: {(int) response.StatusCode}";
			} catch (NotSupportedException e) {
				return $"NotSupportedException: {e.Message}";
			}
		});

		await Check (log, provider, "streamed response", async () => {
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			using var response = await client.GetAsync ($"{server}/stream?size=2000000", HttpCompletionOption.ResponseHeadersRead);
			using var stream = await response.Content.ReadAsStreamAsync ();
			var buffer = new byte [8192];
			long total = 0;
			int read, reads = 0;
			while ((read = await stream.ReadAsync (buffer)) > 0) {
				total += read;
				reads++;
			}
			Require (total == 2_000_000, $"read {total} bytes");
			return $"{total} bytes in {reads} reads";
		});

		await Check (log, provider, "redirects, method rewrite and cookies", async () => {
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			using var response = await client.PostAsync ($"{server}/redirect?code=302&to=/cookies", new StringContent ("x"));
			var body = await response.Content.ReadAsStringAsync ();
			Require (response.RequestMessage?.Method == HttpMethod.Get, $"method={response.RequestMessage?.Method}");
			Require (body.Contains ("probe=redirect"), $"cookie not sent after redirect: '{body}'");
			var stored = handler.CookieContainer.GetCookieHeader (serverUri);
			Require (stored.Contains ("probe=redirect"), $"container='{stored}'");
			return $"final={response.RequestMessage?.RequestUri?.AbsolutePath} cookies='{body}'";
		});

		await Check (log, provider, "AllowAutoRedirect=false", async () => {
			using var handler = CreateHandler (provider, h => h.AllowAutoRedirect = false);
			using var client = new HttpClient (handler);
			using var response = await client.GetAsync ($"{server}/redirect?code=307&to=/hello");
			Require ((int) response.StatusCode == 307, $"status={response.StatusCode}");
			return $"status=307 location={response.Headers.Location}";
		});

		await Check (log, provider, "cancellation mid-response", async () => {
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			using var cts = new CancellationTokenSource (TimeSpan.FromMilliseconds (500));
			var sw = Stopwatch.StartNew ();
			try {
				using var response = await client.GetAsync ($"{server}/slow", cts.Token);
				return "unexpectedly completed";
			} catch (OperationCanceledException) {
				return $"canceled after {sw.ElapsedMilliseconds} ms";
			}
		});

		await Check (log, provider, "public key pin (matching test CA SPKI)", async () => {
			var pin = SHA256.HashData (LoadTestCa ().PublicKey.ExportSubjectPublicKeyInfo ());
			using var handler = CreateHandler (provider, h => {
				h.BypassPublicKeyPinningForLocalTrustAnchors = false;
				h.PublicKeyPins.Add (new CronetPublicKeyPins (serverUri.Host, [pin], false, DateTimeOffset.UtcNow.AddDays (1)));
			});
			using var client = new HttpClient (handler);
			using var response = await client.GetAsync ($"{server}/hello");
			Require (response.StatusCode == HttpStatusCode.OK, $"status={response.StatusCode}");
			return "accepted";
		});

		await Check (log, provider, "public key pin (mismatched)", async () => {
			using var handler = CreateHandler (provider, h => {
				h.BypassPublicKeyPinningForLocalTrustAnchors = false;
				h.PublicKeyPins.Add (new CronetPublicKeyPins (serverUri.Host, [new byte [32]], false, DateTimeOffset.UtcNow.AddDays (1)));
			});
			using var client = new HttpClient (handler);
			return await ExpectSecureFailure (client, $"{server}/hello");
		});

		await Check (log, provider, "public key pin (mismatched, bypass for local anchors)", async () => {
			using var handler = CreateHandler (provider, h => {
				h.BypassPublicKeyPinningForLocalTrustAnchors = true;
				h.PublicKeyPins.Add (new CronetPublicKeyPins (serverUri.Host, [new byte [32]], false, DateTimeOffset.UtcNow.AddDays (1)));
			});
			using var client = new HttpClient (handler);
			using var response = await client.GetAsync ($"{server}/hello");
			return $"status={(int) response.StatusCode} (pin bypassed because the anchor is not a system root)";
		});

		await TrustCallbackAsync (log, provider, serverUri);
	}

	static async Task TrustCallbackAsync (ProbeLog log, string provider, Uri serverUri)
	{
		// 127.0.0.1 is outside the NSC domain-config, so the platform rejects the test CA there.
		var untrusted = new UriBuilder (serverUri) { Host = "127.0.0.1" }.Uri.ToString ().TrimEnd ('/');
		var trusted = serverUri.ToString ().TrimEnd ('/');

		await Check (log, provider, "untrusted chain with platform decision", async () => {
			trustMode = TrustMode.Platform;
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			return await ExpectSecureFailure (client, $"{untrusted}/hello") + $" lastPolicyErrors={lastPolicyErrors}";
		});

		await Check (log, provider, "managed callback accepts untrusted chain", async () => {
			trustMode = TrustMode.Accept;
			int before = CronetServerCertificateValidation.InvocationCount;
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			using var response = await client.GetAsync ($"{untrusted}/hello");
			var body = await response.Content.ReadAsStringAsync ();
			var calls = CronetServerCertificateValidation.InvocationCount - before;
			Require (body == "hello" && calls > 0, $"body='{body}' calls={calls}");
			return $"accepted by callback; invocations={calls} policyErrors={lastPolicyErrors}";
		});

		await Check (log, provider, "managed callback rejects trusted chain", async () => {
			trustMode = TrustMode.Reject;
			int before = CronetServerCertificateValidation.InvocationCount;
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			var result = await ExpectSecureFailure (client, $"{trusted}/hello");
			return $"{result}; invocations={CronetServerCertificateValidation.InvocationCount - before} policyErrors={lastPolicyErrors}";
		});

		await Check (log, provider, "verification result reuse within one engine", async () => {
			trustMode = TrustMode.Platform;
			int before = CronetServerCertificateValidation.InvocationCount;
			using var handler = CreateHandler (provider);
			using var client = new HttpClient (handler);
			for (int i = 0; i < 3; i++) {
				using var response = await client.GetAsync ($"{trusted}/hello");
				await response.Content.ReadAsStringAsync ();
			}
			return $"3 requests -> {CronetServerCertificateValidation.InvocationCount - before} callback invocations";
		});

		trustMode = TrustMode.Platform;
		log.Observe ($"[{provider}] name-mismatch flags seen by callback so far={observedNameMismatch}");
	}

	static async Task NoProviderAsync (ProbeLog log, IReadOnlyList<CronetProviderInfo> providers)
	{
		await Check (log, "none", "no usable provider", async () => {
			using var handler = new CronetMessageHandler {
				// Only accept a provider name that never exists to simulate an app without Cronet.
				ProviderPreference = ["Missing-Provider"],
				AllowFallbackProvider = false,
			};
			if (providers.Any (p => p.CanNegotiateHttp3)) {
				using var client = new HttpClient (handler);
				using var response = await client.GetAsync ("https://cloudflare-quic.com/");
				return $"providers exist, so preference only orders them: used '{handler.Provider?.Name}'";
			}
			try {
				await handler.PrepareAsync ();
				return $"unexpectedly created engine with '{handler.Provider?.Name}'";
			} catch (PlatformNotSupportedException e) {
				return $"PlatformNotSupportedException: {e.Message}";
			}
		});

		if (providers.Any (p => p.Kind == CronetProviderKind.Fallback)) {
			await Check (log, "fallback", "HttpURLConnection fallback provider (opt-in)", async () => {
				using var handler = new CronetMessageHandler {
					ProviderPreference = [CronetProvider.ProviderNameFallback],
					AllowFallbackProvider = true,
				};
				using var client = new HttpClient (handler);
				using var response = await client.GetAsync ("https://cloudflare-quic.com/");
				return $"provider='{handler.Provider?.Name}' negotiated='{CronetMessageHandler.GetNegotiatedProtocol (response)}' Version={response.Version}";
			});
		}
	}

	static bool OnValidateServerCertificate (CronetServerCertificateValidationContext context)
	{
		lastPolicyErrors = context.SslPolicyErrors;
		if ((context.SslPolicyErrors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
			Interlocked.Increment (ref observedNameMismatch);
		return trustMode switch {
			TrustMode.Accept => true,
			TrustMode.Reject => false,
			_ => (context.SslPolicyErrors & ~SslPolicyErrors.RemoteCertificateNameMismatch) == SslPolicyErrors.None,
		};
	}

	static async Task<string> ExpectSecureFailure (HttpClient client, string url)
	{
		try {
			using var response = await client.GetAsync (url);
			throw new ProbeException ($"unexpectedly succeeded: {(int) response.StatusCode}");
		} catch (HttpRequestException e) {
			Require (e.HttpRequestError == HttpRequestError.SecureConnectionError, Describe (e));
			return $"rejected: {Describe (e)}";
		}
	}

	static X509Certificate2 LoadTestCa ()
	{
		var context = global::Android.App.Application.Context;
		var id = context.Resources?.GetIdentifier ("test_ca", "raw", context.PackageName) ?? 0;
		using var stream = context.Resources?.OpenRawResource (id) ?? throw new ProbeException ("test_ca resource missing");
		using var reader = new StreamReader (stream);
		return X509Certificate2.CreateFromPem (reader.ReadToEnd ());
	}

	static async Task Check (ProbeLog log, string provider, string name, Func<Task<string>> probe)
	{
		try {
			log.Pass ($"[{provider}] {name}: {await probe ()}");
		} catch (Exception e) {
			log.Fail ($"[{provider}] {name}: {Describe (e)}");
		}
	}

	static void Require (bool condition, string message)
	{
		if (!condition)
			throw new ProbeException (message);
	}

	static string Describe (Exception e)
	{
		var sb = new StringBuilder ($"{e.GetType ().Name}");
		if (e is HttpRequestException h)
			sb.Append ($"({h.HttpRequestError})");
		sb.Append (": ").Append (e.Message);
		if (e.InnerException is { } inner)
			sb.Append (" <- ").Append (Describe (inner));
		return sb.ToString ();
	}

	static string Header (HttpResponseMessage response, string name) =>
		response.Headers.TryGetValues (name, out var values) ? string.Join (",", values) : "";

	static bool IsDefined (string symbol) => symbol switch {
#if CRONET_EMBEDDED
		"CRONET_EMBEDDED" => true,
#endif
#if CRONET_PLAY_SERVICES
		"CRONET_PLAY_SERVICES" => true,
#endif
		_ => false,
	};

	sealed class ProbeException (string message) : Exception (message);

	sealed class NonSeekableStream (byte[] data) : Stream
	{
		readonly MemoryStream inner = new (data);
		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException ();
		public override long Position { get => throw new NotSupportedException (); set => throw new NotSupportedException (); }
		public override void Flush () { }
		public override int Read (byte[] buffer, int offset, int count) => inner.Read (buffer, offset, count);
		public override long Seek (long offset, SeekOrigin origin) => throw new NotSupportedException ();
		public override void SetLength (long value) => throw new NotSupportedException ();
		public override void Write (byte[] buffer, int offset, int count) => throw new NotSupportedException ();
	}
}
