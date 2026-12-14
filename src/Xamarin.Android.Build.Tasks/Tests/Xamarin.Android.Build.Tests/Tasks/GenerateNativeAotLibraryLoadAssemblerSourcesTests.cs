using System.IO;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using NUnit.Framework;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;

namespace Xamarin.Android.Build.Tests;

[TestFixture]
[Parallelizable (ParallelScope.Children)]
public class GenerateNativeAotLibraryLoadAssemblerSourcesTests : BaseTest
{
	// https://github.com/dotnet/android/issues/10613
	[Test]
	public void Execute_ReleasesAssemblies ()
	{
		var path = Path.Combine (Root, "temp", TestName);
		var linkedDir = Path.Combine (path, "linked");
		Directory.CreateDirectory (linkedDir);
		var source = typeof (AndroidSdkInfo).Assembly.Location;
		var assembly = Path.Combine (linkedDir, Path.GetFileName (source));
		File.Copy (source, assembly, overwrite: true);
		var bytes = File.ReadAllBytes (source);

		var assemblyItem = new TaskItem (assembly);
		assemblyItem.SetMetadata ("RuntimeIdentifier", "android-arm64");
		var outputItem = new TaskItem (Path.Combine (path, "jni_init_funcs.arm64-v8a.ll"));
		outputItem.SetMetadata ("Abi", "arm64-v8a");

		var task = new GenerateNativeAotLibraryLoadAssemblerSources {
			BuildEngine = new MockBuildEngine (TestContext.Out),
			ResolvedAssemblies = new ITaskItem [] { assemblyItem },
			OutputSources = new ITaskItem [] { outputItem },
		};
		Assert.IsTrue (task.Execute (), "Task should succeed.");

		// ILLink truncates and rewrites linked assemblies. On Windows, this fails while a memory-mapped view is open.
		Assert.DoesNotThrow (() => File.WriteAllBytes (assembly, bytes));
	}
}
