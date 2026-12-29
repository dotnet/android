using MonoDroid.Generation;

namespace generator.SourceWriters
{
	// Writes `__KotlinCoroutines`, which the generated `*Async` methods for Kotlin `suspend` functions call.
	// Most Kotlin types are bound; `kotlin.Result$Failure` is accessed by name through JNI.
	public static class KotlinCoroutinesHelper
	{
		public const string TypeName = "global::__KotlinCoroutines";

		public static bool IsSupported (CodeGenerationOptions opt) =>
			GetTypeName (opt, "kotlin.coroutines.Continuation") != null &&
			GetTypeName (opt, "kotlin.coroutines.CoroutineContext") != null &&
			GetTypeName (opt, "kotlin.coroutines.EmptyCoroutineContext") != null &&
			GetTypeName (opt, "kotlin.coroutines.intrinsics.IntrinsicsKt") != null;

		static string GetTypeName (CodeGenerationOptions opt, string javaName) =>
			opt.SymbolTable.Lookup (javaName) is GenBase gen ? "global::" + gen.FullName : null;

		static string GetSuspendLambdaSupport (CodeGenerationOptions opt)
		{
			if (!opt.UsesKotlinSuspendLambdas && !opt.UsesKotlinSuspendInterfaces)
				return "";

			var continuation = GetTypeName (opt, "kotlin.coroutines.Continuation");
			var intrinsics = GetTypeName (opt, "kotlin.coroutines.intrinsics.IntrinsicsKt");
			var job = GetTypeName (opt, "kotlinx.coroutines.Job");
			var job_kt = GetTypeName (opt, "kotlinx.coroutines.JobKt");
			var completable_job = GetTypeName (opt, "kotlinx.coroutines.CompletableJob");
			var disposable = GetTypeName (opt, "kotlinx.coroutines.DisposableHandle");
			var use_job = job != null && job_kt != null && completable_job != null && disposable != null && KotlinFunctionsHelper.IsSupported (opt, 1);
			if (use_job)
				opt.KotlinFunctionArities.Add (1);

			var cancellation = use_job ? $$"""
							var cancellation = new CancellationTokenSource ();
							Task cancellationTask = Task.CompletedTask;
							Task pendingCancellation = Task.CompletedTask;
							var gate = new object ();
							bool completed = false;
							var handler = new {{KotlinFunctionsHelper.TypeName}}.Function1 (cause => {
								lock (gate) {
									if (!completed && cause != null)
										cancellationTask = cancellation.CancelAsync ();
								}
								return {{KotlinFunctionsHelper.TypeName}}.Unit;
							});
							{{completable_job}} childJob = null;
							{{disposable}} registration = null;
				""" : "";
			var register = use_job ? $$"""
								var parentJob = GetJob (continuation);
								if (parentJob != null) {
									// A child with no coroutine completes on cancellation, even while the parent waits for this callback to return.
									childJob = {{job_kt}}.Job (parentJob);
									registration = childJob.InvokeOnCompletion (handler);
								}
				""" : "";
			var cleanup = use_job ? """
							} finally {
								lock (gate) {
									completed = true;
									pendingCancellation = cancellationTask;
								}
								registration?.Dispose ();
								childJob?.Complete ();
								GC.KeepAlive (handler);
				""" : "";
			var finish = use_job ? """
							try {
								continuation.ResumeWith (result);
							} finally {
								try {
									await pendingCancellation.ConfigureAwait (false);
								} finally {
									cancellation.Dispose ();
								}
							}
				""" : """
							continuation.ResumeWith (result);
				""";
			var get_job = use_job ? $$"""

					// Job.Key is not exposed by all versions of the kotlinx.coroutines binding.
					static {{job}} GetJob ({{continuation}} continuation)
					{
						using var type = new global::Java.Interop.JniType ("kotlinx/coroutines/Job");
						using var contextType = new global::Java.Interop.JniType ("kotlin/coroutines/CoroutineContext");
						var keyField = global::Android.Runtime.JNIEnv.GetStaticFieldID (type.PeerReference.Handle, "Key", "Lkotlinx/coroutines/Job$Key;");
						var key = global::Android.Runtime.JNIEnv.GetStaticObjectField (type.PeerReference.Handle, keyField);
						var context = continuation.Context;
						try {
							var get = global::Android.Runtime.JNIEnv.GetMethodID (contextType.PeerReference.Handle, "get", "(Lkotlin/coroutines/CoroutineContext$Key;)Lkotlin/coroutines/CoroutineContext$Element;");
							var handle = global::Android.Runtime.JNIEnv.CallObjectMethod (context.Handle, get, new global::Android.Runtime.JValue (key));
							return global::Java.Lang.Object.GetObject<{{job}}> (handle, global::Android.Runtime.JniHandleOwnership.TransferLocalRef);
						} finally {
							global::Android.Runtime.JNIEnv.DeleteLocalRef (key);
							GC.KeepAlive (context);
						}
					}
				""" : "";

			return $$"""

					public static global::Java.Lang.Object InvokeSuspend ({{continuation}} continuation, Func<CancellationToken, Task<global::Java.Lang.Object>> invoke)
					{
						continuation = {{intrinsics}}.Intercepted (continuation);
						// Resume through Kotlin's dispatcher, and never re-enter the caller on this stack.
						_ = Task.Run (async () => {
							global::Java.Lang.Object result;
				{{cancellation}}
							try {
				{{register}}
								result = await invoke ({{(use_job ? "cancellation.Token" : "CancellationToken.None")}}).ConfigureAwait (false);
							} catch (Exception e) {
								using var canceled = e is OperationCanceledException
									? new global::Java.Util.Concurrent.CancellationException (e.Message)
									: null;
								var exception = canceled ?? global::Java.Lang.Throwable.FromException (e);
								var handle = global::Android.Runtime.JNIEnv.CreateInstance ("kotlin/Result$Failure", "(Ljava/lang/Throwable;)V", new global::Android.Runtime.JValue (exception));
								GC.KeepAlive (exception);
								result = global::Java.Lang.Object.GetObject<global::Java.Lang.Object> (handle, global::Android.Runtime.JniHandleOwnership.TransferLocalRef);
				{{cleanup}}
							}
				{{finish}}
						});
						return Continuation.Suspended;
					}
				{{get_job}}
				""";
		}

		public static bool IsFlowSupported (CodeGenerationOptions opt) =>
			IsSupported (opt) &&
			GetTypeName (opt, "kotlinx.coroutines.flow.Flow") != null &&
			GetTypeName (opt, "kotlinx.coroutines.flow.FlowCollector") != null &&
			GetTypeName (opt, "kotlin.Unit") != null;

		public static bool IsChannelSupported (CodeGenerationOptions opt) =>
			IsSupported (opt) &&
			GetTypeName (opt, "kotlinx.coroutines.channels.ReceiveChannel") != null &&
			GetTypeName (opt, "kotlinx.coroutines.channels.ChannelIterator") != null;

		static string GetChannelSupport (CodeGenerationOptions opt)
		{
			if (!opt.UsesKotlinChannels)
				return "";

			var channel = GetTypeName (opt, "kotlinx.coroutines.channels.ReceiveChannel");
			return $$"""

					public static async IAsyncEnumerable<T> AsAsyncEnumerable<T> ({{channel}} channel, Func<global::Java.Lang.Object, T> convert, [EnumeratorCancellation] CancellationToken cancellationToken)
					{
						try {
							cancellationToken.ThrowIfCancellationRequested ();
							var iterator = channel.Iterator ();
							while (await InvokeAsync<bool> (
									continuation => iterator.HasNext (continuation),
									value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Boolean> (value).BooleanValue (),
									cancellationToken).ConfigureAwait (false)) {
								cancellationToken.ThrowIfCancellationRequested ();
								yield return convert (iterator.Next ());
							}
						} finally {
							channel.Cancel (null);
						}
					}
				""";
		}

		// Kotlin calls `emit` for each item. `emit` suspends until the consumer asks for the next item,
		// and fails with a `CancellationException` when the consumer stops.
		static string GetFlowSupport (CodeGenerationOptions opt)
		{
			if (!opt.UsesKotlinFlows)
				return "";

			var continuation = GetTypeName (opt, "kotlin.coroutines.Continuation");
			var flow = GetTypeName (opt, "kotlinx.coroutines.flow.Flow");
			var flow_collector = GetTypeName (opt, "kotlinx.coroutines.flow.FlowCollector");
			var unit = GetTypeName (opt, "kotlin.Unit");
			var intrinsics = GetTypeName (opt, "kotlin.coroutines.intrinsics.IntrinsicsKt");

			return $$"""

					public static async IAsyncEnumerable<T> AsAsyncEnumerable<T> ({{flow}} flow, Func<global::Java.Lang.Object, T> convert, [EnumeratorCancellation] CancellationToken cancellationToken)
					{
						var collector = new FlowCollector ();
						var operation = Continuation.StartFlow (continuation => flow.Collect (collector, continuation), cancellationToken);
						var done = operation.Completion;
						try {
							while (true) {
								var next = collector.Next;
								if (await Task.WhenAny (done, next).ConfigureAwait (false) == done)
									break;
								yield return convert (await next.ConfigureAwait (false));
								// When the consumer cancels in the loop body, do not resume `emit`; `Stop` fails it.
								if (done.IsCompleted)
									break;
								collector.Resume ();
							}
						} finally {
							collector.Stop ();
							// Wait for the coroutine's final continuation, not the task that cancellation can complete early.
							try {
								await operation.CoroutineCompletion.ConfigureAwait (false);
							} catch (OperationCanceledException) {
							}
						}
						await done.ConfigureAwait (false);
					}

					sealed class FlowCollector : global::Java.Lang.Object, {{flow_collector}}
					{
						readonly object gate = new object ();
						TaskCompletionSource<global::Java.Lang.Object> next = new TaskCompletionSource<global::Java.Lang.Object> (TaskCreationOptions.RunContinuationsAsynchronously);
						{{continuation}} emitter;
						bool stopped;

						public Task<global::Java.Lang.Object> Next {
							get { lock (gate) return next.Task; }
						}

						public global::Java.Lang.Object Emit (global::Java.Lang.Object value, {{continuation}} continuation)
						{
							// Resume through the flow's dispatcher, not on the consumer's thread.
							continuation = {{intrinsics}}.Intercepted (continuation);
							lock (gate) {
								if (!stopped) {
									emitter = continuation;
									next.TrySetResult (value);
									return Continuation.Suspended;
								}
							}
							// Do not throw through JNI: suspend, and then fail `emit` on another thread.
							Task.Run (() => continuation.ResumeWith (Continuation.CreateCanceledResult ()));
							return Continuation.Suspended;
						}

						public void Resume ()
						{
							{{continuation}} continuation;
							lock (gate) {
								continuation = emitter;
								emitter = null;
								next = new TaskCompletionSource<global::Java.Lang.Object> (TaskCreationOptions.RunContinuationsAsynchronously);
							}
							continuation.ResumeWith ({{unit}}.Instance);
						}

						public void Stop ()
						{
							{{continuation}} continuation;
							lock (gate) {
								stopped = true;
								continuation = emitter;
								emitter = null;
							}
							continuation?.ResumeWith (Continuation.CreateCanceledResult ());
						}
					}
				""";
		}

		public static void Generate (CodeGenerationOptions opt, GenerationInfo gen_info)
		{
			var continuation = GetTypeName (opt, "kotlin.coroutines.Continuation");
			var context = GetTypeName (opt, "kotlin.coroutines.CoroutineContext");
			var empty_context = GetTypeName (opt, "kotlin.coroutines.EmptyCoroutineContext");
			var intrinsics = GetTypeName (opt, "kotlin.coroutines.intrinsics.IntrinsicsKt");

			// With kotlinx.coroutines, the context is a `Job`, so cancellation also stops cancellable Kotlin code.
			var job = GetTypeName (opt, "kotlinx.coroutines.Job");
			var job_kt = GetTypeName (opt, "kotlinx.coroutines.JobKt");
			var use_job = job != null && job_kt != null;
			var job_field = use_job ? $"readonly {job} job = {job_kt}.Job (null);" : "";
			var context_value = use_job ? "job" : empty_context + ".Instance";
			var cancel_job = use_job ? " job.Cancel (null);" : "";

			var flow_support = GetFlowSupport (opt);
			var channel_support = GetChannelSupport (opt);
			var suspend_lambda_support = GetSuspendLambdaSupport (opt);
			var flow_usings = opt.UsesKotlinFlows || opt.UsesKotlinChannels ? "\nusing System.Collections.Generic;\nusing System.Runtime.CompilerServices;" : "";
			var canceled_result = opt.UsesKotlinFlows ? """


						// A failed `kotlin.Result` with a `CancellationException`, to stop a Kotlin flow.
						public static global::Java.Lang.Object CreateCanceledResult ()
						{
							using var exception = new global::Java.Util.Concurrent.CancellationException ();
							var handle = global::Android.Runtime.JNIEnv.CreateInstance ("kotlin/Result$Failure", "(Ljava/lang/Throwable;)V", new global::Android.Runtime.JValue (exception));
							return global::Java.Lang.Object.GetObject<global::Java.Lang.Object> (handle, global::Android.Runtime.JniHandleOwnership.TransferLocalRef);
						}
				""" : "";

			using var sw = gen_info.OpenStream (opt.GetFileName ("__KotlinCoroutines__"));
			sw.Write ($$"""
				// Generated for Kotlin `suspend` functions.
				#nullable disable

				using System;
				using System.Threading;
				using System.Threading.Tasks;{{flow_usings}}

				static class __KotlinCoroutines
				{
					public static Task InvokeAsync (Func<{{continuation}}, global::Java.Lang.Object> invoke, CancellationToken cancellationToken) =>
						Continuation.Start (invoke, cancellationToken);

					public static async Task<T> InvokeAsync<T> (Func<{{continuation}}, global::Java.Lang.Object> invoke, Func<global::Java.Lang.Object, T> convert, CancellationToken cancellationToken) =>
						convert (await Continuation.Start (invoke, cancellationToken).ConfigureAwait (false));{{flow_support}}{{channel_support}}{{suspend_lambda_support}}

					sealed class Continuation : global::Java.Lang.Object, {{continuation}}
					{
						// A failed `kotlin.Result` is a `kotlin.Result$Failure`; a successful one is the value.
						static readonly global::Java.Interop.JniType failure = new global::Java.Interop.JniType ("kotlin/Result$Failure");
						static readonly global::Java.Interop.JniFieldInfo failure_exception = failure.GetInstanceField ("exception", "Ljava/lang/Throwable;");
						public static readonly global::Java.Lang.Object Suspended = {{intrinsics}}.COROUTINE_SUSPENDED;

						readonly TaskCompletionSource<global::Java.Lang.Object> completion = new TaskCompletionSource<global::Java.Lang.Object> (TaskCreationOptions.RunContinuationsAsynchronously);
						readonly TaskCompletionSource<global::Java.Lang.Object> coroutineCompletion = new TaskCompletionSource<global::Java.Lang.Object> (TaskCreationOptions.RunContinuationsAsynchronously);
						readonly CancellationToken cancellationToken;
						readonly CancellationTokenRegistration registration;
						{{job_field}}

						Continuation (CancellationToken cancellationToken)
						{
							this.cancellationToken = cancellationToken;
							registration = cancellationToken.Register (Cancel);
						}

						public static Task<global::Java.Lang.Object> Start (Func<{{continuation}}, global::Java.Lang.Object> invoke, CancellationToken cancellationToken)
						{
							if (cancellationToken.IsCancellationRequested)
								return Task.FromCanceled<global::Java.Lang.Object> (cancellationToken);

							var continuation = new Continuation (cancellationToken);
							Invoke (continuation, invoke);
							return continuation.Completion;
						}

						public static Continuation StartFlow (Func<{{continuation}}, global::Java.Lang.Object> invoke, CancellationToken cancellationToken)
						{
							var continuation = new Continuation (cancellationToken);
							if (cancellationToken.IsCancellationRequested) {
								continuation.coroutineCompletion.TrySetCanceled (cancellationToken);
								return continuation;
							}

							Invoke (continuation, invoke);
							return continuation;
						}

						static void Invoke (Continuation continuation, Func<{{continuation}}, global::Java.Lang.Object> invoke)
						{
							try {
								var result = invoke (continuation);
								var is_suspended = result != null && global::Android.Runtime.JNIEnv.IsSameObject (result.Handle, Suspended.Handle);
								GC.KeepAlive (result);
								if (!is_suspended)
									continuation.SetResult (result);
							} catch (Exception e) {
								continuation.SetException (e);
							}
						}

						public {{context}} Context => {{context_value}};
						public Task<global::Java.Lang.Object> Completion => completion.Task;
						public Task<global::Java.Lang.Object> CoroutineCompletion => coroutineCompletion.Task;

						public void ResumeWith (global::Java.Lang.Object result)
						{
							if (result == null || !failure.IsInstanceOfType (result.PeerReference)) {
								SetResult (result);
								return;
							}
							var throwable = global::Java.Interop.JniEnvironment.InstanceFields.GetObjectField (result.PeerReference, failure_exception);
							GC.KeepAlive (result);
							SetException (global::Java.Interop.JniEnvironment.Runtime.GetExceptionForThrowable (ref throwable, global::Java.Interop.JniObjectReferenceOptions.CopyAndDispose));
						}

						void SetResult (global::Java.Lang.Object value)
						{
							completion.TrySetResult (value);
							coroutineCompletion.TrySetResult (value);
							registration.Unregister ();
						}

						void SetException (Exception e)
						{
							if (e is global::Java.Util.Concurrent.CancellationException) {
								var token = cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken (true);
								completion.TrySetCanceled (token);
								coroutineCompletion.TrySetCanceled (token);
							} else {
								completion.TrySetException (e);
								coroutineCompletion.TrySetException (e);
							}
							registration.Unregister ();
						}

						void Cancel ()
						{
							completion.TrySetCanceled (cancellationToken);{{cancel_job}}
						}{{canceled_result}}
					}
				}

				""");		}
	}
}
