using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Optin;
using Net.Dot.Android.Test.Optin.Pkg;

namespace Java.InteropTests {

	// Uses the Java members with the androidx `@ExperimentalJavaApi` opt-in marker
	// in tests/Mono.Android-Tests.Gradle/library/src/main/java/net/dot/android/test/optin.
	[TestClass]
	[TestCategory ("JavaOptIn")]
	public class JavaOptInTests {

		[TestMethod]
		public void CallExperimentalMembers ()
		{
#pragma warning disable ExperimentalJavaApi
			Assert.AreEqual (3, JavaOptIn.ExperimentalSum (1, 2));
			Assert.AreEqual (42, JavaOptIn.ExperimentalConstant);
			using var value = new JavaOptIn (7);
			Assert.AreEqual (7, value.Value);
			Assert.AreEqual (42, PackageOptIn.Answer ());
#pragma warning restore ExperimentalJavaApi
		}

		[TestMethod]
		public void ExperimentalAttributes ()
		{
			var type = typeof (JavaOptIn);
			AssertExperimental (type.GetMethod ("ExperimentalSum"));
			AssertExperimental (type.GetField ("ExperimentalConstant"));
			AssertExperimental (type.GetProperty ("Value"));
			AssertExperimental (type.GetConstructor (new [] { typeof (int) }));
#pragma warning disable ExperimentalJavaApi
			AssertExperimental (typeof (PackageOptIn));
#pragma warning restore ExperimentalJavaApi
			Assert.IsNull (type.GetCustomAttribute<ExperimentalAttribute> ());
		}

		static void AssertExperimental (MemberInfo member)
		{
			Assert.IsNotNull (member);
			var experimental = member.GetCustomAttribute<ExperimentalAttribute> ();
			Assert.IsNotNull (experimental, member.Name);
			Assert.AreEqual ("ExperimentalJavaApi", experimental.DiagnosticId);
			// androidx `@RequiresOptIn` has no message.
			Assert.IsNull (experimental.Message);
		}
	}
}
