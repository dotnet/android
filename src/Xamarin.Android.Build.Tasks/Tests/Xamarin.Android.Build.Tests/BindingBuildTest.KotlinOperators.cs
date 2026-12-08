using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinOperators ()
		{
			// okio has `operator fun Path.div (child: String): Path` and `Path.compareTo (other: Path): Int`.
			var okio = new BuildItem ("AndroidMavenLibrary", "com.squareup.okio:okio-jvm");
			okio.Metadata.Add ("Version", "3.18.2");
			okio.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			// Most of okio does not bind without more Metadata.xml fixes, so keep only `Path`.
			// The erased `Comparable` gives CS0535 without this change too, so remove it.
			var proj = new XamarinAndroidBindingProject {
				Jars = { okio },
				PackageReferences = {
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name!='okio']" />
					  <remove-node path="/api/package[@name='okio']/*[@name!='Path' and @name!='Path.Companion']" />
					  <remove-node path="/api/package[@name='okio']/class[@name='Path']/implements[@name='java.lang.Comparable']" />
					</metadata>
					""",
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							using Okio;

							static class Usage
							{
								static Path Child (Path path) => path / "child";

								static bool IsBefore (Path a, Path b) => a < b;
							}
							""",
					},
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var path = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Okio.Path.cs")));
			Assert.Contains ("public static global::Okio.Path operator / (global::Okio.Path left, string right)", path);
		}
	}
}
