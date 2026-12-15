using System.Runtime.InteropServices;

namespace Xamarin.Android.Benchmarks.Diagnosers;

// Managed view of native/jni/malloc-hooks.c.
static class NativeAllocationHooks
{
	const string LibraryName = "benchmark-malloc-hooks";

	[StructLayout (LayoutKind.Sequential)]
	public struct Stats
	{
		public ulong AllocCount;
		public ulong AllocBytes;
		public ulong FreeCount;
		public ulong ThreadAllocCount;
		public ulong ThreadAllocBytes;
		public ulong ThreadFreeCount;
	}

	static readonly Lazy<bool> installed = new (Install);

	/// <summary>
	/// True when the process was started with <c>LIBC_HOOKS_ENABLE=1</c> and the counting hooks are installed.
	/// </summary>
	public static bool IsEnabled => installed.Value;

	static bool Install ()
	{
		try {
			return bdn_malloc_hooks_install () != 0;
		} catch (DllNotFoundException) {
			return false;
		}
	}

	public static void TrackCurrentThread () => bdn_malloc_hooks_track_thread (gettid ());

	public static void StopTrackingThread () => bdn_malloc_hooks_track_thread (0);

	public static Stats Read ()
	{
		bdn_malloc_hooks_read (out var stats);
		return stats;
	}

	// SAFETY: these functions take no pointers except a marshalled `out` struct and have no caller preconditions.
	[DllImport (LibraryName)]
	static safe extern int bdn_malloc_hooks_install ();

	[DllImport (LibraryName)]
	static safe extern void bdn_malloc_hooks_track_thread (int tid);

	[DllImport (LibraryName)]
	static safe extern void bdn_malloc_hooks_read (out Stats stats);

	[DllImport ("libc")]
	static safe extern int gettid ();
}
