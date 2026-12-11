# Java futures as `Task`

This document is for binding authors and app developers who use bindings of
Java libraries that return futures. It tells how the binding generator adds
`Task`-returning methods for them.

Many AndroidX libraries (CameraX, WorkManager, `androidx.concurrent`, …) return
Guava's `com.google.common.util.concurrent.ListenableFuture<T>`. Other Java
libraries return `java.util.concurrent.CompletableFuture<T>`. Before, the C#
binding gave only an `IListenableFuture` or a `CompletableFuture`, and you had
to implement `IRunnable` and `IExecutor` to know when it completed.

Now, for each method or property that returns `ListenableFuture<T>` or
`CompletableFuture<T>`, the binding also adds an `*Async` method. It returns
`Task` or `Task<T>` and takes a `CancellationToken`. The bound method does not
change.

<table>
<tr><th>Java library</th><th>C# binding (new <code>*Async</code> methods)</th></tr>
<tr><td>

```java
public class Futures {
    public ListenableFuture<String> greet(String name);

    public ListenableFuture<Void> waitForever();

    public CompletableFuture<Integer> add(int a, int b);
}
```

</td><td>

```csharp
public partial class Futures : Java.Lang.Object {
    public Task<string?> GreetAsync (string? name,
        CancellationToken cancellationToken = default);

    public Task WaitForeverAsync (
        CancellationToken cancellationToken = default);

    public Task<int?> AddAsync (int a, int b,
        CancellationToken cancellationToken = default);
}
```

</td></tr>
<tr><td>

```java
ListenableFuture<String> f = futures.greet("Mono");
f.addListener(() -> {
    try {
        String s = f.get();
    } catch (ExecutionException e) {
        // e.getCause()
    }
}, executor);

f.cancel(true);
```

</td><td>

```csharp
string? s = await futures.GreetAsync ("Mono");
// A failed future throws its cause,
// for example Java.Lang.IllegalStateException.

using var cts = new CancellationTokenSource ();
var task = futures.WaitForeverAsync (cts.Token);
cts.Cancel (); // calls cancel(true)
```

</td></tr>
</table>

The feature works automatically in a binding project. You do not set a
property to enable it. For `ListenableFuture`, the binding must reference the
`Xamarin.Google.Guava.ListenableFuture` NuGet package (AndroidX bindings
already do). `CompletableFuture` comes from `Mono.Android`.

## Result types

The result type comes from the Java type argument. Java does not tell if the
value can be `null`, so the C# result is nullable (`Task<string?>` with
`<Nullable>enable</Nullable>`, `Task<string>` without it):

| Java future | C# result |
|---|---|
| `ListenableFuture<Void>` | `Task` |
| `ListenableFuture<Integer>`, `<Boolean>`, `<Long>`, … | `Task<int?>`, `Task<bool?>`, `Task<long?>`, … |
| `ListenableFuture<String>` | `Task<string?>` |
| A bound class, such as `ListenableFuture<Camera>` | `Task<Camera?>` |
| `ListenableFuture<? extends Camera>` | `Task<Camera?>` |
| A type parameter, generic type, array, `?`, or a type that the binding does not generate | `Task<Java.Lang.Object?>` |

A generic type such as `List<String>` stays `Java.Lang.Object`; use
`JavaCast<T> ()` to convert it.

## Generated code

The wrapper calls the bound method in a lambda, and the generated internal
`__JavaFutures` class waits for the future:

```csharp
[Register ("greet", "(Ljava/lang/String;)Lcom/google/common/util/concurrent/ListenableFuture;", "GetGreet_Ljava_lang_String_Handler")]
public virtual global::Google.Common.Util.Concurrent.IListenableFuture Greet (string name)
{
	// unchanged JNI call
}

public global::System.Threading.Tasks.Task<string> GreetAsync (string name, global::System.Threading.CancellationToken cancellationToken = default)
{
	return global::__JavaFutures.AsTask<string> (() => Greet (name), __value => __value?.ToString (), cancellationToken);
}

public global::System.Threading.Tasks.Task WaitForeverAsync (global::System.Threading.CancellationToken cancellationToken = default)
{
	return global::__JavaFutures.AsTask (() => WaitForever (), cancellationToken);
}

public global::System.Threading.Tasks.Task<int?> AddAsync (int a, int b, global::System.Threading.CancellationToken cancellationToken = default)
{
	return global::__JavaFutures.AsTask<int?> (() => Add (a, b), __value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value)?.IntValue (), cancellationToken);
}
```

Interface members become extension methods, in the same way as the
`generateAsyncWrapper` metadata and Kotlin `suspend` functions:

```csharp
// Example.IControlExtensions
public static global::System.Threading.Tasks.Task CancelFocusAsync (this Example.IControl self, global::System.Threading.CancellationToken cancellationToken = default)
{
	return global::__JavaFutures.AsTask (() => self.CancelFocus (), cancellationToken);
}
```

`__JavaFutures` is generated into each binding assembly that needs it. It is
internal, so it is not public API, and `Mono.Android.dll` does not have it. You
do not need to add ProGuard or R8 rules for it. Its listener implements
`java.lang.Runnable` and `java.util.concurrent.Executor` (and
`java.util.function.BiConsumer` for `CompletableFuture`):

```csharp
// Generated for methods that return Java futures.
#nullable disable

using System;
using System.Threading;
using System.Threading.Tasks;

static class __JavaFutures
{
	public static Task AsTask (Func<global::Google.Common.Util.Concurrent.IListenableFuture> invoke, CancellationToken cancellationToken) =>
		Start (invoke, cancellationToken);

	public static async Task<T> AsTask<T> (Func<global::Google.Common.Util.Concurrent.IListenableFuture> invoke, Func<global::Java.Lang.Object, T> convert, CancellationToken cancellationToken) =>
		convert (await Start (invoke, cancellationToken).ConfigureAwait (false));

	static Task<global::Java.Lang.Object> Start (Func<global::Google.Common.Util.Concurrent.IListenableFuture> invoke, CancellationToken cancellationToken) =>
		Listener.Start (invoke, (future, listener) => future.AddListener (listener, listener), cancellationToken);

	public static Task AsTask (Func<global::Java.Util.Concurrent.CompletableFuture> invoke, CancellationToken cancellationToken) =>
		Start (invoke, cancellationToken);

	public static async Task<T> AsTask<T> (Func<global::Java.Util.Concurrent.CompletableFuture> invoke, Func<global::Java.Lang.Object, T> convert, CancellationToken cancellationToken) =>
		convert (await Start (invoke, cancellationToken).ConfigureAwait (false));

	static Task<global::Java.Lang.Object> Start (Func<global::Java.Util.Concurrent.CompletableFuture> invoke, CancellationToken cancellationToken) =>
		Listener.Start (invoke, (future, listener) => future.WhenComplete (listener), cancellationToken);

	// The listener is also the executor of ListenableFuture.addListener, so it runs on the thread that completes the future.
	sealed class Listener : global::Java.Lang.Object, global::Java.Lang.IRunnable, global::Java.Util.Concurrent.IExecutor, global::Java.Util.Functions.IBiConsumer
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

		public void Execute (global::Java.Lang.IRunnable command) => command.Run ();

		// CompletableFuture.whenComplete
		public void Accept (global::Java.Lang.Object result, global::Java.Lang.Object exception) => Complete ();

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
```

## Behavior

  * `ListenableFuture` uses `addListener (listener, listener)`: the listener is
    also a direct executor, so it runs on the thread that completes the
    future. `CompletableFuture` uses `whenComplete`. After the future is done,
    the listener calls `get ()`, which does not block. The `Task` continuations
    run asynchronously, not on the Java thread.
  * A failed future throws `ExecutionException`; the `Task` fails with its
    cause, for example `Java.Lang.IllegalStateException`. The wrapper checks the
    Java exception class, so it does not need the managed `ExecutionException`
    or `CancellationException` binding to survive trimming. If trimming removes
    the cause's managed binding, the `Task` can report a less specific exception type.
  * When the `CancellationToken` is canceled, the `Task` is canceled at once,
    and then the wrapper calls `future.cancel (true)`. If `cancel` throws, the
    exception is ignored; it does not escape from
    `CancellationTokenSource.Cancel ()`. If the token is already canceled, the
    Java method is not called.
  * When the future is canceled by other code, the `Task` is canceled.
  * An exception from the Java method itself (before it returns the future)
    fails the `Task`; it is not thrown by the `*Async` call.

## Limitations

  * Only methods whose return type is exactly `ListenableFuture<T>` or
    `CompletableFuture<T>` get a wrapper. Subclasses and implementations, for
    example `ResolvableFuture<T>` or `SettableFuture<T>`, do not.
  * The future type must come from a referenced assembly. So `Mono.Android`
    (for example `CompletableFuture.thenApplyAsync ()`) and the Guava binding
    do not get wrappers.
  * No wrapper is added for overrides, explicit interface implementations,
    methods that already use `generateAsyncWrapper` in `Metadata.xml`, or when
    a member or field with the `*Async` name already exists.
  * When the result type is nested in a type that is not public, the result
    is `Java.Lang.Object`.
  * When a `managedOverride='new'` member hides a future-returning member from
    another binding assembly, the `*Async` wrapper does not get `new`. The
    Kotlin `Flow<T>` wrappers have the same limitation.
  * Default interface members get no wrapper when default interface methods
    are disabled.
  * Members of an interface that is not public (or is nested in a type that is
    not public) get no extension method.
