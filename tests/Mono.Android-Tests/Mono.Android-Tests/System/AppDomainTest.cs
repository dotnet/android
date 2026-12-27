using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SystemTests {

	[TestClass]
	public class AppDomainTest {

		[TestMethod]
		[UnconditionalSuppressMessage ("Trimming", "IL2026", Justification = "The test intentionally checks that CreateDomain throws on Android.")]
		public void AppDomain_CreateDomain_Throws ()
		{
			// Call by reflection so the Android linker does not flag the intentional use of this unsupported API.
			var method = typeof (AppDomain).GetMethod (nameof (AppDomain.CreateDomain), [typeof (string)]);
			Assert.IsNotNull (method);
			Assert.ThrowsExactly<PlatformNotSupportedException> (() =>
				method.Invoke (null, BindingFlags.DoNotWrapExceptions, null, ["other domain"], null));
		}
	}
}
