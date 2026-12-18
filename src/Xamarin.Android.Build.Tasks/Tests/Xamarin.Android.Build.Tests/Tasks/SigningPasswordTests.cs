using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class SigningPasswordTests
	{
		[TestMethod]
		[DataRow ("storepass", "--ks-pass pass:storepass")]
		[DataRow ("pass:storepass", "--ks-pass pass:storepass")]
		[DataRow ("env:STORE_PASS", "--ks-pass env:STORE_PASS")]
		[DataRow ("storeenv:file:pass:value", "--ks-pass pass:storeenv:file:pass:value")]
		[DataRow ("pass:storeenv:file:value", "--ks-pass pass:storeenv:file:value")]
		[DataRow ("file:keys/pass:store.txt", "--ks-pass file:keys/pass:store.txt")]
		public void AndroidApkSignerStorePass (string value, string expected)
		{
			var cmd = new CommandLineBuilder ();
			AndroidApkSigner.AddStorePass (cmd, "--ks-pass", value);
			Assert.AreEqual (expected, cmd.ToString ());
		}

		[TestMethod]
		[DataRow ("storepass", "-storepass storepass")]
		[DataRow ("pass:storepass", "-storepass storepass")]
		[DataRow ("env:STORE_PASS", "-storepass:env STORE_PASS")]
		[DataRow ("storeenv:file:pass:value", "-storepass storeenv:file:pass:value")]
		[DataRow ("pass:storeenv:file:value", "-storepass storeenv:file:value")]
		[DataRow ("file:keys/pass:store.txt", "-storepass:file keys/pass:store.txt")]
		public void AndroidSignPackageStorePass (string value, string expected)
		{
			var cmd = new CommandLineBuilder ();
			AndroidSignPackage.AddStorePass (cmd, "-storepass", value);
			Assert.AreEqual (expected, cmd.ToString ());
		}
	}
}
