#nullable enable

using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest
	{
		[TestMethod]
		[DoNotParallelize]
		public void AndroidMavenLibrary_KotlinValueClassLists ()
		{
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.compose.ui:ui-graphics-android");
			library.Metadata.Add ("Version", "1.12.1");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");
			var project = new XamarinAndroidBindingProject {
				Jars = { library },
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name!='androidx.compose.ui.graphics']" />
					  <remove-node path="/api/package[@name='androidx.compose.ui.graphics']/*[@name!='Color' and @name!='Brush' and @name!='Brush.Companion']" />
					  <remove-node path="/api/package/class[@name='Brush.Companion']/method[not(starts-with(@name, 'horizontalGradient'))]" />
					</metadata>
					""",
			};
			using var builder = CreateDllBuilder (Path.Combine ("temp", TestName));
			Assert.IsTrue (builder.Build (project), "Compose graphics binding should build.");
			var companion = File.ReadAllText (builder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Compose.UI.Graphics.Brush.cs")));
			Assert.Contains ("IList<global::Androidx.Compose.UI.Graphics.Color>", companion);
			Assert.Contains ("Color.ToLocalJniListHandle (colors)", companion);
		}
	}
}
