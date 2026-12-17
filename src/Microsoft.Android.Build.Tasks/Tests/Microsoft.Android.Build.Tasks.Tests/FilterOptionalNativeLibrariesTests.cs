#nullable enable
using System.IO;
using Microsoft.Android.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Build.Tests;

[TestClass]
public class FilterOptionalNativeLibrariesTests
{
	[TestMethod]
	public void KeepsLibrariesWithManagedOrNativeReferences ()
	{
		var directory = Directory.CreateTempSubdirectory ("optional-native-libraries");
		try {
			string source = Path.Combine (directory.FullName, "library.c");
			string library = Path.Combine (directory.FullName, "liboptional.so");
			string dependent = Path.Combine (directory.FullName, "libdependent.so");
			string report = Path.Combine (directory.FullName, "pinvokes.json");
			File.WriteAllText (source, "int optional(void) { return 1; }");
			NativeToolTestHelper.Run ("clang", "--target=aarch64-linux-android24", "-shared", "-nostdlib",
				"-Wl,-soname,libalias.so", "-o", library, source);
			File.WriteAllText (source, "extern int optional(void); int use(void) { return optional(); }");
			NativeToolTestHelper.Run ("clang", "--target=aarch64-linux-android24", "-shared", "-nostdlib",
				"-o", dependent, source, library);

			var asset = new TaskItem (library);
			asset.SetMetadata ("Abi", "arm64-v8a");
			asset.SetMetadata ("NuGetPackageId", "Test.Package");
			asset.SetMetadata ("AndroidPInvokeReport", report);
			var optional = new TaskItem ("liboptional.so");
			optional.SetMetadata ("PackageId", "Test.Package");
			var root = new TaskItem (dependent);
			root.SetMetadata ("Abi", "arm64-v8a");

			Assert.AreSequenceEqual (new [] { asset }, Filter (), "Missing report.");
			File.WriteAllText (report, """[{"moduleName":null}]""");
			Assert.AreSequenceEqual (new [] { asset }, Filter (), "Invalid report.");
			File.WriteAllText (report, """[{"moduleName":"optional"}]""");
			Assert.AreSequenceEqual (new [] { asset }, Filter (), "Managed import by short name.");
			File.WriteAllText (report, "[]");
			Assert.AreSequenceEqual (new [] { asset }, Filter (root), "ELF dependency by SONAME.");
			root.SetMetadata ("Abi", "x86_64");
			Assert.IsEmpty (Filter (root), "A dependency from another ABI must not prevent omission.");
			root.SetMetadata ("Abi", "arm64-v8a");
			File.WriteAllText (dependent, "Not an ELF file.");
			Assert.AreSequenceEqual (new [] { asset }, Filter (root), "Unreadable native dependencies.");

			ITaskItem [] Filter (params ITaskItem [] otherLibraries)
			{
				var task = new FilterOptionalNativeLibraries {
					BuildEngine = new MockBuildEngine (TextWriter.Null),
					Libraries = [asset],
					OptionalLibraries = [optional],
					OtherLibraries = otherLibraries,
				};
				Assert.IsTrue (task.Execute ());
				return task.KeptLibraries;
			}
		} finally {
			directory.Delete (recursive: true);
		}
	}

	[TestMethod]
	public void KeepsManagedDllSoLibraryForManagedPInvoke ()
	{
		var directory = Directory.CreateTempSubdirectory ("optional-native-library-alias");
		try {
			string source = Path.Combine (directory.FullName, "library.c");
			string library = Path.Combine (directory.FullName, "libmanaged.dll.so");
			string report = Path.Combine (directory.FullName, "pinvokes.json");
			File.WriteAllText (source, "int managed(void) { return 1; }");
			NativeToolTestHelper.Run ("clang", "--target=aarch64-linux-android24", "-shared", "-nostdlib",
				"-Wl,-soname,libmanaged.dll.so", "-o", library, source);
			File.WriteAllText (report, """[{"moduleName":"managed"}]""");

			var asset = new TaskItem (library);
			asset.SetMetadata ("Abi", "arm64-v8a");
			asset.SetMetadata ("NuGetPackageId", "Test.Package");
			asset.SetMetadata ("AndroidPInvokeReport", report);
			var optional = new TaskItem ("libmanaged.dll.so");
			optional.SetMetadata ("PackageId", "Test.Package");
			var task = new FilterOptionalNativeLibraries {
				BuildEngine = new MockBuildEngine (TextWriter.Null),
				Libraries = [asset],
				OptionalLibraries = [optional],
			};

			Assert.IsTrue (task.Execute ());
			Assert.AreSequenceEqual (new [] { asset }, task.KeptLibraries);
		} finally {
			directory.Delete (recursive: true);
		}
	}
}
