#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	[TestClass]
	[TestCategory ("KotlinAsyncLambda")]
	public class KotlinAsyncLambdaTests {

		[TestMethod]
		public async Task ResultAndUnit ()
		{
			using var lambdas = new AsyncLambdas ();
			Assert.AreEqual ("value=42", await lambdas.MapAsync (42, async (value, token) => {
				await Task.Delay (10, token);
				return $"value={value}";
			}));
			bool called = false;
			Assert.AreEqual ("done", await lambdas.RunAsync (async token => {
				await Task.Delay (10, token);
				called = true;
			}));
			Assert.IsTrue (called);
			Assert.AreEqual ("sync", await lambdas.MapAsync (42, value => "sync"));
		}

		[TestMethod]
		public async Task CompletesInsideFlowScope ()
		{
			using var lambdas = new AsyncLambdas ();
			Assert.AreEqual ("value=3", await lambdas.CombineAsync (async (value, token) => {
				await Task.Yield ();
				token.ThrowIfCancellationRequested ();
				return $"value={value}";
			}).WaitAsync (TimeSpan.FromSeconds (30)));
		}

		[TestMethod]
		public async Task Exception ()
		{
			using var lambdas = new AsyncLambdas ();
			var error = await Assert.ThrowsAsync<InvalidOperationException> (() => lambdas.RunAsync (async token => {
				await Task.Delay (10, token);
				throw new InvalidOperationException ("lambda failed");
			}));
			Assert.AreEqual ("lambda failed", error.Message);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public async Task Cancellation (bool fromKotlin)
		{
			using var lambdas = new AsyncLambdas ();
			using var cancellation = new CancellationTokenSource ();
			var entered = new TaskCompletionSource<CancellationToken> (TaskCreationOptions.RunContinuationsAsynchronously);
			var finished = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
			var operation = lambdas.RunAsync (async token => {
				entered.SetResult (token);
				try {
					await Task.Delay (Timeout.Infinite, token);
				} finally {
					finished.SetResult ();
				}
			}, cancellation.Token);
			var callbackToken = await entered.Task.WaitAsync (TimeSpan.FromSeconds (30));
			if (fromKotlin)
				lambdas.CancelCurrent ();
			else
				cancellation.Cancel ();
			await Assert.ThrowsAsync<OperationCanceledException> (() => operation.WaitAsync (TimeSpan.FromSeconds (30)));
			await finished.Task.WaitAsync (TimeSpan.FromSeconds (30));
			Assert.IsTrue (callbackToken.IsCancellationRequested);
		}

		[TestMethod]
		public async Task KotlinCancellationDoesNotWaitForTokenCallbacks ()
		{
			using var lambdas = new AsyncLambdas ();
			var registered = new TaskCompletionSource<CancellationTokenRegistration> (TaskCreationOptions.RunContinuationsAsynchronously);
			var callbackStarted = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
			var operationCompleted = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
			var operation = lambdas.RunAsync (async token => {
				var registration = token.Register (() => {
					callbackStarted.TrySetResult ();
					operationCompleted.Task.GetAwaiter ().GetResult ();
				});
				registered.TrySetResult (registration);
				await callbackStarted.Task;
			});

			var callbackRegistration = await registered.Task.WaitAsync (TimeSpan.FromSeconds (30));
			var cancel = Task.Run (lambdas.CancelCurrent);
			try {
				await callbackStarted.Task.WaitAsync (TimeSpan.FromSeconds (30));
				await Assert.ThrowsAsync<OperationCanceledException> (() => operation.WaitAsync (TimeSpan.FromSeconds (30)));
			} finally {
				operationCompleted.TrySetResult ();
				callbackRegistration.Dispose ();
			}
			await cancel.WaitAsync (TimeSpan.FromSeconds (30));
		}
	}
}
