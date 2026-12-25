#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Mono.Cecil;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class MultiThreadedMigrationTests
	{
		[TestMethod]
		[DataRow ("AndroidResource", true)]
		[DataRow ("AndroidResource", false)]
		[DataRow ("AndroidAsset", true)]
		public void RemoveUnknownFilesUsesProjectDirectory (string fileType, bool removeDirectories)
		{
			var directory = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
			var knownFile = Path.Combine ("intermediate", "keep", "nested", "known.txt");
			var unknownFile = Path.Combine ("intermediate", "remove", "unknown.txt");
			Directory.CreateDirectory (Path.Combine (directory, "intermediate", "keep", "nested"));
			Directory.CreateDirectory (Path.Combine (directory, "intermediate", "remove"));
			try {
				File.WriteAllText (Path.Combine (directory, knownFile), "known");
				File.WriteAllText (Path.Combine (directory, unknownFile), "unknown");
				File.SetAttributes (Path.Combine (directory, unknownFile), FileAttributes.ReadOnly);
				var task = new RemoveUnknownFiles {
					BuildEngine = new MockBuildEngine (TextWriter.Null),
					TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
					Files = [new TaskItem (Path.Combine ("intermediate", "keep", "..", "keep", "nested", "known.txt"))],
					Directories = ["intermediate", "missing"],
					FileType = fileType,
					RemoveDirectories = removeDirectories,
				};
				Assert.IsTrue (task.Execute ());
				Assert.AreEqual ("known", File.ReadAllText (Path.Combine (directory, knownFile)));
				Assert.IsFalse (File.Exists (Path.Combine (directory, unknownFile)));
				Assert.IsTrue (Directory.Exists (Path.Combine (directory, "intermediate", "keep", "nested")));
				Assert.AreEqual (!removeDirectories, Directory.Exists (Path.Combine (directory, "intermediate", "remove")));
				var removedFiles = task.RemovedFiles ?? throw new InvalidOperationException ("Missing removed files.");
				Assert.AreEqual (1, removedFiles.Length);
				var root = fileType == "AndroidAsset" ? "assets" : "res";
				Assert.AreEqual (unknownFile.Replace ("intermediate", root + Path.DirectorySeparatorChar), removedFiles [0].ItemSpec);
				var removedDirectories = task.RemovedDirectories ?? throw new InvalidOperationException ("Missing removed directories.");
				Assert.AreEqual (removeDirectories ? 1 : 0, removedDirectories.Length);
				if (removeDirectories)
					Assert.AreEqual (Path.Combine (directory, "intermediate", "remove"), removedDirectories [0].ItemSpec);
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[TestMethod]
		[DataRow ("")]
		[DataRow ("generated")]
		public void GenerateProguardConfigurationUsesProjectDirectory (string outputDirectory)
		{
			var directory = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
			Directory.CreateDirectory (directory);
			try {
				using var assembly = AssemblyDefinition.CreateAssembly (
					new AssemblyNameDefinition ("Library", new Version (1, 0)), "Library", ModuleKind.Dll);
				assembly.MainModule.AssemblyReferences.Add (
					new AssemblyNameReference ("Mono.Android", new Version (1, 0)));
				assembly.Write (Path.Combine (directory, "Library.dll"));
				var task = new GenerateProguardConfiguration {
					BuildEngine = new MockBuildEngine (TextWriter.Null),
					TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
					LinkedAssemblies = [new TaskItem ("Library.dll")],
					OutputFile = Path.Combine (outputDirectory, "proguard.cfg"),
				};
				Assert.IsTrue (task.Execute ());
				var output = Path.Combine (directory, task.OutputFile);
				Assert.AreEqual ($"# ACW for Library{Environment.NewLine}", File.ReadAllText (output));
				File.SetLastWriteTimeUtc (output, new DateTime (2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
				var timestamp = File.GetLastWriteTimeUtc (output);
				Assert.IsTrue (task.Execute ());
				Assert.AreEqual (timestamp, File.GetLastWriteTimeUtc (output));
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[TestMethod]
		[DataRow (true)]
		[DataRow (false)]
		public void CheckForInvalidDesignerConfigUsesProjectDirectory (bool referencesDesigner)
		{
			var directory = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
			Directory.CreateDirectory (directory);
			try {
				using var assembly = AssemblyDefinition.CreateAssembly (
					new AssemblyNameDefinition ("Library", new Version (1, 0)), "Library", ModuleKind.Dll);
				if (referencesDesigner) {
					assembly.MainModule.AssemblyReferences.Add (
						new AssemblyNameReference ("_Microsoft.Android.Resource.Designer", new Version (1, 0)));
				}
				assembly.Write (Path.Combine (directory, "Library.dll"));
				var errors = new List<BuildErrorEventArgs> ();
				var task = new CheckForInvalidDesignerConfig {
					BuildEngine = new MockBuildEngine (TextWriter.Null, errors: errors),
					TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
					Assemblies = [new TaskItem ("Library.dll")],
				};
				Assert.AreEqual (!referencesDesigner, task.Execute ());
				Assert.AreEqual (referencesDesigner ? 1 : 0, errors.Count);
				if (referencesDesigner) {
					Assert.AreEqual ("XA1034", errors [0].Code);
				}
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[TestMethod]
		[DataRow ("")]
		[DataRow ("generated")]
		public void CopyGeneratedJavaResourceClassesUsesProjectDirectory (string destination)
		{
			var directory = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
			var subpath = Path.Combine ("com", "example", "R.java");
			var source = Path.Combine (directory, "source", subpath);
			Directory.CreateDirectory (Path.GetDirectoryName (source) ?? throw new InvalidOperationException ("Missing source directory."));
			try {
				File.WriteAllText (source, "package com.example; public class R {}\n");
				var task = new CopyGeneratedJavaResourceClasses {
					BuildEngine = new MockBuildEngine (TextWriter.Null),
					TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
					SourceTopDirectory = "source",
					DestinationTopDirectory = destination,
					PrimaryPackageName = "COM.EXAMPLE",
					ExtraPackages = "com.missing",
				};
				Assert.IsTrue (task.Execute ());
				var expected = Path.Combine (destination == "" ? "source" : destination, subpath);
				Assert.AreEqual (expected, task.PrimaryJavaResgenFile);
				var output = Path.Combine (directory, expected);
				Assert.AreEqual (File.ReadAllText (source), File.ReadAllText (output));
				File.SetLastWriteTimeUtc (output, new DateTime (2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
				var timestamp = File.GetLastWriteTimeUtc (output);
				Assert.IsTrue (task.Execute ());
				Assert.AreEqual (timestamp, File.GetLastWriteTimeUtc (output));
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[TestMethod]
		[DataRow ("bin")]
		[DataRow ("")]
		public void GetExtraPackagesUsesProjectDirectory (string manifestDirectory)
		{
			var directory = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
			try {
				foreach (var importsDirectory in new [] { "imports", "library_project_imports" }) {
					var manifestPath = Path.Combine (directory, "obj", "__library_projects__", "Library", importsDirectory, manifestDirectory);
					Directory.CreateDirectory (manifestPath);
					File.WriteAllText (Path.Combine (manifestPath, "AndroidManifest.xml"), "<manifest package=\"com.example.library\" />");
				}
				var task = new GetExtraPackages {
					BuildEngine = new MockBuildEngine (TextWriter.Null),
					TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
					IntermediateOutputPath = "obj",
					LibraryProjectImportsDirectoryName = "imports",
				};
				Assert.IsTrue (task.Execute ());
				Assert.AreEqual ("com.example.library", task.ExtraPackages);
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		[TestMethod]
		[DataRow ("activity", ".First")]
		[DataRow ("activity-alias", ".First")]
		[DataRow ("service", null)]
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

		[TestMethod]
		public void PrepareSatelliteAssembliesPreservesMetadataAndOrder ()
		{
			var reference = new TaskItem (Path.Combine ("references", "fr", "Library.resources.dll"));
			reference.SetMetadata ("Culture", "de");
			reference.SetMetadata ("Owner", "reference");
			reference.SetMetadata ("Abi", "original");
			reference.SetMetadata ("DestinationSubPath", "original");
			reference.SetMetadata ("DestinationSubDirectory", "original");
			var intermediate = new TaskItem (Path.Combine ("obj", "fr-CA", "App.resources.dll"));
			intermediate.SetMetadata ("Owner", "intermediate");
			string [] abis = ["arm64-v8a", "x86_64"];
			var task = new PrepareSatelliteAssemblies {
				BuildEngine = new MockBuildEngine (TextWriter.Null),
				BuildTargetAbis = abis,
				ReferenceSatellitePaths = [reference],
				IntermediateSatelliteAssemblies = [intermediate],
			};

			Assert.IsTrue (task.Execute ());
			Assert.AreEqual ("de", reference.GetMetadata ("Culture"));
			Assert.AreEqual ("fr-CA", intermediate.GetMetadata ("Culture"));
			Assert.AreEqual ("original", reference.GetMetadata ("Abi"));
			Assert.AreEqual ("original", reference.GetMetadata ("DestinationSubPath"));
			Assert.AreEqual ("original", reference.GetMetadata ("DestinationSubDirectory"));
			Assert.AreEqual ("", intermediate.GetMetadata ("Abi"));
			var output = task.ProcessedSatelliteAssemblies ?? throw new InvalidOperationException ("Missing satellite outputs.");
			Assert.AreEqual (4, output.Length);
			ITaskItem [] inputs = [reference, intermediate];
			for (int i = 0; i < inputs.Length; i++) {
				for (int a = 0; a < abis.Length; a++) {
					var item = output [i * abis.Length + a];
					var input = inputs [i];
					var culture = input.GetMetadata ("Culture");
					Assert.AreNotSame (input, item);
					Assert.AreEqual (input.ItemSpec, item.ItemSpec);
					Assert.AreEqual (input.GetMetadata ("Owner"), item.GetMetadata ("Owner"));
					Assert.AreEqual (culture, item.GetMetadata ("Culture"));
					Assert.AreEqual (abis [a], item.GetMetadata ("Abi"));
					Assert.AreEqual ($"{abis [a]}/{culture}/{Path.GetFileName (input.ItemSpec)}", item.GetMetadata ("DestinationSubPath"));
					Assert.AreEqual (Path.Combine (abis [a], culture) + Path.DirectorySeparatorChar, item.GetMetadata ("DestinationSubDirectory"));
				}
			}
		}

		[TestMethod]
		public void PrepareSatelliteAssembliesMissingCulture ()
		{
			var errors = new List<BuildErrorEventArgs> ();
			var task = new PrepareSatelliteAssemblies {
				BuildEngine = new MockBuildEngine (TextWriter.Null, errors: errors),
				BuildTargetAbis = ["arm64-v8a"],
				ReferenceSatellitePaths = [new TaskItem ("Library.resources.dll")],
			};
			Assert.IsFalse (task.Execute ());
			Assert.IsNull (task.ProcessedSatelliteAssemblies);
			Assert.AreEqual (1, errors.Count);
			Assert.AreEqual ("XAPSA7009", errors [0].Code);
			var message = errors [0].Message;
			Assert.IsNotNull (message);
			Assert.Contains ("missing the 'Culture' metadata", message);
		}

		[TestMethod]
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

		[TestMethod]
		[DataRow ("")]
		[DataRow ("missing.xml")]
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

		[TestMethod]
		public void MigratedTasksHaveDirectAttribute ()
		{
			string [] assemblies = [
				"Microsoft.Android.Build.BaseTasks.dll",
				"Xamarin.Android.Build.Tasks.dll",
				"Xamarin.Android.Build.Debugging.Tasks.dll",
				Path.Combine ("net", "Microsoft.Android.Build.Tasks.dll"),
			];
			using var resolver = new DefaultAssemblyResolver ();
			resolver.AddSearchDirectory (TestEnvironment.AndroidMSBuildDirectory);
			resolver.AddSearchDirectory (Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "net"));
			resolver.AddSearchDirectory (AppContext.BaseDirectory);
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
			Assert.IsGreaterThan (0, migratedTasks, "No migrated tasks were found in the SDK task assemblies.");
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
