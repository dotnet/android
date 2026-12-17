using Android.Runtime;
using Android.Util;
using BenchmarkDotNet.Attributes;
using Xamarin.Android.Benchmarks.Diagnosers;

namespace Xamarin.Android.Benchmarks;

// Writes primitives into Java collections and arrays, which boxes each value as a java.lang.Integer/Float.
// Each benchmark makes one call; the array benchmarks convert a Count-element array per call.
[MemoryDiagnoser]
[InvocationCount (OperationsPerIteration)]
public class JavaConvertToJavaBenchmarks
{
	const int Count = 100;
	const int Index = 42;
	// JavaListOfIntAdd appends once per invocation until the iteration cleanup clears the list.
	const int OperationsPerIteration = 4096;

	readonly int [] ints = Enumerable.Range (0, Count).ToArray ();
	readonly float [] floats = Enumerable.Range (0, Count).Select (i => i + 0.5f).ToArray ();
	readonly object boxedFloat;
	readonly string key = Index.ToString ();

	readonly JavaList<int> intList = new ();
	readonly JavaList<float> floatList;
	readonly JavaList untypedList;
	readonly JavaDictionary<string, int> dictionary = new ();
	readonly SparseArray<float> sparseArray = new (Count);
	readonly IntPtr floatArray;

	public JavaConvertToJavaBenchmarks ()
	{
		boxedFloat = floats [Index];
		floatList = new JavaList<float> (floats);
		untypedList = new JavaList (floatList.Handle, JniHandleOwnership.DoNotTransfer);
		dictionary.Add (key, 0);
		var lref = JNIEnv.NewObjectArray (floats);
		floatArray = JNIEnv.NewGlobalRef (lref);
		JNIEnv.DeleteLocalRef (lref);
	}

	[GlobalSetup]
	public void Setup ()
	{
		JavaListOfIntAdd ();
		if (intList.Count != 1 || intList [0] != ints [Index])
			throw new InvalidOperationException ("Unexpected JavaList<int>.Add () result.");
		CleanupIntList ();

		floatList [Index] = 0;
		JavaListOfFloatIndexerSet ();
		if (floatList [Index] != floats [Index])
			throw new InvalidOperationException ("Unexpected JavaList<float> indexer result.");

		floatList [Index] = 0;
		JavaListUntypedIndexerSet ();
		if (floatList [Index] != floats [Index])
			throw new InvalidOperationException ("Unexpected JavaList indexer result.");

		JavaDictionaryPut ();
		if (dictionary.Count != 1 || dictionary [key] != ints [Index])
			throw new InvalidOperationException ("Unexpected JavaDictionary<string, int> indexer result.");

		SparseArrayPut ();
		if (sparseArray.Size () != 1 || sparseArray.Get (Index) != floats [Index])
			throw new InvalidOperationException ("Unexpected SparseArray<float>.Put () result.");

		CopyObjectArray ();
		var copiedFloats = new float [Count];
		JNIEnv.CopyObjectArray (floatArray, copiedFloats);
		if (JNIEnv.GetClassNameFromInstance (floatArray) != "[Ljava/lang/Float;" || !copiedFloats.SequenceEqual (floats))
			throw new InvalidOperationException ("Unexpected JNIEnv.CopyObjectArray () result.");

		var array = JNIEnv.NewObjectArray (ints);
		try {
			var copiedInts = new int [Count];
			JNIEnv.CopyObjectArray (array, copiedInts);
			if (JNIEnv.GetClassNameFromInstance (array) != "[Ljava/lang/Integer;" || !copiedInts.SequenceEqual (ints))
				throw new InvalidOperationException ("Unexpected JNIEnv.NewObjectArray () result.");
		} finally {
			JNIEnv.DeleteLocalRef (array);
		}
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		sparseArray.Dispose ();
		dictionary.Dispose ();
		untypedList.Dispose ();
		floatList.Dispose ();
		intList.Dispose ();
		JNIEnv.DeleteGlobalRef (floatArray);
	}

	[IterationCleanup (Target = nameof (JavaListOfIntAdd))]
	public void CleanupIntList ()
	{
		using var _ = AndroidMemoryDiagnoser.ExcludeFromCounts ();
		intList.Clear ();
	}

	[Benchmark]
	public void JavaListOfIntAdd () => intList.Add (ints [Index]);

	[Benchmark]
	public void JavaListOfFloatIndexerSet () => floatList [Index] = floats [Index];

	// An already-boxed value takes JavaConvert's object-typed path.
	[Benchmark]
	public void JavaListUntypedIndexerSet () => untypedList [Index] = boxedFloat;

	// Replaces an existing entry; also converts the string key.
	[Benchmark]
	public void JavaDictionaryPut () => dictionary [key] = ints [Index];

	[Benchmark]
	public void SparseArrayPut () => sparseArray.Put (Index, floats [Index]);

	// float[Count] -> existing java.lang.Float[Count].
	[Benchmark]
	public void CopyObjectArray () => JNIEnv.CopyObjectArray (floats, floatArray);

	// int[Count] -> new java.lang.Integer[Count].
	[Benchmark]
	public void NewObjectArray () => JNIEnv.DeleteLocalRef (JNIEnv.NewObjectArray (ints));
}
