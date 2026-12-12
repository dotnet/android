using Android.Content;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Boxes primitives through ContentValues.Put () and reads them back through ContentValues.GetAsXxx ().
// Each benchmark converts Count values and reports per element.
[MemoryDiagnoser]
public class ContentValuesBenchmarks
{
	const int Count = 100;

	readonly string [] keys = Enumerable.Range (0, Count).Select (i => i.ToString ()).ToArray ();
	readonly ContentValues ints = new (), longs = new (), floats = new (), doubles = new (), bools = new ();

	public ContentValuesBenchmarks ()
	{
		PutInteger ();
		PutLong ();
		PutFloat ();
		PutDouble ();
		PutBoolean ();
	}

	[GlobalSetup]
	public void Setup ()
	{
		var expected = Enumerable.Range (0, Count).Sum ();
		if (GetAsInteger () != expected || GetAsLong () != expected || GetAsFloat () != expected ||
				GetAsDouble () != expected || GetAsBoolean () != Count / 2)
			throw new InvalidOperationException ("Unexpected ContentValues result.");

		// A missing key returns null from Java; keep the exception that reading it has always thrown.
		try {
			ints.GetAsInteger ("missing");
			throw new InvalidOperationException ("Expected ObjectDisposedException.");
		} catch (ObjectDisposedException ex) when (ex.ObjectName == "Java.Lang.Integer" &&
				ex.Message.StartsWith ("Cannot access disposed object with JniIdentityHashCode=0.", StringComparison.Ordinal)) {
		}
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		bools.Dispose ();
		doubles.Dispose ();
		floats.Dispose ();
		longs.Dispose ();
		ints.Dispose ();
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void PutInteger ()
	{
		for (int i = 0; i < Count; i++)
			ints.Put (keys [i], i);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void PutLong ()
	{
		for (int i = 0; i < Count; i++)
			longs.Put (keys [i], (long) i);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void PutFloat ()
	{
		for (int i = 0; i < Count; i++)
			floats.Put (keys [i], (float) i);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void PutDouble ()
	{
		for (int i = 0; i < Count; i++)
			doubles.Put (keys [i], (double) i);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void PutBoolean ()
	{
		for (int i = 0; i < Count; i++)
			bools.Put (keys [i], i % 2 == 0);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int GetAsInteger ()
	{
		int sum = 0;
		for (int i = 0; i < Count; i++)
			sum += ints.GetAsInteger (keys [i]);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public long GetAsLong ()
	{
		long sum = 0;
		for (int i = 0; i < Count; i++)
			sum += longs.GetAsLong (keys [i]);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float GetAsFloat ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++)
			sum += floats.GetAsFloat (keys [i]);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public double GetAsDouble ()
	{
		double sum = 0;
		for (int i = 0; i < Count; i++)
			sum += doubles.GetAsDouble (keys [i]);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int GetAsBoolean ()
	{
		int trueCount = 0;
		for (int i = 0; i < Count; i++) {
			if (bools.GetAsBoolean (keys [i]))
				trueCount++;
		}
		return trueCount;
	}
}
