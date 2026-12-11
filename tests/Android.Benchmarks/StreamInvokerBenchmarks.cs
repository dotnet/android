using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

// InputStreamInvoker/OutputStreamInvoker wrap java.io streams, e.g. HttpURLConnection bodies in AndroidMessageHandler.
// Each benchmark performs Count reads or writes and reports per call; CopyToStreamNull reports per 80 KB chunk.
[MemoryDiagnoser]
public class StreamInvokerBenchmarks
{
	const int Count = 64;
	const int ReadSize = 1024;
	const int WriteSize = 4096;
	// Stream.CopyTo's default buffer size.
	const int LargeBufferSize = 81920;
	const int CopyChunks = 8;

	readonly byte [] data = CreateData (Count * ReadSize);
	readonly byte [] copyData = CreateData (CopyChunks * LargeBufferSize);
	readonly byte [] largeBuffer = new byte [LargeBufferSize];
	readonly byte [] smallBuffer = new byte [ReadSize];
	readonly byte [] writeData = CreateData (LargeBufferSize);
	readonly byte [] smallWriteData;

	readonly Java.IO.ByteArrayInputStream javaInput;
	readonly Java.IO.ByteArrayInputStream javaPartialInput;
	readonly Java.IO.ByteArrayInputStream javaCopyInput;
	readonly Java.IO.ByteArrayOutputStream javaOutput = new (Count * WriteSize);
	readonly InputStreamInvoker input;
	readonly InputStreamInvoker partialInput;
	readonly InputStreamInvoker copyInput;
	readonly OutputStreamInvoker output;

	public StreamInvokerBenchmarks ()
	{
		smallWriteData = writeData.AsSpan (0, WriteSize).ToArray ();
		javaInput = new Java.IO.ByteArrayInputStream (data);
		// Holds only ReadSize bytes, so a read of up to LargeBufferSize returns ReadSize, like a network read.
		javaPartialInput = new Java.IO.ByteArrayInputStream (data, 0, ReadSize);
		javaCopyInput = new Java.IO.ByteArrayInputStream (copyData);
		input = new InputStreamInvoker (javaInput);
		partialInput = new InputStreamInvoker (javaPartialInput);
		copyInput = new InputStreamInvoker (javaCopyInput);
		output = new OutputStreamInvoker (javaOutput);
	}

	[GlobalSetup]
	public void Setup ()
	{
		Read1KBInto80KBBuffer ();
		if (!largeBuffer.AsSpan (0, ReadSize).SequenceEqual (data.AsSpan ((Count - 1) * ReadSize, ReadSize)))
			throw new InvalidOperationException ("Unexpected Read (byte[], int, int) result.");
		Array.Clear (largeBuffer);
		if (ReadUpTo80KBReturning1KB () != Count * ReadSize || !largeBuffer.AsSpan (0, ReadSize).SequenceEqual (data.AsSpan (0, ReadSize)))
			throw new InvalidOperationException ("Unexpected partial Read (byte[], int, int) result.");
		Read1KBInto1KBBuffer ();
		if (!smallBuffer.AsSpan ().SequenceEqual (data.AsSpan ((Count - 1) * ReadSize, ReadSize)))
			throw new InvalidOperationException ("Unexpected Read (byte[], int, int) result.");
		Array.Clear (largeBuffer);
		ReadSpan1KB ();
		if (!largeBuffer.AsSpan (0, ReadSize).SequenceEqual (data.AsSpan ((Count - 1) * ReadSize, ReadSize)))
			throw new InvalidOperationException ("Unexpected Read (Span<byte>) result.");

		var copied = new MemoryStream ();
		javaCopyInput.Reset ();
		copyInput.CopyTo (copied, LargeBufferSize);
		if (!copied.ToArray ().AsSpan ().SequenceEqual (copyData))
			throw new InvalidOperationException ("Unexpected CopyTo () result.");

		var expected = new byte [Count * WriteSize];
		for (int i = 0; i < Count; i++)
			smallWriteData.CopyTo (expected, i * WriteSize);
		Write4KBFrom4KBArray ();
		CheckOutput (expected, "Write (byte[], int, int)");
		Write4KBFrom80KBArray ();
		CheckOutput (expected, "Write (byte[], int, int)");
		WriteSpan4KB ();
		CheckOutput (expected, "Write (ReadOnlySpan<byte>)");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		input.Dispose ();
		partialInput.Dispose ();
		copyInput.Dispose ();
		output.Dispose ();
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int Read1KBInto80KBBuffer ()
	{
		javaInput.Reset ();
		int total = 0;
		for (int i = 0; i < Count; i++)
			total += input.Read (largeBuffer, 0, ReadSize);
		return total;
	}

	// Requests a whole 80 KB buffer but receives 1 KB, as with CopyTo over a network stream.
	// Includes one ByteArrayInputStream.reset () JNI call per read.
	[Benchmark (OperationsPerInvoke = Count)]
	public int ReadUpTo80KBReturning1KB ()
	{
		int total = 0;
		for (int i = 0; i < Count; i++) {
			javaPartialInput.Reset ();
			total += partialInput.Read (largeBuffer, 0, largeBuffer.Length);
		}
		return total;
	}

	// Reference: the Java array is the same size as the read.
	[Benchmark (OperationsPerInvoke = Count)]
	public int Read1KBInto1KBBuffer ()
	{
		javaInput.Reset ();
		int total = 0;
		for (int i = 0; i < Count; i++)
			total += input.Read (smallBuffer, 0, ReadSize);
		return total;
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public int ReadSpan1KB ()
	{
		javaInput.Reset ();
		int total = 0;
		for (int i = 0; i < Count; i++)
			total += input.Read (largeBuffer.AsSpan (0, ReadSize));
		return total;
	}

	// Reads full 80 KB chunks.
	[Benchmark (OperationsPerInvoke = CopyChunks)]
	public void CopyToStreamNull ()
	{
		javaCopyInput.Reset ();
		copyInput.CopyTo (Stream.Null, LargeBufferSize);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void Write4KBFrom4KBArray ()
	{
		javaOutput.Reset ();
		for (int i = 0; i < Count; i++)
			output.Write (smallWriteData, 0, WriteSize);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void Write4KBFrom80KBArray ()
	{
		javaOutput.Reset ();
		for (int i = 0; i < Count; i++)
			output.Write (writeData, 0, WriteSize);
	}

	[Benchmark (OperationsPerInvoke = Count)]
	public void WriteSpan4KB ()
	{
		javaOutput.Reset ();
		for (int i = 0; i < Count; i++)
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
