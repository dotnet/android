using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Untyped conversions pick a converter from the Java element's class: java.lang boxes and String
// become primitives and strings, and Map/List/Collection become JavaDictionary/JavaList/JavaCollection.
// Each benchmark makes one call; the enumeration and copy cover all Count elements per call.
[MemoryDiagnoser]
public class JavaConvertUntypedBenchmarks
{
	const int Count = 100;
	const int Index = 42;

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
		if (JavaListFloatIndexer () != floats [Index] || JavaDictionaryFloatIndexer () != floats [Index] || IIterableFloatToEnumerable () != floats.Sum ())
			throw new InvalidOperationException ("Unexpected float conversion result.");
		if (JavaListStringIndexer () != strings [Index].Length)
			throw new InvalidOperationException ("Unexpected string conversion result.");
		if (nestedList.Count != Count || !JavaListNestedListIndexer ())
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

	[Benchmark]
	public float JavaListFloatIndexer () => (float) (floatList [Index] ?? 0f);

	[Benchmark]
	public int JavaListStringIndexer () => ((string?) stringList [Index])?.Length ?? 0;

	// Includes creating and disposing the JavaList wrapper.
	[Benchmark]
	public bool JavaListNestedListIndexer ()
	{
		using var element = (JavaList?) nestedList [Index];
		return element != null;
	}

	[Benchmark]
	public float JavaDictionaryFloatIndexer () => (float) (floatDictionary [strings [Index]] ?? 0f);

	// Enumerates all Count elements.
	[Benchmark]
	public float IIterableFloatToEnumerable ()
	{
		float sum = 0;
		foreach (var value in floatIterable.ToEnumerable ())
			sum += (float) (value ?? 0f);
		return sum;
	}

	// Copies all Count elements.
	[Benchmark]
	public void JavaCollectionFloatCopyToObjectArray () => floatCollection.CopyTo (destination, 0);
}
