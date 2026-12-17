using System.Diagnostics.Tracing;

namespace Xamarin.Android.Benchmarks.Diagnosers;

// Counts JNI global and weak-global reference operations from the
// Microsoft.Android.Runtime event source. Requires EventSourceSupport=true.
// See Documentation/guides/tracing.md#jni-reference-events.
sealed class JniReferenceListener : EventListener
{
	const string ProviderName = "Microsoft.Android.Runtime";
	const EventKeywords GlobalReferenceKeyword = (EventKeywords) 0x10;

	const int GlobalReferenceCreatedEventId = 11;
	const int GlobalReferenceDeletedEventId = 12;
	const int WeakGlobalReferenceCreatedEventId = 13;
	const int WeakGlobalReferenceDeletedEventId = 14;
	const int BridgeOperationPayloadIndex = 7;

	EventSource? runtimeSource;
	long globalCreated;
	long globalDeleted;
	long weakCreated;
	long weakDeleted;
	volatile bool paused;

	public bool IsAvailable => runtimeSource != null;

	public long GlobalCreated => Interlocked.Read (ref globalCreated);
	public long GlobalDeleted => Interlocked.Read (ref globalDeleted);
	public long WeakCreated => Interlocked.Read (ref weakCreated);
	public long WeakDeleted => Interlocked.Read (ref weakDeleted);

	// Drops events from every thread while set; exclusions cover short iteration callbacks.
	public bool Paused {
		get => paused;
		set => paused = value;
	}

	public void Start ()
	{
		Interlocked.Exchange (ref globalCreated, 0);
		Interlocked.Exchange (ref globalDeleted, 0);
		Interlocked.Exchange (ref weakCreated, 0);
		Interlocked.Exchange (ref weakDeleted, 0);
		paused = false;
		if (runtimeSource != null)
			EnableEvents (runtimeSource, EventLevel.Verbose, GlobalReferenceKeyword);
	}

	public void Stop ()
	{
		if (runtimeSource != null)
			DisableEvents (runtimeSource);
	}

	protected override void OnEventSourceCreated (EventSource eventSource)
	{
		if (eventSource.Name == ProviderName)
			runtimeSource = eventSource;
	}

	protected override void OnEventWritten (EventWrittenEventArgs eventData)
	{
		if (paused)
			return;

		// GC bridge conversions between global and weak-global references are
		// collector bookkeeping, not work done by the benchmark.
		if (eventData.Payload is { Count: > BridgeOperationPayloadIndex } payload &&
				payload [BridgeOperationPayloadIndex] is int bridgeOperation && bridgeOperation != 0)
			return;

		switch (eventData.EventId) {
			case GlobalReferenceCreatedEventId:
				Interlocked.Increment (ref globalCreated);
				break;
			case GlobalReferenceDeletedEventId:
				Interlocked.Increment (ref globalDeleted);
				break;
			case WeakGlobalReferenceCreatedEventId:
				Interlocked.Increment (ref weakCreated);
				break;
			case WeakGlobalReferenceDeletedEventId:
				Interlocked.Increment (ref weakDeleted);
				break;
		}
	}
}
