using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// Reads java.lang.String elements as string through the JavaConvert callers that convert string elements.
// Each benchmark converts Count values and reports per element.
[MemoryDiagnoser]
public class JavaConvertStringBenchmarks
{
	const int Count = 100;
	const int HeaderCount = 20;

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
		if (JavaListIndexer () != expectedLength || JavaListUntypedIndexer () != expectedLength ||
				JavaListOfCharSequenceIndexer () != expectedLength || JavaSetEnumerator () != expectedLength ||
				JavaDictionaryIndexer () != expectedLength || JavaDictionaryEnumerator () != expectedLength ||
				HeaderFieldsCopy () != values.Take (HeaderCount).Sum (v => v.Length))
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

	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaListIndexer ()
	{
		int length = 0;
		for (int i = 0; i < Count; i++)
			length += list [i]?.Length ?? 0;
		return length;
	}

	// Untyped conversions map java.lang.String to string through the converter table.
	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaListUntypedIndexer ()
	{
		int length = 0;
		for (int i = 0; i < Count; i++)
			length += ((string?) untypedList [i])?.Length ?? 0;
		return length;
	}

	// java.lang.StringBuilder elements read as string.
	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaListOfCharSequenceIndexer ()
	{
		int length = 0;
		for (int i = 0; i < Count; i++)
			length += charSequenceList [i]?.Length ?? 0;
		return length;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaSetEnumerator ()
	{
		int length = 0;
		foreach (var value in set)
			length += value?.Length ?? 0;
		return length;
	}

	// Also converts each key to a new java.lang.String.
	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaDictionaryIndexer ()
	{
		int length = 0;
		for (int i = 0; i < Count; i++)
			length += dictionary [keys [i]]?.Length ?? 0;
		return length;
	}

	// Reads each key from the key set's iterator, then its value through the indexer.
	[Benchmark (OperationsPerInvoke = Count)]
	public int JavaDictionaryEnumerator ()
	{
		int length = 0;
		foreach (var pair in dictionary)
			length += pair.Value?.Length ?? 0;
		return length;
	}

	// Per header: read its key, look up its List<String> value (wrapping it in a new JavaList<string>), and enumerate it.
	[Benchmark (OperationsPerInvoke = HeaderCount)]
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
	[Benchmark (OperationsPerInvoke = Count)]
	public int JNIEnvGetString ()
	{
		int length = 0;
		for (int i = 0; i < Count; i++)
			length += JNIEnv.GetString (stringRef, JniHandleOwnership.DoNotTransfer)?.Length ?? 0;
		return length;
	}

	// Reference: the cost of the java.lang.String instance check the conversions add.
	[Benchmark (OperationsPerInvoke = Count)]
	public int JNIEnvIsInstanceOfString ()
	{
		int count = 0;
		for (int i = 0; i < Count; i++) {
			// SAFETY: stringRef is a global reference owned until cleanup; Class.String is a retained global class.
			if (unsafe (JNIEnv.IsInstanceOf (stringRef, Java.Lang.Class.String)))
				count++;
		}
		return count;
	}
}
