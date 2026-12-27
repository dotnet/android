using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class BundleToolTaskTests
	{
		[TestMethod]
		[DataRow ("keypass", "storepass", "pass:keypass", "pass:storepass")]
		[DataRow ("pass:keypass", "pass:storepass", "pass:keypass", "pass:storepass")]
		[DataRow ("keyenv:file:pass:value", "pass:storeenv:file:pass:value", "pass:keyenv:file:pass:value", "pass:storeenv:file:pass:value")]
		[DataRow ("file:keys/file:key.txt", "file:keys/pass:store.txt", "file:keys/file:key.txt", "file:keys/pass:store.txt")]
		public void BuildApkSetCommand (string keyPass, string storePass, string expectedKeyPass, string expectedStorePass)
		{
			var task = new BuildApkSet {
				AppBundle = "foo.aab",
				Output = "foo.apks",
				KeyStore = "foo.keystore",
				KeyAlias = "alias",
				KeyPass = keyPass,
				StorePass = storePass,
				Aapt2ToolPath = Path.Combine ("aapt", "with spaces"),
				Aapt2ToolExe = "aapt2",
				AdbToolPath = Path.Combine ("adb", "with spaces"),
				AdbToolExe = "adb",
				AdbTarget = "-s emulator-5554",
				JarPath = "bundletool.jar",
			};
			string aapt2 = Path.Combine (task.Aapt2ToolPath, task.Aapt2ToolExe);
			string adb = Path.Combine (task.AdbToolPath, task.AdbToolExe);
			string cmd = task.GetCommandLineBuilder ().ToString ();
			Assert.AreEqual ($"-jar bundletool.jar build-apks --connected-device --mode default --adb \"{adb}\" --device-id emulator-5554 --bundle foo.aab --output foo.apks --aapt2 \"{aapt2}\" --ks foo.keystore --ks-key-alias alias --key-pass {expectedKeyPass} --ks-pass {expectedStorePass}", cmd);
		}

		[TestMethod]
		[DataRow (null, "_ALL_", false)]
		[DataRow (new [] { "base" }, "base", false)]
		[DataRow (new [] { "base", "feature" }, "\"base,feature\"", false)]
		[DataRow (null, "_ALL_", true)]
		[DataRow (new [] { "base", "feature" }, "\"base,feature\"", true)]
		public void InstallApkSetCommand (string [] modules, string expectedModules, bool isTestOnly)
		{
			var task = new InstallApkSet {
				ApkSet = "foo.apks",
				AdbToolPath = Path.Combine ("path", "with spaces"),
				AdbToolExe = "adb",
				AdbTarget = "-s emulator-5554",
				JarPath = "bundletool.jar",
				Modules = modules,
				IsTestOnly = isTestOnly,
			};
			string adb = Path.Combine (task.AdbToolPath, task.AdbToolExe);
			string cmd = task.GetCommandLineBuilder ().ToString ();
			string allowTestOnly = isTestOnly ? " --allow-test-only" : "";
			Assert.AreEqual ($"-jar bundletool.jar install-apks --apks foo.apks --adb \"{adb}\" --device-id emulator-5554 --allow-downgrade{allowTestOnly} --modules {expectedModules}", cmd);
		}
	}
}
