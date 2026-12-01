#nullable enable

using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.Build.Framework;
using Microsoft.Android.Tasks;
using NUnit.Framework;

namespace Xamarin.Android.Build.Tests.Tasks
{
	[TestFixture]
	public class GenerateR8JniRemappingTests : BaseTest
	{
		List<BuildErrorEventArgs>? errors;
		List<BuildWarningEventArgs>? warnings;
		MockBuildEngine? engine;
		string? directory;

		[SetUp]
		public void Setup ()
		{
			errors = new List<BuildErrorEventArgs> ();
			warnings = new List<BuildWarningEventArgs> ();
			engine = new MockBuildEngine (TestContext.Out, errors, warnings);
			directory = Path.Combine (Root, "temp", TestName);
			if (Directory.Exists (directory)) {
				Directory.Delete (directory, recursive: true);
			}
			Directory.CreateDirectory (directory);
		}

		string TestDirectory => directory ?? throw new AssertionException ("Test directory was not initialized.");
		List<BuildErrorEventArgs> Errors => errors ?? throw new AssertionException ("Error list was not initialized.");
		List<BuildWarningEventArgs> Warnings => warnings ?? throw new AssertionException ("Warning list was not initialized.");

		string Run (string mapping)
		{
			string mappingFile = Path.Combine (TestDirectory, "mapping.txt");
			string outputFile = Path.Combine (TestDirectory, "r8-remap.xml");
			File.WriteAllText (mappingFile, mapping);
			var task = new GenerateR8JniRemapping {
				BuildEngine = engine,
				MappingFile = mappingFile,
				OutputFile = outputFile,
			};

			Assert.IsTrue (task.Execute (), string.Join ("; ", Errors.Select (error => error.Message)));
			return File.ReadAllText (outputFile);
		}

		[Test]
		public void GeneratesRuntimeLookupEntries ()
		{
			string xml = Run ("""
				com.contoso.Peer -> a.b:
				    com.contoso.Peer run(com.contoso.Peer[]) -> c
				    com.contoso.Peer[] peers -> d

				""");

			StringAssert.Contains ("""<replace-type from="com/contoso/Peer" to="a/b" />""", xml);
			StringAssert.Contains ("""<reverse-type from="a/b" to="com/contoso/Peer" />""", xml);
			StringAssert.Contains ("source-method-signature=\"([Lcom/contoso/Peer;)Lcom/contoso/Peer;\"", xml);
			StringAssert.Contains ("target-method-signature=\"([La/b;)La/b;\"", xml);
			StringAssert.Contains ("source-field-signature=\"[Lcom/contoso/Peer;\"", xml);
			StringAssert.Contains ("target-field-signature=\"[La/b;\"", xml);
		}

		[Test]
		public void SkipsAmbiguousReverseTypeForMergedClasses ()
		{
			string xml = Run ("""
				com.contoso.First -> a.b:
				com.contoso.Second -> a.b:

				""");

			StringAssert.DoesNotContain ("reverse-type", xml);
		}

		[TestCase ("method")]
		[TestCase ("field")]
		public void ConflictingMergedMembersFailInsteadOfChoosingOne (string memberKind)
		{
			string memberMappings = memberKind == "method"
				? "    void run(int) -> c\ncom.contoso.Second -> a.b:\n    void run(int) -> d\n"
				: "    int value -> c\ncom.contoso.Second -> a.b:\n    int value -> d\n";
			string mappingFile = Path.Combine (TestDirectory, "mapping.txt");
			string outputFile = Path.Combine (TestDirectory, "output.xml");
			File.WriteAllText (mappingFile, "com.contoso.First -> a.b:\n" + memberMappings);
			var task = new GenerateR8JniRemapping {
				BuildEngine = engine,
				MappingFile = mappingFile,
				OutputFile = outputFile,
			};

			Assert.IsFalse (task.Execute ());
			Assert.That (Errors, Has.Some.Property ("Code").EqualTo ("XA4325"));
			FileAssert.DoesNotExist (outputFile);
		}
	}
}
