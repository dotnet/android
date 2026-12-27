#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests
{
	[TestClass]
	[TestCategory ("KotlinChannel")]
	public class KotlinChannelTests
	{
		[TestMethod]
		public async Task ItemsAndProducerOrder ()
		{
			var channels = new ReceiveChannels ();
			var names = new List<string> ();
			await foreach (var name in channels.NamesAsAsyncEnumerable ())
				names.Add (name);
			Assert.AreEqual ("a,,b", string.Join (",", names));

			var numbers = new List<int> ();
			await foreach (var number in channels.NumbersAsAsyncEnumerable (3))
				numbers.Add (number);
			Assert.AreEqual ("1,2,3", string.Join (",", numbers));
		}

		[TestMethod]
		public async Task BreakCancelsChannel ()
		{
			var channels = new ReceiveChannels ();
			await foreach (var _ in channels.NamesAsAsyncEnumerable ())
				break;
			Assert.IsTrue (channels.Names.IsClosedForReceive);
		}

		[TestMethod]
		public async Task Failure ()
		{
			var items = new List<int> ();
			var error = await Assert.ThrowsAsync<Java.Lang.IllegalStateException> (async () => {
				await foreach (var item in new ReceiveChannels ().FailingAsAsyncEnumerable ())
					items.Add (item);
			});
			Assert.AreEqual ("1", string.Join (",", items));
			Assert.AreEqual ("channel failed", error.Message);
		}

		[TestMethod]
		public async Task CancellationWhileWaiting ()
		{
			var channels = new ReceiveChannels ();
			using var cts = new CancellationTokenSource ();
			await using var iterator = channels.WaitingAsAsyncEnumerable (cts.Token).GetAsyncEnumerator ();
			var pending = iterator.MoveNextAsync ().AsTask ();
			Assert.IsFalse (pending.IsCompleted);
			cts.Cancel ();
			var error = await Assert.ThrowsAsync<OperationCanceledException> (async () => await pending);
			Assert.AreEqual (cts.Token, error.CancellationToken);
			Assert.IsTrue (channels.WaitingIsClosed);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public async Task CancellationBetweenItems (bool cancelBeforeStart)
		{
			var channels = new ReceiveChannels ();
			using var cts = new CancellationTokenSource ();
			if (cancelBeforeStart)
				cts.Cancel ();
			var items = 0;
			var error = await Assert.ThrowsAsync<OperationCanceledException> (async () => {
				await foreach (var _ in channels.NamesAsAsyncEnumerable (cts.Token)) {
					items++;
					cts.Cancel ();
				}
			});
			Assert.AreEqual (cts.Token, error.CancellationToken);
			Assert.AreEqual (cancelBeforeStart ? 0 : 1, items);
			Assert.IsTrue (channels.Names.IsClosedForReceive);
		}
	}
}
