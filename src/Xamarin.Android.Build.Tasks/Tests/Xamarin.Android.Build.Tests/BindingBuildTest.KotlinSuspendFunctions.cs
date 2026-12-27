using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinSuspendFunctionsAsTasks ()
		{
			// kotlinx-coroutines-android has a real Kotlin `suspend` API: `suspend fun awaitFrame(): Long`.
			var library = new BuildItem ("AndroidMavenLibrary", "org.jetbrains.kotlinx:kotlinx-coroutines-android");
			library.Metadata.Add ("Version", "1.10.2");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core.Jvm", Version = "1.10.2.3" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Kotlinx.Coroutines.Android.HandlerDispatcherKt.cs")));
			Assert.Contains ("public static global::System.Threading.Tasks.Task<long> AwaitFrameAsync (global::System.Threading.CancellationToken cancellationToken = default)", code);

			// The binding references kotlinx.coroutines, so cancellation uses a `Job`.
			var helper = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "__KotlinCoroutines__.cs")));
			Assert.Contains ("JobKt.Job (null)", helper);
		}
	}
}
