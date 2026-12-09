using Android.App;
using Android.OS;
using Android.Runtime;
using Android.Util;
using Android.Widget;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Reads java.lang.Float boxes as float through every JavaConvert caller that converts primitive elements.
// Each benchmark converts Count values and reports per element.
[MemoryDiagnoser]
public class JavaConvertBenchmarks
{
	const int Count = 100;

	readonly float [] values = Enumerable.Range (0, Count).Select (i => i + 0.5f).ToArray ();
	readonly float [] destination = new float [Count];
	readonly string [] keys = Enumerable.Range (0, Count).Select (i => i.ToString ()).ToArray ();
	readonly Type [] floatTypes = Enumerable.Repeat (typeof (float), Count).ToArray ();

	readonly JavaList<float> list;
	readonly JavaList<float?> nullableList;
	readonly JavaList untypedList;
	readonly JavaCollection<float> collection;
	readonly JavaSet<float> set;
	readonly Java.Lang.IIterable iterable;
	readonly JavaDictionary<string, float> dictionary = new ();
	readonly SparseArray<float> sparseArray = new (Count);
	readonly ArrayAdapter<float> arrayAdapter;
	readonly FloatTask task = new ();
	readonly IntPtr boxedArray, primitiveArray;

	public JavaConvertBenchmarks ()
	{
		list = new JavaList<float> (values);
		nullableList = new JavaList<float?> (list.Handle, JniHandleOwnership.DoNotTransfer);
		untypedList = new JavaList (list.Handle, JniHandleOwnership.DoNotTransfer);
		collection = new JavaCollection<float> (list.Handle, JniHandleOwnership.DoNotTransfer);
		set = new JavaSet<float> (values);
		iterable = list.JavaCast<Java.Lang.IIterable> ();
		for (int i = 0; i < Count; i++) {
			dictionary.Add (keys [i], values [i]);
			sparseArray.Put (i, values [i]);
		}
		arrayAdapter = new ArrayAdapter<float> (Application.Context, global::Android.Resource.Layout.SimpleListItem1, values);
#pragma warning disable CA1422 // AsyncTask is obsolete since API 30, but its GetResult () still converts through JavaConvert.
		task.Execute ();
#pragma warning restore CA1422
		boxedArray = ToGlobalRef (JNIEnv.NewObjectArray (values));
		primitiveArray = ToGlobalRef (JNIEnv.NewArray (values));
	}

	[GlobalSetup]
	public void Setup ()
	{
		if (JNIEnv.GetClassNameFromInstance (boxedArray) != "[Ljava/lang/Float;")
			throw new InvalidOperationException ("Expected a java.lang.Float[].");

		var expected = values.Sum ();
		if (JavaListIndexer () != expected || JavaListOfNullableIndexer () != expected || JavaListUntypedIndexer () != expected ||
				JavaSetEnumerator () != expected || IIterableToEnumerable () != expected || JavaDictionaryIndexer () != expected ||
				SparseArrayGet () != expected || ArrayAdapterGetItem () != expected || AsyncTaskGetResult () != Count * FloatTask.Result)
			throw new InvalidOperationException ("Unexpected conversion result.");
		JavaCollectionCopyTo ();
		if (!destination.SequenceEqual (values))
			throw new InvalidOperationException ("Unexpected JavaCollection<float>.CopyTo () result.");
		BoxedArrayCopy ();
		if (!destination.SequenceEqual (values) || BoxedArrayGetNullableArray ()?.SequenceEqual (values.Select (v => (float?) v)) != true ||
				BoxedArrayGetUntypedNullableArray ()?.Cast<float?> ().SequenceEqual (values.Select (v => (float?) v)) != true ||
				BoxedArrayGetObjectArray ()?.SequenceEqual (values.Cast<object?> ()) != true)
			throw new InvalidOperationException ("Unexpected array conversion result.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		arrayAdapter.Dispose ();
		task.Dispose ();
		sparseArray.Dispose ();
		dictionary.Dispose ();
		iterable.Dispose ();
		set.Dispose ();
		collection.Dispose ();
		untypedList.Dispose ();
		nullableList.Dispose ();
		list.Dispose ();
		JNIEnv.DeleteGlobalRef (boxedArray);
		JNIEnv.DeleteGlobalRef (primitiveArray);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float JavaListIndexer ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++)
			sum += list [i];
		return sum;
	}

	// Nullable<T> uses JavaConvert's object-returning converter table.
	[Benchmark (OperationsPerInvoke = Count)]
	public float JavaListOfNullableIndexer ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++)
			sum += nullableList [i] ?? 0;
		return sum;
	}

	// Untyped conversions map java.lang.Float to float through the converter table, and return it boxed.
	[Benchmark (OperationsPerInvoke = Count)]
	public float JavaListUntypedIndexer ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++)
			sum += (float) (untypedList [i] ?? 0f);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void JavaCollectionCopyTo () => collection.CopyTo (destination, 0);

	[Benchmark (OperationsPerInvoke = Count)]
	public float JavaSetEnumerator ()
	{
		float sum = 0;
		foreach (var value in set)
			sum += value;
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float IIterableToEnumerable ()
	{
		float sum = 0;
		foreach (var value in iterable.ToEnumerable<float> ())
			sum += value;
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float JavaDictionaryIndexer ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++)
			sum += dictionary [keys [i]];
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float SparseArrayGet ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++)
			sum += sparseArray.Get (i);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float ArrayAdapterGetItem ()
	{
		float sum = 0;
		for (int i = 0; i < Count; i++)
			sum += arrayAdapter.GetItem (i);
		return sum;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public float AsyncTaskGetResult ()
	{
		float sum = 0;
#pragma warning disable CA1422 // AsyncTask is obsolete since API 30, but its GetResult () still converts through JavaConvert.
		for (int i = 0; i < Count; i++)
			sum += task.GetResult ();
#pragma warning restore CA1422
		return sum;
	}

	// java.lang.Float[] -> float[].
	[Benchmark (OperationsPerInvoke = Count)]
	public void BoxedArrayCopy () => JNIEnv.CopyObjectArray (boxedArray, destination);

	// java.lang.Float[] -> new float?[], through the nullable converter; also allocates the result array.
	[Benchmark (OperationsPerInvoke = Count)]
	public float? []? BoxedArrayGetNullableArray () => JNIEnv.GetArray<float?> (boxedArray);

	// java.lang.Float[] -> float?[] selected by a runtime Type, through JavaConvert's untyped nullable converter.
	[Benchmark (OperationsPerInvoke = Count)]
	public Array? BoxedArrayGetUntypedNullableArray () => JNIEnv.GetArray (boxedArray, JniHandleOwnership.DoNotTransfer, typeof (float?));

	// java.lang.Float[] -> object?[] of boxed floats, with a float element type per index.
	[Benchmark (OperationsPerInvoke = Count)]
	public object? []? BoxedArrayGetObjectArray () => JNIEnv.GetObjectArray (boxedArray, floatTypes);

	// Reference: float[] -> float[], which never boxes.
	[Benchmark (OperationsPerInvoke = Count)]
	public void PrimitiveArrayCopy () => JNIEnv.CopyArray (primitiveArray, destination);

	static IntPtr ToGlobalRef (IntPtr localRef)
	{
		var globalRef = JNIEnv.NewGlobalRef (localRef);
		JNIEnv.DeleteLocalRef (localRef);
		return globalRef;
	}

	public sealed class FloatTask : AsyncTask<Java.Lang.Object, Java.Lang.Object, float>
	{
		public const float Result = 0.5f;

		protected override float RunInBackground (params Java.Lang.Object [] @params) => Result;
	}
}
