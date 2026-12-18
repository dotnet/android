using System.Runtime.InteropServices;
using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Known-answer controls for AndroidMemoryDiagnoser: each benchmark performs a
// fixed amount of one kind of memory work per operation, so its columns show
// what the diagnoser reports for that work and the noise floor of the others.
[InvocationCount (OperationsPerIteration)]
public class AndroidMemoryDiagnoserControlBenchmarks
{
	const int OperationsPerIteration = 1024;
	const int JavaListCapacity = 1000;
	const int NativeBlockSize = 1000;

	readonly List<Java.Util.ArrayList> retainedPeers = [];
	readonly List<IntPtr> retainedGlobalReferences = [];
	readonly List<IntPtr> retainedBlocks = [];

	[GlobalCleanup]
	public void Cleanup ()
	{
		foreach (var peer in retainedPeers)
			peer.Dispose ();
		retainedPeers.Clear ();
		foreach (var reference in retainedGlobalReferences) {
			// SAFETY: each reference is owned by this benchmark and deleted once.
			unsafe {
				JNIEnv.DeleteGlobalRef (reference);
			}
		}
		retainedGlobalReferences.Clear ();
		foreach (var block in retainedBlocks) {
			// SAFETY: each block came from Marshal.AllocHGlobal and is freed once.
			unsafe {
				Marshal.FreeHGlobal (block);
			}
		}
		retainedBlocks.Clear ();
	}

	[Benchmark]
	public void Empty ()
	{
	}

	[Benchmark]
	public void DisposedJavaObject ()
	{
		using var peer = new Java.Util.ArrayList ();
	}

	// The GC collects the peer; its gref is counted as deleted then, which
	// happens between iterations or after the run.
	[Benchmark]
	public void AbandonedJavaObject () => GC.KeepAlive (new Java.Util.ArrayList ());

	[Benchmark]
	public void RetainedJavaObject () => retainedPeers.Add (new Java.Util.ArrayList ());

	[Benchmark]
	public void RetainedRawGlobalReference ()
	{
		// SAFETY: Class.Object is a runtime-owned global reference that remains live for the call.
		retainedGlobalReferences.Add (unsafe (JNIEnv.NewGlobalRef (Java.Lang.Class.Object)));
	}

	[Benchmark]
	public void JavaObjectWithBackingArray ()
	{
		using var list = new Java.Util.ArrayList (JavaListCapacity);
	}

	[Benchmark]
	public void FreedNativeBlock ()
	{
		// SAFETY: the block is freed immediately after allocation.
		unsafe {
			Marshal.FreeHGlobal (Marshal.AllocHGlobal (NativeBlockSize));
		}
	}

	[Benchmark]
	public void RetainedNativeBlock () => retainedBlocks.Add (Marshal.AllocHGlobal (NativeBlockSize));
}
