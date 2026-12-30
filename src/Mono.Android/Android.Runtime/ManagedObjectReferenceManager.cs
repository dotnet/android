using System;
using System.Globalization;
using System.Threading;

using Java.Interop;
using Microsoft.Android.Runtime;
using RuntimeFeature = Microsoft.Android.Runtime.RuntimeFeature;

namespace Android.Runtime {

	enum ReferenceLogEvent {
		GlobalCreated,
		GlobalDeleted,
		WeakGlobalCreated,
		WeakGlobalDeleted,
	}

	enum GCBridgeReferenceOperation {
		None,
		Initialize,
		GlobalToWeak,
		WeakToGlobal,
	}

	internal sealed class ManagedObjectReferenceManager : JniRuntime.JniObjectReferenceManager {
		[ThreadStatic]
		static GCBridgeReferenceOperation gcBridgeReferenceOperation;

		int grefCount;
		int weakGrefCount;
		// Lowest global reference count seen since the last forced collection, 0 before the first one.
		int lowestCountSinceForcedCollection;

		// The last stretch where every new reference collects is 1/32 of the limit below it, and the reserve
		// kept below the limit for forced collections is 5/128 of the limit.
		const int StretchDivisor = 32;
		const int ReserveNumerator = 5;
		const int ReserveDivisor = 128;

		public override int GlobalReferenceCount => Volatile.Read (ref grefCount);
		public override int WeakGlobalReferenceCount => Volatile.Read (ref weakGrefCount);

		public override bool LogGlobalReferenceMessages => RuntimeFeature.EventSourceSupport && RuntimeEventSource.GlobalReferenceEventsEnabled;
		public override bool LogLocalReferenceMessages => RuntimeFeature.EventSourceSupport && RuntimeEventSource.LocalReferenceEventsEnabled;

		internal static void BeginGCBridgeReferenceOperation (GCBridgeReferenceOperation operation)
		{
			gcBridgeReferenceOperation = operation;
		}

		internal static void EndGCBridgeReferenceOperation ()
		{
			gcBridgeReferenceOperation = GCBridgeReferenceOperation.None;
		}

		public override JniObjectReference CreateLocalReference (JniObjectReference value, ref int localReferenceCount)
		{
			var reference = base.CreateLocalReference (value, ref localReferenceCount);
			// Keep the feature switch outermost so ILLink removes the entire instrumentation block.
			if (RuntimeFeature.EventSourceSupport) {
				if (reference.IsValid) {
					RuntimeEventSource.LocalReferenceCreated (value.Handle, reference.Handle, localReferenceCount, gcBridgeReferenceOperation);
				}
			}
			return reference;
		}

		public override void DeleteLocalReference (ref JniObjectReference value, ref int localReferenceCount)
		{
			if (!value.IsValid) {
				return;
			}

			var reference = value;
			base.DeleteLocalReference (ref value, ref localReferenceCount);
			if (RuntimeFeature.EventSourceSupport) {
				RuntimeEventSource.LocalReferenceDeleted (reference.Handle, localReferenceCount, gcBridgeReferenceOperation);
			}
		}

		public override void CreatedLocalReference (JniObjectReference value, ref int localReferenceCount)
		{
			if (!value.IsValid) {
				return;
			}

			base.CreatedLocalReference (value, ref localReferenceCount);
			if (RuntimeFeature.EventSourceSupport) {
				RuntimeEventSource.LocalReferenceCreated (IntPtr.Zero, value.Handle, localReferenceCount, gcBridgeReferenceOperation);
			}
		}

		public override IntPtr ReleaseLocalReference (ref JniObjectReference value, ref int localReferenceCount)
		{
			if (!value.IsValid) {
				return IntPtr.Zero;
			}

			var handle = base.ReleaseLocalReference (ref value, ref localReferenceCount);
			if (RuntimeFeature.EventSourceSupport) {
				RuntimeEventSource.LocalReferenceReleased (handle, localReferenceCount, gcBridgeReferenceOperation);
			}
			return handle;
		}

		public override void WriteLocalReferenceLine (string format, params object?[] args)
		{
			if (RuntimeFeature.EventSourceSupport) {
				if (RuntimeEventSource.LocalReferenceEventsEnabled) {
					RuntimeEventSource.LocalReferenceDiagnostic (string.Format (CultureInfo.InvariantCulture, format, args));
				}
			}
		}

		public override void WriteGlobalReferenceLine (string format, params object?[] args)
		{
			if (RuntimeFeature.EventSourceSupport) {
				if (RuntimeEventSource.GlobalReferenceEventsEnabled) {
					RuntimeEventSource.GlobalReferenceDiagnostic (string.Format (CultureInfo.InvariantCulture, format, args));
				}
			}
		}

		public override JniObjectReference CreateGlobalReference (JniObjectReference value)
		{
			var reference = base.CreateGlobalReference (value);
			if (!reference.IsValid) {
				return reference;
			}

			bool bridgeRoundActiveBefore = JavaMarshalGCBridge.IsBridgeProcessingActive;
			int count = UpdateReferenceCount (ReferenceLogEvent.GlobalCreated, out int weakCount);
			if (RuntimeFeature.EventSourceSupport) {
				RuntimeEventSource.GlobalReference (ReferenceLogEvent.GlobalCreated, value, reference, count, weakCount, gcBridgeReferenceOperation);
			}

			if (gcBridgeReferenceOperation == GCBridgeReferenceOperation.None &&
					ShouldForceCollection (count, JNIEnvInit.gref_gc_threshold, JNIEnvInit.max_gref_count, bridgeRoundActiveBefore || JavaMarshalGCBridge.IsBridgeProcessingActive)) {
				Logger.Log (LogLevel.Warn, "DOTNET-gc", count + " outstanding GREFs. Performing a full GC!");
				GC.WaitForPendingFinalizers ();
				GC.Collect ();
			}

			return reference;
		}

		// Peers that die in a collection give their global references back only after the GC bridge and the
		// finalizer have run, and live peers never do, so the count stays above the threshold after a forced GC.
		// Forcing one on every new reference from there turns a single GC into one blocking GC per new reference.
		// So collect when the count has used up the room that was left after the last forced collection. The first
		// crossing of the threshold collects. After that, collect at the higher of two marks: the limit minus the
		// reserve (49200 of 51200), and halfway from the lowest count since the last forced collection to the last
		// stretch. A bridge round turns global references into weak ones and back, so the count dips during it and
		// rises again; such a dip must not lower the low mark. A collection that starts during a round cannot
		// release any peer either, so below the last stretch let the round finish first, and there only the caller
		// that moves the low mark up to the current count collects. ART's table also holds references this count
		// does not include (about 1000 in an app with a WebView open), so the last stretch, where every new
		// reference collects, is 1/32 of the limit.
		internal bool ShouldForceCollection (int count, int threshold, int limit, bool bridgeRoundActive)
		{
			if (count < threshold) {
				return false;
			}
			int stretchStart = limit - limit / StretchDivisor;
			if (count >= stretchStart) {
				return true;
			}
			if (bridgeRoundActive) {
				return false;
			}

			int lowest = Volatile.Read (ref lowestCountSinceForcedCollection);
			while (lowest != 0 && count < lowest) {
				int seen = Interlocked.CompareExchange (ref lowestCountSinceForcedCollection, count, lowest);
				if (seen == lowest) {
					lowest = count;
					break;
				}
				lowest = seen;
			}

			int reserve = (int) ((long) limit * ReserveNumerator / ReserveDivisor);
			int trigger = lowest == 0
				? threshold
				: Math.Max (limit - reserve, lowest + Math.Max ((stretchStart - lowest) / 2, 1));
			if (count < trigger) {
				return false;
			}
			return Interlocked.CompareExchange (ref lowestCountSinceForcedCollection, count, lowest) == lowest;
		}

		public override void DeleteGlobalReference (ref JniObjectReference value)
		{
			if (!value.IsValid) {
				return;
			}

			int count = UpdateReferenceCount (ReferenceLogEvent.GlobalDeleted, out int weakCount);
			if (RuntimeFeature.EventSourceSupport) {
				RuntimeEventSource.GlobalReference (ReferenceLogEvent.GlobalDeleted, value, default, count, weakCount, gcBridgeReferenceOperation);
			}
			base.DeleteGlobalReference (ref value);
		}

		public override JniObjectReference CreateWeakGlobalReference (JniObjectReference value)
		{
			var reference = base.CreateWeakGlobalReference (value);
			if (!reference.IsValid) {
				return reference;
			}

			int count = UpdateReferenceCount (ReferenceLogEvent.WeakGlobalCreated, out int weakCount);
			if (RuntimeFeature.EventSourceSupport) {
				RuntimeEventSource.GlobalReference (ReferenceLogEvent.WeakGlobalCreated, value, reference, count, weakCount, gcBridgeReferenceOperation);
			}
			return reference;
		}

		public override void DeleteWeakGlobalReference (ref JniObjectReference value)
		{
			if (!value.IsValid) {
				return;
			}

			int count = UpdateReferenceCount (ReferenceLogEvent.WeakGlobalDeleted, out int weakCount);
			if (RuntimeFeature.EventSourceSupport) {
				RuntimeEventSource.GlobalReference (ReferenceLogEvent.WeakGlobalDeleted, value, default, count, weakCount, gcBridgeReferenceOperation);
			}
			base.DeleteWeakGlobalReference (ref value);
		}

		internal int UpdateReferenceCount (ReferenceLogEvent kind, out int weakCount)
		{
			int globalCount;

			switch (kind) {
				case ReferenceLogEvent.GlobalCreated:
					globalCount = Interlocked.Increment (ref grefCount);
					weakCount = Volatile.Read (ref weakGrefCount);
					break;
				case ReferenceLogEvent.GlobalDeleted:
					globalCount = Interlocked.Decrement (ref grefCount);
					weakCount = Volatile.Read (ref weakGrefCount);
					break;
				case ReferenceLogEvent.WeakGlobalCreated:
					weakCount = Interlocked.Increment (ref weakGrefCount);
					globalCount = Volatile.Read (ref grefCount);
					break;
				case ReferenceLogEvent.WeakGlobalDeleted:
					weakCount = Interlocked.Decrement (ref weakGrefCount);
					globalCount = Volatile.Read (ref grefCount);
					break;
				default:
					throw new ArgumentOutOfRangeException (nameof (kind));
			}

			return globalCount;
		}
	}
}
