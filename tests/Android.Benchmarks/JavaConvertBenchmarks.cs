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
	readonly float [] floatDestination = new float [Count];
	JavaCollection<int>? collection;
	IntPtr integerArray, floatArray, primitiveIntArray;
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
		var intValues = Enumerable.Range (1000, Count).ToArray ();
		integerArray = ToGlobal (JNIEnv.NewObjectArray (intValues));
		floatArray = ToGlobal (JNIEnv.NewObjectArray (Enumerable.Range (0, Count).Select (i => i + 0.5f).ToArray ()));
		primitiveIntArray = ToGlobal (JNIEnv.NewArray (intValues));
		if (JNIEnv.GetClassNameFromInstance (integerArray) != "[Ljava/lang/Integer;")
			throw new InvalidOperationException ("Expected java.lang.Integer[].");

		CollectionOfIntCopyTo ();
		IntegerArrayCopyObjectArray ();
		FloatArrayCopyObjectArray ();
		if (ints [1] != 1001 || floats [1] != 1.5f || destination [1] != 1001 || floatDestination [1] != 1.5f)
			throw new InvalidOperationException ("Unexpected list contents.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		ints.Dispose ();
		floats.Dispose ();
		collection?.Dispose ();
		JNIEnv.DeleteGlobalRef (integerArray);
		JNIEnv.DeleteGlobalRef (floatArray);
		JNIEnv.DeleteGlobalRef (primitiveIntArray);
	}

	static IntPtr ToGlobal (IntPtr local)
	{
		var global = JNIEnv.NewGlobalRef (local);
		JNIEnv.DeleteLocalRef (local);
		return global;
	}

	[Benchmark]
	public int JavaListOfInt () => ints [index++ & (Count - 1)];

	[Benchmark]
	public float JavaListOfFloat () => floats [index++ & (Count - 1)];

	// Reported per element.
	[Benchmark (OperationsPerInvoke = Count)]
	public void CollectionOfIntCopyTo () => collection?.CopyTo (destination, 0);

	// java.lang.Integer[] -> int[] through FromJniHandle<int>. Reported per element.
	[Benchmark (OperationsPerInvoke = Count)]
	public void IntegerArrayCopyObjectArray () => JNIEnv.CopyObjectArray (integerArray, destination);

	// java.lang.Float[] -> float[] through FromJniHandle<float>. Reported per element.
	[Benchmark (OperationsPerInvoke = Count)]
	public void FloatArrayCopyObjectArray () => JNIEnv.CopyObjectArray (floatArray, floatDestination);

	// Reference: primitive int[] copy, which never uses the boxed converters. Reported per element.
	[Benchmark (OperationsPerInvoke = Count)]
	public void PrimitiveIntArrayCopy () => JNIEnv.CopyArray (primitiveIntArray, destination);
}

[MemoryDiagnoser]
[WarmupCount (20)]
[IterationCount (20)]
public class FloatArray100Benchmarks
{
	const int Count = 100;

	readonly float [] destination = new float [Count];
	IntPtr boxedArray, primitiveArray;

	[GlobalSetup]
	public void Setup ()
	{
		var values = Enumerable.Range (0, Count).Select (i => i + 0.5f).ToArray ();
		boxedArray = ToGlobal (JNIEnv.NewObjectArray (values));
		primitiveArray = ToGlobal (JNIEnv.NewArray (values));
		if (JNIEnv.GetClassNameFromInstance (boxedArray) != "[Ljava/lang/Float;")
			throw new InvalidOperationException ("Expected java.lang.Float[].");
		BoxedFloatArray ();
		if (destination [99] != 99.5f)
			throw new InvalidOperationException ("Unexpected array contents.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		JNIEnv.DeleteGlobalRef (boxedArray);
		JNIEnv.DeleteGlobalRef (primitiveArray);
	}

	static IntPtr ToGlobal (IntPtr local)
	{
		var global = JNIEnv.NewGlobalRef (local);
		JNIEnv.DeleteLocalRef (local);
		return global;
	}

	// java.lang.Float[100] -> float[100], whole array per operation.
	[Benchmark (Baseline = true)]
	public void BoxedFloatArray () => JNIEnv.CopyObjectArray (boxedArray, destination);

	// Reference: primitive float[100] -> float[100].
	[Benchmark]
	public void PrimitiveFloatArray () => JNIEnv.CopyArray (primitiveArray, destination);
}

// Breaks the per-element cost of JNIEnv.CopyObjectArray<float> into stages.
[MemoryDiagnoser]
[WarmupCount (20)]
[IterationCount (20)]
public class FloatArrayStageBenchmarks
{
	const int Count = 100;

	readonly float [] destination = new float [Count];
	IntPtr boxedArray;

	[GlobalSetup]
	public void Setup ()
	{
		var local = JNIEnv.NewObjectArray (Enumerable.Range (0, Count).Select (i => i + 0.5f).ToArray ());
		boxedArray = JNIEnv.NewGlobalRef (local);
		JNIEnv.DeleteLocalRef (local);
		if (TryGetFloatValue () != Enumerable.Range (0, Count).Sum (i => i + 0.5f))
			throw new InvalidOperationException ("Unexpected array contents.");
	}

	[GlobalCleanup]
	public void Cleanup () => JNIEnv.DeleteGlobalRef (boxedArray);

	[Benchmark (OperationsPerInvoke = Count)]
	public void ElementOnly ()
	{
		for (int i = 0; i < Count; i++)
			JNIEnv.DeleteLocalRef (JNIEnv.GetObjectArrayElement (boxedArray, i));
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float TryGetFloatValue ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++) {
			var element = JNIEnv.GetObjectArrayElement (boxedArray, i);
			float value;
			bool ok;
			unsafe {
				ok = Java.Interop.JniBoxedValue.TryGetFloatValue (new Java.Interop.JniObjectReference (element), out value);
			}
			if (ok)
				sum += value;
			JNIEnv.DeleteLocalRef (element);
		}
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int PeekPeer ()
	{
		int found = 0;
		for (int i = 0; i < Count; i++) {
			var element = JNIEnv.GetObjectArrayElement (boxedArray, i);
			if (Java.Interop.JniEnvironment.Runtime.ValueManager.PeekPeer (new Java.Interop.JniObjectReference (element)) != null)
				found++;
			JNIEnv.DeleteLocalRef (element);
		}
		return found;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void CopyObjectArray () => JNIEnv.CopyObjectArray (boxedArray, destination);
}
