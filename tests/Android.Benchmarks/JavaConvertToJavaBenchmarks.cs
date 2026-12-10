using Android.Runtime;
using Android.Util;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Writes primitives into Java collections and arrays, which boxes each value as a java.lang.Integer/Float.
// Each benchmark converts Count values and reports per element.
[MemoryDiagnoser]
public class JavaConvertToJavaBenchmarks
{
	const int Count = 100;

	readonly int [] ints = Enumerable.Range (0, Count).ToArray ();
	readonly float [] floats = Enumerable.Range (0, Count).Select (i => i + 0.5f).ToArray ();
	readonly object [] boxedFloats;
	readonly string [] keys = Enumerable.Range (0, Count).Select (i => i.ToString ()).ToArray ();

	readonly JavaList<int> intList = new ();
	readonly JavaList<float> floatList;
	readonly JavaList untypedList;
	readonly JavaDictionary<string, int> dictionary = new ();
	readonly SparseArray<float> sparseArray = new (Count);
	readonly IntPtr floatArray;

	public JavaConvertToJavaBenchmarks ()
	{
		boxedFloats = floats.Select (f => (object) f).ToArray ();
		floatList = new JavaList<float> (floats);
		untypedList = new JavaList (floatList.Handle, JniHandleOwnership.DoNotTransfer);
		var lref = JNIEnv.NewObjectArray (floats);
		floatArray = JNIEnv.NewGlobalRef (lref);
		JNIEnv.DeleteLocalRef (lref);
	}

	[GlobalSetup]
	public void Setup ()
	{
		JavaListOfIntAdd ();
		if (!intList.SequenceEqual (ints))
			throw new InvalidOperationException ("Unexpected JavaList<int>.Add () result.");

		JavaListOfFloatIndexerSet ();
		if (!floatList.SequenceEqual (floats))
			throw new InvalidOperationException ("Unexpected JavaList<float> indexer result.");

		JavaListUntypedIndexerSet ();
		if (!floatList.SequenceEqual (floats))
			throw new InvalidOperationException ("Unexpected JavaList indexer result.");

		JavaDictionaryPut ();
		for (int i = 0; i < Count; i++) {
			if (dictionary [keys [i]] != ints [i])
				throw new InvalidOperationException ("Unexpected JavaDictionary<string, int> indexer result.");
		}

		SparseArrayPut ();
		for (int i = 0; i < Count; i++) {
			if (sparseArray.Get (i) != floats [i])
				throw new InvalidOperationException ("Unexpected SparseArray<float>.Put () result.");
		}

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

	// Includes one List.clear () per Count adds.
	[Benchmark (OperationsPerInvoke = Count)]
	public void JavaListOfIntAdd ()
	{
		intList.Clear ();
		for (int i = 0; i < Count; i++)
			intList.Add (ints [i]);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void JavaListOfFloatIndexerSet ()
	{
		for (int i = 0; i < Count; i++)
			floatList [i] = floats [i];
	}

	// Already-boxed values take JavaConvert's object-typed path.
	[Benchmark (OperationsPerInvoke = Count)]
	public void JavaListUntypedIndexerSet ()
	{
		for (int i = 0; i < Count; i++)
			untypedList [i] = boxedFloats [i];
	}

	// Also converts each string key.
	[Benchmark (OperationsPerInvoke = Count)]
	public void JavaDictionaryPut ()
	{
		for (int i = 0; i < Count; i++)
			dictionary [keys [i]] = ints [i];
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void SparseArrayPut ()
	{
		for (int i = 0; i < Count; i++)
			sparseArray.Put (i, floats [i]);
	}

	// float[] -> existing java.lang.Float[].
	[Benchmark (OperationsPerInvoke = Count)]
	public void CopyObjectArray () => JNIEnv.CopyObjectArray (floats, floatArray);

	// int[] -> new java.lang.Integer[].
	[Benchmark (OperationsPerInvoke = Count)]
	public void NewObjectArray () => JNIEnv.DeleteLocalRef (JNIEnv.NewObjectArray (ints));
}
