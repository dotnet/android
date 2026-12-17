using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using System.Collections.Generic;
using Microsoft.Android.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Build.Tests;

[TestClass]
[DoNotParallelize]
public class AndroidGradleTargetsTests : BaseTest
{
	[TestMethod]
	[DataRow ("build/GradlePackageConflict.targets")]
	[DataRow ("buildTransitive/GradlePackageConflict.targets")]
	[DataRow ("buildTransitive/GradlePackageConflict.gradle.kts")]
	public void GradlePackRejectsPackageIdTargetConflict (string packagePath)
	{
		string directory = Path.Combine (Root, "temp", TestName);
		Directory.CreateDirectory (Path.Combine (directory, "obj", "net12.0", "gradle-pack"));
		File.WriteAllText (Path.Combine (directory, "obj", "net12.0", "gradle-pack", "restore.targets"), "<Project />");
		string target = Path.Combine (directory, "authored.targets");
		File.WriteAllText (target, "<Project />");
		string repo = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		string sdkToolsDirectory = typeof (AndroidGradleTargetsTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute> ()
			.Single (attribute => attribute.Key == "SdkPackToolsDirectory").Value ?? throw new InvalidOperationException ("Missing SDK tools directory metadata.");
		string gradleTargets = Path.Combine (repo, "src", "Xamarin.Android.Build.Tasks", "MSBuild", "Xamarin", "Android", "Microsoft.Android.Sdk.Bindings.Gradle.targets");
		string project = Path.Combine (directory, "test.csproj");
		File.WriteAllText (project, $"""
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>
			    <TargetFramework>net12.0</TargetFramework>
			    <PackageId>GradlePackageConflict</PackageId>
			    <IntermediateOutputPath>{Path.Combine (directory, "obj")}{Path.DirectorySeparatorChar}</IntermediateOutputPath>
			  </PropertyGroup>
			  <ItemGroup>
			    <TfmSpecificPackageFile Include="{target}" PackagePath="{packagePath}" />
			  </ItemGroup>
			  <UsingTask TaskName="Xamarin.Android.Tasks.AndroidError" AssemblyFile="{Path.Combine (sdkToolsDirectory, "Xamarin.Android.Build.Tasks.dll")}" />
			  <Import Project="{gradleTargets}" />
			</Project>
			""");
		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";

		var result = NativeAotBootstrapTestTools.Run (dotnet, ["msbuild", project, "-t:_AndroidPackGradleDependencies", "-nr:false"]);

		Assert.AreNotEqual (0, result.ExitCode, result.Output + result.Error);
		Assert.Contains ("XAGRDL1006", result.Output + result.Error);
		Assert.Contains (packagePath, result.Output + result.Error);
	}

	[TestMethod]
	[DataRow ("", "false", "")]
	[DataRow ("1.0", "false", "")]
	[DataRow ("2.0", "true", "XAGRDL1004")]
	[DataRow ("0.9", "true", "XAGRDL1003")]
	public void GradleReusesExistingJavaPayload (string existingVersion, string existingBind, string diagnostic)
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		string existingJar = existingVersion.Length == 0 ? gradleJar : Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (existingJar, []);
		var existing = new TaskItem (existingJar);
		if (existingVersion.Length != 0) {
			existing.SetMetadata ("JavaArtifact", $"example:dependency:{existingVersion}");
		}
		existing.SetMetadata ("Bind", existingBind);
		existing.SetMetadata ("Pack", "false");
		task.ExistingAndroidLibraries = [existing];
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.AreEqual (diagnostic != "XAGRDL1003", task.RunTask ());
		if (diagnostic == "XAGRDL1003") {
			Assert.AreEqual (diagnostic, engine.Errors.Single ().Code);
			Assert.IsEmpty (task.AndroidLibraries ?? []);
			return;
		}
		Assert.AreEqual (diagnostic, engine.Warnings.SingleOrDefault ()?.Code ?? "");
		Assert.AreEqual (existing, (task.ReplacedAndroidLibraries ?? []).Single ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (existingJar, library.ItemSpec);
		Assert.AreEqual ("true", library.GetMetadata ("Bind"));
		Assert.AreEqual ("false", library.GetMetadata ("Pack"));
		Assert.AreEqual ("Existing", library.GetMetadata ("_AndroidGradleDependency"));
		Assert.AreEqual ($"example:dependency:{(existingVersion.Length == 0 ? "1.0" : existingVersion)}", library.GetMetadata ("_AndroidGradleDependencyArtifact"));
	}

	[TestMethod]
	[DataRow ("2.0", true, "XAGRDL1004")]
	[DataRow ("0.9", true, "XAGRDL1003")]
	[DataRow ("0.9", false, "XAGRDL1003")]
	public void GradleReconcilesPayloadWithUpstreamBinding (string version, bool bind, string diagnostic)
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory, bind);
		string referenceJar = Path.Combine (directory, "reference.jar");
		File.WriteAllBytes (referenceJar, []);
		var reference = new TaskItem (referenceJar);
		reference.SetMetadata ("_AndroidGradleDependencyArtifact", $"example:dependency:{version}");
		reference.SetMetadata ("_AndroidGradleUpstreamBindingVersion", version);
		task.ProjectReferenceLibraries = [reference];
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.AreEqual (diagnostic != "XAGRDL1003", task.RunTask ());
		if (diagnostic == "XAGRDL1003") {
			Assert.AreEqual (diagnostic, engine.Errors.Single ().Code);
			Assert.IsEmpty (task.AndroidLibraries ?? []);
			return;
		}
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (referenceJar, library.ItemSpec);
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		Assert.AreEqual (diagnostic, engine.Warnings.Single ().Code);
	}

	[TestMethod]
	public void GradlePackPreservesCustomArtifactSelector ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string jar = Path.Combine (directory, "dependency.jar");
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new {
				path = jar, kind = "jar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0:extra",
				artifactSelector = new { name = "alternate", type = "jar", extension = "jar", classifier = "extra" },
				variantCapabilities = new [] { new { group = "example", name = "dependency-feature", version = "1.0" } },
				variantAttributes = new [] { new { name = "org.gradle.usage", type = "org.gradle.api.attributes.Usage", value = "java-api" } },
			} },
		}));
		task.PackTargetsPath = Path.Combine (directory, "restore.targets");

		Assert.IsTrue (task.RunTask ());
		string restore = File.ReadAllText (Path.Combine (directory, "restore.gradle.kts"));
		Assert.Contains ("implementation(\"example:dependency:1.0\")", restore);
		Assert.Contains ("name = \"alternate\"", restore);
		Assert.Contains ("classifier = \"extra\"", restore);
		Assert.DoesNotContain ("requireCapability", restore);
		Assert.DoesNotContain ("Attribute.of(", restore);
	}

	[TestMethod]
	public void GradlePackPreservesDefaultArtifactSelector ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new {
				path = jar, kind = "jar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0",
				artifactSelector = new { name = "dependency", type = "jar", extension = "jar", classifier = (string?) null },
			} },
		}));
		task.PackTargetsPath = Path.Combine (directory, "restore.targets");

		Assert.IsTrue (task.RunTask ());
		string restore = File.ReadAllText (Path.Combine (directory, "restore.gradle.kts"));
		Assert.Contains ("implementation(\"example:dependency:1.0\")", restore);
		Assert.Contains ("extension = \"jar\"", restore);
	}

	[TestMethod]
	public void GradlePackPreservesSelectedVariantWithoutArtifactSelector ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string aar = Path.Combine (directory, "dependency-feature.aar");
		File.WriteAllBytes (aar, []);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new {
				path = aar, kind = "aar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0:feature",
				variantCapabilities = new [] { new { group = "example", name = "dependency-feature", version = "1.0" } },
				variantAttributes = new [] {
					new { name = "artifactType", type = "java.lang.String", value = "aar" },
					new { name = "org.gradle.usage", type = "org.gradle.api.attributes.Usage", value = "java-api" },
				},
			} },
		}));
		task.PackTargetsPath = Path.Combine (directory, "restore.targets");

		Assert.IsTrue (task.RunTask ());
		string restore = File.ReadAllText (Path.Combine (directory, "restore.gradle.kts"));
		Assert.Contains ("implementation(\"example:dependency:1.0:feature\")", restore);
		Assert.DoesNotContain ("example:dependency:1.0:feature@aar", restore);
		Assert.DoesNotContain ("Attribute.of(\"artifactType\"", restore);
		Assert.Contains ("requireCapability(\"example:dependency-feature:1.0\")", restore);
		Assert.Contains ("Attribute.of(\"org.gradle.usage\", netAndroidAttributeType)", restore);
		Assert.Contains ("project.objects.named(netAndroidAttributeType.asSubclass(org.gradle.api.Named::class.java), \"java-api\")", restore);
		Assert.Contains ("Class.forName(\"java.lang.Boolean\")", restore);
		Assert.DoesNotContain ("java.lang.Boolean::class.java", restore);
	}

	[TestMethod]
	public void GradleReferenceCacheRetainsBindingOnlyProvider ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		var packageArtifact = new TaskItem ("PackageWithJavaPayload");
		packageArtifact.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		packageArtifact.SetMetadata ("Bind", "false");
		packageArtifact.SetMetadata ("_AndroidGradleBindingOnly", "false");
		task.PackageArtifacts = [packageArtifact];
		task.ReferenceCacheFile = Path.Combine (directory, "gradle.references.json");

		Assert.IsTrue (task.RunTask ());
		var output = (task.ReferenceOutputs ?? []).Single ();
		Assert.AreEqual (jar, output.ItemSpec);
		Assert.AreEqual ("1.0", output.GetMetadata ("_AndroidGradleUpstreamBindingVersion"));
		Assert.Contains ("\"BindingVersion\":\"1.0\"", File.ReadAllText (task.ReferenceCacheFile));
	}

	[TestMethod]
	public void GradleReferenceCachePreservesArtifactSelection ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory, bind: false);
		string aar = Path.Combine (directory, "dependency.aar");
		File.WriteAllBytes (aar, []);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new {
				path = aar, kind = "aar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0:extra",
				artifactSelector = new { name = "alternate", type = "aar", extension = "aar", classifier = "extra" },
				variantCapabilities = new [] { new { group = "example", name = "dependency-feature", version = "1.0" } },
				variantAttributes = new [] { new { name = "org.gradle.usage", type = "org.gradle.api.attributes.Usage", value = "java-api" } },
			} },
		}));
		task.ReferenceCacheFile = Path.Combine (directory, "gradle.references.json");

		Assert.IsTrue (task.RunTask ());
		var output = (task.ReferenceOutputs ?? []).Single ();
		Assert.IsNotEmpty (output.GetMetadata ("_AndroidGradleDependencySelection"));
		Assert.Contains ("\"Selector\":{\"Name\":\"alternate\"", File.ReadAllText (task.ReferenceCacheFile));
		Assert.Contains ("\"Capabilities\":[{\"Group\":\"example\"", File.ReadAllText (task.ReferenceCacheFile));

		var reader = new ResolveAndroidGradleOutputs {
			BuildEngine = new MockBuildEngine (Console.Out, [], [], []),
			TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
			ReferenceCacheFile = task.ReferenceCacheFile,
			ReadReferenceCache = true,
		};
		Assert.IsTrue (reader.RunTask ());
		Assert.AreEqual (output.GetMetadata ("_AndroidGradleDependencySelection"),
			(reader.ReferenceOutputs ?? []).Single ().GetMetadata ("_AndroidGradleDependencySelection"));
	}

	[TestMethod]
	public void GradleReconcilesLocalAndProjectReferenceWithSameArtifactSelector ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new {
				path = jar, kind = "jar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0:extra",
				artifactSelector = new { name = "alternate", type = "jar", extension = "jar", classifier = "extra" },
			} },
		}));
		task.ReferenceCacheFile = Path.Combine (directory, "gradle.references.json");
		Assert.IsTrue (task.RunTask ());
		var reference = (task.ReferenceOutputs ?? []).Single ();
		task.ProjectReferenceLibraries = [reference];
		task.PackTargetsPath = Path.Combine (directory, "restore.targets");

		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (reference.ItemSpec, (task.AndroidLibraries ?? []).Single ().ItemSpec);
		string restore = File.ReadAllText (Path.Combine (directory, "restore.gradle.kts"));
		Assert.AreEqual (1, restore.Split ("implementation(\"example:dependency:1.0\")").Length - 1);
		Assert.Contains ("name = \"alternate\"", restore);
		Assert.Contains ("classifier = \"extra\"", restore);
	}

	[TestMethod]
	public void GradleRejectsBindingOnlyPayloadWithDifferentProviderVersion ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		var provider = new TaskItem ("PackageWithJavaPayload");
		provider.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		provider.SetMetadata ("Bind", "false");
		provider.SetMetadata ("_AndroidGradleBindingOnly", "false");
		task.PackageArtifacts = [provider];
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XAGRDL1003", engine.Errors.Single ().Code);
		Assert.IsEmpty (task.BindingOnlyLibraries ?? []);
	}

	[TestMethod]
	public void GradlePackKeepsLocalDependencyWhenProjectReferenceSuppliesPayload ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		string referenceJar = Path.Combine (directory, "reference.jar");
		File.Copy (jar, referenceJar, overwrite: true);
		var reference = new TaskItem (referenceJar);
		reference.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		task.ProjectReferenceLibraries = [reference];
		task.PackTargetsPath = Path.Combine (directory, "restore.targets");

		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (referenceJar, (task.AndroidLibraries ?? []).Single ().ItemSpec);
		Assert.Contains ("example:dependency:1.0", File.ReadAllText (Path.Combine (directory, "restore.gradle.kts")));
	}

	[TestMethod]
	public void GradleCanBindPayloadAlreadyPackagedWithoutBindings ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		var provider = new TaskItem ("PackageWithJavaPayload");
		provider.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		provider.SetMetadata ("Bind", "false");
		task.PackageArtifacts = [provider];

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (task.AndroidLibraries ?? []);
		Assert.AreEqual (jar, (task.BindingOnlyLibraries ?? []).Single ().ItemSpec);
	}

	[TestMethod]
	public void GradleChecksBindingVersionSeparatelyFromReferencePayload ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		task.Projects = [];
		var bound = new TaskItem (jar);
		bound.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		bound.SetMetadata ("_AndroidGradleUpstreamBindingVersion", "1.0");
		var runtime = new TaskItem (jar);
		runtime.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:2.0");
		task.ProjectReferenceLibraries = [runtime, bound];
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XAGRDL1003", engine.Errors.Single ().Code);
		Assert.IsEmpty (task.AndroidLibraries ?? []);
	}

	[TestMethod]
	public void GradleReferenceBuildReadsPrebuiltAarWithoutRunningDependencyBuild ()
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		Directory.CreateDirectory (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.ResultsFileName), """{"schemaVersion":1,"outputs":[]}""");
		string repo = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		string targets = Path.Combine (repo, "src", "Xamarin.Android.Build.Tasks", "MSBuild", "Xamarin", "Android");
		string firstAar = Path.Combine (directory, "first", "api-1.0.aar");
		string secondAar = Path.Combine (directory, "second", "api-1.0.aar");
		CreateAar (firstAar, "first");
		CreateAar (secondAar, "second", includeAnnotations: false);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = firstAar, kind = "aar", origin = "dependency", bind = true, javaArtifact = "example:dependency:1.0" },
				new { path = secondAar, kind = "aar", origin = "dependency", bind = true, javaArtifact = "other:dependency:1.0" },
			},
		}));
		string library = Path.Combine (directory, "library.csproj");
		Directory.CreateDirectory (Path.Combine (directory, "app"));
		string app = Path.Combine (directory, "app", "app.csproj");
		string forwarded = Path.Combine (directory, "forwarded.txt");
		string bindingInputs = Path.Combine (directory, "binding-inputs.txt");
		string invoked = Path.Combine (directory, "library-built.txt");
		string properties = """
			<TargetFramework>net12.0</TargetFramework>
			<SkipResolvePackageAssets>true</SkipResolvePackageAssets>
			<_AndroidGradleResolveDependencies>true</_AndroidGradleResolveDependencies>
			""";
		string sdkToolsDirectory = typeof (AndroidGradleTargetsTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute> ()
			.Single (attribute => attribute.Key == "SdkPackToolsDirectory").Value ?? throw new InvalidOperationException ("Missing SDK tools directory metadata.");
		string imports = $"""
			<UsingTask TaskName="ResolveAndroidGradleOutputs" AssemblyFile="{typeof (ResolveAndroidGradleOutputs).Assembly.Location}" />
			<UsingTask TaskName="Xamarin.Android.Tasks.ExtractJarsFromAar" AssemblyFile="{Path.Combine (sdkToolsDirectory, "Xamarin.Android.Build.Tasks.dll")}" />
			<UsingTask TaskName="AndroidMessage" TaskFactory="RoslynCodeTaskFactory" AssemblyFile="$(MSBuildToolsPath)/Microsoft.Build.Tasks.Core.dll">
			  <ParameterGroup><ResourceName /><FormatArguments /></ParameterGroup>
			  <Task><Code Type="Fragment" Language="cs">return true;</Code></Task>
			</UsingTask>
			<Import Project="{Path.Combine (targets, "Xamarin.Android.AvailableItems.targets")}" />
			<Import Project="{Path.Combine (targets, "Microsoft.Android.Sdk.Bindings.Gradle.targets")}" />
			""";
		File.WriteAllText (library, $"""
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>{properties}</PropertyGroup>
			  <PropertyGroup><IntermediateOutputPath>{Path.Combine (directory, "obj")}{Path.DirectorySeparatorChar}</IntermediateOutputPath></PropertyGroup>
			  <ItemGroup>
			    <AndroidGradleProject Include="build.gradle.kts" />
			    <_AndroidGradlePackageArtifact Include="PackageWithJavaPayload">
			      <JavaArtifact>example:dependency:1.0</JavaArtifact>
			      <Bind>false</Bind>
			      <_AndroidGradleBindingOnly>false</_AndroidGradleBindingOnly>
			    </_AndroidGradlePackageArtifact>
			    <_AndroidGradlePackageArtifact Include="OtherPackageWithJavaPayload">
			      <JavaArtifact>other:dependency:1.0</JavaArtifact>
			      <Bind>false</Bind>
			      <_AndroidGradleBindingOnly>false</_AndroidGradleBindingOnly>
			    </_AndroidGradlePackageArtifact>
			  </ItemGroup>
			  {imports}
			  <Target Name="_CalculateAndroidGradleProjectOutputPath">
			    <ItemGroup>
			      <AndroidGradleProject>
			        <OutputPath>$(MSBuildProjectDirectory)</OutputPath>
			        <_AndroidGradleResolveDependencies>true</_AndroidGradleResolveDependencies>
			      </AndroidGradleProject>
			    </ItemGroup>
			  </Target>
			  <Target Name="_RunAndroidGradleProjects">
			    <WriteLinesToFile File="{invoked}" Lines="ran" />
			  </Target>
			  <Target Name="_AndroidRestoreMavenLibrariesForGradle">
			    <WriteLinesToFile File="{invoked}" Lines="restored" />
			  </Target>
			  <Target Name="CheckAarCopy" DependsOnTargets="_BuildAndroidGradleProjects;_CategorizeAndroidLibraries">
			    <Error Condition=" '@(None->WithMetadataValue('CopyToOutputDirectory', 'PreserveNewest')->Count())' != '0' "
			        Text="The reused Gradle AAR must not be copied next to the library." />
			    <WriteLinesToFile File="{bindingInputs}" Lines="@(InputJar);@(AnnotationsZip)" Overwrite="true" />
			  </Target>
			</Project>
			""");
		File.WriteAllText (app, $"""
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>{properties}</PropertyGroup>
			  <ItemGroup>
			    <ProjectReference Include="../library.csproj" ReferenceOutputAssembly="$(ReferenceOutputAssembly)" />
			    <AndroidGradleProject Include="build.gradle.kts" OutputPath="$(MSBuildProjectDirectory)" Condition=" '$(NoBuild)' == 'true' " />
			  </ItemGroup>
			  {imports}
			  <Target Name="_CalculateAndroidGradleProjectOutputPath" />
			  <Target Name="CollectGradlePayload" DependsOnTargets="_BuildAndroidGradleProjects">
			    <WriteLinesToFile File="{forwarded}" Lines="@(AndroidLibrary->'%(Identity)|%(Bind)')" Overwrite="true" />
			  </Target>
			</Project>
			""");
		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		string lastBuildOutput = "";
		Run (library, "CheckAarCopy");
		var bindingFiles = File.ReadAllLines (bindingInputs);
		var bindingJars = bindingFiles.Where (path => path.Contains (Path.Combine ("gradle-binding-jars", ""), StringComparison.OrdinalIgnoreCase) &&
			path.EndsWith ("classes.jar", StringComparison.OrdinalIgnoreCase)).ToArray ();
		Assert.HasCount (2, bindingJars);
		Assert.AreNotEqual (bindingJars [0], bindingJars [1]);
		string firstBindingJar = bindingJars.Single (path => File.ReadAllText (path) == "first");
		string secondBindingJar = bindingJars.Single (path => File.ReadAllText (path) == "second");
		Assert.IsTrue (bindingFiles.Any (path => path.Contains (Path.Combine ("gradle-binding-annotations", ""), StringComparison.OrdinalIgnoreCase) &&
			path.EndsWith ("annotations.zip", StringComparison.OrdinalIgnoreCase)));
		string resultsList = Path.Combine (directory, "obj", "gradle", "gradle.results.files");
		string results = File.ReadAllText (resultsList);
		Assert.Contains (firstAar, results);
		Assert.Contains (secondAar, results);
		Run (library, "CheckAarCopy");
		Assert.Contains ("Skipping target \"_ExtractAndroidGradleBindingOnlyAars\"", lastBuildOutput);
		Run (library, "CheckAarCopy", "-p:DesignTimeBuild=true");
		var designTimeInputs = File.ReadAllText (bindingInputs);
		Assert.Contains (firstBindingJar, designTimeInputs);
		Assert.Contains (secondBindingJar, designTimeInputs);

		File.Delete (invoked);
		Run (app, "CollectGradlePayload", "-p:NoBuild=true;ReferenceOutputAssembly=true");
		Assert.IsTrue (new [] { $"{firstAar}|false", $"{secondAar}|false" }.OrderBy (line => line)
			.SequenceEqual (File.ReadAllLines (forwarded).OrderBy (line => line)));
		Assert.IsFalse (File.Exists (invoked));
		string appObj = Path.Combine (directory, "app", "obj");
		Assert.IsFalse (Directory.Exists (appObj) && Directory.EnumerateFiles (appObj, "gradle.*", SearchOption.AllDirectories).Any (),
			"NoBuild must not write new Gradle results in the consuming project.");
		Run (app, "CollectGradlePayload", "-p:BuildProjectReferences=false;ReferenceOutputAssembly=true");
		Assert.IsTrue (new [] { $"{firstAar}|false", $"{secondAar}|false" }.OrderBy (line => line)
			.SequenceEqual (File.ReadAllLines (forwarded).OrderBy (line => line)));
		Assert.IsFalse (File.Exists (invoked));
		Run (app, "CollectGradlePayload", "-p:ReferenceOutputAssembly=false");
		Assert.IsEmpty (File.ReadAllText (forwarded).Trim ());
		Assert.IsFalse (File.Exists (invoked));
		Run (app, "CollectGradlePayload", "-p:ReferenceOutputAssembly=true");
		Assert.IsTrue (new [] { $"{firstAar}|false", $"{secondAar}|false" }.OrderBy (line => line)
			.SequenceEqual (File.ReadAllLines (forwarded).OrderBy (line => line)));
		Assert.IsTrue (File.Exists (invoked));

		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = firstAar, kind = "aar", origin = "dependency", bind = true, javaArtifact = "example:dependency:1.0" } },
		}));
		Run (library, "CheckAarCopy");
		Assert.IsTrue (File.Exists (firstBindingJar));
		Assert.IsFalse (File.Exists (secondBindingJar), "Removing an input must remove its extracted binding JAR.");
		Assert.DoesNotContain (secondAar, File.ReadAllText (resultsList));

		void Run (string project, string target, params string [] properties)
		{
			var result = NativeAotBootstrapTestTools.Run (dotnet, ["msbuild", project, $"-t:{target}", "-nr:false",
				"-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288", "-v:normal", .. properties]);
			Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
			lastBuildOutput = result.Output;
		}

		void CreateAar (string aar, string classes, bool includeAnnotations = true)
		{
			Directory.CreateDirectory (Path.GetDirectoryName (aar) ?? directory);
			using var archive = ZipFile.Open (aar, ZipArchiveMode.Create);
			using (var writer = new StreamWriter (archive.CreateEntry ("classes.jar").Open ())) {
				writer.Write (classes);
			}
			if (includeAnnotations) {
				archive.CreateEntry ("annotations.zip");
			}
		}
	}

	[TestMethod]
	public void ResolveGradleDependenciesIgnoresInactiveNuGetTargets ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		string cache = Path.Combine (directory, "packages");
		string package = Path.Combine (cache, "example.binding", "1.0.0");
		Directory.CreateDirectory (package);
		File.WriteAllText (Path.Combine (package, "example.binding.nuspec"), """
			<package><metadata><tags>artifact_versioned=example:dependency:1.0</tags></metadata></package>
			""");
		string assetsFile = Path.Combine (directory, "project.assets.json");
		var inventory = new JsonObject {
			["Example.Binding/1.0.0"] = new JsonObject {
				["type"] = "package",
				["path"] = "example.binding/1.0.0",
				["files"] = new JsonArray ("example.binding.nuspec"),
			},
		};
		var activePackage = new JsonObject { ["Example.Binding/1.0.0"] = new JsonObject { ["type"] = "package" } };
		var assets = new JsonObject {
			["libraries"] = inventory,
			["packageFolders"] = new JsonObject { [cache] = new JsonObject () },
			["targets"] = new JsonObject {
				["net12.0"] = activePackage,
				["net12.0-android37.0"] = new JsonObject (),
				["net12.0-android37.0/android-arm64"] = activePackage.DeepClone (),
				["net12.0-android37.0/android-x64"] = new JsonObject (),
			},
			["project"] = new JsonObject {
				["frameworks"] = new JsonObject {
					["net12.0-android37.0"] = new JsonObject { ["targetAlias"] = "net12.0-android" },
				},
			},
		};
		File.WriteAllText (assetsFile, assets.ToJsonString ());
		task.ProjectAssetsFile = assetsFile;
		task.TargetFramework = "net12.0-android";
		task.RuntimeIdentifier = "android-x64";

		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (gradleJar, (task.AndroidLibraries ?? []).Single ().ItemSpec);
		var engine = (MockBuildEngine) task.BuildEngine;
		Assert.IsEmpty (engine.Warnings);

		task.RuntimeIdentifier = "android-arm64";
		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (task.AndroidLibraries ?? []);
		Assert.AreEqual ("XAGRDL1004", engine.Warnings.Single ().Code);
	}

	[TestMethod]
	public void GradleConsumptionSkipsDisabledResultsAndInvalidatesMissingArtifacts ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, project, gradleJar) = CreateConsumptionTask (directory);
		string classifierJar = Path.Combine (directory, "classifier.jar");
		File.WriteAllBytes (classifierJar, []);
		string manifest = Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName);
		File.WriteAllText (manifest, JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = gradleJar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:dependency:1.0" },
				new { path = classifierJar, kind = "jar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0:extra" },
			},
		}));
		Assert.IsTrue (task.RunTask ());
		var libraries = task.AndroidLibraries ?? [];
		Assert.HasCount (2, libraries);
		Assert.AreEqual ("true", libraries.Single (l => l.ItemSpec == gradleJar).GetMetadata ("Bind"));
		Assert.AreEqual ("false", libraries.Single (l => l.ItemSpec == classifierJar).GetMetadata ("Bind"));
		Assert.AreEqual ("extra", libraries.Single (l => l.ItemSpec == classifierJar).GetMetadata ("JavaClassifier"));
		project.SetMetadata ("_AndroidGradleResolveDependencies", "false");
		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (task.AndroidLibraries ?? []);
		Assert.IsTrue (File.Exists (manifest));

		project.SetMetadata ("_AndroidGradleResolveDependencies", "true");
		File.Delete (classifierJar);
		task.ValidateOnly = true;
		Assert.IsTrue (task.RunTask ());
		Assert.IsFalse (File.Exists (manifest), "Deleting an invalid sidecar makes the Gradle target run again.");
	}

	static (ResolveAndroidGradleOutputs Task, ITaskItem Project, string Jar) CreateConsumptionTask (string directory, bool bind = true)
	{
		Directory.CreateDirectory (directory);
		string jar = Path.Combine (directory, "dependency.jar");
		File.WriteAllBytes (jar, []);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.ResultsFileName), """{"schemaVersion":1,"outputs":[]}""");
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = jar, kind = "jar", origin = "dependency", bind, javaArtifact = "example:dependency:1.0" } },
		}));
		var project = new TaskItem ("build.gradle.kts");
		project.SetMetadata ("OutputPath", directory);
		project.SetMetadata ("_AndroidGradleResolveDependencies", "true");
		var task = new ResolveAndroidGradleOutputs {
			BuildEngine = new MockBuildEngine (Console.Out, [], [], []),
			TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
			Projects = [project],
		};
		return (task, project, jar);
	}

	[TestMethod]
	[DataRow ("", false)]
	[DataRow ("feature$HOME", false)]
	[DataRow ("", true)]
	public void CleanThenBuildPassesLiteralPathsAndResolvedSdkEnvironment (string moduleName, bool synthetic)
	{
		string directory = Path.Combine (Root, "temp", synthetic ? "gradle-catalog" : TestName, "gradle $HOME `echo x` %PATH% apostrophe's");
		string gradleProject = Path.Combine (directory, "lib");
		string sdk = Path.Combine (directory, "sdk");
		string jdk = Path.Combine (directory, "jdk");
		string stamps = Path.Combine (directory, "stamp");
		foreach (string d in new [] { gradleProject, sdk, jdk, stamps }) {
			Directory.CreateDirectory (d);
		}
		string log = Path.Combine (directory, "invocations.log");
		if (File.Exists (log)) {
			File.Delete (log);
		}
		string buildGradle = Path.Combine (gradleProject, "build.gradle.kts");
		// A non-empty build file, so that the synthetic root does not take the no-op path.
		File.WriteAllText (buildGradle, synthetic ? "android { defaultConfig { minSdk = 21 } }" : "");
		string settingsFile = Path.Combine (gradleProject, "settings.gradle.kts");
		if (synthetic) {
			File.Delete (settingsFile);
		} else {
			File.WriteAllText (settingsFile, "");
		}
		string initScript = Path.Combine (directory, "init.gradle.kts");
		if (File.Exists (initScript)) {
			File.Delete (initScript);
		}
		string wrapper = Path.Combine (gradleProject, OperatingSystem.IsWindows () ? "gradlew.bat" : "gradlew");
		File.WriteAllText (wrapper, OperatingSystem.IsWindows () ? """
			@echo off
			>> "%~dp0..\invocations.log" echo ANDROID_HOME=%ANDROID_HOME%
			>> "%~dp0..\invocations.log" echo JAVA_HOME=%JAVA_HOME%
			>> "%~dp0..\invocations.log" echo ARGS=%*
			>> "%~dp0..\invocations.log" echo END

			""" : """
			#!/bin/sh
			{
				printf 'ANDROID_HOME=%s\n' "$ANDROID_HOME"
				printf 'JAVA_HOME=%s\n' "$JAVA_HOME"
				for arg in "$@"; do
					printf 'ARG=%s\n' "$arg"
				done
				printf 'END\n'
			} >> "$(dirname "$0")/../invocations.log"

			""");
		if (!OperatingSystem.IsWindows ()) {
			File.SetUnixFileMode (wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		string targets = Path.Combine (NativeAotBootstrapTestTools.FindRepositoryRoot (), "src", "Xamarin.Android.Build.Tasks",
			"MSBuild", "Xamarin", "Android", "Microsoft.Android.Sdk.Bindings.Gradle.targets");
		string initTemplate = Path.Combine (NativeAotBootstrapTestTools.FindRepositoryRoot (), "src", "Xamarin.Android.Build.Tasks",
			"Resources", "net.android.init.gradle.kts");
		string intermediate = Path.Combine (directory, "obj") + Path.DirectorySeparatorChar;
		string project = Path.Combine (directory, "gradle.proj");
		// Paths come from $(MSBuildProjectDirectory), as in real projects, so MSBuild keeps special characters escaped.
		new XDocument (
			new XElement ("Project",
				new XElement ("UsingTask", new XAttribute ("TaskName", typeof (PrepareAndroidGradleProjects).FullName),
					new XAttribute ("AssemblyFile", typeof (PrepareAndroidGradleProjects).Assembly.Location), new XAttribute ("Runtime", "NET")),
				new XElement ("UsingTask", new XAttribute ("TaskName", typeof (RunAndroidGradle).FullName),
					new XAttribute ("AssemblyFile", typeof (RunAndroidGradle).Assembly.Location), new XAttribute ("Runtime", "NET")),
				new XElement ("UsingTask", new XAttribute ("TaskName", typeof (ResolveAndroidGradleOutputs).FullName),
					new XAttribute ("AssemblyFile", typeof (ResolveAndroidGradleOutputs).Assembly.Location), new XAttribute ("Runtime", "NET")),
				new XElement ("PropertyGroup",
					new XElement ("AndroidGradlePluginVersion", "9.5.1"),
					new XElement ("AndroidGradleKotlinVersion", "2.4.21"),
					new XElement ("AndroidGradleDaemon", "false"),
					new XElement ("IntermediateOutputPath", "obj/"),
					new XElement ("BaseIntermediateOutputPath", "obj/"),
					new XElement ("OutputPath", "bin/"),
					new XElement ("BaseOutputPath", "bin/"),
					new XElement ("_AndroidStampDirectory", "$(MSBuildProjectDirectory)/stamp/"),
					new XElement ("_AGPInitScriptPath", "$(MSBuildProjectDirectory)/init.gradle.kts")),
				new XElement ("ItemGroup",
					new XElement ("AndroidGradleProject", new XAttribute ("Include", "lib/build.gradle.kts"),
						new XElement ("ModuleName", moduleName))),
				new XElement ("Import", new XAttribute ("Project", targets)),
				new XElement ("PropertyGroup", new XElement ("_AGPInitScriptTemplate", initTemplate)),
				new XElement ("Target", new XAttribute ("Name", "_SetupMSBuildAllProjects")),
				// Mirrors AndroidPrepareForBuild, which resolves the SDK/JDK only during Build.
				new XElement ("Target", new XAttribute ("Name", "AndroidPrepareForBuild"),
					new XElement ("PropertyGroup",
						new XElement ("AndroidSdkDirectory", "$(MSBuildProjectDirectory)/sdk"),
						new XElement ("JavaSdkDirectory", "$(MSBuildProjectDirectory)/jdk"))),
				new XElement ("Target", new XAttribute ("Name", "Clean"), new XAttribute ("DependsOnTargets", "_CleanAndroidGradleProjects")),
				new XElement ("Target", new XAttribute ("Name", "Build"), new XAttribute ("DependsOnTargets", "_BuildAndroidGradleProjects"))))
			.Save (project);

		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		var result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Clean;Build", "-p:RootNamespace=Initial.Namespace",
			"-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);

		Assert.IsTrue (File.Exists (log), "The wrapper path must reach the shell literally.\n" + result.Output);
		var invocations = File.ReadAllText (log).Replace ("\r\n", "\n").Split ("END\n", StringSplitOptions.RemoveEmptyEntries)
			.Select (i => i.Split ('\n', StringSplitOptions.RemoveEmptyEntries))
			.ToArray ();
		Assert.AreEqual (1, invocations.Length, File.ReadAllText (log));

		// Nothing changed: Gradle must not run again.
		result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Build", "-p:RootNamespace=Initial.Namespace", "-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		Assert.Contains ("Skipping target \"_RunAndroidGradleProjects\"", result.Output);

		AssertInvocation (invocations [0], "assembleRelease");
		Assert.Contains ($"ANDROID_HOME={sdk}".Replace ('\\', '/'), invocations [0].Select (l => l.Replace ('\\', '/')), "assemble must see the SDK resolved after Clean ran.");
		Assert.Contains ($"JAVA_HOME={jdk}".Replace ('\\', '/'), invocations [0].Select (l => l.Replace ('\\', '/')), "assemble must see the JDK resolved after Clean ran.");

		var changed = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Build", "-p:RootNamespace=Changed.Namespace",
			"-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
		Assert.AreEqual (0, changed.ExitCode, changed.Output + changed.Error);
		AssertInvocationCount (2);

		if (synthetic) {
			RunBuild (2);
			string catalogDirectory = Path.Combine (gradleProject, "gradle");
			Directory.CreateDirectory (catalogDirectory);
			string catalog = Path.Combine (catalogDirectory, "libs.versions.toml");
			File.WriteAllText (catalog, "[versions]");
			File.SetLastWriteTimeUtc (catalog, DateTime.UtcNow.AddDays (-1));
			RunBuild (3);
			File.Delete (catalog);
			RunBuild (4);
			string generatedRoot = Directory.GetDirectories (Path.Combine (intermediate, "gradle"), "Release-*").Single ();
			File.Delete (Path.Combine (generatedRoot, "root", "settings.gradle.kts"));
			RunBuild (5);
			// Gradle packages all files in the source sets, not only code.
			string drawable = Path.Combine (gradleProject, "src", "main", "res", "drawable");
			Directory.CreateDirectory (drawable);
			File.WriteAllBytes (Path.Combine (drawable, "logo.png"), [0x89, 0x50, 0x4E, 0x47]);
			RunBuild (6);
		}

		void RunBuild (int expected)
		{
			var build = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project, "-t:Build", "-p:RootNamespace=Changed.Namespace",
				"-v:normal", "-nr:false", "-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288");
			Assert.AreEqual (0, build.ExitCode, build.Output + build.Error);
			AssertInvocationCount (expected);
		}

		void AssertInvocationCount (int expected)
		{
			string [] actual = File.ReadAllText (log).Replace ("\r\n", "\n").Split ("END\n", StringSplitOptions.RemoveEmptyEntries);
			Assert.AreEqual (expected, actual.Length, File.ReadAllText (log));
		}

		void AssertInvocation (string [] lines, string task)
		{
			if (moduleName.Length != 0) {
				task = $"{moduleName}:{task}";
			}
			var args = OperatingSystem.IsWindows () ?
				System.Text.RegularExpressions.Regex.Matches (lines.Single (l => l.StartsWith ("ARGS=", StringComparison.Ordinal)), "\"([^\"]*)\"")
					.Select (m => m.Groups [1].Value).ToArray () :
				lines.Where (l => l.StartsWith ("ARG=", StringComparison.Ordinal)).Select (l => l.Substring (4)).ToArray ();
			if (synthetic) {
				Assert.StartsWith ("module-", args [0]);
				Assert.EndsWith (":assembleRelease", args [0]);
				Assert.Contains ("-PnetAndroidSyntheticModule=" + args [0].Split (':') [0], args);
			} else {
				Assert.AreEqual (task, args [0], string.Join ("\n", lines));
			}
			Assert.Contains ("--project-cache-dir", args);
			Assert.Contains ("--console=plain", args);
			Assert.Contains ("--no-daemon", args);
			Assert.Contains ("--init-script", args);
			Assert.IsFalse (args.Any (a => a.StartsWith ("-PnetAndroidDependencyManifest=", StringComparison.Ordinal)));
			Assert.IsTrue (args.Any (a => a.Replace ('\\', '/') == initScript.Replace ('\\', '/')), string.Join ("\n", args));
			string buildDir = args.Single (a => a.StartsWith ("-PnetAndroidBuildDirOverride=", StringComparison.Ordinal));
			Assert.StartsWith ($"-PnetAndroidBuildDirOverride={Path.Combine (intermediate, "gradle", moduleName + "Release-")}", buildDir);
		}
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void DependencyExportRunsInTheRequestedModuleAndClearsStaleManifest (bool staleManifest)
	{
		string directory = Path.Combine (Root, "temp", TestName, staleManifest ? "stale" : "fresh");
		Directory.CreateDirectory (directory);
		string output = Path.Combine (directory, "output");
		string manifest = Path.Combine (output, "net-android-gradle.dependencies.json");
		if (staleManifest) {
			Directory.CreateDirectory (output);
			File.WriteAllText (manifest, "stale");
		} else if (Directory.Exists (output)) {
			Directory.Delete (output);
		}
		string invocation = Path.Combine (directory, "invocation.log");
		string wrapper = Path.Combine (directory, OperatingSystem.IsWindows () ? "gradlew.bat" : "gradlew");
		File.WriteAllText (wrapper, OperatingSystem.IsWindows () ? """
			@echo off
			> "%~dp0invocation.log" echo %*
			exit /b 1
			""" : """
			#!/bin/sh
			printf '%s\n' "$@" > "$(dirname "$0")/invocation.log"
			exit 1
			""");
		if (!OperatingSystem.IsWindows ()) {
			File.SetUnixFileMode (wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}

		var task = new RunAndroidGradle {
			BuildEngine = new MockBuildEngine (Console.Out),
			WrapperPath = wrapper,
			ProjectDirectory = directory,
			OutputPath = output,
			GradleTask = "parent:lib:assembleDemoRelease",
			InitScript = Path.Combine (directory, "init.gradle.kts"),
			ResolveDependencies = true,
		};
		Assert.IsFalse (task.RunTask ());
		Assert.IsFalse (File.Exists (manifest));
		string arguments = File.ReadAllText (invocation).TrimStart ('"', ' ');
		Assert.StartsWith (":parent:lib:netAndroidBuild", arguments);
		Assert.Contains ("-PnetAndroidAssembleTask=parent:lib:assembleDemoRelease", arguments);
		Assert.Contains ($"-PnetAndroidDependencyManifest={manifest}", arguments);
	}

	[TestMethod]
	public void AutoImportPreservesExplicitItemsAndTracksCustomSourceSets ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		string defaultLibrary = Path.Combine (directory, "src", "main", "jniLibs", "arm64-v8a", "libdefault.so");
		string explicitLibrary = Path.Combine (directory, "src", "vendor", "arm64-v8a", "libvendor.so");
		string libraryOutsideGradleSources = Path.Combine (directory, "libs", "arm64-v8a", "libapp.so");
		string customSourceSetResource = Path.Combine (directory, "native-res", "values", "strings.xml");
		string gradleAsset = Path.Combine (directory, "src", "main", "assets", "defaults.props");
		string dotnetResource = Path.Combine (directory, "Resources", "values", "strings.xml");
		Directory.CreateDirectory (Path.Combine (directory, "src", "main", "jniLibs", "arm64-v8a"));
		Directory.CreateDirectory (Path.Combine (directory, "src", "vendor", "arm64-v8a"));
		Directory.CreateDirectory (Path.Combine (directory, "libs", "arm64-v8a"));
		Directory.CreateDirectory (Path.Combine (directory, "native-res", "values"));
		Directory.CreateDirectory (Path.Combine (directory, "src", "main", "assets"));
		Directory.CreateDirectory (Path.Combine (directory, "Resources", "values"));
		File.WriteAllBytes (defaultLibrary, []);
		File.WriteAllBytes (explicitLibrary, []);
		File.WriteAllBytes (libraryOutsideGradleSources, []);
		File.WriteAllText (customSourceSetResource, "<resources />");
		File.WriteAllText (gradleAsset, "Gradle asset");
		File.WriteAllText (dotnetResource, "<resources />");
		File.WriteAllText (Path.Combine (directory, "Directory.Build.props"), "<Project />");
		File.WriteAllText (Path.Combine (directory, "build.binlog"), "");
		File.WriteAllText (Path.Combine (directory, "build.log"), "");
		File.WriteAllText (Path.Combine (directory, "project.rsp"), "");
		File.WriteAllText (Path.Combine (directory, "build.gradle.kts"), "");

		string repository = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		string autoImportTemplate = Path.Combine (repository, "src", "Xamarin.Android.Build.Tasks",
			"Microsoft.Android.Sdk", "Sdk", "AutoImport.in.props");
		string autoImport = Path.Combine (directory, "AutoImport.props");
		File.WriteAllText (autoImport, File.ReadAllText (autoImportTemplate).Replace ("@DOTNET_TARGET_FRAMEWORK_VERSION@", "12.0"));
		string gradleTargets = Path.Combine (repository, "src", "Xamarin.Android.Build.Tasks",
			"MSBuild", "Xamarin", "Android", "Microsoft.Android.Sdk.Bindings.Gradle.targets");
		string project = Path.Combine (directory, "gradle.proj");
		new XDocument (
			new XElement ("Project",
				new XElement ("PropertyGroup",
					new XElement ("TargetPlatformIdentifier", "android"),
					new XElement ("TargetFrameworkVersion", "12.0"),
					new XElement ("EnableDefaultAndroidItems", "true"),
					new XElement ("EnableDefaultAndroidGradleItems", "true"),
					new XElement ("DefaultItemExcludes", "obj\\**;bin\\**"),
					new XElement ("DefaultExcludesInProjectFolder", ""),
					new XElement ("IntermediateOutputPath", "obj\\")),
				new XElement ("Import", new XAttribute ("Project", autoImport)),
				new XElement ("ItemGroup",
					new XElement ("AndroidNativeLibrary", new XAttribute ("Include", "src\\vendor\\arm64-v8a\\libvendor.so"))),
				new XElement ("Import", new XAttribute ("Project", gradleTargets))))
			.Save (project);

		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		var result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project,
			"-t:_RemoveAndroidGradleDefaultItems", "-getItem:AndroidNativeLibrary", "-v:quiet", "-nr:false");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		using var document = JsonDocument.Parse (result.Output);
		var items = document.RootElement.GetProperty ("Items").GetProperty ("AndroidNativeLibrary");
		var identities = items.EnumerateArray ()
			.Select (item => item.GetProperty ("Identity").GetString ()?.Replace ('\\', '/'))
			.ToArray ();
		Assert.AreEqual (2, identities.Length, result.Output);
		Assert.Contains ("src/vendor/arm64-v8a/libvendor.so", identities);
		Assert.Contains ("libs/arm64-v8a/libapp.so", identities);

		result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", project,
			"-t:_GetBuildAndroidGradleProjectsInputs", "-getItem:_GradleInputs", "-p:DesignTimeBuild=true", "-v:quiet", "-nr:false");
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		using var inputDocument = JsonDocument.Parse (result.Output);
		var inputs = inputDocument.RootElement.GetProperty ("Items").GetProperty ("_GradleInputs")
			.EnumerateArray ()
			.Select (item => item.GetProperty ("Identity").GetString ()?.Replace ('\\', '/'))
			.ToArray ();
		Assert.IsTrue (inputs.Any (input => input?.EndsWith ("/native-res/values/strings.xml", StringComparison.Ordinal) == true), result.Output);
		Assert.IsTrue (inputs.Any (input => input?.EndsWith ("/src/main/assets/defaults.props", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/Resources/values/strings.xml", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/Directory.Build.props", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/build.binlog", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/build.log", StringComparison.Ordinal) == true), result.Output);
		Assert.IsFalse (inputs.Any (input => input?.EndsWith ("/project.rsp", StringComparison.Ordinal) == true), result.Output);
	}

	[TestMethod]
	[DataRow ("sdk", false, """plugins { id("com.android.library") }""", true, true)]
	[DataRow ("sdk", false, """
		// plugins { id("com.android.library") version "8.5.0" }
		plugins { id("com.android.library") }
		""", true, true)]
	[DataRow ("sdk", false, """plugins { alias(libs.plugins.android.library) }""", false, true)]
	[DataRow ("sdk", false, """plugins { alias(libs.plugins.kotlin.android) }""", true, false)]
	[DataRow ("local", false, """plugins { id("com.android.application") version "8.5.0" }""", false, true)]
	[DataRow ("explicit", false, """plugins { kotlin("android") version "2.1.0" }""", true, false)]
	[DataRow ("sdk", true, """plugins { id("com.android.library") version "8.5.0" }""", false, true)]
	public void PrepareWrapperAndRoot (string source, bool localSettings, string pluginScript, bool includeAgp, bool includeKotlin)
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		try {
			string sdk = Path.Combine (directory, "sdk");
			string explicitWrapper = Path.Combine (directory, "wrapper");
			Directory.CreateDirectory (sdk);
			Directory.CreateDirectory (explicitWrapper);
			string tool = OperatingSystem.IsWindows () ? "gradlew.bat" : "gradlew";
			File.WriteAllText (Path.Combine (sdk, tool), "");
			if (source != "sdk") {
				File.WriteAllText (Path.Combine (directory, tool), "");
			}
			if (source == "explicit") {
				File.WriteAllText (Path.Combine (explicitWrapper, tool), "");
			}
			if (localSettings) {
				File.WriteAllText (Path.Combine (directory, "settings.gradle.kts"), "");
			}
			string gradleProperties = Path.Combine (directory, "gradle.properties");
			File.WriteAllText (gradleProperties, "org.gradle.jvmargs=-Xmx2g");
			var project = new TaskItem ("build.gradle.kts");
			File.WriteAllText (Path.Combine (directory, project.ItemSpec), pluginScript);
			project.SetMetadata ("OutputPath", "obj/gradle");
			project.SetMetadata ("Configuration", "Release");
			var task = new PrepareAndroidGradleProjects {
				BuildEngine = new MockBuildEngine (Console.Out),
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
				Projects = [project],
				SdkWrapperDirectory = sdk,
				WrapperDirectory = source == "explicit" ? explicitWrapper : null,
				PluginVersion = "9.5.1",
				KotlinVersion = "2.4.21",
				RepositoryUrl = "https://example.invalid/maven",
			};
			Assert.IsTrue (task.Execute ());
			var preparedProjects = task.PreparedProjects;
			Assert.IsNotNull (preparedProjects);
			var prepared = preparedProjects.Single ();
			Assert.AreEqual (Path.Combine (source == "sdk" ? sdk : source == "local" ? directory : explicitWrapper, tool),
				prepared.GetMetadata ("_AndroidGradleWrapperPath"));
			string root = localSettings ? directory : Path.Combine (directory, "obj", "gradle", "root");
			Assert.AreEqual (root, prepared.GetMetadata ("_AndroidGradleProjectDirectory"));
			string syntheticModule = prepared.GetMetadata ("_AndroidGradleSyntheticModule");
			Assert.AreEqual (localSettings ? "assembleRelease" : $"{syntheticModule}:assembleRelease", prepared.GetMetadata ("_AndroidGradleAssembleTask"));
			if (!localSettings) {
				Assert.StartsWith ("module-", syntheticModule);
				string settings = File.ReadAllText (Path.Combine (root, "settings.gradle.kts"));
				Assert.Contains ("https://example.invalid/maven", settings);
				Assert.Contains (directory.Replace ('\\', '/'), settings);
				Assert.Contains ("buildFileName = \"build.gradle.kts\"", settings);
				Assert.Contains ("id(\"com.android.library\") version \"9.5.1\"", settings);
				Assert.Contains ("id(\"com.android.application\") version \"9.5.1\"", settings);
				Assert.Contains ("id(\"org.jetbrains.kotlin.android\") version \"2.4.21\"", settings);
				Assert.Contains ("id(\"org.jetbrains.kotlin.jvm\") version \"2.4.21\"", settings);
				if (source == "sdk" && includeAgp && includeKotlin) {
					string catalogDirectory = Path.Combine (directory, "gradle");
					Directory.CreateDirectory (catalogDirectory);
					string catalog = Path.Combine (catalogDirectory, "libs.versions.toml");
					File.WriteAllText (catalog, "[versions]");
					Assert.IsTrue (task.Execute ());
					settings = File.ReadAllText (Path.Combine (root, "settings.gradle.kts"));
					Assert.Contains (catalog.Replace ('\\', '/'), settings);
					File.Delete (catalog);
					Assert.IsTrue (task.Execute ());
					settings = File.ReadAllText (Path.Combine (root, "settings.gradle.kts"));
					Assert.IsFalse (settings.Contains ("versionCatalogs", StringComparison.Ordinal));
				}
				string rootBuild = Path.Combine (root, "build.gradle.kts");
				string rootBuildContents = File.ReadAllText (rootBuild);
				if (includeAgp) {
					Assert.Contains ("id(\"com.android.library\") version \"9.5.1\" apply false", rootBuildContents);
				} else {
					Assert.IsFalse (rootBuildContents.Contains ("com.android.library", StringComparison.Ordinal));
				}
				if (includeKotlin) {
					Assert.Contains ("kotlin(\"jvm\") version \"2.4.21\" apply false", rootBuildContents);
				} else {
					Assert.IsFalse (rootBuildContents.Contains ("kotlin(\"jvm\")", StringComparison.Ordinal));
				}
				Assert.AreEqual (File.ReadAllText (gradleProperties), File.ReadAllText (Path.Combine (root, "gradle.properties")));
				File.Delete (gradleProperties);
				Assert.IsTrue (task.Execute ());
				Assert.AreEqual ("", File.ReadAllText (Path.Combine (root, "gradle.properties")));
				if (includeAgp) {
					File.WriteAllText (Path.Combine (directory, project.ItemSpec), """plugins { id("com.android.library") version "8.5.0" }""");
					Assert.IsTrue (task.Execute ());
					rootBuildContents = File.ReadAllText (rootBuild);
					Assert.IsFalse (rootBuildContents.Contains ("com.android.library", StringComparison.Ordinal), "A user-selected AGP version must clear the prior SDK version.");
					Assert.Contains ("kotlin(\"jvm\") version \"2.4.21\" apply false", rootBuildContents, "A user-selected AGP version must not remove the Kotlin version.");
				}
			}
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}

	[TestMethod]
	[DataRow ("// comment\nplugins {\n\tid(\"com.android.library\")\n}\n/* block\n comment */\nandroid {\n\tnamespace = \"a.b\"\n\tcompileSdk = 36\n}\ndependencies { }\n", false, true)]
	[DataRow ("plugins { id 'com.android.library' }\n", false, true)]
	[DataRow ("plugins { id(\"com.android.library\") }\n", true, false)]
	[DataRow ("plugins { id(\"com.android.library\") }\ndependencies { implementation(\"a:b:1\") }\n", false, false)]
	[DataRow ("plugins { id(\"com.android.library\") }\nandroid { defaultConfig { minSdk = 21 } }\n", false, false)]
	public void NoOpBuildFile (string text, bool source, bool expected)
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		try {
			Directory.CreateDirectory (directory);
			File.WriteAllText (Path.Combine (directory, OperatingSystem.IsWindows () ? "gradlew.bat" : "gradlew"), "");
			File.WriteAllText (Path.Combine (directory, "build.gradle.kts"), text);
			if (source) {
				Directory.CreateDirectory (Path.Combine (directory, "src", "main", "kotlin"));
				File.WriteAllText (Path.Combine (directory, "src", "main", "kotlin", "A.kt"), "class A");
			}
			var project = new TaskItem ("build.gradle.kts");
			project.SetMetadata ("OutputPath", "obj/gradle");
			project.SetMetadata ("Configuration", "Release");
			string output = Path.Combine (directory, "obj", "gradle");
			string manifest = Path.Combine (output, ResolveAndroidGradleOutputs.DependenciesFileName);
			Directory.CreateDirectory (output);
			File.WriteAllText (manifest, """{"schemaVersion":1,"outputs":[{"javaArtifact":"example:stale:1.0"}]}""");
			var task = new PrepareAndroidGradleProjects {
				BuildEngine = new MockBuildEngine (Console.Out),
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
				Projects = [project],
				SdkWrapperDirectory = directory,
				PluginVersion = "9.5.1",
				KotlinVersion = "2.4.21",
				ResolveDependencies = true,
			};
			Assert.IsTrue (task.Execute ());
			var preparedProjects = task.PreparedProjects;
			Assert.IsNotNull (preparedProjects);
			Assert.AreEqual (expected ? "true" : "false", preparedProjects.Single ().GetMetadata ("_AndroidGradleIsNoOp"));
			Assert.Contains ($"_AndroidGradleIsNoOp={expected}", File.ReadAllText (Path.Combine (output, "gradle.inputs.cache")));
			if (expected) {
				using var results = JsonDocument.Parse (File.ReadAllText (manifest));
				Assert.AreEqual (0, results.RootElement.GetProperty ("outputs").GetArrayLength (), "A no-op project replaces stale dependency results.");
			}
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}
}
