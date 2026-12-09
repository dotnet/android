#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class ResolveLibraryProjectImportsTests : BaseTest
	{
		[TestMethod]
		public void SameNamedAarsKeepBothClassesJars ()
		{
			var path = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
			TestOutputDirectories [TestId] = path;
			var imports = Path.Combine (path, "lp");
			ITaskItem [] aars = [CreateAar ("document"), CreateAar ("face")];
			Directory.CreateDirectory (imports);
			File.WriteAllText (Path.Combine (imports, "map.cache"), "api.aar" + Environment.NewLine);

			for (int build = 0; build < 2; build++) {
				var messages = new List<BuildMessageEventArgs> ();
				var task = new ResolveLibraryProjectImports {
					BuildEngine = new MockBuildEngine (Console.Out, messages: messages),
					AarLibraries = aars,
					AssemblyIdentityMapFile = Path.Combine (imports, "map.cache"),
					ImportsDirectory = "jl",
					NativeImportsDirectory = "native",
					OutputDirectory = path,
					OutputImportDirectory = imports,
				};

				Assert.IsTrue (task.Execute ());
				var jars = task.Jars;
				Assert.IsNotNull (jars);
				Assert.AreEqual (2, jars.Length, "Each AAR must contribute its own classes.jar.");
				Assert.AreSequenceEqual (new [] { "document", "face" }, jars.Select (jar => {
					using var zip = ZipFile.OpenRead (jar.ItemSpec);
					return zip.Entries.Single ().FullName;
				}).Order (StringComparer.Ordinal).ToArray ());
				var resources = task.ResolvedResourceDirectories ?? throw new InvalidOperationException ("No resource directories were returned.");
				Assert.AreSequenceEqual (new [] { "document", "face" }, resources.Select (resource =>
					File.ReadAllText (Path.Combine (resource.ItemSpec, "values", "strings.xml"))
				).Order (StringComparer.Ordinal).ToArray ());
				if (build == 1) {
					Assert.AreEqual (2, messages.Count (message => message.Message?.Contains ("extracted files are up to date", StringComparison.Ordinal) == true),
						"Both AARs must be restored from their own extraction cache.");
				}
			}

			ITaskItem CreateAar (string name)
			{
				var directory = Path.Combine (path, name);
				Directory.CreateDirectory (directory);
				var aar = Path.Combine (directory, "api.aar");
				using var archive = ZipFile.Open (aar, ZipArchiveMode.Create);
				using (var stream = archive.CreateEntry ("classes.jar").Open ())
				using (var jar = new ZipArchive (stream, ZipArchiveMode.Create)) {
					jar.CreateEntry (name);
				}
				using var resource = new StreamWriter (archive.CreateEntry ("res/values/strings.xml").Open ());
				resource.Write (name);
				return new TaskItem (aar);
			}
		}

		[TestMethod]
		public void CaseVariantAarPathsShareExtraction ()
		{
			var path = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
			TestOutputDirectories [TestId] = path;
			var directory = Path.Combine (path, "document");
			Directory.CreateDirectory (directory);
			var aar = Path.Combine (directory, "api.aar");
			using (var archive = ZipFile.Open (aar, ZipArchiveMode.Create)) {
				using (var stream = archive.CreateEntry ("classes.jar").Open ())
				using (var jar = new ZipArchive (stream, ZipArchiveMode.Create)) {
					jar.CreateEntry ("document");
				}
				using var resource = new StreamWriter (archive.CreateEntry ("res/values/strings.xml").Open ());
				resource.Write ("document");
			}
			var alias = Path.Combine (path, "DOCUMENT", "api.aar");
			if (!File.Exists (alias))
				Assert.Inconclusive ("The filesystem does not resolve case-variant directory paths.");

			var imports = Path.Combine (path, "lp");
			var task = new ResolveLibraryProjectImports {
				BuildEngine = new MockBuildEngine (Console.Out),
				AarLibraries = [new TaskItem (aar), new TaskItem (alias), new TaskItem (aar)],
				AssemblyIdentityMapFile = Path.Combine (imports, "map.cache"),
				ImportsDirectory = "jl",
				NativeImportsDirectory = "native",
				OutputDirectory = path,
				OutputImportDirectory = imports,
			};

			Assert.IsTrue (task.Execute ());
			Assert.AreEqual (1, task.Jars?.Length, "The same AAR reached by a case-variant path must contribute one JAR.");
			Assert.AreEqual (1, task.ResolvedResourceDirectories?.Length, "The same AAR reached by a case-variant path must contribute one resource directory.");
		}

		[TestMethod]
		public void CaseDistinctAarPathsKeepSeparateOnCaseSensitiveFilesystems ()
		{
			var path = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
			TestOutputDirectories [TestId] = path;
			var lowerDirectory = Path.Combine (path, "document");
			var upperDirectory = Path.Combine (path, "DOCUMENT");
			Directory.CreateDirectory (lowerDirectory);
			Directory.CreateDirectory (upperDirectory);
			var directories = Directory.EnumerateDirectories (path).Select (Path.GetFileName).ToArray ();
			if (!directories.Contains ("document", StringComparer.Ordinal) || !directories.Contains ("DOCUMENT", StringComparer.Ordinal))
				Assert.Inconclusive ("The filesystem does not support case-distinct directories.");

			ITaskItem CreateAar (string directory, string name)
			{
				var aar = Path.Combine (directory, "api.aar");
				using (var archive = ZipFile.Open (aar, ZipArchiveMode.Create)) {
					using (var stream = archive.CreateEntry ("classes.jar").Open ())
					using (var jar = new ZipArchive (stream, ZipArchiveMode.Create)) {
						jar.CreateEntry (name);
					}
					using var resource = new StreamWriter (archive.CreateEntry ("res/values/strings.xml").Open ());
					resource.Write (name);
				}
				return new TaskItem (aar);
			}

			var imports = Path.Combine (path, "lp");
			var task = new ResolveLibraryProjectImports {
				BuildEngine = new MockBuildEngine (Console.Out),
				AarLibraries = [CreateAar (lowerDirectory, "document"), CreateAar (upperDirectory, "face")],
				AssemblyIdentityMapFile = Path.Combine (imports, "map.cache"),
				ImportsDirectory = "jl",
				NativeImportsDirectory = "native",
				OutputDirectory = path,
				OutputImportDirectory = imports,
			};

			Assert.IsTrue (task.Execute ());
			Assert.AreEqual (2, task.Jars?.Length, "Distinct AAR paths must keep separate extraction directories.");
			Assert.AreEqual (2, task.ResolvedResourceDirectories?.Length, "Distinct AAR paths must keep separate resource directories.");
		}
	}
}
