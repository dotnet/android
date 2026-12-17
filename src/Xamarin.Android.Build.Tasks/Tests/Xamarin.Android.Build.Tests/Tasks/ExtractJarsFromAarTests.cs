using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class ExtractJarsFromAarTests : BaseTest
	{
		List<BuildErrorEventArgs>? errors;
		List<BuildMessageEventArgs>? messages;
		MockBuildEngine? engine;
		string? path;

		[TestInitialize]
		public void Setup ()
		{
			engine = new MockBuildEngine (Console.Out,
				errors: errors = new List<BuildErrorEventArgs> (),
				messages: messages = new List<BuildMessageEventArgs> ());

			path = Path.Combine (Root, "temp", TestName);
			TestOutputDirectories [TestId] = path;
			Directory.CreateDirectory (path);
		}

		[TestMethod]
		public void PathTraversalInJarEntry ()
		{
			var aarPath = CreateAarWithEntry ("../../relative.jar");
			var jarOutputDir = Path.Combine (path, "jars");
			var annotationOutputDir = Path.Combine (path, "annotations");
			Directory.CreateDirectory (jarOutputDir);
			Directory.CreateDirectory (annotationOutputDir);

			var task = new ExtractJarsFromAar {
				BuildEngine = engine,
				OutputJarsDirectory = jarOutputDir,
				OutputAnnotationsDirectory = annotationOutputDir,
				OutputReferenceJarsDirectory = Path.Combine (path, "reference-jars"),
				OutputReferenceAnnotationsDirectory = Path.Combine (path, "reference-annotations"),
				Libraries = [new TaskItem (aarPath)],
			};

			Assert.IsFalse (task.Execute (), "Task should reject the traversal entry.");
			Assert.AreEqual (1, errors?.Count, "The invalid archive should be reported as a build error.");

			// Verify no file was written outside the target directory
			var escapedPath = Path.GetFullPath (Path.Combine (path, "relative.jar"));
			Assert.IsFalse (File.Exists (escapedPath), "File should not be written outside target directory.");
		}

		[TestMethod]
		public void PathTraversalInAnnotationsEntry ()
		{
			var aarPath = CreateAarWithEntry ("../../annotations.zip");
			var jarOutputDir = Path.Combine (path, "jars");
			var annotationOutputDir = Path.Combine (path, "annotations");
			Directory.CreateDirectory (jarOutputDir);
			Directory.CreateDirectory (annotationOutputDir);

			var task = new ExtractJarsFromAar {
				BuildEngine = engine,
				OutputJarsDirectory = jarOutputDir,
				OutputAnnotationsDirectory = annotationOutputDir,
				OutputReferenceJarsDirectory = Path.Combine (path, "reference-jars"),
				OutputReferenceAnnotationsDirectory = Path.Combine (path, "reference-annotations"),
				Libraries = [new TaskItem (aarPath)],
			};

			Assert.IsFalse (task.Execute (), "Task should reject the traversal entry.");
			Assert.AreEqual (1, errors?.Count, "The invalid archive should be reported as a build error.");
		}

		[TestMethod]
		public void ValidJarEntry ()
		{
			var aarPath = CreateAarWithEntry ("libs/helper.jar");
			var jarOutputDir = Path.Combine (path, "jars");
			var annotationOutputDir = Path.Combine (path, "annotations");
			Directory.CreateDirectory (jarOutputDir);
			Directory.CreateDirectory (annotationOutputDir);

			var task = new ExtractJarsFromAar {
				BuildEngine = engine,
				OutputJarsDirectory = jarOutputDir,
				OutputAnnotationsDirectory = annotationOutputDir,
				OutputReferenceJarsDirectory = Path.Combine (path, "reference-jars"),
				OutputReferenceAnnotationsDirectory = Path.Combine (path, "reference-annotations"),
				Libraries = [new TaskItem (aarPath)],
			};

			Assert.IsTrue (task.Execute (), "Task should succeed for valid entry.");
			Assert.IsEmpty (errors, "No errors should be logged.");
		}

		[TestMethod]
		public void ExtractsBoundAndReferenceLibraries ()
		{
			var boundAar = CreateAarWithEntry ("bound.aar", "classes.jar");
			var referenceAar = CreateAarWithEntry ("reference.aar", "libs/helper.jar");
			var jarOutputDir = Path.Combine (path, "jars");
			var annotationOutputDir = Path.Combine (path, "annotations");
			var referenceJarOutputDir = Path.Combine (path, "reference-jars");
			var referenceAnnotationOutputDir = Path.Combine (path, "reference-annotations");
			var task = new ExtractJarsFromAar {
				BuildEngine = engine,
				OutputJarsDirectory = jarOutputDir,
				OutputAnnotationsDirectory = annotationOutputDir,
				Libraries = [new TaskItem (boundAar)],
				OutputReferenceJarsDirectory = referenceJarOutputDir,
				OutputReferenceAnnotationsDirectory = referenceAnnotationOutputDir,
				ReferenceLibraries = [new TaskItem (referenceAar)],
			};

			Assert.IsTrue (task.Execute (), "Task should extract both library categories.");
			Assert.IsTrue (File.Exists (Path.Combine (jarOutputDir, "bound.aar", "classes.jar")));
			var extractedReference = Path.Combine (referenceJarOutputDir, "reference.aar", "libs", "helper.jar");
			Assert.IsTrue (File.Exists (extractedReference));

			task.ReferenceLibraries = [];
			Assert.IsTrue (task.Execute (), "Task should clean an empty reference category.");
			Assert.IsFalse (File.Exists (extractedReference), "Stale reference JAR should be deleted.");
		}

		[TestMethod]
		public void SameNamedLibrariesUseDistinctOutputDirectories ()
		{
			var first = new TaskItem (CreateAarWithEntry (Path.Combine ("first", "api-1.0.aar"), "classes.jar", "first"));
			first.SetMetadata ("_AndroidAarOutputSubdirectory", "first");
			var second = new TaskItem (CreateAarWithEntry (Path.Combine ("second", "api-1.0.aar"), "classes.jar", "second"));
			second.SetMetadata ("_AndroidAarOutputSubdirectory", "second");
			var jarOutputDir = Path.Combine (path, "jars");
			var task = new ExtractJarsFromAar {
				BuildEngine = engine,
				OutputJarsDirectory = jarOutputDir,
				OutputAnnotationsDirectory = Path.Combine (path, "annotations"),
				OutputReferenceJarsDirectory = Path.Combine (path, "reference-jars"),
				OutputReferenceAnnotationsDirectory = Path.Combine (path, "reference-annotations"),
				Libraries = [first, second],
			};

			Assert.IsTrue (task.Execute (), "Task should extract both same-named libraries.");
			Assert.AreEqual ("first", File.ReadAllText (Path.Combine (jarOutputDir, "first", "classes.jar")));
			Assert.AreEqual ("second", File.ReadAllText (Path.Combine (jarOutputDir, "second", "classes.jar")));
		}

		string CreateAarWithEntry (string entryName)
		{
			return CreateAarWithEntry ("test.aar", entryName);
		}

		string CreateAarWithEntry (string fileName, string entryName) =>
			CreateAarWithEntry (fileName, entryName, "dummy content");

		string CreateAarWithEntry (string fileName, string entryName, string content)
		{
			var aarPath = Path.Combine (path, fileName);
			string? aarDirectory = Path.GetDirectoryName (aarPath);
			if (aarDirectory is not null) {
				Directory.CreateDirectory (aarDirectory);
			}
			using (var stream = new FileStream (aarPath, FileMode.Create))
			using (var archive = new ZipArchive (stream, ZipArchiveMode.Create)) {
				var entry = archive.CreateEntry (entryName);
				using (var entryStream = entry.Open ())
				using (var writer = new StreamWriter (entryStream)) {
					writer.Write (content);
				}
			}
			return aarPath;
		}
	}
}
