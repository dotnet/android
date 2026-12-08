#nullable enable

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest
	{
		[TestMethod]
		[DoNotParallelize] // All tests download androidx.core:core into the same Maven cache
		public void JavaFunctionalInterfacesAsDelegates ()
		{
			// androidx.core.util.Consumer is in this binding; java.lang.Runnable and android.os.Handler.Callback are in Mono.Android.
			var library = new BuildItem ("AndroidMavenLibrary", "androidx.core:core");
			library.Metadata.Add ("Version", "1.9.0");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			library.Metadata.Add ("VerifyDependencies", "false");

			var proj = new XamarinAndroidBindingProject {
				Jars = { library },
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package/class[@name != 'HandlerCompat']" />
					  <remove-node path="/api/package/interface[@name != 'Consumer' and @name != 'OnNewIntentProvider']" />
					</metadata>
					""",
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							using Android.OS;
							using Androidx.Core.App;
							using Androidx.Core.OS;

							static class Usage
							{
								static void Use (Handler handler, Looper looper, IOnNewIntentProvider provider)
								{
									HandlerCompat.PostDelayed (handler, () => { }, null, 0);
									HandlerCompat.CreateAsync (looper, message => true);
									System.Action<Java.Lang.Object> listener = intent => { };
									provider.AddOnNewIntentListener (listener);
									provider.RemoveOnNewIntentListener (listener);
								}
							}
							""",
					},
				},
			};

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
		}
	}
}
