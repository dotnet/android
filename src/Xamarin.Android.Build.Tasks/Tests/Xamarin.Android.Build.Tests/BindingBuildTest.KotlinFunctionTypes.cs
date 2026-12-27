using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinFunctionTypesAsDelegates ()
		{
			// DataStore has `suspend fun DataStore<Preferences>.edit(transform: suspend (MutablePreferences) -> Unit): Preferences`.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.datastore:datastore-preferences-core");
			library.Metadata.Add ("Version", "1.0.0");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.DataStore.Core", Version = "1.0.0.2" },
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core.Jvm", Version = "1.10.2.3" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
				// The jar contains generated protobuf classes that do not bind.
				MetadataXml = """<metadata><remove-node path="/api/package[starts-with(@name, 'androidx.datastore.preferences') and @name != 'androidx.datastore.preferences.core']" /></metadata>""",
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							static class Usage
							{
								static global::System.Threading.Tasks.Task<Androidx.Datastore.Preferences.Core.Preferences> Clear (AndroidX.DataStore.Core.IDataStore store) =>
									Androidx.Datastore.Preferences.Core.PreferencesKt.EditAsync (store, preferences => preferences.Clear ());
							}
							""",
					},
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
		}
	}
}
