using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Reads java.lang.String elements as string through the JavaConvert callers that convert string elements.
// Each benchmark makes one call; enumerations cover all elements per call.
[MemoryDiagnoser]
public class JavaConvertStringBenchmarks
{
	const int Count = 100;
	const int HeaderCount = 20;
	const int Index = 42;

	readonly string [] values = Enumerable.Range (0, Count).Select (i => "value" + i).ToArray ();
	readonly string [] keys = Enumerable.Range (0, Count).Select (i => "key" + i).ToArray ();
	readonly int expectedLength;

	readonly JavaList<string> list;
	readonly JavaList untypedList;
	readonly JavaList<string> charSequenceList;
	readonly JavaSet<string> set;
	readonly JavaDictionary<string, string> dictionary = new ();
	readonly JavaDictionary<string, IList<string>> headerMap = new ();
	readonly IDictionary<string, IList<string>> headers;
	readonly IntPtr stringRef;

	public JavaConvertStringBenchmarks ()
	{
		expectedLength = values.Sum (v => v.Length);

		list = new JavaList<string> (values);
		// A fresh wrapper over the same java.util.ArrayList, so its elements are read without interned peers.
		untypedList = new JavaList (list.Handle, JniHandleOwnership.DoNotTransfer);
		set = new JavaSet<string> (values);
		for (int i = 0; i < Count; i++)
			dictionary.Add (keys [i], values [i]);

		// Non-String elements in a string list convert through toString ().
		using (var builders = new JavaList ()) {
			foreach (var v in values) {
				using var builder = new Java.Lang.StringBuilder (v);
				builders.Add (builder);
			}
			charSequenceList = new JavaList<string> (builders.Handle, JniHandleOwnership.DoNotTransfer);
		}

		// The shape of HttpURLConnection.getHeaderFields (): Map<String, List<String>>, read as in AndroidMessageHandler.CopyHeaders ().
		for (int i = 0; i < HeaderCount; i++) {
			using var headerValues = new JavaList<string> (new [] { values [i] });
			headerMap.Add (keys [i], headerValues);
		}
		headers = JavaDictionary<string, IList<string>>.FromJniHandle (headerMap.Handle, JniHandleOwnership.DoNotTransfer)
			?? throw new InvalidOperationException ("Expected a header map.");

		var local = JNIEnv.NewString (values [0]);
		stringRef = JNIEnv.NewGlobalRef (local);
		JNIEnv.DeleteLocalRef (local);
	}

	[GlobalSetup]
	public void Setup ()
	{
		int expected = values [Index].Length;
		if (JavaListIndexer () != expected || JavaListUntypedIndexer () != expected ||
				JavaListOfCharSequenceIndexer () != expected || JavaSetEnumerator () != expectedLength ||
				JavaDictionaryIndexer () != expected || JavaDictionaryEnumerator () != expectedLength ||
				HeaderFieldsCopy () != values.Take (HeaderCount).Sum (v => v.Length) ||
				JNIEnvGetString () != values [0].Length || !JNIEnvIsInstanceOfString ())
			throw new InvalidOperationException ("Unexpected conversion result.");
		if (list [1] != values [1] || charSequenceList [1] != values [1] || dictionary [keys [1]] != values [1])
			throw new InvalidOperationException ("Unexpected string value.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		if (headers is IDisposable d)
			d.Dispose ();
		headerMap.Dispose ();
		dictionary.Dispose ();
		set.Dispose ();
		charSequenceList.Dispose ();
		untypedList.Dispose ();
		list.Dispose ();
		JNIEnv.DeleteGlobalRef (stringRef);
	}

	[Benchmark]
	public int JavaListIndexer () => list [Index]?.Length ?? 0;

	// Untyped conversions map java.lang.String to string through the converter table.
	[Benchmark]
	public int JavaListUntypedIndexer () => ((string?) untypedList [Index])?.Length ?? 0;

	// A java.lang.StringBuilder element read as string.
	[Benchmark]
	public int JavaListOfCharSequenceIndexer () => charSequenceList [Index]?.Length ?? 0;

	// Enumerates all Count elements.
	[Benchmark]
	public int JavaSetEnumerator ()
	{
		int length = 0;
		foreach (var value in set)
			length += value?.Length ?? 0;
		return length;
	}

	// Also converts the key to a new java.lang.String.
	[Benchmark]
	public int JavaDictionaryIndexer () => dictionary [keys [Index]]?.Length ?? 0;

	// Enumerates all Count entries.
	// Reads each key from the key set's iterator, then its value through the indexer.
	[Benchmark]
	public int JavaDictionaryEnumerator ()
	{
		int length = 0;
		foreach (var pair in dictionary)
			length += pair.Value?.Length ?? 0;
		return length;
	}

	// Copies all HeaderCount headers: per header, read its key, look up its List<String> value (wrapping it in a new JavaList<string>), and enumerate it.
	[Benchmark]
	public int HeaderFieldsCopy ()
	{
		int length = 0;
		foreach (var key in headers.Keys) {
			if (key == null)
				continue;
			var headerValues = headers [key];
			foreach (var value in headerValues)
				length += value.Length;
			if (headerValues is IDisposable d)
				d.Dispose ();
		}
		return length;
	}

	// Reference: the direct JNI string read that the conversions above can reach.
	[Benchmark]
	public int JNIEnvGetString () => JNIEnv.GetString (stringRef, JniHandleOwnership.DoNotTransfer)?.Length ?? 0;

	// Reference: the cost of the java.lang.String instance check the conversions add.
	// SAFETY: stringRef is a global reference owned until cleanup; Class.String is a retained global class.
	[Benchmark]
	public bool JNIEnvIsInstanceOfString () => unsafe (JNIEnv.IsInstanceOf (stringRef, Java.Lang.Class.String));
}
