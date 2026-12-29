using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests;

[TestClass]
public partial class BuildTest3 : BaseTest
{
	const int ExpectedJniPreloadIndexStride = 4;
	const string JniPreloadSourceLibraryName = "libtest-jni-library.so";

	[TestMethod]
	public void OptionalNativeLibrary_Trimming ()
	{
		const string libraryEntry = "lib/arm64-v8a/libSystem.Security.Cryptography.Native.Android.so";
		var proj = new XamarinAndroidApplicationProject {
			IsRelease = true,
			RuntimeIdentifier = "android-arm64",
		};
		proj.SetRuntime (AndroidRuntime.CoreCLR);
		proj.OtherBuildItems.Add (new BuildItem ("AndroidOptionalNativeLibrary", "libSystem.Security.Cryptography.Native.Android.so") {
			MetadataValues = "PackageId=Microsoft.NETCore.App.Runtime.android-arm64",
		});
		proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
			using var rsa = System.Security.Cryptography.RSA.Create (2048);
			var data = new byte [] { 1, 2, 3 };
			var signature = rsa.SignData (data, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
			if (!rsa.VerifyData (data, signature, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1))
				throw new InvalidOperationException ("RSA signature did not verify.");
			""");

		using var builder = CreateApkBuilder ();
		Assert.IsTrue (builder.Build (proj), "Build with a managed P/Invoke should succeed.");
		string apk = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
		using (var zip = ZipFile.OpenRead (apk))
			zip.AssertContainsEntry (apk, libraryEntry);

		proj.MainActivity = proj.DefaultMainActivity;
		proj.Touch ("MainActivity.cs");
		builder.Save (proj, doNotCleanupOnUpdate: true, saveProject: false);
		Assert.IsTrue (builder.Build (proj), "Build without a managed P/Invoke should succeed.");
		using (var zip = ZipFile.OpenRead (apk))
			zip.AssertDoesNotContainEntry (apk, libraryEntry);
	}

	[TestMethod]
	[CombinatorialData]
	public void NativeLibraryJniPreload_NoDuplicates ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
	{
		const string MyLibKeep1 = "libMyStuffKeep.so";
		const string MyLibKeep2 = "libMyStuffKeep.so";

		EnvironmentHelper.JniPreloads preloads = NativeLibraryJniPreload_CommonInitAndGetPreloads (
			runtime,
			(XamarinAndroidApplicationProject proj, AndroidTargetArch[] supportedArches) => {
				NativeLibraryJniPreload_AddNativeLibraries (proj, supportedArches, MyLibKeep1, MyLibKeep2);
			}
		);
		NativeLibraryJniPreload_VerifyLibs (preloads, new List<string> { MyLibKeep1 });
	}

	[TestMethod]
	[CombinatorialData]
	public void NativeLibraryJniPreload_IncludeCustomLibraries ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
	{
		string [] libraries = ["MyStuffPlain.so", "libMyStuff.so", "libMyStuffManaged.dll.so"];

		EnvironmentHelper.JniPreloads preloads = NativeLibraryJniPreload_CommonInitAndGetPreloads (
			runtime,
			(XamarinAndroidApplicationProject proj, AndroidTargetArch[] supportedArches) => {
				NativeLibraryJniPreload_AddNativeLibraries (proj, supportedArches, libraries [0], libraries [1], libraries [2]);
			}
		);
		NativeLibraryJniPreload_VerifyLibs (preloads, libraries.ToList (), expectedStride: 6);
		for (int i = 0; i < libraries.Length; i++) {
			Assert.AreEqual ((i + 1) * 2, preloads.Entries.Where (entry => entry.LibraryName == libraries [i])
				.Select (entry => entry.Index).Distinct ().Count (), "Every real alias must remain in its preload group.");
		}
	}

	[TestMethod]
	[CombinatorialData]
	public void NativeLibraryJniPreload_ExcludeSomeCustomLibraries ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
	{
		const string MyLibKeep = "libMyStuffKeep.so";
		const string MyLibExempt = "libMyStuffExempt.so";

		EnvironmentHelper.JniPreloads preloads = NativeLibraryJniPreload_CommonInitAndGetPreloads (
			runtime,
			(XamarinAndroidApplicationProject proj, AndroidTargetArch[] supportedArches) => {
				NativeLibraryJniPreload_AddNativeLibraries (proj, supportedArches, MyLibKeep, MyLibExempt);
				proj.OtherBuildItems.Add (
					new AndroidItem.AndroidNativeLibraryNoJniPreload (MyLibExempt)
				);
			}
		);
		NativeLibraryJniPreload_VerifyLibs (preloads, new List<string> { MyLibKeep });
	}

	[TestMethod]
	[CombinatorialData]
	public void NativeLibraryJniPreload_ExcludeAllCustomLibraries ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
	{
		const string MyLibExempt1 = "libMyStuffExempt1.so";
		const string MyLibExempt2 = "libMyStuffExempt2.so";

		EnvironmentHelper.JniPreloads preloads = NativeLibraryJniPreload_CommonInitAndGetPreloads (
			runtime,
			(XamarinAndroidApplicationProject proj, AndroidTargetArch[] supportedArches) => {
				NativeLibraryJniPreload_AddNativeLibraries (proj, supportedArches, MyLibExempt1, MyLibExempt2);
				proj.OtherBuildItems.Add (
					new AndroidItem.AndroidNativeLibraryNoJniPreload (MyLibExempt1)
				);
				proj.OtherBuildItems.Add (
					new AndroidItem.AndroidNativeLibraryNoJniPreload (MyLibExempt2)
				);
			}
		);
		NativeLibraryJniPreload_VerifyDefaults (preloads);
	}

	[TestMethod]
	[CombinatorialData]
	public void NativeLibraryJniPreload_AddSomeCustomLibrariesAndIgnoreAll ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
	{
		EnvironmentHelper.JniPreloads preloads = NativeLibraryJniPreload_CommonInitAndGetPreloads (
			runtime,
			(XamarinAndroidApplicationProject proj, AndroidTargetArch[] supportedArches) => {
				NativeLibraryJniPreload_AddNativeLibraries (proj, supportedArches, "libMyStuffOne.so", "libMyStuffTwo.so");
				proj.SetProperty ("AndroidIgnoreAllJniPreload", "true");
			}
		);
		// With `$(AndroidIgnoreAllJniPreload)=true` we still must have the defaults in the generated code.
		NativeLibraryJniPreload_VerifyDefaults (preloads);
	}

	void NativeLibraryJniPreload_AddNativeLibraries (XamarinAndroidApplicationProject proj, AndroidTargetArch[] supportedArches, string libName, params string[]? moreLibNames)
	{
		var libNames = new List<string> {
			libName,
		};
		if (moreLibNames != null && moreLibNames.Length > 0) {
			libNames.AddRange (moreLibNames);
		}

		foreach (AndroidTargetArch arch in supportedArches) {
			string libPath = Path.Combine (XABuildPaths.TestAssemblyOutputDirectory, MonoAndroidHelper.ArchToRid (arch), JniPreloadSourceLibraryName);
			Assert.IsTrue (File.Exists (libPath), $"Native library '{libPath}' does not exist.");

			foreach (string lib in libNames) {
				string abi = MonoAndroidHelper.ArchToAbi (arch);
				proj.OtherBuildItems.Add (
					new AndroidItem.AndroidNativeLibrary ($"native/{abi}/{lib}") {
						BinaryContent = () => File.ReadAllBytes (libPath),
						MetadataValues = $"Link={abi}/{lib}",
					}
				);
			}
		}
	}

	[TestMethod]
	[CombinatorialData]
	public void NativeLibraryJniPreload_IgnoreAll_PreservesRequired ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
	{
		EnvironmentHelper.JniPreloads preloads = NativeLibraryJniPreload_CommonInitAndGetPreloads (
			runtime,
			(XamarinAndroidApplicationProject proj, AndroidTargetArch[] supportedArches) => {
				proj.SetProperty ("AndroidIgnoreAllJniPreload", "true");
			}
		);

		// With `$(AndroidIgnoreAllJniPreload)=true` we still must have the defaults in the generated code.
		NativeLibraryJniPreload_VerifyDefaults (preloads);
	}

	[TestMethod]
	[CombinatorialData]
	public void NativeLibraryJniPreload_DefaultsWork ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
	{
		EnvironmentHelper.JniPreloads preloads = NativeLibraryJniPreload_CommonInitAndGetPreloads (runtime);
		NativeLibraryJniPreload_VerifyDefaults (preloads);
	}

	void NativeLibraryJniPreload_VerifyDefaults (EnvironmentHelper.JniPreloads preloads)
	{
		NativeLibraryJniPreload_VerifyLibs (preloads, additionalLibs: null);
	}

	void NativeLibraryJniPreload_VerifyLibs (EnvironmentHelper.JniPreloads preloads, List<string>? additionalLibs, int expectedStride = ExpectedJniPreloadIndexStride)
	{
		int numberOfLibs = 1;
		if (additionalLibs != null) {
			numberOfLibs += additionalLibs.Count;
		}

		int ExpectedEntryCount = expectedStride * numberOfLibs;
		Assert.IsTrue (preloads.IndexStride == (uint)expectedStride, $"JNI preloads index stride should be {expectedStride}, was {preloads.IndexStride} instead. Source file: {preloads.SourceFile}");
		Assert.IsTrue (preloads.Entries.Count == ExpectedEntryCount, $"JNI preloads index entry count should be {ExpectedEntryCount}, was {preloads.Entries.Count} instead. Source file: {preloads.SourceFile}");

		// DSO cache entries are sorted based on their name's CRC32 hash, which
		// won't change but builds may add/remove libraries and, thus, change the indexes after
		// sorting. For that reason we don't verify the index values and use them just for reporting.
		//
		// Also, all the entries will point to the same library name. Name variations aren't
		// stored directly in the DSO cache, just their hashes which are used for lookup at run time.
		//
		// We use a Dictionary<> here because there might be more libraries to preload in the future.
		var expectedLibNames = new Dictionary<string, uint> (StringComparer.Ordinal) {
			{ "libSystem.Security.Cryptography.Native.Android.so", 0 },
		};

		if (additionalLibs != null) {
			foreach (string extraLib in additionalLibs) {
				expectedLibNames.Add (extraLib, 0);
			}
		}

		for (int i = 0; i < preloads.Entries.Count; i++) {
			EnvironmentHelper.JniPreloadsEntry entry = preloads.Entries[i];
			Assert.AreEqual (preloads.Entries [i - i % expectedStride].LibraryName, entry.LibraryName,
				"A JNI preload group must not assign its handle to another library's aliases.");
			Assert.IsFalse (entry.LibraryName == "libmonodroid.so", $"JNI preloads entry at index {i} refers to the .NET for Android native runtime. It must never be preloaded. Source file: {preloads.SourceFile}");
			Assert.IsTrue (expectedLibNames.ContainsKey (entry.LibraryName), $"JNI preloads entry at index {i}, referring to library at DSO cache index {entry.Index} has unexpected name '{entry.LibraryName}';  Source file: {preloads.SourceFile}");
			expectedLibNames[entry.LibraryName]++;
		}

		foreach (var kvp in expectedLibNames) {
			Assert.IsTrue (kvp.Value == expectedStride, $"JNI preloads entry '{kvp.Key}' should have {expectedStride} instances, it had {kvp.Value} instead. Source file: {preloads.SourceFile}");
		}
	}

	EnvironmentHelper.JniPreloads NativeLibraryJniPreload_CommonInitAndGetPreloads (AndroidRuntime runtime, Action<XamarinAndroidApplicationProject, AndroidTargetArch[]>? configureProject = null)
	{
		const bool isRelease = true;
		AndroidTargetArch[] supportedArches = new [] {
			AndroidTargetArch.Arm64,
			AndroidTargetArch.X86_64,
		};

		var proj = new XamarinAndroidApplicationProject {
			IsRelease = isRelease,
		};
		proj.SetRuntime (runtime);
		proj.SetRuntimeIdentifiers (supportedArches);
		configureProject?.Invoke (proj, supportedArches);

		using var builder = CreateApkBuilder ();
		Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

		string objDirPath = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
		return EnvironmentHelper.ReadCoreClrBootstrap (objDirPath).Preloads;
	}
}
