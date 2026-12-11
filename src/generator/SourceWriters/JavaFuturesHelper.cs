using System;
using System.Collections.Generic;
using MonoDroid.Generation;

namespace generator.SourceWriters
{
	// Writes `__JavaFutures`, which the generated `*Async` methods for Java futures call.
	public static class JavaFuturesHelper
	{
		public const string TypeName = "global::__JavaFutures";

		const string ListenableFuture = "com.google.common.util.concurrent.ListenableFuture";
		const string CompletableFuture = "java.util.concurrent.CompletableFuture";

		// Returns the future type that `method` returns. The type must come from a referenced assembly,
		// so the bindings that declare the future types (Mono.Android and Guava) do not change.
		public static GenBase GetFutureType (Method method, CodeGenerationOptions opt) =>
			opt != null &&
			IsFutureType (method.RetVal.RawJavaType) &&
			!method.RetVal.IsArray &&
			string.IsNullOrEmpty (method.ManagedReturn) &&
			opt.SymbolTable.Lookup (method.RetVal.JavaName) is GenBase { IsGeneratable: false, JavaName: ListenableFuture or CompletableFuture } future ? future : null;

		static bool IsFutureType (string javaType) =>
			javaType.StartsWith (ListenableFuture, StringComparison.Ordinal) || javaType.StartsWith (CompletableFuture, StringComparison.Ordinal);

		public static void MarkUsed (GenBase future, CodeGenerationOptions opt)
		{
			if (future.JavaName == ListenableFuture)
				opt.UsesListenableFuture = true;
			else
				opt.UsesCompletableFuture = true;
		}

		static string GetTypeName (CodeGenerationOptions opt, string javaName) =>
			"global::" + ((GenBase) opt.SymbolTable.Lookup (javaName)).FullName;

		// `listen` makes the future call the listener when it completes.
		static string GetOverloads (string futureType, string listen) => $$"""

				public static Task AsTask (Func<{{futureType}}> invoke, CancellationToken cancellationToken) =>
					Start (invoke, cancellationToken);

				public static async Task<T> AsTask<T> (Func<{{futureType}}> invoke, Func<global::Java.Lang.Object, T> convert, CancellationToken cancellationToken) =>
					convert (await Start (invoke, cancellationToken).ConfigureAwait (false));

				static Task<global::Java.Lang.Object> Start (Func<{{futureType}}> invoke, CancellationToken cancellationToken) =>
					Listener.Start (invoke, (future, listener) => {{listen}}, cancellationToken);
			""";

		public static void Generate (CodeGenerationOptions opt, GenerationInfo gen_info)
		{
			var groups = new List<string> ();
			if (opt.UsesListenableFuture)
				groups.Add (GetOverloads (GetTypeName (opt, ListenableFuture), "future.AddListener (listener, listener)"));
			if (opt.UsesCompletableFuture)
				groups.Add (GetOverloads (GetTypeName (opt, CompletableFuture), "future.WhenComplete (listener)"));
			var overloads = string.Join ("\n", groups);
			var bi_consumer = opt.UsesCompletableFuture ? ", global::Java.Util.Functions.IBiConsumer" : "";
			var accept = opt.UsesCompletableFuture ? """


						// CompletableFuture.whenComplete
						public void Accept (global::Java.Lang.Object result, global::Java.Lang.Object exception) => Complete ();
				""" : "";

			using var sw = gen_info.OpenStream (opt.GetFileName ("__JavaFutures__"));
			sw.Write ($$"""
				// Generated for methods that return Java futures.
				#nullable disable

				using System;
				using System.Threading;
				using System.Threading.Tasks;

				static class __JavaFutures
				{{{overloads}}

					// The listener is also the executor of ListenableFuture.addListener, so it runs on the thread that completes the future.
					sealed class Listener : global::Java.Lang.Object, global::Java.Lang.IRunnable, global::Java.Util.Concurrent.IExecutor{{bi_consumer}}
					{
						static global::Java.Interop.JniType executionException;
						static global::Java.Interop.JniType cancellationException;

						readonly TaskCompletionSource<global::Java.Lang.Object> completion = new TaskCompletionSource<global::Java.Lang.Object> (TaskCreationOptions.RunContinuationsAsynchronously);
						readonly CancellationToken cancellationToken;
						global::Java.Util.Concurrent.IFuture future;
						CancellationTokenRegistration registration;

						Listener (CancellationToken cancellationToken)
						{
							this.cancellationToken = cancellationToken;
						}

						public static Task<global::Java.Lang.Object> Start<TFuture> (Func<TFuture> invoke, Action<TFuture, Listener> listen, CancellationToken cancellationToken)
							where TFuture : global::Java.Util.Concurrent.IFuture
						{
							if (cancellationToken.IsCancellationRequested)
								return Task.FromCanceled<global::Java.Lang.Object> (cancellationToken);

							var listener = new Listener (cancellationToken);
							try {
								var future = invoke ();
								listener.future = future;
								listener.registration = cancellationToken.Register (listener.Cancel);
								listen (future, listener);
							} catch (Exception e) {
								listener.completion.TrySetException (e);
								listener.registration.Unregister ();
							}
							return listener.completion.Task;
						}

						// ListenableFuture.addListener
						public void Run () => Complete ();

						public void Execute (global::Java.Lang.IRunnable command) => command.Run ();{{accept}}

						// The future is done, so `get` does not block.
						void Complete ()
						{
							try {
								try {
									completion.TrySetResult (future.Get ());
								} catch (global::Java.Lang.Throwable e) {
									// Trimming can remove the managed subclass without changing the Java throwable.
									if (IsJavaException (e, ref executionException, "java/util/concurrent/ExecutionException"))
										completion.TrySetException (e.Cause ?? e);
									else if (IsJavaException (e, ref cancellationException, "java/util/concurrent/CancellationException"))
										completion.TrySetCanceled (cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken (true));
									else
										throw;
								}
							} catch (Exception e) {
								completion.TrySetException (e);
							} finally {
								registration.Unregister ();
							}
						}

						static bool IsJavaException (global::Java.Lang.Throwable exception, ref global::Java.Interop.JniType cache, string className)
						{
							var type = global::Java.Interop.JniType.GetCachedJniType (ref cache, className);
							var peer = exception.PeerReference;
							var matches = peer.IsValid && type.IsInstanceOfType (peer);
							GC.KeepAlive (exception);
							return matches;
						}

						// Cancel the Task first: Java can run other listeners in `cancel`, and they can wait for this Task.
						// The Task is already canceled, so an exception from `cancel` does not escape to the CancellationTokenSource.
						void Cancel ()
						{
							completion.TrySetCanceled (cancellationToken);
							try {
								future?.Cancel (true);
							} catch (Exception) {
							}
						}
					}
				}

				""");
		}
	}
}
