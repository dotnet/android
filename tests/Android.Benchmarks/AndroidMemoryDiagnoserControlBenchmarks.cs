using System.Runtime.InteropServices;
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
	readonly List<IntPtr> retainedBlocks = [];

	[GlobalCleanup]
	public void Cleanup ()
	{
		foreach (var peer in retainedPeers)
			peer.Dispose ();
		retainedPeers.Clear ();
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

	[Benchmark]
	public void RetainedJavaObject () => retainedPeers.Add (new Java.Util.ArrayList ());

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
