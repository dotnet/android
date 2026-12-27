using Android.Text;
using Android.Views.Accessibility;
using BenchmarkDotNet.Attributes;
using System.Runtime.Versioning;

namespace Xamarin.Android.Benchmarks;

// Generated `string` overloads of members that take or return `java.lang.CharSequence`.
[MemoryDiagnoser]
[SupportedOSPlatform ("android30.0")]
public class CharSequenceStringOverloadBenchmarks
{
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
		if (StaticStringArgument ())
			throw new InvalidOperationException ("Unexpected TextUtils.IsEmpty (string) result.");

		VirtualStringArgument ();
		if (appendBuilder.ToString () != Text)
			throw new InvalidOperationException ("Unexpected SpannableStringBuilder.Append (string) result.");
		VirtualStringArgument ();
		if (appendBuilder.ToString () != Text)
			throw new InvalidOperationException ("SpannableStringBuilder was not reset between calls.");

		if (VirtualStringResult () != Text [1..])
			throw new InvalidOperationException ("Unexpected SpannableStringBuilder.SubSequence () result.");

		PropertySetter ();
		if (PropertyGetter () != Text)
			throw new InvalidOperationException ("Unexpected AccessibilityNodeInfo.Text result.");

		StringArrayArgument ();
		if (StringArrayResult ()?.SequenceEqual (items) != true)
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
	[Benchmark]
	public bool StaticStringArgument () => TextUtils.IsEmpty (Text);

	// Virtual method with a `string` argument; includes one clear () JNI call.
	[Benchmark]
	public void VirtualStringArgument ()
	{
		ClearBuilder ();
		appendBuilder.Append (Text);
	}

	[Benchmark]
	public void ClearBuilder () => appendBuilder.Clear ();

	// Virtual method returning `string`.
	[Benchmark]
	public string? VirtualStringResult () => textBuilder.SubSequence (1, Text.Length);

	// Virtual property setter with a `string` value.
	[Benchmark]
	public void PropertySetter () => nodeInfo.Text = Text;

	// Virtual property getter returning `string`.
	[Benchmark]
	public string? PropertyGetter () => nodeInfo.Text;

	// `string[]` argument with ArrayLength elements.
	[Benchmark]
	public void StringArrayArgument () => bundle.PutCharSequenceArray (ArrayKey, items);

	// `string[]` result with ArrayLength elements.
	[Benchmark]
	public string []? StringArrayResult () => bundle.GetCharSequenceArray (ArrayKey);
}
