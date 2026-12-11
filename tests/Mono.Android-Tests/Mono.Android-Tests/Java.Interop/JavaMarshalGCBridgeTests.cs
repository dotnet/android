using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Java;
using System.Threading;
using System.Threading.Tasks;
using Android.Runtime;
using Java.Interop;
using Java.InteropTests;
using Microsoft.Android.Runtime;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.RuntimeTests;

[TestClass]
[TestCategory ("RuntimeInitialization")]
public class JavaMarshalGCBridgeTests
{
	readonly TestContext testContext;

	public JavaMarshalGCBridgeTests (TestContext testContext)
	{
		this.testContext = testContext;
	}

	// A static class cannot be used as the first parameter's type.
	[UnsafeAccessor (UnsafeAccessorKind.StaticMethod, Name = nameof (JavaMarshalGCBridge.RequiresTemporaryPeer))]
	static safe extern bool RequiresTemporaryPeer (
		[UnsafeAccessorType ("Microsoft.Android.Runtime.JavaMarshalGCBridge, Microsoft.Android")] object target,
		nuint componentCount);

	[UnsafeAccessor (UnsafeAccessorKind.StaticMethod, Name = "PrepareComponentsAndCrossReferences")]
	static extern unsafe void PrepareComponentsAndCrossReferences (
		[UnsafeAccessorType ("Microsoft.Android.Runtime.JavaMarshalGCBridge, Microsoft.Android")] object target,
		MarkCrossReferencesArgs* args);

	[UnsafeAccessor (UnsafeAccessorKind.StaticMethod, Name = "get_BridgeJni")]
	static safe extern JavaMarshalGCBridgeJni GetBridgeJni (
		[UnsafeAccessorType ("Microsoft.Android.Runtime.JavaMarshalGCBridge, Microsoft.Android")] object target);

	[TestMethod]
	[DataRow ("net/dot/jni/test/GetThis")]
	[DataRow ("net/dot/jni/test/CallNonvirtualBase")]
	[DataRow ("net/dot/jni/test/CallNonvirtualDerived")]
	public void HandwrittenPeersUseAndroidGCReferenceContract (string jniTypeName)
	{
		using var peerType = new JniType (jniTypeName);
		using var listType = new JniType ("java/util/ArrayList");
		using var destination = new Java.Interop.JavaObject ();
		// SAFETY: The live peer type supplies its own no-argument constructor.
		var peer = unsafe (peerType.NewObject (peerType.GetConstructor ("()V"), null));
		JniObjectReference references = default;
		JniObjectReference retained = default;
		try {
			Assert.IsTrue (Java.Interop.Runtime.IsGCUserPeer (peer.Handle),
				$"{jniTypeName} should be recognized as an Android GC peer.");
			var field = peerType.GetInstanceField ("managedReferences", "Ljava/util/ArrayList;");
			references = JniEnvironment.InstanceFields.GetObjectField (peer, field);
			var size = listType.GetInstanceMethod ("size", "()I");
			// SAFETY: references is a live ArrayList and its ()I size method takes no arguments.
			Assert.AreEqual (0, unsafe (JniEnvironment.InstanceMethods.CallIntMethod (references, size)));

			var bridge = GetBridgeJni (null);
			Assert.IsTrue (bridge.AddReference (peer, destination.PeerReference, knownGCUserPeer: false));
			// SAFETY: references is still live and size takes no arguments.
			Assert.AreEqual (1, unsafe (JniEnvironment.InstanceMethods.CallIntMethod (references, size)));
			// SAFETY: The one-element stack buffer matches ArrayList.get(I); references remains live.
			unsafe {
				JniArgumentValue* arguments = stackalloc JniArgumentValue [1];
				arguments [0] = new JniArgumentValue (0);
				retained = JniEnvironment.InstanceMethods.CallObjectMethod (
					references, listType.GetInstanceMethod ("get", "(I)Ljava/lang/Object;"), arguments);
			}
			Assert.IsTrue (JniEnvironment.Types.IsSameObject (destination.PeerReference, retained));

			bridge.ClearReferences (peer);
			// SAFETY: Clearing the list does not dispose references; size still takes no arguments.
			Assert.AreEqual (0, unsafe (JniEnvironment.InstanceMethods.CallIntMethod (references, size)));
		} finally {
			JniObjectReference.Dispose (ref retained);
			JniObjectReference.Dispose (ref references);
			JniObjectReference.Dispose (ref peer);
		}
	}

	[TestMethod]
	public void OrdinaryJavaObjectsAreNotGCUserPeers ()
	{
		using var value = new Java.Interop.JavaObject ();
		Assert.IsFalse (Java.Interop.Runtime.IsGCUserPeer (value.PeerReference.Handle));
		Assert.IsFalse (Java.Interop.Runtime.IsGCUserPeer (IntPtr.Zero));
	}

	[TestMethod]
	public void NativeAndManagedBridgeLayoutsMatch ()
	{
		Assert.AreEqual (IntPtr.Size * 4, Marshal.SizeOf<MarkCrossReferencesArgs> ());
		Assert.AreEqual (IntPtr.Size * 2, Marshal.SizeOf<StronglyConnectedComponent> ());
		Assert.AreEqual (IntPtr.Size * 2, Marshal.SizeOf<ComponentCrossReference> ());

		Type handleContext = typeof (HandleContext);
		Assert.AreEqual (0, Marshal.OffsetOf (handleContext, "identityHashCode").ToInt32 ());
		Assert.AreEqual (sizeof (int), Marshal.OffsetOf (handleContext, "slotAllocated").ToInt32 ());
		Assert.AreEqual (sizeof (int) * 2, Marshal.OffsetOf (handleContext, "controlBlock").ToInt32 ());
		Assert.AreEqual (sizeof (int) * 2 + IntPtr.Size, Marshal.OffsetOf (handleContext, "componentIndex").ToInt32 ());
		Assert.AreEqual (sizeof (int) * 2 + IntPtr.Size * 2, Marshal.OffsetOf (handleContext, "gcHandle").ToInt32 ());
		Assert.AreEqual (sizeof (int) * 2 + IntPtr.Size * 3, Marshal.SizeOf<HandleContext> ());

		Type controlBlock = typeof (HandleContext.JniObjectReferenceControlBlock);
		Assert.AreEqual (0, Marshal.OffsetOf (controlBlock, "handle").ToInt32 ());
		Assert.AreEqual (IntPtr.Size, Marshal.OffsetOf (controlBlock, "handle_type").ToInt32 ());
		Assert.AreEqual (IntPtr.Size + sizeof (int), Marshal.OffsetOf (controlBlock, "refs_added").ToInt32 ());
		Assert.AreEqual (IntPtr.Size + (2 * sizeof (int)), Marshal.SizeOf<HandleContext.JniObjectReferenceControlBlock> ());
	}

	[TestMethod]
	public void HandleContextArenaRejectsForeignMisalignedAndFreedContexts ()
	{
		if (!Microsoft.Android.Runtime.RuntimeFeature.IsCoreClrRuntime && !Microsoft.Android.Runtime.RuntimeFeature.IsNativeAotRuntime)
			Assert.Inconclusive ("HandleContexts are only used by the managed GC bridge.");

		// A private arena keeps the test independent of peers registered by other threads.
		const int Capacity = 4;
		var arena = new HandleContext.Arena (Capacity);
		using var peer = new Java.Interop.JavaObject ();
		unsafe {
			// SAFETY: peer stays alive, so the bridge never reports this context; it is freed once, after its handle is retrieved.
			// pastEnd lies in the same mapped page as the arena's slots but beyond its capacity, and is never dereferenced by IsLive.
			HandleContext* context = arena.Alloc (peer);
			HandleContext* freed = context;
			try {
				HandleContext foreign = default;
				var misaligned = (HandleContext*) ((byte*) context + 1);
				HandleContext* pastEnd = context + Capacity;

				Assert.IsTrue (arena.IsLive (context));
				AssertBridgeRejects (arena, &foreign);
				AssertBridgeRejects (arena, misaligned);
				AssertBridgeRejects (arena, pastEnd);
			} finally {
				// A leaked context would make the GC bridge, which only accepts the shared arena, fail fast.
				FreeContext (arena, ref context);
			}
			AssertBridgeRejects (arena, freed);
		}
		GC.KeepAlive (peer);
	}

	[TestMethod]
	public void HandleContextArenaReleasesSlotAfterHandleIsTaken ()
	{
		if (!Microsoft.Android.Runtime.RuntimeFeature.IsCoreClrRuntime && !Microsoft.Android.Runtime.RuntimeFeature.IsNativeAotRuntime)
			Assert.Inconclusive ("HandleContexts are only used by the managed GC bridge.");

		var arena = new HandleContext.Arena (1);
		using var peer = new Java.Interop.JavaObject ();
		unsafe {
			// SAFETY: the peer is kept alive and this test owns the context and its handle throughout.
			HandleContext* context = arena.Alloc (peer);
			IntPtr original = (IntPtr) context;
			GCHandle handle = default;
			try {
				Assert.AreSame (peer, arena.GetTargetUnsafe (context));
				handle = arena.TakeAssociatedGCHandle (context);
				Assert.IsTrue (handle.IsAllocated);
				Assert.IsNull (arena.GetTargetUnsafe (context));
				AssertBridgeRejects (arena, context);

				arena.Free (ref context);
				handle.Free ();
				context = arena.Alloc (peer);
				Assert.AreEqual (original, (IntPtr) context);
			} finally {
				if (context != null) {
					if (!handle.IsAllocated)
						handle = arena.TakeAssociatedGCHandle (context);
					arena.Free (ref context);
				}
				if (handle.IsAllocated)
					handle.Free ();
			}
		}
		GC.KeepAlive (peer);
	}

	static void FreeContext (HandleContext.Arena arena, ref HandleContext* context)
	{
		GCHandle handle = arena.GetAssociatedGCHandle (context);
		unsafe {
			// SAFETY: callers pass a live context they own and do not use it afterwards; its handle is freed once, after the slot is released.
			arena.Free (ref context);
			handle.Free ();
		}
	}

	static void AssertBridgeRejects (HandleContext.Arena arena, HandleContext* context)
	{
		unsafe {
			// SAFETY: the descriptor addresses one stack component with one context for the synchronous call.
			void* contexts = context;
			StronglyConnectedComponent component = new () { Count = 1, Contexts = &contexts };
			MarkCrossReferencesArgs args = new () { ComponentCount = 1, Components = &component };
			try {
				arena.EnsureAllContextsAreOurs (&args);
			} catch (InvalidOperationException) {
				return;
			}
		}
		Assert.Fail ("The GC bridge must reject contexts that were not allocated by its HandleContext arena.");
	}

	[TestMethod]
	[DataRow (0ul, true, DisplayName = "EmptyComponentsRequireTemporaryPeers(ulong.MinValue,True)")]
	[DataRow (1ul, false, DisplayName = "EmptyComponentsRequireTemporaryPeers(1UL,False)")]
	[DataRow (2ul, false, DisplayName = "EmptyComponentsRequireTemporaryPeers(2UL,False)")]
	public void EmptyComponentsRequireTemporaryPeers (ulong count, bool expected)
	{
		Assert.AreEqual (expected, RequiresTemporaryPeer (null, new UIntPtr (count)));
	}

	[TestMethod]
	public void EmptyComponentsCanAddCrossReferenceWithoutLeakingLocalRefs ()
	{
		unsafe {
			// SAFETY: the test owns two initialized stack SCC records and one cross-reference with indices
			// 0 and 1; the descriptor reports those exact counts, and the accessor processes it synchronously before the stack unwinds.
			StronglyConnectedComponent* components = stackalloc StronglyConnectedComponent [2];
			components [0] = default;
			components [1] = default;
			ComponentCrossReference crossReference = new () { SourceGroupIndex = 0, DestinationGroupIndex = 1 };
			MarkCrossReferencesArgs args = new () {
				ComponentCount = 2,
				Components = components,
				CrossReferenceCount = 1,
				CrossReferences = &crossReference,
			};

			int localReferences = Java.Interop.Runtime.LocalReferenceCount;
			PrepareComponentsAndCrossReferences (null, &args);

			Assert.IsTrue (components [0].Count == 0,
				$"After adding a temporary-peer cross-reference, source SCC Count should be 0, but was {components [0].Count}.");
			Assert.IsTrue (components [1].Count == 0,
				$"After adding a temporary-peer cross-reference, destination SCC Count should be 0, but was {components [1].Count}.");
			int remainingLocalReferences = Java.Interop.Runtime.LocalReferenceCount;
			Assert.IsTrue (remainingLocalReferences == localReferences,
				$"Temporary peers should be released after the cross-reference is added: expected {localReferences} local references, but found {remainingLocalReferences}.");
		}
	}

	[TestMethod]
	[Timeout (60_000, CooperativeCancellation = true)]
	[TestCategory ("GCBridge")]
	[TestCategory ("ReferenceTracing")]
	public async Task ManagedPeerCycleSurvivesJavaRootAndIsCollectedAfterRelease ()
	{
		if (!Microsoft.Android.Runtime.RuntimeFeature.IsCoreClrRuntime && !Microsoft.Android.Runtime.RuntimeFeature.IsNativeAotRuntime)
			Assert.Inconclusive ("This test exercises the managed GC bridge.");

		WeakReference<BridgeCyclePeer> first;
		WeakReference<BridgeCyclePeer> second;
		using var listener = new ManagedObjectReferenceManagerTests.ReferenceListener (RuntimeEventSource.GlobalReferenceKeyword);
		var roots = new JavaObjectArray<Java.Lang.Object> (1);
		try {
			CreatePeerCycle (roots, out first, out second, out ulong firstHandle, out ulong secondHandle);
			await GCBridgeTestHelpers.WaitForBridgeRoundsAsync (testContext.CancellationToken);

			AssertPeersAreAlive (first, second);
			AssertCycleSurvivedJavaCollection (listener, firstHandle, secondHandle);
		} finally {
			roots.Dispose ();
		}

		await GCBridgeTestHelpers.CollectUnreachablePeersAsync (testContext.CancellationToken);
		Assert.IsFalse (first.TryGetTarget (out _) || second.TryGetTarget (out _),
			"Both peers should be collected after releasing the Java root.");
	}

	[MethodImpl (MethodImplOptions.NoInlining)]
	static void AssertPeersAreAlive (WeakReference<BridgeCyclePeer> first, WeakReference<BridgeCyclePeer> second)
	{
		// Keep TryGetTarget's strong-reference temporaries out of the async frame used during collection.
		Assert.IsTrue (first.TryGetTarget (out _) && second.TryGetTarget (out _),
			"All peers in the managed cycle should survive while Java roots one peer.");
	}

	[MethodImpl (MethodImplOptions.NoInlining)]
	static void CreatePeerCycle (JavaObjectArray<Java.Lang.Object> roots,
		out WeakReference<BridgeCyclePeer> first, out WeakReference<BridgeCyclePeer> second, out ulong firstHandle, out ulong secondHandle)
	{
		var a = new BridgeCyclePeer ();
		var b = new BridgeCyclePeer ();
		a.Next = b;
		b.Next = a;
		roots [0] = a;
		first = new WeakReference<BridgeCyclePeer> (a, trackResurrection: true);
		second = new WeakReference<BridgeCyclePeer> (b, trackResurrection: true);
		firstHandle = unchecked((ulong)(nuint)a.PeerReference.Handle);
		secondHandle = unchecked((ulong)(nuint)b.PeerReference.Handle);
	}

	static void AssertCycleSurvivedJavaCollection (ManagedObjectReferenceManagerTests.ReferenceListener listener, params ulong [] globalHandles)
	{
		var events = listener.GetEvents ();
		var weakHandles = events
			.Where (e => e.Id == RuntimeEventSource.WeakGlobalReferenceCreatedEventId &&
				Equals (e.Payload [7], (int)GCBridgeReferenceOperation.GlobalToWeak) &&
				globalHandles.Any (handle => Equals (e.Payload [0], handle)))
			.Select (e => e.Payload [1])
			.ToArray ();
		Assert.IsNotEmpty (weakHandles, "The Java-rooted cycle must participate in global-to-weak bridge processing.");

		var survivingHandles = events
			.Where (e => e.Id == RuntimeEventSource.GlobalReferenceCreatedEventId &&
				Equals (e.Payload [7], (int)GCBridgeReferenceOperation.WeakToGlobal) &&
				weakHandles.Contains (e.Payload [0]))
			.ToArray ();
		Assert.IsNotEmpty (survivingHandles, "Java-rooted peers must be promoted back to global references.");
	}

	sealed class BridgeCyclePeer : Java.Lang.Object
	{
		public BridgeCyclePeer Next { get; set; }
	}

	[TestMethod]
	public void BridgeCallbackIsUnmanagedEntryPoint ()
	{
		Type bridge = typeof (JavaMarshalGCBridge);
		MethodInfo method = bridge.GetMethod ("ProcessBridge", BindingFlags.Static | BindingFlags.NonPublic)
			?? throw new InvalidOperationException ("ProcessBridge was not found.");
		Assert.IsNotNull (method.GetCustomAttribute<UnmanagedCallersOnlyAttribute> ());
		Assert.AreEqual (typeof (void), method.ReturnType);

		ParameterInfo[] parameters = method.GetParameters ();
		Assert.AreEqual (1, parameters.Length);
		Assert.AreEqual (typeof (MarkCrossReferencesArgs).MakePointerType (), parameters [0].ParameterType);
	}
}
