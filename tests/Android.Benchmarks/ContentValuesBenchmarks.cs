using Android.Content;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Boxes primitives through ContentValues.Put () and reads them back through ContentValues.GetAsXxx ().
// Each benchmark makes one call; Put () replaces an existing entry.
[MemoryDiagnoser]
public class ContentValuesBenchmarks
{
	const string Key = "42";
	const int Value = 42;
	// Outside the Integer.valueOf () cache, so Java boxes it in a new Integer.
	const int BigValue = 100_000;

	readonly ContentValues bigInts = new (), ints = new (), longs = new (), floats = new (), doubles = new (), bools = new ();

	public ContentValuesBenchmarks ()
	{
		PutInteger ();
		PutBigInteger ();
		PutLong ();
		PutFloat ();
		PutDouble ();
		PutBoolean ();
	}

	[GlobalSetup]
	public void Setup ()
	{
		if (GetAsInteger () != Value || GetAsLong () != Value || GetAsFloat () != Value ||
				GetAsDouble () != Value || !GetAsBoolean () || GetAsBigInteger () != BigValue)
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
		bigInts.Dispose ();
	}

	[Benchmark]
	public void PutInteger () => ints.Put (Key, Value);

	[Benchmark]
	public void PutLong () => longs.Put (Key, (long) Value);

	[Benchmark]
	public void PutFloat () => floats.Put (Key, (float) Value);

	[Benchmark]
	public void PutDouble () => doubles.Put (Key, (double) Value);

	[Benchmark]
	public void PutBoolean () => bools.Put (Key, true);

	[Benchmark]
	public int GetAsInteger () => ints.GetAsInteger (Key);

	[Benchmark]
	public void PutBigInteger () => bigInts.Put (Key, BigValue);

	[Benchmark]
	public int GetAsBigInteger () => bigInts.GetAsInteger (Key);

	[Benchmark]
	public long GetAsLong () => longs.GetAsLong (Key);

	[Benchmark]
	public float GetAsFloat () => floats.GetAsFloat (Key);

	[Benchmark]
	public double GetAsDouble () => doubles.GetAsDouble (Key);

	[Benchmark]
	public bool GetAsBoolean () => bools.GetAsBoolean (Key);
}
