using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Untyped conversions pick a converter from the Java element's class: java.lang boxes and String
// become primitives and strings, and Map/List/Collection become JavaDictionary/JavaList/JavaCollection.
// Each benchmark converts Count values and reports per element.
[MemoryDiagnoser]
public class JavaConvertUntypedBenchmarks
{
	const int Count = 100;

	readonly float [] floats = Enumerable.Range (0, Count).Select (i => i + 0.5f).ToArray ();
	readonly string [] strings = Enumerable.Range (0, Count).Select (i => i.ToString ()).ToArray ();
	readonly object? [] destination = new object? [Count];

	readonly JavaList floatList;
	readonly JavaList stringList;
	readonly JavaList nestedList;
	readonly JavaCollection floatCollection;
	readonly Java.Lang.IIterable floatIterable;
	readonly JavaDictionary floatDictionary = new ();

	public JavaConvertUntypedBenchmarks ()
	{
		floatList = new JavaList (floats);
		stringList = new JavaList (strings);
		nestedList = new JavaList ();
		for (int i = 0; i < Count; i++) {
			// Dispose the element peers so reads convert the Java lists instead of finding cached peers.
			using var element = new JavaList ();
			// Add (JavaList) appends the elements, so add the list itself as an object.
			nestedList.Add ((object) element);
			floatDictionary.Add (strings [i], floats [i]);
		}
		floatCollection = new JavaCollection (floatList.Handle, JniHandleOwnership.DoNotTransfer);
		floatIterable = floatList.JavaCast<Java.Lang.IIterable> ();
	}

	[GlobalSetup]
	public void Setup ()
	{
		var expected = floats.Sum ();
		if (JavaListFloatIndexer () != expected || JavaDictionaryFloatIndexer () != expected || IIterableFloatToEnumerable () != expected)
			throw new InvalidOperationException ("Unexpected float conversion result.");
		if (JavaListStringIndexer () != strings.Sum (s => s.Length))
			throw new InvalidOperationException ("Unexpected string conversion result.");
		if (nestedList.Count != Count || JavaListNestedListIndexer () != Count)
			throw new InvalidOperationException ("Unexpected nested list conversion result.");
		JavaCollectionFloatCopyToObjectArray ();
		if (!destination.SequenceEqual (floats.Select (v => (object) v)))
			throw new InvalidOperationException ("Unexpected JavaCollection.CopyTo () result.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		floatDictionary.Dispose ();
		floatIterable.Dispose ();
		floatCollection.Dispose ();
		nestedList.Dispose ();
		stringList.Dispose ();
		floatList.Dispose ();
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float JavaListFloatIndexer ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++)
			sum += (float) (floatList [i] ?? 0f);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaListStringIndexer ()
	{
		int length = 0;
		for (int i = 0; i < Count; i++)
			length += ((string?) stringList [i])?.Length ?? 0;
		return length;
	}

	// Includes creating and disposing a JavaList wrapper per element.
	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaListNestedListIndexer ()
	{
		int count = 0;
		for (int i = 0; i < Count; i++) {
			using var element = (JavaList?) nestedList [i];
			if (element != null)
				count++;
		}
		return count;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float JavaDictionaryFloatIndexer ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++)
			sum += (float) (floatDictionary [strings [i]] ?? 0f);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float IIterableFloatToEnumerable ()
	{
		float sum = 0;
		foreach (var value in floatIterable.ToEnumerable ())
			sum += (float) (value ?? 0f);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void JavaCollectionFloatCopyToObjectArray () => floatCollection.CopyTo (destination, 0);
}
