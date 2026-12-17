using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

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
		public void PackMavenDependenciesTransitively ()
		{
			string packageId = "GradleDependencyPack." + Guid.NewGuid ().ToString ("N");
			var library = new XamarinAndroidBindingProject {
				ProjectName = "GradleBinding",
				OtherBuildItems = {
					new BuildItem.NoActionResource ("build.gradle.kts") {
						TextContent = () => """
							plugins { id("com.android.library") }
							dependencies {
							    api("com.google.auto.value:auto-value-annotations:1.6.3")
							    implementation("androidx.annotation:annotation-experimental:1.3.0")
							}
							""",
					},
					new BuildItem.NoActionResource ("src/main/java/example/Producer.java") {
						Encoding = new System.Text.UTF8Encoding (false),
						TextContent = () => "package example; public class Producer {}",
					},
					new BuildItem.NoActionResource ("build/GradleDependencyPack.AuthoredBuild.targets") {
						TextContent = () => """
							<Project>
							  <Target Name="_RecordGradleAuthoredBuildImport" BeforeTargets="Build">
							    <WriteLinesToFile File="$(IntermediateOutputPath)authored-build-imported.txt" Lines="true" Overwrite="true" />
							  </Target>
							</Project>
							""",
						MetadataValues = "Pack=true;PackagePath=build/GradleDependencyPack.AuthoredBuild.targets",
					},
					new BuildItem.NoActionResource ("buildTransitive/GradleDependencyPack.AuthoredBuildTransitive.targets") {
						TextContent = () => """
							<Project>
							  <Target Name="_RecordGradleAuthoredBuildTransitiveImport" BeforeTargets="Build">
							    <WriteLinesToFile File="$(IntermediateOutputPath)authored-buildTransitive-imported.txt" Lines="true" Overwrite="true" />
							  </Target>
							</Project>
							""",
						MetadataValues = "Pack=true;PackagePath=buildTransitive/GradleDependencyPack.AuthoredBuildTransitive.targets",
					},
				},
			};
			library.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			library.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			library.SetProperty ("IsPackable", "false");
			using var libraryBuilder = CreateDllBuilder (Path.Combine ("temp", TestName, library.ProjectName));
			Assert.IsTrue (libraryBuilder.Build (library));
			string libraryDirectory = Path.Combine (Root, libraryBuilder.ProjectDirectory);
			var dotnet = new DotNetCLI (Path.Combine (libraryDirectory, library.ProjectFilePath));
			Assert.IsTrue (dotnet.Pack (parameters: ["Configuration=Debug", "IsPackable=true", $"PackageId={packageId}"], msbuildArguments: ["--no-build"]));
			Assert.IsTrue (dotnet.LastBuildOutput.Any (line => line.Contains ("warning XAGRDL1005", StringComparison.Ordinal)));
			string feed = Path.Combine (libraryDirectory, library.OutputPath);
			using (var zip = ZipFile.OpenRead (Path.Combine (feed, $"{packageId}.1.0.0.nupkg"))) {
				string targetsPath = $"buildTransitive/{packageId}.targets";
				var targets = zip.Entries.Single (e => e.FullName == targetsPath);
				var script = zip.Entries.Single (e => e.FullName == Path.ChangeExtension (targets.FullName, ".gradle.kts"));
				Assert.IsTrue (zip.Entries.Any (e => e.FullName == "build/GradleDependencyPack.AuthoredBuild.targets"));
				Assert.IsTrue (zip.Entries.Any (e => e.FullName == "buildTransitive/GradleDependencyPack.AuthoredBuildTransitive.targets"));
				using (var targetsReader = new StreamReader (targets.Open ())) {
					string packageTargets = targetsReader.ReadToEnd ();
					Assert.Contains ("Configuration=\"Release\"", packageTargets);
					Assert.Contains ("ModuleName=\"\"", packageTargets);
					Assert.Contains ("OutputPath=\"\"", packageTargets);
					Assert.Contains ("ResolveDependencies=\"true\"", packageTargets);
				}
				using var reader = new StreamReader (script.Open ());
				string restore = reader.ReadToEnd ();
				Assert.Contains ("implementation(\"com.google.auto.value:auto-value-annotations:1.6.3\")", restore);
				Assert.Contains ("implementation(\"androidx.annotation:annotation-experimental:1.3.0\")", restore);
				Assert.DoesNotContain ("annotation-experimental:1.3.0@aar", restore);
				Assert.DoesNotContain ("Attribute.of(\"artifactType\"", restore);
				Assert.Contains ("isTransitive = false", restore);
				Assert.DoesNotContain (libraryDirectory, restore);
				Assert.IsFalse (zip.Entries.Any (e => e.Name.EndsWith (".jar", StringComparison.Ordinal) ||
					e.Name.StartsWith ("annotation-experimental", StringComparison.Ordinal)));
				var aars = zip.Entries.Where (e => e.Name.EndsWith (".aar", StringComparison.Ordinal)).ToArray ();
				Assert.IsTrue (aars.Length > 0, "The Gradle project's own AAR must remain in the package.");
				foreach (var aar in aars) {
					using var archive = new ZipArchive (aar.Open (), ZipArchiveMode.Read);
					Assert.IsFalse (archive.Entries.Any (e => e.FullName.StartsWith ("libs/", StringComparison.Ordinal) && e.Name.EndsWith (".jar", StringComparison.Ordinal)));
				}
			}

			string parentPackageId = packageId + ".Parent";
			using (var zip = ZipFile.Open (Path.Combine (feed, $"{parentPackageId}.1.0.0.nupkg"), ZipArchiveMode.Create))
			using (var nuspec = new StreamWriter (zip.CreateEntry ($"{parentPackageId}.nuspec").Open ())) {
				nuspec.Write ($"""
					<package>
					  <metadata>
					    <id>{parentPackageId}</id><version>1.0.0</version>
					    <authors>Android tests</authors><description>Transitive Gradle dependency fixture.</description>
					    <dependencies><dependency id="{packageId}" version="[1.0.0]" /></dependencies>
					  </metadata>
					</package>
					""");
			}
			var app = new XamarinAndroidApplicationProject {
				ProjectName = "GradleConsumer",
				OtherBuildItems = {
					new BuildItem.NoActionResource ("build.gradle.kts") {
						TextContent = () => """
							plugins { id("com.android.library") }
							dependencies { }
							""",
					},
					new BuildItem.NoActionResource ("custom.init.gradle.kts") {
						TextContent = () => "gradle.settingsEvaluated { }",
					},
					new BuildItem.NoActionResource ("Directory.Build.targets") {
						TextContent = () => """
							<Project>
							  <ItemDefinitionGroup>
							    <AndroidGradleProject>
							      <Configuration>DemoRelease</Configuration>
							      <ModuleName>missing</ModuleName>
							      <OutputPath>shared-output</OutputPath>
							      <ResolveDependencies>false</ResolveDependencies>
							    </AndroidGradleProject>
							  </ItemDefinitionGroup>
							  <Target Name="RecordGradleInputsForTest" AfterTargets="_GetBuildAndroidGradleProjectsInputs">
							    <WriteLinesToFile File="$(IntermediateOutputPath)gradle.inputs.txt" Lines="@(_GradleInputs)" Overwrite="true" />
							  </Target>
							</Project>
							""",
					},
				},
				Sources = {
					new BuildItem.Source ("UseGradle.cs") {
						TextContent = () => "public class UseGradle { public System.Type Binding => typeof (Com.Google.Auto.Value.IAutoValue); }",
					},
				},
			};
			app.SetProperty ("AndroidGradleRepositoryUrl", TestEnvironment.DotNetPublicMaven);
			app.SetProperty ("EnableDefaultAndroidGradleItems", "false");
			app.SetProperty ("_AGPInitScriptPath", "$(MSBuildProjectDirectory)\\custom.init.gradle.kts");
			app.SetProperty ("RestoreAdditionalProjectSources", feed);
			app.PackageReferences.Add (new Package { Id = parentPackageId, Version = "1.0.0" });
			app.PackageReferences.Add (new Package { Id = packageId, Version = "1.0.0" });
			using var appBuilder = CreateApkBuilder (Path.Combine ("temp", TestName, app.ProjectName));
			Assert.IsTrue (appBuilder.Build (app));
			string dex = appBuilder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lcom/google/auto/value/AutoValue;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClass ("Landroidx/annotation/experimental/Experimental;", dex, AndroidSdkPath));
			string gradleInputs = File.ReadAllText (Path.Combine (Root, appBuilder.ProjectDirectory, app.IntermediateOutputPath, "gradle.inputs.txt"));
			Assert.Contains ("net.android.init.gradle.kts", gradleInputs);
		}

		[TestMethod]
		[DataRow (false, false)]
		[DataRow (true, false)]
		[DataRow (true, true)]
		public void ExportDependenciesForSelectedLibraryVariants (bool aggregate, bool divergent)
		{
			var module = new AndroidGradleModule (Path.Combine (GradleTestProjectDir, "lib"));
			module.JavaSources.Add (new AndroidItem.AndroidJavaSource ("Greeting.kt") {
				TextContent = () => """
					package example.lib
					fun greeting() = listOf("Hello").first()
					""",
			});
			module.BuildGradleFileContent = $$"""
				plugins { id("com.android.library") }
				android {
				    namespace = "example.lib"
				    compileSdk = {{module.CompileSdk}}
				    flavorDimensions += "edition"
				    productFlavors {
				        create("demo") { dimension = "edition" }
				        create("paid") { dimension = "edition" }
				    }
				}
				val sharedDependencies = configurations.create("sharedDependencies")
				configurations.getByName("releaseApi").extendsFrom(sharedDependencies)
				dependencies {
				    add("releaseApi", "example:dependency:1.0")
				    implementation("example:dependency:1.0:extra")
				    add("sharedDependencies", "example:shared:1.0")
				    val renamed = create("example:renamed:1.0") as org.gradle.api.artifacts.ExternalModuleDependency
				    renamed.artifact { name = "alternate"; type = "jar"; classifier = "extra" }
				    add("releaseApi", renamed)
				    add("releaseApi", "example:capability:1.0") {
				        capabilities { requireCapability("example:capability-test-fixtures") }
				    }
				    {{(!aggregate || divergent ? """add("paidImplementation", "example:dependency:2.0")""" : "")}}
				}
				afterEvaluate {
				    dependencies.add("releaseApi", "example:late:1.0")
				    {{(aggregate && !divergent ? """dependencies.add("sharedDependencies", "org.jetbrains.kotlin:kotlin-stdlib")""" : "")}}
				}
				""";
			var gradle = new AndroidGradleProject (GradleTestProjectDir) {
				AgpVersion = "9.5.1",
				GradleVersion = null,
				Modules = { module },
			};
			gradle.Create ();
			string settings = Path.Combine (GradleTestProjectDir, "settings.gradle.kts");
			File.WriteAllText (settings, File.ReadAllText (settings).Replace (
				"dependencyResolutionManagement {", """
				dependencyResolutionManagement {
				    repositories {
				        maven {
				            url = uri("repo")
				            content { includeGroup("example") }
				            metadataSources { gradleMetadata(); mavenPom() }
				        }
				    }
				""", StringComparison.Ordinal));
			void CreateMavenModule (string name, string version, params string[] artifacts)
			{
				string repository = Path.Combine (GradleTestProjectDir, "repo", "example", name, version);
				Directory.CreateDirectory (repository);
				File.WriteAllText (Path.Combine (repository, $"{name}-{version}.pom"),
					$"<project><modelVersion>4.0.0</modelVersion><groupId>example</groupId><artifactId>{name}</artifactId><version>{version}</version></project>");
				foreach (string artifact in artifacts) {
					using var jar = ZipFile.Open (Path.Combine (repository, artifact), ZipArchiveMode.Create);
				}
			}
			CreateMavenModule ("dependency", "1.0", "dependency-1.0.jar", "dependency-1.0-extra.jar");
			CreateMavenModule ("dependency", "2.0", "dependency-2.0.jar", "dependency-2.0-extra.jar");
			CreateMavenModule ("shared", "1.0", "shared-1.0.jar");
			CreateMavenModule ("late", "1.0", "late-1.0.jar");
			CreateMavenModule ("renamed", "1.0", "alternate-1.0-extra.jar");
			string capabilityRepository = Path.Combine (GradleTestProjectDir, "repo", "example", "capability", "1.0");
			CreateMavenModule ("capability", "1.0", "capability-1.0.jar", "capability-1.0-test-fixtures.jar");
			File.WriteAllText (Path.Combine (capabilityRepository, "capability-1.0.pom"), """
				<!-- do_not_remove: published-with-gradle-metadata -->
				<project><modelVersion>4.0.0</modelVersion><groupId>example</groupId><artifactId>capability</artifactId><version>1.0</version></project>
				""");
			File.WriteAllText (Path.Combine (capabilityRepository, "capability-1.0.module"), $$"""
				{
				  "formatVersion": "1.1",
				  "component": { "group": "example", "module": "capability", "version": "1.0" },
				  "variants": [
				    {
				      "name": "apiElements",
				      "attributes": { "org.gradle.category": "library", "org.gradle.dependency.bundling": "external", "org.gradle.libraryelements": "jar", "org.gradle.usage": "java-api" },
				      "capabilities": [{ "group": "example", "name": "capability", "version": "1.0" }],
				      "files": [{ "name": "capability-1.0.jar", "url": "capability-1.0.jar" }]
				    },
				    {
				      "name": "runtimeElements",
				      "attributes": { "org.gradle.category": "library", "org.gradle.dependency.bundling": "external", "org.gradle.libraryelements": "jar", "org.gradle.usage": "java-runtime" },
				      "capabilities": [{ "group": "example", "name": "capability", "version": "1.0" }],
				      "files": [{ "name": "capability-1.0.jar", "url": "capability-1.0.jar" }]
				    },
				    {
				      "name": "testFixturesApiElements",
				      "attributes": { "org.gradle.category": "library", "org.gradle.dependency.bundling": "external", "org.gradle.libraryelements": "jar", "org.gradle.usage": "java-api" },
				      "capabilities": [{ "group": "example", "name": "capability-test-fixtures", "version": "1.0" }],
				      "files": [{ "name": "capability-1.0-test-fixtures.jar", "url": "capability-1.0-test-fixtures.jar" }]
				    },
				    {
				      "name": "testFixturesRuntimeElements",
				      "attributes": { "org.gradle.category": "library", "org.gradle.dependency.bundling": "external", "org.gradle.libraryelements": "jar", "org.gradle.usage": "java-runtime" },
				      "capabilities": [{ "group": "example", "name": "capability-test-fixtures", "version": "1.0" }],
				      "files": [{ "name": "capability-1.0-test-fixtures.jar", "url": "capability-1.0-test-fixtures.jar" }]
				    }
				  ]
				}
				""");

			string jdk = AndroidSdkResolver.GetJavaSdkPath ();
			string wrapper = Path.Combine (GradleTestProjectDir, "gradle", "wrapper", "gradle-wrapper.jar");
			string init = Path.Combine (XABuildPaths.TopDirectory, "src", "Xamarin.Android.Build.Tasks", "Resources", "net.android.init.gradle.kts");
			string manifest = Path.Combine (GradleTestProjectDir, "dependencies.json");
			string assemble = aggregate ? "assembleRelease" : "assembleDemoRelease";
			var result = RunProcessWithExitCode (Path.Combine (jdk, "bin", "java"),
				$"-cp \"{wrapper}\" org.gradle.wrapper.GradleWrapperMain -p \"{GradleTestProjectDir}\" :lib:netAndroidBuild --no-daemon --init-script \"{init}\" -PnetAndroidAssembleTask=lib:{assemble} \"-PnetAndroidDependencyManifest={manifest}\"",
				timeoutInSeconds: 180, environment: new Dictionary<string, string> {
					["ANDROID_HOME"] = AndroidSdkPath,
					["JAVA_HOME"] = jdk,
					["RUNNINGONCI"] = "true",
				});
			if (divergent) {
				Assert.AreNotEqual (0, result.code, result.stdOutput + result.stdError);
				Assert.Contains ("Select a single Android variant", result.stdOutput + result.stdError);
				Assert.IsFalse (File.Exists (manifest));
				return;
			}
			Assert.AreEqual (0, result.code, result.stdOutput + result.stdError);
			Assert.IsTrue (File.Exists (Path.Combine (module.ModuleDirectory, "build", "outputs", "aar", "lib-demo-release.aar")));
			Assert.AreEqual (aggregate, File.Exists (Path.Combine (module.ModuleDirectory, "build", "outputs", "aar", "lib-paid-release.aar")));

			using var json = JsonDocument.Parse (File.ReadAllText (manifest));
			var stdlib = json.RootElement.GetProperty ("outputs").EnumerateArray ()
				.Single (item => item.GetProperty ("javaArtifact").GetString ()?.StartsWith ("org.jetbrains.kotlin:kotlin-stdlib:", StringComparison.Ordinal) == true);
			Assert.AreEqual (aggregate, stdlib.GetProperty ("bind").GetBoolean (),
				"Bind the Kotlin standard library only if the project explicitly exposes it through API.");
			var dependencies = json.RootElement.GetProperty ("outputs").EnumerateArray ()
				.Where (item => item.GetProperty ("javaArtifact").GetString ()?.StartsWith ("example:", StringComparison.Ordinal) == true)
				.ToDictionary (item => item.GetProperty ("javaArtifact").GetString () ?? "", item => item.GetProperty ("bind").GetBoolean ());
			Assert.HasCount (6, dependencies);
			Assert.IsTrue (dependencies ["example:dependency:1.0"], "The flavored variant must include releaseApi.");
			Assert.IsFalse (dependencies ["example:dependency:1.0:extra"], "The implementation-only classifier must not be bound.");
			Assert.IsFalse (dependencies.ContainsKey ("example:dependency:2.0"), "The paid-only dependency must not leak into demoRelease.");
			Assert.IsTrue (dependencies ["example:shared:1.0"], "Dependencies inherited by releaseApi must be bound.");
			Assert.IsTrue (dependencies ["example:late:1.0"], "API dependencies added from afterEvaluate must be bound.");
			Assert.IsTrue (dependencies ["example:renamed:1.0:extra"], "Use the resolved classifier when artifact names differ from the module.");
			var renamed = json.RootElement.GetProperty ("outputs").EnumerateArray ()
				.Single (item => item.GetProperty ("javaArtifact").GetString () == "example:renamed:1.0:extra");
			Assert.AreEqual ("alternate", renamed.GetProperty ("artifactSelector").GetProperty ("name").GetString ());
			Assert.AreEqual ("jar", renamed.GetProperty ("artifactSelector").GetProperty ("extension").GetString ());
			Assert.IsTrue (dependencies ["example:capability:1.0:test-fixtures"], "Bind the artifact selected by an API capability.");
		}

		[TestMethod]
		public void ConsumeGradleDependencies ()
		{
			string repository = Path.Combine (GradleTestProjectDir, "repo");
			AddArtifact ("api", "Api");
			AddArtifact ("runtime", "Runtime");
			bool includeRuntime = true;
			var proj = new XamarinAndroidApplicationProject {
				OtherBuildItems = {
					new BuildItem.NoActionResource ("build.gradle.kts") {
						TextContent = () => $$"""
							plugins { id("com.android.library") version "9.5.1" }
							android { namespace = "example.gradle" }
							dependencies {
							    api("example:api:1.0")
							    {{(includeRuntime ? """implementation("example:runtime:1.0")""" : "")}}
							}
							""",
					},
					new BuildItem.NoActionResource ("settings.gradle.kts") {
						TextContent = () => $$"""
							pluginManagement { repositories { maven { url = uri("{{TestEnvironment.DotNetPublicMaven}}") } } }
							dependencyResolutionManagement {
							    repositories {
							        maven { url = uri("{{new Uri (repository).AbsoluteUri}}"); content { includeGroup("example") } }
							        maven { url = uri("{{TestEnvironment.DotNetPublicMaven}}") }
							    }
							}
							rootProject.name = "dependencies"
							""",
					},
				},
				Sources = {
					new BuildItem.Source ("UseGradle.cs") {
						TextContent = () => "public class UseGradle { public string Greet () => Example.Api.Greet (); }",
					},
				},
			};
			proj.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			proj.SetProperty ("_AndroidGradleResolveDependencies", "true");
			using var builder = CreateApkBuilder ();
			builder.Verbosity = LoggerVerbosity.Detailed;
			Assert.IsTrue (builder.Build (proj));
			string intermediate = Path.Combine (Root, builder.ProjectDirectory, proj.IntermediateOutputPath);
			string dex = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Api;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Runtime;", dex, AndroidSdkPath));
			Assert.IsFalse (Directory.EnumerateFiles (intermediate, "Example.Runtime.cs", SearchOption.AllDirectories).Any (),
				"An implementation dependency must not generate a binding.");

			string resultsList = Path.Combine (intermediate, "gradle", "gradle.results.files");
			var lastWrite = File.GetLastWriteTimeUtc (resultsList);
			Assert.IsTrue (builder.DesignTimeBuild (proj, "_BuildAndroidGradleProjects", doNotCleanupOnUpdate: true,
				parameters: ["_AndroidGradleResolveDependencies=false"]));
			Assert.AreEqual (lastWrite, File.GetLastWriteTimeUtc (resultsList), "Design-time builds must not change the build's Gradle inventory.");

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true));
			Assert.IsTrue (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"));
			Assert.IsTrue (builder.Output.IsTargetSkipped ("_CompileToDalvik"));

			string manifest = Directory.EnumerateFiles (intermediate, "net-android-gradle.dependencies.json", SearchOption.AllDirectories).Single ();
			File.Delete (manifest);
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true));
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_RunAndroidGradleProjects"));
			Assert.IsTrue (File.Exists (manifest));

			includeRuntime = false;
			proj.Touch ("build.gradle.kts");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true));
			Assert.IsFalse (builder.Output.IsTargetSkipped ("_CompileToDalvik"));
			dex = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsFalse (DexUtils.ContainsClass ("Lexample/Runtime;", dex, AndroidSdkPath));

			includeRuntime = true;
			var library = new XamarinAndroidBindingProject { ProjectName = "GradleBinding" };
			foreach (var item in proj.OtherBuildItems.Where (item => item.Include () is "build.gradle.kts" or "settings.gradle.kts")) {
				library.OtherBuildItems.Add (item);
			}
			library.SetProperty ("EnableDefaultAndroidGradleItems", "true");
			library.SetProperty ("_AndroidGradleResolveDependencies", "true");
			using var libraryBuilder = CreateDllBuilder (Path.Combine ("temp", TestName, library.ProjectName));
			Assert.IsTrue (libraryBuilder.Build (library));

			var consumer = new XamarinAndroidApplicationProject { ProjectName = "GradleConsumer" };
			consumer.AddReference (library);
			consumer.SetProperty ("_AndroidGradleResolveDependencies", "true");
			using var consumerBuilder = CreateApkBuilder (Path.Combine ("temp", TestName, consumer.ProjectName));
			Assert.IsTrue (consumerBuilder.Build (consumer));
			dex = consumerBuilder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Api;", dex, AndroidSdkPath), "The consumer must package the bound Java class from the project reference.");
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/Runtime;", dex, AndroidSdkPath), "The consumer must also package implementation-only dependencies.");

			void AddArtifact (string name, string className)
			{
				string path = Path.Combine (repository, "example", name, "1.0");
				string sources = Path.Combine (GradleTestProjectDir, "sources", name);
				Directory.CreateDirectory (path);
				Directory.CreateDirectory (Path.Combine (sources, "example"));
				byte [] jar = new JarContentBuilder {
					BaseDirectory = sources,
					JavaSourceFileName = $"example/{className}.java",
					JavaSourceText = $"package example; public class {className} {{ public static String greet() {{ return \"hello\"; }} }}",
					JarFileName = $"{name}-1.0.jar",
				}.Build ();
				File.WriteAllBytes (Path.Combine (path, $"{name}-1.0.jar"), jar);
				File.WriteAllText (Path.Combine (path, $"{name}-1.0.pom"),
					$"<project><modelVersion>4.0.0</modelVersion><groupId>example</groupId><artifactId>{name}</artifactId><version>1.0</version></project>");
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
