using Android.App;
using Android.Runtime;
using Android.Util;
using Android.Widget;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Passes managed arguments to Java through the handwritten collection and adapter wrappers.
// String arguments keep the managed -> Java conversion itself allocation-free, so allocations
// measure the per-call argument plumbing. Each benchmark makes Count calls and reports per call.
[MemoryDiagnoser]
public class CollectionArgumentBenchmarks
{
	const int Count = 100;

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
		if (JavaDictionaryIndexerGet () != Count || JavaDictionaryContainsKey () != Count ||
				JavaSetContains () != Count || JavaCollectionContains () != Count ||
				SparseArrayGetWithDefault () != Count || ArrayAdapterGetItem () != Count ||
				ArrayAdapterGetPosition () != (Count - 1) * Count / 2)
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
	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaDictionaryIndexerGet ()
	{
		int found = 0;
		for (int i = 0; i < Count; i++)
			if (dictionary [values [i]] != null)
				found++;
		return found;
	}

	// put ()
	[Benchmark (OperationsPerInvoke = Count)]
	public void JavaDictionaryIndexerSet ()
	{
		for (int i = 0; i < Count; i++)
			dictionary [values [i]] = values [i];
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaDictionaryContainsKey ()
	{
		int found = 0;
		for (int i = 0; i < Count; i++)
			if (dictionary.ContainsKey (values [i]))
				found++;
		return found;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void JavaSetAdd ()
	{
		for (int i = 0; i < Count; i++)
			set.Add (values [i]);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaSetContains ()
	{
		int found = 0;
		for (int i = 0; i < Count; i++)
			if (set.Contains (values [i]))
				found++;
		return found;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaCollectionContains ()
	{
		int found = 0;
		for (int i = 0; i < Count; i++)
			if (collection.Contains (values [i]))
				found++;
		return found;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void SparseArrayPut ()
	{
		for (int i = 0; i < Count; i++)
			sparseArray.Put (i, values [i]);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int SparseArrayGetWithDefault ()
	{
		int found = 0;
		for (int i = 0; i < Count; i++)
			if (sparseArray.Get (i, "missing") != "missing")
				found++;
		return found;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int ArrayAdapterGetItem ()
	{
		int found = 0;
		for (int i = 0; i < Count; i++)
			if (arrayAdapter.GetItem (i) != null)
				found++;
		return found;
	}

	// getPosition () is a linear indexOf () on the Java side.
	[Benchmark (OperationsPerInvoke = Count)]
	public int ArrayAdapterGetPosition ()
	{
		int sum = 0;
		for (int i = 0; i < Count; i++)
			sum += arrayAdapter.GetPosition (values [i]);
		return sum;
	}

	// string[] -> existing java.lang.String[], per element.
	[Benchmark (OperationsPerInvoke = Count)]
	public void JNIEnvCopyObjectArray () => JNIEnv.CopyObjectArray (values, objectArray);

	// string[] -> new java.lang.String[], per element; includes the array class lookup and allocation.
	[Benchmark (OperationsPerInvoke = Count)]
	public void JNIEnvNewObjectArray ()
	{
		var lref = JNIEnv.NewObjectArray (values);
		JNIEnv.DeleteLocalRef (lref);
	}
}
