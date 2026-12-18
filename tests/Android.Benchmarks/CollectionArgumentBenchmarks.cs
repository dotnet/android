using Android.App;
using Android.Runtime;
using Android.Util;
using Android.Widget;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Passes managed arguments to Java through the handwritten collection and adapter wrappers.
// String arguments keep the managed -> Java conversion itself allocation-free, so allocations
// measure the per-call argument plumbing. Each benchmark makes one call; adds and puts replace
// existing entries, and the array benchmarks convert a Count-element array per call.
[MemoryDiagnoser]
public class CollectionArgumentBenchmarks
{
	const int Count = 100;
	const int Index = 42;

	readonly string [] values = Enumerable.Range (0, Count).Select (i => i.ToString ()).ToArray ();
	readonly JavaDictionary<string, string> dictionary = new ();
	readonly JavaSet<string> set;
	readonly JavaCollection<string> collection;
	readonly SparseArray<string> sparseArray = new (Count);
	readonly ArrayAdapter<string> arrayAdapter;
	readonly IntPtr objectArray;

	public CollectionArgumentBenchmarks ()
	{
		for (int i = 0; i < Count; i++) {
			dictionary.Add (values [i], values [i]);
			sparseArray.Put (i, values [i]);
		}
		set = new JavaSet<string> (values);
		// HashSet-backed, so contains () is O(1) on the Java side.
		collection = new JavaCollection<string> (set.Handle, JniHandleOwnership.DoNotTransfer);
		arrayAdapter = new ArrayAdapter<string> (Application.Context, global::Android.Resource.Layout.SimpleListItem1, values);
		var lref = JNIEnv.NewObjectArray (values);
		objectArray = JNIEnv.NewGlobalRef (lref);
		JNIEnv.DeleteLocalRef (lref);
	}

	[GlobalSetup]
	public void Setup ()
	{
		if (!JavaDictionaryIndexerGet () || !JavaDictionaryContainsKey () || !JavaSetContains () || !JavaCollectionContains () ||
				!SparseArrayGetWithDefault () || !ArrayAdapterGetItem () || ArrayAdapterGetPosition () != Index)
			throw new InvalidOperationException ("Unexpected collection result.");
		JavaDictionaryIndexerSet ();
		JavaSetAdd ();
		SparseArrayPut ();
		JNIEnvCopyObjectArray ();
		if (dictionary.Count != Count || set.Count != Count || sparseArray.Size () != Count)
			throw new InvalidOperationException ("Unexpected collection size.");
		var copied = JNIEnv.GetArray<string> (objectArray);
		if (copied == null || !copied.SequenceEqual (values))
			throw new InvalidOperationException ("Unexpected JNIEnv.CopyObjectArray () result.");
		var created = JNIEnv.NewObjectArray (values);
		try {
			if (JNIEnv.GetArray<string> (created)?.SequenceEqual (values) != true)
				throw new InvalidOperationException ("Unexpected JNIEnv.NewObjectArray () result.");
		} finally {
			JNIEnv.DeleteLocalRef (created);
		}
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		arrayAdapter.Dispose ();
		sparseArray.Dispose ();
		collection.Dispose ();
		set.Dispose ();
		dictionary.Dispose ();
		JNIEnv.DeleteGlobalRef (objectArray);
	}

	// containsKey () + get ()
	[Benchmark]
	public bool JavaDictionaryIndexerGet () => dictionary [values [Index]] != null;

	// put ()
	[Benchmark]
	public void JavaDictionaryIndexerSet () => dictionary [values [Index]] = values [Index];

	[Benchmark]
	public bool JavaDictionaryContainsKey () => dictionary.ContainsKey (values [Index]);

	[Benchmark]
	public void JavaSetAdd () => set.Add (values [Index]);

	[Benchmark]
	public bool JavaSetContains () => set.Contains (values [Index]);

	[Benchmark]
	public bool JavaCollectionContains () => collection.Contains (values [Index]);

	[Benchmark]
	public void SparseArrayPut () => sparseArray.Put (Index, values [Index]);

	[Benchmark]
	public bool SparseArrayGetWithDefault () => sparseArray.Get (Index, "missing") != "missing";

	[Benchmark]
	public bool ArrayAdapterGetItem () => arrayAdapter.GetItem (Index) != null;

	// getPosition () is a linear indexOf () on the Java side.
	[Benchmark]
	public int ArrayAdapterGetPosition () => arrayAdapter.GetPosition (values [Index]);

	// string[Count] -> existing java.lang.String[Count].
	[Benchmark]
	public void JNIEnvCopyObjectArray () => JNIEnv.CopyObjectArray (values, objectArray);

	// string[Count] -> new java.lang.String[Count]; includes the array class lookup and allocation.
	[Benchmark]
	public void JNIEnvNewObjectArray ()
	{
		var lref = JNIEnv.NewObjectArray (values);
		JNIEnv.DeleteLocalRef (lref);
	}
}
