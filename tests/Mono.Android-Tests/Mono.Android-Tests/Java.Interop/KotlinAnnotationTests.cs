using System;
using System.Diagnostics.CodeAnalysis;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Kotlin;

namespace Java.InteropTests {

	// Uses the Kotlin `@Deprecated` and opt-in members of the library in tests/Mono.Android-Tests.Gradle.
	[TestClass]
	[TestCategory ("KotlinAnnotations")]
	public class KotlinAnnotationTests {

		[TestMethod]
		public void DeprecatedWarning ()
		{
#pragma warning disable CS0618
			Assert.AreEqual (3, Annotations.WarningSum (1, 2));
#pragma warning restore CS0618
			var obsolete = GetAttribute<ObsoleteAttribute> (nameof (Annotations.WarningSum));
			Assert.AreEqual ("Use sum.", obsolete.Message);
			Assert.IsFalse (obsolete.IsError);
		}

		// #pragma cannot disable CS0619, but an [Obsolete] member can use an error-level member.
		[Obsolete]
		static int CallErrorSum () => Annotations.ErrorSum (1, 2);

		[TestMethod]
		public void DeprecatedError ()
		{
#pragma warning disable CS0612
			Assert.AreEqual (3, CallErrorSum ());
#pragma warning restore CS0612
			var obsolete = GetAttribute<ObsoleteAttribute> ("ErrorSum");
			Assert.AreEqual ("Use sum.", obsolete.Message);
			Assert.IsTrue (obsolete.IsError);
		}

		[TestMethod]
		public void DeprecatedHiddenIsNotBound ()
		{
			Assert.IsNull (typeof (Annotations).GetMethod ("HiddenSum"));
		}

		[TestMethod]
		public void DeprecatedJvmNameDoesNotHideReplacement ()
		{
			Assert.AreEqual (3, Annotations.ReplacementSum (1, 2));
		}

		[TestMethod]
		public void OptIn ()
		{
#pragma warning disable ExperimentalSumApi
			Assert.AreEqual (3, Annotations.ExperimentalSum (1, 2));
			Assert.AreEqual (42, Annotations.ExperimentalAnswer);
#pragma warning restore ExperimentalSumApi
			foreach (var experimental in new [] {
					GetAttribute<ExperimentalAttribute> ("ExperimentalSum"),
					(ExperimentalAttribute) Attribute.GetCustomAttribute (typeof (Annotations).GetProperty ("ExperimentalAnswer"), typeof (ExperimentalAttribute))
			}) {
				Assert.IsNotNull (experimental);
				Assert.AreEqual ("ExperimentalSumApi", experimental.DiagnosticId);
				Assert.AreEqual ("The sum API is experimental.", experimental.Message);
			}
		}

		static T GetAttribute<T> (string method) where T : Attribute
		{
			var attribute = (T) Attribute.GetCustomAttribute (typeof (Annotations).GetMethod (method), typeof (T));
			Assert.IsNotNull (attribute);
			return attribute;
		}
	}
}
