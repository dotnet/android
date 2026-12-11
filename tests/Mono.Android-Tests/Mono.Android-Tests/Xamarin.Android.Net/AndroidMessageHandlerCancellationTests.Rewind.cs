#nullable enable

#pragma warning disable CS0618 // These tests intentionally exercise the obsolete AndroidMessageHandler.

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Xamarin.Android.Net;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.NetTests
{
	public partial class AndroidMessageHandlerCancellationTests
	{
		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task HttpContentStreamIsRewoundAfterCancellation ()
		{
			const int requestContentLength = 1_000_000;
			const int requestTimeoutMilliseconds = 10_000;

			int testPort = GetAvailablePort ();
			using var listener = new HttpListener ();
			listener.Prefixes.Add ($"http://+:{testPort}/");
			listener.Start ();

			var requestBody = new byte [requestContentLength];
			for (int i = 0; i < requestBody.Length; i++)
				requestBody [i] = (byte) (i % 251);
			var cancellationObserved = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			var firstServerBodyRead = new TaskCompletionSource<int> (TaskCreationOptions.RunContinuationsAsynchronously);
			var firstServerTask = HandleCancelledRequest ();

			using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);
			using var retryCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource (testContext.CancellationToken);
			using var client = new HttpClient (new AndroidMessageHandler ());
			var contentStream = new ControlledSeekableStream (requestBody);
			using var content = new StreamContent (contentStream);
			using var request = new HttpRequestMessage (HttpMethod.Post, $"http://localhost:{testPort}/") { Content = content };
			Task firstRequestTask = Task.CompletedTask;
			Task retryServerTask = Task.CompletedTask;
			Task retryRequestTask = Task.CompletedTask;

			try {
				var stream = await content.ReadAsStreamAsync (testContext.CancellationToken);
				Assert.AreEqual (0, stream.Position, "Stream position should be 0 before first request");

				var firstResponseTask = client.SendAsync (request, cancellationTokenSource.Token);
				firstRequestTask = firstResponseTask;
				await WaitForTask (contentStream.FirstWriteCompletedTask, requestTimeoutMilliseconds, "The first request body did not start uploading.", testContext.CancellationToken).ConfigureAwait (false);
				await WaitForTask (firstServerBodyRead.Task, requestTimeoutMilliseconds, "The first server handler did not receive the request body prefix.", testContext.CancellationToken).ConfigureAwait (false);
				Assert.IsTrue (contentStream.IsFirstCopyBlocked, "The first content copy was not blocked after its initial destination write.");
				Assert.AreEqual (1, contentStream.CopyCount, "The first request should start exactly one content copy.");

				cancellationTokenSource.Cancel ();
				try {
					await WaitForTask (firstResponseTask, requestTimeoutMilliseconds, "The first request did not observe cancellation.", testContext.CancellationToken).ConfigureAwait (false);
					using var firstResponse = await firstResponseTask.ConfigureAwait (false);
					Assert.Fail ("The first request completed successfully instead of observing cancellation.");
				} catch (OperationCanceledException) {
				}

				cancellationObserved.TrySetResult (true);
				await WaitForTask (firstServerTask, requestTimeoutMilliseconds, "The first server handler did not finish after cancellation.", testContext.CancellationToken).ConfigureAwait (false);

				var streamAfterCancellation = await content.ReadAsStreamAsync (testContext.CancellationToken);
				Assert.AreEqual (0, streamAfterCancellation.Position, "Stream position should be 0 after cancellation (stream should be rewound)");
				Assert.AreEqual (1, contentStream.CopyCount, "Cancellation should finish the first content copy before retry.");

				retryServerTask = HandleRetryRequest ();
				using var retryRequest = new HttpRequestMessage (HttpMethod.Post, $"http://localhost:{testPort}/") { Content = content };
				var retryResponseTask = client.SendAsync (retryRequest, retryCancellationTokenSource.Token);
				retryRequestTask = retryResponseTask;
				var retryTasks = Task.WhenAll (retryResponseTask, retryServerTask);
				await WaitForTask (retryTasks, requestTimeoutMilliseconds, "The retry request and server handler did not finish.", testContext.CancellationToken).ConfigureAwait (false);

				using var retryResponse = await retryResponseTask.ConfigureAwait (false);
				Assert.IsTrue (retryResponse.IsSuccessStatusCode, "Second request should succeed with reused content");
				Assert.AreEqual (2, contentStream.CopyCount, "The retry should perform a second, ungated content copy.");

				var streamAfterRetry = await content.ReadAsStreamAsync (testContext.CancellationToken);
				Assert.AreEqual (0, streamAfterRetry.Position, "Stream position should be 0 after successful request");
			} finally {
				bool firstWriteCompletedBeforeCleanup = contentStream.FirstWriteCompletedTask.IsCompleted;
				bool firstServerBodyReadBeforeCleanup = firstServerBodyRead.Task.IsCompleted;
				bool firstRequestCompletedBeforeCleanup = firstRequestTask.IsCompleted;
				bool firstServerCompletedBeforeCleanup = firstServerTask.IsCompleted;
				bool retryRequestCompletedBeforeCleanup = retryRequestTask.IsCompleted;
				bool retryServerCompletedBeforeCleanup = retryServerTask.IsCompleted;
				bool firstRequestCancellationExpected = cancellationTokenSource.IsCancellationRequested || !firstRequestCompletedBeforeCleanup;

				cancellationObserved.TrySetResult (true);
				cancellationTokenSource.Cancel ();
				retryCancellationTokenSource.Cancel ();
				contentStream.ReleaseFirstCopy ();
				listener.Abort ();

				await Task.WhenAll (
					ObserveTaskAfterCleanup (contentStream.FirstWriteCompletedTask, "first destination write signal", firstWriteCompletedBeforeCleanup, cancellationExpected: !firstWriteCompletedBeforeCleanup, listenerAbortExpected: false),
					ObserveTaskAfterCleanup (firstServerBodyRead.Task, "first server body read signal", firstServerBodyReadBeforeCleanup, cancellationExpected: false, listenerAbortExpected: true),
					ObserveTaskAfterCleanup (firstRequestTask, "first request", firstRequestCompletedBeforeCleanup, cancellationExpected: firstRequestCancellationExpected, listenerAbortExpected: false),
					ObserveTaskAfterCleanup (firstServerTask, "first server handler", firstServerCompletedBeforeCleanup, cancellationExpected: false, listenerAbortExpected: true),
					ObserveTaskAfterCleanup (retryRequestTask, "retry request", retryRequestCompletedBeforeCleanup, cancellationExpected: !retryRequestCompletedBeforeCleanup, listenerAbortExpected: false),
					ObserveTaskAfterCleanup (retryServerTask, "retry server handler", retryServerCompletedBeforeCleanup, cancellationExpected: false, listenerAbortExpected: true)
				).ConfigureAwait (false);
			}

			async Task HandleCancelledRequest ()
			{
				try {
					var context = await listener.GetContextAsync ().ConfigureAwait (false);
					using var response = context.Response;
					Assert.AreEqual (requestBody.Length, context.Request.ContentLength64, "The first request declared an unexpected content length.");

					var buffer = new byte [4096];
					int bytesRead = await context.Request.InputStream.ReadAsync (buffer, 0, buffer.Length).ConfigureAwait (false);
					Assert.IsGreaterThan (0, bytesRead, "The first request ended before the server received its body prefix.");
					Assert.IsLessThan (context.Request.ContentLength64, bytesRead, "The first server read unexpectedly consumed the complete request body.");
					for (int i = 0; i < bytesRead; i++) {
						if (buffer [i] != requestBody [i])
							Assert.Fail ($"The first request body differed at offset {i}.");
					}

					firstServerBodyRead.TrySetResult (bytesRead);
					await cancellationObserved.Task.ConfigureAwait (false);
					response.Abort ();
				} catch (Exception ex) {
					firstServerBodyRead.TrySetException (ex);
					throw;
				}
			}

			async Task HandleRetryRequest ()
			{
				var context = await listener.GetContextAsync ().ConfigureAwait (false);
				using var response = context.Response;
				Assert.AreEqual (requestBody.Length, context.Request.ContentLength64, "The retry request declared an unexpected content length.");
				var buffer = new byte [4096];
				int totalBytesRead = 0;
				while (totalBytesRead < requestBody.Length) {
					int bytesToRead = Math.Min (buffer.Length, requestBody.Length - totalBytesRead);
					int bytesRead = await context.Request.InputStream.ReadAsync (buffer, 0, bytesToRead).ConfigureAwait (false);
					Assert.IsGreaterThan (0, bytesRead, "The retry request ended before the complete body was received.");
					for (int i = 0; i < bytesRead; i++) {
						if (buffer [i] != requestBody [totalBytesRead + i])
							Assert.Fail ($"The retry request body differed at offset {totalBytesRead + i}.");
					}
					totalBytesRead += bytesRead;
				}

				Assert.AreEqual (requestBody.Length, totalBytesRead, "The retry request did not contain the complete rewound body.");

				response.StatusCode = 200;
				response.ContentLength64 = 0;
				response.Close ();
			}

			async Task ObserveTaskAfterCleanup (Task task, string taskName, bool completedBeforeCleanup, bool cancellationExpected, bool listenerAbortExpected)
			{
				try {
					await WaitForTask (task, requestTimeoutMilliseconds, $"The {taskName} did not finish during cleanup.", CancellationToken.None).ConfigureAwait (false);
				} catch (OperationCanceledException) when (cancellationExpected) {
				} catch (HttpListenerException) when (listenerAbortExpected && !completedBeforeCleanup) {
				} catch (ObjectDisposedException) when (listenerAbortExpected && !completedBeforeCleanup) {
				} catch (IOException) when (listenerAbortExpected && !completedBeforeCleanup) {
				}
			}
		}

		static async Task WaitForTask (Task task, int timeoutMilliseconds, string failureMessage, CancellationToken cancellationToken)
		{
			try {
				await task.WaitAsync (TimeSpan.FromMilliseconds (timeoutMilliseconds), cancellationToken).ConfigureAwait (false);
			} catch (TimeoutException) {
				if (task.IsFaulted)
					await task.ConfigureAwait (false);
				Assert.Fail ($"{failureMessage} Timeout: {timeoutMilliseconds}ms.");
			}
		}

		sealed class ControlledSeekableStream : MemoryStream
		{
			readonly TaskCompletionSource<bool> firstWriteCompleted = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			readonly TaskCompletionSource<bool> releaseFirstCopy = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			int copyCount;
			int firstWriteLength;

			public ControlledSeekableStream (byte [] content)
				: base (content, writable: false)
			{
			}

			public int CopyCount => Volatile.Read (ref copyCount);

			public int FirstWriteLength => Volatile.Read (ref firstWriteLength);

			public Task FirstWriteCompletedTask => firstWriteCompleted.Task;

			public bool IsFirstCopyBlocked => firstWriteCompleted.Task.Status == TaskStatus.RanToCompletion && !releaseFirstCopy.Task.IsCompleted;

			public void ReleaseFirstCopy ()
			{
				releaseFirstCopy.TrySetResult (true);
				firstWriteCompleted.TrySetCanceled ();
			}

			public override Task CopyToAsync (Stream destination, int bufferSize, CancellationToken cancellationToken)
			{
				ArgumentNullException.ThrowIfNull (destination);
				if (bufferSize <= 0)
					throw new ArgumentOutOfRangeException (nameof (bufferSize));

				cancellationToken.ThrowIfCancellationRequested ();
				bool gateFirstCopy = Interlocked.Increment (ref copyCount) == 1;
				return CopyToAsyncCore (destination, bufferSize, cancellationToken, gateFirstCopy);
			}

			async Task CopyToAsyncCore (Stream destination, int bufferSize, CancellationToken cancellationToken, bool gateFirstCopy)
			{
				try {
					var buffer = new byte [bufferSize];
					int bytesRead;
					bool firstWrite = true;
					while ((bytesRead = await ReadAsync (buffer, 0, buffer.Length, cancellationToken).ConfigureAwait (false)) > 0) {
						await destination.WriteAsync (buffer, 0, bytesRead, cancellationToken).ConfigureAwait (false);
						if (gateFirstCopy && firstWrite) {
							await destination.FlushAsync (cancellationToken).ConfigureAwait (false);
							firstWrite = false;
							Volatile.Write (ref firstWriteLength, bytesRead);
							firstWriteCompleted.TrySetResult (true);
							await releaseFirstCopy.Task.WaitAsync (cancellationToken).ConfigureAwait (false);
						}
					}
				} catch (Exception ex) {
					if (gateFirstCopy)
						firstWriteCompleted.TrySetException (ex);
					throw;
				}
			}
		}
	}
}
