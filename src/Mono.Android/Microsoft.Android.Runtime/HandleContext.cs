using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Java;
using System.Threading;
using Java.Interop;

namespace Microsoft.Android.Runtime;

[ExtendedLayout (ExtendedLayoutKind.CStruct)]
internal partial struct HandleContext
{
	// SAFETY: Scalar storage does not dereference controlBlock; access to its allocation remains separately guarded.
	safe int identityHashCode;
	// Guarded by Arena's allocation lock, including after the tracking handle has been taken.
	safe int slotAllocated;
	safe IntPtr controlBlock;
	// Index of the context's component in the current bridge round, set during preparation. Lets acquiring
	// this peer during bridge processing find its component without searching the bridge graph.
	safe nuint componentIndex;
	// Non-zero while the slot owns a reference-tracking handle.
	safe IntPtr gcHandle;

	public int PeerIdentityHashCode => identityHashCode;
	public nuint ComponentIndex
	{
		get => componentIndex;
		set => componentIndex = value;
	}
	// A peer keeps its control block while it is registered, so a context with another control block belongs to
	// another peer. A zero control block on either side gives no answer, so it may belong.
	public readonly bool MayBelongTo (IJavaPeerable peer)
	{
		IntPtr peerControlBlock = peer.JniObjectReferenceControlBlock;
		return controlBlock == IntPtr.Zero || peerControlBlock == IntPtr.Zero || controlBlock == peerControlBlock;
	}

	public bool IsCollected
	{
		get
		{
			if (controlBlock == IntPtr.Zero)
				throw new InvalidOperationException ("HandleContext control block is not initialized.");

			// SAFETY: the registered peer retains controlBlock while this context is live; the null guard precedes the single handle read, without extending that native allocation's lifetime.
			return unsafe(((JniObjectReferenceControlBlock*) controlBlock)->handle == IntPtr.Zero);
		}
	}

	public JniObjectReference PeerReference
	{
		get
		{
			if (controlBlock == IntPtr.Zero)
				throw new InvalidOperationException ("HandleContext control block is not initialized.");

			unsafe {
				// SAFETY: the registered peer retains controlBlock; handle and handle_type are read from the native mirror to reconstruct a borrowed reference, not to create new ownership.
				var block = (JniObjectReferenceControlBlock*) controlBlock;
				return new JniObjectReference (block->handle, (JniObjectReferenceType) block->handle_type);
			}
		}
	}

	public int RefsAdded
	{
		get
		{
			if (controlBlock == IntPtr.Zero)
				throw new InvalidOperationException ("HandleContext control block is not initialized.");
			// SAFETY: the registered peer retains controlBlock during bridge processing; the null guard precedes this refs_added read.
			return unsafe(((JniObjectReferenceControlBlock*) controlBlock)->refs_added);
		}
		set
		{
			if (controlBlock == IntPtr.Zero)
				throw new InvalidOperationException ("HandleContext control block is not initialized.");
			unsafe {
				// SAFETY: bridge processing owns updates to the retained control block; the null guard precedes the refs_added write.
				((JniObjectReferenceControlBlock*) controlBlock)->refs_added = value;
			}
		}
	}

	public void SetPeerReference (JniObjectReference reference)
	{
		if (controlBlock == IntPtr.Zero)
			throw new InvalidOperationException ("HandleContext control block is not initialized.");

		unsafe {
			// SAFETY: bridge processing retains controlBlock and owns its reference transition; the two writes publish an existing reference, without allocating or duplicating it.
			var block = (JniObjectReferenceControlBlock*) controlBlock;
			block->handle = reference.Handle;
			block->handle_type = (int) reference.Type;
		}
	}

	// This is an internal mirror of the Java.Interop.JniObjectReferenceControlBlock
	[ExtendedLayout (ExtendedLayoutKind.CStruct)]
	internal struct JniObjectReferenceControlBlock
	{
		// SAFETY: This C-layout mirror contains only non-overlapping scalar values.
		public safe IntPtr handle;
		public safe int handle_type;
		public safe int refs_added;
	}

	public static GCHandle GetAssociatedGCHandle (HandleContext* context)
		=> Arena.Shared.GetAssociatedGCHandle (context);

	/// <summary>
	/// Removes the context's handle so it can be passed to the runtime to be freed. Afterwards,
	/// <see cref="GetTargetUnsafe"/> returns <c>null</c> for the context instead of reading the freed handle.
	/// </summary>
	public static GCHandle TakeAssociatedGCHandle (HandleContext* context)
		=> Arena.Shared.TakeAssociatedGCHandle (context);

	/// <summary>
	/// Reads the peer through its crossreference handle. Unlike a <see cref="WeakReference{T}"/> read,
	/// this does not wait for bridge processing, so it can return a peer that the bridge is about to
	/// report as collected.
	/// </summary>
	public static IJavaPeerable? GetTargetUnsafe (HandleContext* context)
		=> Arena.Shared.GetTargetUnsafe (context);

	/// <safety>
	/// <paramref name="mcr"/> must address the CLR bridge's live descriptor and correctly bounded
	/// component/context arrays for the entire callback. Checking membership does not validate native memory.
	/// </safety>
	public static unsafe void EnsureAllContextsAreOurs (MarkCrossReferencesArgs* mcr)
	{
		unsafe {
			// SAFETY: the caller upholds this method's contract for mcr and its counted arrays.
			Arena.Shared.EnsureAllContextsAreOurs (mcr);
		}
	}

	public static HandleContext* Alloc (IJavaPeerable peer)
		=> Arena.Shared.Alloc (peer);

	/// <safety>
	/// See <see cref="Arena.Free"/>.
	/// </safety>
	public static unsafe void Free (ref HandleContext* context)
	{
		unsafe {
			// SAFETY: the caller upholds this method's contract, which is the shared allocator's contract.
			Arena.Shared.Free (ref context);
		}
	}

	/// <summary>
	/// Allocates <see cref="HandleContext"/>s from one reserved range of native address space so that the GC bridge
	/// can validate the contexts it receives with a range, alignment and in-use check instead of a locked lookup.
	/// </summary>
	/// <remarks>
	/// The range is mapped once and never unmapped. The kernel backs its pages with memory only when they are first
	/// written, so the unused part of the reservation costs address space, not memory, and the high-water mark of
	/// touched pages is retained. Free slots are reused through an intrusive free list linked through their
	/// <c>controlBlock</c> field.
	/// </remarks>
	internal sealed partial class Arena
	{
		static readonly nuint Size = (nuint)Marshal.SizeOf<HandleContext> ();

		// 32 MiB of address space on 64-bit, 20 MiB on 32-bit. Each context belongs to a peer that holds a JNI global
		// or weak global reference, and ART caps both, so live contexts stay far below this. That cap is not exposed
		// by the OS, so exhausting the reservation throws instead of relying on it.
		// Declared after Size, which its constructor reads.
		internal static readonly Arena Shared = new (capacity: 1 << 20);

		readonly nuint start;
		readonly nuint capacityBytes;
		readonly Lock allocationLock = new ();

		// Guarded by allocationLock.
		HandleContext* freeList;
		nuint nextUnusedOffset;

		internal Arena (int capacity)
		{
			capacityBytes = (nuint) capacity * Size;
			unsafe {
				// SAFETY: an anonymous private mapping at a kernel-chosen address does not alias existing memory; it is zero-filled and never unmapped.
				void* memory = mmap (null, capacityBytes, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0);
				// mmap returns MAP_FAILED, (void*) -1, on failure.
				if ((nint) memory == -1) {
					throw new OutOfMemoryException ($"Failed to reserve address space for {capacity} HandleContexts (errno {Marshal.GetLastPInvokeError ()}).");
				}
				start = (nuint) memory;
			}
		}

		/// <summary>
		/// Returns whether <paramref name="context"/> is a slot with a live tracking handle in this arena.
		/// </summary>
		/// <remarks>
		/// The pointer is only dereferenced once it is known to be a slot boundary inside our reservation,
		/// so foreign pointers handed to the GC bridge are rejected without reading the memory behind them.
		/// </remarks>
		internal bool IsLive (HandleContext* context)
			=> ReadHandle (context) != IntPtr.Zero;

		bool IsArenaSlot (HandleContext* context)
		{
			nuint address = (nuint) context;
			if (address < start)
				return false;
			nuint offset = address - start;
			return offset < capacityBytes && offset % Size == 0;
		}

		// Returns zero for pointers that are not a slot of this arena or no longer own a handle.
		IntPtr ReadHandle (HandleContext* context)
		{
			if (!IsArenaSlot (context))
				return IntPtr.Zero;

			// SAFETY: context is a slot boundary inside our mapping, which stays mapped for the process lifetime; never-written slots read as zero.
			return unsafe (Volatile.Read (ref context->gcHandle));
		}

		internal GCHandle GetAssociatedGCHandle (HandleContext* context)
		{
			IntPtr handle = ReadHandle (context);
			if (handle == IntPtr.Zero) {
				throw new InvalidOperationException ("Unknown reference tracking handle.");
			}

			unsafe {
				// SAFETY: handle came from GCHandle.ToIntPtr in Alloc and stays allocated until the slot's owner frees it.
				return GCHandle.FromIntPtr (handle);
			}
		}

		internal GCHandle TakeAssociatedGCHandle (HandleContext* context)
		{
			lock (allocationLock) {
				GCHandle handle = GetAssociatedGCHandle (context);
				unsafe {
					// SAFETY: GetAssociatedGCHandle validated this slot; the lock excludes a concurrent target read or release.
					Volatile.Write (ref context->gcHandle, IntPtr.Zero);
				}
				return handle;
			}
		}

		internal IJavaPeerable? GetTargetUnsafe (HandleContext* context)
		{
			lock (allocationLock) {
				IntPtr handle = ReadHandle (context);
				if (handle == IntPtr.Zero)
					return null;
				unsafe {
					// SAFETY: the lock prevents the slot's handle from being taken or released until its target has been read.
					return GCHandle.FromIntPtr (handle).Target as IJavaPeerable;
				}
			}
		}

		/// <safety>
		/// <paramref name="mcr"/> must address the CLR bridge's live descriptor and correctly bounded
		/// component/context arrays for the entire callback. Checking membership does not validate native memory.
		/// </safety>
		internal unsafe void EnsureAllContextsAreOurs (MarkCrossReferencesArgs* mcr)
		{
			unsafe {
				// SAFETY: the CLR callback supplies component/context arrays for their stated counts; IsLive checks identity only, not native bounds of those arrays.
				for (nuint i = 0; i < mcr->ComponentCount; i++) {
					StronglyConnectedComponent component = mcr->Components [i];
					for (nuint j = 0; j < component.Count; j++) {
						if (!IsLive ((HandleContext*) component.Contexts [j])) {
							throw new InvalidOperationException ("Unknown reference tracking handle.");
						}
					}
				}
			}
		}

		internal HandleContext* Alloc (IJavaPeerable peer)
		{
			int identityHashCode = peer.JniIdentityHashCode;
			IntPtr controlBlock = peer.JniObjectReferenceControlBlock;
			HandleContext* context = AllocSlot ();
			unsafe {
				// SAFETY: AllocSlot reserved this slot for this call; peer supplies the control block, whose lifetime is associated with the registered reference-tracking handle.
				context->identityHashCode = identityHashCode;
				context->controlBlock = controlBlock;

				GCHandle handle;
				try {
					handle = JavaMarshal.CreateReferenceTrackingHandle (peer, context);
				} catch {
					ReleaseSlot (context);
					throw;
				}

				// Storing the handle marks the slot as in use for IsLive.
				Volatile.Write (ref context->gcHandle, GCHandle.ToIntPtr (handle));
				return context;
			}
		}

		/// <safety>
		/// <paramref name="context"/> must be null or an unreleased context allocated by <see cref="Alloc"/>.
		/// The caller must own its release and prevent access through aliases after this call.
		/// Synchronize with bridge processing before freeing: the slot can be reused by the next <see cref="Alloc"/>.
		/// The associated GCHandle is not freed; retrieve or take it before releasing the slot.
		/// </safety>
		internal unsafe void Free (ref HandleContext* context)
		{
			unsafe {
				// SAFETY: the caller owns this Alloc-created context and excludes aliases during release; IsArenaSlot rejects foreign pointers, and ReleaseSlot rejects double frees before recycling.
				if (context == null) {
					return;
				}

				if (!IsArenaSlot (context)) {
					throw new InvalidOperationException ("Unknown reference tracking handle.");
				}

				ReleaseSlot (context);
				context = null;
			}
		}

		HandleContext* AllocSlot ()
		{
			lock (allocationLock) {
				unsafe {
					// SAFETY: free-list entries and slots below capacityBytes are unused slots of our mapping; the lock serializes their reservation.
					HandleContext* context = freeList;
					if (context != null) {
						freeList = (HandleContext*) context->controlBlock;
						context->controlBlock = IntPtr.Zero;
					} else {
						if (nextUnusedOffset == capacityBytes) {
							throw new OutOfMemoryException ("All reserved HandleContext slots are in use.");
						}
						context = (HandleContext*) (start + nextUnusedOffset);
						nextUnusedOffset += Size;
					}

					context->slotAllocated = 1;
					return context;
				}
			}
		}

		void ReleaseSlot (HandleContext* context)
		{
			lock (allocationLock) {
				unsafe {
					// SAFETY: context is a slot of our mapping; the lock protects its allocation state and free-list link.
					if (context->slotAllocated == 0)
						throw new InvalidOperationException ("Unknown reference tracking handle.");
					Volatile.Write (ref context->gcHandle, IntPtr.Zero);
					context->slotAllocated = 0;
					context->identityHashCode = 0;
					context->componentIndex = 0;
					context->controlBlock = (IntPtr) freeList;
					freeList = context;
				}
			}
		}

		const int PROT_READ = 0x1;
		const int PROT_WRITE = 0x2;
		const int MAP_PRIVATE = 0x02;
		const int MAP_ANONYMOUS = 0x20;
		const int MAP_NORESERVE = 0x4000;

		/// <safety>
		/// With a null <paramref name="addr"/> and <c>MAP_ANONYMOUS</c>, the kernel picks a range that does not overlap existing mappings.
		/// </safety>
		[LibraryImport ("libc", SetLastError = true)]
		[UnmanagedCallConv (CallConvs = new[] { typeof (CallConvCdecl) })]
		private static unsafe partial void* mmap (void* addr, nuint length, int prot, int flags, int fd, nint offset);
	}
}
