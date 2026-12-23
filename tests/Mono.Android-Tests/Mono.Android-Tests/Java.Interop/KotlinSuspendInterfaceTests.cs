#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	[TestClass]
	[TestCategory ("KotlinSuspendInterface")]
	public class KotlinSuspendInterfaceTests {

		sealed class Source : ISuspendSourceAsync {
			public Func<string, CancellationToken, Task<string?>> Load { get; set; } = (id, token) => Task.FromResult<string?> (id);
			public bool Saved { get; private set; }
			public override string Label => Saved ? "saved" : "reset";
			public override void Reset () => Saved = false;
			public override Task SaveAsync (CancellationToken cancellationToken = default)
			{
				Saved = true;
				return Task.CompletedTask;
			}
			public override Task<string?> LoadAsync (string id, CancellationToken cancellationToken = default) => Load (id, cancellationToken);
		}

		[TestMethod]
		public async Task ResultSuspensionExceptionAndCancellation ()
		{
			using var caller = new SuspendImplementations ();
			using var source = new Source ();
			Assert.AreEqual ("value", await caller.LoadAsync (source, "value"));
			Assert.AreEqual ("saved", await caller.SaveAsync (source));

			var entered = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
			var result = new TaskCompletionSource<string?> (TaskCreationOptions.RunContinuationsAsynchronously);
			source.Load = (id, token) => {
				entered.SetResult ();
				return result.Task;
			};
			var pending = caller.LoadAsync (source, "suspended");
			await entered.Task.WaitAsync (TimeSpan.FromSeconds (30));
			Assert.IsFalse (pending.IsCompleted);
			result.SetResult (null);
			Assert.IsNull (await pending.WaitAsync (TimeSpan.FromSeconds (30)));

			source.Load = (id, token) => throw new InvalidOperationException ("load failed");
			var error = await Assert.ThrowsAsync<InvalidOperationException> (() => caller.LoadAsync (source, "error"));
			Assert.AreEqual ("load failed", error.Message);

			var started = new TaskCompletionSource<CancellationToken> (TaskCreationOptions.RunContinuationsAsynchronously);
			var finished = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
			source.Load = async (id, token) => {
				started.SetResult (token);
				try {
					await Task.Delay (Timeout.Infinite, token);
					return id;
				} finally {
					finished.SetResult ();
				}
			};
			var canceled = caller.LoadAsync (source, "cancel");
			var callbackToken = await started.Task.WaitAsync (TimeSpan.FromSeconds (30));
			caller.CancelCurrent ();
			await Assert.ThrowsAsync<OperationCanceledException> (() => canceled.WaitAsync (TimeSpan.FromSeconds (30)));
			await finished.Task.WaitAsync (TimeSpan.FromSeconds (30));
			Assert.IsTrue (callbackToken.IsCancellationRequested);
		}
	}
}
