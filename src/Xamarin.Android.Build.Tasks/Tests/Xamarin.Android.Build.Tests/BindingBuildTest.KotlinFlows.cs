using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinFlowsAsAsyncEnumerables ()
		{
			// datastore-core has a real Kotlin `Flow` property: `val data: Flow<T>` on `interface DataStore<T>`.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.datastore:datastore-core-android");
			library.Metadata.Add ("Version", "1.2.1");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core.Jvm", Version = "1.10.2.3" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Datastore.Core.IDataStore.cs")));
			Assert.Contains ("public static global::System.Collections.Generic.IAsyncEnumerable<global::Java.Lang.Object> DataAsAsyncEnumerable (this global::Androidx.Datastore.Core.IDataStore self, global::System.Threading.CancellationToken cancellationToken = default)", code);
		}
	}
}
