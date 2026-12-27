using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

using Android.OS;
using Android.Runtime;

namespace Android.App {

	internal class SyncContext : SynchronizationContext {

		public override SynchronizationContext CreateCopy ()
		{
			return new SyncContext ();
		}

		static bool EnsureLooper ([NotNullWhen (true)]Looper? looper, SendOrPostCallback d)
		{
			if (looper == null) {
				var message = $"No Android message loop is available. Skipping invocation of `{d.Method.DeclaringType?.FullName}.{d.Method.Name}`!";
				Logger.Log (LogLevel.Error, "DOTNET-synccontext", message);
				return false;
			}

			return true;
		}

		public override void Post (SendOrPostCallback d, object? state)
		{
			var looper = Application.Context?.MainLooper;
			if (!EnsureLooper (looper, d))
				return;
			using (var h = new Handler (looper)) {
				h.Post (() => d (state));
			}
		}

		public override void Send (SendOrPostCallback d, object? state)
		{
			var looper = Looper.MainLooper;
			if (!EnsureLooper (looper, d))
				return;
			if (Looper.MyLooper() == looper) {
				d (state);
				return;
			}
			var completion = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
			using (var h = new Handler (looper)) {
				if (!h.Post (() => {
					try {
						d (state);
					} catch (Exception ex) {
						completion.SetException (ex);
						return;
					}
					completion.SetResult (true);
				})) {
					throw new InvalidOperationException ("The callback could not be posted to the Android main looper.");
				}
			}
			completion.Task.GetAwaiter ().GetResult ();
		}
	}
}
