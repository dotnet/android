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
		public void KotlinChannelsAsAsyncEnumerables ()
		{
			var library = new BuildItem ("AndroidMavenLibrary", "org.jetbrains.kotlinx:kotlinx-coroutines-core-jvm");
			library.Metadata.Add ("Version", "1.10.2");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = {
					new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" },
					new Package { Id = "Xamarin.KotlinX.Coroutines.Core.Jvm", Version = "1.10.2.3" },
				},
				MetadataXml = """
					<metadata>
						<remove-node path="/api/package[@name!='kotlinx.coroutines.channels']" />
						<remove-node path="/api/package/*[@name!='ProduceKt']" />
					</metadata>
					""",
			};
			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (builder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Kotlinx.Coroutines.Channels.ProduceKt.cs")));
			Assert.Contains ("IAsyncEnumerable<global::Java.Lang.Object> ProduceAsAsyncEnumerable", code);
			var helper = File.ReadAllText (builder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "__KotlinCoroutines__.cs")));
			Assert.Contains ("channel.Iterator ()", helper);
		}
	}
}
