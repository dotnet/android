using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.Build.Framework;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[DoNotParallelize]
	public class AndroidGradleProjectTests : BaseTest
	{
		string GradleTestProjectDir = string.Empty;

		[TestMethod]
		[DataRow ("synthetic")]
		[DataRow ("bound")]
		[DataRow ("unbound")]
		[DataRow ("java-only")]
		public void AndroidJavaSourcesCompileTogether (string mode)
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			proj.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			proj.SetProperty ("AndroidBindGradleSources", mode is "unbound" or "java-only" ? "false" : "true");
			proj.OtherBuildItems.Add (new BuildItem ("AndroidJavaSource", "java/example/Greeting.java") {
				Encoding = new System.Text.UTF8Encoding (false),
				TextContent = () => $$"""
					package example;
					/** A greeting from Java. */
					public class Greeting {
					    public static String baseMessage() { return "hello"; }
					    public static String message(String prefix) {
					        return prefix + {{(mode is "synthetic" or "java-only" ? "baseMessage()" : "KotlinGreeting.message()")}};
					    }
					}
					""",
			});
			var unbound = new BuildItem ("AndroidJavaSource", "java/example/Unbound.java") {
				Encoding = new System.Text.UTF8Encoding (false),
				TextContent = () => """
					package example;
					public class Unbound {
					    public static String message(mono.android.IGCUserPeer peer) {
					        return Greeting.message(Dependency.message());
					    }
					}
					""",
			};
			unbound.Metadata ["Bind"] = "false";
			proj.OtherBuildItems.Add (unbound);
			proj.Sources.Add (new BuildItem.Source ("UseJava.cs") {
				TextContent = () => """public class UseJava { public string Message () => Example.Greeting.Message ("prefix"); }""",
			});
			Directory.CreateDirectory (Path.Combine (GradleTestProjectDir, "example"));
			byte [] jar = new JarContentBuilder {
				BaseDirectory = GradleTestProjectDir,
				JavaSourceFileName = "example/Dependency.java",
				JavaSourceText = """package example; public class Dependency { public static String message() { return "dependency"; } }""",
				JarFileName = "dependency.jar",
			}.Build ();
			using var aar = new MemoryStream ();
			using (var zip = new System.IO.Compression.ZipArchive (aar, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true)) {
				using var stream = zip.CreateEntry ("classes.jar").Open ();
				stream.Write (jar, 0, jar.Length);
			}
			var dependency = new BuildItem ("AndroidLibrary", "dependency.aar") { BinaryContent = () => aar.ToArray () };
			dependency.Metadata ["Bind"] = "false";
			proj.OtherBuildItems.Add (dependency);
			if (mode != "synthetic") {
				proj.OtherBuildItems.Add (new BuildItem.NoActionResource ("build.gradle.kts") {
					TextContent = () => """plugins { id("com.android.library") }""",
				});
			}
			if (mode is "bound" or "unbound") {
				proj.OtherBuildItems.Add (new BuildItem.NoActionResource ("src/main/kotlin/example/KotlinGreeting.kt") {
					TextContent = () => $$"""
						package example
						object KotlinGreeting {
						    @JvmStatic fun message(): String = {{(mode == "bound" ? "Greeting.baseMessage()" : "\"hello\"")}}
						}
						""",
				});
			}
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj));
			string directory = Path.Combine (Root, builder.ProjectDirectory);
			string intermediate = Path.Combine (directory, proj.IntermediateOutputPath);
			Assert.AreEqual (mode == "synthetic", File.Exists (Path.Combine (intermediate, "gradle", "synthetic", "build.gradle.kts")));
			Assert.IsTrue (Directory.EnumerateFiles (intermediate, "Example.Greeting.cs", SearchOption.AllDirectories).Any ());
			Assert.IsFalse (Directory.EnumerateFiles (intermediate, "Example.Unbound.cs", SearchOption.AllDirectories).Any ());
			string result = Directory.EnumerateFiles (intermediate, "net-android-gradle.results.json", SearchOption.AllDirectories).Single ();
			using var results = JsonDocument.Parse (File.ReadAllText (result));
			var outputs = results.RootElement.GetProperty ("outputs").EnumerateArray ().ToArray ();
			var modules = outputs.Where (o => o.GetProperty ("kind").GetString () == "aar").ToArray ();
			Assert.AreEqual (mode == "java-only" ? 0 : 1, modules.Length);
			foreach (var module in modules)
			using (var zip = System.IO.Compression.ZipFile.OpenRead (module.GetProperty ("path").GetString () ?? "")) {
				var classes = zip.GetEntry ("classes.jar");
				if (classes != null) {
					using var stream = classes.Open ();
					using var contents = new System.IO.Compression.ZipArchive (stream);
					Assert.IsNull (contents.GetEntry ("example/Unbound.class"), "The main source set must not include adjacent unbound Java files.");
					Assert.AreEqual (mode == "bound", contents.GetEntry ("example/Greeting.class") != null);
				} else {
					Assert.AreNotEqual ("bound", mode);
				}
			}
			string dex = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Greeting;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Unbound;", dex, AndroidSdkPath));
			proj.Touch ("MainActivity.cs");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true));
			Assert.IsTrue (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "C# changes must not run Gradle.");
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void RestoreMavenDependencies (bool localSources)
		{
			string group = "net.android.test.g" + Guid.NewGuid ().ToString ("N");
			string repository = Path.Combine (GradleTestProjectDir, "maven");
			AddArtifact ("api", "Api", "<dependencies><dependency><groupId>" + group +
				"</groupId><artifactId>transitive</artifactId><version>1.0</version></dependency></dependencies>");
			AddArtifact ("transitive", "Transitive");
			AddArtifact ("runtime", "Runtime");
			AddArtifact ("multiplatform-android", "Multiplatform");
			string platform = Path.Combine (repository, group.Replace ('.', Path.DirectorySeparatorChar), "multiplatform", "1.0");
			Directory.CreateDirectory (platform);
			File.WriteAllText (Path.Combine (platform, "multiplatform-1.0.module"), $$"""
				{
				  "formatVersion": "1.1",
				  "component": { "group": "{{group}}", "module": "multiplatform", "version": "1.0" },
				  "variants": [{
				    "name": "androidRuntimeElements",
				    "attributes": { "org.gradle.usage": "java-runtime", "org.gradle.category": "library", "org.gradle.libraryelements": "jar" },
				    "available-at": { "url": "../../multiplatform-android/1.0/multiplatform-android-1.0.module",
				      "group": "{{group}}", "module": "multiplatform-android", "version": "1.0" }
				  }]
				}
				""");
			string redirected = Path.Combine (repository, group.Replace ('.', Path.DirectorySeparatorChar), "multiplatform-android", "1.0");
			File.WriteAllText (Path.Combine (redirected, "multiplatform-android-1.0.module"), $$"""
				{
				  "formatVersion": "1.1",
				  "component": { "group": "{{group}}", "module": "multiplatform-android", "version": "1.0" },
				  "variants": [{
				    "name": "runtimeElements",
				    "attributes": { "org.gradle.usage": "java-runtime", "org.gradle.category": "library", "org.gradle.libraryelements": "jar" },
				    "files": [{ "name": "multiplatform-android-1.0.jar", "url": "multiplatform-android-1.0.jar" }]
				  }]
				}
				""");
			string bom = Path.Combine (repository, group.Replace ('.', Path.DirectorySeparatorChar), "bom", "1.0");
			Directory.CreateDirectory (bom);
			File.WriteAllText (Path.Combine (bom, "bom-1.0.pom"),
				$"<project><modelVersion>4.0.0</modelVersion><groupId>{group}</groupId><artifactId>bom</artifactId><version>1.0</version><packaging>pom</packaging></project>");

			var proj = new XamarinAndroidApplicationProject {
				OtherBuildItems = {
					new BuildItem.NoActionResource ("build.gradle.kts") {
						TextContent = () => $$"""
							plugins { id("com.android.library") version "9.5.1" }
							dependencies {
							    api("{{group}}:api:1.0")
							    api("{{group}}:multiplatform:1.0")
							    api(platform("{{group}}:bom:1.0"))
							    implementation("{{group}}:runtime:1.0")
							}
							""",
					},
					new BuildItem.NoActionResource ("settings.gradle.kts") {
						TextContent = () => $$"""
							pluginManagement { repositories { maven { url = uri("{{TestEnvironment.DotNetPublicMaven}}") } } }
							dependencyResolutionManagement {
							    repositories {
							        maven { url = uri("{{new Uri (repository).AbsoluteUri}}"); metadataSources { gradleMetadata(); mavenPom() } }
							        maven { url = uri("{{TestEnvironment.DotNetPublicMaven}}") }
							    }
							}
							rootProject.name = "dependencies"
							""",
					},
					new BuildItem.NoActionResource ("gradle.properties") {
						TextContent = () => "org.gradle.configuration-cache=true\n",
					},
				},
				Sources = {
					new BuildItem.Source ("UseGradle.cs") {
						TextContent = () => "public class UseGradle { public string Greet () => Example.Api.Greet () + Example.Multiplatform.Greet (); }",
					},
				},
			};
			proj.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			if (localSources) {
				proj.OtherBuildItems.Add (new BuildItem.NoActionResource ("src/main/java/example/Local.java") {
					Encoding = new System.Text.UTF8Encoding (false),
					TextContent = () => "package example; public class Local { public String greet() { return Api.greet(); } }",
				});
			}
			using var builder = CreateApkBuilder ();
			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.RunTarget (proj, "AndroidGradleRestore"), "Restore must not compile C#.");
			string directory = Path.Combine (Root, builder.ProjectDirectory);
			string intermediate = Path.Combine (directory, proj.IntermediateOutputPath);
			Assert.IsTrue (builder.Output.IsTargetSkipped ("CoreCompile", defaultIfNotUsed: true));
			string results = Directory.GetFiles (intermediate, "net-android-gradle.results.json", SearchOption.AllDirectories).Single ();
			using var document = JsonDocument.Parse (File.ReadAllText (results));
			var dependencies = document.RootElement.GetProperty ("outputs").EnumerateArray ()
				.Where (o => o.GetProperty ("origin").GetString () == "dependency" &&
					(o.GetProperty ("javaArtifact").GetString () ?? "").StartsWith (group + ":", StringComparison.Ordinal)).ToArray ();
			Assert.AreEqual (4, dependencies.Length, "The BOM must not produce an artifact.");
			foreach (var dependency in dependencies) {
				string artifact = dependency.GetProperty ("javaArtifact").GetString () ?? "";
				Assert.AreEqual (artifact == $"{group}:api:1.0" || artifact == $"{group}:multiplatform-android:1.0",
					dependency.GetProperty ("bind").GetBoolean (), artifact);
			}
			Assert.AreEqual (localSources, document.RootElement.GetProperty ("outputs").EnumerateArray ()
				.Any (o => o.GetProperty ("origin").GetString () == "project"), "Source-less restore must not build an empty AAR.");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true));
			Assert.IsTrue (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"));
			string dex = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Runtime;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Transitive;", dex, AndroidSdkPath));
			Assert.IsFalse (Directory.EnumerateFiles (intermediate, "Example.Runtime.cs", SearchOption.AllDirectories).Any ());
			Assert.IsFalse (Directory.EnumerateFiles (intermediate, "Example.Transitive.cs", SearchOption.AllDirectories).Any ());

			// File repositories return the original file. Simulate an evicted cache entry
			// without deleting the Maven repository's only copy or using a shared cache.
			var cached = JsonNode.Parse (File.ReadAllText (results)) ?? throw new InvalidOperationException ("Missing results.");
			var runtime = cached ["outputs"]?.AsArray ().Single (o => o?["javaArtifact"]?.GetValue<string> () == $"{group}:runtime:1.0") ??
				throw new InvalidOperationException ("Missing runtime artifact.");
			runtime ["path"] = Path.Combine (directory, "evicted.jar");
			File.WriteAllText (results, cached.ToJsonString ());
			builder.BuildLogFile = "restore-after-eviction.log";
			Assert.IsTrue (builder.RunTarget (proj, "AndroidGradleRestore", doNotCleanupOnUpdate: true));
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"));

			void AddArtifact (string name, string className, string dependencies = "")
			{
				string path = Path.Combine (repository, group.Replace ('.', Path.DirectorySeparatorChar), name, "1.0");
				Directory.CreateDirectory (Path.Combine (path, "example"));
				byte [] jar = new JarContentBuilder {
					BaseDirectory = path,
					JavaSourceFileName = $"example/{className}.java",
					JavaSourceText = $"package example; public class {className} {{ public static String greet() {{ return \"hello\"; }} }}",
					JarFileName = name + "-1.0.jar",
				}.Build ();
				File.WriteAllBytes (Path.Combine (path, name + "-1.0.jar"), jar);
				File.WriteAllText (Path.Combine (path, name + "-1.0.pom"),
					$"<project><modelVersion>4.0.0</modelVersion><groupId>{group}</groupId><artifactId>{name}</artifactId><version>1.0</version>{dependencies}</project>");
			}
		}

		[TestMethod]
		public void SdkWrapperWithStandaloneBuildFiles ()
		{
			var catalog = new BuildItem.NoActionResource ("gradle/libs.versions.toml") {
				Encoding = new System.Text.UTF8Encoding (false),
				TextContent = () => """
					[plugins]
					android-library = { id = "com.android.library", version = "9.5.1" }
					""",
			};
			var proj = new XamarinAndroidBindingProject {
				Jars = {
					new BuildItem (KnownProperties.AndroidGradleProject, "build.gradle.kts") {
						TextContent = () => """
							plugins { alias(libs.plugins.android.library) }
							layout.buildDirectory.set(file("custom-build"))
							""",
					},
					new BuildItem (KnownProperties.AndroidGradleProject, "second/build.gradle.kts") {
						TextContent = () => """plugins { id("com.android.library") }""",
					},
				},
				Sources = {
					catalog,
					new BuildItem.NoActionResource ("src/main/java/example/JavaGreeting.java") {
						Encoding = new System.Text.UTF8Encoding (false),
						TextContent = () => """
							package example;
							public class JavaGreeting {
							    public static String greet() { return KotlinGreeting.greet(); }
							}
							""",
					},
					new BuildItem.NoActionResource ("src/main/kotlin/example/KotlinGreeting.kt") {
						TextContent = () => """
							package example
							object KotlinGreeting {
							    @JvmStatic fun greet(): String = "Hello from Kotlin"
							}
							""",
					},
					new BuildItem.NoActionResource ("second/src/main/java/other/SecondGreeting.java") {
						Encoding = new System.Text.UTF8Encoding (false),
						TextContent = () => """
							package other;
							public class SecondGreeting {
							    public static String greet() { return "second"; }
							}
							""",
					},
					new BuildItem.Source ("UseGradle.cs") {
						TextContent = () => """
							public class UseGradle {
							    public string Greet() => Example.JavaGreeting.Greet() + Example.KotlinGreeting.Greet() + Other.SecondGreeting.Greet();
							}
							""",
					},
				},
			};
			proj.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			proj.SetProperty ("RootNamespace", "Example.Native");
			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Standalone Gradle projects must build and bind Java and Kotlin.");
			string directory = Path.Combine (Root, builder.ProjectDirectory);
			Assert.IsFalse (File.Exists (Path.Combine (directory, "gradlew.bat")));
			Assert.IsFalse (File.Exists (Path.Combine (directory, "gradlew")));
			Assert.IsFalse (File.Exists (Path.Combine (directory, "settings.gradle.kts")));
			Assert.IsFalse (Directory.Exists (Path.Combine (directory, ".gradle")));
			Assert.IsFalse (Directory.Exists (Path.Combine (directory, ".kotlin")));
			string customBuild = Path.Combine (directory, "custom-build");
			Assert.AreEqual (0, Directory.Exists (customBuild) ? Directory.GetFiles (customBuild, "*.aar", SearchOption.AllDirectories).Length : 0,
				"The AAR must not be written to the user's configured build directory.");
			string defaultBuild = Path.Combine (directory, "build");
			Assert.AreEqual (0, Directory.Exists (defaultBuild) ? Directory.GetFiles (defaultBuild, "*.aar", SearchOption.AllDirectories).Length : 0,
				"The AAR must not be split into Gradle's default build directory.");
			Assert.IsTrue (Directory.GetFiles (Path.Combine (directory, "obj"), "*.aar", SearchOption.AllDirectories).Length > 0,
				"The AAR must be written under the SDK-selected output directory.");
			var aars = Directory.GetFiles (Path.Combine (directory, proj.OutputPath), "module-*-release.aar");
			Assert.AreEqual (2, aars.Length, "Both standalone projects must export an AAR with a distinct name.");
			builder.BuildLogFile = "incremental.log";
			Assert.IsTrue (builder.Build (proj));
			Assert.IsTrue (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "An unchanged catalog must not run Gradle.");
			catalog.TextContent = () => """
				[plugins]
				android-library = { id = "com.android.library", version = "9.5.1" }
				# Updated catalog
				""";
			proj.Touch ("gradle/libs.versions.toml");
			builder.BuildLogFile = "catalog-changed.log";
			Assert.IsTrue (builder.Build (proj));
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "A changed catalog must run Gradle.");
			Assert.IsTrue (builder.Clean (proj), "Clean must not configure the boilerplate-free Gradle project.");
			Assert.IsTrue (builder.Build (proj), "Building after Clean must recreate the synthetic root.");
			var dotnet = new DotNetCLI (Path.Combine (directory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Pack (parameters: ["Configuration=Debug"]));
			string nupkgPath = Path.Combine (directory, proj.OutputPath, $"{proj.ProjectName}.1.0.0.nupkg");
			using var nupkg = ZipHelper.OpenZip (nupkgPath);
			Assert.IsNotNull (nupkg);
			foreach (string aar in aars) {
				nupkg.AssertContainsEntry (nupkgPath, $"lib/{XABuildConfig.LatestDotNetTargetFramework}-android{XABuildConfig.AndroidDefaultTargetDotnetApiLevel}/{Path.GetFileName (aar)}");
			}
		}

		[TestMethod]
		public void PackMavenDependenciesTransitively ()
		{
			var library = new XamarinAndroidBindingProject {
				ProjectName = "GradleBinding",
				OtherBuildItems = {
					new BuildItem.NoActionResource ("build.gradle.kts") {
						TextContent = () => """
							plugins { id("com.android.library") }
							dependencies {
							    api("com.google.auto.value:auto-value-annotations:1.6.3")
							    implementation("org.jetbrains.kotlin:kotlin-stdlib:2.4.21")
							}
							""",
					},
				},
			};
			library.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			library.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			library.SetProperty ("IsPackable", "true");
			string packageId = "GradleDependencyPack." + Guid.NewGuid ().ToString ("N");
			library.SetProperty ("PackageId", packageId);
			using var libraryBuilder = CreateDllBuilder (Path.Combine ("temp", TestName, library.ProjectName));
			libraryBuilder.Save (library);
			string directory = Path.Combine (Root, libraryBuilder.ProjectDirectory);
			var dotnet = new DotNetCLI (Path.Combine (directory, library.ProjectFilePath));
			Assert.IsTrue (dotnet.Pack (parameters: ["Configuration=Debug"]), "Packing resolved Maven dependencies must succeed.");
			string package = Path.Combine (directory, library.OutputPath, $"{packageId}.1.0.0.nupkg");
			using (var zip = System.IO.Compression.ZipFile.OpenRead (package)) {
				Assert.IsTrue (zip.Entries.Any (e => e.FullName.StartsWith ("buildTransitive/", StringComparison.Ordinal) && e.FullName.EndsWith (".targets", StringComparison.Ordinal)));
				Assert.IsTrue (zip.Entries.Any (e => e.FullName.StartsWith ("buildTransitive/", StringComparison.Ordinal) && e.FullName.EndsWith (".gradle.kts", StringComparison.Ordinal)));
				Assert.IsFalse (zip.Entries.Any (e => e.FullName.EndsWith (".jar", StringComparison.Ordinal)));
				foreach (var aar in zip.Entries.Where (e => e.FullName.EndsWith (".aar", StringComparison.Ordinal))) {
					using var stream = aar.Open ();
					using var contents = new System.IO.Compression.ZipArchive (stream, System.IO.Compression.ZipArchiveMode.Read);
					Assert.IsFalse (contents.Entries.Any (e => e.FullName.EndsWith (".jar", StringComparison.Ordinal)), aar.FullName);
				}
			}
			var app = new XamarinAndroidApplicationProject { ProjectName = "GradleConsumer" };
			app.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			app.SetProperty ("RestoreAdditionalProjectSources", Path.GetDirectoryName (package));
			app.PackageReferences.Add (new Package { Id = packageId, Version = "1.0.0" });
			using var appBuilder = CreateApkBuilder (Path.Combine ("temp", TestName, app.ProjectName));
			Assert.IsTrue (appBuilder.Build (app), "A consuming app must restore the packed Maven dependencies.");
			string dex = appBuilder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lkotlin/Unit;", dex, AndroidSdkPath));
		}

		[TestMethod]
		[DataRow (true)]
		[DataRow (false)]
		public void AutoImportBuildGradleKts (bool bind)
		{
			var kotlin = new BuildItem.NoActionResource ("src/main/kotlin/example/KotlinGreeting.kt") {
				TextContent = () => """
					package example
					object KotlinGreeting {
					    @JvmStatic fun greet(): String = "Hello"
					}
					""",
			};
			var proj = new XamarinAndroidApplicationProject {
				OtherBuildItems = {
					new BuildItem.NoActionResource ("build.gradle.kts") {
						TextContent = () => """plugins { id("com.android.library") }""",
					},
					kotlin,
				},
			};
			proj.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			// Test projects set EnableDefaultItems=false.
			proj.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			proj.SetProperty ("AndroidBindGradleSources", bind.ToString ());
			if (bind) {
				proj.Sources.Add (new BuildItem.Source ("UseGradle.cs") {
					TextContent = () => "public class UseGradle { public string Greet () => Example.KotlinGreeting.Greet (); }",
				});
			}
			using var builder = CreateApkBuilder ();
			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "Gradle must run on the first build.");
			string intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			Assert.AreEqual (bind, Directory.EnumerateFiles (intermediate, "Example.KotlinGreeting.cs", SearchOption.AllDirectories).Any (),
				"A binding must be generated only when AndroidBindGradleSources=true.");

			// C#, Android resource and .csproj changes do not run Gradle, but the .aar stays in @(AndroidLibrary).
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", "System.Console.WriteLine ();");
			proj.Touch ("MainActivity.cs");
			proj.StringsXml = proj.StringsXml.Replace ("</resources>", "<string name=\"gradle_test\">Test</string></resources>");
			proj.Touch ("Resources\\values\\Strings.xml");
			proj.SetProperty ("UnrelatedProperty", "1");
			builder.BuildLogFile = "build2.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Second build should have succeeded.");
			Assert.IsTrue (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "C#, resource and .csproj changes must not run Gradle.");
			Assert.IsFalse (builder.Output.IsTargetSkipped ("CoreCompile"), "The C# change must compile.");
			string dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/KotlinGreeting;", dexFile, AndroidSdkPath), "The Gradle output must stay in the app.");

			// A Kotlin change runs Gradle.
			kotlin.TextContent = () => """
				package example
				object KotlinGreeting {
				    @JvmStatic fun greet(): String = "Hello again"
				}
				""";
			proj.Touch ("src/main/kotlin/example/KotlinGreeting.kt");
			builder.BuildLogFile = "build3.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Third build should have succeeded.");
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "A Kotlin change must run Gradle.");
		}

		[TestMethod]
		public void EmptyBuildGradleKtsSkipsGradle ()
		{
			var proj = new XamarinAndroidLibraryProject {
				OtherBuildItems = {
					new BuildItem.NoActionResource ("build.gradle.kts") {
						TextContent = () => """
							// Add Java or Kotlin code to src/main/.
							plugins { id("com.android.library") }
							""",
					},
				},
			};
			proj.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			using var builder = CreateDllBuilder ();
			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			string log = File.ReadAllText (Path.Combine (Root, builder.ProjectDirectory, builder.BuildLogFile));
			Assert.DoesNotContain ("Task \"RunAndroidGradle\"", log);
		}

		[TestInitialize]
		public void GradleTestSetUp ()
		{
			GradleTestProjectDir = Path.Combine (Root, "temp", "gradle", TestName);
			if (Directory.Exists (GradleTestProjectDir))
				Directory.Delete (GradleTestProjectDir, recursive: true);
		}

		[TestCleanup]
		public void GradleTestTearDown ()
		{
			if (TestContext.CurrentTestOutcome is UnitTestOutcome.Passed or UnitTestOutcome.Inconclusive) {
				try {
					if (Directory.Exists (GradleTestProjectDir))
						Directory.Delete (GradleTestProjectDir, recursive: true);
				} catch (Exception ex) {
					// This happens on CI occasionally, let's not fail the test
					Console.Out.WriteLine ($"Failed to delete '{GradleTestProjectDir}': {ex}");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildApp ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var gradleProject = AndroidGradleProject.CreateDefault (GradleTestProjectDir, isApplication: true);
			Assert.IsTrue (File.Exists (Path.Combine (GradleTestProjectDir, TestEnvironment.IsWindows ? "gradlew.bat" : "gradlew")));
			var moduleName = gradleProject.Modules.First ().Name;

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", moduleName },
							{ "Configuration", "Release" },
						},
					},
				},
			};
			proj.SetRuntime (runtime);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{moduleName}-release-unsigned.apk")));
		}

		static IEnumerable<object[]> Get_AGPMetadataTestSources ()
		{
			var ret = new List<object[]> ();

			foreach (AndroidRuntime runtime in new[] { AndroidRuntime.CoreCLR }) {
				AddTestData (
					bind: true,
					configuration: "Release",
					refOutputs: true,
					runtime: runtime
				);
				AddTestData (
					bind: true,
					configuration: "Debug",
					refOutputs: true,
					runtime: runtime
				);
				AddTestData (
					bind: false,
					configuration: "Release",
					refOutputs: true,
					runtime: runtime
				);
				AddTestData (
					bind: true,
					configuration: "Debug",
					refOutputs: false,
					runtime: runtime
				);
			}

			return ret;

			void AddTestData (bool bind, string configuration, bool refOutputs, AndroidRuntime runtime)
			{
				ret.Add (new object[] {
					bind,
					configuration,
					refOutputs,
					runtime,
				});
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_AGPMetadataTestSources))]
		public void BindLibrary (bool bind, string configuration, bool refOutputs, AndroidRuntime runtime)
		{
			bool isRelease = configuration == "Release";

			var gradleProject = AndroidGradleProject.CreateDefault (GradleTestProjectDir);
			var moduleName = gradleProject.Modules.First ().Name;

			var proj = new XamarinAndroidBindingProject {
				IsRelease = isRelease,
				Jars = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", moduleName },
							{ "Bind", bind.ToString ()},
							{ "Configuration", configuration },
							{ "CreateAndroidLibrary", refOutputs.ToString () },
						},
					},
				},
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => @$"public class Foo {{ public Foo () {{ System.Console.WriteLine (GradleTest.{moduleName}Class.GetString(""TestString"")); }} }}"
					},
				},
				MetadataXml = $@"<metadata><attr path=""/api/package[@name='{gradleProject.Modules.First ().PackageName}']"" name=""managedName"">GradleTest</attr></metadata>",
			};
			proj.SetRuntime (runtime);

			using var builder = CreateDllBuilder ();
			builder.Verbosity = LoggerVerbosity.Detailed;
			builder.ThrowOnBuildFailure = false;
			var buildResult = builder.Build (proj);

			if (refOutputs && bind) {
				Assert.IsTrue (buildResult, "Build should have succeeded.");
				// Need to lowercase configuration name or the test will fail on case-sensitive systems
				Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{moduleName}-{configuration.ToLowerInvariant ()}.aar")));
				Assert.IsFalse (builder.Output.IsTargetSkipped ("GenerateBindings"), "The 'GenerateBindings' target should run when Bind=true");
			} else {
				Assert.IsFalse (buildResult, "Build should have failed.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BindPackLibrary (bool packGradleRef, [CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var dotnetVersion = XABuildConfig.LatestDotNetTargetFramework;
			var apiLevel = XABuildConfig.AndroidDefaultTargetDotnetApiLevel;
			var gradleProject = AndroidGradleProject.CreateDefault (GradleTestProjectDir);
			var moduleName = gradleProject.Modules.First ().Name;

			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				EnableDefaultItems = true,
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", moduleName },
							{ "Pack", packGradleRef.ToString () },
						},
					},
				}
			};
			proj.SetRuntime (runtime);

			using var builder = CreateDllBuilder ();
			builder.Save (proj);

			var dotnet = new DotNetCLI (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath));
			Assert.IsTrue (dotnet.Pack (parameters: new [] { "Configuration=Release" }), "`dotnet pack` should succeed");
			Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{moduleName}-release.aar")));

			var nupkgPath = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{proj.ProjectName}.1.0.0.nupkg");
			Assert.IsTrue (File.Exists (nupkgPath));
			using var nupkg = ZipHelper.OpenZip (nupkgPath);
			nupkg.AssertContainsEntry (nupkgPath, $"lib/{dotnetVersion}-android{apiLevel}/{proj.ProjectName}.dll");
			nupkg.AssertContainsEntry (nupkgPath, $"lib/{dotnetVersion}-android{apiLevel}/{proj.ProjectName}.aar");
			if (packGradleRef) {
				nupkg.AssertContainsEntry (nupkgPath, $"lib/{dotnetVersion}-android{apiLevel}/{moduleName}-release.aar");
			} else {
				nupkg.AssertDoesNotContainEntry (nupkgPath, $"lib/{dotnetVersion}-android{apiLevel}/{moduleName}-release.aar");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildIncremental ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var gradleProject = AndroidGradleProject.CreateDefault (GradleTestProjectDir);
			var gradleModule = gradleProject.Modules.First ();

			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", gradleModule.Name },
						},
					},
				},
			};
			proj.SetRuntime (runtime);

			using var builder = CreateDllBuilder ();
			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");
			var outputAar = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{gradleModule.Name}-release.aar");
			Assert.IsTrue (File.Exists (outputAar));
			var outputAarFirstWriteTime = File.GetLastWriteTime (outputAar);
			var packagedManifestContent = System.Text.Encoding.UTF8.GetString (ZipHelper.ReadFileFromZip (outputAar, "AndroidManifest.xml"));
			Assert.Contains (@"uses-sdk android:minSdkVersion=""24""", packagedManifestContent);

			// Build again, _RunAndroidGradleProjects should be skipped
			builder.BuildLogFile = "build2.log";
			Assert.IsTrue (builder.Build (proj), "Second build should have succeeded.");
			Assert.IsTrue (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "The '_RunAndroidGradleProjects' target should be skipped on incremental build");
			Assert.IsTrue (File.Exists (outputAar));
			var outputAarSecondWriteTime = File.GetLastWriteTime (outputAar);
			Assert.IsTrue (outputAarFirstWriteTime == outputAarSecondWriteTime, $"Expected {outputAar} write time to be '{outputAarFirstWriteTime}', but was '{outputAarSecondWriteTime}'");

			// Update gradle project, _RunAndroidGradleProjects should run and outputs should be updated
			builder.BuildLogFile = "build3.log";
			gradleModule.MinSdk = 30;
			gradleModule.WriteGradleBuildFile ();
			Assert.IsTrue (builder.Build (proj), "Third build should have succeeded.");
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "The '_RunAndroidGradleProjects' target should run on partial rebuild");
			Assert.IsTrue (File.Exists (outputAar));
			var outputAarThirdWriteTime = File.GetLastWriteTime (outputAar);
			Assert.IsTrue (outputAarThirdWriteTime > outputAarFirstWriteTime, $"Expected '{outputAar}' write time of '{outputAarThirdWriteTime}' to be greater than first write '{outputAarFirstWriteTime}'");
			packagedManifestContent = System.Text.Encoding.UTF8.GetString (ZipHelper.ReadFileFromZip (outputAar, "AndroidManifest.xml"));
			Assert.Contains (@"uses-sdk android:minSdkVersion=""30""", packagedManifestContent);
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildCustomOutputPaths ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var gradleProject = AndroidGradleProject.CreateDefault (GradleTestProjectDir);
			var moduleName = gradleProject.Modules.First ().Name;

			using var builder = CreateDllBuilder ();
			var customOutputPathsRoot = Path.Combine (Root, builder.ProjectDirectory, "customout");
			var gradleOutputPath = Path.Combine (customOutputPathsRoot, "gradleoutdir");

			var proj = new XamarinAndroidLibraryProject {
				IsRelease = true,
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", moduleName },
							{ "OutputPath", gradleOutputPath },
						},
					},
				},
				OutputPath = Path.Combine (customOutputPathsRoot, "outdir"),
				IntermediateOutputPath = Path.Combine (customOutputPathsRoot, "intermediatedir"),
			};
			proj.SetRuntime (runtime);

			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			Assert.IsTrue (File.Exists (Path.Combine (proj.OutputPath, $"{moduleName}-release.aar")));
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildArtifactsOutputPaths ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var gradleProject = AndroidGradleProject.CreateDefault (GradleTestProjectDir);
			var moduleName = gradleProject.Modules.First ().Name;

			using var builder = CreateDllBuilder ();
			var customOutputPathsRoot = Path.Combine (Root, builder.ProjectDirectory, "customout");

			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", moduleName },
						},
					},
				},
				Imports = {
					new Import ("Directory.Build.props") {
						TextContent = () =>
$@"<Project>
	<PropertyGroup>
		<UseArtifactsOutput>true</UseArtifactsOutput>
		<ArtifactsPath>{customOutputPathsRoot}</ArtifactsPath>
	</PropertyGroup>
</Project>"
					},
				},
				OutputPath = "",
				IntermediateOutputPath = "",
			};
			proj.SetRuntime (runtime);

			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			string binPath = runtime switch {
				// TODO: NativeAOT ignores the custom output path
				AndroidRuntime.NativeAOT => Path.Combine (Root, builder.ProjectDirectory, "bin", "Debug"),
				_ => Path.Combine (customOutputPathsRoot, "bin", proj.ProjectName, "debug")
			};

			Assert.IsTrue (File.Exists (Path.Combine (binPath, $"{moduleName}-release.aar")));
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildMultipleModules ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var gradleProject = new AndroidGradleProject (GradleTestProjectDir) {

				Modules = {
					new AndroidGradleModule (Path.Combine (GradleTestProjectDir, "TestAppModule")) {
						IsApplication = true,
					},
					new AndroidGradleModule (Path.Combine (GradleTestProjectDir, "TestLibModule")),
				},
			};
			gradleProject.Create ();

			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", "TestAppModule" },
							{ "Configuration", "Debug" },
						},
					},
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", "TestLibModule" },
							{ "Configuration", "Release" },
						},
					},
				},
			};
			proj.SetRuntime (runtime);

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, "TestLibModule-release.aar")));
		}

		[TestMethod]
		[CombinatorialData]
		public void BuildMultipleLibraries ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var gradleProject = new AndroidGradleProject (Path.Combine (GradleTestProjectDir, "First")) {
				Modules = {
					new AndroidGradleModule (Path.Combine (GradleTestProjectDir, "First", "FirstModule")),
				},
			};
			gradleProject.Create ();
			var gradleProject2 = new AndroidGradleProject (Path.Combine (GradleTestProjectDir, "Second")) {
				Modules = {
					new AndroidGradleModule (Path.Combine (GradleTestProjectDir, "Second", "SecondModule")),
				},
			};
			gradleProject2.Create ();

			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", gradleProject.Modules.First ().Name },
							{ "Configuration", "Debug" },
						},
					},
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject2.BuildFilePath) {
						Metadata = {
							{ "ModuleName", gradleProject2.Modules.First ().Name },
							{ "Configuration", "Release" },
						},
					},
				},
			};
			proj.SetRuntime (runtime);

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, "FirstModule-debug.aar")));
			Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, "SecondModule-release.aar")));
		}

		[TestMethod]
		[CombinatorialData]
		public void InvalidItemRefError ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var invalidProjectPath = Path.Combine (Root, "doesnotexist");
			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, Path.Combine (invalidProjectPath, "build.gradle.kts")),
				},
			};
			proj.SetRuntime (runtime);

			using var builder = CreateDllBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), "Build should have failed.");
			StringAssertEx.Contains ("error XA0116", builder.LastBuildOutput);
			StringAssertEx.Contains (Path.Combine (invalidProjectPath, "build.gradle.kts"), builder.LastBuildOutput);
		}

		[TestMethod]
		[CombinatorialData]
		public void InvalidModuleNameError ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var gradleProject = AndroidGradleProject.CreateDefault (GradleTestProjectDir);
			var invalidModuleName = "Invalid";
			var proj = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					 new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", invalidModuleName },
						},
					 },
				 },
			};
			proj.SetRuntime (runtime);

			using var builder = CreateDllBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), "Build should have failed.");
			StringAssertEx.Contains ("error XAGRDL1001", builder.LastBuildOutput);
			StringAssertEx.Contains ($"'{invalidModuleName}' not found in root project '{TestName}'", builder.LastBuildOutput);
		}

		[TestMethod]
		[CombinatorialData]
		public void BindFacebook ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var moduleName = "Library";
			var gradleModule = 	new AndroidGradleModule (Path.Combine (GradleTestProjectDir, moduleName));
			gradleModule.PackageName = "com.microsoft.mauifacebook";
			gradleModule.BuildGradleFileContent = $@"
plugins {{
    id(""com.android.library"")
}}
android {{
    namespace = ""{gradleModule.PackageName}""
    compileSdk = {XABuildConfig.AndroidDefaultTargetDotnetApiLevel.Major}
    defaultConfig {{
        minSdk = 21
    }}
}}
dependencies {{
    implementation(""androidx.appcompat:appcompat:1.6.1"")
    implementation(""com.google.android.material:material:1.11.0"")
    implementation(""com.facebook.android:facebook-android-sdk:18.3.0"")
}}
";
			gradleModule.JavaSources.Add (new AndroidItem.AndroidJavaSource ("FacebookSdk.java") {
				TextContent = () => $@"
package com.microsoft.mauifacebook;
import android.app.Activity;
import android.app.Application;
import android.util.Log;
import com.facebook.LoggingBehavior;
import com.facebook.appevents.AppEventsLogger;
public class FacebookSdk {{
    static AppEventsLogger _logger;
    public static void initializeSDK(Activity activity, Boolean isDebug) {{
        Application application = activity.getApplication();
        com.facebook.FacebookSdk.sdkInitialize(application);
        com.facebook.FacebookSdk.addLoggingBehavior(LoggingBehavior.APP_EVENTS);
        AppEventsLogger.activateApp(application);
        _logger = AppEventsLogger.newLogger(activity);
    }}
    public static void logEvent(String eventName) {{
        _logger.logEvent(eventName);
    }}
}}
",
			});

			var gradleProject = new AndroidGradleProject (GradleTestProjectDir) {
				Modules = {
					gradleModule,
				},
			};
			gradleProject.Create ();

			var proj = new XamarinAndroidBindingProject {
				IsRelease = isRelease,
				Jars = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", moduleName },
						},
					},
				},
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => @$"
public class Foo {{
	public void TestFacebook () {{
		Facebook.FacebookSdk.InitializeSDK((Android.App.Activity)Android.App.Application.Context, Java.Lang.Boolean.True);
		Facebook.FacebookSdk.LogEvent(""TestFacebook"");
	}}
}}"
					},
				},
				MetadataXml = $@"<metadata><attr path=""/api/package[@name='{gradleModule.PackageName}']"" name=""managedName"">Facebook</attr></metadata>",
			};
			proj.SetRuntime (runtime);

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{moduleName}-release.aar")));
		}

		/// <summary>
		/// Test case data for AGP/Gradle version combinations.
		/// Gradle 9.x has stricter Kotlin type checking for null safety.
		/// See: https://github.com/dotnet/android/issues/10737
		/// </summary>
		static IEnumerable<object[]> GetAgpGradleVersionTestData ()
		{
			// AGP 8.5.0 with Gradle 8.7 - baseline, tests existing behavior
			// AGP 8.5.0 only supports up to compileSdk 34
			yield return new object[] { "8.5.0", "8.7", 34 };
			// AGP 9.0.0 with Gradle 9.1.0 - tests the Gradle 9.x stricter Kotlin type checking fix
			// AGP 9.0.0 only supports up to compileSdk 36
			// Note: Full version "9.1.0" is required for the download URL to work correctly
			yield return new object[] { "9.0.0", "9.1.0", 36 };
		}

		/// <summary>
		/// Verifies that .NET Android binding projects work with various AGP and Gradle versions.
		/// This test ensures compatibility with Gradle's evolving Kotlin type checking behavior,
		/// particularly the stricter null safety checks introduced in Gradle 9.x.
		/// </summary>
		[TestMethod]
		[DynamicData (nameof (GetAgpGradleVersionTestData))]
		public void BindLibraryWithMultipleGradleVersions (string agpVersion, string gradleVersion, int compileSdk)
		{
			if (TestEnvironment.IsRunningOnCI)
				Assert.Inconclusive ("Alternate Gradle distributions are not downloaded from public services in CI.");

			var gradleProject = AndroidGradleProject.CreateDefault (GradleTestProjectDir, agpVersion, gradleVersion, compileSdk: compileSdk);
			var gradleModule = gradleProject.Modules.First ();
			var moduleName = gradleModule.Name;

			var proj = new XamarinAndroidBindingProject {
				Jars = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "ModuleName", moduleName },
							{ "Bind", "true" },
							{ "Configuration", "Release" },
						},
					},
				},
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => @$"public class Foo {{ public Foo () {{ System.Console.WriteLine (GradleTest.{moduleName}Class.GetString(""TestString"")); }} }}"
					},
				},
				MetadataXml = $@"<metadata><attr path=""/api/package[@name='{gradleModule.PackageName}']"" name=""managedName"">GradleTest</attr></metadata>",
			};

			using var builder = CreateDllBuilder ();
			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.Build (proj), $"Build with AGP {agpVersion} and Gradle {gradleVersion} should have succeeded.");
			Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{moduleName}-release.aar")));
		}

	}
}
