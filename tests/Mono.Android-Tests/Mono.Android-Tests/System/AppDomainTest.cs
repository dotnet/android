using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SystemTests {

	[TestClass]
	public class AppDomainTest {

		[TestMethod]
		public void AppDomain_CreateDomain_Throws ()
		{
			[UnconditionalSuppressMessage ("Trimming", "IL2026", Justification = "The test intentionally verifies the unsupported AppDomain reflection path.")]
			static void CreateOtherDomain ()
			{
				var method = typeof (AppDomain).GetMethod (nameof (AppDomain.CreateDomain), [typeof (string)])
					?? throw new AssertFailedException ("AppDomain.CreateDomain(string) was not found.");
				method.Invoke (null, ["other domain"]);
			}

#pragma warning disable SYSLIB0024 // Verify that the unsupported AppDomain API throws.
			var exception = Assert.ThrowsExactly<System.Reflection.TargetInvocationException> (CreateOtherDomain);
			Assert.IsInstanceOfType<PlatformNotSupportedException> (exception?.InnerException);
#pragma warning restore SYSLIB0024
		}
	}
}
