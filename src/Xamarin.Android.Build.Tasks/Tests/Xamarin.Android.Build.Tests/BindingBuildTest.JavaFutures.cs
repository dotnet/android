using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void JavaFuturesAsTasks ()
		{
			// concurrent-futures has a real Java `ListenableFuture` API: `static <T> ListenableFuture<T> getFuture(Resolver<T>)`.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.concurrent:concurrent-futures");
			library.Metadata.Add ("Version", "1.2.0");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.Google.Guava.ListenableFuture", Version = "1.0.0.32" },
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Concurrent.Futures.CallbackToFutureAdapter.cs")));
			Assert.Contains ("public static global::System.Threading.Tasks.Task<global::Java.Lang.Object> GetFutureAsync (", code);
			Assert.Contains ("return global::__JavaFutures.AsTask<global::Java.Lang.Object> (() => GetFuture (", code);
		}
	}
}
