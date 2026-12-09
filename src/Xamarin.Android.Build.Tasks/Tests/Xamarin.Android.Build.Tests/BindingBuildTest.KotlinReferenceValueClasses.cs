using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest
	{
		[TestMethod]
		[DoNotParallelize]
		public void KotlinReferenceValueClasses ()
		{
			// DeviceFontFamilyName wraps a String and checks it in constructor-impl.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.compose.ui:ui-text-android");
			library.Metadata.Add ("Version", "1.12.1");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");
			var project = new XamarinAndroidBindingProject {
				Jars = { library },
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name!='androidx.compose.ui.text.font']" />
					  <remove-node path="/api/package[@name='androidx.compose.ui.text.font']/*[@name!='DeviceFontFamilyName']" />
					</metadata>
					""",
			};
			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (project), "Binding build should succeed.");
			var source = File.ReadAllText (builder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Compose.UI.Text.Font.DeviceFontFamilyName.cs")));
			Assert.Contains ("readonly partial struct DeviceFontFamilyName", source);
			Assert.Contains ("\"constructor-impl\", \"(Ljava/lang/String;)Ljava/lang/String;\"", source);
		}
	}
}
