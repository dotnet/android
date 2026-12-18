using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// InputStreamInvoker/OutputStreamInvoker wrap java.io streams, e.g. HttpURLConnection bodies in AndroidMessageHandler.
// Each benchmark includes one ByteArrayInputStream or ByteArrayOutputStream reset () JNI call
// so the measured read, write, or copy always starts from the same stream state.
[MemoryDiagnoser]
public class StreamInvokerBenchmarks
{
	const int ReadSize = 1024;
	const int WriteSize = 4096;
	// Stream.CopyTo's default buffer size.
	const int LargeBufferSize = 81920;
	const int CopyChunks = 8;

	readonly byte [] data = CreateData (ReadSize);
	readonly byte [] copyData = CreateData (CopyChunks * LargeBufferSize);
	readonly byte [] largeBuffer = new byte [LargeBufferSize];
	readonly byte [] smallBuffer = new byte [ReadSize];
	readonly byte [] writeData = CreateData (LargeBufferSize);
	readonly byte [] smallWriteData;

	readonly Java.IO.ByteArrayInputStream javaInput;
	readonly Java.IO.ByteArrayInputStream javaCopyInput;
	readonly Java.IO.ByteArrayOutputStream javaOutput = new (WriteSize);
	readonly InputStreamInvoker input;
	readonly InputStreamInvoker copyInput;
	readonly OutputStreamInvoker output;

	public StreamInvokerBenchmarks ()
	{
		smallWriteData = writeData.AsSpan (0, WriteSize).ToArray ();
		// Holds only ReadSize bytes, so a read of up to LargeBufferSize returns ReadSize, like a network read.
		javaInput = new Java.IO.ByteArrayInputStream (data);
		javaCopyInput = new Java.IO.ByteArrayInputStream (copyData);
		input = new InputStreamInvoker (javaInput);
		copyInput = new InputStreamInvoker (javaCopyInput);
		output = new OutputStreamInvoker (javaOutput);
	}

	[GlobalSetup]
	public void Setup ()
	{
		if (Read1KBInto80KBBuffer () != ReadSize || !largeBuffer.AsSpan (0, ReadSize).SequenceEqual (data))
			throw new InvalidOperationException ("Unexpected Read (byte[], int, int) result.");
		Array.Clear (largeBuffer);
		if (ReadUpTo80KBReturning1KB () != ReadSize || !largeBuffer.AsSpan (0, ReadSize).SequenceEqual (data))
			throw new InvalidOperationException ("Unexpected partial Read (byte[], int, int) result.");
		if (Read1KBInto1KBBuffer () != ReadSize || !smallBuffer.AsSpan ().SequenceEqual (data))
			throw new InvalidOperationException ("Unexpected Read (byte[], int, int) result.");
		Array.Clear (largeBuffer);
		if (ReadSpan1KB () != ReadSize || !largeBuffer.AsSpan (0, ReadSize).SequenceEqual (data))
			throw new InvalidOperationException ("Unexpected Read (Span<byte>) result.");

		using var copied = new MemoryStream ();
		javaCopyInput.Reset ();
		copyInput.CopyTo (copied, LargeBufferSize);
		if (!copied.ToArray ().AsSpan ().SequenceEqual (copyData))
			throw new InvalidOperationException ("Unexpected CopyTo () result.");

		Write4KBFrom4KBArray ();
		CheckOutput (smallWriteData, "Write (byte[], int, int)");
		Write4KBFrom80KBArray ();
		CheckOutput (smallWriteData, "Write (byte[], int, int)");
		WriteSpan4KB ();
		CheckOutput (smallWriteData, "Write (ReadOnlySpan<byte>)");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		input.Dispose ();
		copyInput.Dispose ();
		output.Dispose ();
	}

	[Benchmark]
	public void ResetInputStream () => javaInput.Reset ();

	[Benchmark]
	public void ResetOutputStream () => javaOutput.Reset ();

	[Benchmark]
	public int Read1KBInto80KBBuffer ()
	{
		javaInput.Reset ();
		return input.Read (largeBuffer, 0, ReadSize);
	}

	// Requests a whole 80 KB buffer but receives 1 KB, as with CopyTo over a network stream.
	[Benchmark]
	public int ReadUpTo80KBReturning1KB ()
	{
		javaInput.Reset ();
		return input.Read (largeBuffer, 0, largeBuffer.Length);
	}

	// Reference: the Java array is the same size as the read.
	[Benchmark]
	public int Read1KBInto1KBBuffer ()
	{
		javaInput.Reset ();
		return input.Read (smallBuffer, 0, ReadSize);
	}

	[Benchmark]
	public int ReadSpan1KB ()
	{
		javaInput.Reset ();
		return input.Read (largeBuffer.AsSpan (0, ReadSize));
	}

	// Reads CopyChunks full 80 KB chunks.
	[Benchmark]
	public void CopyToStreamNull ()
	{
		javaCopyInput.Reset ();
		copyInput.CopyTo (Stream.Null, LargeBufferSize);
	}

	[Benchmark]
	public void Write4KBFrom4KBArray ()
	{
		javaOutput.Reset ();
		output.Write (smallWriteData, 0, WriteSize);
	}

	[Benchmark]
	public void Write4KBFrom80KBArray ()
	{
		javaOutput.Reset ();
		output.Write (writeData, 0, WriteSize);
	}

	[Benchmark]
	public void WriteSpan4KB ()
	{
		javaOutput.Reset ();
		output.Write (writeData.AsSpan (0, WriteSize));
	}

	void CheckOutput (byte [] expected, string method)
	{
		var actual = javaOutput.ToByteArray ();
		if (actual is null || !actual.AsSpan ().SequenceEqual (expected))
			throw new InvalidOperationException ($"Unexpected {method} result.");
	}

	static byte [] CreateData (int length)
	{
		var result = new byte [length];
		for (int i = 0; i < result.Length; i++)
			result [i] = (byte) (i % 251);
		return result;
	}
}
