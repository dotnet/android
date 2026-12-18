using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Android.OS;
using Android.Runtime;
using Java.IO;
using Java.Net;
using Java.Security;
using Java.Security.Cert;
using Javax.Net.Ssl;
using JavaX509Certificate = Java.Security.Cert.X509Certificate;

namespace Xamarin.Android.Net
{
	/// <summary>
	/// A custom implementation of <see cref="System.Net.Http.HttpMessageHandler"/> which internally uses <see cref="Java.Net.HttpURLConnection"/>
	/// (or its HTTPS incarnation) to send HTTP requests.
	/// </summary>
	/// <remarks>
	/// <para>Instance of this class is used to configure <see cref="System.Net.Http.HttpClient"/> instance
	/// in the following way:
	///
	/// <example>
	/// var handler = new AndroidMessageHandler {
	///    UseCookies = true,
	///    AutomaticDecompression = DecompressionMethods.Deflate | DecompressionMethods.GZip,
	/// };
	///
	/// var httpClient = new HttpClient (handler);
	/// var response = httpClient.GetAsync ("http://example.com")?.Result as AndroidHttpResponseMessage;
	/// </example></para>
	/// <para>
	/// The class supports pre-authentication of requests albeit in a slightly "manual" way. Namely, whenever a request to a server requiring authentication
	/// is made and no authentication credentials are provided in the <see cref="PreAuthenticationData"/> property (which is usually the case on the first
	/// request), the <see cref="RequestNeedsAuthorization"/> property will return <c>true</c> and the <see cref="RequestedAuthentication"/> property will
	/// contain all the authentication information gathered from the server. The application must then fill in the blanks (i.e. the credentials) and re-send
	/// the request configured to perform pre-authentication. The reason for this manual process is that the underlying Java HTTP client API supports only a
	/// single, VM-wide, authentication handler which cannot be configured to handle credentials for several requests. AndroidMessageHandler, therefore, implements
	/// the authentication in managed .NET code. Message handler supports both Basic and Digest authentication. If an authentication scheme that's not supported
	/// by AndroidMessageHandler is requested by the server, the application can provide its own authentication module (<see cref="AuthenticationData"/>,
	/// <see cref="PreAuthenticationData"/>) to handle the protocol authorization.</para>
	/// <para>AndroidMessageHandler also supports requests to servers with "invalid" (e.g. self-signed) SSL certificates. Since this process is a bit convoluted using
	/// the Java APIs, AndroidMessageHandler defines two ways to handle the situation. First, easier, is to store the necessary certificates (either CA or server certificates)
	/// in the <see cref="TrustedCerts"/> collection or, after deriving a custom class from AndroidMessageHandler, by overriding one or more methods provided for this purpose
	/// (<see cref="ConfigureTrustManagerFactory"/>, <see cref="ConfigureKeyManagerFactory"/> and <see cref="ConfigureKeyStore"/>). The former method should be sufficient
	/// for most use cases, the latter allows the application to provide fully customized key store, trust manager and key manager, if needed. Note that the instance of
	/// AndroidMessageHandler configured to accept an "invalid" certificate from the particular server will most likely fail to validate certificates from other servers (even
	/// if they use a certificate with a fully validated trust chain) unless you store the CA certificates from your Android system in <see cref="TrustedCerts"/> along with
	/// the self-signed certificate(s).</para>
	/// </remarks>
	[Obsolete ("AndroidMessageHandler is obsolete. Use System.Net.Http.SocketsHttpHandler instead.")]
	public class AndroidMessageHandler : HttpMessageHandler
	{
		sealed class RequestRedirectionState
		{
			public Uri? NewUrl;
			public int RedirectCounter;
			public HttpMethod? Method;
			public bool MethodChanged;
		}

		/// <summary>
		/// Some requests require modification to the set of headers returned from the native client.
		/// However, the headers collection in it is immutable, so we need to perform the adjustments
		/// in CopyHeaders.  This class describes the necessary operations.
		/// </summary>
		sealed class ContentState
		{
			public bool? RemoveContentLengthHeader;

			/// <summary>
			/// If this is `true`, then `NewContentEncodingHeaderValue` is entirely ignored
			/// </summary>
			public bool? RemoveContentEncodingHeader;

			/// <summary>
			/// New 'Content-Encoding' header value. Ignored if not null and empty.
			/// </summary>
			public List<string>? NewContentEncodingHeaderValue;

			/// <summary>
			/// Reset the class to values that indicate there's no action to take.  MUST be
			/// called BEFORE any of the class members are assigned values and AFTER the state
			/// modification is applied
			/// </summary>
			public void Reset ()
			{
				RemoveContentEncodingHeader = null;
				RemoveContentLengthHeader = null;
				NewContentEncodingHeaderValue = null;
			}
		}

		/// <summary>
		/// Wraps the response body stream (a <see cref="BufferedStream"/> over the Java
		/// <see cref="HttpURLConnection"/>'s okhttp <c>InputStream</c>) so that disposing the
		/// <see cref="HttpResponseMessage"/> while a body read is still in flight on another thread does not
		/// corrupt the native stream.
		/// </summary>
		/// <remarks>
		/// <para>
		/// The problem this solves (https://github.com/dotnet/android/issues/12106):
		/// <see cref="HttpResponseMessage.Dispose()"/> can be called from any thread while a read is parked.
		/// This is how gRPC (and <c>HttpContent.ReadAsByteArrayAsync</c>, etc.) tear down a streaming call:
		/// they dispose the response rather than cancelling the individual read. <c>Dispose()</c> disposes the
		/// content, which calls <c>Close()</c> on this stream, which calls <c>Close()</c> on the Java
		/// <c>InputStream</c>.
		/// </para>
		/// <para>
		/// okhttp implements <c>InputStream.close()</c> on a chunked/fixed-length body by *draining* it: it
		/// issues another <c>read()</c> so the connection can be reused. okhttp's <c>AsyncTimeout</c> keeps a
		/// process-global list of active timeout nodes that each read enters and exits. If the drain-read runs
		/// while the original read is still parked in <c>AsyncTimeout.enter()</c>, the node is entered twice
		/// and okhttp throws "java.lang.IllegalStateException: Unbalanced enter/exit", crashing the process.
		/// </para>
		/// <para>
		/// The invariant that avoids it: NEVER call <c>Close()</c> on the underlying stream while a read is in
		/// flight. Note that a managed <see cref="CancellationToken"/> cannot by itself interrupt the blocking
		/// Java read; only <c>HttpURLConnection.Disconnect()</c> (closing the socket) makes a parked read throw
		/// and unwind.
		/// </para>
		/// <para>
		/// The "drain, then close" scheme implemented below mirrors the idiomatic Java/OkHttp pattern, where
		/// the reader thread owns <c>close()</c> (via try-with-resources) and a separate thread only *signals*
		/// cancellation via <c>Call.cancel()</c>/<c>HttpURLConnection.disconnect()</c> -- it never closes the
		/// stream:
		/// </para>
		/// <list type="bullet">
		///   <item><description>
		///     Every read/write/copy/flush brackets itself with <c>BeginUse()</c>/<c>EndUse()</c>, so we
		///     always know whether an inner-stream operation is in flight (<c>inUseCount</c>) and whether
		///     <c>Dispose()</c> has been requested (<c>disposeRequested</c>).
		///   </description></item>
		///   <item><description>
		///     The stream's <c>Dispose()</c> never closes the underlying stream while an operation is in flight. It records
		///     the request, cancels <c>abortCts</c> for exception mapping, and requests a background disconnect
		///     to abort the parked operation. That operation then unwinds on its own thread and, as the last
		///     one out, performs the close there
		///     (<c>EndUse</c> -> <c>DisposeCore</c>). <c>Dispose()</c> closes directly only when nothing is in
		///     flight. The stream's <c>Dispose()</c> therefore never waits for an in-flight operation to unwind.
		///     <see cref="AndroidHttpResponseMessage.Dispose(bool)"/> synchronously calls <c>Disconnect()</c> as an
		///     idempotent backstop, but likewise does not wait for the operation to finish.
		///   </description></item>
		///   <item><description>
		///     Cancellation (from <c>Dispose()</c> or the caller's own token) is turned into a background
		///     <c>HttpURLConnection.Disconnect()</c> -- see <c>RequestDisconnect</c> for why it must be
		///     backgrounded.
		///   </description></item>
		///   <item><description>
		///     We intentionally do NOT <c>Dispose()</c> the <see cref="HttpURLConnection"/> Java peer.
		///     Deleting its JNI global reference can race a still-unwinding native read and crash;
		///     <c>Disconnect()</c> already releases the socket and the peer is reclaimed on finalization.
		///     Avoiding peer disposal is what keeps this scheme free of any cross-thread handshake.
		///   </description></item>
		/// </list>
		/// </remarks>
		sealed class CancellationAwareResponseStream : Stream
		{
			readonly Stream stream;
			readonly HttpURLConnection httpConnection;
			readonly Action requestDisconnect;

			// Canceled by Dispose() so an in-flight operation can map the transport failure to cancellation.
			readonly CancellationTokenSource abortCts = new CancellationTokenSource ();

			// Guards the draining state machine (inUseCount / disposeRequested / disposed).
			readonly Lock stateLock = new ();
			int inUseCount;          // operations (read/write/copy/flush) currently in flight (normally 0 or 1)
			int disconnectRequested; // coalesces caller cancellation and Dispose() into one background disconnect
			bool disposeRequested;   // Dispose() called: reject new operations; close once the last one unwinds
			bool disposed;           // DisposeCore() has run (exactly once)

			public CancellationAwareResponseStream (Stream stream, HttpURLConnection httpConnection)
			{
				this.stream = stream ?? throw new ArgumentNullException (nameof (stream));
				this.httpConnection = httpConnection ?? throw new ArgumentNullException (nameof (httpConnection));
				requestDisconnect = RequestDisconnect;
			}

			public override bool CanRead => stream.CanRead;
			public override bool CanSeek => stream.CanSeek;
			public override bool CanWrite => stream.CanWrite;
			public override long Length => stream.Length;

			public override long Position {
				get => stream.Position;
				set {
					ThrowIfDisposed ();
					stream.Position = value;
				}
			}

			protected override void Dispose (bool disposing)
			{
				if (disposing) {
					bool abortInFlight;
					bool disposeNow;
					lock (stateLock) {
						bool firstDisposeRequest = !disposeRequested;
						disposeRequested = true;
						// Only close here if no operation is in flight. If one is, that operation owns the
						// close and runs DisposeCore() from EndUse() once it has unwound -- closing now would
						// race it. '!disposed' also makes a second Dispose() a no-op.
						abortInFlight = firstDisposeRequest && inUseCount != 0;
						disposeNow = inUseCount == 0 && !disposed;
						if (disposeNow)
							disposed = true;
					}

					if (disposeNow) {
						// Nothing is in flight (disposeRequested, set under the lock, now blocks new
						// operations), so there is no parked operation to abort -- close directly.
						DisposeCore ();
					} else if (abortInFlight) {
						// An operation is parked. Abort it so it unwinds promptly and then closes the stream
						// itself (EndUse -> DisposeCore). The abort only disconnects the socket, never the
						// managed stream, so it cannot collide with the operation.
						abortCts.Cancel ();
						RequestDisconnect ();
					}
				}

				base.Dispose (disposing);
			}

			public override void Flush () =>
				RunOperation (() => stream.Flush (), "Response body flush was canceled.");

			public override Task CopyToAsync (Stream destination, int bufferSize, CancellationToken cancellationToken) =>
				RunOperation (callerToken => stream.CopyToAsync (destination, bufferSize, callerToken), cancellationToken, "Response body read was canceled.");

			public override int Read (byte[] buffer, int offset, int count) =>
				RunOperation (() => stream.Read (buffer, offset, count), "Response body read was canceled.");

			public override Task<int> ReadAsync (byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
				ReadAsync (buffer.AsMemory (offset, count), cancellationToken).AsTask ();

			// StreamContent uses this overload on modern runtimes, so the wrapper must handle its ValueTask-based contract.
			public override async ValueTask<int> ReadAsync (Memory<byte> buffer, CancellationToken cancellationToken = default)
			{
				BeginUse ();
				try {
					cancellationToken.ThrowIfCancellationRequested ();

					// This is the streaming hot path. Register only the caller token needed to interrupt
					// the blocking Java read, and await the inner ValueTask directly. Dispose() uses the
					// stream-lifetime abort token and calls RequestDisconnect() itself.
					using (cancellationToken.Register (requestDisconnect, useSynchronizationContext: false)) {
						try {
							return await stream.ReadAsync (buffer, cancellationToken).ConfigureAwait (false);
						} catch (Exception ex) when (ShouldMapOperationToCancellation (ex, cancellationToken)) {
							throw new System.OperationCanceledException ("Response body read was canceled.", ex, GetCanceledToken (cancellationToken));
						}
					}
				} finally {
					EndUse ();
				}
			}

			public override long Seek (long offset, SeekOrigin origin)
			{
				ThrowIfDisposed ();
				return stream.Seek (offset, origin);
			}

			public override void SetLength (long value)
			{
				ThrowIfDisposed ();
				stream.SetLength (value);
			}

			public override void Write (byte[] buffer, int offset, int count) =>
				RunOperation (() => stream.Write (buffer, offset, count), "Response body write was canceled.");

			public override Task WriteAsync (byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
				WriteAsync (buffer.AsMemory (offset, count), cancellationToken).AsTask ();

			public override async ValueTask WriteAsync (ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
			{
				BeginUse ();
				try {
					cancellationToken.ThrowIfCancellationRequested ();
					using (cancellationToken.Register (requestDisconnect, useSynchronizationContext: false)) {
						try {
							await stream.WriteAsync (buffer, cancellationToken).ConfigureAwait (false);
						} catch (Exception ex) when (ShouldMapOperationToCancellation (ex, cancellationToken)) {
							throw new System.OperationCanceledException ("Response body write was canceled.", ex, GetCanceledToken (cancellationToken));
						}
					}
				} finally {
					EndUse ();
				}
			}

			/// <summary>
			/// Runs an inner-stream operation inside the drain-safety bracket: it counts as in-flight
			/// (<c>BeginUse</c>/<c>EndUse</c>), registers the caller token to abort a parked operation, and
			/// maps a caller- or dispose-caused transport exception to <see cref="OperationCanceledException"/>.
			/// </summary>
			async Task<T> RunOperation<T> (Func<CancellationToken, Task<T>> operation, CancellationToken callerToken, string canceledMessage)
			{
				BeginUse ();
				try {
					callerToken.ThrowIfCancellationRequested ();
					using (callerToken.Register (requestDisconnect, useSynchronizationContext: false)) {
						try {
							return await operation (callerToken).ConfigureAwait (false);
						} catch (Exception ex) when (ShouldMapOperationToCancellation (ex, callerToken)) {
							throw new System.OperationCanceledException (canceledMessage, ex, GetCanceledToken (callerToken));
						}
					}
				} finally {
					EndUse ();
				}
			}

			/// <summary>
			/// Void counterpart of <see cref="RunOperation{T}(Func{CancellationToken,Task{T}},CancellationToken,string)"/>, for operations that return no value.
			/// Delegates to the generic overload so the BeginUse/try/finally/EndUse bracket lives in exactly
			/// one place.
			/// </summary>
			Task RunOperation (Func<CancellationToken, Task> operation, CancellationToken callerToken, string canceledMessage) =>
				RunOperation<bool> (async operationToken => { await operation (operationToken).ConfigureAwait (false); return true; }, callerToken, canceledMessage);

			/// <summary>
			/// Synchronous, value-returning wrapper over <see cref="RunOperation{T}(Func{CancellationToken,Task{T}},CancellationToken,string)"/> for the synchronous
			/// <see cref="Stream"/> overrides, which carry no caller token. It uses the drain-safety bracket
			/// directly rather than allocating a completed task.
			/// </summary>
			T RunOperation<T> (Func<T> operation, string canceledMessage)
			{
				BeginUse ();
				try {
					try {
						return operation ();
					} catch (Exception ex) when (ShouldMapToCancellation (ex, abortCts.Token)) {
						throw new System.OperationCanceledException (canceledMessage, ex, abortCts.Token);
					}
				} finally {
					EndUse ();
				}
			}

			/// <summary>
			/// Synchronous, void counterpart of <see cref="RunOperation{T}(Func{T},string)"/>.
			/// </summary>
			void RunOperation (Action operation, string canceledMessage) =>
				RunOperation<bool> (() => { operation (); return true; }, canceledMessage);

			/// <summary>
			/// Returns the token that caused an operation to be aborted. The caller's token wins when caller
			/// cancellation races response disposal; otherwise this returns the stream-lifetime token canceled
			/// by <see cref="Dispose(bool)"/>.
			/// </summary>
			CancellationToken GetCanceledToken (CancellationToken callerToken)
			{
				if (callerToken.IsCancellationRequested)
					return callerToken;
				return abortCts.Token;
			}

			bool ShouldMapOperationToCancellation (Exception ex, CancellationToken callerToken) =>
				ShouldMapToCancellation (ex, callerToken) || ShouldMapToCancellation (ex, abortCts.Token);

			/// <summary>
			/// Start of an inner-stream operation (read/write/copy/flush). Throws if <c>Dispose()</c> has been
			/// requested so that operations started after (or racing) <c>Dispose()</c> observe
			/// <see cref="ObjectDisposedException"/>, per the <see cref="Stream"/> contract.
			/// </summary>
			void BeginUse ()
			{
				lock (stateLock) {
					if (disposeRequested)
						throw new ObjectDisposedException (nameof (CancellationAwareResponseStream));

					inUseCount++;
				}
			}

			/// <summary>
			/// End of an inner-stream operation. If <c>Dispose()</c> was requested while this was the last
			/// in-flight operation, close here -- on the operation's own thread, after it has fully unwound --
			/// which is the only point at which closing the underlying Java stream cannot collide with an
			/// operation.
			/// </summary>
			void EndUse ()
			{
				bool shouldDispose;
				lock (stateLock) {
					inUseCount--;
					shouldDispose = disposeRequested && inUseCount == 0 && !disposed;
					if (shouldDispose)
						disposed = true;
				}

				if (shouldDispose)
					DisposeCore ();
			}

			/// <summary>
			/// Aborts a parked read by disconnecting the socket. Dispatched to a background thread so
			/// <see cref="CancellationTokenSource.Cancel()"/> runs registered callbacks synchronously on the
			/// caller -- which in the motivating gRPC scenario may be the UI thread -- without making that
			/// cancellation callback perform the disconnect itself. <c>Disconnect()</c> is allowed on the UI
			/// thread, but queueing it keeps cancellation responsive.
			/// </summary>
			void RequestDisconnect ()
			{
				if (Interlocked.Exchange (ref disconnectRequested, 1) != 0)
					return;

				Task.Run (() => {
					try {
						httpConnection.Disconnect ();
					} catch (Exception ex) {
						Logger.Log (LogLevel.Info, LOG_APP, $"Disconnection exception: {ex}");
					}
				});
			}

			/// <summary>
			/// The actual teardown. Runs exactly once (guarded by <c>disposed</c>) and only when no operation
			/// is in flight, so calling <c>Close()</c> on the Java stream here cannot trigger the "Unbalanced
			/// enter/exit" drain-read race described above. It is always reached: when <c>Dispose()</c> sets
			/// <c>disposeRequested</c>, either <c>Dispose()</c> runs it (nothing in flight) or the last
			/// <c>EndUse()</c> does (once the final operation unwinds) -- so the stream and socket are never
			/// leaked.
			/// </summary>
			void DisposeCore ()
			{
				try {
					stream.Dispose ();
				} catch (Exception ex) {
					Logger.Log (LogLevel.Info, LOG_APP, $"Response stream close exception: {ex}");
				}

				try {
					// Release the socket. We deliberately do not Dispose() the HttpURLConnection Java peer:
					// deleting its JNI global reference can race a still-unwinding native read and crash. The
					// peer is reclaimed on finalization.
					httpConnection.Disconnect ();
				} catch (Exception ex) {
					Logger.Log (LogLevel.Info, LOG_APP, $"Disconnection exception: {ex}");
				}

				// 'abortCts' is intentionally not disposed: Dispose() calls abortCts.Cancel() outside the
				// lock, so disposing it here would race that Cancel() (and a double Dispose()) and throw
				// ObjectDisposedException. It holds no timer or unmanaged resource, so the GC reclaims it.
			}

			void ThrowIfDisposed ()
			{
				lock (stateLock) {
					if (disposeRequested)
						throw new ObjectDisposedException (nameof (CancellationAwareResponseStream));
				}
			}
		}

		static bool ShouldMapToCancellation (Exception ex, CancellationToken cancellationToken)
		{
			return cancellationToken.IsCancellationRequested &&
				ex is global::System.IO.IOException
					or Java.IO.IOException
					or InvalidDataException
					or ObjectDisposedException
					or WebException;
		}

		const string LOG_APP = Logger.NetLogTag;

		const string GZIP_ENCODING = "gzip";
		const string DEFLATE_ENCODING = "deflate";
		const string BROTLI_ENCODING = "br";
		const string IDENTITY_ENCODING = "identity";
		const string ContentEncodingHeaderName = "Content-Encoding";
		const string ContentLengthHeaderName = "Content-Length";

		static readonly IDictionary<string, string> headerSeparators = new Dictionary<string, string> {
			["User-Agent"] = " ",
		};

		static readonly HashSet <string> known_content_headers = new HashSet <string> (StringComparer.OrdinalIgnoreCase) {
			"Allow",
			"Content-Disposition",
			ContentEncodingHeaderName,
			"Content-Language",
			ContentLengthHeaderName,
			"Content-Location",
			"Content-MD5",
			"Content-Range",
			"Content-Type",
			"Expires",
			"Last-Modified"
		};

		CookieContainer? _cookieContainer;
		DecompressionMethods _decompressionMethods;
		IAndroidAuthenticationModule []? authModules;

		bool disposed;
		bool started;

		// Now all hail Java developers! Get this... HttpURLClient defaults to accepting AND
		// uncompressing the gzip content encoding UNLESS you set the Accept-Encoding header to ANY
		// value. So if we set it to 'gzip' below we WILL get gzipped stream but HttpURLClient will NOT
		// uncompress it any longer, doh. And they don't support 'deflate' so we need to handle it ourselves.
		bool decompress_here => _acceptEncoding is not null && _acceptEncoding != IDENTITY_ENCODING;
		string? _acceptEncoding;

		/// <summary>
		/// Gets a value indicating whether the handler supports automatic response content decompression.
		/// Always returns <see langword="true"/> for <see cref="AndroidMessageHandler"/>.
		/// </summary>
		public bool SupportsAutomaticDecompression => true;

		/// <summary>
		/// Gets a value indicating whether the handler supports proxy settings.
		/// Always returns <see langword="true"/> for <see cref="AndroidMessageHandler"/>.
		/// </summary>
		public bool SupportsProxy => true;

		/// <summary>
		/// Gets a value indicating whether the handler supports configuration settings for the
		/// <see cref="AllowAutoRedirect"/> and <see cref="MaxAutomaticRedirections"/> properties.
		/// Always returns <see langword="true"/> for <see cref="AndroidMessageHandler"/>.
		/// </summary>
		public bool SupportsRedirectConfiguration => true;

		/// <summary>
		/// Gets or sets the type of decompression method used by the handler for automatic
		/// decompression of the HTTP content response.
		/// </summary>
		/// <remarks>
		/// Supported methods are <see cref="DecompressionMethods.GZip"/>,
		/// <see cref="DecompressionMethods.Deflate"/>, and <see cref="DecompressionMethods.Brotli"/>.
		/// Set to <see cref="DecompressionMethods.None"/> to disable automatic decompression.
		/// </remarks>
		public DecompressionMethods AutomaticDecompression
		{
			get => _decompressionMethods;
			set
			{
				CheckDisposedOrStarted ();

				_decompressionMethods = value;
				_acceptEncoding = null;

				if (value == DecompressionMethods.None) {
					_acceptEncoding = IDENTITY_ENCODING;
				} else {
					if ((value & DecompressionMethods.GZip) != 0) {
						_acceptEncoding = GZIP_ENCODING;
					}

					if ((value & DecompressionMethods.Deflate) != 0) {
						_acceptEncoding = _acceptEncoding is null ? DEFLATE_ENCODING : $"{_acceptEncoding}, {DEFLATE_ENCODING}";
					}

					if ((value & DecompressionMethods.Brotli) != 0) {
						_acceptEncoding = _acceptEncoding is null ? BROTLI_ENCODING : $"{_acceptEncoding}, {BROTLI_ENCODING}";
					}
				}
			}
		}

		/// <summary>
		/// Gets or sets the cookie container used to store server cookies.
		/// </summary>
		/// <exception cref="ArgumentNullException">The value specified is <see langword="null"/>.</exception>
		public CookieContainer CookieContainer
		{
			get => _cookieContainer ?? (_cookieContainer = new CookieContainer ());
			set
			{
				if (value == null)
					throw new ArgumentNullException(nameof(value));

				_cookieContainer = value;
			}
		}

		// NOTE: defaults here are based on:
		// https://github.com/dotnet/runtime/blob/f3b77e64b87895aa7e697f321eb6d4151a4333df/src/libraries/Common/src/System/Net/Http/HttpHandlerDefaults.cs

		/// <summary>
		/// Gets or sets a value that indicates whether the handler uses the <see cref="CookieContainer"/>
		/// property to store server cookies and uses these cookies when sending requests. The default value
		/// is <see langword="true"/>.
		/// </summary>
		public bool UseCookies { get; set; } = true;

		/// <summary>
		/// Gets or sets a value that indicates whether the handler sends an Authorization header with the
		/// request. The default value is <see langword="false"/>.
		/// </summary>
		public bool PreAuthenticate { get; set; } = false;

		/// <summary>
		/// Gets or sets a value that indicates whether the handler uses a proxy for requests. The default
		/// value is <see langword="true"/>.
		/// </summary>
		public bool UseProxy { get; set; } = true;

		/// <summary>
		/// Gets or sets the proxy information used by the handler.
		/// </summary>
		public IWebProxy? Proxy { get; set; }

		/// <summary>
		/// Gets or sets authentication information used by this handler.
		/// </summary>
		public ICredentials? Credentials { get; set; }

		/// <summary>
		/// Gets or sets a value that indicates whether the handler should follow redirection responses.
		/// The default value is <see langword="true"/>.
		/// </summary>
		public bool AllowAutoRedirect { get; set; } = true;

		/// <summary>
		/// Gets or sets a value that indicates how client certificates are provided. The default value is
		/// <see cref="ClientCertificateOption.Manual"/>.
		/// </summary>
		public ClientCertificateOption ClientCertificateOptions { get; set; } = ClientCertificateOption.Manual;

		private X509CertificateCollection? _clientCertificates;

		/// <summary>
		/// Gets or sets the collection of client certificates used by the handler to authenticate the client.
		/// </summary>
		/// <exception cref="InvalidOperationException">
		/// <see cref="ClientCertificateOptions"/> is not set to <see cref="ClientCertificateOption.Manual"/>.
		/// </exception>
		public X509CertificateCollection? ClientCertificates
		{
			get
			{
				if (ClientCertificateOptions != ClientCertificateOption.Manual) {
					throw new InvalidOperationException ($"Enable manual options first on {nameof (ClientCertificateOptions)}");
				}

				return _clientCertificates ?? (_clientCertificates = new X509CertificateCollection ());
			}

			set => _clientCertificates = value;
		}

		/// <summary>
		/// Gets or sets the credentials to use when authenticating with the proxy.
		/// </summary>
		public ICredentials? DefaultProxyCredentials { get; set; }

		/// <summary>
		/// Gets or sets the maximum number of concurrent connections allowed per server. The default value
		/// is <see cref="int.MaxValue"/>.
		/// </summary>
		public int MaxConnectionsPerServer { get; set; } = int.MaxValue;

		/// <summary>
		/// Gets or sets the maximum length, in kilobytes (1024 bytes), of the response headers. The default
		/// value is 64 KB.
		/// </summary>
		public int MaxResponseHeadersLength { get; set; } = 64; // Units in K (1024) bytes.

		/// <summary>
		/// Gets or sets a value that indicates whether certificate revocation is checked during
		/// validation. The default value is <see langword="false"/>.
		/// </summary>
		/// <remarks>
		/// Uses Android's PKIX revocation checker to check the server certificate and intermediate
		/// certificates using OCSP or CRLs. The trust anchor is excluded. Failure to establish
		/// revocation status rejects the certificate unless a custom validation callback accepts it.
		/// Requires Android API 24 or later and a provider supporting PKIX revocation checking.
		/// Custom trust managers returned by <see cref="ConfigureTrustManagerFactory"/> must support
		/// Android's hostname-aware <c>checkServerTrusted</c> method. On Android 16 and later, connections
		/// requiring certificate transparency may fail if their SCT or OCSP data is available only through
		/// TLS stapling.
		/// Cannot be combined with a custom SSL socket factory.
		/// </remarks>
		public bool CheckCertificateRevocationList {
			get => _serverCertificateCustomValidator?.CheckCertificateRevocationList ?? false;
			set => UpdateServerCertificateCustomValidator (value, ServerCertificateCustomValidationCallback);
		}

		// Created only by the property setters so that apps that never enable custom validation
		// or revocation checking can trim the trust manager replacement code.
		ServerCertificateCustomValidator? _serverCertificateCustomValidator = null;

		/// <summary>
		/// Gets or sets a callback to validate the server certificate. When set, the callback is invoked
		/// during the TLS handshake to perform custom certificate validation.
		/// </summary>
		/// <remarks>
		/// Revocation failures are reported as <see cref="SslPolicyErrors.RemoteCertificateChainErrors"/>.
		/// The supplied <see cref="X509Chain"/> is not built by the handler; native validation results
		/// are reported through the <see cref="SslPolicyErrors"/> argument rather than its chain status.
		/// </remarks>
		public Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool>? ServerCertificateCustomValidationCallback
		{
			get => _serverCertificateCustomValidator?.Callback;
			set => UpdateServerCertificateCustomValidator (CheckCertificateRevocationList, value);
		}

		void UpdateServerCertificateCustomValidator (bool checkCertificateRevocationList, Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool>? callback)
		{
			if (!checkCertificateRevocationList && callback is null) {
				_serverCertificateCustomValidator = null;
				return;
			}

			_serverCertificateCustomValidator ??= new ServerCertificateCustomValidator ();
			_serverCertificateCustomValidator.CheckCertificateRevocationList = checkCertificateRevocationList;
			_serverCertificateCustomValidator.Callback = callback;
		}

		/// <summary>
		/// Gets or sets the TLS/SSL protocols used by the handler. The default value is
		/// <see cref="SslProtocols.Tls13"/> | <see cref="SslProtocols.Tls12"/> on Android API 29+,
		/// or <see cref="SslProtocols.Tls12"/> on earlier versions.
		/// </summary>
		/// <remarks>
		/// See the <see href="https://developer.android.com/reference/javax/net/ssl/SSLSocket#protocols">
		/// Android SSLSocket documentation</see> for details on supported protocols by API level.
		/// </remarks>
		// See: https://developer.android.com/reference/javax/net/ssl/SSLSocket#protocols
		public SslProtocols SslProtocols { get; set; } =
			(int)Build.VERSION.SdkInt >= 29 ?
				SslProtocols.Tls13 | SslProtocols.Tls12 : SslProtocols.Tls12;

		/// <summary>
		/// Gets or sets a custom property collection for the handler. This can be used to pass
		/// additional metadata or configuration to the underlying transport.
		/// </summary>
		public IDictionary<string, object?>? Properties { get; set; }

		int maxAutomaticRedirections = 50;

		/// <summary>
		/// Gets or sets the maximum number of allowed HTTP redirects. The default value is 50.
		/// </summary>
		/// <exception cref="ArgumentOutOfRangeException">
		/// The specified value is less than or equal to 0.
		/// </exception>
		public int MaxAutomaticRedirections
		{
			get => maxAutomaticRedirections;
			set {
				// https://github.com/dotnet/runtime/blob/913facdca8b04cc674163e31a7650ef6868a7d5b/src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/SocketsHttpHandler.cs#L142-L145
				if (value <= 0)
					throw new ArgumentOutOfRangeException(nameof(value), value, "The specified value must be greater than 0");

				maxAutomaticRedirections = value;
			}
		}

		/// <summary>
		/// <para>
		/// Gets or sets the pre authentication data for the request. This property must be set by the application
		/// before the request is made. Generally the value can be taken from <see cref="RequestedAuthentication"/>
		/// after the initial request, without any authentication data, receives the authorization request from the
		/// server. The application must then store credentials in instance of <see cref="AuthenticationData"/> and
		/// assign the instance to this property before retrying the request.
		/// </para>
		/// <para>
		/// The property is never set by AndroidMessageHandler.
		/// </para>
		/// </summary>
		/// <value>The pre authentication data.</value>
		public AuthenticationData? PreAuthenticationData {
			get;
			set {
				// Keep these constructor references in the setter so apps that never configure pre-authentication can trim the built-in modules.
				if (value != null && authModules == null) {
					authModules = [
						new AuthModuleBasic (),
						new AuthModuleDigest ()
					];
				}

				field = value;
			}
		}

		/// <summary>
		/// If the website requires authentication, this property will contain data about each scheme supported
		/// by the server after the response. Note that unauthorized request will return a valid response - you
		/// need to check the status code and and (re)configure AndroidMessageHandler instance accordingly by providing
		/// both the credentials and the authentication scheme by setting the <see cref="PreAuthenticationData"/>
		/// property. If AndroidMessageHandler is not able to detect the kind of authentication scheme it will store an
		/// instance of <see cref="AuthenticationData"/> with its <see cref="AuthenticationData.Scheme"/> property
		/// set to <c>AuthenticationScheme.Unsupported</c> and the application will be responsible for providing an
		/// instance of <see cref="IAndroidAuthenticationModule"/> which handles this kind of authorization scheme
		/// (<see cref="AuthenticationData.AuthModule"/>
		/// </summary>
		public IList <AuthenticationData>? RequestedAuthentication { get; private set; }

		/// <summary>
		/// Server authentication response indicates that the request to authorize comes from a proxy if this property is <c>true</c>.
		/// All the instances of <see cref="AuthenticationData"/> stored in the <see cref="RequestedAuthentication"/> property will
		/// have their <see cref="AuthenticationData.UseProxyAuthentication"/> preset to the same value as this property.
		/// </summary>
		public bool ProxyAuthenticationRequested { get; private set; }

		/// <summary>
		/// If <c>true</c> then the server requested authorization and the application must use information
		/// found in <see cref="RequestedAuthentication"/> to set the value of <see cref="PreAuthenticationData"/>
		/// </summary>
		[MemberNotNullWhen(true, nameof(RequestedAuthentication))]
		public bool RequestNeedsAuthorization {
			get { return RequestedAuthentication?.Count > 0; }
		}

		/// <summary>
		/// <para>
		/// If the request is to the server protected with a self-signed (or otherwise untrusted) SSL certificate, the request will
		/// fail security chain verification unless the application provides either the CA certificate of the entity which issued the
		/// server's certificate or, alternatively, provides the server public key. Whichever the case, the certificate(s) must be stored
		/// in this property in order for AndroidMessageHandler to configure the request to accept the server certificate.</para>
		/// <para>AndroidMessageHandler uses a custom <see cref="KeyStore"/> and <see cref="TrustManagerFactory"/> to configure the connection.
		/// If, however, the application requires finer control over the SSL configuration (e.g. it implements its own TrustManager) then
		/// it should leave this property empty and instead derive a custom class from AndroidMessageHandler and override, as needed, the
		/// <see cref="ConfigureTrustManagerFactory"/>, <see cref="ConfigureKeyManagerFactory"/> and <see cref="ConfigureKeyStore"/> methods
		/// instead</para>
		/// </summary>
		/// <value>The trusted certs.</value>
		public IList <Certificate>? TrustedCerts { get; set; }

		/// <summary>
		/// <para>
		/// Specifies the connection read timeout.
		/// </para>
		/// <para>
		/// Since there's no way for the handler to access <see cref="t:System.Net.Http.HttpClient.Timeout"/>
		/// directly, this property should be set by the calling party to the same desired value. Value of this
		/// property will be passed to the native Java HTTP client, unless it is set to <see
		/// cref="t:System.TimeSpan.Zero"/>
		/// </para>
		/// <para>
		/// The default value is <c>24</c> hours, much higher than the documented value of <see
		/// cref="t:System.Net.Http.HttpClient.Timeout"/> and the same as the value of iOS-specific
		/// NSUrlSessionHandler.
		/// </para>
		/// </summary>
		public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromHours (24);

		/// <summary>
		/// <para>
		/// Specifies the connect timeout
		/// </para>
		/// <para>
		/// The native Java client supports two separate timeouts - one for reading from the connection (<see
		/// cref="ReadTimeout"/>) and another for establishing the connection. This property sets the value of
		/// the latter timeout, unless it is set to <see cref="t:System.TimeSpan.Zero"/> in which case the
		/// native Java client defaults are used.
		/// </para>
		/// <para>
		/// The default value is <c>24</c> hours, same as <see cref="ReadTimeout"/>.
		/// </para>
		/// </summary>
		public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromHours (24);

		protected override void Dispose (bool disposing)
		{
			disposed = true;

			base.Dispose (disposing);
		}

		protected void AssertSelf ()
		{
			if (!disposed)
				return;
			throw new ObjectDisposedException (nameof (AndroidMessageHandler));
		}

		void CheckDisposedOrStarted ()
		{
			AssertSelf ();
			if (started) {
				throw new InvalidOperationException ("The handler has already started sending requests");
			}
		}

		string EncodeUrl (Uri url)
		{
			if (url == null)
				return String.Empty;

			// UriBuilder takes care of encoding everything properly
			var bldr = new UriBuilder (url);
			if (url.IsDefaultPort)
				bldr.Port = -1; // Avoids adding :80 or :443 to the host name in the result

			// bldr.Uri.ToString () would ruin the good job UriBuilder did
			return bldr.ToString ();
		}

		/// <summary>
		/// Returns a custom host name verifier for a HTTPS connection. By default it returns <c>null</c> and
		/// thus the connection uses whatever host name verification mechanism the operating system defaults to.
		/// Override in your class to define custom host name verification behavior. The overriding class should
		/// not set the <see cref="m:HttpsURLConnection.HostnameVerifier"/> property directly on the passed
		/// <paramref name="connection"/>
		/// </summary>
		/// <returns>Instance of IHostnameVerifier to be used for this HTTPS connection</returns>
		/// <param name="connection">HTTPS connection object.</param>
		protected virtual IHostnameVerifier? GetSSLHostnameVerifier (HttpsURLConnection connection)
		{
			return _serverCertificateCustomValidator?.HostnameVerifier;
		}

		/// <summary>
		/// Creates, configures and processes an asynchronous request to the indicated resource.
		/// </summary>
		/// <returns>Task in which the request is executed</returns>
		/// <param name="request">Request provided by <see cref="System.Net.Http.HttpClient"/></param>
		/// <param name="cancellationToken">Cancellation token.</param>
		protected override async Task <HttpResponseMessage> SendAsync (HttpRequestMessage request, CancellationToken cancellationToken)
		{
			started = true;
			AssertSelf ();
			ArgumentNullException.ThrowIfNull (request);

			if (request.RequestUri is null || !request.RequestUri.IsAbsoluteUri)
				throw new ArgumentException ("Must represent an absolute URI", "request");

			var redirectState = new RequestRedirectionState {
				NewUrl = request.RequestUri,
				RedirectCounter = 0,
				Method = request.Method
			};
			while (true) {
				URL java_url = new URL (EncodeUrl (redirectState.NewUrl));
				URLConnection? java_connection;
				if (UseProxy) {
					var javaProxy = await GetJavaProxy (redirectState.NewUrl, cancellationToken).ConfigureAwait (continueOnCapturedContext: false);
					// When you use the parameter Java.Net.Proxy.NoProxy the system proxy is overriden. Leave the parameter out to respect the default settings.
					java_connection = javaProxy == Java.Net.Proxy.NoProxy ? java_url.OpenConnection () : java_url.OpenConnection (javaProxy);
				} else {
					// In this case the consumer of this class has explicitly chosen to not use a proxy, so bypass the default proxy. The default value of UseProxy is true.
					java_connection = java_url.OpenConnection (Java.Net.Proxy.NoProxy);
				}

				var httpsConnection = java_connection as HttpsURLConnection;
				if (httpsConnection != null) {
					IHostnameVerifier? hnv = GetSSLHostnameVerifier (httpsConnection);
					if (hnv != null)
						httpsConnection.HostnameVerifier = hnv;
				}

				if (ConnectTimeout != TimeSpan.Zero)
					java_connection!.ConnectTimeout = checked ((int)ConnectTimeout.TotalMilliseconds);

				if (ReadTimeout != TimeSpan.Zero)
					java_connection!.ReadTimeout = checked ((int)ReadTimeout.TotalMilliseconds);

				try {
					HttpURLConnection httpConnection = await SetupRequestInternal (request, java_connection!).ConfigureAwait (continueOnCapturedContext: false);
					HttpResponseMessage? response = await ProcessRequest (request, java_url, httpConnection, cancellationToken, redirectState).ConfigureAwait (continueOnCapturedContext: false);
					if (response != null)
						return response;

					if (redirectState.NewUrl == null)
						throw new InvalidOperationException ("Request redirected but no new URI specified");
					request.Method = redirectState.Method;
					request.RequestUri = redirectState.NewUrl;
				} catch (Java.Net.SocketTimeoutException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
					throw CreateHttpRequestException (ex.Message, ex, WebExceptionStatus.Timeout);
				} catch (Java.Net.UnknownServiceException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
					throw CreateHttpRequestException (ex.Message, ex, WebExceptionStatus.ProtocolError);
				} catch (Java.Lang.SecurityException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
					throw CreateHttpRequestException (ex.Message, ex, WebExceptionStatus.SecureChannelFailure);
				} catch (Java.IO.IOException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
					throw CreateHttpRequestException (ex.Message, ex, WebExceptionStatus.UnknownError);
				}
			}
		}

		protected virtual async Task <Java.Net.Proxy?> GetJavaProxy (Uri destination, CancellationToken cancellationToken)
		{
			var proxy = Java.Net.Proxy.NoProxy;

			if (destination == null || Proxy == null) {
				return proxy;
			}

			Uri? puri = Proxy.GetProxy (destination);
			if (puri == null) {
				return proxy;
			}

			proxy = await Task <Java.Net.Proxy>.Run (() => {
				// Let the Java code resolve the address, if necessary
				var addr = new Java.Net.InetSocketAddress (puri.Host, puri.Port);
				return new Java.Net.Proxy (Java.Net.Proxy.Type.Http, addr);
			}, cancellationToken);

			return proxy;
		}

		Task <HttpResponseMessage?> ProcessRequest (HttpRequestMessage request, URL javaUrl, HttpURLConnection httpConnection, CancellationToken cancellationToken, RequestRedirectionState redirectState)
		{
			cancellationToken.ThrowIfCancellationRequested ();
			httpConnection.InstanceFollowRedirects = false; // We handle it ourselves
			RequestedAuthentication = null;
			ProxyAuthenticationRequested = false;

			return DoProcessRequest (request, javaUrl, httpConnection, cancellationToken, redirectState);
		}

		Task DisconnectAsync (HttpURLConnection httpConnection)
		{
			return Task.Run (() => httpConnection?.Disconnect ());
		}

		Task ConnectAsync (HttpURLConnection httpConnection, CancellationToken ct)
		{
			return Task.Run (() => {
				try {
					using (ct.Register(() => DisconnectAsync(httpConnection).ContinueWith(t => {
							if (t.Exception != null) Logger.Log(LogLevel.Info, LOG_APP, $"Disconnection exception: {t.Exception}");
						}, TaskScheduler.Default)))
						httpConnection?.Connect ();
				} catch (Exception ex) {
					if (ct.IsCancellationRequested) {
						Logger.Log (LogLevel.Info, LOG_APP, $"Exception caught while cancelling connection: {ex}");
						ct.ThrowIfCancellationRequested ();
					}

					// All exceptions related to connectivity should be wrapped in HttpRequestException. In theory it is possible that the exception will be
					// thrown for another reason above, but it's OK to wrap it in HttpRequestException anyway, since we're working in the context of
					// `ConnectAsync` which, from the end user's point of view, is 100% related to connectivity.
					throw new HttpRequestException ("Connection failure", ex);
				}
			}, ct);
		}

		// As documented for HttpClient.SendAsync (see https://github.com/dotnet/android/issues/5761), transport
		// failures must be surfaced as HttpRequestException rather than the legacy WebException. To avoid breaking
		// existing code that migrated from classic Xamarin.Android and still inspects WebException (and its
		// WebExceptionStatus), we keep the original WebException as the inner exception.
		static HttpRequestException CreateHttpRequestException (string? message, Exception? innerException, WebExceptionStatus status)
			=> new HttpRequestException (message, new WebException (message, innerException, status, null));

		protected virtual async Task WriteRequestContentToOutput (HttpRequestMessage request, HttpURLConnection httpConnection, CancellationToken cancellationToken)
		{
			if (request.Content is null)
				return;

			Stream? stream = null;
			Stream? output = null;
			bool uploadCompleted = false;
			try {
				try {
					stream = await request.Content.ReadAsStreamAsync ().ConfigureAwait (false);
					output = httpConnection.OutputStream ?? throw new InvalidOperationException ("The HTTP connection has no output stream.");
					await stream.CopyToAsync (new BoundedWriteStream (output), 4096, cancellationToken).ConfigureAwait (false);
					uploadCompleted = true;
				} finally {
					// The connection owns the Java stream; release only the invoker's cached buffer.
					(output as global::Android.Runtime.OutputStreamInvoker)?.ReleaseCachedBuffer ();

					//
					// Rewind the stream to beginning in case the HttpContent implementation
					// will be accessed again (e.g. after redirect or retry) and it keeps its stream
					// open behind the scenes instead of recreating it on the next call to
					// ReadAsStreamAsync. If we don't rewind it, the ReadAsStreamAsync
					// call above will throw an exception as we'd be attempting to read an
					// already "closed" stream (that is one whose Position is set to its
					// end).
					//
					// This is not a perfect solution since the HttpContent may do weird
					// things in its implementation, but it's better than copying the
					// content into a buffer since we have no way of knowing how the data is
					// read or generated and also we don't want to keep potentially large
					// amounts of data in memory (which would happen if we read the content
					// into a byte[] buffer and kept it cached for re-use on redirect).
					//
					// We use try-finally to attempt the rewind even if an exception occurs
					// during the copy operation, without replacing the original failure if
					// the rewind also fails.
					//
					// See https://bugzilla.xamarin.com/show_bug.cgi?id=55477
					//
					try {
						if (stream != null && stream.CanSeek)
							stream.Seek (0, SeekOrigin.Begin);
					} catch (Exception ex) when (!uploadCompleted) {
						Logger.Log (LogLevel.Info, LOG_APP, $"Exception caught while rewinding content after upload failure: {ex}");
					}
				}
			} catch (Exception ex) when (ShouldMapToCancellation (ex, cancellationToken)) {
				// When the caller cancels the request while the body is being uploaded, the connection
				// is disconnected which surfaces as a transport exception (e.g. "Socket closed"). Map it
				// to an OperationCanceledException so callers observe cancellation instead of a WebException.
				throw new System.OperationCanceledException ("Request body upload was canceled.", ex, cancellationToken);
			} catch (global::System.IO.IOException ex) {
				// Content acquisition, copying, and rewinding can surface managed I/O failures.
				throw CreateHttpRequestException (ex.Message, ex, WebExceptionStatus.UnknownError);
			}
		}

		// Content streams may write their whole body at once (MemoryStream.CopyToAsync ignores bufferSize), so bound
		// each write to let OutputStreamInvoker reuse its cached Java array. Wrapping the destination, rather than
		// replacing CopyToAsync with a read loop, keeps content-stream CopyToAsync overrides in effect.
		sealed class BoundedWriteStream (Stream inner) : Stream
		{
			const int MaxWriteLength = JavaStreamBuffer.MaxCachedLength;

			public override bool CanRead => false;
			public override bool CanSeek => false;
			public override bool CanWrite => true;
			public override long Length => throw new NotSupportedException ();
			public override long Position {
				get => throw new NotSupportedException ();
				set => throw new NotSupportedException ();
			}

			public override void Flush () => inner.Flush ();
			public override Task FlushAsync (CancellationToken cancellationToken) => inner.FlushAsync (cancellationToken);
			public override int Read (byte [] buffer, int offset, int count) => throw new NotSupportedException ();
			public override long Seek (long offset, SeekOrigin origin) => throw new NotSupportedException ();
			public override void SetLength (long value) => throw new NotSupportedException ();

			public override void Write (byte [] buffer, int offset, int count)
			{
				ValidateBufferArguments (buffer, offset, count);
				Write (buffer.AsSpan (offset, count));
			}

			public override void Write (ReadOnlySpan<byte> buffer)
			{
				do {
					int count = Math.Min (buffer.Length, MaxWriteLength);
					inner.Write (buffer.Slice (0, count));
					buffer = buffer.Slice (count);
				} while (!buffer.IsEmpty);
			}

			public override Task WriteAsync (byte [] buffer, int offset, int count, CancellationToken cancellationToken)
			{
				ValidateBufferArguments (buffer, offset, count);
				return WriteAsync (buffer.AsMemory (offset, count), cancellationToken).AsTask ();
			}

			public override async ValueTask WriteAsync (ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
			{
				do {
					int count = Math.Min (buffer.Length, MaxWriteLength);
					await inner.WriteAsync (buffer.Slice (0, count), cancellationToken).ConfigureAwait (false);
					buffer = buffer.Slice (count);
				} while (!buffer.IsEmpty);
			}
		}

		async Task <HttpResponseMessage?> DoProcessRequest (HttpRequestMessage request, URL javaUrl, HttpURLConnection httpConnection, CancellationToken cancellationToken, RequestRedirectionState redirectState)
		{
			if (Logger.LogNet)
				Logger.Log (LogLevel.Info, LOG_APP, $"{this}.DoProcessRequest ()");

			if (cancellationToken.IsCancellationRequested) {
				if(Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, " cancelled");

				cancellationToken.ThrowIfCancellationRequested ();
			}

			try {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"  connecting");

				await ConnectAsync (httpConnection, cancellationToken).ConfigureAwait (continueOnCapturedContext: false);
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"  connected");
			} catch (HttpRequestException ex) when (ex.InnerException is Java.Net.ConnectException connectException) {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"Connection exception {ex}");
				// `ConnectAsync` wraps all connection failures in HttpRequestException, so we unwrap the original
				// `Java.Net.ConnectException` here and re-wrap it to preserve the legacy WebException (with its
				// WebExceptionStatus) as the inner exception for back-compat with classic Xamarin.Android.
				throw CreateHttpRequestException (connectException.Message, connectException, WebExceptionStatus.ConnectFailure);
			}

			if (cancellationToken.IsCancellationRequested) {
				if(Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, " cancelled");

				await DisconnectAsync (httpConnection).ConfigureAwait (continueOnCapturedContext: false);
				cancellationToken.ThrowIfCancellationRequested ();
			}

			CancellationTokenRegistration cancelRegistration = default (CancellationTokenRegistration);
			HttpStatusCode statusCode = HttpStatusCode.OK;
			Uri? connectionUri = null;
			var contentState = new ContentState ();

			try {
				cancelRegistration = cancellationToken.Register (() => {
					DisconnectAsync (httpConnection).ContinueWith (t => {
						if (t.Exception != null)
							Logger.Log (LogLevel.Info, LOG_APP, $"Disconnection exception: {t.Exception}");
					}, TaskScheduler.Default);
				}, useSynchronizationContext: false);

				if (httpConnection.DoOutput)
					await WriteRequestContentToOutput (request, httpConnection, cancellationToken);

				statusCode = await Task.Run (() => (HttpStatusCode)httpConnection.ResponseCode, cancellationToken).ConfigureAwait (false);
				connectionUri = new Uri (httpConnection.URL?.ToString ()!);
			} finally {
				cancelRegistration.Dispose ();
			}

			if (cancellationToken.IsCancellationRequested) {
				await DisconnectAsync (httpConnection).ConfigureAwait (continueOnCapturedContext: false);
				cancellationToken.ThrowIfCancellationRequested();
			}

			// If the request was redirected we need to put the new URL in the request
			request.RequestUri = connectionUri;
			var ret = new AndroidHttpResponseMessage (javaUrl, httpConnection) {
				RequestMessage = request,
				ReasonPhrase = httpConnection.ResponseMessage,
				StatusCode = statusCode,
			};

			if (Logger.LogNet)
				Logger.Log (LogLevel.Info, LOG_APP, $"Status code: {statusCode}");

			if (!IsErrorStatusCode (statusCode)) {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"Reading...");
				ret.Content = GetContent (httpConnection, httpConnection.InputStream!, contentState);
			} else {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"Status code is {statusCode}, reading...");
				// For 400 >= response code <= 599 the Java client throws the FileNotFound exception when attempting to read from the input stream.
				// Instead we try to read the error stream and return an empty string if the error stream isn't readable.
				ret.Content = GetErrorContent (httpConnection, new StringContent (String.Empty, Encoding.ASCII), contentState);
			}

			bool disposeRet;
			if (HandleRedirect (statusCode, httpConnection, redirectState, out disposeRet)) {
				if (redirectState.MethodChanged) {
					// If a redirect uses GET but the original request used POST with content, then the redirected
					// request will fail with an exception.
					// There's also no way to send content using GET (except in the URL, of course), so discarding
					// request.Content is what we should do.
					//
					// See https://github.com/dotnet/android/issues/1282
					if (redirectState.Method == HttpMethod.Get) {
						if (Logger.LogNet)
							Logger.Log (LogLevel.Info, LOG_APP, $"Discarding content on redirect");
						request.Content = null;
					}
				}

				CopyHeaders (httpConnection, ret, contentState);
				ParseCookies (ret, connectionUri);

				if (disposeRet) {
					ret.Dispose ();
					ret = null!;
				}

				// We don't want to pass the authorization header onto the next location
				request.Headers.Authorization = null;

				return ret;
			}

			switch (statusCode) {
				case HttpStatusCode.Unauthorized:
				case HttpStatusCode.ProxyAuthenticationRequired:
					// We don't resend the request since that would require new set of credentials if the
					// ones provided in Credentials are invalid (or null) and that, in turn, may require asking the
					// user which is not something that should be taken care of by us and in this
					// context. The application should be responsible for this.
					// HttpClientHandler throws an exception in this instance, but I think it's not a good
					// idea. We'll return the response message with all the information required by the
					// application to fill in the blanks and provide the requested credentials instead.
					//
					// We return the body of the response too, but the Java client will throw
					// a FileNotFound exception if we attempt to access the input stream.
					// Instead we try to read the error stream and return an default message if the error stream isn't readable.
					ret.Content = GetErrorContent (httpConnection, new StringContent ("Unauthorized", Encoding.ASCII), contentState);
					CopyHeaders (httpConnection, ret, contentState);

					if (ret.Headers.WwwAuthenticate != null) {
						ProxyAuthenticationRequested = false;
						CollectAuthInfo (ret.Headers.WwwAuthenticate);
					} else if (ret.Headers.ProxyAuthenticate != null) {
						ProxyAuthenticationRequested = true;
						CollectAuthInfo (ret.Headers.ProxyAuthenticate);
					}

					ret.RequestedAuthentication = RequestedAuthentication;
					return ret;
			}

			CopyHeaders (httpConnection, ret, contentState);
			ParseCookies (ret, connectionUri);

			if (Logger.LogNet)
				Logger.Log (LogLevel.Info, LOG_APP, $"Returning");
			return ret;
		}

		HttpContent GetErrorContent (HttpURLConnection httpConnection, HttpContent fallbackContent, ContentState contentState)
		{
			var contentStream = httpConnection.ErrorStream;

			if (contentStream != null) {
				return GetContent (httpConnection, contentStream, contentState);
			}

			return fallbackContent;
		}

		Stream GetDecompressionWrapper (URLConnection httpConnection, Stream inputStream, ContentState contentState)
		{
			contentState.Reset ();
			if (!decompress_here || String.IsNullOrEmpty (httpConnection.ContentEncoding)) {
				return inputStream;
			}

			var encodings = new HashSet<string> (httpConnection.ContentEncoding.Split (','), StringComparer.OrdinalIgnoreCase);
			Stream? ret = null;
			string? supportedEncoding = null;
			if (encodings.Contains (GZIP_ENCODING)) {
				supportedEncoding = GZIP_ENCODING;
				ret = new GZipStream (inputStream, CompressionMode.Decompress);
			} else if (encodings.Contains (DEFLATE_ENCODING)) {
				supportedEncoding = DEFLATE_ENCODING;
				ret = new DeflateStream (inputStream, CompressionMode.Decompress);
			} else if (encodings.Contains (BROTLI_ENCODING)) {
				supportedEncoding = BROTLI_ENCODING;
				ret = new BrotliStream (inputStream, CompressionMode.Decompress);
			}

			if (!String.IsNullOrEmpty (supportedEncoding)) {
				contentState.RemoveContentLengthHeader = true;

				encodings.Remove (supportedEncoding!);
				if (encodings.Count == 0) {
					contentState.RemoveContentEncodingHeader = true;
				} else {
					contentState.NewContentEncodingHeaderValue = new List<string> (encodings);
				}
			}

			return ret ?? inputStream;
		}

		HttpContent GetContent (HttpURLConnection httpConnection, Stream contentStream, ContentState contentState)
		{
			Stream inputStream = GetDecompressionWrapper (httpConnection, new BufferedStream (contentStream), contentState);
			return new StreamContent (new CancellationAwareResponseStream (inputStream, httpConnection));
		}

		bool HandleRedirect (HttpStatusCode redirectCode, HttpURLConnection httpConnection, RequestRedirectionState redirectState, out bool disposeRet)
		{
			if (!AllowAutoRedirect) {
				disposeRet = false;
				return true; // We shouldn't follow and there's no data to fetch, just return
			}
			disposeRet = true;

			redirectState.NewUrl = null;
			redirectState.MethodChanged = false;
			switch (redirectCode) {
				case HttpStatusCode.MultipleChoices:   // 300
					break;

				case HttpStatusCode.Moved:             // 301
				case HttpStatusCode.Redirect:          // 302
				case HttpStatusCode.SeeOther:          // 303
					if (redirectState.Method != HttpMethod.Get && redirectState.Method != HttpMethod.Head) {
						redirectState.MethodChanged = true;
						redirectState.Method = HttpMethod.Get;
					}
					break;

				case HttpStatusCode.NotModified:       // 304
					disposeRet = false;
					return true; // Not much happening here, just return and let the client decide
						     // what to do with the response

				case HttpStatusCode.TemporaryRedirect: // 307
				case HttpStatusCode.PermanentRedirect: // 308
					break;

				default:
					if ((int)redirectCode >= 300 && (int)redirectCode < 400)
						throw new InvalidOperationException ($"HTTP Redirection status code {redirectCode} ({(int)redirectCode}) not supported");
					return false;
			}

			var headers = httpConnection.HeaderFields;
			IList <string>? locationHeader = null;
			string? location = null;

			if (headers?.TryGetValue ("Location", out locationHeader) == true && locationHeader != null && locationHeader.Count > 0) {
				if (locationHeader.Count == 1) {
					location = locationHeader [0]?.Trim ();
				} else {
					if (Logger.LogNet)
						Logger.Log (LogLevel.Info, LOG_APP, $"More than one location header for HTTP {redirectCode} redirect. Will use the first non-empty one.");

					foreach (string l in locationHeader) {
						location = l?.Trim ();
						if (!String.IsNullOrEmpty (location))
							break;
					}
				}
			}

			if (String.IsNullOrEmpty (location)) {
				// As per https://tools.ietf.org/html/rfc7231#section-6.4.1 the reponse isn't required to contain the Location header and the
				// client should act accordingly. Since it is not documented what the action in this case should be, we're following what
				// Xamarin.iOS does and simply return the content of the request as if it wasn't a redirect.
				// It is not clear what to do if there is a Location header but its value is empty, so
				// we assume the same action here.
				disposeRet = false;
				return true;
			}

			redirectState.RedirectCounter++;
			if (redirectState.RedirectCounter >= MaxAutomaticRedirections)
				throw CreateHttpRequestException ($"Maximum automatic redirections exceeded (allowed {MaxAutomaticRedirections}, redirected {redirectState.RedirectCounter} times)", null, WebExceptionStatus.UnknownError);

			Uri redirectUrl;
			try {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Debug, LOG_APP, $"Raw redirect location: {location}");

				var baseUrl = new Uri (httpConnection.URL?.ToString ()!);
				if (location? [0] == '/') {
					// Shortcut for the '/' and '//' cases, simplifies logic since URI won't treat
					// such URLs as relative and we'd have to work around it in the `else` block
					// below.
					redirectUrl = new Uri (baseUrl, location);
				} else {
					// Special case (from https://tools.ietf.org/html/rfc3986#section-5.4.1) not
					// handled by the Uri class: scheme:host
					//
					// This is a valid URI (should be treated as `scheme://host`) but URI throws an
					// exception about DOS path being malformed IF the part before colon is just one
					// character long... We could replace the scheme with the original request's one, but
					// that would NOT be the right thing to do since it is not what the redirecting server
					// meant. The fix doesn't belong here, but rather in the Uri class. So we'll throw...

					redirectUrl = new Uri (location!, UriKind.RelativeOrAbsolute);
					if (!redirectUrl.IsAbsoluteUri) {
						redirectUrl = new Uri (baseUrl, location);
					} else if (string.Equals (baseUrl.Scheme, "https", StringComparison.OrdinalIgnoreCase)
           				&& !string.Equals (redirectUrl.Scheme, "https", StringComparison.OrdinalIgnoreCase)) {

						disposeRet = false; // let the client decide what to do next
						return true;
					}
				}

				if (Logger.LogNet)
					Logger.Log (LogLevel.Debug, LOG_APP, $"Cooked redirect location: {redirectUrl}");
			} catch (Exception ex) {
				throw CreateHttpRequestException ($"Invalid redirect URI received: {location}", ex, WebExceptionStatus.UnknownError);
			}

			UriBuilder? builder = null;
			if (!String.IsNullOrEmpty (httpConnection.URL?.Ref) && String.IsNullOrEmpty (redirectUrl.Fragment)) {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Debug, LOG_APP, $"Appending fragment '{httpConnection.URL?.Ref}' to redirect URL '{redirectUrl}'");

				builder = new UriBuilder (redirectUrl) {
					Fragment = httpConnection.URL?.Ref
				};
			}

			redirectState.NewUrl = builder == null ? redirectUrl : builder.Uri;
			if (Logger.LogNet)
				Logger.Log (LogLevel.Debug, LOG_APP, $"Request redirected to {redirectState.NewUrl}");

			return true;
		}

		bool IsErrorStatusCode (HttpStatusCode statusCode)
		{
			return (int)statusCode >= 400 && (int)statusCode <= 599;
		}

		void CollectAuthInfo (HttpHeaderValueCollection <AuthenticationHeaderValue> headers)
		{
			var authData = new List <AuthenticationData> (headers.Count);

			foreach (AuthenticationHeaderValue ahv in headers) {
				var data = new AuthenticationData {
					Scheme = GetAuthScheme (ahv.Scheme),
					Challenge = $"{ahv.Scheme} {ahv.Parameter}",
					UseProxyAuthentication = ProxyAuthenticationRequested
				};
				authData.Add (data);
			}

			RequestedAuthentication = authData.AsReadOnly ();
		}

		AuthenticationScheme GetAuthScheme (string scheme)
		{
			if (string.Equals ("basic", scheme, StringComparison.OrdinalIgnoreCase))
				return AuthenticationScheme.Basic;
			if (string.Equals ("digest", scheme, StringComparison.OrdinalIgnoreCase))
				return AuthenticationScheme.Digest;

			return AuthenticationScheme.Unsupported;
		}

		void ParseCookies (AndroidHttpResponseMessage ret, Uri connectionUri)
		{
			if (!UseCookies || CookieContainer == null || !ret.Headers.TryGetValues ("Set-Cookie", out var cookieHeaderValue) || cookieHeaderValue == null) {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"No cookies");
				return;
			}

			try {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"Parsing cookies");
				CookieContainer.SetCookies (connectionUri, String.Join (",", cookieHeaderValue));
			} catch (Exception ex) {
				// We don't want to terminate the response because of a bad cookie, hence just reporting
				// the issue. We might consider adding a virtual method to let the user handle the
				// issue, but not sure if it's really needed. Set-Cookie header will be part of the
				// header collection so the user can always examine it if they spot an error.
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"Failed to parse cookies in the server response. {ex.GetType ()}: {ex.Message}");
			}
		}

		void CopyHeaders (HttpURLConnection httpConnection, HttpResponseMessage response, ContentState contentState)
		{
			bool removeContentLength = contentState.RemoveContentLengthHeader ?? false;
			bool removeContentEncoding = contentState.RemoveContentEncodingHeader ?? false;
			bool setNewContentEncodingValue = !removeContentEncoding && contentState.NewContentEncodingHeaderValue != null && contentState.NewContentEncodingHeaderValue.Count > 0;

			var entries = HeaderFieldsReader.GetEntryIterator (httpConnection);
			try {
				while (HeaderFieldsReader.MoveNext (entries, out var entry)) {
					try {
						string? key = HeaderFieldsReader.GetKey (entry);
						if (key == null) // First header entry has null key, it corresponds to the response message
							continue;

						HttpHeaders item_headers;

						if (known_content_headers.Contains (key)) {
							item_headers = response.Content.Headers;
						} else {
							item_headers = response.Headers;
						}

						if (removeContentLength && string.Equals (ContentLengthHeaderName, key, StringComparison.OrdinalIgnoreCase)) {
							removeContentLength = false;
							continue;
						}

						IEnumerable<string?> values;
						if ((removeContentEncoding || setNewContentEncodingValue) && string.Equals (ContentEncodingHeaderName, key, StringComparison.OrdinalIgnoreCase)) {
							if (removeContentEncoding) {
								removeContentEncoding = false;
								continue;
							}

							setNewContentEncodingValue = false;
							values = contentState.NewContentEncodingHeaderValue!;
						} else {
							values = HeaderFieldsReader.GetValues (entry);
						}
						item_headers.TryAddWithoutValidation (key, values);
					} finally {
						Java.Interop.JniObjectReference.Dispose (ref entry);
					}
				}
			} finally {
				Java.Interop.JniObjectReference.Dispose (ref entries);
			}
			contentState.Reset ();
		}

		/// <summary>
		/// Configure the <see cref="HttpURLConnection"/> before the request is sent. This method is meant to be overriden
		/// by applications which need to perform some extra configuration steps on the connection. It is called with all
		/// the request headers set, pre-authentication performed (if applicable) but before the request body is set
		/// (e.g. for POST requests). The default implementation in AndroidMessageHandler does nothing.
		/// </summary>
		/// <param name="request">Request data</param>
		/// <param name="conn">Pre-configured connection instance</param>
		protected virtual Task SetupRequest (HttpRequestMessage request, HttpURLConnection conn)
		{
			AssertSelf ();

			return Task.CompletedTask;
		}

		/// <summary>
		/// Configures the key store. The <paramref name="keyStore"/> parameter is set to instance of <see cref="KeyStore"/>
		/// created using the <see cref="KeyStore.DefaultType"/> type and with populated with certificates provided in the <see cref="TrustedCerts"/>
		/// property. AndroidMessageHandler implementation simply returns the instance passed in the <paramref name="keyStore"/> parameter
		/// </summary>
		/// <returns>The key store.</returns>
		/// <param name="keyStore">Key store to configure.</param>
		protected virtual KeyStore? ConfigureKeyStore (KeyStore? keyStore)
		{
			AssertSelf ();

			return keyStore;
		}

		/// <summary>
		/// Create and configure an instance of <see cref="KeyManagerFactory"/>. The <paramref name="keyStore"/> parameter is set to the
		/// return value of the <see cref="ConfigureKeyStore"/> method, so it might be null if the application overrode the method and provided
		/// no key store. It will not be <c>null</c> when the default implementation is used. The application can return <c>null</c> here since
		/// KeyManagerFactory is not required for the custom SSL configuration, but it might be used by the application to implement a more advanced
		/// mechanism of key management.
		/// </summary>
		/// <returns>The key manager factory or <c>null</c>.</returns>
		/// <param name="keyStore">Key store.</param>
		protected virtual KeyManagerFactory? ConfigureKeyManagerFactory (KeyStore? keyStore)
		{
			AssertSelf ();

			return null;
		}

		/// <summary>
		/// Create and configure an instance of <see cref="TrustManagerFactory"/>. The <paramref name="keyStore"/> parameter is set to the
		/// return value of the <see cref="ConfigureKeyStore"/> method, so it might be null if the application overrode the method and provided
		/// no key store. It will not be <c>null</c> when the default implementation is used. The application can return <c>null</c> from this
		/// method in which case AndroidMessageHandler will create its own instance of the trust manager factory provided that the <see cref="TrustedCerts"/>
		/// list contains at least one valid certificate. If there are no valid certificates and this method returns <c>null</c>, no custom
		/// trust manager will be created since that would make all the HTTPS requests fail.
		/// </summary>
		/// <returns>The trust manager factory.</returns>
		/// <param name="keyStore">Key store.</param>
		protected virtual TrustManagerFactory? ConfigureTrustManagerFactory (KeyStore? keyStore)
		{
			AssertSelf ();

			return null;
		}

		async Task <HttpURLConnection> SetupRequestInternal (HttpRequestMessage request, URLConnection conn)
		{
			ArgumentNullException.ThrowIfNull (conn);
			var httpConnection = conn.JavaCast <HttpURLConnection> ();
			if (httpConnection == null)
				throw new InvalidOperationException ($"Unsupported URL scheme {conn.URL?.Protocol}");

			try {
				httpConnection.RequestMethod = request.Method.ToString ();
			} catch (Java.Net.ProtocolException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw CreateHttpRequestException (ex.Message, ex, WebExceptionStatus.ProtocolError);
			}

			// SSL context must be set up as soon as possible, before adding any content or
			// headers. Otherwise Java won't use the socket factory
			SetupSSL (httpConnection as HttpsURLConnection, request);
			if (request.Content != null)
				AddHeaders (httpConnection, request.Content.Headers);
			AddHeaders (httpConnection, request.Headers);

			if (_acceptEncoding is not null)
				httpConnection.SetRequestProperty ("Accept-Encoding", _acceptEncoding);

			if (UseCookies && CookieContainer != null && request.RequestUri is not null) {
				string cookieHeaderValue = CookieContainer.GetCookieHeader (request.RequestUri);
				if (!String.IsNullOrEmpty (cookieHeaderValue))
					httpConnection.SetRequestProperty ("Cookie", cookieHeaderValue);
			}

			HandlePreAuthentication (httpConnection);
			await SetupRequest (request, httpConnection).ConfigureAwait (continueOnCapturedContext: false);;
			SetupRequestBody (httpConnection, request);

			return httpConnection;
		}

		/// <summary>
		/// Configure and return a custom <see cref="t:SSLSocketFactory"/> for the passed HTTPS <paramref
		/// name="connection"/>. If the class overriding the method returns anything but the default
		/// <c>null</c>, the SSL setup code will not call the <see cref="ConfigureKeyManagerFactory"/> nor the
		/// <see cref="ConfigureTrustManagerFactory"/> methods used to configure a custom trust manager which is
		/// then used to create a default socket factory.
		/// Deriving class must perform all the key manager and trust manager configuration to ensure proper
		/// operation of the returned socket factory.
		/// </summary>
		/// <returns>Instance of SSLSocketFactory ready to use with the HTTPS connection.</returns>
		/// <param name="connection">HTTPS connection to return socket factory for</param>
		protected virtual SSLSocketFactory? ConfigureCustomSSLSocketFactory (HttpsURLConnection connection)
		{
			return null;
		}

		void SetupSSL (HttpsURLConnection? httpsConnection, HttpRequestMessage requestMessage)
		{
			if (httpsConnection == null)
				return;

			var socketFactory = ConfigureCustomSSLSocketFactory (httpsConnection);
			if (socketFactory != null) {
				if (CheckCertificateRevocationList) {
					throw new InvalidOperationException ("Certificate revocation checking cannot be combined with a custom SSL socket factory.");
				}
				httpsConnection.SSLSocketFactory = socketFactory;
				return;
			}

			KeyStore keyStore = GetConfiguredKeyStoreInstance ();
			KeyManagerFactory? kmf = GetConfiguredKeyManagerFactory (keyStore);
			TrustManagerFactory? tmf = ConfigureTrustManagerFactory (keyStore);

			// If there is no customization there is no point in changing the behavior of the default SSL socket factory.
			if (tmf is null && kmf is null && !HasTrustedCerts && _serverCertificateCustomValidator is null && !HasClientCertificates) {
				return;
			}

			var context = SSLContext.GetInstance ("TLS") ?? throw new InvalidOperationException ("Failed to get the SSLContext instance for TLS");
			var trustManagers = GetTrustManagers (tmf, keyStore, requestMessage);
			context.Init (kmf?.GetKeyManagers (), trustManagers, null);
			httpsConnection.SSLSocketFactory = context.SocketFactory;
		}

		[MemberNotNullWhen (true, nameof(TrustedCerts))]
		bool HasTrustedCerts => TrustedCerts?.Count > 0;

		[MemberNotNullWhen (true, nameof(_clientCertificates))]
		bool HasClientCertificates => _clientCertificates?.Count > 0;

		KeyManagerFactory? GetConfiguredKeyManagerFactory (KeyStore keyStore)
		{
			var kmf = ConfigureKeyManagerFactory (keyStore);

			if (kmf is null && HasClientCertificates) {
				kmf = KeyManagerFactory.GetInstance ("PKIX") ?? throw new InvalidOperationException ("Failed to get the KeyManagerFactory instance for PKIX");
				kmf.Init (keyStore, null);
			}

			return kmf;
		}

		KeyStore GetConfiguredKeyStoreInstance ()
		{
			var keyStore = KeyStore.GetInstance (KeyStore.DefaultType) ?? throw new InvalidOperationException ("Failed to get the default KeyStore instance");
			keyStore.Load (null, null);

			if (HasTrustedCerts) {
				for (int i = 0; i < TrustedCerts!.Count; i++) {
					if (TrustedCerts [i] is Certificate cert) {
						keyStore.SetCertificateEntry ($"ca{i}", cert);
					}
				}
			}

			if (HasClientCertificates) {
				if (ClientCertificateOptions != ClientCertificateOption.Manual) {
					throw new InvalidOperationException ($"Use of {nameof(ClientCertificates)} requires that {nameof(ClientCertificateOptions)} be set to ClientCertificateOption.Manual");
				}

				for (int i = 0; i < _clientCertificates.Count; i++) {
					var keyEntry = GetKeyEntry (new X509Certificate2 (_clientCertificates [i]));
					if (keyEntry is var (key, chain)) {
						keyStore.SetKeyEntry ($"key{i}", key, null, chain);
					}
				}
			}

			return ConfigureKeyStore (keyStore) ?? throw new InvalidOperationException ($"{nameof(ConfigureKeyStore)} unexpectedly returned null");
		}

		ITrustManager[]? GetTrustManagers (TrustManagerFactory? tmf, KeyStore keyStore, HttpRequestMessage requestMessage)
		{
			if (tmf is null) {
				tmf = TrustManagerFactory.GetInstance (TrustManagerFactory.DefaultAlgorithm) ?? throw new InvalidOperationException ("Failed to get the default TrustManagerFactory instance");
				tmf.Init (HasTrustedCerts ? keyStore : null); // only use the custom key store if the user defined any trusted certs
			}

			ITrustManager[]? trustManagers = tmf.GetTrustManagers ();

			if (_serverCertificateCustomValidator is not null) {
				trustManagers = _serverCertificateCustomValidator.ReplaceX509TrustManager (trustManagers, requestMessage);
			}

			return trustManagers;
		}

		static (IPrivateKey, Certificate[])? GetKeyEntry (X509Certificate2 clientCertificate)
		{
			if (!clientCertificate.HasPrivateKey) {
				return null;
			}

			AsymmetricAlgorithm? key = null;
			string? algorithmName = null;

			if (clientCertificate.GetRSAPrivateKey () is {} rsa) {
				(key, algorithmName) = (rsa, "RSA");
			} else if (clientCertificate.GetECDsaPrivateKey () is {} ec) {
				(key, algorithmName) = (ec, "EC");
			} else if (clientCertificate.GetDSAPrivateKey () is {} dsa) { // CodeQL [SM03800] Used only after RSA and ECDSA for customer-provided client certificate compatibility.
				(key, algorithmName) = (dsa, "DSA");
			} else {
				return null;
			}

			var keyFactory = KeyFactory.GetInstance (algorithmName) ?? throw new InvalidOperationException ($"Failed to get the KeyFactory instance for algorithm {algorithmName}");
			var privateKey = keyFactory.GeneratePrivate (new Java.Security.Spec.PKCS8EncodedKeySpec (key.ExportPkcs8PrivateKey ()));
			var certificate = Java.Lang.Object.GetObject<Certificate> (clientCertificate.Handle, JniHandleOwnership.DoNotTransfer);
			GC.KeepAlive (clientCertificate);

			if (privateKey is null || certificate is null) {
				return null;
			}

			return (privateKey, new Certificate [] { certificate });
		}

		void HandlePreAuthentication (HttpURLConnection httpConnection)
		{
			var data = PreAuthenticationData;
			if (!PreAuthenticate || data == null)
				return;

			var creds = data.UseProxyAuthentication ? Proxy?.Credentials : Credentials;
			if (creds == null) {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"Authentication using scheme {data.Scheme} requested but no credentials found. No authentication will be performed");
				return;
			}

			var auth = data.Scheme == AuthenticationScheme.Unsupported ? data.AuthModule
				: authModules is {} modules ? Array.Find (modules, m => m.Scheme == data.Scheme) : null;
			if (auth == null) {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"Authentication module for scheme '{data.Scheme}' not found. No authentication will be performed");
				return;
			}

			Authorization? authorization = auth.Authenticate (data.Challenge!, httpConnection, creds);
			if (authorization == null) {
				if (Logger.LogNet)
					Logger.Log (LogLevel.Info, LOG_APP, $"Authorization module {auth.GetType ()} for scheme {data.Scheme} returned no authorization");
				return;
			}

			if (Logger.LogNet) {
				var header  = data.UseProxyAuthentication ? "Proxy-Authorization" : "Authorization";
				Logger.Log (LogLevel.Info, LOG_APP, $"Authentication header '{header}' will be set to '{authorization.Message}'");
			}
			httpConnection.SetRequestProperty (data.UseProxyAuthentication ? "Proxy-Authorization" : "Authorization", authorization.Message);
		}

		static string GetHeaderSeparator (string name) => headerSeparators.TryGetValue (name, out var value) ? value : ",";

		void AddHeaders (HttpURLConnection conn, HttpHeaders headers)
		{
			if (headers == null)
				return;

			foreach (KeyValuePair<string, IEnumerable<string>> header in headers) {
				conn.SetRequestProperty (header.Key, header.Value != null ? String.Join (GetHeaderSeparator (header.Key), header.Value) : String.Empty);
			}
		}

		void SetupRequestBody (HttpURLConnection httpConnection, HttpRequestMessage request)
		{
			if (request.Content == null) {
				// Pilfered from System.Net.Http.HttpClientHandler:SendAync
				if (HttpMethod.Post.Equals (request.Method) || HttpMethod.Put.Equals (request.Method) || HttpMethod.Delete.Equals (request.Method)) {
					// Explicitly set this to make sure we're sending a "Content-Length: 0" header.
					// This fixes the issue that's been reported on the forums:
					// http://forums.xamarin.com/discussion/17770/length-required-error-in-http-post-since-latest-release
					httpConnection.SetRequestProperty ("Content-Length", "0");
				}
				return;
			}

			httpConnection.DoOutput = true;
			long? contentLength = request.Content.Headers.ContentLength;
			if (contentLength != null)
				httpConnection.SetFixedLengthStreamingMode ((int)contentLength);
			else
				httpConnection.SetChunkedStreamingMode (0);
		}
	}

}
