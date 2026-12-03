using System.IO;
using NUnit.Framework;
using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestFixture]
	public class R8Tests
	{
		[TestCase ("-keep class com.example.Foo { *; }", false, "")]
		[TestCase ("-dontwarn com.example.**",           false, "")]
		[TestCase ("# -printmapping comment",            false, "")]
		[TestCase ("",                                   false, "")]
		[TestCase ("-printmappingFoo foo.txt",           false, "")] // token-boundary: must not match -printmapping
		[TestCase ("-dumpsterfire",                      false, "")] // token-boundary: must not match -dump
		[TestCase ("-printmapping mapping.txt",          true,  "-printmapping")]
		[TestCase ("-printmapping",                      true,  "-printmapping")] // option with no argument
		[TestCase ("  -printmapping mapping.txt",        true,  "-printmapping")]
		[TestCase ("\t-printseeds seeds.txt",            true,  "-printseeds")]
		[TestCase ("-printusage usage.txt",              true,  "-printusage")]
		[TestCase ("-printconfiguration config.txt",     true,  "-printconfiguration")]
		[TestCase ("-dump dump.txt",                     true,  "-dump")]
		[TestCase ("-dontoptimize",                      true,  "-dontoptimize")]
		[TestCase ("-dontobfuscate",                     true,  "-dontobfuscate")]
		[TestCase ("-PrintMapping mapping.txt",          true,  "-printmapping")] // case-insensitive
		[TestCase ("-DUMP dump.txt",                     true,  "-dump")]
		[TestCase ("-DontOptimize",                      true,  "-dontoptimize")]
		public void TryGetDisallowedOption (string line, bool expected, string expectedOption)
		{
			var actual = R8.TryGetDisallowedOption (line, out var option);
			Assert.AreEqual (expected, actual);
			Assert.AreEqual (expectedOption, option);
		}

		[TestCase ("package com.example.app;\npublic class Foo {}",            "com.example.app")]
		[TestCase ("package com.example.app ;\npublic class Foo {}",           "com.example.app")] // space before ';'
		[TestCase ("// header\n/* license */\npackage com.example.app;\nclass Foo {}", "com.example.app")] // skip comments
		[TestCase ("public class Foo {}",                                     null)] // no package
		[TestCase ("import java.util.List;\npackage com.late;\nclass Foo {}", null)] // package after import is ignored
		[TestCase ("class Foo {\npackage com.late;\n}",                       null)] // package after type is ignored
		public void ReadJavaPackage (string content, string? expected)
		{
			var path = Path.GetTempFileName ();
			try {
				File.WriteAllText (path, content);
				Assert.AreEqual (expected, R8.ReadJavaPackage (path));
			} finally {
				File.Delete (path);
			}
		}

		[Test]
		public void WritePrivateMemberObfuscationRules ()
		{
			using var writer = new StringWriter ();
			R8.WriteObfuscationRules (writer, "private-members");

			var expected = """
				-keep,allowshrinking,allowoptimization class **
				-keepclassmembers,allowshrinking,allowoptimization class ** {
				   public protected *;
				}
				-keep,allowoptimization interface ** {
				   public protected *;
				}
				-keep,allowshrinking class * implements **

				""";
			Assert.AreEqual (expected.ReplaceLineEndings (System.Environment.NewLine), writer.ToString ());
		}

		[Test]
		public void WriteDisabledObfuscationRules ()
		{
			using var writer = new StringWriter ();
			R8.WriteObfuscationRules (writer, "disabled");

			Assert.AreEqual ("-dontobfuscate" + System.Environment.NewLine, writer.ToString ());
		}

		[Test]
		public void AcwMapRulesKeepOnlyJniReachableMembers ()
		{
			var directory = Path.Combine (Path.GetTempPath (), "R8AcwMap_" + System.Guid.NewGuid ().ToString ("N"));
			Directory.CreateDirectory (directory);
			try {
				var map = Path.Combine (directory, "acw-map.txt");
				File.WriteAllText (map, "B.Peer, B;example.B\nB.Peer;example.B\nexample.B;example.B\nA.Peer;example.A\n");
				var task = new R8ResponseTestTask {
					BuildEngine = new MockBuildEngine (TestContext.Out),
					AcwMapFile = map,
					JavaPlatformJarPath = Path.Combine (directory, "android.jar"),
					ProguardGeneratedApplicationConfiguration = Path.Combine (directory, "primary.cfg"),
					ResponseFile = Path.Combine (directory, "r8.rsp"),
				};
				task.WriteResponse ();

				CollectionAssert.AreEqual (new [] {
					"-keepclassmembers class * implements mono.android.IGCUserPeer { private <methods>; }",
					"-keep class example.A { public protected *; native <methods>; }",
					"-keep class example.B { public protected *; native <methods>; }",
				}, File.ReadAllLines (task.ProguardGeneratedApplicationConfiguration));
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		sealed class R8ResponseTestTask : R8
		{
			public string ResponseFile { get; set; } = "";

			protected override string CreateResponseFilePath () => ResponseFile;

			public void WriteResponse () => CreateResponseFile ();
		}
	}
}
