#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

using Android.Runtime;
using Java.Interop;
using Microsoft.Android.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.RuntimeTests {

	[TestClass]
	[TestCategory ("ReferenceTracing")]
	[DoNotParallelize]
	public class ManagedObjectReferenceManagerTests {
		[TestMethod]
		[DataRow (0x10L, EventLevel.Verbose, true, false)]
		[DataRow (0x20L, EventLevel.Verbose, false, true)]
		[DataRow (0x30L, EventLevel.Informational, false, false)]
		[DataRow (0x40L, EventLevel.Verbose, false, false)]
		public void ReferenceLifecycleAndEvents (long keyword, EventLevel level, bool globalEvents, bool localEvents)
		{
			using var peer = new Java.Lang.String ("reference lifecycle");
			using var listener = new ReferenceListener ((EventKeywords)keyword, level);
			var manager = new ManagedObjectReferenceManager ();
			JniObjectReference global = default, weak = default, local = default;
			int localCount = 0;
			IntPtr globalHandle = IntPtr.Zero, weakHandle = IntPtr.Zero, localHandle = IntPtr.Zero;
			try {
				global = manager.CreateGlobalReference (peer.PeerReference);
				globalHandle = global.Handle;
				Assert.IsTrue (global.IsValid);
				Assert.AreEqual (1, manager.GlobalReferenceCount);
				Assert.AreEqual (0, manager.WeakGlobalReferenceCount);
				weak = manager.CreateWeakGlobalReference (global);
				weakHandle = weak.Handle;
				Assert.IsTrue (weak.IsValid);
				Assert.AreEqual (1, manager.GlobalReferenceCount);
				Assert.AreEqual (1, manager.WeakGlobalReferenceCount);
				local = manager.CreateLocalReference (global, ref localCount);
				localHandle = local.Handle;
				Assert.IsTrue (local.IsValid);
				Assert.AreEqual (1, localCount);
			} finally {
				manager.DeleteLocalReference (ref local, ref localCount);
				manager.DeleteWeakGlobalReference (ref weak);
				manager.DeleteGlobalReference (ref global);
			}

			var events = listener.GetEvents ().Where (e => e.ThreadId == Environment.CurrentManagedThreadId).ToArray ();
			manager.DeleteLocalReference (ref local, ref localCount);
			manager.DeleteWeakGlobalReference (ref weak);
			manager.DeleteGlobalReference (ref global);
			Assert.IsFalse (manager.CreateGlobalReference (default).IsValid);
			Assert.IsFalse (manager.CreateWeakGlobalReference (default).IsValid);
			Assert.IsFalse (manager.CreateLocalReference (default, ref localCount).IsValid);
			Assert.AreEqual (IntPtr.Zero, manager.ReleaseLocalReference (ref local, ref localCount));
			Assert.AreEqual (0, manager.GlobalReferenceCount);
			Assert.AreEqual (0, manager.WeakGlobalReferenceCount);
			Assert.AreEqual (0, localCount);
			Assert.AreEqual (events.Length, listener.GetEvents ().Count (e => e.ThreadId == Environment.CurrentManagedThreadId),
				"Invalid references must not generate operations or change accounting.");

			int [] expectedIds = [11, 13, 15, 16, 14, 12];
			expectedIds = expectedIds.Where (id => id is 15 or 16 ? localEvents : globalEvents).ToArray ();
			Assert.AreSequenceEqual (expectedIds, events.Select (e => e.Id).ToArray ());
			string [] globalNames = ["sourceHandle", "handle", "sourceType", "referenceType", "globalCount", "weakCount", "managedThreadId", "bridgeOperation"];
			string [] localNames = ["sourceHandle", "handle", "localCount", "managedThreadId", "bridgeOperation"];
			int threadId = Environment.CurrentManagedThreadId;
			foreach (var captured in events) {
				object [] payload = captured.Id switch {
					11 => [Handle (peer.PeerReference.Handle), Handle (globalHandle), 2, 2, 1, 0, threadId, 0],
					13 => [Handle (globalHandle), Handle (weakHandle), 2, 3, 1, 1, threadId, 0],
					15 => [Handle (globalHandle), Handle (localHandle), 1, threadId, 0],
					16 => [0ul, Handle (localHandle), 0, threadId, 0],
					14 => [Handle (weakHandle), 0ul, 3, 0, 1, 0, threadId, 0],
					12 => [Handle (globalHandle), 0ul, 2, 0, 0, 0, threadId, 0],
					_ => throw new InvalidOperationException ($"Unexpected reference event {captured.Id}."),
				};
				Assert.AreSequenceEqual (captured.Id is 15 or 16 ? localNames : globalNames, captured.Names);
				Assert.AreSequenceEqual (payload, captured.Payload);
			}
			// Exercise the collected-reference wire contract without relying on a nondeterministic Java GC outcome.
			RuntimeEventSource.WeakGlobalReferenceCollected (weakHandle);
			var collectedEvents = listener.GetEvents ()
				.Where (e => e.ThreadId == threadId && e.Id == 20).ToArray ();
			Assert.AreEqual (globalEvents ? 1 : 0, collectedEvents.Length);
			if (globalEvents) {
				Assert.AreEqual (EventLevel.Verbose, collectedEvents [0].Level);
				Assert.AreEqual (0x10, (long)collectedEvents [0].Keywords & 0x0FFFFFFFFFFF);
				Assert.AreSequenceEqual (new [] { "handle" }, collectedEvents [0].Names);
				Assert.IsInstanceOfType<ulong> (collectedEvents [0].Payload [0]);
				Assert.AreSequenceEqual (new object [] { Handle (weakHandle) }, collectedEvents [0].Payload);
			}
		}

		[TestMethod]
		public void InitializesGrefLimitsFromHost ()
		{
			int previousThreshold = JNIEnvInit.gref_gc_threshold;
			int previousMaximum = JNIEnvInit.max_gref_count;
			try {
				JNIEnvInit.InitializeMaxGrefCounts (new JNIEnvInit.JnienvInitializeArgs {
					grefGcThreshold = 1800,
					maxGrefCount = 2000,
				});
				Assert.AreEqual (1800, JNIEnvInit.gref_gc_threshold);
				Assert.AreEqual (2000, JNIEnvInit.max_gref_count);
			} finally {
				JNIEnvInit.gref_gc_threshold = previousThreshold;
				JNIEnvInit.max_gref_count = previousMaximum;
			}
		}

		[TestMethod]
		public void ReleasedLocalReferenceRemainsUsableUntilDeleted ()
		{
			using var peer = new Java.Lang.String ("transferred reference");
			using var listener = new ReferenceListener (RuntimeEventSource.LocalReferenceKeyword);
			var manager = new ManagedObjectReferenceManager ();
			int count = 0;
			var local = manager.CreateLocalReference (peer.PeerReference, ref count);
			IntPtr handle = manager.ReleaseLocalReference (ref local, ref count);
			Assert.IsFalse (local.IsValid);
			Assert.AreEqual (0, count);
			local = new JniObjectReference (handle, JniObjectReferenceType.Local);
			manager.CreatedLocalReference (local, ref count);
			try {
				Assert.AreSequenceEqual (new [] { 15, 17, 15 },
					listener.GetEvents ().Where (e => e.ThreadId == Environment.CurrentManagedThreadId).Select (e => e.Id).ToArray (),
					"Releasing ownership must not report JNI deletion.");
				Assert.IsTrue (JniEnvironment.Types.IsSameObject (peer.PeerReference, local),
					"The transferred JNI handle must still refer to the original object.");
			} finally {
				manager.DeleteLocalReference (ref local, ref count);
			}
			Assert.AreEqual (0, count);
			Assert.IsFalse (local.IsValid);
			Assert.AreEqual (16, listener.GetEvents ().Last (e => e.ThreadId == Environment.CurrentManagedThreadId).Id);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		[MethodImpl (MethodImplOptions.NoInlining)]
		public void NativeAotStacksRequireExplicitOptIn (bool collectStacks)
		{
			using var peer = new Java.Lang.String ("stack correlation");
			var keywords = RuntimeEventSource.GlobalReferenceKeyword;
			if (collectStacks) {
				keywords |= RuntimeEventSource.ReferenceStackTraceKeyword;
			}
			using var listener = new ReferenceListener (keywords);
			var manager = new ManagedObjectReferenceManager ();
			var global = manager.CreateGlobalReference (peer.PeerReference);
			IntPtr referenceHandle = global.Handle;
			ulong handle = Handle (referenceHandle);
			manager.DeleteGlobalReference (ref global);
			RuntimeEventSource.WeakGlobalReferenceCollected (referenceHandle);
			var events = listener.GetEvents ().Where (e => e.ThreadId == Environment.CurrentManagedThreadId).ToArray ();
			bool expectStacks = collectStacks && Microsoft.Android.Runtime.RuntimeFeature.IsNativeAotRuntime;
			Assert.AreSequenceEqual (expectStacks ? new [] { 11, 21, 12, 21, 20, 21 } : new [] { 11, 12, 20 }, events.Select (e => e.Id).ToArray ());
			foreach (var captured in events.Where (e => e.Id == 21)) {
				Assert.AreSequenceEqual (new [] { "referenceEventId", "handle", "managedThreadId", "stackTrace" }, captured.Names);
				Assert.AreEqual (4, captured.Payload.Length);
				int index = Array.IndexOf (events, captured);
				Assert.AreEqual (events [index - 1].Id, captured.Payload [0],
					"The stack must identify the immediately preceding reference operation, including collection.");
				Assert.AreEqual (handle, captured.Payload [1]);
				Assert.AreEqual (Environment.CurrentManagedThreadId, captured.Payload [2]);
				var stack = captured.Payload [3] as string ?? throw new InvalidOperationException ("The stack payload should be a string.");
				Assert.Contains (nameof (NativeAotStacksRequireExplicitOptIn), stack,
					$"Reference event {captured.Payload [0]} must retain the caller even when runtime wrappers are inlined.");
				Assert.IsFalse ((stack).Contains ("RuntimeEventSource.GetReferenceStackTrace", global::System.StringComparison.Ordinal),
					"The stack capture helper itself should be omitted.");
			}
		}

		[TestMethod]
		public void DisabledTracingDoesNotAllocateDuringReferenceOperations ()
		{
			using var peer = new Java.Lang.String ("disabled tracing");
			using var listener = new ReferenceListener (RuntimeEventSource.GCBridgeKeyword);
			var manager = new ManagedObjectReferenceManager ();
			var reference = peer.PeerReference;
			for (int i = 0; i < 100; i++) {
				ExerciseReferences ();
			}
			// CoreCLR and NativeAOT share a GC whose GetAllocatedBytesForCurrentThread subtracts
			// the unused tail of the thread's allocation context. A concurrent background GC can
			// void that context without accounting for the tail, inflating the counter even though
			// this thread allocated nothing. A blocking GC retires the context first.
			// See https://github.com/dotnet/android/issues/13726
			GC.Collect (GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
			long before = GC.GetAllocatedBytesForCurrentThread ();
			for (int i = 0; i < 1000; i++) {
				ExerciseReferences ();
			}
			long after = GC.GetAllocatedBytesForCurrentThread ();
			Assert.AreEqual (before, after);
			Assert.IsEmpty (listener.GetEvents ());

			void ExerciseReferences ()
			{
				var global = manager.CreateGlobalReference (reference);
				var weak = manager.CreateWeakGlobalReference (global);
				int count = 0;
				var local = manager.CreateLocalReference (global, ref count);
				manager.DeleteLocalReference (ref local, ref count);
				manager.DeleteWeakGlobalReference (ref weak);
				manager.DeleteGlobalReference (ref global);
				manager.WriteGlobalReferenceLine ("{");
				manager.WriteLocalReferenceLine ("{");
			}
		}

		// The default limit of 51200 and its 90% threshold. The reserve line is 49200 and the last stretch starts at 49600.
		const int ForcedGCLimit = 51_200;
		const int ForcedGCThreshold = 46_080;

		static bool ShouldForce (ManagedObjectReferenceManager manager, int count, bool bridgeRoundActive = false) =>
			manager.ShouldForceCollection (count, ForcedGCThreshold, ForcedGCLimit, bridgeRoundActive);

		[TestMethod]
		public void ForcedCollectionIsClaimedByOneConcurrentCaller ()
		{
			var manager = new ManagedObjectReferenceManager ();
			const int threads = 8;
			int claimed = 0;
			using var start = new Barrier (threads);
			var workers = new Thread [threads];
			for (int i = 0; i < threads; i++) {
				workers [i] = new Thread (() => {
					start.SignalAndWait ();
					if (ShouldForce (manager, ForcedGCThreshold)) {
						Interlocked.Increment (ref claimed);
					}
				});
				workers [i].Start ();
			}
			foreach (var worker in workers) {
				worker.Join ();
			}
			Assert.AreEqual (1, claimed);
		}

		[TestMethod]
		public void ForcedCollectionRepeatsAtTheReserveLine ()
		{
			var manager = new ManagedObjectReferenceManager ();
			Assert.IsFalse (ShouldForce (manager, ForcedGCThreshold - 1));
			Assert.IsTrue (ShouldForce (manager, ForcedGCThreshold));
			Assert.IsFalse (ShouldForce (manager, ForcedGCThreshold));
			Assert.IsFalse (ShouldForce (manager, 49_199));
			Assert.IsTrue (ShouldForce (manager, 49_200));
			Assert.IsFalse (ShouldForce (manager, 49_200));
		}

		[TestMethod]
		public void ForcedCollectionAboveTheLineHalvesTheRoomToTheLastStretch ()
		{
			var manager = new ManagedObjectReferenceManager ();
			Assert.IsTrue (ShouldForce (manager, ForcedGCThreshold));
			Assert.IsTrue (ShouldForce (manager, 49_200));
			Assert.IsFalse (ShouldForce (manager, 49_399));
			Assert.IsTrue (ShouldForce (manager, 49_400));
			// The count went down to 49300 after that collection, so the next one comes halfway from there to 49600.
			Assert.IsFalse (ShouldForce (manager, 49_300));
			Assert.IsFalse (ShouldForce (manager, 49_449));
			Assert.IsTrue (ShouldForce (manager, 49_450));
		}

		[TestMethod]
		public void ForcedCollectionAfterDipUnderThresholdWaitsForTheLine ()
		{
			var manager = new ManagedObjectReferenceManager ();
			Assert.IsTrue (ShouldForce (manager, ForcedGCThreshold));
			Assert.IsFalse (ShouldForce (manager, 30_000));
			Assert.IsFalse (ShouldForce (manager, ForcedGCThreshold));
			Assert.IsFalse (ShouldForce (manager, 49_199));
			Assert.IsTrue (ShouldForce (manager, 49_200));
		}

		[TestMethod]
		public void ForcedCollectionWaitsForTheBridgeRoundBelowTheLastStretch ()
		{
			var manager = new ManagedObjectReferenceManager ();
			Assert.IsFalse (ShouldForce (manager, ForcedGCThreshold, bridgeRoundActive: true));
			Assert.IsTrue (ShouldForce (manager, ForcedGCThreshold));
			Assert.IsFalse (ShouldForce (manager, 49_599, bridgeRoundActive: true));
			Assert.IsTrue (ShouldForce (manager, 49_599));
		}

		[TestMethod]
		public void ForcedCollectionBridgeRoundDipDoesNotLowerTheMark ()
		{
			var manager = new ManagedObjectReferenceManager ();
			Assert.IsTrue (ShouldForce (manager, ForcedGCThreshold));
			Assert.IsTrue (ShouldForce (manager, 49_200));
			// A bridge round turns global references into weak ones, so the count dips during the round and rises again after it.
			Assert.IsFalse (ShouldForce (manager, 49_000, bridgeRoundActive: true));
			Assert.IsFalse (ShouldForce (manager, 49_399));
			Assert.IsTrue (ShouldForce (manager, 49_400));
		}

		[TestMethod]
		public void ForcedCollectionIsUnconditionalInTheLastStretch ()
		{
			var manager = new ManagedObjectReferenceManager ();
			int stretchStart = ForcedGCLimit - ForcedGCLimit / 32;
			Assert.IsTrue (ShouldForce (manager, stretchStart));
			Assert.IsTrue (ShouldForce (manager, stretchStart));
			Assert.IsTrue (ShouldForce (manager, stretchStart, bridgeRoundActive: true));
			Assert.IsTrue (ShouldForce (manager, stretchStart + 1, bridgeRoundActive: true));
		}

		static ulong Handle (IntPtr handle) => unchecked((ulong)(nuint)handle);

		internal sealed class ReferenceListener : EventListener {
			readonly Lock eventsLock = new ();
			readonly List<(int Id, int ThreadId, object?[] Payload, string [] Names, EventLevel Level, EventKeywords Keywords)> events = [];

			public ReferenceListener (EventKeywords keyword, EventLevel level = EventLevel.Verbose)
			{
				RuntimeEventSource.Initialize ();
				foreach (var source in EventSource.GetSources ()) {
					if (source.Name == RuntimeEventSource.ProviderName) {
						EnableEvents (source, level, keyword);
					}
				}
			}

			public (int Id, int ThreadId, object?[] Payload, string [] Names, EventLevel Level, EventKeywords Keywords) [] GetEvents ()
			{
				lock (eventsLock) {
					return events.ToArray ();
				}
			}

			protected override void OnEventWritten (EventWrittenEventArgs eventData)
			{
				if (eventData.EventId != 0 && (eventData.EventId < 11 || eventData.EventId > 21)) {
					return;
				}
				lock (eventsLock) {
					events.Add ((eventData.EventId, Environment.CurrentManagedThreadId,
						eventData.Payload?.ToArray () ?? [], eventData.PayloadNames?.ToArray () ?? [],
						eventData.Level, eventData.Keywords));
				}
			}
		}
	}
}
