using MonoDroid.Generation;

namespace generator.SourceWriters
{
	// Writes `__KotlinCoroutines`, which the generated `*Async` methods for Kotlin `suspend` functions call.
	// It uses the bound Kotlin types, so Mono.Android needs no Kotlin-specific code, and R8 keeps
	// these Java types because managed code uses them.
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

			using var sw = gen_info.OpenStream (opt.GetFileName ("__KotlinCoroutines__"));
			sw.Write ($$"""
				// Generated for Kotlin `suspend` functions.
				#nullable disable

				using System;
				using System.Threading;
				using System.Threading.Tasks;

				static class __KotlinCoroutines
				{
					public static Task InvokeAsync (Func<{{continuation}}, global::Java.Lang.Object> invoke, CancellationToken cancellationToken) =>
						Continuation.Start (invoke, cancellationToken);

					public static async Task<T> InvokeAsync<T> (Func<{{continuation}}, global::Java.Lang.Object> invoke, Func<global::Java.Lang.Object, T> convert, CancellationToken cancellationToken) =>
						convert (await Continuation.Start (invoke, cancellationToken).ConfigureAwait (false));

					sealed class Continuation : global::Java.Lang.Object, {{continuation}}
					{
						// A failed `kotlin.Result` is a `kotlin.Result$Failure`; a successful one is the value.
						static readonly global::Java.Interop.JniType failure = new global::Java.Interop.JniType ("kotlin/Result$Failure");
						static readonly global::Java.Interop.JniFieldInfo failure_exception = failure.GetInstanceField ("exception", "Ljava/lang/Throwable;");

						readonly TaskCompletionSource<global::Java.Lang.Object> completion = new TaskCompletionSource<global::Java.Lang.Object> (TaskCreationOptions.RunContinuationsAsynchronously);
						readonly CancellationToken cancellationToken;
						readonly CancellationTokenRegistration registration;

				""");
			if (use_job)
				sw.Write ($$"""
						readonly {{job}} job = {{job_kt}}.Job (null);

				""");
			sw.Write ($$"""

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
							try {
								var result = invoke (continuation);
								if (result == null || !global::Android.Runtime.JNIEnv.IsSameObject (result.Handle, {{intrinsics}}.COROUTINE_SUSPENDED.Handle))
									continuation.SetResult (result);
							} catch (Exception e) {
								continuation.SetException (e);
							}
							return continuation.completion.Task;
						}

						public {{context}} Context => {{(use_job ? "job" : empty_context + ".Instance")}};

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
							registration.Unregister ();
						}

						void SetException (Exception e)
						{
							if (e is global::Java.Util.Concurrent.CancellationException)
								completion.TrySetCanceled (cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken (true));
							else
								completion.TrySetException (e);
							registration.Unregister ();
						}

				""");
			if (use_job)
				sw.Write ("""
						void Cancel ()
						{
							try {
								job.Cancel (null);
							} finally {
								completion.TrySetCanceled (cancellationToken);
							}
						}

				""");
			else
				sw.Write ("""
						void Cancel () => completion.TrySetCanceled (cancellationToken);

				""");
			sw.Write ("""
					}
				}

				""");
		}
	}
}
