using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Java;
using System.Threading;
using Java.Interop;

namespace Microsoft.Android.Runtime;

[ExtendedLayout (ExtendedLayoutKind.CStruct)]
internal struct HandleContext
{
	// SAFETY: Scalar storage does not dereference controlBlock; access to its allocation remains separately guarded.
	safe int identityHashCode;
	safe IntPtr controlBlock;
	// Non-zero exactly while the slot is in use.
	safe IntPtr gcHandle;

	public int PeerIdentityHashCode => identityHashCode;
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
		=> Slabs.Shared.GetAssociatedGCHandle (context);

	/// <safety>
	/// <paramref name="mcr"/> must address the CLR bridge's live descriptor and correctly bounded
	/// component/context arrays for the entire callback. Checking slab membership does not validate native memory.
	/// </safety>
	public static unsafe void EnsureAllContextsAreOurs (MarkCrossReferencesArgs* mcr)
	{
		unsafe {
			// SAFETY: the caller upholds this method's contract for mcr and its counted arrays.
			Slabs.Shared.EnsureAllContextsAreOurs (mcr);
		}
	}

	public static HandleContext* Alloc (IJavaPeerable peer)
		=> Slabs.Shared.Alloc (peer);

	/// <safety>
	/// See <see cref="Slabs.Free"/>.
	/// </safety>
	public static unsafe void Free (ref HandleContext* context)
	{
		unsafe {
			// SAFETY: the caller upholds this method's contract, which is the shared allocator's contract.
			Slabs.Shared.Free (ref context);
		}
	}

	/// <summary>
	/// Allocates <see cref="HandleContext"/>s from native slabs so that the GC bridge can validate the
	/// contexts it receives with a range, alignment and in-use check instead of a locked lookup.
	/// </summary>
	/// <remarks>
	/// Slabs are never freed: the shared allocator is a process singleton, so its high-water mark is retained.
	/// Each new slab doubles in size up to a cap, so the number of slabs scanned by <see cref="IsLive"/> stays small.
	/// Free slots are reused through an intrusive free list linked through their <c>controlBlock</c> field.
	/// </remarks>
	internal sealed class Slabs
	{
		static readonly nuint Size = (nuint)Marshal.SizeOf<HandleContext> ();

		// Declared after Size, which its constructor reads.
		// 1,024 slots (24 KB on 64-bit) doubling to 65,536 slots (1.5 MB): one million contexts need 21 slabs.
		internal static readonly Slabs Shared = new (initialSlotsPerSlab: 1024, maxSlotsPerSlab: 65536);

		readonly nuint maxSlotsPerSlab;
		nuint nextSlotsPerSlab;
		readonly Lock allocationLock = new ();

		// Replaced (never mutated) under allocationLock and read without a lock by IsLive.
		Slab [] slabs = [];

		// Guarded by allocationLock.
		HandleContext* freeList;
		nuint nextUnused;
		nuint unusedEnd;

		internal Slabs (int initialSlotsPerSlab, int maxSlotsPerSlab)
		{
			ArgumentOutOfRangeException.ThrowIfNegativeOrZero (initialSlotsPerSlab);
			ArgumentOutOfRangeException.ThrowIfLessThan (maxSlotsPerSlab, initialSlotsPerSlab);
			nextSlotsPerSlab = (nuint) initialSlotsPerSlab;
			this.maxSlotsPerSlab = (nuint) maxSlotsPerSlab;
		}

		internal int SlabCount => Volatile.Read (ref slabs).Length;

		/// <summary>
		/// Returns whether <paramref name="context"/> is an in-use slot allocated by this allocator.
		/// </summary>
		/// <remarks>
		/// The pointer is only dereferenced once it is known to be a slot boundary inside one of our slabs,
		/// so foreign pointers handed to the GC bridge are rejected without reading the memory behind them.
		/// </remarks>
		internal bool IsLive (HandleContext* context)
		{
			nuint address = (nuint) context;
			Slab [] current = Volatile.Read (ref slabs);
			// Newest slabs are the largest, so they hold most contexts.
			for (int i = current.Length - 1; i >= 0; i--) {
				// Unsigned subtraction wraps for addresses below the slab, so one comparison checks both bounds.
				nuint offset = address - current [i].Start;
				if (offset >= current [i].Length)
					continue;
				if (offset % Size != 0)
					return false;

				// SAFETY: context is a slot boundary inside one of our slabs, which stay allocated for the allocator's lifetime.
				return unsafe (Volatile.Read (ref context->gcHandle)) != IntPtr.Zero;
			}
			return false;
		}

		internal GCHandle GetAssociatedGCHandle (HandleContext* context)
		{
			if (!IsLive (context)) {
				throw new InvalidOperationException ("Unknown reference tracking handle.");
			}

			unsafe {
				// SAFETY: IsLive proved that context is an in-use slot of one of our slabs; its value came from
				// GCHandle.ToIntPtr in Alloc and the handle stays allocated until the slot's owner frees it.
				return GCHandle.FromIntPtr (Volatile.Read (ref context->gcHandle));
			}
		}

		/// <safety>
		/// <paramref name="mcr"/> must address the CLR bridge's live descriptor and correctly bounded
		/// component/context arrays for the entire callback. Checking slab membership does not validate native memory.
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
			HandleContext* context = AllocSlot ();
			unsafe {
				// SAFETY: AllocSlot reserved this slot for this call; peer supplies the control block, whose lifetime is associated with the registered reference-tracking handle.
				context->identityHashCode = peer.JniIdentityHashCode;
				context->controlBlock = peer.JniObjectReferenceControlBlock;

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
		/// The associated GCHandle is not freed; retrieve it with <see cref="GetAssociatedGCHandle"/> first.
		/// </safety>
		internal unsafe void Free (ref HandleContext* context)
		{
			unsafe {
				// SAFETY: the caller owns this Alloc-created context and excludes aliases during release; IsLive rejects foreign pointers and double frees before the slot is recycled, and the caller's pointer is cleared.
				if (context == null) {
					return;
				}

				if (!IsLive (context)) {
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
					// SAFETY: free-list entries and the bump range are unused slots of our slabs; the lock serializes their reservation.
					HandleContext* context = freeList;
					if (context != null) {
						freeList = (HandleContext*) context->controlBlock;
						context->controlBlock = IntPtr.Zero;
						return context;
					}

					if (nextUnused == unusedEnd) {
						AddSlab ();
					}

					context = (HandleContext*) nextUnused;
					nextUnused += Size;
					return context;
				}
			}
		}

		void ReleaseSlot (HandleContext* context)
		{
			lock (allocationLock) {
				unsafe {
					// SAFETY: context is a reserved slot of our slabs; clearing gcHandle first makes IsLive reject it before controlBlock is reused as the free-list link.
					Volatile.Write (ref context->gcHandle, IntPtr.Zero);
					context->identityHashCode = 0;
					context->controlBlock = (IntPtr) freeList;
					freeList = context;
				}
			}
		}

		// Called with allocationLock held.
		void AddSlab ()
		{
			unsafe {
				// SAFETY: AllocZeroed owns slots * Size bytes that are never freed; zeroed slots read as not in use until Alloc stores their handle.
				nuint slots = nextSlotsPerSlab;
				void* memory = NativeMemory.AllocZeroed (slots, Size);
				if (memory == null) {
					throw new OutOfMemoryException ("Failed to allocate memory for HandleContext slots.");
				}

				var slab = new Slab ((nuint) memory, slots * Size);
				Slab [] current = slabs;
				var grown = new Slab [current.Length + 1];
				current.CopyTo (grown, 0);
				grown [current.Length] = slab;
				Volatile.Write (ref slabs, grown);

				nextUnused = (nuint) memory;
				unusedEnd = nextUnused + slab.Length;
				nextSlotsPerSlab = Math.Min (slots * 2, maxSlotsPerSlab);
			}
		}

		readonly record struct Slab (nuint Start, nuint Length);
	}
}
