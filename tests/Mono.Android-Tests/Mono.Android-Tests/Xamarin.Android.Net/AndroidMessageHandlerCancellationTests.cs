#nullable enable

#pragma warning disable CS0618 // These tests intentionally exercise the obsolete AndroidMessageHandler.

using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using Xamarin.Android.Net;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.NetTests
{
	[TestClass]
	[TestCategory ("AndroidMessageHandlerCancellation")]
	public partial class AndroidMessageHandlerCancellationTests
	{
		const int StalledResponseContentLength = 1024 * 1024;
		const int UploadContentLength = 16 * 1024 * 1024;
		const int BodyReadBlockDelayMilliseconds = 250;
		const int PromptCancellationTimeoutMilliseconds = 3000;

		static readonly byte[] InitialResponseChunk = [42];
		StalledResponseServer? stalledResponseServer;
		readonly TestContext testContext;

		public AndroidMessageHandlerCancellationTests (TestContext testContext)
		{
			this.testContext = testContext;
		}

		[TestInitialize]
		public void SetUp ()
		{
			stalledResponseServer = new StalledResponseServer ();
		}

		[TestCleanup]
		public async Task TearDown ()
		{
			var server = stalledResponseServer;
			stalledResponseServer = null;

			if (server != null)
				await server.StopAsync ().ConfigureAwait (false);
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ResponseContentReadBodyReadCancellationIsPrompt ()
		{
			var server = stalledResponseServer ?? throw new InvalidOperationException ("The stalled response server was not initialized.");
			using var handler = new AndroidMessageHandler ();
			using var client = new HttpClient (handler);
			using var cts = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);
			using var request = new HttpRequestMessage (HttpMethod.Get, $"http://localhost:{server.Port}/");

			Task readTask = client.SendAsync (request, HttpCompletionOption.ResponseContentRead, cts.Token);

			await WaitForBodyReadToBlock (server.BodyStartedTask, testContext.CancellationToken).ConfigureAwait (false);
			cts.Cancel ();
			await AssertCanceledPromptly (readTask, server.ReleaseResponseBody, testContext.CancellationToken).ConfigureAwait (false);
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task RequestBodyUploadCancellationIsPrompt ()
		{
			using var uploadServer = new StalledRequestServer ();
			using var handler = new AndroidMessageHandler ();
			using var client = new HttpClient (handler);
			using var cts = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);
			using var request = new HttpRequestMessage (HttpMethod.Put, $"http://localhost:{uploadServer.Port}/upload") {
				// A large body ensures the socket send buffer fills while the server stalls reading it,
				// so the upload is still in progress when the caller cancels. The content streams the
				// bytes in small chunks instead of allocating the whole body up front.
				Content = new StreamingContent (UploadContentLength),
			};

			Task sendTask = client.SendAsync (request, HttpCompletionOption.ResponseHeadersRead, cts.Token);

			await WaitForBodyReadToBlock (uploadServer.BodyStartedTask, testContext.CancellationToken).ConfigureAwait (false);
			cts.Cancel ();
			await AssertCanceledPromptly (sendTask, uploadServer.ReleaseRequestBody, testContext.CancellationToken).ConfigureAwait (false);
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ResponseHeadersReadBodyReadCancellationIsPrompt ()
		{
			var server = stalledResponseServer ?? throw new InvalidOperationException ("The stalled response server was not initialized.");
			using var handler = new AndroidMessageHandler ();
			using var client = new HttpClient (handler);
			using var request = new HttpRequestMessage (HttpMethod.Get, $"http://localhost:{server.Port}/");
			using var response = await client.SendAsync (request, HttpCompletionOption.ResponseHeadersRead, testContext.CancellationToken).ConfigureAwait (false);
			using var readCts = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);

			Task readContentTask = response.Content.ReadAsByteArrayAsync (readCts.Token);

			await WaitForBodyReadToBlock (server.BodyStartedTask, testContext.CancellationToken).ConfigureAwait (false);
			readCts.Cancel ();
			await AssertCanceledPromptly (readContentTask, server.ReleaseResponseBody, testContext.CancellationToken).ConfigureAwait (false);
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ResponseHeadersReadDisposeResponseDuringCanceledBodyReadDoesNotRaceStreamDispose ()
		{
			var server = stalledResponseServer ?? throw new InvalidOperationException ("The stalled response server was not initialized.");
			using var handler = new AndroidMessageHandler ();
			using var client = new HttpClient (handler);
			using var request = new HttpRequestMessage (HttpMethod.Get, $"http://localhost:{server.Port}/");
			using var response = await client.SendAsync (request, HttpCompletionOption.ResponseHeadersRead, testContext.CancellationToken).ConfigureAwait (false);
			using var responseStream = await response.Content.ReadAsStreamAsync (testContext.CancellationToken).ConfigureAwait (false);
			using var readCts = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);
			var buffer = new byte [1];

			Assert.AreEqual (1, await responseStream.ReadAsync (buffer, 0, buffer.Length, testContext.CancellationToken).ConfigureAwait (false));
			Task readTask = responseStream.ReadAsync (buffer, 0, buffer.Length, readCts.Token);

			await WaitForBodyReadToBlock (server.BodyStartedTask, testContext.CancellationToken).ConfigureAwait (false);
			readCts.Cancel ();
			DisposeResponsePromptly (response);
			await AssertCanceledPromptly (readTask, server.ReleaseResponseBody, testContext.CancellationToken).ConfigureAwait (false);
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ResponseHeadersReadDisposeResponseDuringBodyReadDoesNotRaceStreamDispose ()
		{
			var server = stalledResponseServer ?? throw new InvalidOperationException ("The stalled response server was not initialized.");
			using var handler = new AndroidMessageHandler ();
			using var client = new HttpClient (handler);
			using var request = new HttpRequestMessage (HttpMethod.Get, $"http://localhost:{server.Port}/");
			using var response = await client.SendAsync (request, HttpCompletionOption.ResponseHeadersRead, testContext.CancellationToken).ConfigureAwait (false);
			using var responseStream = await response.Content.ReadAsStreamAsync (testContext.CancellationToken).ConfigureAwait (false);
			var buffer = new byte [1];

			Assert.AreEqual (1, await responseStream.ReadAsync (buffer, 0, buffer.Length, testContext.CancellationToken).ConfigureAwait (false));
			// This read intentionally has no token: the scenario is an abort driven only by disposing the response.
			Task<int> readTask = responseStream.ReadAsync (buffer, 0, buffer.Length);

			await WaitForBodyReadToBlock (server.BodyStartedTask, testContext.CancellationToken).ConfigureAwait (false);
			DisposeResponsePromptly (response);
			await AssertReadAbortedPromptly (readTask, server.ReleaseResponseBody, testContext.CancellationToken).ConfigureAwait (false);
		}

		// Token-only cancellation must disconnect the transport and unwind the parked read without
		// requiring the response to be disposed.
		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ResponseHeadersReadTokenPassedToReadCancelOnlyUnwindsCleanly ()
		{
			var server = stalledResponseServer ?? throw new InvalidOperationException ("The stalled response server was not initialized.");
			using var handler = new AndroidMessageHandler ();
			using var client = new HttpClient (handler);
			using var request = new HttpRequestMessage (HttpMethod.Get, $"http://localhost:{server.Port}/");
			using var response = await client.SendAsync (request, HttpCompletionOption.ResponseHeadersRead, testContext.CancellationToken).ConfigureAwait (false);
			using var responseStream = await response.Content.ReadAsStreamAsync (testContext.CancellationToken).ConfigureAwait (false);
			using var readCts = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);
			var buffer = new byte [1];

			Assert.AreEqual (1, await responseStream.ReadAsync (buffer, 0, buffer.Length, testContext.CancellationToken).ConfigureAwait (false));
			Task readTask = responseStream.ReadAsync (buffer, 0, buffer.Length, readCts.Token);

			await WaitForBodyReadToBlock (server.BodyStartedTask, testContext.CancellationToken).ConfigureAwait (false);
			readCts.Cancel ();
			// No Dispose here: the read must unwind purely from the token-driven abort.
			await AssertCanceledPromptly (readTask, server.ReleaseResponseBody, testContext.CancellationToken).ConfigureAwait (false);
		}

		// Concurrent caller cancellation and response disposal (the gRPC cancellation shape) must
		// coalesce their disconnect request and never race stream disposal or crash the process.
		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task ResponseHeadersReadTokenPassedToReadCancelAndDisposeConcurrentlyDoesNotCrash ()
		{
			var server = stalledResponseServer ?? throw new InvalidOperationException ("The stalled response server was not initialized.");
			using var handler = new AndroidMessageHandler ();
			using var client = new HttpClient (handler);
			using var request = new HttpRequestMessage (HttpMethod.Get, $"http://localhost:{server.Port}/");
			var response = await client.SendAsync (request, HttpCompletionOption.ResponseHeadersRead, testContext.CancellationToken).ConfigureAwait (false);
			var responseStream = await response.Content.ReadAsStreamAsync (testContext.CancellationToken).ConfigureAwait (false);
			using var readCts = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);
			var buffer = new byte [1];

			Assert.AreEqual (1, await responseStream.ReadAsync (buffer, 0, buffer.Length, testContext.CancellationToken).ConfigureAwait (false));
			Task<int> readTask = responseStream.ReadAsync (buffer, 0, buffer.Length, readCts.Token);

			await WaitForBodyReadToBlock (server.BodyStartedTask, testContext.CancellationToken).ConfigureAwait (false);

			// Fire both triggers concurrently, mirroring GrpcCall.CancelCallFromCancellationToken.
			Task disposeTask = Task.Run (() => response.Dispose ());
			readCts.Cancel ();
			await disposeTask.WaitAsync (testContext.CancellationToken).ConfigureAwait (false);

			await AssertReadFinishesPromptly (readTask, server.ReleaseResponseBody, testContext.CancellationToken).ConfigureAwait (false);
		}

		// Accepts any abort outcome (cancellation OR dispose-driven exception); only a hang
		// or a native crash (which kills the test process) is a failure.
		static async Task AssertReadFinishesPromptly (Task<int> readTask, Action releaseBody, CancellationToken cancellationToken)
		{
			var completed = await Task.WhenAny (readTask, Task.Delay (PromptCancellationTimeoutMilliseconds, cancellationToken)).ConfigureAwait (false);
			cancellationToken.ThrowIfCancellationRequested ();
			if (completed != readTask) {
				releaseBody ();
				await ObserveReadTaskAfterRelease (readTask).ConfigureAwait (false);
				Assert.Fail ($"Response body read did not finish within {PromptCancellationTimeoutMilliseconds}ms.");
			}

			try {
				await readTask.ConfigureAwait (false);
			} catch (Exception ex) when (ex is OperationCanceledException or System.IO.IOException or Java.IO.IOException or InvalidDataException or ObjectDisposedException or WebException) {
				return;
			}
		}

		static void DisposeResponsePromptly (HttpResponseMessage response)
		{
			var stopwatch = Stopwatch.StartNew ();
			response.Dispose ();
			stopwatch.Stop ();
			Assert.IsLessThan (PromptCancellationTimeoutMilliseconds, stopwatch.ElapsedMilliseconds, "Disposing the response blocked while aborting its active body read.");
		}

		static int GetAvailablePort ()
		{
			using var tcpListener = new TcpListener (IPAddress.Loopback, 0);
			tcpListener.Start ();
			int port = ((IPEndPoint) tcpListener.LocalEndpoint).Port;
			tcpListener.Stop ();
			return port;
		}

		static async Task WaitForBodyReadToBlock (Task bodyStarted, CancellationToken cancellationToken)
		{
			var completed = await Task.WhenAny (bodyStarted, Task.Delay (PromptCancellationTimeoutMilliseconds, cancellationToken)).ConfigureAwait (false);
			cancellationToken.ThrowIfCancellationRequested ();
			if (completed != bodyStarted)
				Assert.Fail ($"The test server did not start sending a response body within {PromptCancellationTimeoutMilliseconds}ms.");

			await bodyStarted.ConfigureAwait (false);
			await Task.Delay (BodyReadBlockDelayMilliseconds, cancellationToken).ConfigureAwait (false);
		}

		static async Task AssertCanceledPromptly (Task readTask, Action releaseBody, CancellationToken cancellationToken)
		{
			var completed = await Task.WhenAny (readTask, Task.Delay (PromptCancellationTimeoutMilliseconds, cancellationToken)).ConfigureAwait (false);
			cancellationToken.ThrowIfCancellationRequested ();
			if (completed != readTask) {
				releaseBody ();
				await ObserveReadTaskAfterRelease (readTask).ConfigureAwait (false);
				Assert.Fail ($"Response body read did not observe cancellation within {PromptCancellationTimeoutMilliseconds}ms.");
			}

			try {
				await readTask.ConfigureAwait (false);
				Assert.Fail ("Response body read completed successfully after cancellation.");
			} catch (OperationCanceledException) {
				return;
			}
		}

		static async Task AssertReadAbortedPromptly (Task<int> readTask, Action releaseBody, CancellationToken cancellationToken)
		{
			var completed = await Task.WhenAny (readTask, Task.Delay (PromptCancellationTimeoutMilliseconds, cancellationToken)).ConfigureAwait (false);
			cancellationToken.ThrowIfCancellationRequested ();
			if (completed != readTask) {
				releaseBody ();
				await ObserveReadTaskAfterRelease (readTask).ConfigureAwait (false);
				Assert.Fail ($"Response body read was not aborted within {PromptCancellationTimeoutMilliseconds}ms.");
			}

			try {
				Assert.AreEqual (0, await readTask.ConfigureAwait (false));
			} catch (Exception ex) when (ex is OperationCanceledException or System.IO.IOException or Java.IO.IOException or InvalidDataException or ObjectDisposedException or WebException) {
				// Disposing the response aborts the read; it may surface either as an OperationCanceledException
				// (the abort is driven by an internal CancellationTokenSource) or as a transport exception.
				return;
			}
		}

		static async Task ObserveReadTaskAfterRelease (Task readTask)
		{
			var completed = await Task.WhenAny (readTask, Task.Delay (PromptCancellationTimeoutMilliseconds)).ConfigureAwait (false);
			if (completed != readTask)
				return;

			try {
				await readTask.ConfigureAwait (false);
			} catch (Exception ex) {
				Console.WriteLine ($"Exception after releasing stalled response body: {ex}");
			}
		}

		sealed class StalledResponseServer
		{
			readonly HttpListener listener;
			readonly TaskCompletionSource<bool> bodyStarted = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			readonly TaskCompletionSource<bool> releaseBody = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			readonly Task serverTask;

			public StalledResponseServer ()
			{
				Port = GetAvailablePort ();
				listener = new HttpListener ();
				listener.Prefixes.Add ($"http://localhost:{Port}/");
				listener.Start ();

				serverTask = ServeStalledResponseBody ();
			}

			public int Port { get; }

			public Task BodyStartedTask => bodyStarted.Task;

			public async Task StopAsync ()
			{
				ReleaseResponseBody ();
				listener.Close ();
				await ObserveServerTask ().ConfigureAwait (false);
			}

			public void ReleaseResponseBody ()
			{
				releaseBody.TrySetResult (true);
			}

			async Task ServeStalledResponseBody ()
			{
				try {
					var context = await listener.GetContextAsync ().ConfigureAwait (false);
					using var response = context.Response;
					response.StatusCode = 200;
					response.ContentLength64 = StalledResponseContentLength;
					await response.OutputStream.WriteAsync (InitialResponseChunk, 0, InitialResponseChunk.Length).ConfigureAwait (false);
					await response.OutputStream.FlushAsync ().ConfigureAwait (false);
					bodyStarted.TrySetResult (true);

					await releaseBody.Task.ConfigureAwait (false);
					await WriteRemainingResponseBody (response).ConfigureAwait (false);
				} catch (Exception ex) {
					if (!BodyStartedTask.IsCompleted) {
						bodyStarted.TrySetException (ex);
						return;
					}
					Console.WriteLine ($"Exception while serving stalled response body: {ex}");
				}
			}

			async Task WriteRemainingResponseBody (HttpListenerResponse response)
			{
				var buffer = new byte [4096];
				int remainingBytes = StalledResponseContentLength - InitialResponseChunk.Length;
				while (remainingBytes > 0) {
					int bytesToWrite = Math.Min (remainingBytes, buffer.Length);
					await response.OutputStream.WriteAsync (buffer, 0, bytesToWrite).ConfigureAwait (false);
					remainingBytes -= bytesToWrite;
				}
			}

			async Task ObserveServerTask ()
			{
				var completed = await Task.WhenAny (serverTask, Task.Delay (PromptCancellationTimeoutMilliseconds)).ConfigureAwait (false);
				if (completed != serverTask)
					return;

				await serverTask.ConfigureAwait (false);
			}
		}

		sealed class StreamingContent : HttpContent
		{
			readonly long length;

			public StreamingContent (long length)
			{
				this.length = length;
			}

			protected override Task<Stream> CreateContentReadStreamAsync ()
			{
				// AndroidMessageHandler uses ReadAsStreamAsync () before uploading; override this to avoid
				// HttpContent's default full-buffering behavior for custom content.
				return Task.FromResult<Stream> (new ZeroStream (length));
			}

			protected override async Task SerializeToStreamAsync (Stream stream, System.Net.TransportContext? context)
			{
				using var source = new ZeroStream (length);
				await source.CopyToAsync (stream, 4096).ConfigureAwait (false);
			}

			protected override bool TryComputeLength (out long computedLength)
			{
				computedLength = length;
				return true;
			}

			sealed class ZeroStream : Stream
			{
				readonly long length;
				long position;

				public ZeroStream (long length)
				{
					this.length = length;
				}

				public override bool CanRead => true;
				public override bool CanSeek => false;
				public override bool CanWrite => false;
				public override long Length => length;

				public override long Position {
					get => position;
					set => throw new NotSupportedException ();
				}

				public override int Read (byte [] buffer, int offset, int count)
				{
					if (position >= length)
						return 0;

					int toRead = (int) Math.Min (count, length - position);
					Array.Clear (buffer, offset, toRead);
					position += toRead;
					return toRead;
				}

				public override ValueTask<int> ReadAsync (Memory<byte> buffer, CancellationToken cancellationToken = default)
				{
					if (position >= length)
						return new ValueTask<int> (0);

					int toRead = (int) Math.Min (buffer.Length, length - position);
					buffer.Span.Slice (0, toRead).Clear ();
					position += toRead;
					return new ValueTask<int> (toRead);
				}

				public override void Flush () { }
				public override long Seek (long offset, SeekOrigin origin) => throw new NotSupportedException ();
				public override void SetLength (long value) => throw new NotSupportedException ();
				public override void Write (byte [] buffer, int offset, int count) => throw new NotSupportedException ();
			}
		}

		sealed class StalledRequestServer : IDisposable
		{
			readonly TcpListener listener;
			readonly TaskCompletionSource<bool> bodyStarted = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			readonly TaskCompletionSource<bool> releaseBody = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			readonly Task serverTask;

			public StalledRequestServer ()
			{
				listener = new TcpListener (IPAddress.Loopback, 0);
				listener.Start ();
				Port = ((IPEndPoint) listener.LocalEndpoint).Port;

				serverTask = StallRequestBody ();
			}

			public int Port { get; }

			public Task BodyStartedTask => bodyStarted.Task;

			public void ReleaseRequestBody ()
			{
				releaseBody.TrySetResult (true);
			}

			public void Dispose ()
			{
				ReleaseRequestBody ();
				try {
					listener.Stop ();
				} catch (Exception ex) {
					Console.WriteLine ($"Exception while stopping the stalled request server: {ex}");
				}
			}

			async Task StallRequestBody ()
			{
				try {
					using var client = await listener.AcceptTcpClientAsync ().ConfigureAwait (false);
					using var stream = client.GetStream ();

					// Read just the request headers so the upload phase begins, then stop reading the body
					// to keep the socket send buffer full on the client side until released.
					await ReadRequestHeaders (stream).ConfigureAwait (false);
					bodyStarted.TrySetResult (true);

					await releaseBody.Task.ConfigureAwait (false);
				} catch (Exception ex) {
					if (!BodyStartedTask.IsCompleted) {
						bodyStarted.TrySetException (ex);
						return;
					}
					Console.WriteLine ($"Exception while stalling the request body: {ex}");
				}
			}

			static async Task ReadRequestHeaders (NetworkStream stream)
			{
				var buffer = new byte [1];
				int consecutiveLineEndChars = 0;
				while (consecutiveLineEndChars < 4) {
					int read = await stream.ReadAsync (buffer, 0, 1).ConfigureAwait (false);
					if (read == 0)
						break;

					byte b = buffer [0];
					if (b == '\r' || b == '\n')
						consecutiveLineEndChars++;
					else
						consecutiveLineEndChars = 0;
				}
			}
		}
	}
}
