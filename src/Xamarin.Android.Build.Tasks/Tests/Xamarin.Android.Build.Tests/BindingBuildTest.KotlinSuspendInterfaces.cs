#nullable enable

using System.IO;
using System.Text;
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

		[TestMethod]
		[DoNotParallelize]
		public void KotlinSuspendInterfaceWithGenericBaseFromReferencedBinding ()
		{
			var path = Path.Combine ("temp", TestName);
			var genericBase = new XamarinAndroidBindingProject {
				ProjectName = "GenericBase",
				AndroidJavaSources = {
					new AndroidItem.AndroidJavaSource ("Callback.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example.generic;
							public interface Callback<T> {
								void onResult(T value);
							}
							""",
					},
					new AndroidItem.AndroidJavaSource ("StringCallback.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example.generic;
							public interface StringCallback extends PackagePrivateCallback { }
							""",
					},
					new AndroidItem.AndroidJavaSource ("PackagePrivateCallback.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example.generic;
							interface PackagePrivateCallback extends Callback<String> { }
							""",
					},
				},
			};
			var suspendBinding = new XamarinAndroidBindingProject {
				ProjectName = "SuspendBinding",
				PackageReferences = { new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.0.1" } },
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name != 'com.example.suspend']" />
					  <remove-node path="/api/package/class" />
					  <remove-node path="/api/package/interface[@name != 'Loader']" />
					  <attr path="/api/package[@name='com.example.suspend']/interface[@name='Loader']/method[@name='load']" name="kotlin-suspend-return-type">kotlin/String</attr>
					</metadata>
					""",
				AndroidJavaSources = {
					new AndroidItem.AndroidJavaSource ("Loader.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example.suspend;
							public interface Loader extends com.example.generic.StringCallback {
								Object load(kotlin.coroutines.Continuation<? super String> continuation);
							}
							""",
					},
				},
			};
			suspendBinding.AddReference (genericBase);
			var app = new XamarinAndroidApplicationProject {
				ProjectName = "GenericBaseApp",
				Sources = {
					new BuildItem.Source ("ConsumeLoader.cs") {
						TextContent = () => """
							using Com.Example.Suspend;

							static class ConsumeLoader
							{
								public static void Load (ILoader loader) => _ = loader.LoadAsync ();
							}
							""",
					},
				},
			};
			app.AddReference (suspendBinding);

			using var genericBaseBuilder = CreateDllBuilder (Path.Combine (path, genericBase.ProjectName));
			using var suspendBindingBuilder = CreateDllBuilder (Path.Combine (path, suspendBinding.ProjectName));
			using var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName));
			Assert.IsTrue (genericBaseBuilder.Build (genericBase), "Generic base binding should build.");
			Assert.IsTrue (suspendBindingBuilder.Build (suspendBinding), "Suspend binding should build against the generic base binding.");
			Assert.IsTrue (appBuilder.Build (app), "The consuming app should build with the referenced generic base.");
		}
	}
}
