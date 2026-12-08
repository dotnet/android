using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using Android.Runtime;
using Java.Nio;
using Java.Util.Concurrent;
using Xamarin.Chromium.CroNet;

namespace Xamarin.Android.Net;

/// <summary>
/// Drives one HttpRequestMessage through one or more Cronet UrlRequests (one per redirect hop).
/// Cronet invokes the overridden callbacks on the handler's single-threaded Java executor.
/// </summary>
sealed class CronetRequestOperation : UrlRequest.Callback
{
	const int ReadBufferSize = 64 * 1024;

	readonly CronetMessageHandler handler;
	readonly HttpRequestMessage request;
	readonly IExecutor executor;
	readonly Action onCompleted;
	readonly object gate = new ();
	readonly TaskCompletionSource<HttpResponseMessage> responseTcs = new (TaskCreationOptions.RunContinuationsAsynchronously);
	readonly string? userCookieHeader;

	CronetEngine? engine;
	UrlRequest? current;
	CancellationToken requestToken;
	CancellationTokenRegistration requestRegistration;
	int redirectCount;
	bool redirectPending;
	bool responseDelivered;
	bool finished;
	bool eof;
	Exception? terminalError;
	int completed;

	ByteBuffer? readBuffer;
	Memory<byte> readDestination;
	TaskCompletionSource<int>? readTcs;
	CancellationTokenRegistration readRegistration;

	public CronetRequestOperation (CronetMessageHandler handler, HttpRequestMessage request, IExecutor executor, Action onCompleted)
	{
		this.handler = handler;
		this.request = request;
		this.executor = executor;
		this.onCompleted = onCompleted;
		if (request.Headers.NonValidated.TryGetValues ("Cookie", out var cookies))
			userCookieHeader = string.Join ("; ", cookies);
	}

	Uri RequestUri => request.RequestUri ?? throw new InvalidOperationException ("The request has no RequestUri.");

	public async Task<HttpResponseMessage> StartAsync (CronetEngine engine, CancellationToken cancellationToken)
	{
		this.engine = engine;
		requestToken = cancellationToken;
		requestRegistration = cancellationToken.UnsafeRegister (static s => ((CronetRequestOperation?) s)?.CancelFromToken (), this);
		await StartHopAsync ().ConfigureAwait (false);
		return await responseTcs.Task.ConfigureAwait (false);
	}

	async Task StartHopAsync ()
	{
		var uri = RequestUri;
		var engine = this.engine ?? throw new InvalidOperationException ("The operation has not been started.");
		using var builder = engine.NewUrlRequestBuilder (uri.AbsoluteUri, this, executor) ?? throw new InvalidOperationException ("NewUrlRequestBuilder returned null.");
		builder.SetHttpMethod (request.Method.Method);

		foreach (var header in request.Headers.NonValidated) {
			if (IsHandledRequestHeader (header.Key, uri))
				continue;
			builder.AddHeader (header.Key, header.Value.ToString ());
		}

		var cookieHeader = CombineCookies (userCookieHeader, handler.GetCookieHeader (uri));
		if (cookieHeader is not null)
			builder.AddHeader ("Cookie", cookieHeader);

		if (request.Content is { } content) {
			foreach (var header in content.Headers.NonValidated) {
				if (!string.Equals (header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
					builder.AddHeader (header.Key, header.Value.ToString ());
			}
			if (content.Headers.ContentType is null)
				throw new NotSupportedException ("Cronet requires a Content-Type header on requests with a body.");
			long length = content.Headers.ContentLength ?? -1;
			var stream = await content.ReadAsStreamAsync (requestToken).ConfigureAwait (false);
			builder.SetUploadDataProvider (new CronetUploadDataProvider (stream, length), executor);
		}

		var urlRequest = builder.Build () ?? throw new InvalidOperationException ("UrlRequest.Builder.Build returned null.");
		lock (gate) {
			if (requestToken.IsCancellationRequested) {
				urlRequest.Dispose ();
				throw new OperationCanceledException (requestToken);
			}
			current = urlRequest;
		}
		urlRequest.Start ();
	}

	static bool IsHandledRequestHeader (string name, Uri uri)
	{
		switch (name.ToLowerInvariant ()) {
		case "cookie":
		case "connection":
		case "keep-alive":
		case "proxy-connection":
		case "transfer-encoding":
		case "upgrade":
			return true;
		case "host":
			throw new NotSupportedException ($"Cronet derives the Host header from the request URI ({uri.Authority}); overriding it is not supported.");
		default:
			return false;
		}
	}

	static string? CombineCookies (string? user, string? container) =>
		user is null ? container : container is null ? user : $"{user}; {container}";

	public override void OnRedirectReceived (UrlRequest? urlRequest, UrlResponseInfo? info, string? newLocationUrl)
	{
		try {
			ArgumentNullException.ThrowIfNull (info);
			var previousUri = RequestUri;
			handler.StoreCookies (previousUri, info);

			var newUri = newLocationUrl is null ? null : new Uri (previousUri, newLocationUrl);
			bool follow = newUri is not null &&
				handler.AllowAutoRedirect &&
				redirectCount < handler.MaxAutomaticRedirections &&
				!(previousUri.Scheme == Uri.UriSchemeHttps && newUri.Scheme == Uri.UriSchemeHttp);

			if (newUri is null || !follow) {
				// HttpClientHandler semantics: surface the 3xx response. Cronet cannot read a redirect
				// response body, so its content is empty.
				var response = BuildResponse (info, new ByteArrayContent ([]));
				lock (gate)
					eof = true;
				Deliver (response);
				urlRequest?.Cancel ();
				return;
			}

			// Redirects are followed by starting a new UrlRequest instead of FollowRedirect, so that cookies
			// and credential headers are recomputed for the new origin (FollowRedirect resends the original headers).
			redirectCount++;
			ApplyRedirect (info.HttpStatusCode, newUri);
			lock (gate)
				redirectPending = true;
			urlRequest?.Cancel ();
		} catch (Exception e) {
			Fail (e);
			urlRequest?.Cancel ();
		}
	}

	void ApplyRedirect (int statusCode, Uri newUri)
	{
		bool switchToGet = statusCode switch {
			301 or 302 => request.Method == HttpMethod.Post,
			303 => request.Method != HttpMethod.Get && request.Method != HttpMethod.Head,
			_ => false,
		};
		if (switchToGet) {
			request.Method = HttpMethod.Get;
			request.Content = null;
			request.Headers.TransferEncodingChunked = false;
		}
		if (!string.Equals (RequestUri.GetLeftPart (UriPartial.Authority), newUri.GetLeftPart (UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
			request.Headers.Authorization = null;
		request.RequestUri = newUri;
	}

	public override void OnResponseStarted (UrlRequest? urlRequest, UrlResponseInfo? info)
	{
		try {
			ArgumentNullException.ThrowIfNull (info);
			handler.StoreCookies (RequestUri, info);
			Deliver (BuildResponse (info, new StreamContent (new CronetResponseStream (this))));
		} catch (Exception e) {
			Fail (e);
			urlRequest?.Cancel ();
		}
	}

	public override void OnReadCompleted (UrlRequest? urlRequest, UrlResponseInfo? info, ByteBuffer? byteBuffer)
	{
		TaskCompletionSource<int>? tcs;
		lock (gate) {
			tcs = readTcs;
			readTcs = null;
			readRegistration.Unregister ();
		}
		try {
			var buffer = readBuffer ?? throw new InvalidOperationException ("No read is pending.");
			int count = buffer.Position ();
			if (count > 0) {
				unsafe {
					var address = JNIEnv.GetDirectBufferAddress (buffer.Handle);
					new ReadOnlySpan<byte> ((void*) address, count).CopyTo (readDestination.Span);
				}
				GC.KeepAlive (buffer);
			}
			readDestination = default;
			tcs?.TrySetResult (count);
		} catch (Exception e) {
			tcs?.TrySetException (e);
			urlRequest?.Cancel ();
		}
	}

	public override void OnSucceeded (UrlRequest? urlRequest, UrlResponseInfo? info)
	{
		TaskCompletionSource<int>? tcs;
		lock (gate) {
			eof = true;
			finished = true;
			tcs = readTcs;
			readTcs = null;
		}
		tcs?.TrySetResult (0);
		Complete ();
	}

	public override void OnFailed (UrlRequest? urlRequest, UrlResponseInfo? info, CronetException? error)
	{
		Fail (CronetErrors.ToHttpRequestException (error));
		Complete ();
	}

	public override void OnCanceled (UrlRequest? urlRequest, UrlResponseInfo? info)
	{
		bool startNextHop;
		lock (gate) {
			if (eof) {
				// A non-followed redirect was already delivered as the final response.
				finished = true;
				current = null;
				Complete ();
				return;
			}
			startNextHop = redirectPending && !requestToken.IsCancellationRequested && terminalError is null;
			redirectPending = false;
			current = null;
		}
		urlRequest?.Dispose ();
		if (startNextHop) {
			_ = Task.Run (async () => {
				try {
					await StartHopAsync ().ConfigureAwait (false);
				} catch (Exception e) {
					Fail (e);
					Complete ();
				}
			});
			return;
		}
		Fail (new OperationCanceledException (requestToken));
		Complete ();
	}

	void CancelFromToken ()
	{
		UrlRequest? toCancel;
		lock (gate) {
			if (responseDelivered)
				return;
			toCancel = current;
		}
		if (toCancel is not null)
			toCancel.Cancel ();
		else
			responseTcs.TrySetCanceled (requestToken);
	}

	internal async ValueTask<int> ReadAsync (Memory<byte> destination, CancellationToken cancellationToken)
	{
		TaskCompletionSource<int> tcs;
		UrlRequest urlRequest;
		lock (gate) {
			if (terminalError is not null)
				throw new IOException ("The response ended prematurely.", terminalError);
			if (eof || destination.Length == 0)
				return 0;
			if (readTcs is not null)
				throw new InvalidOperationException ("Concurrent reads are not supported.");
			urlRequest = current ?? throw new ObjectDisposedException (nameof (CronetResponseStream));
			cancellationToken.ThrowIfCancellationRequested ();

			readBuffer ??= ByteBuffer.AllocateDirect (ReadBufferSize) ?? throw new InvalidOperationException ("ByteBuffer.AllocateDirect returned null.");
			readBuffer.Clear ();
			readBuffer.Limit (Math.Min (destination.Length, ReadBufferSize));
			readDestination = destination;
			tcs = readTcs = new TaskCompletionSource<int> (TaskCreationOptions.RunContinuationsAsynchronously);
			readRegistration = cancellationToken.UnsafeRegister (static s => ((UrlRequest?) s)?.Cancel (), urlRequest);
		}
		urlRequest.Read (readBuffer);
		try {
			return await tcs.Task.ConfigureAwait (false);
		} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			throw new OperationCanceledException (cancellationToken);
		}
	}

	internal void AbortResponse ()
	{
		UrlRequest? toCancel;
		lock (gate)
			toCancel = finished ? null : current;
		toCancel?.Cancel ();
	}

	void Deliver (HttpResponseMessage response)
	{
		lock (gate)
			responseDelivered = true;
		requestRegistration.Unregister ();
		if (!responseTcs.TrySetResult (response))
			response.Dispose ();
	}

	void Fail (Exception error)
	{
		TaskCompletionSource<int>? tcs;
		lock (gate) {
			finished = true;
			terminalError ??= error;
			tcs = readTcs;
			readTcs = null;
		}
		if (!responseTcs.Task.IsCompleted) {
			if (error is OperationCanceledException oce)
				responseTcs.TrySetCanceled (oce.CancellationToken);
			else
				responseTcs.TrySetException (error);
		}
		tcs?.TrySetException (error);
	}

	internal void Complete ()
	{
		if (Interlocked.Exchange (ref completed, 1) != 0)
			return;
		requestRegistration.Unregister ();
		readBuffer?.Dispose ();
		onCompleted ();
	}

	HttpResponseMessage BuildResponse (UrlResponseInfo info, HttpContent content)
	{
		var protocol = info.NegotiatedProtocol ?? "";
		request.Options.Set (CronetMessageHandler.NegotiatedProtocolKey, protocol);
		var response = new HttpResponseMessage ((HttpStatusCode) info.HttpStatusCode) {
			ReasonPhrase = info.HttpStatusText,
			RequestMessage = request,
			Version = MapVersion (protocol),
			Content = content,
		};

		var headers = info.AllHeadersAsList ?? [];
		bool bodyDecoded = false;
		foreach (var entry in headers) {
			if (string.Equals (entry.Key?.ToString (), "Content-Encoding", StringComparison.OrdinalIgnoreCase))
				bodyDecoded |= IsDecodedByCronet (entry.Value?.ToString ());
		}
		foreach (var entry in headers) {
			var name = entry.Key?.ToString ();
			var value = entry.Value?.ToString ();
			if (name is null || value is null)
				continue;
			if (bodyDecoded && (name.Equals ("Content-Encoding", StringComparison.OrdinalIgnoreCase) || name.Equals ("Content-Length", StringComparison.OrdinalIgnoreCase)))
				continue;
			if (!response.Headers.TryAddWithoutValidation (name, value))
				content.Headers.TryAddWithoutValidation (name, value);
		}
		return response;
	}

	// Cronet transparently decodes these encodings and does not let the caller opt out.
	static bool IsDecodedByCronet (string? encoding) =>
		encoding?.Trim ().ToLowerInvariant () is "gzip" or "x-gzip" or "deflate" or "br";

	internal static Version MapVersion (string protocol)
	{
		if (protocol.StartsWith ("h3", StringComparison.OrdinalIgnoreCase) || protocol.StartsWith ("quic", StringComparison.OrdinalIgnoreCase))
			return HttpVersion.Version30;
		if (protocol.Equals ("h2", StringComparison.OrdinalIgnoreCase))
			return HttpVersion.Version20;
		if (protocol.Equals ("http/1.1", StringComparison.OrdinalIgnoreCase))
			return HttpVersion.Version11;
		if (protocol.Equals ("http/1.0", StringComparison.OrdinalIgnoreCase))
			return HttpVersion.Version10;
		return HttpVersion.Unknown;
	}
}

sealed class CronetResponseStream (CronetRequestOperation operation) : Stream
{
	public override bool CanRead => true;
	public override bool CanSeek => false;
	public override bool CanWrite => false;
	public override long Length => throw new NotSupportedException ();
	public override long Position { get => throw new NotSupportedException (); set => throw new NotSupportedException (); }

	public override ValueTask<int> ReadAsync (Memory<byte> buffer, CancellationToken cancellationToken = default) =>
		operation.ReadAsync (buffer, cancellationToken);

	public override Task<int> ReadAsync (byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
		ReadAsync (buffer.AsMemory (offset, count), cancellationToken).AsTask ();

	public override int Read (byte[] buffer, int offset, int count) =>
		ReadAsync (buffer, offset, count, CancellationToken.None).GetAwaiter ().GetResult ();

	public override void Flush () { }
	public override long Seek (long offset, SeekOrigin origin) => throw new NotSupportedException ();
	public override void SetLength (long value) => throw new NotSupportedException ();
	public override void Write (byte[] buffer, int offset, int count) => throw new NotSupportedException ();

	protected override void Dispose (bool disposing)
	{
		if (disposing)
			operation.AbortResponse ();
		base.Dispose (disposing);
	}
}

sealed class CronetUploadDataProvider (Stream stream, long length) : UploadDataProvider
{
	long sent;

	public override long Length => length;

	public override void Read (UploadDataSink? sink, ByteBuffer? byteBuffer)
	{
		ArgumentNullException.ThrowIfNull (sink);
		ArgumentNullException.ThrowIfNull (byteBuffer);
		_ = ReadCoreAsync (sink, byteBuffer);
	}

	async Task ReadCoreAsync (UploadDataSink sink, ByteBuffer byteBuffer)
	{
		var array = ArrayPool<byte>.Shared.Rent (byteBuffer.Remaining ());
		try {
			int max = byteBuffer.Remaining ();
			if (length >= 0)
				max = (int) Math.Min (max, length - sent);
			int read = await stream.ReadAsync (array.AsMemory (0, max)).ConfigureAwait (false);
			if (read == 0 && length >= 0) {
				sink.OnReadError (new Java.IO.IOException ($"The request content ended after {sent} of {length} bytes."));
				return;
			}
			byteBuffer.Put (array, 0, read);
			sent += read;
			sink.OnReadSucceeded (length < 0 && read == 0);
		} catch (Exception e) {
			sink.OnReadError (new Java.IO.IOException (e.Message));
		} finally {
			ArrayPool<byte>.Shared.Return (array);
		}
	}

	public override void Rewind (UploadDataSink? sink)
	{
		ArgumentNullException.ThrowIfNull (sink);
		try {
			if (!stream.CanSeek) {
				sink.OnRewindError (new Java.IO.IOException ("The request content cannot be rewound."));
				return;
			}
			stream.Position = 0;
			sent = 0;
			sink.OnRewindSucceeded ();
		} catch (Exception e) {
			sink.OnRewindError (new Java.IO.IOException (e.Message));
		}
	}

	public override void Close ()
	{
		stream.Dispose ();
		base.Close ();
	}
}
