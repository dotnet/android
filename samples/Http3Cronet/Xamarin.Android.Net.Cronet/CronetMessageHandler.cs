using System.Net;
using Java.Util.Concurrent;
using Xamarin.Chromium.CroNet;

namespace Xamarin.Android.Net;

public sealed record CronetQuicHint (string Host, int Port = 443, int AlternatePort = 443);

public sealed record CronetPublicKeyPins (string Host, IReadOnlyList<byte[]> Sha256Pins, bool IncludeSubdomains, DateTimeOffset Expiration);

/// <summary>
/// Opt-in <see cref="HttpMessageHandler"/> backed by a Cronet engine, which can negotiate HTTP/3 (QUIC).
/// The engine is created lazily on first use (or by <see cref="PrepareAsync"/>); configuration
/// properties are frozen once that happens.
/// </summary>
public sealed class CronetMessageHandler : HttpMessageHandler
{
	/// <summary>The raw ALPN/protocol string Cronet reported for the final response, e.g. "h3", "h2", "http/1.1".</summary>
	public static readonly HttpRequestOptionsKey<string> NegotiatedProtocolKey = new ("Xamarin.Android.Net.Cronet.NegotiatedProtocol");

	readonly object engineLock = new ();
	readonly SemaphoreSlim prepareGate = new (1, 1);
	CronetEngine? engine;
	IExecutorService? executor;
	CronetProviderInfo? provider;
	int activeRequests;
	bool disposed;

	bool enableQuic = true;
	bool enableHttp2 = true;
	bool enableBrotli = true;
	bool allowFallbackProvider;
	bool bypassPinningForLocalTrustAnchors = true;
	bool allowAutoRedirect = true;
	int maxAutomaticRedirections = 50;
	bool useCookies = true;
	CookieContainer cookieContainer = new ();
	string? userAgent;
	IReadOnlyList<string> providerPreference = [CronetProvider.ProviderNameAppPackaged, CronetProviders.PlayServicesProviderName];

	public bool EnableQuic { get => enableQuic; set => Set (ref enableQuic, value); }
	public bool EnableHttp2 { get => enableHttp2; set => Set (ref enableHttp2, value); }
	public bool EnableBrotli { get => enableBrotli; set => Set (ref enableBrotli, value); }
	public bool AllowFallbackProvider { get => allowFallbackProvider; set => Set (ref allowFallbackProvider, value); }
	public bool BypassPublicKeyPinningForLocalTrustAnchors { get => bypassPinningForLocalTrustAnchors; set => Set (ref bypassPinningForLocalTrustAnchors, value); }
	public bool AllowAutoRedirect { get => allowAutoRedirect; set => Set (ref allowAutoRedirect, value); }
	public int MaxAutomaticRedirections {
		get => maxAutomaticRedirections;
		set {
			ArgumentOutOfRangeException.ThrowIfNegativeOrZero (value);
			Set (ref maxAutomaticRedirections, value);
		}
	}
	public bool UseCookies { get => useCookies; set => Set (ref useCookies, value); }
	public CookieContainer CookieContainer {
		get => cookieContainer;
		set {
			ArgumentNullException.ThrowIfNull (value);
			Set (ref cookieContainer, value);
		}
	}
	public string? UserAgent { get => userAgent; set => Set (ref userAgent, value); }


	/// <summary>Provider names, most preferred first. Enabled providers not listed are used afterwards.</summary>
	public IReadOnlyList<string> ProviderPreference { get => providerPreference; set => Set (ref providerPreference, value); }

	public IList<CronetQuicHint> QuicHints { get; } = new List<CronetQuicHint> ();
	public IList<CronetPublicKeyPins> PublicKeyPins { get; } = new List<CronetPublicKeyPins> ();

	/// <summary>The provider chosen when the engine was created, or <c>null</c> before then.</summary>
	public CronetProviderInfo? Provider => provider;
	public string? EngineVersion { get; private set; }

	public static string? GetNegotiatedProtocol (HttpResponseMessage response) =>
		response.RequestMessage?.Options.TryGetValue (NegotiatedProtocolKey, out var value) == true ? value : null;

	/// <summary>
	/// Creates the engine on a background thread so that the first request doesn't pay for it.
	/// Throws <see cref="PlatformNotSupportedException"/> when no usable provider exists.
	/// </summary>
	public async Task PrepareAsync (CancellationToken cancellationToken = default)
	{
		await prepareGate.WaitAsync (cancellationToken).ConfigureAwait (false);
		try {
			if (engine is null)
				await Task.Run (EnsureEngine, cancellationToken).ConfigureAwait (false);
		} finally {
			prepareGate.Release ();
		}
	}

	protected override HttpResponseMessage Send (HttpRequestMessage request, CancellationToken cancellationToken) =>
		throw new NotSupportedException ("CronetMessageHandler only supports asynchronous requests.");

	protected override async Task<HttpResponseMessage> SendAsync (HttpRequestMessage request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull (request);
		cancellationToken.ThrowIfCancellationRequested ();

		var uri = request.RequestUri ?? throw new InvalidOperationException ("The request has no RequestUri.");
		if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
			throw new NotSupportedException ($"Only absolute http and https URIs are supported: '{uri}'.");
		if (request.VersionPolicy == HttpVersionPolicy.RequestVersionExact)
			throw new NotSupportedException ("Cronet selects the protocol per engine, so HttpVersionPolicy.RequestVersionExact cannot be honored.");

		if (engine is null)
			await PrepareAsync (cancellationToken).ConfigureAwait (false);

		CronetEngine currentEngine;
		IExecutorService currentExecutor;
		lock (engineLock) {
			ObjectDisposedException.ThrowIf (disposed, this);
			currentEngine = engine ?? throw new InvalidOperationException ("The Cronet engine was not created.");
			currentExecutor = executor ?? throw new InvalidOperationException ("The Cronet executor was not created.");
			activeRequests++;
		}

		var operation = new CronetRequestOperation (this, request, currentExecutor, OnRequestCompleted);
		try {
			return await operation.StartAsync (currentEngine, cancellationToken).ConfigureAwait (false);
		} catch {
			operation.Complete ();
			throw;
		}
	}

	internal void StoreCookies (Uri uri, UrlResponseInfo info)
	{
		if (!useCookies)
			return;
		var headers = info.AllHeaders;
		if (headers is null)
			return;
		foreach (var header in headers) {
			if (!string.Equals (header.Key, "Set-Cookie", StringComparison.OrdinalIgnoreCase))
				continue;
			foreach (var value in header.Value) {
				try {
					cookieContainer.SetCookies (uri, value);
				} catch (CookieException) {
					// Same as SocketsHttpHandler: invalid cookies are ignored.
				}
			}
		}
	}

	internal string? GetCookieHeader (Uri uri)
	{
		if (!useCookies)
			return null;
		var header = cookieContainer.GetCookieHeader (uri);
		return string.IsNullOrEmpty (header) ? null : header;
	}

	void OnRequestCompleted ()
	{
		CronetEngine? engineToShutdown = null;
		IExecutorService? executorToShutdown = null;
		lock (engineLock) {
			activeRequests--;
			if (disposed && activeRequests == 0)
				TakeEngine (out engineToShutdown, out executorToShutdown);
		}
		Shutdown (engineToShutdown, executorToShutdown);
	}

	void EnsureEngine ()
	{
		lock (engineLock) {
			ObjectDisposedException.ThrowIf (disposed, this);
			if (engine is not null)
				return;

			var failures = new List<string> ();
			foreach (var candidate in OrderProviders (CronetProviders.GetJavaProviders (null))) {
				var info = CronetProviders.ToInfo (candidate);
				try {
					using var builder = candidate.CreateBuilder () ?? throw new InvalidOperationException ("CreateBuilder returned null.");
					Configure (builder);
					engine = builder.Build () ?? throw new InvalidOperationException ("Build returned null.");
					provider = info;
					EngineVersion = engine.VersionString;
					executor = Executors.NewSingleThreadExecutor ();
					return;
				} catch (Exception e) when (e is Java.Lang.Throwable or InvalidOperationException) {
					failures.Add ($"{info.Name}: {e.Message}");
				} finally {
					candidate.Dispose ();
				}
			}

			var details = failures.Count == 0 ? "no enabled providers were found" : string.Join ("; ", failures);
			throw new PlatformNotSupportedException ($"No usable Cronet provider is available ({details}). Package Xamarin.Chromium.CroNet.Embedded or install the Google Play Services provider.");
		}
	}

	IEnumerable<CronetProvider> OrderProviders (IList<CronetProvider> providers)
	{
		var usable = new List<CronetProvider> ();
		foreach (var p in providers) {
			if (p.IsEnabled && (allowFallbackProvider || p.Name != CronetProvider.ProviderNameFallback))
				usable.Add (p);
			else
				p.Dispose ();
		}
		int Rank (CronetProvider p)
		{
			for (int i = 0; i < providerPreference.Count; i++) {
				if (providerPreference [i] == p.Name)
					return i;
			}
			return p.Name == CronetProvider.ProviderNameFallback ? int.MaxValue : providerPreference.Count;
		}
		return usable.OrderBy (Rank);
	}

	void Configure (CronetEngine.Builder builder)
	{
		builder.EnableQuic (enableQuic);
		builder.EnableHttp2 (enableHttp2);
		builder.EnableBrotli (enableBrotli);
		builder.EnablePublicKeyPinningBypassForLocalTrustAnchors (bypassPinningForLocalTrustAnchors);
		if (userAgent is not null)
			builder.SetUserAgent (userAgent);
		foreach (var hint in QuicHints)
			builder.AddQuicHint (hint.Host, hint.Port, hint.AlternatePort);
		foreach (var pins in PublicKeyPins) {
			using var expiration = new Java.Util.Date (pins.Expiration.ToUnixTimeMilliseconds ());
			builder.AddPublicKeyPins (pins.Host, pins.Sha256Pins.ToList (), pins.IncludeSubdomains, expiration);
		}
	}

	void Set<T> (ref T field, T value)
	{
		lock (engineLock) {
			ObjectDisposedException.ThrowIf (disposed, this);
			if (engine is not null)
				throw new InvalidOperationException ("This handler has already created its Cronet engine; properties can no longer be changed.");
			field = value;
		}
	}

	void TakeEngine (out CronetEngine? currentEngine, out IExecutorService? currentExecutor)
	{
		currentEngine = engine;
		currentExecutor = executor;
		engine = null;
		executor = null;
	}

	static void Shutdown (CronetEngine? engine, IExecutorService? executor)
	{
		if (engine is not null) {
			try {
				engine.Shutdown ();
			} catch (Java.Lang.IllegalStateException) {
				// Requests may still be draining inside Cronet; let the engine be collected.
			}
			engine.Dispose ();
		}
		if (executor is not null) {
			executor.Shutdown ();
			executor.Dispose ();
		}
	}

	protected override void Dispose (bool disposing)
	{
		if (disposing) {
			CronetEngine? engineToShutdown = null;
			IExecutorService? executorToShutdown = null;
			lock (engineLock) {
				if (!disposed) {
					disposed = true;
					if (activeRequests == 0)
						TakeEngine (out engineToShutdown, out executorToShutdown);
				}
			}
			Shutdown (engineToShutdown, executorToShutdown);
		}
		base.Dispose (disposing);
	}
}
