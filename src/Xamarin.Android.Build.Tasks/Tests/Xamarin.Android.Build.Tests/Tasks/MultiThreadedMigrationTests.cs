#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Mono.Cecil;
using NUnit.Framework;
using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestFixture]
	public class MultiThreadedMigrationTests
	{
		[TestCase ("activity", ".First")]
		[TestCase ("activity-alias", ".First")]
		[TestCase ("service", null)]
		public void GetAndroidActivityNamePreservesLauncherSelection (string elementName, string? expected)
		{
			var directory = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
			Directory.CreateDirectory (directory);
			try {
				XNamespace android = "http://schemas.android.com/apk/res/android";
				XElement Launcher (string element, string? name) =>
					new XElement (element,
						name == null ? null : new XAttribute (android + "name", name),
						new XElement ("intent-filter",
							new XElement ("category", new XAttribute (android + "name", "android.intent.category.LAUNCHER"))));
				var application = new XElement ("application",
					elementName == "activity" ? Launcher ("activity-alias", ".EarlierAlias") : null,
					Launcher (elementName, "mono.android.__FastDevLauncher"),
					Launcher (elementName, null),
					Launcher (elementName, ""),
					new XElement (elementName, new XAttribute (android + "name", ".NotALauncher")),
					Launcher (elementName, ".First"),
					Launcher (elementName, ".Second"));
				new XDocument (new XElement ("manifest", application))
					.Save (Path.Combine (directory, "AndroidManifest.xml"));
				var task = new GetAndroidActivityName {
					BuildEngine = new MockBuildEngine (TextWriter.Null),
					TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
					ManifestFile = "AndroidManifest.xml",
				};
				Assert.IsTrue (task.Execute ());
				Assert.AreEqual (expected, task.ActivityName);
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[Test]
		public void ReadLibraryProjectImportsCacheUsesProjectDirectory ()
		{
			var directory = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
			Directory.CreateDirectory (directory);
			try {
				var cacheFile = Path.GetRandomFileName ();
				File.WriteAllText (Path.Combine (directory, cacheFile), "<Paths><Jars><Jar>a.jar</Jar></Jars></Paths>");
				var task = new ReadLibraryProjectImportsCache {
					BuildEngine = new MockBuildEngine (TextWriter.Null),
					TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
					CacheFile = cacheFile,
				};
				Assert.IsTrue (task.Execute ());
				Assert.AreEqual ("a.jar", task.Jars?.Single ().ItemSpec);
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[TestCase ("")]
		[TestCase ("missing.xml")]
		public void ReadLibraryProjectImportsCacheMissingFile (string cacheFile)
		{
			var task = new ReadLibraryProjectImportsCache {
				BuildEngine = new MockBuildEngine (TextWriter.Null),
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (
					Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ()), new Dictionary<string, string> ()),
				CacheFile = cacheFile,
			};
			Assert.IsTrue (task.Execute ());
			Assert.IsNull (task.Jars);
		}

		[Test]
		public void MigratedTasksHaveDirectAttribute ()
		{
			string [] assemblies = [
				"Microsoft.Android.Build.BaseTasks.dll",
				"Xamarin.Android.Build.Tasks.dll",
				"Xamarin.Android.Build.Debugging.Tasks.dll",
				"Xamarin.Installer.Build.Tasks.dll",
				Path.Combine ("net", "Microsoft.Android.Build.Tasks.dll"),
			];
			using var resolver = new DefaultAssemblyResolver ();
			resolver.AddSearchDirectory (TestEnvironment.AndroidMSBuildDirectory);
			resolver.AddSearchDirectory (Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "net"));
			resolver.AddSearchDirectory (TestContext.CurrentContext.TestDirectory);
			resolver.AddSearchDirectory (RuntimeEnvironment.GetRuntimeDirectory ());
			int migratedTasks = 0;
			foreach (var name in assemblies) {
				using var assembly = AssemblyDefinition.ReadAssembly (
					Path.Combine (TestEnvironment.AndroidMSBuildDirectory, name),
					new ReaderParameters { AssemblyResolver = resolver });
				foreach (var type in assembly.MainModule.GetTypes ()) {
					bool marked = type.CustomAttributes.Any (a => a.AttributeType.FullName == typeof (MSBuildMultiThreadableTaskAttribute).FullName);
					if (type.IsAbstract) {
						Assert.IsFalse (marked, $"{type.FullName} is abstract and must not declare MSBuildMultiThreadableTaskAttribute.");
						continue;
					}
					var baseTypes = GetBaseTypes (type).ToArray ();
					if (baseTypes.Contains (typeof (MultithreadedAndroidTask).FullName)) {
						migratedTasks++;
						Assert.IsTrue (marked, $"{type.FullName} must declare MSBuildMultiThreadableTaskAttribute directly.");
					}
					if (marked) {
						Assert.IsFalse (baseTypes.Contains (typeof (AndroidTask).FullName) ||
							baseTypes.Contains (typeof (AsyncTask).FullName) ||
							baseTypes.Contains (typeof (AndroidToolTask).FullName),
							$"{type.FullName} must not use a base that captures the process working directory.");
					}
				}
			}
			Assert.Greater (migratedTasks, 0, "No migrated tasks were found in the SDK task assemblies.");
		}

		static IEnumerable<string> GetBaseTypes (TypeDefinition type)
		{
			for (TypeReference? baseType = type.BaseType; baseType != null;) {
				yield return baseType.FullName;
				if (baseType.FullName == "System.Object")
					yield break;
				var definition = baseType.Resolve () ?? throw new InvalidOperationException ($"Unable to resolve {baseType.FullName}.");
				baseType = definition.BaseType;
			}
		}
	}
}
