using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.Build.Utilities;
using Mono.Cecil;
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

		[TestCase (false)]
		[TestCase (true)]
		public void MonoPlatformJarRulesKeepSurvivingPeers (bool useLegacyKeepRules)
		{
			var directory = Path.Combine (Path.GetTempPath (), "R8MonoJar_" + System.Guid.NewGuid ().ToString ("N"));
			Directory.CreateDirectory (directory);
			try {
				var jar = Path.Combine (directory, "mono.android.jar");
				using (var zip = ZipFile.Open (jar, ZipArchiveMode.Create)) {
					foreach (var entry in new [] {
						"META-INF/MANIFEST.MF",
						"mono/android/Foo.class",
						"mono/android/Bar.class",
						"mono/android/Trimmed.class",
						"xamarin/android/net/ServerCertificateCustomValidator_TrustManager.class",
						"xamarin/android/net/ServerCertificateCustomValidator_TrustManager_FakeSSLSession.class",
					}) {
						zip.CreateEntry (entry);
					}
				}
				// Each runtime has its own trimmed Mono.Android.dll; the copy has the same content as the first.
				var coreclr = Path.Combine (directory, "coreclr", "Mono.Android.dll");
				var mono = Path.Combine (directory, "mono", "Mono.Android.dll");
				var copy = Path.Combine (directory, "copy", "Mono.Android.dll");
				CreateMonoAndroid (coreclr, ("Example", "Foo", "mono/android/Foo"), ("Xamarin.Android.Net", "ServerCertificateCustomValidator", null));
				CreateMonoAndroid (mono, ("Example", "Foo", "mono/android/Foo"), ("Example", "Bar", "mono/android/Bar"));
				Directory.CreateDirectory (Path.GetDirectoryName (copy));
				File.Copy (coreclr, copy);

				var map = Path.Combine (directory, "acw-map.txt");
				File.WriteAllText (map, "A.Peer;example.A\n");
				var task = new R8ResponseTestTask {
					BuildEngine = new MockBuildEngine (TestContext.Out),
					AcwMapFile = map,
					JavaPlatformJarPath = Path.Combine (directory, "android.jar"),
					MonoPlatformJarPath = jar,
					MonoAndroidAssemblies = new [] { new TaskItem (coreclr), new TaskItem (mono), new TaskItem (copy) },
					UseLegacyKeepRules = useLegacyKeepRules,
					ProguardCommonXamarinConfiguration = Path.Combine (directory, "xamarin.cfg"),
					ProguardGeneratedApplicationConfiguration = Path.Combine (directory, "primary.cfg"),
					ResponseFile = Path.Combine (directory, "r8.rsp"),
				};
				task.WriteResponse ();

				var expected = new List<string> {
					"-keepclassmembers class * implements mono.android.IGCUserPeer { private <methods>; }",
					"-keep class example.A { public protected *; native <methods>; }",
				};
				if (!useLegacyKeepRules) {
					expected.Add ("-keep class mono.android.Bar { *; <init>(...); }");
					expected.Add ("-keep class mono.android.Foo { *; <init>(...); }");
					expected.Add ("-keep class xamarin.android.net.ServerCertificateCustomValidator_TrustManager { *; <init>(...); }");
					expected.Add ("-keep class xamarin.android.net.ServerCertificateCustomValidator_TrustManager_FakeSSLSession { *; <init>(...); }");
				}
				CollectionAssert.AreEqual (expected, File.ReadAllLines (task.ProguardGeneratedApplicationConfiguration));

				var legacyRules = new [] {
					"-keep class mono.android.** { *; <init>(...); }",
					"-keep class mono.java.** { *; <init>(...); }",
					"-keep class mono.javax.** { *; <init>(...); }",
					"-keep class xamarin.android.net.ServerCertificateCustomValidator_* { *; <init>(...); }",
				};
				var xamarinRules = File.ReadAllLines (task.ProguardCommonXamarinConfiguration);
				foreach (var rule in legacyRules) {
					Assert.AreEqual (useLegacyKeepRules, xamarinRules.Contains (rule), rule);
				}
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		// A type with a register name gets [Register]. A type without one gets unregistered nested types
		// TrustManager and TrustManager.FakeSSLSession, like ServerCertificateCustomValidator.
		static void CreateMonoAndroid (string path, params (string ns, string name, string? register) [] types)
		{
			Directory.CreateDirectory (Path.GetDirectoryName (path));
			using var assembly = AssemblyDefinition.CreateAssembly (
				new AssemblyNameDefinition ("Mono.Android", new System.Version (1, 0)), "Mono.Android", ModuleKind.Dll);
			var module = assembly.MainModule;
			var registerType = new TypeDefinition ("Android.Runtime", "RegisterAttribute", TypeAttributes.Public, module.ImportReference (typeof (System.Attribute)));
			var ctor = new MethodDefinition (".ctor", MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
			ctor.Parameters.Add (new ParameterDefinition (module.TypeSystem.String));
			registerType.Methods.Add (ctor);
			module.Types.Add (registerType);
			foreach (var (ns, name, register) in types) {
				var type = new TypeDefinition (ns, name, TypeAttributes.Public, module.TypeSystem.Object);
				if (register != null) {
					var attribute = new CustomAttribute (ctor);
					attribute.ConstructorArguments.Add (new CustomAttributeArgument (module.TypeSystem.String, register));
					type.CustomAttributes.Add (attribute);
				} else {
					var nested = new TypeDefinition ("", "TrustManager", TypeAttributes.NestedPublic, module.TypeSystem.Object);
					nested.NestedTypes.Add (new TypeDefinition ("", "FakeSSLSession", TypeAttributes.NestedPublic, module.TypeSystem.Object));
					type.NestedTypes.Add (nested);
				}
				module.Types.Add (type);
			}
			assembly.Write (path);
		}

		sealed class R8ResponseTestTask : R8
		{
			public string ResponseFile { get; set; } = "";

			protected override string CreateResponseFilePath () => ResponseFile;

			public void WriteResponse () => CreateResponseFile ();
		}
	}
}
