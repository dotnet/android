#nullable enable

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest
	{
		[TestMethod]
		[DoNotParallelize]
		public void KotlinAsyncSuspendLambdas ()
		{
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.datastore:datastore-preferences-core-jvm");
			library.Metadata.Add ("Version", "1.2.1");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			// This compile-only test needs the DataStore interface, not its storage implementations.
			library.Metadata.Add ("VerifyDependencies", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.AndroidX.DataStore.Core", Version = "1.0.0.2" },
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core.Jvm", Version = "1.10.2.3" },
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
				MetadataXml = """
					<metadata>
						<remove-node path="/api/package[starts-with(@name, 'androidx.datastore.preferences') and @name != 'androidx.datastore.preferences.core']" />
						<remove-node path="/api/package[@name='androidx.datastore.preferences.core']/class[@name='PreferencesFileSerializer']" />
					</metadata>
					""",
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							using System.Threading.Tasks;

							static class Usage
							{
								static Task<Androidx.Datastore.Preferences.Core.Preferences> ClearAsync (AndroidX.DataStore.Core.IDataStore store) =>
									Androidx.Datastore.Preferences.Core.PreferencesKt.EditAsync (store, async (preferences, token) => {
										await Task.Delay (1, token);
										preferences.Clear ();
									});

								static Task<Androidx.Datastore.Preferences.Core.Preferences> Clear (AndroidX.DataStore.Core.IDataStore store) =>
									Androidx.Datastore.Preferences.Core.PreferencesKt.EditAsync (store, preferences => preferences.Clear ());
							}
							""",
					},
				},
			};

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
		}
	}
}
