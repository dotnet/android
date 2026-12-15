#nullable enable

using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with other AndroidMavenLibrary tests.
		public void KotlinFunInterfacesAsDelegates ()
		{
			// kotlinx.coroutines.DisposableHandle is a fun interface with a single dispose() method.
			var library = new BuildItem ("AndroidMavenLibrary", "org.jetbrains.kotlinx:kotlinx-coroutines-core-jvm");
			library.Metadata.Add ("Version", "1.10.2");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
				// StdLib supplies a newer annotations jar; this test binds no annotation types.
				OtherBuildItems = { new BuildItem ("AndroidIgnoredJavaDependency", "org.jetbrains:annotations:23.0.0") },
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package/interface[@name != 'DisposableHandle' and @name != 'SelectInstance']" />
					  <remove-node path="/api/package/class" />
					  <remove-node path="/api/package/interface[@name = 'SelectInstance']/method[@name != 'disposeOnCompletion']" />
					  <attr path="/api/package/interface[@name = 'DisposableHandle']" name="deprecated">Old callback interface</attr>
					</metadata>
					""",
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							// SelectInstance is marked with Kotlin `@InternalCoroutinesApi`, which becomes `[Experimental]`.
							#pragma warning disable InternalCoroutinesApi
							using Kotlinx.Coroutines.Selects;

							static class Usage
							{
								static void DisposeOnCompletion (ISelectInstance instance, System.Action action) =>
									instance.DisposeOnCompletion (action);
							}
							""",
					},
				},
			};

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			Assert.IsFalse (builder.LastBuildOutput.Any (line => line.Contains ("__FunctionalInterfaces__.cs") && line.Contains ("warning CS0618")),
				"The adapter must not add obsolete type warnings.");
		}
	}
}
