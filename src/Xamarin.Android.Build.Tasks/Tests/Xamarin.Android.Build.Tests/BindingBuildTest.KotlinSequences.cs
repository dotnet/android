using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinSequencesAsEnumerables ()
		{
			// core-ktx has `val ViewGroup.children: Sequence<View>`.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.core:core-ktx");
			library.Metadata.Add ("Version", "1.9.0");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name!='androidx.core.view']" />
					  <remove-node path="/api/package[@name='androidx.core.view']/*[@name!='ViewGroupKt']" />
					</metadata>
					""",
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "AndroidX.Core.View.ViewGroupKt.cs")));
			Assert.Contains ("public static global::System.Collections.Generic.IEnumerable<global::Android.Views.View> GetChildrenAsEnumerable (global::Android.Views.ViewGroup", code);
		}
	}
}
