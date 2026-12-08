# HTTP/3 on Android with Cronet (experiment)

An opt-in `HttpMessageHandler` (`Xamarin.Android.Net.Cronet`) built on [Cronet](https://developer.android.com/develop/connectivity/cronet),
plus a .NET MAUI probe app (`Http3Probe`) that performs real HTTP/3 requests and reports the protocol
that was actually negotiated (`UrlResponseInfo.NegotiatedProtocol`), not the requested `HttpRequestMessage.Version`.

Cronet is the HTTP/3 (QUIC) implementation. Conscrypt is only TLS and does not provide HTTP/3.

All interop uses the `Xamarin.Chromium.CroNet.Api` bindings, managed subclasses of Java types (Java callable
wrappers generated from `[Register]`), and one small `AndroidJavaSource` class. There are no hand-written
P/Invokes, `UnmanagedCallersOnly` callbacks, or request serialization.

## Layout

| Path | Purpose |
|---|---|
| `Xamarin.Android.Net.Cronet/` | The handler, provider discovery, error mapping, and the trust-callback experiment |
| `Http3Probe/` | MAUI app that runs all probes and logs results to logcat (tag `Http3Probe`) |
| `Http3Probe/GenerateTestCertificates.sh` | Creates a throwaway test CA and server certificate under `obj/<Flavor>/test-certificates/` at build time; nothing is committed |
| `TestServer/server.py` | Local HTTPS server for the trust, redirect, upload and streaming probes |
| `run-probe.sh` | Starts the app on a device, waits for `DONE`, and prints the probe log |

## Running

The sample uses the installed .NET Android and MAUI workloads (not the in-tree SDK), and only the
repository's NuGet feeds:

```bash
cd samples/Http3Cronet
F=Both   # Embedded | PlayServices | Both | None
adb -s <serial> uninstall net.dot.android.http3cronet   # needed when switching flavors (Fast Deployment keeps old assemblies)
(cd Http3Probe && dotnet build -t:Install -p:CronetProvider=$F -p:Device=<serial> --configfile ../../../NuGet.config)
python3 TestServer/server.py Http3Probe/obj/$F/test-certificates 8443 &   # must use the same flavor's certificates
./run-probe.sh <serial>
```

`CronetProvider` selects which implementations are packaged:

* `Embedded`: the app-packaged Cronet (`libcronet` + Java implementation).
* `PlayServices`: the Google Play Services provider.
* `Both`: both of the above.
* `None`: only the Cronet API, so there is no provider.

## Observed results

Observed on emulator-5556: Android 15 (API 35), arm64, Google Play, MonoVM, .NET Android workload 37.2.31.

The app-packaged provider was Cronet 119.0.6045.31. The Play Services provider was Cronet 126.0.6452.4.
Every flavor finished with `DONE failures=0`.

| Probe | Play Services | App-packaged | None |
|---|---|---|---|
| `https://cloudflare-quic.com/`, first request | `h3` (HTTP/3 verified) | `h3` (HTTP/3 verified) | n/a |
| `https://www.dot.net/`, 4 requests | `h2` every time | `h2` every time | n/a |
| Provider presence check (`CronetProviders.GetProviders`) | 42–100 ms (first call, IPC to GMS) | 4–5 ms | 3 ms, empty list |
| `PrepareAsync` (engine creation) | 56–84 ms | 12–50 ms | `PlatformNotSupportedException` |
| Custom trust anchor from Network Security Config (`localhost`) | pass | pass | n/a |
| Request/response headers, `User-Agent`, gzip | pass (decoded transparently) | pass | n/a |
| Known-length and chunked upload | pass | pass | n/a |
| Upload without `Content-Type` | `NotSupportedException` | same | n/a |
| 2 MB streamed response | pass | pass | n/a |
| Redirects (POST→GET), cookies, `AllowAutoRedirect=false` → 307 | pass | pass | n/a |
| Cancellation mid-response | pass | pass | n/a |
| Public key pins: match / mismatch / local-anchor bypass | accept / `ERR_SSL_PINNED_KEY_NOT_IN_CERT_CHAIN` / accept | same | n/a |
| Managed validation callback: platform rejects untrusted chain | `ERR_CERT_AUTHORITY_INVALID`, callback saw `RemoteCertificateChainErrors` | same | n/a |
| Managed validation callback accepts an untrusted chain | accepted | accepted | n/a |
| Managed validation callback rejects a trusted chain | `ERR_CERT_AUTHORITY_INVALID` | same | n/a |
| Callback invocations for 3 requests on one engine | 1 (Chromium caches the result) | 1 | n/a |

Not verified:

* A physical device.
* CoreCLR or NativeAOT.
* API levels below 35.
* Devices without Google Play.
* Release or trimmed builds.
* Whether a host-name mismatch can be overridden by the callback. No probe produced a name mismatch.

## `HttpClientHandler` capability map

| Capability | Status | Notes |
|---|---|---|
| HTTP/3, HTTP/2, HTTP/1.1 | ✅ | Cronet decides the protocol per connection. `EnableQuic`, `EnableHttp2` and `QuicHints` (to skip Alt-Svc discovery) are engine-wide. The response's `Version` reflects the negotiated protocol. `GetNegotiatedProtocol` returns the raw ALPN string. |
| `HttpVersionPolicy.RequestVersionExact` | ❌ | The protocol is chosen per engine, not per request, so this throws `NotSupportedException`. |
| Sync `Send` | ❌ | Async only. |
| Headers, methods, request body (fixed length and chunked) | ✅ | Cronet requires a `Content-Type` on requests with a body. |
| Response streaming and cancellation | ✅ | |
| `AutomaticDecompression` | ⚠️ always on | Cronet always decodes gzip/deflate (and Brotli when `EnableBrotli`) and hides `Content-Encoding`. |
| `AllowAutoRedirect`, `MaxAutomaticRedirections`, method rewrite | ✅ | Implemented in managed code by starting a new `UrlRequest`, so cookies and `Authorization` are recomputed per origin. A surfaced 3xx has an empty body, because Cronet cannot read redirect bodies. |
| `UseCookies` / `CookieContainer` | ✅ | Managed; Cronet's own cookie store is not used. |
| `Proxy` / `UseProxy` | ❌ not implemented (Cronet 119 API) | Not a general Cronet limitation: newer Cronet has a public proxy API, but the 119 API bindings compiled against here (for both providers) don't include it, and newer bindings can't be restored from the repository feeds (see below). Proxy behavior was not tested with either provider. |
| `Credentials`, `PreAuthenticate`, NTLM/Negotiate | ❌ | Not exposed by Cronet's public API. Basic/Bearer via headers works. |
| `ClientCertificates` | ❌ | No client-certificate API in public Cronet. |
| `SslProtocols`, `CipherSuitesPolicy`, `CheckCertificateRevocationList` | ❌ | Chromium controls TLS; QUIC always uses TLS 1.3. |
| Custom trust anchors | ✅ | Use the app's Network Security Config (`<trust-anchors>`), which both providers honor. |
| Certificate pinning | ✅ | `PublicKeyPins` (Cronet HPKP-style pins). Pins can't be set for IP-literal hosts. By default they are bypassed for user-added anchors (`BypassPublicKeyPinningForLocalTrustAnchors`). |
| `ServerCertificateCustomValidationCallback` | ⚠️ experimental, process-wide | See the next section. |
| `MaxConnectionsPerServer`, timeouts, connection lifetime | ❌ | Owned by Chromium's network stack. Use `HttpClient.Timeout` and cancellation. |

### Server certificate validation callback

Cronet's public `UrlRequest` API has no per-request certificate callback. The callback is reached through
Chromium's own verifier.

**How it works.** Chromium's Java `X509Util` obtains its trust manager from
`TrustManagerFactory.getInstance("PKIX")` and calls it through `X509TrustManagerExtensions`.
`X509TrustManagerExtensions` reflects on the public method
`List checkServerTrusted(X509Certificate[], String, String)`.

`CronetServerCertificateValidation.Install(callback)` inserts a top-priority JCA provider. Its PKIX trust
manager does the following:

1. Delegates to the platform trust manager, so the Network Security Config still applies.
2. Passes a `CronetServerCertificateValidationContext` to the callback. The context contains the host,
   an `X509Certificate2`, an `X509Chain` and `SslPolicyErrors`.
3. Lets the callback either accept a chain the platform rejected, or reject a chain the platform accepted.

**Observed with both providers.** The Play Services implementation runs in its own class loader but
still resolves `TrustManagerFactory` through the app process's JCA providers.

**Limitations:**

* The callback is process-wide, not per handler.
* It must be installed before the first certificate verification, because `X509Util` caches its trust
  manager.
* Chromium caches verification results per engine, so the callback is not invoked for every request.
* It runs on Cronet's network thread, so it must not block.
* It also changes the default PKIX trust manager for other in-process TLS clients that use the default
  algorithm. Only the default (system + Network Security Config) trust is wrapped.

This relies on Chromium implementation details, not a public Cronet contract. A future provider could
stop using `X509TrustManagerExtensions`.

**Why `AndroidJavaSource`.** The host-aware overload is declared in a small Java base class
(`Java/HostAwareX509TrustManager.java`), and its generated binding is overridden in C#.

On this SDK, `[Export]` was tried first. It goes through the legacy `Mono.Android.Export` dynamic
callbacks, which have two problems:

* An escaping managed exception is fatal, because exceptions are not translated to Java.
* Raising a pending Java exception manually aborts under CheckJNI, because the wrapper then copies the
  `X509Certificate[]` argument back with `JNIEnv.CopyArray`.

Rejecting a certificate requires throwing `CertificateException` to Java, and the generated binding
connector (`JniMarshal.SafeInvokeFunc`) does that correctly.

`main` replaced legacy `Mono.Android.Export` with the trimmable type map (#13111), so `[Export]` exception
semantics depend on the SDK version.

## Providers, readiness and initialization

* **Presence is cheap and synchronous, readiness is not.** `CronetProviders.GetProviders()` lists the
  providers and whether they are enabled. For Play Services, `CronetProviderInstaller.InstallProvider` can
  install or update the provider asynchronously; it took 32–51 ms when the provider was already installed.
* Presence does not guarantee that an engine can be built. `PrepareAsync()` builds the engine on a
  background thread; the first `SendAsync` does this implicitly.
* No provider guarantees HTTP/3 to a particular host. HTTP/3 depends on the server advertising `h3` (or a
  `QuicHint`) and on UDP reachability, and Cronet silently uses HTTP/2 or HTTP/1.1 otherwise. www.dot.net
  never negotiated `h3` in these runs.
* **No startup initialization is required.** Engines are created lazily. The only ordering constraint is
  the trust callback: install it before the first request.
* Calling `PrepareAsync` early (e.g. right after startup) hides the 12–84 ms engine creation from the first
  request.
* `ProviderPreference` orders providers, and `AllowFallbackProvider` controls whether Cronet's Java-only
  fallback provider (no QUIC) may be used. With no provider, `PrepareAsync`/`SendAsync` throw
  `PlatformNotSupportedException`; callers can then fall back to `AndroidMessageHandler`/`SocketsHttpHandler`.

## Packaging findings

These apply to any library that ships this handler.

* **Do not preload `libcronet` at runtime startup.** .NET for Android preloads native libraries that export
  `JNI_OnLoad`. `libcronet`'s `JNI_OnLoad` waits for Cronet's init thread, so preloading it deadlocks the
  main thread (ANR).
  * Fix: `<AndroidNativeLibraryNoJniPreload Include="libcronet.<version>.so" />`. A shipped library would
    put this in `buildTransitive`.
* **Do not bind Cronet implementation classes.** The Play Services provider loads `org.chromium.net.impl.*`
  in its own class loader. The managed bindings for those classes (from `Xamarin.Chromium.CroNet.Embedded`
  and `.Common`) make the type map create peers whose `jclass` comes from the app class loader, and CheckJNI
  aborts.
  * Fix: the probe references those packages with `ExcludeAssets="compile;runtime"` and adds their `.aar`s as
    `AndroidLibrary Bind="false"`.
  * `ExcludeAssets` also applies to transitive dependencies, so `Xamarin.Protobuf.JavaLite` must be
    referenced explicitly.
* **Version limits.** The repository feeds (no nuget.org) only allow Cronet bindings 119.6045.31.9 and
  Play Services Cronet 118.1.0.7. Newer versions need the missing `Xamarin.Chromium.CroNet.Shared`, and the
  `HttpEngine` native provider package is also unavailable.
  * `libcronet` 119 isn't 16 KB page aligned (XA0141 warning), and it lacks the proxy API.
