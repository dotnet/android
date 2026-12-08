using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

[MemoryDiagnoser]
[WarmupCount (20)]
[IterationCount (20)]
public class JavaConvertBenchmarks
{
	const int Count = 1024;

	readonly JavaList<int> ints = new ();
	readonly JavaList<float> floats = new ();
	readonly int [] destination = new int [Count];
	JavaCollection<int>? collection;
	int index;

	[GlobalSetup]
	public void Setup ()
	{
		for (int i = 0; i < Count; i++) {
			// Values outside Integer.valueOf's cache, so each element is a distinct Java object.
			ints.Add (1000 + i);
			floats.Add (i + 0.5f);
		}
		collection = new JavaCollection<int> (ints.Handle, JniHandleOwnership.DoNotTransfer);
		CollectionOfIntCopyTo ();
		if (ints [1] != 1001 || floats [1] != 1.5f || destination [1] != 1001)
			throw new InvalidOperationException ("Unexpected list contents.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		ints.Dispose ();
		floats.Dispose ();
		collection?.Dispose ();
	}

	[Benchmark]
	public int JavaListOfInt () => ints [index++ & (Count - 1)];

	[Benchmark]
	public float JavaListOfFloat () => floats [index++ & (Count - 1)];

	// Reported per element.
	[Benchmark (OperationsPerInvoke = Count)]
	public void CollectionOfIntCopyTo () => collection?.CopyTo (destination, 0);
}
