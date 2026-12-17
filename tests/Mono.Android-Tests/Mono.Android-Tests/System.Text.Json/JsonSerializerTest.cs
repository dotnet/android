using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace System.Text.JsonTests {

	[TestClass]
	public class JsonSerializerTest {

		[TestMethod]
		public void Serialize ()
		{
			if (RuntimeFeature.IsDynamicCodeSupported)
				SerializeWithReflection ();
			else
				Assert.Inconclusive ("Reflection-based JSON serialization requires dynamic code.");

			[RequiresDynamicCode ("Tests reflection-based JSON serialization.")]
			[UnconditionalSuppressMessage ("Trimming", "IL2026", Justification = "The test intentionally exercises reflection-based JSON serialization of an Int32.")]
			static void SerializeWithReflection ()
			{
				string text = JsonSerializer.Serialize (42);
				Assert.AreEqual ("42", text);
			}
		}

		[TestMethod]
		public void Deserialize ()
		{
			if (RuntimeFeature.IsDynamicCodeSupported)
				DeserializeWithReflection ();
			else
				Assert.Inconclusive ("Reflection-based JSON deserialization requires dynamic code.");

			[RequiresDynamicCode ("Tests reflection-based JSON deserialization.")]
			[UnconditionalSuppressMessage ("Trimming", "IL2026", Justification = "The test intentionally exercises reflection-based JSON deserialization of an Int32.")]
			static void DeserializeWithReflection ()
			{
				object value = JsonSerializer.Deserialize ("42", typeof (int));
				Assert.AreEqual (42, value);
			}
		}
	}
}
