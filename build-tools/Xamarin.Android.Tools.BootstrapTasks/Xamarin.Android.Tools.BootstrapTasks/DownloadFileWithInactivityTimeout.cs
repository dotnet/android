#nullable enable
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// Adapted from https://github.com/dotnet/msbuild/blob/main/src/Tasks/DownloadFile.cs
// and https://github.com/dotnet/msbuild/pull/15800.

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Task = System.Threading.Tasks.Task;

namespace Xamarin.Android.Tools.BootstrapTasks
{
	[MSBuildMultiThreadableTask]
	public sealed class DownloadFileWithInactivityTimeout : MultithreadedAndroidTask, ICancelableTask
	{
		const int MaxAttempts = 5;
		const int DefaultTimeoutMilliseconds = 100_000;

		readonly CancellationTokenSource cancellation = new ();

		public override string TaskPrefix => "DownloadFile";

		[Required]
		public string SourceUrl { get; set; } = "";

		[Required]
		public string DestinationFolder { get; set; } = "";

		[Required]
		public string DestinationFileName { get; set; } = "";

		public int RetryBackoffMilliseconds { get; set; } = 30_000;
		public int HeaderTimeoutMilliseconds { get; set; } = DefaultTimeoutMilliseconds;
		public int InactivityTimeoutMilliseconds { get; set; } = DefaultTimeoutMilliseconds;
		public int AttemptTimeoutMilliseconds { get; set; } = 15 * 60 * 1000;

		public void Cancel () => cancellation.Cancel ();

		public override bool RunTask ()
		{
			var engine = BuildEngine as IBuildEngine3;
			engine?.Yield ();
			try {
				return DownloadWithRetriesAsync ().GetAwaiter ().GetResult ();
			} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
				return false;
			} finally {
				engine?.Reacquire ();
			}
		}

		async System.Threading.Tasks.Task<bool> DownloadWithRetriesAsync ()
		{
			AbsolutePath destination = TaskEnvironment.GetAbsolutePath (Path.Combine (DestinationFolder, DestinationFileName));
			if (!Uri.TryCreate (SourceUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) {
				Log.LogCodedError ("XA6100", Properties.Resources.XA6100, "<invalid endpoint>", destination, "Expected an absolute HTTP or HTTPS URL.");
				return false;
			}
			if (HeaderTimeoutMilliseconds <= 0 || InactivityTimeoutMilliseconds <= 0 || AttemptTimeoutMilliseconds <= 0 ||
				RetryBackoffMilliseconds is < 0 or > int.MaxValue / (MaxAttempts - 1)) {
				Log.LogCodedError ("XA6100", Properties.Resources.XA6100, GetEndpoint (uri), destination, "Invalid download timeout or retry delay.");
				return false;
			}

			using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds (HeaderTimeoutMilliseconds) };
			var token = cancellation.Token;

			for (int attempt = 1; ; attempt++) {
				var failure = await TryDownloadAsync (client, uri, destination, token).ConfigureAwait (false);
				if (failure is null) {
					return true;
				}
				var (endpoint, error, retry) = failure.Value;
				if (!retry || attempt == MaxAttempts) {
					Log.LogCodedError ("XA6100", Properties.Resources.XA6100, endpoint, destination, error);
					return false;
				}

				int delay = RetryBackoffMilliseconds * attempt;
				Log.LogMessage (MessageImportance.High, "Could not download from '{0}' to '{1}' (attempt {2} of {3}): {4} Retrying in {5} ms.",
					endpoint, destination, attempt, MaxAttempts, error, delay);
				await Task.Delay (delay, token).ConfigureAwait (false);
			}
		}

		async System.Threading.Tasks.Task<(string Endpoint, string Error, bool Retry)?> TryDownloadAsync (HttpClient client, Uri uri, AbsolutePath destination, CancellationToken token)
		{
			using var attempt = CancellationTokenSource.CreateLinkedTokenSource (token);
			attempt.CancelAfter (AttemptTimeoutMilliseconds);
			string endpoint = GetEndpoint (uri);
			try {
				using var response = await client.GetAsync (uri, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait (false);
				endpoint = GetEndpoint (response.RequestMessage?.RequestUri ?? uri);
				response.EnsureSuccessStatusCode ();
				Log.LogMessage (MessageImportance.High, "Downloading from '{0}' to '{1}' ({2} bytes).", endpoint, destination, response.Content.Headers.ContentLength);
				await SaveAsync (response.Content, destination, attempt.Token).ConfigureAwait (false);
				return null;
			} catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or InactivityTimeoutException) {
				token.ThrowIfCancellationRequested ();
				var (error, retry) = e switch {
					OperationCanceledException when attempt.IsCancellationRequested => ($"The transfer exceeded {AttemptTimeoutMilliseconds} ms.", true),
					OperationCanceledException { InnerException: TimeoutException } => ($"No response headers received within {HeaderTimeoutMilliseconds} ms.", true),
					InactivityTimeoutException => (e.Message, true),
					HttpRequestException { StatusCode: { } status } => ($"HTTP {(int) status} ({status}).", IsTransientStatus (status)),
					HttpRequestException http when GetSocketError (http) is { } socketError =>
						($"HTTP request failed: {http.HttpRequestError} ({socketError}).", IsTransientSocketError (socketError)),
					HttpRequestException http => ($"HTTP request failed: {http.HttpRequestError}.", http.HttpRequestError == HttpRequestError.ResponseEnded),
					HttpIOException http => ($"HTTP response failed: {http.HttpRequestError}.", http.HttpRequestError == HttpRequestError.ResponseEnded),
					IOException io when GetSocketError (io) is { } socketError =>
						($"Network transfer failed: {socketError}.", IsTransientSocketError (socketError)),
					_ => ($"{e.GetType ().Name} (0x{e.HResult:X8}).", false),
				};
				return (endpoint, error, retry);
			}
		}

		async Task SaveAsync (HttpContent content, AbsolutePath destination, CancellationToken token)
		{
			Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (DestinationFolder));

			// Publish only complete files, including downloads that have no checksum.
			AbsolutePath stagingFile = TaskEnvironment.GetAbsolutePath (destination.Value + "." + Path.GetRandomFileName () + ".download");
			bool stagingFileCreated = false;
			try {
				using (var target = new FileStream (stagingFile, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous })) {
					stagingFileCreated = true;
					using var source = await content.ReadAsStreamAsync (token).ConfigureAwait (false);
					await CopyWithInactivityTimeoutAsync (source, target, token).ConfigureAwait (false);
				}
				token.ThrowIfCancellationRequested ();
				File.Move (stagingFile, destination, overwrite: true);
				stagingFileCreated = false;
			} finally {
				if (stagingFileCreated) {
					File.Delete (stagingFile);
				}
			}
		}

		async Task CopyWithInactivityTimeoutAsync (Stream source, Stream target, CancellationToken token)
		{
			byte[] buffer = new byte [81920];
			long received = 0;
			using var readCancellation = CancellationTokenSource.CreateLinkedTokenSource (token);
			// Dispose to unblock streams that do not observe cancellation during a read.
			using var registration = readCancellation.Token.Register (source.Dispose);
			while (true) {
				readCancellation.CancelAfter (InactivityTimeoutMilliseconds);
				int read;
				try {
					read = await source.ReadAsync (buffer.AsMemory (), readCancellation.Token).ConfigureAwait (false);
					readCancellation.Token.ThrowIfCancellationRequested ();
				} catch (Exception e) when (readCancellation.IsCancellationRequested && (e is OperationCanceledException or IOException or ObjectDisposedException)) {
					token.ThrowIfCancellationRequested ();
					throw new InactivityTimeoutException (InactivityTimeoutMilliseconds, received);
				}
				readCancellation.CancelAfter (System.Threading.Timeout.Infinite);
				if (read == 0) {
					return;
				}
				await target.WriteAsync (buffer.AsMemory (0, read), token).ConfigureAwait (false);
				received += read;
			}
		}

		static string GetEndpoint (Uri uri) => uri.GetComponents (UriComponents.SchemeAndServer, UriFormat.UriEscaped);

		static SocketError? GetSocketError (Exception exception)
		{
			for (Exception? current = exception; current is not null; current = current.InnerException) {
				if (current is SocketException socket) {
					return socket.SocketErrorCode;
				}
			}
			return null;
		}

		static bool IsTransientStatus (HttpStatusCode status) =>
			status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
				or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

		static bool IsTransientSocketError (SocketError error) =>
			error is SocketError.TryAgain or SocketError.ConnectionAborted or SocketError.ConnectionReset or SocketError.ConnectionRefused
				or SocketError.NetworkDown or SocketError.NetworkReset or SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.TimedOut;

		sealed class InactivityTimeoutException (int milliseconds, long received)
			: TimeoutException ($"No response-body data received for {milliseconds} ms after {received} bytes.")
		{
		}
	}
}
