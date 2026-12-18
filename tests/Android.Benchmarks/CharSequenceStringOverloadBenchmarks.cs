using Android.Text;
using Android.Views.Accessibility;
using BenchmarkDotNet.Attributes;
using System.Runtime.Versioning;

namespace Xamarin.Android.Benchmarks;

// Generated `string` overloads of members that take or return `java.lang.CharSequence`.
// Each benchmark makes Count calls and reports per call.
[MemoryDiagnoser]
[SupportedOSPlatform ("android30.0")]
public class CharSequenceStringOverloadBenchmarks
{
	const int Count = 100;
	const int ArrayLength = 10;
	const string Text = "Hello, CharSequence!";
	const string ArrayKey = "items";

	readonly string [] items = Enumerable.Range (0, ArrayLength).Select (i => $"item {i}").ToArray ();
	readonly SpannableStringBuilder appendBuilder = new ();
	readonly SpannableStringBuilder textBuilder = new (Text);
	readonly AccessibilityNodeInfo nodeInfo = new ();
	readonly Bundle bundle = new ();

	[GlobalSetup]
	public void Setup ()
	{
		if (StaticStringArgument () != Count)
			throw new InvalidOperationException ("Unexpected TextUtils.IsEmpty (string) result.");

		VirtualStringArgument ();
		if (appendBuilder.Length () != Count * Text.Length)
			throw new InvalidOperationException ("Unexpected SpannableStringBuilder.Append (string) result.");

		if (VirtualStringResult () != Count * (Text.Length - 1))
			throw new InvalidOperationException ("Unexpected SpannableStringBuilder.SubSequence () result.");

		PropertySetter ();
		if (PropertyGetter () != Count * Text.Length || nodeInfo.Text != Text)
			throw new InvalidOperationException ("Unexpected AccessibilityNodeInfo.Text result.");

		StringArrayArgument ();
		if (StringArrayResult () != Count * ArrayLength || bundle.GetCharSequenceArray (ArrayKey)?.SequenceEqual (items) != true)
			throw new InvalidOperationException ("Unexpected Bundle CharSequence array result.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		bundle.Dispose ();
		nodeInfo.Dispose ();
		textBuilder.Dispose ();
		appendBuilder.Dispose ();
	}

	// Static method with a `string` argument.
	[Benchmark (OperationsPerInvoke = Count)]
	public int StaticStringArgument ()
	{
		int nonEmpty = 0;
		for (int i = 0; i < Count; i++) {
			if (!TextUtils.IsEmpty (Text))
				nonEmpty++;
		}
		return nonEmpty;
	}

	// Virtual method with a `string` argument; includes one SpannableStringBuilder.clear () per Count calls.
	[Benchmark (OperationsPerInvoke = Count)]
	public void VirtualStringArgument ()
	{
		appendBuilder.Clear ();
		for (int i = 0; i < Count; i++)
			appendBuilder.Append (Text);
	}

	// Virtual method returning `string`.
	[Benchmark (OperationsPerInvoke = Count)]
	public int VirtualStringResult ()
	{
		int length = 0;
		for (int i = 0; i < Count; i++)
			length += textBuilder.SubSequence (1, Text.Length).Length;
		return length;
	}

	// Virtual property setter with a `string` value.
	[Benchmark (OperationsPerInvoke = Count)]
	public void PropertySetter ()
	{
		for (int i = 0; i < Count; i++)
			nodeInfo.Text = Text;
	}

	// Virtual property getter returning `string`.
	[Benchmark (OperationsPerInvoke = Count)]
	public int PropertyGetter ()
	{
		int length = 0;
		for (int i = 0; i < Count; i++)
			length += nodeInfo.Text?.Length ?? 0;
		return length;
	}

	// `string[]` argument with ArrayLength elements.
	[Benchmark (OperationsPerInvoke = Count)]
	public void StringArrayArgument ()
	{
		for (int i = 0; i < Count; i++)
			bundle.PutCharSequenceArray (ArrayKey, items);
	}

	// `string[]` result with ArrayLength elements.
	[Benchmark (OperationsPerInvoke = Count)]
	public int StringArrayResult ()
	{
		int length = 0;
		for (int i = 0; i < Count; i++)
			length += bundle.GetCharSequenceArray (ArrayKey)?.Length ?? 0;
		return length;
	}
}
