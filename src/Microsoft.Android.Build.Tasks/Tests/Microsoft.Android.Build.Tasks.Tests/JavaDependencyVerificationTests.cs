#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml;
using Java.Interop.Tools.Maven.Models;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Android.Tasks;
using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests;

[TestClass]
[DoNotParallelize]
public class JavaDependencyVerificationTests : BaseTest
{
	[TestMethod]
	public void NoManifestsSpecified ()
	{
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
		};

		Assert.IsTrue (task.RunTask ());
	}

	[TestMethod]
	public void MissingPom ()
	{
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("com.google.android.material.jar", "missing.pom")],
		};

		var result = task.RunTask ();

		Assert.IsFalse (result);
		Assert.AreEqual (1, engine.Errors.Count);
		Assert.AreEqual ("Specified POM file 'missing.pom' does not exist.", engine.Errors [0].Message);
	}

	[TestMethod]
	public void MalformedPom ()
	{
		using var pom = new TemporaryFile ("this is not valid XML");

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath)],
		};

		var result = task.RunTask ();

		Assert.IsFalse (result);
		Assert.AreEqual (1, engine.Errors.Count);
		Assert.IsTrue (engine.Errors [0].Message?.StartsWith ("Could not parse POM file"));
	}

	[TestMethod]
	public void NoSpecifiedDependencies ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0").BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath)],
		};

		var result = task.RunTask ();

		Assert.IsTrue (result);
		Assert.AreEqual (0, engine.Errors.Count);
	}

	[TestMethod]
	public void MissingSpecifiedDependency ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "missing", "1.0")
			.BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath)],
		};

		var result = task.RunTask ();

		Assert.IsFalse (result);
		Assert.AreEqual (1, engine.Errors.Count);
		Assert.AreEqual ("Java dependency 'com.google.android:missing:1.0' is not satisfied.", engine.Errors [0].Message);
	}

	[TestMethod]
	public void MissingClassifiedDependencyReportsClassifier ()
	{
		using var pom = new PomBuilder ("example", "consumer", "1.0")
			.WithDependency ("example", "dependency", "1.0", "extra")
			.BuildTemporary ();
		var unclassifiedProvider = CreateAndroidLibraryTaskItem ("dependency.jar", null, "example:dependency:1.0");
		unclassifiedProvider.SetMetadata ("Bind", "false");
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [
				CreateAndroidLibraryTaskItem ("consumer.jar", pom.FilePath),
				unclassifiedProvider,
			],
		};

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XA4241", engine.Errors.Single ().Code);
		Assert.Contains ("example:dependency:1.0:extra", engine.Errors.Single ().Message);
	}

	[TestMethod]
	[DataRow ("extra", null)]
	[DataRow (null, "aar")]
	public void DependencyManagementMatchesTypeAndClassifier (string? managedClassifier, string? managedType)
	{
		using var pom = new PomBuilder ("example", "consumer", "1.0")
			.WithDependencyManagement ("example", "dependency", "1.0", managedClassifier, managedType)
			.WithDependencyManagement ("example", "dependency", "2.0")
			.WithDependency ("example", "dependency", null)
			.BuildTemporary ();
		var provider = CreateAndroidLibraryTaskItem ("dependency.jar", null, "example:dependency:2.0");
		provider.SetMetadata ("Bind", "false");
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("consumer.jar", pom.FilePath), provider],
		};

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	public void ClassifiedDependencyInheritsMatchingManagedVersion ()
	{
		using var pom = new PomBuilder ("example", "consumer", "1.0")
			.WithDependencyManagement ("example", "dependency", "1.0")
			.WithDependencyManagement ("example", "dependency", "2.0", "extra")
			.WithDependency ("example", "dependency", null, "extra")
			.BuildTemporary ();
		var provider = CreateAndroidLibraryTaskItem ("dependency-extra.jar", null, "example:dependency:2.0:extra");
		provider.SetMetadata ("Bind", "false");
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("consumer.jar", pom.FilePath), provider],
		};

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	public void MissingParentSpecifiedDependency ()
	{
		using var parent_pom = new PomBuilder ("com.google.android", "material-parent", "1.0")
			.WithDependencyManagement ("com.google.android", "missing", "2.0")
			.BuildTemporary ();

		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithParent ("com.google.android", "material-parent", "1.0")
			.WithDependency ("com.google.android", "missing", "")
			.BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath)],
			AdditionalManifests = [CreateAndroidAdditionManifestTaskItem (parent_pom.FilePath)],
		};

		var result = task.RunTask ();

		Assert.IsFalse (result);
		Assert.AreEqual (1, engine.Errors.Count);
		Assert.AreEqual ("Java dependency 'com.google.android:missing:2.0' is not satisfied.", engine.Errors [0].Message);
	}

	[TestMethod]
	public void ParentPomCycle ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithParent ("com.google.android", "material", "1.0")
			.BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath)],
		};

		var result = task.Execute ();

		Assert.IsFalse (result);
		Assert.AreEqual (1, engine.Errors.Count);
		Assert.Contains ("cycle", engine.Errors [0].Message);
	}

	[TestMethod]
	public void MissingSpecifiedDependencyWithNugetSuggestion ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.BuildTemporary ();

		using var package_finder = CreateMicrosoftNuGetPackageFinder ("com.google.android:material-core", "Xamarin.Google.Material.Core");

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath)],
			MicrosoftPackagesFile = package_finder.FilePath,
		};

		var result = task.RunTask ();

		Assert.IsFalse (result);
		Assert.AreEqual (1, engine.Errors.Count);
		Assert.AreEqual ("Java dependency 'com.google.android:material-core:1.0' is not satisfied. Microsoft maintains the NuGet package 'Xamarin.Google.Material.Core' that could fulfill this dependency.", engine.Errors [0].Message);
	}

	[TestMethod]
	public void MalformedMicrosoftPackagesJson ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.BuildTemporary ();

		using var package_finder = new TemporaryFile ("This is not valid json!", "microsoft-packages.json");

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [
				CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath),
				CreateAndroidLibraryTaskItem ("com.google.android.material-core.jar", null, "com.google.android:material-core:1.0"),
			],
			MicrosoftPackagesFile = package_finder.FilePath,
		};

		var result = task.RunTask ();

		Assert.IsTrue (result);
		Assert.AreEqual (0, engine.Errors.Count);
	}

	[TestMethod]
	public void DependencyFulfilledByAndroidLibrary ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.WithDependency ("com.google.android", "material-foo", "1.0")
			.BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [
				CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath),
				CreateAndroidLibraryTaskItem ("com.google.android.material-core.jar", null, "com.google.android:material-core:1.0"),
				CreateAndroidLibraryTaskItem ("com.google.android.material-foo.jar", null, "org.jetbrains.kotlin:kotlin-stdlib:2.0.0,com.google.android:material-foo:1.0"),
			],
		};

		var result = task.RunTask ();

		Assert.IsTrue (result);
		Assert.AreEqual (0, engine.Errors.Count);
	}

	[TestMethod]
	public void DependencyFulfilledByProjectReferenceExplicitMetadata ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.WithDependency ("com.google.android", "material-foo", "1.0")
			.BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [
				CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath),
			],
			ProjectReferences = [
				CreateAndroidLibraryTaskItem ("Google.Material.Core.csproj", null, "com.google.android:material-core:1.0"),
				CreateAndroidLibraryTaskItem ("Google.Material.Foo.csproj", null, "org.jetbrains.kotlin:kotlin-stdlib:2.0.0;com.google.android:material-foo:1.0"),
			],
		};

		var result = task.RunTask ();

		Assert.IsTrue (result);
		Assert.AreEqual (0, engine.Errors.Count);
	}

	[TestMethod]
	[DataRow ("", ".jar", "", "", null, null)]
	[DataRow ("""BuildReference="false" """, ".jar", "", "", null, null)]
	[DataRow ("""JavaArtifact="example:helper:1.0,example:maven-helper:1.0" """, ".jar", "", "", "XA4241", "example:helper:[2.0]")]
	[DataRow ("""ReferenceOutputAssembly="false" """, ".jar", "", "", "XA4241", "example:maven-helper:[1.0]")]
	[DataRow ("", ".jar", """Pack="false" """, "", "XA4241", "example:helper:[2.0]")]
	[DataRow ("", ".jar", "", """Pack="false" """, "XA4241", "example:maven-helper:[1.0]")]
	[DataRow ("", ".aar", """Pack="false" """, "", null, null)]
	public void VerifyJavaDependenciesFromProjectReference (string referenceMetadata, string libraryExtension, string libraryMetadata, string mavenMetadata, string? expectedError, string? expectedDependency)
	{
		var directory = Path.Combine (Root, "temp", TestName);
		Directory.CreateDirectory (directory);
		File.WriteAllText (Path.Combine (directory, "consumer.pom"), new PomBuilder ("example", "consumer", "1.0")
			.WithDependency ("example", "helper", "[2.0]")
			.WithDependency ("example", "maven-helper", "[1.0]").Build ());

		var targets = Path.Combine (NativeAotBootstrapTestTools.FindRepositoryRoot (), "src", "Xamarin.Android.Build.Tasks",
			"MSBuild", "Xamarin", "Android", "Xamarin.Android.Bindings.JavaDependencyVerification.targets");
		var taskAssembly = typeof (JavaDependencyVerificationTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute> ()
			.Single (attribute => attribute.Key == "AndroidTaskAssembly").Value;
		var consumer = Path.Combine (directory, "Consumer.csproj");
		var include_local_android_library = referenceMetadata.Contains ("JavaArtifact=", StringComparison.Ordinal) ? "false" : "true";
		File.WriteAllText (consumer, $"""
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>
			    <TargetFramework>net11.0</TargetFramework>
			    <SkipResolvePackageAssets>true</SkipResolvePackageAssets>
			  </PropertyGroup>
			  <ItemGroup>
			    <AndroidLibrary Include="consumer.jar" Manifest="consumer.pom" />
			    <AndroidLibrary Include="helper.jar" JavaArtifact="example:helper:1.0" Condition="{include_local_android_library}" />
			    <ProjectReference Include="Binding.csproj" {referenceMetadata} />
			    <ProjectReference Include="Managed.csproj" />
			  </ItemGroup>
			  <Import Project="$(JavaDependencyVerificationTargets)" />
			  <UsingTask TaskName="GetMicrosoftNuGetPackagesMap" TaskFactory="RoslynCodeTaskFactory"
			      AssemblyFile="$(MSBuildToolsPath)/Microsoft.Build.Tasks.Core.dll" Override="true">
			    <ParameterGroup>
			      <MavenCacheDirectory ParameterType="System.String" />
			      <ResolvedPackageMap ParameterType="System.String" Output="true" />
			    </ParameterGroup>
			    <Task><Code Type="Fragment" Language="cs">ResolvedPackageMap = "";</Code></Task>
			  </UsingTask>
			  <Target Name="_MavenRestore" />
			  <Target Name="_CategorizeAndroidLibraries" />
			</Project>
			""");
		File.WriteAllText (Path.Combine (directory, "Binding.csproj"), $"""
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>
			    <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
			  </PropertyGroup>
			  <ItemGroup Condition=" '$(TargetFramework)' == 'net11.0' ">
			    <AndroidLibrary Include="helper{libraryExtension}" JavaArtifact="example:helper:2.0" {libraryMetadata} />
			    <AndroidMavenLibrary Include="example:maven-helper" Version="1.0" {mavenMetadata} />
			  </ItemGroup>
			  <Import Project="$(JavaDependencyVerificationTargets)" />
			  <Target Name="FailIfBuilt" BeforeTargets="Build">
			    <Error Text="Java dependency verification should not build the referenced project." />
			  </Target>
			</Project>
			""");
		File.WriteAllText (Path.Combine (directory, "Managed.csproj"), """
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>
			    <TargetFramework>net11.0</TargetFramework>
			  </PropertyGroup>
			</Project>
			""");

		var dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		var result = NativeAotBootstrapTestTools.Run (dotnet, "msbuild", consumer, "-t:_CategorizeAndroidLibraries", "-m:2", "-nr:false",
			"-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
			"-p:_MicrosoftAndroidBuildTasksAssembly=" + taskAssembly, "-p:JavaDependencyVerificationTargets=" + targets);
		var output = result.Output + result.Error;
		if (expectedError is null) {
			Assert.AreEqual (0, result.ExitCode, output);
		} else {
			Assert.AreEqual (1, result.ExitCode, output);
			Assert.Contains ($"error {expectedError}: Java dependency '{expectedDependency}' is not satisfied.", output);
		}
	}

	[TestMethod]
	public void DependencyFulfilledByPackageReferenceExplicitMetadata ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.WithDependency ("com.google.android", "material-foo", "1.0")
			.BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [
				CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath),
			],
			PackageReferences = [
				CreateAndroidLibraryTaskItem ("Xamarin.Google.Material.Core", null, "com.google.android:material-core:1.0"),
				CreateAndroidLibraryTaskItem ("Xamarin.Google.Material.Foo", null, "org.jetbrains.kotlin:kotlin-stdlib:2.0.0 com.google.android:material-foo:1.0"),
			],
		};

		var result = task.RunTask ();

		Assert.IsTrue (result);
		Assert.AreEqual (0, engine.Errors.Count);
	}

	[TestMethod]
	public void ExplicitPackageMetadataSurvivesInvalidNuGetTarget ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.BuildTemporary ();
		using var assets = new TemporaryFile ("""{"libraries":{},"targets":{}}""");
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("material.jar", pom.FilePath)],
			PackageReferences = [CreateAndroidLibraryTaskItem ("Example.Binding", null, "com.google.android:material-core:1.0")],
			ProjectAssetsLockFile = assets.FilePath,
			TargetFramework = "net12.0-android",
		};

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	public void PackageReferenceWithExcludedAssetsDoesNotSatisfyDependency ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.BuildTemporary ();
		var excluded = CreateAndroidLibraryTaskItem ("Xamarin.Google.Material.Core", null, "com.google.android:material-core:1.0");
		excluded.SetMetadata ("ExcludeAssets", "all");
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("material.jar", pom.FilePath)],
			PackageReferences = [excluded],
		};

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XA4241", engine.Errors.Single ().Code);
	}

	[TestMethod]
	public void DependencyIgnored ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", "1.0")
			.WithDependency ("com.google.android", "material-foo", "1.0")
			.BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [
				CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath),
			],
			IgnoredDependencies = [
				CreateAndroidLibraryTaskItem ("com.google.android:material-core:1.0"),
				CreateAndroidLibraryTaskItem ("org.jetbrains.kotlin:kotlin-stdlib:2.0.0\r\ncom.google.android:material-foo:1.0"),
			],
		};

		var result = task.RunTask ();

		Assert.IsTrue (result);
		Assert.AreEqual (0, engine.Errors.Count);
	}

	[TestMethod]
	[DataRow ("Gradle")]
	[DataRow ("JavaArtifact")]
	[DataRow ("JavaClassifier")]
	public void ClassifiedJavaArtifactsDoNotSatisfyUnclassifiedPomDependencies (string source)
	{
		using var pom = new PomBuilder ("example", "consumer", "1.0")
			.WithDependency ("example", "dependency", "1.0")
			.BuildTemporary ();
		var main = new TaskItem ("dependency.jar");
		main.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		var extra = new TaskItem ("dependency-extra.jar");
		extra.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0:extra");
		var consumer = CreateAndroidLibraryTaskItem ("consumer.jar", pom.FilePath);
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [consumer],
			GradleDependencies = [main, extra],
		};
		if (source != "Gradle") {
			main.SetMetadata ("JavaArtifact", "example:dependency:1.0");
			extra.SetMetadata ("JavaArtifact", source == "JavaArtifact" ? "example:dependency:1.0:extra" : "example:dependency:1.0");
			if (source == "JavaClassifier") {
				extra.SetMetadata ("JavaClassifier", "extra");
			}
			task.AndroidLibraries = [consumer, main, extra];
			task.GradleDependencies = [];
		}

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (engine.Errors);

		if (source == "Gradle") {
			task.GradleDependencies = [extra];
		} else {
			task.AndroidLibraries = [consumer, extra];
		}
		Assert.IsFalse (task.RunTask (), "A classified JAR does not satisfy a dependency on the main artifact.");
		Assert.AreEqual ("XA4241", engine.Errors.Single ().Code);
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void GradleProviderCanUseAnyMatchingVersion (bool newerFirst)
	{
		using var pom = new PomBuilder ("example", "consumer", "1.0")
			.WithDependency ("example", "dependency", "2.0")
			.BuildTemporary ();
		var older = new TaskItem ("dependency-1.jar");
		older.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		var newer = new TaskItem ("dependency-2.jar");
		newer.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:2.0");
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("consumer.jar", pom.FilePath)],
			GradleDependencies = newerFirst ? [newer, older] : [older, newer],
		};

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	public void MultipleGradleCoordinatesOnOnePayloadSatisfyPomDependencies ()
	{
		using var pom = new PomBuilder ("example", "consumer", "1.0")
			.WithDependency ("example", "first", "1.0")
			.WithDependency ("example", "middle", "1.0")
			.WithDependency ("example", "last", "1.0")
			.BuildTemporary ();
		var payload = new TaskItem ("shared.jar");
		payload.SetMetadata ("_AndroidGradleDependencyArtifact", "example:last:1.0");
		payload.SetMetadata ("_AndroidGradleDependencyArtifacts", "example:first:1.0,example:middle:1.0,example:last:1.0");
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("consumer.jar", pom.FilePath)],
			GradleDependencies = [payload],
		};

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (engine.Errors);
	}

	[TestMethod]
	[DataRow ("1.0")]
	[DataRow (null)]
	public void UnboundUnclassifiedArtifactDoesNotSatisfyClassifiedPomDependency (string? version)
	{
		using var pom = new PomBuilder ("example", "consumer", "1.0")
			.WithDependency ("example", "dependency", version, "extra")
			.BuildTemporary ();
		var consumer = CreateAndroidLibraryTaskItem ("consumer.jar", pom.FilePath);
		var unbound = CreateAndroidLibraryTaskItem ("dependency.jar", null, "example:dependency:1.0");
		unbound.SetMetadata ("Bind", "false");
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [consumer, unbound],
		};

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XA4241", engine.Errors.Single ().Code);
	}

	[TestMethod]
	[DataRow ("1.0")]
	[DataRow (null)]
	public void UnclassifiedManagedBindingDoesNotSatisfyClassifiedPomDependency (string? version)
	{
		using var pom = new PomBuilder ("example", "consumer", "1.0")
			.WithDependency ("example", "dependency", version, "extra")
			.BuildTemporary ();
		var binding = CreateAndroidLibraryTaskItem ("Example.Binding", null, "example:dependency:1.0");
		var engine = new MockBuildEngine (Console.Out, []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [CreateAndroidLibraryTaskItem ("consumer.jar", pom.FilePath)],
			ProjectReferences = [binding],
		};

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XA4241", engine.Errors.Single ().Code);
	}

	[TestMethod]
	public void GetJavaArtifactSpecsPreservesTwoPartCoordinateWithoutVersion ()
	{
		var item = new TaskItem ("dependency.jar");
		item.SetMetadata ("JavaArtifact", "example:dependency");
		item.SetMetadata ("JavaClassifier", "extra");

		Assert.AreEqual ("example:dependency", item.GetJavaArtifactSpecs ().Single ());
	}

	[TestMethod]
	public void DependencyWithoutVersionFulfilled ()
	{
		// The dependency is fulfilled but the version isn't checked
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", null)
			.BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, [], []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [
				CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath),
				CreateAndroidLibraryTaskItem ("com.google.android.material-core.jar", null, "com.google.android:material-core:1.0"),
			],
		};

		var result = task.RunTask ();

		Assert.IsTrue (result);
		Assert.AreEqual (0, engine.Errors.Count);
		Assert.AreEqual (0, engine.Warnings.Count);
	}

	[TestMethod]
	public void DependencyWithoutVersionNotFulfilled ()
	{
		using var pom = new PomBuilder ("com.google.android", "material", "1.0")
			.WithDependency ("com.google.android", "material-core", null)
			.BuildTemporary ();

		var engine = new MockBuildEngine (Console.Out, [], []);
		var task = new JavaDependencyVerification {
			BuildEngine = engine,
			AndroidLibraries = [
				CreateAndroidLibraryTaskItem ("com.google.android.material.jar", pom.FilePath),
			],
		};

		var result = task.RunTask ();

		Assert.IsFalse (result);
		Assert.AreEqual (1, engine.Errors.Count);
		Assert.AreEqual ("Java dependency 'com.google.android:material-core' is not satisfied.", engine.Errors [0].Message);
	}

	[TestMethod]
	[DataRow ("artifact_versioned=androidx.core:core:1.2.0", "androidx.core:core:1.2.0")]
	[DataRow ("artifact_versioned=androidx.core:core", "")] // Invalid specification
	[DataRow ("artifact_versioned=androidx.core:core:1.2.0 artifact_versioned=androidx.core:core:1.2.0", "androidx.core:core:1.2.0")]  // Duplicates are ignored
	[DataRow ("artifact_versioned=androidx.core:core:1.2.0 artifact_versioned=androidx.window.extensions.core:core:1.0.0", "androidx.core:core:1.2.0|androidx.window.extensions.core:core:1.0.0")]
	[DataRow ("artifact_versioned=androidx.core:core:1.2.0 artifact=androidx.window.extensions.core:core:1.13.1", "androidx.core:core:1.2.0|androidx.window.extensions.core:core:1.13.1")]
	[DataRow ("artifact=androidx.core:core:1.2.0 artifact=androidx.window.extensions.core:core:1.13.1", "androidx.core:core:1.2.0|androidx.window.extensions.core:core:1.13.1")]
	[DataRow ("artifact_versioned=example:dependency:1.0:extra", "example:dependency:1.0:extra")]
	public void AddArtifactsFromNuspecTagsTests (string tags, string expected)
	{
		var results = new List<Artifact> ();

		NuGetPackageVersionFinder.AddArtifactsFromNuspecTags (results, tags);

		if (!expected.HasValue ()) {
			Assert.IsEmpty (results);
			return;
		}

		Assert.AreEqual (expected, string.Join ("|", results.Select (p => p.VersionedArtifactString)));
	}

	TaskItem CreateAndroidLibraryTaskItem (string name, string? manifest = null, string? javaArtifact = null)
	{
		var item = new TaskItem (name);

		if (manifest is not null)
			item.SetMetadata ("Manifest", manifest);
		if (javaArtifact is not null)
			item.SetMetadata ("JavaArtifact", javaArtifact);

		return item;
	}

	TaskItem CreateAndroidAdditionManifestTaskItem (string name)
	{
		var item = new TaskItem (name);

		return item;
	}

	TemporaryFile CreateMicrosoftNuGetPackageFinder (string javaId, string nugetId)
	{
		var package = new MicrosoftNuGetPackageFinder.PackageListFile {
			Packages = [new MicrosoftNuGetPackageFinder.Package { JavaId = javaId, NuGetId = nugetId }]
		};

		return new TemporaryFile (JsonSerializer.Serialize (package), "microsoft-packages.json");
	}
}

class TemporaryFile : IDisposable
{
	public string Content { get; }
	public string FilePath { get; }

	public TemporaryFile (string content, string? filename = null)
	{
		Content = content;
		FilePath = Path.Combine (Path.GetTempPath (), filename ?? Path.GetTempFileName ());

		File.WriteAllText (FilePath, content);
	}

	public void Dispose ()
	{
		try {
			File.Delete (FilePath);
		} catch {
		}
	}
}

class PomBuilder
{
	public string GroupId { get; }
	public string ArtifactId { get; }
	public string? Version { get; }
	public List<Dependency> Dependencies { get; } = new ();
	public List<Dependency> DependencyManagement { get; } = new ();
	public string? ParentGroupId { get; set; }
	public string? ParentArtifactId { get; set; }
	public string? ParentVersion { get; set; }

	public PomBuilder (string groupId, string artifactId, string? version)
	{
		GroupId = groupId;
		ArtifactId = artifactId;
		Version = version;
	}

	public string Build ()
	{
		using var sw = new Utf8StringWriter ();
		using var xw = XmlWriter.Create (sw);

		xw.WriteStartDocument ();
		xw.WriteStartElement ("project", "http://maven.apache.org/POM/4.0.0");

		xw.WriteElementString ("modelVersion", "4.0.0");
		xw.WriteElementString ("groupId", GroupId);
		xw.WriteElementString ("artifactId", ArtifactId);

		if (Version.HasValue ())
			xw.WriteElementString ("version", Version);

		if (ParentGroupId.HasValue () && ParentArtifactId.HasValue ()) {
			xw.WriteStartElement ("parent");

			xw.WriteElementString ("groupId", ParentGroupId);
			xw.WriteElementString ("artifactId", ParentArtifactId);

			if (ParentVersion.HasValue ())
				xw.WriteElementString ("version", ParentVersion);

			xw.WriteEndElement ();	// parent
		}

		if (DependencyManagement.Any ()) {
			xw.WriteStartElement ("dependencyManagement");
			xw.WriteStartElement ("dependencies");

			foreach (var dependency in DependencyManagement) {
				xw.WriteStartElement ("dependency");

				xw.WriteElementString ("groupId", dependency.GroupId);
				xw.WriteElementString ("artifactId", dependency.ArtifactId);

				if (dependency.Version.HasValue ())
					xw.WriteElementString ("version", dependency.Version);
				if (dependency.Classifier.HasValue ())
					xw.WriteElementString ("classifier", dependency.Classifier);
				if (dependency.Type.HasValue ())
					xw.WriteElementString ("type", dependency.Type);

				xw.WriteEndElement ();  // dependency
			}

			xw.WriteEndElement ();  // dependencies
			xw.WriteEndElement ();  // dependencyManagement
		}


		if (Dependencies.Any ()) {
			xw.WriteStartElement ("dependencies");

			foreach (var dependency in Dependencies) {
				xw.WriteStartElement ("dependency");

				xw.WriteElementString ("groupId", dependency.GroupId);
				xw.WriteElementString ("artifactId", dependency.ArtifactId);

				if (dependency.Version.HasValue ())
					xw.WriteElementString ("version", dependency.Version);
				if (dependency.Classifier.HasValue ())
					xw.WriteElementString ("classifier", dependency.Classifier);
				if (dependency.Type.HasValue ())
					xw.WriteElementString ("type", dependency.Type);

				xw.WriteEndElement ();  // dependency
			}

			xw.WriteEndElement ();  // dependencies
		}
		xw.WriteEndElement ();	// project
		xw.Close ();

		return sw.ToString ();
	}

	public PomBuilder WithDependency (string groupId, string artifactId, string? version, string? classifier = null, string? type = null)
	{
		Dependencies.Add (new Dependency {
			GroupId = groupId,
			ArtifactId = artifactId,
			Version = version,
			Classifier = classifier,
			Type = type,
		});

		return this;
	}

	public PomBuilder WithDependencyManagement (string groupId, string artifactId, string? version, string? classifier = null, string? type = null)
	{
		DependencyManagement.Add (new Dependency {
			GroupId = groupId,
			ArtifactId = artifactId,
			Version = version,
			Classifier = classifier,
			Type = type,
		});

		return this;
	}

	public PomBuilder WithParent (string groupId, string artifactId, string? version)
	{
		ParentGroupId = groupId;
		ParentArtifactId = artifactId;
		ParentVersion = version;

		return this;
	}

	public TemporaryFile BuildTemporary () => new TemporaryFile (Build ());

	// Trying to write XML to a StringWriter defaults to UTF-16, but we want UTF-8
	class Utf8StringWriter : StringWriter
	{
		public override Encoding Encoding => Encoding.UTF8;
	}
}
