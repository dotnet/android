using System;
using System.Reflection;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Deprecation;

namespace Java.InteropTests {

	// Calls the Java `@Deprecated` members of the library in tests/Mono.Android-Tests.Gradle.
	[TestClass]
	[TestCategory ("JavaDeprecated")]
	public class JavaDeprecatedTests {

		[TestMethod]
		public void ForRemoval ()
		{
#pragma warning disable CS0618
			Assert.AreEqual (3, Deprecations.RemovedSum (1, 2));
			Assert.AreEqual (3, Deprecations.DeprecatedSum (1, 2));
			var removed = GetObsolete (nameof (Deprecations.RemovedSum));
			var deprecated = GetObsolete (nameof (Deprecations.DeprecatedSum));
#pragma warning restore CS0618

			Assert.AreEqual ("This API is deprecated since 2.0 and will be removed in a future version.", removed.Message);
			Assert.IsFalse (removed.IsError);
			Assert.AreEqual ("deprecated", deprecated.Message);
		}

		static ObsoleteAttribute GetObsolete (string method)
		{
			var attribute = typeof (Deprecations).GetMethod (method)?.GetCustomAttribute<ObsoleteAttribute> ();
			Assert.IsNotNull (attribute, method);
			return attribute;
		}
	}
}
