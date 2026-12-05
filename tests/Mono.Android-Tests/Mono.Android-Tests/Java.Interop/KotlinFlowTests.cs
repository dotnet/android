using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	// Enumerates the Kotlin `Flow` members of the library in tests/Mono.Android-Tests.Gradle
	// with the generated `*AsAsyncEnumerable` members.
	[TestClass]
	[TestCategory ("KotlinFlow")]
	public class KotlinFlowTests {

		[TestMethod]
		public async Task Items ()
		{
			// val names: Flow<String> = flowOf("a", "b", "c")
			var names = new List<string> ();
			await foreach (var name in new Flows ().NamesAsAsyncEnumerable ())
				names.Add (name);
			Assert.AreEqual ("a,b,c", string.Join (",", names));
		}

		[TestMethod]
		public async Task BackPressureAndBreak ()
		{
			// `emit` waits for the consumer, so Kotlin emits one item at a time. Breaking out stops the flow.
			var flows = new Flows ();
			int last = 0;
			await foreach (int i in flows.NumbersAsAsyncEnumerable (100)) {
				Assert.AreEqual (last + 1, i);
				Assert.AreEqual (i, flows.Emitted);
				last = i;
				if (i == 3)
					break;
			}
			Assert.AreEqual (3, flows.Emitted);
			Assert.IsTrue (flows.Stopped);
		}

		[TestMethod]
		public async Task Cancellation ()
		{
			var flows = new Flows ();
			using var cts = new CancellationTokenSource ();
			var e = await Assert.ThrowsAsync<OperationCanceledException> (async () => {
				await foreach (int i in flows.NumbersAsAsyncEnumerable (100, cts.Token))
					cts.Cancel ();
			});
			Assert.AreEqual (cts.Token, e.CancellationToken);
			Assert.IsTrue (flows.Stopped);
			Assert.IsLessThan (100, flows.Emitted);
		}

		[TestMethod]
		public async Task CancellationPreservesConsumerException ()
		{
			using var cts = new CancellationTokenSource ();
			var e = await Assert.ThrowsAsync<InvalidOperationException> (async () => {
				await foreach (var _ in new Flows ().NumbersAsAsyncEnumerable (100, cts.Token)) {
					cts.Cancel ();
					throw new InvalidOperationException ("consumer failed");
				}
			});
			Assert.AreEqual ("consumer failed", e.Message);
		}

		[TestMethod]
		public async Task CancellationWaitsForFlowCleanup ()
		{
			var flows = new Flows ();
			using var cts = new CancellationTokenSource ();
			var collection = CancelAfterFirst (flows, cts);
			try {
				await Task.Run (() => flows.AwaitCleanupStarted ()).WaitAsync (TimeSpan.FromSeconds (30));
				Assert.IsFalse (collection.IsCompleted, "Cancellation completed before the flow cleanup finished.");
			} finally {
				flows.ReleaseCleanup ();
			}

			var e = await Assert.ThrowsAsync<OperationCanceledException> (() => collection);
			Assert.AreEqual (cts.Token, e.CancellationToken);
			Assert.IsTrue (flows.CleanupFinished);
		}

		[TestMethod]
		public async Task BreakReportsFlowCleanupFailure ()
		{
			var e = await Assert.ThrowsAsync<Java.Lang.IllegalStateException> (async () => {
				await foreach (var _ in new Flows ().CleanupFailsAsAsyncEnumerable ())
					break;
			});
			Assert.AreEqual ("cleanup failed", e.Message);
		}

		[TestMethod]
		public async Task CancellationReportsFlowCleanupFailure ()
		{
			using var cts = new CancellationTokenSource ();
			var e = await Assert.ThrowsAsync<Java.Lang.IllegalStateException> (async () => {
				await foreach (var _ in new Flows ().CleanupFailsAsAsyncEnumerable (cts.Token))
					cts.Cancel ();
			});
			Assert.AreEqual ("cleanup failed", e.Message);
		}

		[TestMethod]
		public async Task Failure ()
		{
			var items = new List<int> ();
			var e = await Assert.ThrowsAsync<Java.Lang.IllegalStateException> (async () => {
				await foreach (int i in new Flows ().FailingAsAsyncEnumerable ("boom"))
					items.Add (i);
			});
			Assert.AreEqual ("1", string.Join (",", items));
			Assert.AreEqual ("boom", e.Message);
		}

		static async Task CancelAfterFirst (Flows flows, CancellationTokenSource cts)
		{
			await foreach (var _ in flows.SlowCleanupAsAsyncEnumerable (cts.Token))
				cts.Cancel ();
		}
	}
}
