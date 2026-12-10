#nullable enable

using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with other AndroidMavenLibrary tests.
		public void KotlinExtensionProperties ()
		{
			// kotlinx.coroutines has `val CoroutineScope.isActive: Boolean` in `CoroutineScopeKt`.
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
					  <remove-node path="/api/package/interface[@name != 'CoroutineScope']" />
					  <remove-node path="/api/package/class[@name != 'CoroutineScopeKt']" />
					</metadata>
					""",
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							using Kotlinx.Coroutines;

							static class Usage
							{
								static bool Property (ICoroutineScope scope) => scope.IsActive;
								static bool Method (ICoroutineScope scope) => CoroutineScopeKt.IsActive (scope);
							}
							""",
					},
				},
			};

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var cs_file = builder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Kotlinx.Coroutines.CoroutineScopeKt.cs"));
			var code = File.ReadAllText (cs_file);
			Assert.Contains ("extension (global::Kotlinx.Coroutines.ICoroutineScope obj) {", code);
			Assert.Contains ("public bool IsActive {", code);
		}
	}
}
