using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Reads java.lang.Float boxes as float: the JavaConvert path behind JavaList<T>, JavaDictionary<K, V>,
// JavaCollection<T>, and JNIEnv.CopyObjectArray<T> for primitive element types.
[MemoryDiagnoser]
public class JavaConvertBenchmarks
{
	const int Count = 100;

	readonly JavaList<float> list = new ();
	readonly float [] destination = new float [Count];
	IntPtr boxedArray, primitiveArray;
	int index;

	[GlobalSetup]
	public void Setup ()
	{
		var values = Enumerable.Range (0, Count).Select (i => i + 0.5f).ToArray ();
		foreach (var value in values)
			list.Add (value);
		boxedArray = ToGlobalRef (JNIEnv.NewObjectArray (values));
		primitiveArray = ToGlobalRef (JNIEnv.NewArray (values));
		if (JNIEnv.GetClassNameFromInstance (boxedArray) != "[Ljava/lang/Float;")
			throw new InvalidOperationException ("Expected a java.lang.Float[].");

		BoxedArrayCopy ();
		if (list [Count - 1] != Count - 0.5f || !destination.SequenceEqual (values))
			throw new InvalidOperationException ("Unexpected conversion result.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		list.Dispose ();
		JNIEnv.DeleteGlobalRef (boxedArray);
		JNIEnv.DeleteGlobalRef (primitiveArray);
	}

	// One java.lang.Float element.
	[Benchmark]
	public float JavaListIndexer () => list [index++ % Count];

	// java.lang.Float[100] -> float[100].
	[Benchmark]
	public void BoxedArrayCopy () => JNIEnv.CopyObjectArray (boxedArray, destination);

	// Reference: float[100] -> float[100], which never boxes.
	[Benchmark]
	public void PrimitiveArrayCopy () => JNIEnv.CopyArray (primitiveArray, destination);

	static IntPtr ToGlobalRef (IntPtr localRef)
	{
		var globalRef = JNIEnv.NewGlobalRef (localRef);
		JNIEnv.DeleteLocalRef (localRef);
		return globalRef;
	}
}
