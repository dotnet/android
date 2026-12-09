using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void KotlinCompanionMembers ()
		{
			// okio has `Timeout.Companion.minTimeout ()`.
			var okio = new BuildItem ("AndroidMavenLibrary", "com.squareup.okio:okio-jvm");
			okio.Metadata.Add ("Version", "3.18.2");
			okio.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);

			// Most of okio does not bind without more Metadata.xml fixes, so keep only `Timeout`.
			var proj = new XamarinAndroidBindingProject {
				Jars = { okio },
				PackageReferences = {
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
				},
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name!='okio']" />
					  <remove-node path="/api/package[@name='okio']/*[@name!='Timeout' and @name!='Timeout.Companion']" />
					</metadata>
					""",
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var timeout = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Okio.Timeout.cs")));
			Assert.Contains ("public static long MinTimeout (long aNanos, long bNanos)", timeout);
		}
	}
}
