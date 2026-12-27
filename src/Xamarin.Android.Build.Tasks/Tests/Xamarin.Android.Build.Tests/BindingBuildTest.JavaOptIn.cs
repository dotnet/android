using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void JavaOptInMarkersAsExperimental ()
		{
			// In androidx.camera:camera-core, the Java method ImageProxy.getImage () has the
			// androidx @ExperimentalGetImage opt-in marker.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.camera:camera-core");
			library.Metadata.Add ("Version", "1.6.2");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				// The rest of camera-core needs the metadata fixes of dotnet/android-libraries; keep only ImageProxy.
				// Remove getImageInfo (), because ImageInfo is removed.
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package/*[not(@name='ImageProxy' or @name='ImageProxy.PlaneProxy' or @name='ExperimentalGetImage')]" />
					  <remove-node path="/api/package[@name='androidx.camera.core']/interface[@name='ImageProxy']/method[@name='getImageInfo']" />
					</metadata>
					""",
			};

			using var b = CreateDllBuilder ();
			// The build fails if the generated code uses its own [Experimental] members without suppressing the diagnostics.
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (Directory.GetFiles (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src")), "*.IImageProxy.cs").Single ());
			Assert.MatchesRegex (@"\[global::System\.Diagnostics\.CodeAnalysis\.Experimental \(""ExperimentalGetImage""\)\]\s+global::Android\.Media\.Image\?? Image", code);
		}
	}
}
