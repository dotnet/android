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
		public void KotlinOptInMarkersAsExperimental ()
		{
			// androidx.compose.ui:ui-unit has members marked with its @ExperimentalUnitApi opt-in marker.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.compose.ui:ui-unit-android");
			library.Metadata.Add ("Version", "1.12.1");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
			};

			using var b = CreateDllBuilder ();
			// The build fails if the generated code uses its own [Experimental] members without suppressing the diagnostics.
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = string.Concat (Directory.GetFiles (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src")), "*.cs").Select (File.ReadAllText));
			Assert.Contains ("[global::System.Diagnostics.CodeAnalysis.Experimental (\"ExperimentalUnitApi\"", code);
		}
	}
}
