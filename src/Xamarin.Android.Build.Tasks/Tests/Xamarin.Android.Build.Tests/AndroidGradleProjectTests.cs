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
		[DataRow (false, false, false, false)]
		[DataRow (true, false, false, false)]
		[DataRow (false, true, false, false)]
		[DataRow (false, false, true, false)]
		[DataRow (false, false, false, true)]
		public void RestoreMavenDependencies (bool localSources, bool customSourceDirectory, bool manifestOnly, bool fileDependency)
		{
			string group = "net.android.test.g" + Guid.NewGuid ().ToString ("N");
			string repository = Path.Combine (GradleTestProjectDir, "maven");
			AddArtifact ("api", "Api", "<dependencies><dependency><groupId>" + group +
				"</groupId><artifactId>transitive</artifactId><version>1.0</version></dependency></dependencies>");
			AddArtifact ("transitive", "Transitive");
			AddArtifact ("runtime", "Runtime");
			AddArtifact ("classified", "Classified");
			AddArtifact ("classified", "ClassifiedExtra", classifier: "extra");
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

			string sourceSetConfiguration = customSourceDirectory
				? """android { sourceSets.getByName("main").java.srcDir("other/java") }"""
				: "";
			string fileDependencyConfiguration = fileDependency
				? """implementation(files("src/vendor/vendor.jar"))"""
				: "";
			string classifiedDependency = $"""implementation("{group}:classified:1.0")""";
			var proj = new XamarinAndroidApplicationProject {
				OtherBuildItems = {
					new BuildItem.NoActionResource ("build.gradle.kts") {
						TextContent = () => $$"""
							plugins { id("com.android.library") version "9.5.1" }
							{{sourceSetConfiguration}}
							dependencies {
							    api("{{group}}:api:1.0")
							    api("{{group}}:multiplatform:1.0")
							    api(platform("{{group}}:bom:1.0"))
							    implementation("{{group}}:runtime:1.0")
							    {{classifiedDependency}}
							    implementation("{{group}}:classified:1.0:extra")
							    {{fileDependencyConfiguration}}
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
			if (customSourceDirectory) {
				proj.OtherBuildItems.Add (new BuildItem.NoActionResource ("other/java/example/Custom.java") {
					Encoding = new System.Text.UTF8Encoding (false),
					TextContent = () => "package example; public class Custom { public static String greet() { return \"custom\"; } }",
				});
			}
			if (manifestOnly) {
				proj.OtherBuildItems.Add (new BuildItem.NoActionResource ("src/main/AndroidManifest.xml") {
					Encoding = new System.Text.UTF8Encoding (false),
					TextContent = () => """<manifest xmlns:android="http://schemas.android.com/apk/res/android"><uses-permission android:name="net.android.test.PERMISSION" /></manifest>""",
				});
			}
			if (fileDependency) {
				string jarSources = Path.Combine (GradleTestProjectDir, "vendor");
				Directory.CreateDirectory (Path.Combine (jarSources, "example"));
				var localJar = new JarContentBuilder {
					BaseDirectory = jarSources,
					JavaSourceFileName = "example/Vendor.java",
					JavaSourceText = "package example; public class Vendor {}",
					JarFileName = "vendor.jar",
				};
				proj.OtherBuildItems.Add (new BuildItem.NoActionResource ("src/vendor/vendor.jar") {
					BinaryContent = localJar.Build,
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
			Assert.AreEqual (6, dependencies.Length, "The BOM must not produce an artifact.");
			foreach (var dependency in dependencies) {
				string artifact = dependency.GetProperty ("javaArtifact").GetString () ?? "";
				Assert.AreEqual (artifact == $"{group}:api:1.0" || artifact == $"{group}:multiplatform-android:1.0",
					dependency.GetProperty ("bind").GetBoolean (), artifact);
			}
			Assert.IsTrue (dependencies.Any (o => o.GetProperty ("javaArtifact").GetString () == $"{group}:classified:1.0:extra"),
				"The artifact classifier must be retained.");
			Assert.AreEqual (localSources || customSourceDirectory || manifestOnly || fileDependency, document.RootElement.GetProperty ("outputs").EnumerateArray ()
				.Any (o => o.GetProperty ("origin").GetString () == "project"), "Source-less restore must not build an empty AAR.");
			if (fileDependency) {
				string projectAar = document.RootElement.GetProperty ("outputs").EnumerateArray ()
					.Single (o => o.GetProperty ("origin").GetString () == "project").GetProperty ("path").GetString ()
					?? throw new InvalidOperationException ("The file-dependency project output has no path.");
				Assert.IsNotNull (ZipHelper.ReadFileFromZip (projectAar, "libs/vendor.jar"),
					"Local file dependencies must remain in the assembled AAR.");
			}
			if (manifestOnly) {
				string projectAar = document.RootElement.GetProperty ("outputs").EnumerateArray ()
					.Single (o => o.GetProperty ("origin").GetString () == "project").GetProperty ("path").GetString ()
					?? throw new InvalidOperationException ("The manifest-only project output has no path.");
				string manifest = System.Text.Encoding.UTF8.GetString (ZipHelper.ReadFileFromZip (projectAar, "AndroidManifest.xml"));
				Assert.Contains ("net.android.test.PERMISSION", manifest);
			}
			if (fileDependency) {
				return;
			}
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true));
			Assert.IsTrue (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"));
			string dex = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Runtime;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Transitive;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Classified;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/ClassifiedExtra;", dex, AndroidSdkPath));
			Assert.IsFalse (Directory.EnumerateFiles (intermediate, "Example.Runtime.cs", SearchOption.AllDirectories).Any ());
			Assert.IsFalse (Directory.EnumerateFiles (intermediate, "Example.Transitive.cs", SearchOption.AllDirectories).Any ());
			if (customSourceDirectory) {
				Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Custom;", dex, AndroidSdkPath));
			}

			if (!localSources && !customSourceDirectory && !manifestOnly && !fileDependency) {
				classifiedDependency = "";
				proj.Touch ("build.gradle.kts");
				builder.BuildLogFile = "remove-gradle-dependency.log";
				Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Removing a Gradle dependency should rebuild successfully.");
				Assert.IsFalse (builder.Output.IsTargetSkipped ("_CompileToDalvik"), "A changed Gradle dependency set must rerun D8.");
				dex = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
				Assert.IsFalse (DexUtils.ContainsClass ("Lexample/Classified;", dex, AndroidSdkPath),
					"Removing a Gradle dependency must remove its class from DEX.");
			}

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

			void AddArtifact (string name, string className, string dependencies = "", string? classifier = null)
			{
				string path = Path.Combine (repository, group.Replace ('.', Path.DirectorySeparatorChar), name, "1.0");
				string sources = Path.Combine (GradleTestProjectDir, "sources", name, classifier ?? "default");
				Directory.CreateDirectory (path);
				Directory.CreateDirectory (Path.Combine (sources, "example"));
				string fileName = name + "-1.0" + (classifier is null ? "" : "-" + classifier);
				byte [] jar = new JarContentBuilder {
					BaseDirectory = sources,
					JavaSourceFileName = $"example/{className}.java",
					JavaSourceText = $"package example; public class {className} {{ public static String greet() {{ return \"hello\"; }} }}",
					JarFileName = fileName + ".jar",
				}.Build ();
				File.WriteAllBytes (Path.Combine (path, fileName + ".jar"), jar);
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
					new BuildItem.NoActionResource ("build.gradle") {
						Encoding = new System.Text.UTF8Encoding (false),
						TextContent = () => """
							plugins {
							    id 'com.android.library'
							}
							dependencies {
							    api 'com.google.auto.value:auto-value-annotations:1.6.3'
							    implementation 'org.jetbrains.kotlin:kotlin-stdlib:2.4.21'
							}
							""",
					},
					new BuildItem.NoActionResource ("src/main/java/example/GradleLibrary.java") {
						Encoding = new System.Text.UTF8Encoding (false),
						TextContent = () => "package example; public class GradleLibrary {}",
					},
				},
			};
			library.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			library.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			library.OtherBuildItems.Add (new AndroidItem.AndroidMavenLibrary ("com.google.auto.value:auto-value-annotations") {
				Metadata = {
					{ "Version", "1.6.3" },
					{ "Repository", TestEnvironment.DotNetPublicMaven },
					{ "Bind", "false" },
					{ "VerifyDependencies", "false" },
				},
			});
			library.SetProperty ("IsPackable", "true");
			string packageId = "GradleDependencyPack." + Guid.NewGuid ().ToString ("N");
			library.SetProperty ("PackageId", packageId);
			using var libraryBuilder = CreateDllBuilder (Path.Combine ("temp", TestName, library.ProjectName));
			Assert.IsTrue (libraryBuilder.Build (library, parameters: ["BuildProjectReferences=false"]),
				"Building without project references must still bind the local Maven artifact requested by Gradle.");
			Assert.IsTrue (File.Exists (libraryBuilder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Com.Google.Auto.Value.IAutoValue.cs"))));
			string directory = Path.Combine (Root, libraryBuilder.ProjectDirectory);
			var dotnet = new DotNetCLI (Path.Combine (directory, library.ProjectFilePath));
			Assert.IsTrue (dotnet.Pack (parameters: ["Configuration=Debug"], msbuildArguments: ["--no-build"]),
				"Packing previously built Maven dependencies must succeed.");
			string package = Path.Combine (directory, library.OutputPath, $"{packageId}.1.0.0.nupkg");
			using (var zip = System.IO.Compression.ZipFile.OpenRead (package)) {
				Assert.IsTrue (zip.Entries.Any (e => e.FullName.StartsWith ("buildTransitive/", StringComparison.Ordinal) && e.FullName.EndsWith (".targets", StringComparison.Ordinal)));
				var script = zip.Entries.Single (e => e.FullName.StartsWith ("buildTransitive/", StringComparison.Ordinal) && e.FullName.EndsWith (".gradle.kts", StringComparison.Ordinal));
				using var reader = new StreamReader (script.Open ());
				string restoreScript = reader.ReadToEnd ();
				Assert.Contains ("org.jetbrains.kotlin:kotlin-stdlib:2.4.21", restoreScript);
				Assert.DoesNotContain ("com.google.auto.value:auto-value-annotations", restoreScript,
					"The package already supplies the Maven artifact; consumers must not restore it through Gradle.");
				Assert.IsFalse (zip.Entries.Any (e => e.FullName.EndsWith (".jar", StringComparison.Ordinal)));
				var aars = zip.Entries.Where (e => e.FullName.EndsWith (".aar", StringComparison.Ordinal)).ToArray ();
				Assert.IsTrue (aars.Length > 0, "The Gradle project's own output must remain in the package.");
				int embeddedJars = 0;
				foreach (var aar in aars) {
					using var stream = aar.Open ();
					using var contents = new System.IO.Compression.ZipArchive (stream, System.IO.Compression.ZipArchiveMode.Read);
					embeddedJars += contents.Entries.Count (e => e.FullName.StartsWith ("libs/", StringComparison.Ordinal) &&
						e.FullName.EndsWith (".jar", StringComparison.Ordinal));
				}
				Assert.AreEqual (1, embeddedJars, "Only the artifact supplied by AndroidMavenLibrary should be embedded.");
			}
			var app = new XamarinAndroidApplicationProject {
				ProjectName = "GradleConsumer",
				OtherBuildItems = {
					new BuildItem.NoActionResource ("build.gradle.kts") {
						Encoding = new System.Text.UTF8Encoding (false),
						TextContent = () => """
							buildscript {}
							plugins { id("com.android.library") version "9.5.1" }
							""",
					},
					new BuildItem.NoActionResource ("src/main/AndroidManifest.xml") {
						Encoding = new System.Text.UTF8Encoding (false),
						TextContent = () => """<manifest xmlns:android="http://schemas.android.com/apk/res/android"><application /></manifest>""",
					},
					new BuildItem.NoActionResource ("src/main/java/example/Local.java") {
						Encoding = new System.Text.UTF8Encoding (false),
						TextContent = () => "package example; public class Local { public static String greet() { return \"local\"; } }",
					},
				},
				Sources = {
					new BuildItem.Source ("UseGradle.cs") {
						TextContent = () => "public class UseGradle { public string Greet () => Example.Local.Greet (); }",
					},
				},
			};
			app.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			app.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			app.SetProperty ("RestoreAdditionalProjectSources", Path.GetDirectoryName (package));
			app.PackageReferences.Add (new Package { Id = packageId, Version = "1.0.0" });
			using var appBuilder = CreateApkBuilder (Path.Combine ("temp", TestName, app.ProjectName));
			Assert.IsTrue (appBuilder.Build (app), "A consuming app must restore the packed Maven dependencies.");
			string dex = appBuilder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lkotlin/Unit;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Local;", dex, AndroidSdkPath),
				"A package-provided Gradle project must not suppress auto-import of the consumer's build file.");

			var projectReferenceApp = new XamarinAndroidApplicationProject { ProjectName = "GradleProjectReferenceConsumer" };
			var gradleReference = new BuildItem.ProjectReference (
				@"..\GradleBinding\GradleBinding.csproj", library.ProjectName, library.ProjectGuid);
			projectReferenceApp.References.Add (gradleReference);
			projectReferenceApp.OtherBuildItems.Add (new BuildItem.NoActionResource ("consumer.pom") {
				TextContent = () => """
					<project>
					  <modelVersion>4.0.0</modelVersion>
					  <groupId>example</groupId>
					  <artifactId>consumer</artifactId>
					  <version>1.0</version>
					  <dependencies>
					    <dependency>
					      <groupId>org.jetbrains.kotlin</groupId>
					      <artifactId>kotlin-stdlib</artifactId>
					      <version>2.4.21</version>
					    </dependency>
					  </dependencies>
					</project>
					""",
			});
			var consumerJar = new BuildItem ("AndroidLibrary", "consumer.jar") {
				TestResourceFileName = "gson-2.7.jar",
				Metadata = {
					{ "Manifest", "consumer.pom" },
					{ "Bind", "false" },
				},
			};
			projectReferenceApp.OtherBuildItems.Add (consumerJar);
			projectReferenceApp.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			using var projectReferenceBuilder = CreateApkBuilder (Path.Combine ("temp", TestName, projectReferenceApp.ProjectName));
			Assert.IsTrue (projectReferenceBuilder.Build (projectReferenceApp), "A project reference must restore the library's Maven payload.");
			string projectReferenceDex = projectReferenceBuilder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lkotlin/Unit;", projectReferenceDex, AndroidSdkPath));

			projectReferenceBuilder.Verbosity = LoggerVerbosity.Detailed;
			projectReferenceBuilder.BuildLogFile = "project-reference-no-dependencies.log";
			Assert.IsTrue (projectReferenceBuilder.Build (projectReferenceApp, doNotCleanupOnUpdate: true,
				parameters: ["BuildProjectReferences=false"]), "Existing Gradle outputs must be forwarded without building references.");
			string noDependenciesLog = File.ReadAllText (Path.Combine (Root, projectReferenceBuilder.ProjectDirectory, projectReferenceBuilder.BuildLogFile));
			Assert.DoesNotContain ("Task \"RunAndroidGradle\"", noDependenciesLog,
				"BuildProjectReferences=false must not launch Gradle in a referenced project.");
			Assert.DoesNotContain ("Task \"MavenDownload\"", noDependenciesLog,
				"BuildProjectReferences=false must not restore Maven artifacts in a referenced project.");
			projectReferenceDex = projectReferenceBuilder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lkotlin/Unit;", projectReferenceDex, AndroidSdkPath),
				"Existing Gradle results must still be forwarded when reference builds are disabled.");

			projectReferenceBuilder.BuildLogFile = "project-reference-after-no-dependencies.log";
			Assert.IsTrue (projectReferenceBuilder.Build (projectReferenceApp, doNotCleanupOnUpdate: true, saveProject: false));
			string normalBuildLog = File.ReadAllText (Path.Combine (Root, projectReferenceBuilder.ProjectDirectory, projectReferenceBuilder.BuildLogFile));
			Assert.DoesNotContain ("Task \"RunAndroidGradle\"", normalBuildLog,
				"Forwarding existing results must not invalidate an unchanged Gradle project.");

			gradleReference.Metadata ["ReferenceOutputAssembly"] = "false";
			projectReferenceApp.OtherBuildItems.Remove (consumerJar);
			projectReferenceBuilder.BuildLogFile = "project-reference-build-order-only.log";
			Assert.IsTrue (projectReferenceBuilder.Build (projectReferenceApp, doNotCleanupOnUpdate: true));
			projectReferenceDex = projectReferenceBuilder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsFalse (DexUtils.ContainsClass ("Lkotlin/Unit;", projectReferenceDex, AndroidSdkPath),
				"A build-order-only reference must not forward Gradle dependencies.");
		}

		[TestMethod]
		[DataRow (true)]
		[DataRow (false)]
		public void AutoImportBuildGradleKts (bool bind)
		{
			var gradle = new BuildItem.NoActionResource ("build.gradle.kts") {
				TextContent = () => """plugins { id("com.android.library") }""",
			};
			var kotlin = new BuildItem.NoActionResource ("src/main/kotlin/example/KotlinGreeting.kt") {
				TextContent = () => """
					package example
					object KotlinGreeting {
					    @JvmStatic fun greet(): String {
					        val map = androidx.collection.ArrayMap<String, String>()
					        map["source"] = "NuGet"
					        return map["source"] ?: error("Missing AndroidX value")
					    }
					}
					""",
			};
			var proj = new XamarinAndroidApplicationProject {
				OtherBuildItems = {
					gradle,
					kotlin,
				},
			};
			proj.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			var collection = new Package { Id = "Xamarin.AndroidX.Collection", Version = "1.5.0.4" };
			proj.PackageReferences.Add (collection);
			// Keep transitive Maven versions fixed while changing only the collection NuGet revision.
			proj.PackageReferences.Add (new Package { Id = "Xamarin.Kotlin.StdLib", Version = "2.4.21" });
			proj.PackageReferences.Add (new Package { Id = "Xamarin.AndroidX.Annotation", Version = "1.9.1.7" });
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
			Assert.IsTrue (DexUtils.ContainsClass ("Landroidx/collection/ArrayMap;", dexFile, AndroidSdkPath), "NuGet must package the AndroidX runtime dependency.");

			// A NuGet-only package revision does not change the Maven coordinates.
			collection.Version = "1.5.0.5";
			builder.BuildLogFile = "nuget-revision.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true));
			Assert.IsTrue (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "An unchanged Maven dependency list must not run Gradle.");

			// A Kotlin change runs Gradle.
			kotlin.TextContent = () => """
				package example
				object KotlinGreeting {
				    @JvmStatic fun greet(): String = "Hello again"
				}
				""";
			proj.Touch ("src/main/kotlin/example/KotlinGreeting.kt");

			builder.BuildLogFile = "kotlin-change.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Kotlin-only build should have succeeded.");
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "A Kotlin change must run Gradle.");

			gradle.TextContent = () => $$"""
				plugins { id("com.android.library") }
				dependencies {
				    debugImplementation("androidx.collection:collection:1.4.5")
				    releaseCompileOnly("androidx.annotation:annotation:1.8.0")
				}
				afterEvaluate {
				    configurations.getByName("releaseCompileClasspath").resolve()
				}
				val verifyNuGetDefaults = tasks.register("verifyNuGetDefaults") {
				    doLast {
				        val artifacts = configurations.getByName("releaseCompileClasspath").resolvedConfiguration.resolvedArtifacts
				        val collectionArtifacts = artifacts.filter { it.moduleVersion.id.group == "androidx.collection" }
				        check(collectionArtifacts.any { it.moduleVersion.id.name == "collection-jvm" } &&
				            collectionArtifacts.all { it.moduleVersion.id.version == "1.5.0" }) {
				            "Expected NuGet androidx.collection defaults at 1.5.0, found: " + collectionArtifacts.map { it.moduleVersion.id }
				        }
				        val compileAnnotation = artifacts.filter { it.moduleVersion.id.group == "androidx.annotation" }
				        check(compileAnnotation.any { it.moduleVersion.id.name == "annotation-jvm" && it.moduleVersion.id.version == "1.8.0" }) {
				            "A NuGet transitive must not upgrade the explicit release annotation: " + compileAnnotation.map { it.moduleVersion.id }
				        }
				        val runtimeAnnotationArtifacts = configurations.getByName("releaseRuntimeClasspath").resolvedConfiguration.resolvedArtifacts
				            .filter { it.moduleVersion.id.group == "androidx.annotation" }
				        check(runtimeAnnotationArtifacts.isEmpty()) {
				            "A compile-only AndroidX annotation must not be added to the runtime classpath: " + runtimeAnnotationArtifacts.map { it.moduleVersion.id }
				        }
				        val debugCollection = configurations.getByName("debugCompileClasspath").resolvedConfiguration.resolvedArtifacts
				            .filter { it.moduleVersion.id.group == "androidx.collection" }
				        check(debugCollection.isNotEmpty() && debugCollection.all { it.moduleVersion.id.version == "1.4.5" }) {
				            "Expected explicit debug androidx.collection at 1.4.5, found: " + debugCollection.map { it.moduleVersion.id }
				        }
				    }
				}
				tasks.matching { it.name == "assembleRelease" }.configureEach { dependsOn(verifyNuGetDefaults) }
				""";
			proj.Touch ("build.gradle.kts");
			builder.BuildLogFile = "build4.log";
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Gradle script change build should have succeeded.");
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"), "A Gradle script change must run Gradle.");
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

			var appModule = new AndroidGradleModule (Path.Combine (GradleTestProjectDir, "TestAppModule")) {
				IsApplication = true,
			};
			var libraryModule = new AndroidGradleModule (Path.Combine (GradleTestProjectDir, "TestLibModule"));
			var gradleProject = new AndroidGradleProject (GradleTestProjectDir) {
				Modules = {
					appModule,
					libraryModule,
				},
			};
			gradleProject.Create ();
			// Give this test a separate daemon so earlier Gradle tests cannot consume its Metaspace limit.
			File.AppendAllText (Path.Combine (GradleTestProjectDir, "gradle.properties"), "\norg.gradle.jvmargs=-Xmx512m -XX:MaxMetaspaceSize=1g\n");
			File.AppendAllText (Path.Combine (appModule.ModuleDirectory, "build.gradle.kts"), """

				dependencies {
				    implementation(project(":TestLibModule"))
				}

				val verifyNuGetDefaults = tasks.register("verifyNuGetDefaults") {
				    notCompatibleWithConfigurationCache("The test resolves another project's compile classpath")
				    doLast {
				        val libraryCompileClasspath = project(":TestLibModule")
				            .configurations.getByName("releaseCompileClasspath")
				        val collectionArtifacts = libraryCompileClasspath.resolvedConfiguration.resolvedArtifacts
				            .filter {
				                it.moduleVersion.id.group == "androidx.collection" &&
				                    it.moduleVersion.id.version == "1.5.0"
				            }
				        check(collectionArtifacts.isEmpty()) {
				            "An application build must not inject NuGet dependencies into its library projects: $collectionArtifacts"
				        }
				    }
				}
				tasks.matching { it.name == "assembleRelease" }.configureEach { dependsOn(verifyNuGetDefaults) }
				""");
			Assert.IsTrue (File.Exists (Path.Combine (GradleTestProjectDir, TestEnvironment.IsWindows ? "gradlew.bat" : "gradlew")));
			var moduleName = gradleProject.Modules.First ().Name;

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "Configuration", "Release" },
						},
					},
				},
			};
			proj.PackageReferences.Add (new Package { Id = "Xamarin.AndroidX.Collection", Version = "1.5.0.4" });
			proj.SetRuntime (runtime);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");
			Assert.IsTrue (File.Exists (Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, $"{moduleName}-release-unsigned.apk")));
		}

		[TestMethod]
		public void BuildRootLibraryWithChildLibrary ()
		{
			var childLibraryModule = new AndroidGradleModule (Path.Combine (GradleTestProjectDir, "TestLibModule"));
			var gradleProject = new AndroidGradleProject (GradleTestProjectDir) {
				Modules = {
					childLibraryModule,
				},
			};
			gradleProject.Create ();

			string libraryPlugin = $"id(\"com.android.library\") version \"{gradleProject.AgpVersion}\" apply false";
			string rootBuildFile = File.ReadAllText (gradleProject.BuildFilePath);
			Assert.Contains (libraryPlugin, rootBuildFile);
			rootBuildFile = rootBuildFile.Replace (libraryPlugin,
				$"id(\"com.android.library\") version \"{gradleProject.AgpVersion}\"", StringComparison.Ordinal);
			File.WriteAllText (gradleProject.BuildFilePath, rootBuildFile + """

				afterEvaluate {
				    val artifacts = configurations.getByName("releaseCompileClasspath").resolvedConfiguration.resolvedArtifacts
				    check(artifacts.any {
				        it.moduleVersion.id.group == "androidx.collection" &&
				            it.moduleVersion.id.version == "1.5.0"
				    }) {
				        "The selected root library must receive NuGet Maven dependencies: " + artifacts.map { it.moduleVersion.id }
				    }
				}
				""");
			File.AppendAllText (Path.Combine (childLibraryModule.ModuleDirectory, "build.gradle.kts"), """

				afterEvaluate {
				    val artifacts = configurations.getByName("releaseCompileClasspath").resolvedConfiguration.resolvedArtifacts
				    check(artifacts.none {
				        it.moduleVersion.id.group == "androidx.collection" &&
				            it.moduleVersion.id.version == "1.5.0"
				    }) {
				        "The unselected child library must not receive NuGet Maven dependencies: " + artifacts.map { it.moduleVersion.id }
				    }
				}
				""");
			File.AppendAllText (Path.Combine (GradleTestProjectDir, "gradle.properties"), "\norg.gradle.configuration-cache=false\n");

			var proj = new XamarinAndroidApplicationProject {
				OtherBuildItems = {
					new BuildItem (KnownProperties.AndroidGradleProject, gradleProject.BuildFilePath) {
						Metadata = {
							{ "Configuration", "Release" },
						},
					},
				},
			};
			proj.PackageReferences.Add (new Package { Id = "Xamarin.AndroidX.Collection", Version = "1.5.0.4" });

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "A root Android library build should not fail when a child library resolves its compile classpath.");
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
							{ "ResolveDependencies", "false" },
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
