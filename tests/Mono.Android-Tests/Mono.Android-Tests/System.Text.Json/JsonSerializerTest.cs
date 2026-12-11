using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace System.Text.JsonTests {

	[TestClass]
	public class JsonSerializerTest {

		[TestMethod]
		[UnconditionalSuppressMessage ("Trimming", "IL2026", Justification = "The test intentionally exercises trim-unsafe JSON serialization.")]
		public void Serialize ()
		{
			if (RuntimeFeature.IsDynamicCodeSupported) {
				JsonSerializerTestHelpers.Serialize ();
				return;
			}

			Assert.Inconclusive ("Reflection-based JSON serialization requires dynamic code.");
		}

		[TestMethod]
		[UnconditionalSuppressMessage ("Trimming", "IL2026", Justification = "The test intentionally exercises trim-unsafe JSON deserialization.")]
		public void Deserialize ()
		{
			if (RuntimeFeature.IsDynamicCodeSupported) {
				JsonSerializerTestHelpers.Deserialize ();
				return;
			}

			Assert.Inconclusive ("Reflection-based JSON deserialization requires dynamic code.");
		}
	}

	static class JsonSerializerTestHelpers {

		[RequiresUnreferencedCode ("Tests trimming unsafe features")]
		[RequiresDynamicCode ("Tests reflection-based JSON serialization.")]
		internal static void Serialize ()
		{
			string text = JsonSerializer.Serialize (42);
			Assert.AreEqual ("42", text);
		}

		[RequiresUnreferencedCode ("Tests trimming unsafe features")]
		[RequiresDynamicCode ("Tests reflection-based JSON deserialization.")]
		internal static void Deserialize ()
		{
			object value = JsonSerializer.Deserialize ("42", typeof (int));
			Assert.AreEqual (42, value);
		}
	}
}
