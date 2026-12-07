using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinExtensionMethods ()
		{
			// androidx.datastore:datastore-core-jvm has `suspend fun <T> StorageConnection<T>.readData(): T` in `StorageConnectionKt`.
			var datastore = new BuildItem ("AndroidMavenLibrary", "androidx.datastore:datastore-core-jvm");
			datastore.Metadata.Add ("Version", "1.2.1");
			datastore.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { datastore },
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.Annotation.Jvm", Version = "1.10.0.1" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core", Version = "1.11.0.1" },
				},
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							using Androidx.Datastore.Core;

							static class Usage
							{
								static Java.Lang.Object Read (IStorageConnection connection, Kotlin.Coroutines.IContinuation continuation) =>
									connection.ReadData (continuation);

								static System.Threading.Tasks.Task<Java.Lang.Object> ReadAsync (IStorageConnection connection) =>
									connection.ReadDataAsync ();
							}
							""",
					},
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var cs_file = b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Datastore.Core.StorageConnectionKt.cs"));
			Assert.IsTrue (File.Exists (cs_file));
			Assert.Contains ("public static partial class StorageConnectionKtExtensions", File.ReadAllText (cs_file));
		}
	}
}
