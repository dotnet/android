using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinDataClassDeconstruct ()
		{
			// androidx.paging:paging-common-jvm has `data class LoadStates (val refresh: LoadState, val prepend: LoadState, val append: LoadState)`
			// and the generic `data class PagingSource.LoadResult.Page<Key, Value> (val data: List<Value>, val prevKey: Key?, ...)`.
			var paging = new BuildItem ("AndroidMavenLibrary", "androidx.paging:paging-common-jvm");
			paging.Metadata.Add ("Version", "3.3.6");
			paging.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { paging },
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.Annotation.Jvm", Version = "1.10.0.1" },
					new Package { Id = "Xamarin.AndroidX.Arch.Core.Common", Version = "2.2.0.21" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core", Version = "1.11.0.1" },
				},
				// Remove types that do not compile in a raw binding; they are not data classes.
				MetadataXml = """
					<metadata>
						<remove-node path="/api/package[@name='androidx.paging']/*[@name='PagedList' or @name='ContiguousPagedList' or @name='ItemSnapshotList' or @name='PagingSourceFactory' or @name='InvalidatingPagingSourceFactory' or starts-with(@name, 'PagingSource.LoadParams.')]" />
					</metadata>
					""",
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Paging.LoadStates.cs")));
			Assert.Contains ("public void Deconstruct (out global::Androidx.Paging.LoadState refresh, out global::Androidx.Paging.LoadState prepend, out global::Androidx.Paging.LoadState append)", code);

			code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Paging.PagingSource.cs")));
			Assert.Contains ("public void Deconstruct (out global::System.Collections.IList data, out global::Java.Lang.Object prevKey, out global::Java.Lang.Object nextKey, out int itemsBefore, out int itemsAfter)", code);
		}
	}
}
