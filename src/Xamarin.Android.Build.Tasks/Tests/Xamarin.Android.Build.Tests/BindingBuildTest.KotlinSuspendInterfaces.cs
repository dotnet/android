#nullable enable

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest
	{
		[TestMethod]
		[DoNotParallelize]
		public void KotlinSuspendInterfaceImplementation ()
		{
			var library = new BuildItem ("AndroidMavenLibrary", "org.jetbrains.kotlinx:kotlinx-coroutines-core-jvm");
			library.Metadata.Add ("Version", "1.10.2");
			library.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
			var project = new XamarinAndroidBindingProject {
				Jars = { library },
				PackageReferences = { new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" } },
				OtherBuildItems = { new BuildItem ("AndroidIgnoredJavaDependency", "org.jetbrains:annotations:23.0.0") },
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name != 'kotlinx.coroutines.sync']" />
					  <remove-node path="/api/package/class" />
					  <remove-node path="/api/package/interface[@name != 'Mutex']" />
					  <remove-node path="/api/package/interface/method[@name = 'getOnLock']" />
					</metadata>
					""",
				Sources = {
					new BuildItem.Source ("ManagedMutex.cs") {
						TextContent = () => """
							using System.Threading;
							using System.Threading.Tasks;
							using Kotlinx.Coroutines.Sync;

							sealed class ManagedMutex : IMutexAsync
							{
								public override bool IsLocked => false;
								public override bool HoldsLock (Java.Lang.Object owner) => false;
								public override bool TryLock (Java.Lang.Object owner) => true;
								public override void Unlock (Java.Lang.Object owner) { }
								public override Task LockAsync (Java.Lang.Object owner, CancellationToken cancellationToken = default) =>
									Task.CompletedTask;
							}
							""",
					},
				},
			};
			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (project), "Binding with a managed suspend implementation should build.");
		}
	}
}
