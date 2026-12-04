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
		=> Arena.Shared.GetAssociatedGCHandle (context);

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

		// 24 MB of address space on 64-bit, 12 MB on 32-bit. Each context belongs to a peer that holds a JNI global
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
		/// Returns whether <paramref name="context"/> is an in-use slot allocated by this arena.
		/// </summary>
		/// <remarks>
		/// The pointer is only dereferenced once it is known to be a slot boundary inside our reservation,
		/// so foreign pointers handed to the GC bridge are rejected without reading the memory behind them.
		/// </remarks>
		internal bool IsLive (HandleContext* context)
			=> ReadHandle (context) != IntPtr.Zero;

		// Returns zero for pointers that are not a slot of this arena and for free slots.
		IntPtr ReadHandle (HandleContext* context)
		{
			// For context < start, the unsigned difference wraps to 2^N - (start - context). That is below capacityBytes
			// only if context < start + capacityBytes - 2^N, which is negative because the mapping cannot wrap the
			// address space. So one comparison checks both bounds.
			nuint offset = (nuint) context - start;
			if (offset >= capacityBytes || offset % Size != 0)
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
					// SAFETY: free-list entries and slots below capacityBytes are unused slots of our mapping; the lock serializes their reservation.
					HandleContext* context = freeList;
					if (context != null) {
						freeList = (HandleContext*) context->controlBlock;
						context->controlBlock = IntPtr.Zero;
						return context;
					}

					if (nextUnusedOffset == capacityBytes) {
						throw new OutOfMemoryException ("All reserved HandleContext slots are in use.");
					}

					context = (HandleContext*) (start + nextUnusedOffset);
					nextUnusedOffset += Size;
					return context;
				}
			}
		}

		void ReleaseSlot (HandleContext* context)
		{
			lock (allocationLock) {
				unsafe {
					// SAFETY: context is a reserved slot of our mapping; clearing gcHandle first makes IsLive reject it before controlBlock is reused as the free-list link.
					Volatile.Write (ref context->gcHandle, IntPtr.Zero);
					context->identityHashCode = 0;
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
