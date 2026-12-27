#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Java;

namespace Java.InteropTests
{
	[TestClass]
	[TestCategory ("ReactiveStreams")]
	public class ReactiveStreamsTests
	{
		[TestMethod]
		public async Task SubscriptionLifetimeAndBoundedDemand ()
		{
			using var publishers = new Publishers ();
			var items = new List<int?> ();
			var sequence = publishers.RangeAsAsyncEnumerable (3);
			for (int i = 0; i < 2; i++) {
				await foreach (var item in sequence)
					items.Add (item);
			}
			Assert.AreEqual ("1,2,3,1,2,3", string.Join (",", items));
			Assert.AreEqual (2, publishers.Subscriptions);
			Assert.AreEqual (0, publishers.Cancellations);
			Assert.AreEqual (1L, publishers.LargestRequest);

			await foreach (var item in publishers.ImplementationAsAsyncEnumerable (3)) {
				Assert.AreEqual (1, item);
				break;
			}
			Assert.AreEqual (1, publishers.Cancellations);
			Assert.AreEqual (7, publishers.ItemsSent);

			using (var cancellation = new CancellationTokenSource ()) {
				var canceled = await Assert.ThrowsAsync<OperationCanceledException> (async () => {
					await foreach (var _ in publishers.RangeAsAsyncEnumerable (3, cancellation.Token))
						cancellation.Cancel ();
				});
				Assert.AreEqual (cancellation.Token, canceled.CancellationToken);
				Assert.AreEqual (8, publishers.ItemsSent);
				Assert.AreEqual (2, publishers.Cancellations);
			}

			items.Clear ();
			var error = await Assert.ThrowsAsync<Java.Lang.IllegalStateException> (async () => {
				await foreach (var item in publishers.FailingAsAsyncEnumerable ())
					items.Add (item);
			});
			Assert.AreEqual ("1", string.Join (",", items));
			Assert.AreEqual ("publisher failed", error.Message);
			Assert.AreEqual (2, publishers.Cancellations);

			var earlyError = await Assert.ThrowsAsync<Java.Lang.IllegalStateException> (async () => {
				await foreach (var _ in publishers.ErrorBeforeSubscriptionAsAsyncEnumerable ()) {
				}
			});
			Assert.AreEqual ("publisher failed before subscription", earlyError.Message);

			foreach (var delaySubscription in new [] { false, true }) {
				using var cancellation = new CancellationTokenSource ();
				await using var iterator = publishers.WaitingAsAsyncEnumerable (delaySubscription, cancellation.Token).GetAsyncEnumerator ();
				var pending = iterator.MoveNextAsync ().AsTask ();
				Assert.IsFalse (pending.IsCompleted);
				var before = publishers.Cancellations;
				cancellation.Cancel ();
				var canceled = await Assert.ThrowsAsync<OperationCanceledException> (async () => await pending);
				Assert.AreEqual (cancellation.Token, canceled.CancellationToken);
				if (delaySubscription)
					publishers.CompleteSubscription ();
				Assert.AreEqual (before + 1, publishers.Cancellations);
			}
			Assert.AreEqual (1L, publishers.LargestRequest);
		}

		[TestMethod]
		public async Task CancellationWaitsForRequestToReturn ()
		{
			using var publishers = new Publishers ();
			using var cancellation = new CancellationTokenSource ();
			await using var iterator = publishers.BlockingRequestAsAsyncEnumerable (cancellation.Token).GetAsyncEnumerator ();
			var pending = Task.Run (async () => await iterator.MoveNextAsync ());
			bool cancellationOverlappedRequest = false;
			bool requestStarted = false;
			try {
				requestStarted = publishers.AwaitBlockingRequest ();
				cancellation.Cancel ();
				cancellationOverlappedRequest = publishers.WasBlockingCancelOverlappedRequest ();
			} finally {
				publishers.ReleaseBlockingRequest ();
			}
			var canceled = await Assert.ThrowsAsync<OperationCanceledException> (async () => await pending);
			Assert.AreEqual (cancellation.Token, canceled.CancellationToken);
			Assert.IsTrue (requestStarted, "The publisher did not enter Request.");
			Assert.IsFalse (cancellationOverlappedRequest);
			Assert.IsTrue (publishers.WasBlockingCanceled ());
		}
	}
}
