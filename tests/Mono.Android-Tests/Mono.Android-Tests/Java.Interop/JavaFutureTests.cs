using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Java;

namespace Java.InteropTests {

	// Awaits the Java futures of the library in tests/Mono.Android-Tests.Gradle
	// with the generated `*Async` members.
	[TestClass]
	[TestCategory ("JavaFuture")]
	public class JavaFutureTests {

		[TestMethod]
		public async Task ListenableFutureResult ()
		{
			Assert.AreEqual ("Hello, Mono", await new Futures ().GreetAsync ("Mono"));
		}

		[TestMethod]
		public async Task ListenableFutureException ()
		{
			var e = await Assert.ThrowsAsync<Java.Lang.IllegalStateException> (() => new Futures ().FailAsync ("boom"));
			Assert.AreEqual ("boom", e.Message);
		}

		[TestMethod]
		public async Task ListenableFutureCancellation ()
		{
			var futures = new Futures ();
			using var cts = new CancellationTokenSource ();
			var task = futures.WaitForeverAsync (cts.Token);
			Assert.IsFalse (task.IsCompleted);

			cts.Cancel ();
			var e = await Assert.ThrowsAsync<OperationCanceledException> (() => task);
			Assert.AreEqual (cts.Token, e.CancellationToken);
			Assert.IsTrue (futures.IsPendingCancelled);
		}

		[TestMethod]
		public void ListenableFutureJavaCancellation ()
		{
			var futures = new Futures ();
			var task = futures.WaitForeverAsync ();

			Assert.IsTrue (futures.CancelPending ());
			Assert.IsTrue (task.IsCanceled);
		}

		[TestMethod]
		public async Task ListenableFutureCancelThrows ()
		{
			// The Java exception from `cancel` does not escape from `CancellationTokenSource.Cancel`.
			using var cts = new CancellationTokenSource ();
			var task = new Futures ().FailToCancelAsync (cts.Token);
			cts.Cancel ();
			var e = await Assert.ThrowsAsync<OperationCanceledException> (() => task);
			Assert.AreEqual (cts.Token, e.CancellationToken);
		}

		[TestMethod]
		public async Task CompletableFutureResult ()
		{
			Assert.AreEqual (5, await new Futures ().AddAsync (2, 3));
		}

		[TestMethod]
		public async Task CompletableFutureException ()
		{
			await Assert.ThrowsAsync<Java.Lang.ArithmeticException> (() => new Futures ().DivideAsync (1, 0));
		}
	}
}
