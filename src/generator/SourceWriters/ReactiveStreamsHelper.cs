#nullable enable

using MonoDroid.Generation;

namespace generator.SourceWriters
{
	internal static class ReactiveStreamsHelper
	{
		public const string TypeName = "global::__ReactiveStreams";

		static string? GetTypeName (CodeGenerationOptions opt, string javaName) =>
			opt.SymbolTable.Lookup (javaName) is GenBase gen ? "global::" + gen.FullName : null;

		public static bool IsSupported (CodeGenerationOptions opt) =>
			GetTypeName (opt, "org.reactivestreams.Publisher") != null &&
			GetTypeName (opt, "org.reactivestreams.Subscriber") != null &&
			GetTypeName (opt, "org.reactivestreams.Subscription") != null;

		public static void Generate (CodeGenerationOptions opt, GenerationInfo gen_info)
		{
			using var sw = gen_info.OpenStream (opt.GetFileName ("__ReactiveStreams__"));
			sw.Write ($$"""
				// Generated for methods that return Reactive Streams publishers.
				#nullable disable

				using System;
				using System.Collections.Generic;
				using System.Runtime.CompilerServices;
				using System.Threading;
				using System.Threading.Channels;
				using System.Threading.Tasks;

				static class __ReactiveStreams
				{
					public static async IAsyncEnumerable<T> AsAsyncEnumerable<T> ({{GetTypeName (opt, "org.reactivestreams.Publisher")}} publisher, Func<global::Java.Lang.Object, T> convert, [EnumeratorCancellation] CancellationToken cancellationToken)
					{
						ArgumentNullException.ThrowIfNull (publisher);
						cancellationToken.ThrowIfCancellationRequested ();
						var subscriber = new Subscriber ();
						using var registration = cancellationToken.Register (subscriber.Cancel);
						try {
							publisher.Subscribe (subscriber);
							await subscriber.Subscribed.Task.WaitAsync (cancellationToken).ConfigureAwait (false);
							while (true) {
								cancellationToken.ThrowIfCancellationRequested ();
								subscriber.Request ();
								if (!await subscriber.Items.Reader.WaitToReadAsync (cancellationToken).ConfigureAwait (false))
									break;
								if (!subscriber.Items.Reader.TryRead (out var item))
									throw new InvalidOperationException ("The publisher did not supply the requested item.");
								cancellationToken.ThrowIfCancellationRequested ();
								yield return convert (item);
							}
						} finally {
							subscriber.Cancel ();
							GC.KeepAlive (publisher);
							GC.KeepAlive (subscriber);
						}
					}

					sealed class Subscriber : global::Java.Lang.Object, {{GetTypeName (opt, "org.reactivestreams.Subscriber")}}
					{
						// One request per MoveNextAsync; never prefetch while the consumer processes an item.
						const int Demand = 1;
						readonly object gate = new object ();
						public readonly Channel<global::Java.Lang.Object> Items = Channel.CreateBounded<global::Java.Lang.Object> (new BoundedChannelOptions (Demand) {
							SingleReader = true,
							SingleWriter = false,
						});
						public readonly TaskCompletionSource<bool> Subscribed = new TaskCompletionSource<bool> (TaskCreationOptions.RunContinuationsAsynchronously);
						{{GetTypeName (opt, "org.reactivestreams.Subscription")}} subscription;
						bool canceled;
						bool requesting;
						bool cancelRequested;
						int completed;
						int terminal;

						public void OnSubscribe ({{GetTypeName (opt, "org.reactivestreams.Subscription")}} value)
						{
							if (value == null) {
								Complete (new ArgumentNullException (nameof (value)));
								return;
							}
							bool cancel;
							lock (gate) {
								cancel = subscription != null || canceled || Volatile.Read (ref terminal) != 0;
								if (!cancel)
									subscription = value;
							}
							if (cancel) {
								CancelSubscription (value);
								return;
							}
							Subscribed.TrySetResult (true);
						}

						public void OnNext (global::Java.Lang.Object value)
						{
							if (value == null) {
								Complete (new ArgumentNullException (nameof (value)));
								Cancel ();
								return;
							}
							if (Volatile.Read (ref completed) != 0)
								return;
							if (!Items.Writer.TryWrite (value)) {
								Complete (new InvalidOperationException ("The publisher exceeded the requested demand."));
								Cancel ();
							}
						}

						public void OnError (global::Java.Lang.Throwable error)
						{
							Volatile.Write (ref terminal, 1);
							if (error == null)
								Complete (new ArgumentNullException (nameof (error)));
							else
								Complete (error);
						}

						public void OnComplete ()
						{
							Volatile.Write (ref terminal, 1);
							Complete (null);
						}

						static void CancelSubscription ({{GetTypeName (opt, "org.reactivestreams.Subscription")}} value)
						{
							try {
								value.Cancel ();
							} catch (Exception) {
								// Do not let a publisher's cancellation failure mask a terminal result or escape a cancellation callback.
							}
						}

						void Complete (Exception error)
						{
							if (Interlocked.Exchange (ref completed, 1) == 0)
								Items.Writer.TryComplete (error);
							Subscribed.TrySetResult (true);
						}

						public void Request ()
						{
							{{GetTypeName (opt, "org.reactivestreams.Subscription")}} current;
							lock (gate) {
								if (canceled || Volatile.Read (ref completed) != 0 || subscription == null)
									return;
								current = subscription;
								requesting = true;
							}
							try {
								// Do not hold the lock across JNI; a publisher may call back from Request.
								current.Request (Demand);
							} finally {
								{{GetTypeName (opt, "org.reactivestreams.Subscription")}} cancel = null;
								lock (gate) {
									requesting = false;
									if (cancelRequested) {
										cancelRequested = false;
										if (Volatile.Read (ref terminal) == 0)
											cancel = subscription;
									}
								}
								if (cancel != null)
									CancelSubscription (cancel);
							}
						}

						public void Cancel ()
						{
							{{GetTypeName (opt, "org.reactivestreams.Subscription")}} current = null;
							lock (gate) {
								if (canceled)
									return;
								canceled = true;
								Interlocked.Exchange (ref completed, 1);
								if (Volatile.Read (ref terminal) == 0) {
									if (requesting)
										cancelRequested = true;
									else
										current = subscription;
								}
							}
							if (current != null)
								CancelSubscription (current);
						}
					}
				}

				""");
		}
	}
}
