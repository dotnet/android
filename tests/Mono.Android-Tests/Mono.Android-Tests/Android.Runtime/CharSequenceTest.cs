using System;

using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Views.Accessibility;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Android.RuntimeTests {

	[TestClass]
	public class CharSequenceTest {

		[TestMethod]
		public void ToLocalJniHandle ()
		{
			using (var s = new Java.Lang.String ("s")) {
				var p = CharSequence.ToLocalJniHandle (s);
				JNIEnv.DeleteLocalRef (p);
			}
		}

		// JNI jchar is an unsigned 16-bit value; the tests below verify both Java implementations preserve all bits
		// through the generated managed char API.
		[TestMethod]
		public void JavaLangStringCharAtPreservesNonAsciiCharacters ()
		{
			const string value = "A\u00E4\u0100\u200B\u4E2D\uFFFF";

			using (var javaString = new Java.Lang.String (value))
				AssertCharAt (javaString, value);
		}

		[TestMethod]
		public void SpannableStringBuilderCharAtPreservesNonAsciiCharacters ()
		{
			const string value = "A\u00E4\u0100\u200B\u4E2D\uFFFF";

			using (var builder = new SpannableStringBuilder (value))
				AssertCharAt (builder, value);
		}

#nullable enable
		// Generated `string` overloads call Java directly; Java virtual dispatch must still reach
		// managed overrides of the `ICharSequence` members through their Java callable wrappers.
		[TestMethod]
		public void StringOverloadsReachManagedOverrides ()
		{
			using (var builder = new OverridingSpannableStringBuilder ()) {
				builder.Append ("text");
				Assert.AreEqual ("text", builder.AppendedText);
				Assert.AreEqual ("subSequence", builder.SubSequence (0, 1));
			}

			if (!OperatingSystem.IsAndroidVersionAtLeast (30)) {
				Assert.Inconclusive ("AccessibilityRecord () requires Android API 30 or later.");
				return;
			}

			using (var record = new OverridingAccessibilityRecord ()) {
				record.BeforeText = "before";
				Assert.AreEqual ("before", record.SetBeforeText);
				Assert.AreEqual ("getBeforeText", record.BeforeText);
			}
		}

		// The API description declares `AbstractStringBuilder.append ()` as returning java.lang.Object,
		// a JNI signature that doesn't exist in Java; only the StringBuilder overrides have valid ids.
		[TestMethod]
		public void AbstractStringBuilderStringOverloads ()
		{
			if (!OperatingSystem.IsAndroidVersionAtLeast (26)) {
				Assert.Inconclusive ("AbstractStringBuilder is bound for Android API 26 or later.");
				return;
			}

			using (var builder = new Java.Lang.StringBuilder ()) {
				Java.Lang.AbstractStringBuilder abstractBuilder = builder;
				abstractBuilder.Append ("ab");
				abstractBuilder.Append ("xcd", 1, 3);
				Assert.AreEqual ("abcd", builder.ToString ());
			}
		}

		[TestMethod]
		public void StringArrayOverloadsConvertElements ()
		{
			using (var bundle = new Bundle ()) {
				bundle.PutCharSequenceArray ("strings", new [] { "a", "b" });
				Assert.AreSequenceEqual (new [] { "a", "b" }, bundle.GetCharSequenceArray ("strings"));

				// Elements that are not java.lang.String are converted with toString (), and null elements stay null.
				using (var span = new SpannableString ("span")) {
					var spans = new Java.Lang.ICharSequence [2];
					spans [0] = span;
					bundle.PutCharSequenceArray ("spans", spans);
					Assert.AreSequenceEqual (new string? [] { "span", null }, bundle.GetCharSequenceArray ("spans"));
				}
			}
		}

		class OverridingSpannableStringBuilder : SpannableStringBuilder {

			public string? AppendedText { get; private set; }

			public override Java.Lang.IAppendable Append (Java.Lang.ICharSequence? text)
			{
				AppendedText = text?.ToString ();
				return base.Append (text);
			}

			public override Java.Lang.ICharSequence SubSequenceFormatted (int start, int end) =>
				new SpannableString ("subSequence");
		}

		[System.Runtime.Versioning.SupportedOSPlatform ("android30.0")]
		class OverridingAccessibilityRecord : AccessibilityRecord {

			public string? SetBeforeText { get; private set; }

			public override Java.Lang.ICharSequence? BeforeTextFormatted {
				get => new SpannableString ("getBeforeText");
				set => SetBeforeText = value?.ToString ();
			}
		}
#nullable restore

		static void AssertCharAt (Java.Lang.ICharSequence actual, string expected)
		{
			for (int i = 0; i < expected.Length; i++) {
				// The char local verifies the managed projection, while the value verifies the 16-bit JNI ABI.
				char actualChar = actual.CharAt (i);
				Assert.AreEqual (expected [i], actualChar, $"Character at index {i}: expected U+{(int) expected [i]:X4}, actual U+{(int) actualChar:X4}");
			}
		}
	}
}
