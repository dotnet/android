#nullable enable
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// Adapted from https://github.com/dotnet/msbuild/blob/main/src/Tasks/DownloadFile.cs
// and https://github.com/dotnet/msbuild/pull/15800. Remove this task once the
// pinned SDK includes DownloadFile.InactivityTimeout.

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Task = System.Threading.Tasks.Task;

namespace Xamarin.Android.Tools.BootstrapTasks
{
	[MSBuildMultiThreadableTask]
	public sealed class DownloadFileWithInactivityTimeout : MultithreadedAndroidTask, ICancelableTask
	{
		readonly CancellationTokenSource cancellation = new ();

		public override string TaskPrefix => "DownloadFile";

		[Required]
		public string SourceUrl { get; set; } = "";

		[Required]
		public string DestinationFolder { get; set; } = "";

		[Required]
		public string DestinationFileName { get; set; } = "";

		public int Retries { get; set; }

		public int RetryDelayMilliseconds { get; set; } = 5000;

		public int Timeout { get; set; } = 100_000;

		public int InactivityTimeout { get; set; }

		public void Cancel () => cancellation.Cancel ();

		public override bool RunTask ()
		{
			var engine = BuildEngine as IBuildEngine3;
			engine?.Yield ();
			try {
				return DownloadWithRetriesAsync ().GetAwaiter ().GetResult ();
			} finally {
				engine?.Reacquire ();
			}
		}

		async System.Threading.Tasks.Task<bool> DownloadWithRetriesAsync ()
		{
			var uri = new Uri (SourceUrl, UriKind.Absolute);
			AbsolutePath destination = TaskEnvironment.GetAbsolutePath (Path.Combine (DestinationFolder, DestinationFileName));
			var token = cancellation.Token;

			for (int attempt = 0; ; attempt++) {
				try {
					await DownloadAsync (uri, destination, token).ConfigureAwait (false);
					return true;
				} catch (OperationCanceledException) when (token.IsCancellationRequested) {
					return false;
				} catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException or OperationCanceledException) {
					if (!IsRetriable (e) || attempt >= Retries) {
						Log.LogDebugMessage ("{0}", e);
						Log.LogCodedError ("XA6100", Properties.Resources.XA6100, SourceUrl, destination, e.Message);
						return false;
					}
					Log.LogMessage (MessageImportance.High, "Download failed: {0}. Retrying '{1}' in {2} ms (retry {3} of {4}).",
						e.Message, SourceUrl, RetryDelayMilliseconds, attempt + 1, Retries);
					try {
						await Task.Delay (RetryDelayMilliseconds, token).ConfigureAwait (false);
					} catch (OperationCanceledException) when (token.IsCancellationRequested) {
						return false;
					}
				}
			}
		}

		async Task DownloadAsync (Uri uri, AbsolutePath destination, CancellationToken token)
		{
			using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds (Timeout) };
			using var response = await client.GetAsync (uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait (false);
			response.EnsureSuccessStatusCode ();
			Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (DestinationFolder));

			bool completed = false;
			try {
				using (var target = new FileStream (destination, FileMode.Create, FileAccess.Write, FileShare.None)) {
					Log.LogMessage (MessageImportance.High, "Downloading '{0}' to '{1}' ({2} bytes).", SourceUrl, destination, response.Content.Headers.ContentLength);
					using var source = await response.Content.ReadAsStreamAsync (token).ConfigureAwait (false);
					if (InactivityTimeout > 0) {
						await CopyWithInactivityTimeoutAsync (source, target, token).ConfigureAwait (false);
					} else {
						await source.CopyToAsync (target, token).ConfigureAwait (false);
					}
				}
				completed = true;
			} finally {
				// A partial file must never satisfy the caller's !Exists() gate.
				if (!completed) {
					File.Delete (destination);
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
				readCancellation.CancelAfter (InactivityTimeout);
				int read;
				try {
					read = await source.ReadAsync (buffer.AsMemory (), readCancellation.Token).ConfigureAwait (false);
				} catch (Exception e) when (readCancellation.IsCancellationRequested) {
					token.ThrowIfCancellationRequested ();
					throw new TimeoutException ($"No response-body data received for {InactivityTimeout} ms after {received} bytes.", e);
				}
				readCancellation.CancelAfter (System.Threading.Timeout.Infinite);
				if (read == 0) {
					return;
				}
				await target.WriteAsync (buffer.AsMemory (0, read), token).ConfigureAwait (false);
				received += read;
			}
		}

		static bool IsRetriable (Exception e) =>
			e is TimeoutException ||
			e is HttpRequestException { InnerException: IOException } ||
			e is HttpRequestException { StatusCode: HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout };
	}
}
