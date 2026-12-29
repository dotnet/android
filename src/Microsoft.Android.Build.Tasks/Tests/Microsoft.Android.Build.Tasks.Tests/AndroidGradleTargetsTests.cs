using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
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
	[DataRow ("", "false", "")]
	[DataRow ("1.0", "false", "")]
	[DataRow ("2.0", "true", "")]
	[DataRow ("0.9", "true", "XAGRDL1003")]
	public void GradleReusesExistingJavaPayload (string existingVersion, string existingBind, string diagnostic)
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		string existingJar = existingVersion.Length == 0 ? gradleJar : Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (existingJar, []);
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;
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
		using var cacheDocument = JsonDocument.Parse (File.ReadAllText (cache));
		Assert.AreEqual (existingVersion.Length == 0 ? "1.0" : existingVersion,
			cacheDocument.RootElement [0].GetProperty ("BindingVersion").GetString ());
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
	public void GradleKeepsPayloadWhenProjectReferenceSuppliesItsBinding ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		string referenceJar = Path.Combine (directory, "reference.jar");
		File.WriteAllBytes (referenceJar, []);
		var projectReference = new TaskItem (Path.Combine (directory, "bindings.dll"));
		projectReference.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [projectReference];
		var reference = new TaskItem (referenceJar);
		reference.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		reference.SetMetadata ("_AndroidGradleUpstreamBindingVersion", "1.0");
		reference.SetMetadata ("MSBuildSourceProjectFile", projectReference.ItemSpec);
		task.ProjectReferenceLibraries = [reference];

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (referenceJar, library.ItemSpec);
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		Assert.AreEqual ("false", library.GetMetadata ("Pack"));
		Assert.AreEqual ("ProjectReference", library.GetMetadata ("_AndroidGradleDependency"));
	}

	[TestMethod]
	public void GradleSelectsPayloadFromProjectReferenceOwningBinding ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		string pathFromOtherReference = Path.Combine (directory, "a-reference.jar");
		string pathFromBindingOwner = Path.Combine (directory, "z-reference.jar");
		File.WriteAllBytes (pathFromOtherReference, []);
		File.WriteAllBytes (pathFromBindingOwner, []);
		var projectA = new TaskItem (Path.Combine (directory, "project-a.csproj"));
		projectA.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [projectA];
		var fromB = new TaskItem (pathFromOtherReference);
		fromB.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		fromB.SetMetadata ("MSBuildSourceProjectFile", Path.Combine (directory, "project-b.csproj"));
		var fromA = new TaskItem (pathFromBindingOwner);
		fromA.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		fromA.SetMetadata ("MSBuildSourceProjectFile", projectA.ItemSpec);
		task.ProjectReferenceLibraries = [fromB, fromA];

		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (pathFromBindingOwner, (task.AndroidLibraries ?? []).Single ().ItemSpec);
		Assert.AreEqual ("false", (task.AndroidLibraries ?? []).Single ().GetMetadata ("Bind"));
	}

	[TestMethod]
	public void GradleKeepsOnlyPayloadForwardedByNonOwnerProjectReference ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		var bindingOwner = new TaskItem (Path.Combine (directory, "binding-owner.csproj"));
		bindingOwner.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [bindingOwner];
		string forwardedJar = Path.Combine (directory, "forwarded.jar");
		File.WriteAllBytes (forwardedJar, []);
		var forwarded = new TaskItem (forwardedJar);
		forwarded.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		forwarded.SetMetadata ("MSBuildSourceProjectFile", Path.Combine (directory, "other-project.csproj"));
		task.ProjectReferenceLibraries = [forwarded];

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (forwardedJar, library.ItemSpec);
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		Assert.AreEqual ("false", library.GetMetadata ("Pack"));
		Assert.AreEqual ("ProjectReference", library.GetMetadata ("_AndroidGradleDependency"));
	}

	[TestMethod]
	public void GradleKeepsLocalPayloadWhenForwardedPayloadIsOlder ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, localJar) = CreateConsumptionTask (directory);
		var bindingProject = new TaskItem (Path.Combine (directory, "bindings.csproj"));
		bindingProject.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		task.ProjectReferences = [bindingProject];
		task.References = [bindingProject];
		string forwardedJar = Path.Combine (directory, "forwarded.jar");
		File.WriteAllBytes (forwardedJar, []);
		var forwarded = new TaskItem (forwardedJar);
		forwarded.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		forwarded.SetMetadata ("MSBuildSourceProjectFile", bindingProject.ItemSpec);
		task.ProjectReferenceLibraries = [forwarded];
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = localJar, kind = "jar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.5" } },
		}));

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (localJar, library.ItemSpec);
		Assert.AreEqual ("example:dependency:1.5", library.GetMetadata ("JavaArtifact"));
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
	}

	[TestMethod]
	public void GradleKeepsForwardedPayloadVersionSeparateFromProjectReferenceBindingVersion ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		string referenceJar = Path.Combine (directory, "reference.jar");
		File.WriteAllBytes (referenceJar, []);
		var reference = new TaskItem (referenceJar);
		reference.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		var projectReference = new TaskItem (Path.Combine (directory, "bindings.dll"));
		projectReference.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		task.ProjectReferences = [projectReference];
		reference.SetMetadata ("MSBuildSourceProjectFile", projectReference.ItemSpec);
		task.ProjectReferenceLibraries = [reference];
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (referenceJar, library.ItemSpec);
		Assert.AreEqual ("example:dependency:1.0", library.GetMetadata ("JavaArtifact"));
		Assert.AreEqual ("2.0", library.GetMetadata ("_AndroidGradleUpstreamBindingVersion"));
		using var cacheDocument = JsonDocument.Parse (File.ReadAllText (cache));
		Assert.AreEqual ("example:dependency:1.0", cacheDocument.RootElement [0].GetProperty ("Artifact").GetString ());
		Assert.AreEqual ("2.0", cacheDocument.RootElement [0].GetProperty ("BindingVersion").GetString ());
	}

	[TestMethod]
	public void GradleDoesNotKeepProjectReferencePayloadWhenAnotherProjectOwnsBinding ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		string referenceJar = Path.Combine (directory, "reference.jar");
		File.WriteAllBytes (referenceJar, []);
		var reference = new TaskItem (referenceJar);
		reference.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		reference.SetMetadata ("MSBuildSourceProjectFile", Path.Combine (directory, "project-b.csproj"));
		task.ProjectReferenceLibraries = [reference];
		var existing = new TaskItem (referenceJar);
		existing.SetMetadata ("Bind", "false");
		existing.SetMetadata ("Pack", "false");
		task.ExistingAndroidLibraries = [existing];
		var projectA = new TaskItem (Path.Combine (directory, "project-a.csproj"));
		projectA.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [projectA];

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (task.AndroidLibraries ?? []);
	}

	[TestMethod]
	public void GradleApiRequestUsesProjectReferenceBindingWithoutUpstreamBindingMetadata ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:dependency:1.0" } },
		}));
		var reference = new TaskItem (jar);
		reference.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		task.ProjectReferenceLibraries = [reference];
		var projectReference = new TaskItem (Path.Combine (directory, "bindings.dll"));
		projectReference.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [projectReference];
		reference.SetMetadata ("MSBuildSourceProjectFile", projectReference.ItemSpec);
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		Assert.AreEqual ("1.0", library.GetMetadata ("_AndroidGradleUpstreamBindingVersion"));
		using var cacheDocument = JsonDocument.Parse (File.ReadAllText (cache));
		Assert.AreEqual ("1.0", cacheDocument.RootElement [0].GetProperty ("BindingVersion").GetString ());
	}

	[TestMethod]
	public void GradleReusesExistingPathForMultipleProjectReferenceDependencies ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string sharedJar = Path.Combine (directory, "shared.jar");
		File.WriteAllBytes (sharedJar, []);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = sharedJar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:first:1.0" },
				new { path = sharedJar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:second:2.0" },
			},
		}));
		var existing = new TaskItem (sharedJar);
		existing.SetMetadata ("Bind", "false");
		existing.SetMetadata ("Pack", "false");
		task.ExistingAndroidLibraries = [existing];
		var firstReference = new TaskItem (sharedJar);
		firstReference.SetMetadata ("_AndroidGradleDependencyArtifact", "example:first:1.0");
		var secondReference = new TaskItem (sharedJar);
		secondReference.SetMetadata ("_AndroidGradleDependencyArtifact", "example:second:2.0");
		task.ProjectReferenceLibraries = [firstReference, secondReference];
		var firstBinding = new TaskItem (Path.Combine (directory, "first-bindings.dll"));
		firstBinding.SetMetadata ("JavaArtifact", "example:first:1.0");
		var secondBinding = new TaskItem (Path.Combine (directory, "second-bindings.dll"));
		secondBinding.SetMetadata ("JavaArtifact", "example:second:2.0");
		task.ProjectReferences = [firstBinding, secondBinding];
		firstReference.SetMetadata ("MSBuildSourceProjectFile", firstBinding.ItemSpec);
		secondReference.SetMetadata ("MSBuildSourceProjectFile", secondBinding.ItemSpec);

		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (existing, (task.ReplacedAndroidLibraries ?? []).Single ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (sharedJar, library.ItemSpec);
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		Assert.AreEqual ("example:first:1.0,example:second:2.0", library.GetMetadata ("_AndroidGradleDependencyArtifacts"));
	}

	[TestMethod]
	public void GradleDoesNotForwardLocalPayloadAlreadyProvidedByProjectReference ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		var projectReference = new TaskItem (Path.Combine (directory, "bindings.dll"));
		projectReference.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [projectReference];

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (task.AndroidLibraries ?? []);
	}

	[TestMethod]
	public void GradleClearsBindWhenReusingPayloadWithUpstreamBinding ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string existingJar = Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (existingJar, []);
		var existing = new TaskItem (existingJar);
		existing.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		existing.SetMetadata ("Bind", "true");
		existing.SetMetadata ("Pack", "false");
		task.ExistingAndroidLibraries = [existing];
		var projectReference = new TaskItem (Path.Combine (directory, "bindings.dll"));
		projectReference.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [projectReference];
		var reference = new TaskItem (Path.Combine (directory, "reference.jar"));
		reference.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		reference.SetMetadata ("_AndroidGradleUpstreamBindingVersion", "1.0");
		reference.SetMetadata ("MSBuildSourceProjectFile", projectReference.ItemSpec);
		task.ProjectReferenceLibraries = [reference];

		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual ("false", (task.AndroidLibraries ?? []).Single ().GetMetadata ("Bind"));
	}

	[TestMethod]
	[DataRow ("Package", "false")]
	[DataRow ("Reference", "false")]
	[DataRow ("Package", "true")]
	[DataRow ("Reference", "true")]
	public void GradlePreservesBindingFromMatchingExternalProvider (string providerType, string existingBind)
	{
		string directory = Path.Combine (Root, "temp", $"{TestName}-{providerType}-{existingBind}");
		var (task, _, _) = CreateConsumptionTask (directory);
		string existingJar = Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (existingJar, []);
		var existing = new TaskItem (existingJar);
		existing.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		existing.SetMetadata ("Bind", existingBind);
		existing.SetMetadata ("Pack", "false");
		task.ExistingAndroidLibraries = [existing];
		var bindingProvider = new TaskItem (Path.Combine (directory, "binding.dll"));
		bindingProvider.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		if (providerType == "Package") {
			var packageProvider = new TaskItem ("Example.Binding");
			packageProvider.SetMetadata ("JavaArtifact", "example:dependency:1.0");
			task.PackageReferences = [packageProvider];
			SetNuGetBindingAssets (task, directory, packageProvider.ItemSpec);
		} else {
			task.References = [bindingProvider];
		}
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		Assert.AreEqual ("1.0", library.GetMetadata ("_AndroidGradleUpstreamBindingVersion"));
		Assert.AreEqual ("XAGRDL1004", engine.Warnings.Single ().Code);
		using var cacheDocument = JsonDocument.Parse (File.ReadAllText (cache));
		Assert.AreEqual ("1.0", cacheDocument.RootElement [0].GetProperty ("BindingVersion").GetString ());
	}

	[TestMethod]
	public void GradlePrefersExternalBindingVersionOverLocalBinding ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string existingJar = Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (existingJar, []);
		var existing = new TaskItem (existingJar);
		existing.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		existing.SetMetadata ("Bind", "true");
		existing.SetMetadata ("Pack", "false");
		task.ExistingAndroidLibraries = [existing];
		var binding = new TaskItem (Path.Combine (directory, "binding.dll"));
		binding.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		task.References = [binding];
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		Assert.AreEqual ("2.0", library.GetMetadata ("_AndroidGradleUpstreamBindingVersion"));
		using var cacheDocument = JsonDocument.Parse (File.ReadAllText (cache));
		Assert.AreEqual ("2.0", cacheDocument.RootElement [0].GetProperty ("BindingVersion").GetString ());
	}

	[TestMethod]
	public void GradleChecksNuGetPayloadVersionAgainstUpstreamBinding ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		string forwardedJar = Path.Combine (directory, "forwarded.jar");
		File.WriteAllBytes (forwardedJar, []);
		var project = new TaskItem (Path.Combine (directory, "binding-project.csproj"));
		project.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [project];
		var forwarded = new TaskItem (forwardedJar);
		forwarded.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		forwarded.SetMetadata ("_AndroidGradleUpstreamBindingVersion", "1.0");
		forwarded.SetMetadata ("MSBuildSourceProjectFile", project.ItemSpec);
		task.ProjectReferenceLibraries = [forwarded];
		string nugetJar = Path.Combine (directory, "nuget.jar");
		File.WriteAllBytes (nugetJar, []);
		var packagePayload = new TaskItem (nugetJar);
		packagePayload.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		packagePayload.SetMetadata ("NuGetPackageId", "Example.Binding");
		packagePayload.SetMetadata ("Bind", "false");
		task.ExistingAndroidLibraries = [packagePayload];
		var package = new TaskItem ("Example.Binding");
		package.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		task.PackageReferences = [package];
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XAGRDL1003", engine.Errors.Single ().Code);
		Assert.Contains ("version '2.0'", engine.Errors.Single ().Message);
	}

	[TestMethod]
	public void GradleChecksSelectedLocalPayloadVersionAgainstUpstreamBinding ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		string forwardedJar = Path.Combine (directory, "forwarded.jar");
		File.WriteAllBytes (forwardedJar, []);
		var project = new TaskItem (Path.Combine (directory, "binding-project.csproj"));
		project.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [project];
		var forwarded = new TaskItem (forwardedJar);
		forwarded.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		forwarded.SetMetadata ("_AndroidGradleUpstreamBindingVersion", "1.0");
		forwarded.SetMetadata ("MSBuildSourceProjectFile", project.ItemSpec);
		task.ProjectReferenceLibraries = [forwarded];
		string localJar = Path.Combine (directory, "local.jar");
		File.WriteAllBytes (localJar, []);
		var localPayload = new TaskItem (localJar);
		localPayload.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		localPayload.SetMetadata ("Bind", "false");
		localPayload.SetMetadata ("Pack", "false");
		task.ExistingAndroidLibraries = [localPayload];
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XAGRDL1003", engine.Errors.Single ().Code);
		Assert.Contains ("version '2.0'", engine.Errors.Single ().Message);
	}

	[TestMethod]
	public void GradleChecksRequestedVersionAgainstProjectReferenceBindingBeforeSkippingCandidate ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:dependency:2.0" } },
		}));
		var binding = new TaskItem (Path.Combine (directory, "binding-project.csproj"));
		binding.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [binding];
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XAGRDL1003", engine.Errors.Single ().Code);
		Assert.Contains ("version '2.0'", engine.Errors.Single ().Message);
		Assert.IsEmpty (task.AndroidLibraries ?? []);
	}

	[TestMethod]
	public void GradleChecksRequestedVersionAgainstNuGetBinding ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:dependency:2.0" } },
		}));
		var package = new TaskItem ("Example.Binding");
		package.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.PackageReferences = [package];
		SetNuGetBindingAssets (task, directory, package.ItemSpec);
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XAGRDL1003", engine.Errors.Single ().Code);
		Assert.Contains ("version '2.0'", engine.Errors.Single ().Message);
		Assert.Contains ("Example.Binding", engine.Errors.Single ().Message);
	}

	[TestMethod]
	public void GradleDoesNotForwardPayloadProvidedByBinaryReferenceAar ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string referenceAssembly = Path.Combine (directory, "Example.Binding.dll");
		string referenceAar = Path.ChangeExtension (referenceAssembly, ".aar");
		File.WriteAllBytes (referenceAssembly, []);
		using (var archive = ZipFile.Open (referenceAar, ZipArchiveMode.Create)) {
			using var entry = archive.CreateEntry ("classes.jar").Open ();
			using var classes = new ZipArchive (entry, ZipArchiveMode.Create);
			classes.CreateEntry ("com/example/Dependency.class");
		}
		var reference = new TaskItem ("Example.Binding");
		reference.SetMetadata ("HintPath", referenceAssembly);
		reference.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.References = [reference];

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (task.AndroidLibraries ?? []);
	}

	[TestMethod]
	public void GradleDoesNotForwardPayloadProvidedByBinaryReferenceAarWithDifferentName ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string referenceAssembly = Path.Combine (directory, "reference", "dependency.dll");
		Directory.CreateDirectory (Path.GetDirectoryName (referenceAssembly) ?? throw new InvalidOperationException ("The reference assembly path has no parent directory."));
		string referenceAar = Path.ChangeExtension (referenceAssembly, ".aar");
		File.WriteAllBytes (referenceAssembly, []);
		using (var archive = ZipFile.Open (referenceAar, ZipArchiveMode.Create)) {
			using var entry = archive.CreateEntry ("classes.jar").Open ();
			using var classes = new ZipArchive (entry, ZipArchiveMode.Create);
			classes.CreateEntry ("com/example/Dependency.class");
		}
		var reference = new TaskItem ("Example.Binding");
		reference.SetMetadata ("HintPath", referenceAssembly);
		reference.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.References = [reference];

		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (task.AndroidLibraries ?? []);
	}

	[TestMethod]
	public void GradleForwardsPayloadWhenBinaryReferenceAarHasNoJavaClasses ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		string referenceAssembly = Path.Combine (directory, "dependency-1.0.dll");
		string referenceAar = Path.ChangeExtension (referenceAssembly, ".aar");
		File.WriteAllBytes (referenceAssembly, []);
		using (var archive = ZipFile.Open (referenceAar, ZipArchiveMode.Create)) {
			using (var entry = archive.CreateEntry ("classes.jar").Open ()) {
				using var classes = new ZipArchive (entry, ZipArchiveMode.Create);
			}
			archive.CreateEntry ("res/values/strings.xml");
		}
		var reference = new TaskItem ("Example.Binding");
		reference.SetMetadata ("HintPath", referenceAssembly);
		reference.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.References = [reference];

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (gradleJar, library.ItemSpec);
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
	}

	[TestMethod]
	[DataRow ("true", false)]
	[DataRow ("false", true)]
	public void GradleUsesNuGetPayloadOnlyWhenPackagePacksIt (string pack, bool expectForwardedPayload)
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		string forwardedJar = Path.Combine (directory, "forwarded.jar");
		File.WriteAllBytes (forwardedJar, []);
		var project = new TaskItem (Path.Combine (directory, "binding-project.csproj"));
		project.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ProjectReferences = [project];
		var forwarded = new TaskItem (forwardedJar);
		forwarded.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		forwarded.SetMetadata ("_AndroidGradleUpstreamBindingVersion", "1.0");
		forwarded.SetMetadata ("MSBuildSourceProjectFile", project.ItemSpec);
		task.ProjectReferenceLibraries = [forwarded];
		string nugetJar = Path.Combine (directory, "nuget.jar");
		File.WriteAllBytes (nugetJar, []);
		var packagePayload = new TaskItem (nugetJar);
		packagePayload.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		packagePayload.SetMetadata ("NuGetPackageId", "Example.Binding");
		packagePayload.SetMetadata ("Bind", "false");
		packagePayload.SetMetadata ("Pack", pack);
		task.ExistingAndroidLibraries = [packagePayload];
		var package = new TaskItem ("Example.Binding");
		package.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.PackageReferences = [package];

		Assert.IsTrue (task.RunTask ());
		if (expectForwardedPayload) {
			var library = (task.AndroidLibraries ?? []).Single ();
			Assert.AreEqual (forwardedJar, library.ItemSpec);
			Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		} else {
			Assert.IsEmpty (task.AndroidLibraries ?? []);
		}
	}

	[TestMethod]
	public void GradleReusesConcreteLocalPayloadForForwardedDependency ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		string existingJar = Path.Combine (directory, "existing.jar");
		string forwardedJar = Path.Combine (directory, "forwarded.jar");
		File.WriteAllBytes (existingJar, []);
		File.WriteAllBytes (forwardedJar, []);
		var existing = new TaskItem (existingJar);
		existing.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		existing.SetMetadata ("Bind", "true");
		existing.SetMetadata ("Pack", "false");
		task.ExistingAndroidLibraries = [existing];
		var externalBinding = new TaskItem (Path.Combine (directory, "binding.dll"));
		externalBinding.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.References = [externalBinding];
		var forwarded = new TaskItem (forwardedJar);
		forwarded.SetMetadata ("_AndroidGradleDependencyArtifact", "example:dependency:1.0");
		forwarded.SetMetadata ("MSBuildSourceProjectFile", Path.Combine (directory, "other-project.csproj"));
		task.ProjectReferenceLibraries = [forwarded];
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;

		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (existing, (task.ReplacedAndroidLibraries ?? []).Single ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (existingJar, library.ItemSpec);
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		using var cacheDocument = JsonDocument.Parse (File.ReadAllText (cache));
		Assert.AreEqual (existingJar, cacheDocument.RootElement [0].GetProperty ("Path").GetString ());
		Assert.AreEqual ("1.0", cacheDocument.RootElement [0].GetProperty ("BindingVersion").GetString ());
	}

	[TestMethod]
	public void GradleReferenceCachePreservesAllCoordinatesForSharedPayload ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		string manifest = Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName);
		File.WriteAllText (manifest, JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:first:1.0" },
				new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:second:2.0" },
				new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:third:3.0" },
			},
		}));
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;

		Assert.IsTrue (task.RunTask ());
		Assert.HasCount (1, task.AndroidLibraries ?? []);
		Assert.AreEqual ("example:first:1.0,example:second:2.0,example:third:3.0",
			(task.AndroidLibraries ?? []).Single ().GetMetadata ("_AndroidGradleDependencyArtifacts"));
		using var document = JsonDocument.Parse (File.ReadAllText (cache));
		var outputs = document.RootElement.EnumerateArray ().ToArray ();
		Assert.HasCount (3, outputs);
		Assert.AreEqual ("example:first:1.0", outputs [0].GetProperty ("Artifact").GetString ());
		Assert.AreEqual ("example:second:2.0", outputs [1].GetProperty ("Artifact").GetString ());
		Assert.AreEqual ("example:third:3.0", outputs [2].GetProperty ("Artifact").GetString ());
		Assert.AreEqual (jar, outputs [0].GetProperty ("Path").GetString ());
		Assert.AreEqual (jar, outputs [1].GetProperty ("Path").GetString ());
		Assert.AreEqual (jar, outputs [2].GetProperty ("Path").GetString ());
	}

	[TestMethod]
	public void GradleReferenceCacheUsesFinalBindingStateForSharedPayload ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = jar, kind = "jar", origin = "dependency", bind = false, javaArtifact = "example:first:1.0" },
				new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:second:2.0" },
			},
		}));
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;

		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual ("true", (task.AndroidLibraries ?? []).Single ().GetMetadata ("Bind"));
		using var cacheDocument = JsonDocument.Parse (File.ReadAllText (cache));
		var outputs = cacheDocument.RootElement.EnumerateArray ().ToArray ();
		Assert.HasCount (2, outputs);
		Assert.AreEqual ("1.0", outputs [0].GetProperty ("BindingVersion").GetString ());
		Assert.AreEqual ("2.0", outputs [1].GetProperty ("BindingVersion").GetString ());
	}

	[TestMethod]
	public void GradleAarReferenceCopiesUseDistinctArtifactNames ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string firstAar = Path.Combine (directory, "first", "dependency.aar");
		string secondAar = Path.Combine (directory, "second", "dependency.aar");
		Directory.CreateDirectory (Path.GetDirectoryName (firstAar) ?? throw new InvalidOperationException ("The first AAR path has no parent directory."));
		Directory.CreateDirectory (Path.GetDirectoryName (secondAar) ?? throw new InvalidOperationException ("The second AAR path has no parent directory."));
		using (ZipFile.Open (firstAar, ZipArchiveMode.Create)) { }
		using (ZipFile.Open (secondAar, ZipArchiveMode.Create)) { }
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = firstAar, kind = "aar", origin = "dependency", bind = false, javaArtifact = "example:first:1.0" },
				new { path = secondAar, kind = "aar", origin = "dependency", bind = false, javaArtifact = "example:second:1.0" },
			},
		}));
		task.ReferenceOutputDirectory = Path.Combine (directory, "bin");
		task.ReferenceCacheFile = Path.Combine (directory, "gradle.references.json");

		Assert.IsTrue (task.RunTask ());
		var copies = (task.ReferenceOutputs ?? []).Select (item => item.ItemSpec)
			.Where (path => path.StartsWith (task.ReferenceOutputDirectory, StringComparison.Ordinal))
			.ToArray ();
		Assert.HasCount (2, copies);
		Assert.AreEqual (2, copies.Distinct (StringComparer.Ordinal).Count ());
		Assert.AreEqual (2, copies.Select (Path.GetFileName).Distinct (StringComparer.Ordinal).Count ());
	}

	[TestMethod]
	public void GradleReferenceOutputsEscapeLiteralPercentSequences ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string aar = Path.Combine (directory, "dependency%20artifact.aar");
		string referenceOutputDirectory = Path.Combine (directory, "bin");
		using (ZipFile.Open (aar, ZipArchiveMode.Create)) { }
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = aar, kind = "aar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0" },
			},
		}));
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;
		task.ReferenceOutputDirectory = referenceOutputDirectory;

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (aar, library.ItemSpec);
		string escapedAar = aar.Replace ("%", "%25", StringComparison.Ordinal);
		Assert.AreEqual (escapedAar, ((ITaskItem2) library).EvaluatedIncludeEscaped);
		var reader = new ResolveAndroidGradleOutputs {
			BuildEngine = task.BuildEngine,
			TaskEnvironment = task.TaskEnvironment,
			ReferenceCacheFile = cache,
			ReadReferenceCache = true,
		};
		Assert.IsTrue (reader.RunTask ());
		Assert.IsTrue ((reader.ReferenceOutputs ?? []).Any (item => item.ItemSpec == aar &&
			((ITaskItem2) item).EvaluatedIncludeEscaped == escapedAar));
		Assert.IsTrue ((reader.ReferenceOutputs ?? []).Any (item => item.ItemSpec.StartsWith (referenceOutputDirectory, StringComparison.Ordinal) &&
			((ITaskItem2) item).EvaluatedIncludeEscaped == item.ItemSpec.Replace ("%", "%25", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void GradleRejectsConflictingBindingOwnersForSharedPayload ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		var bindingProject = new TaskItem (Path.Combine (directory, "binding-project.csproj"));
		bindingProject.SetMetadata ("JavaArtifact", "example:first:1.0");
		task.ProjectReferences = [bindingProject];
		var upstream = new TaskItem (jar);
		upstream.SetMetadata ("_AndroidGradleDependencyArtifact", "example:first:1.0");
		upstream.SetMetadata ("_AndroidGradleUpstreamBindingVersion", "1.0");
		upstream.SetMetadata ("MSBuildSourceProjectFile", bindingProject.ItemSpec);
		task.ProjectReferenceLibraries = [upstream];
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = jar, kind = "jar", origin = "dependency", bind = false, javaArtifact = "example:first:1.0" },
				new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:second:2.0" },
			},
		}));
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XAGRDL1006", engine.Errors.Single ().Code);
		Assert.AreEqual ("false", (task.AndroidLibraries ?? []).Single ().GetMetadata ("Bind"));
	}

	[TestMethod]
	public void GradleReferenceCachePreservesSupersededAarCopyPaths ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string gradleDirectory = Path.Combine (directory, "gradle");
		string outputDirectory = Path.Combine (directory, "bin");
		Directory.CreateDirectory (gradleDirectory);
		Directory.CreateDirectory (outputDirectory);
		string firstAar = Path.Combine (gradleDirectory, "dependency-1.0.aar");
		string secondAar = Path.Combine (gradleDirectory, "dependency-2.0.aar");
		using (ZipFile.Open (firstAar, ZipArchiveMode.Create)) {
		}
		using (ZipFile.Open (secondAar, ZipArchiveMode.Create)) {
		}
		string manifest = Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName);
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;
		task.ReferenceOutputDirectory = outputDirectory;
		WriteManifest (firstAar, "1.0");
		Assert.IsTrue (task.RunTask ());
		using var firstCache = JsonDocument.Parse (File.ReadAllText (cache));
		string firstCopy = firstCache.RootElement [0].GetProperty ("CopiedPath").GetString ()
			?? throw new InvalidOperationException ("The first copied AAR path was not saved.");
		File.WriteAllBytes (firstCopy, []);

		WriteManifest (secondAar, "2.0");
		Assert.IsTrue (task.RunTask ());
		Assert.IsTrue ((task.ReferenceOutputs ?? []).Any (o => o.ItemSpec == firstCopy));
		using var cacheDocument = JsonDocument.Parse (File.ReadAllText (cache));
		Assert.IsTrue (cacheDocument.RootElement.EnumerateArray ().Any (o =>
			o.GetProperty ("IsAarCopyOnly").GetBoolean () && o.GetProperty ("Path").GetString () == firstCopy));

		void WriteManifest (string path, string version)
		{
			File.WriteAllText (manifest, JsonSerializer.Serialize (new {
				schemaVersion = 1,
				outputs = new [] { new { path, kind = "aar", origin = "dependency", bind = false, javaArtifact = $"example:dependency:{version}" } },
			}));
		}
	}

	[TestMethod]
	public void GradleReferenceCacheIgnoresNullCopyOnlyPaths ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string cache = Path.Combine (directory, "gradle.references.json");
		File.WriteAllText (cache, """[{"Path":null,"Artifact":"","BindingVersion":"","IsAarCopyOnly":true}]""");
		task.ReferenceCacheFile = cache;

		Assert.IsTrue (task.RunTask ());
		Assert.IsTrue (File.Exists (cache));
	}

	[TestMethod]
	public void GradleForwardedAarPreservesResourceProcessing ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string aar = Path.Combine (directory, "dependency.aar");
		using (ZipFile.Open (aar, ZipArchiveMode.Create)) {
		}
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = aar, kind = "aar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0" } },
		}));

		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual ("false", (task.AndroidLibraries ?? []).Single ().GetMetadata ("AndroidSkipResourceProcessing"));
	}

	[TestMethod]
	public void GradleDesignTimeNoBuildDoesNotDeleteInvalidResultsOrManifest ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string results = Path.Combine (directory, ResolveAndroidGradleOutputs.ResultsFileName);
		string manifest = Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName);
		task.ValidateOnly = true;
		task.RequireValidResults = true;
		task.DesignTimeBuild = true;

		File.WriteAllText (results, """{"schemaVersion":1,"outputs":[}""");
		Assert.IsTrue (task.RunTask ());
		Assert.IsTrue (File.Exists (results));

		File.WriteAllText (results, """{"schemaVersion":1,"outputs":[]}""");
		File.WriteAllText (manifest, """{"schemaVersion":1,"outputs":[}""");
		Assert.IsTrue (task.RunTask ());
		Assert.IsTrue (File.Exists (manifest));
	}

	[TestMethod]
	public void GradleWritesAnEmptyReferenceCacheWhenThereAreNoDependencies ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName),
			"""{"schemaVersion":1,"outputs":[]}""");
		string cache = Path.Combine (directory, "gradle.references.json");
		task.ReferenceCacheFile = cache;

		Assert.IsTrue (task.RunTask ());
		Assert.IsTrue (File.Exists (cache));
		Assert.AreEqual ("[]", File.ReadAllText (cache));
		Assert.IsEmpty (task.ReferenceOutputs ?? []);
	}

	[TestMethod]
	public void GradleTargetWritesEmptyReferenceCacheWhenNoProjectsExist ()
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		string repo = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		string targets = Path.Combine (repo, "src", "Xamarin.Android.Build.Tasks", "MSBuild", "Xamarin", "Android", "Microsoft.Android.Sdk.Bindings.Gradle.targets");
		string cache = Path.Combine (directory, "obj", "gradle", "gradle.references.json");
		Directory.CreateDirectory (Path.GetDirectoryName (cache) ?? throw new InvalidOperationException ());
		string project = Path.Combine (directory, "test.proj");
		File.WriteAllText (project, $"""
			<Project>
			  <PropertyGroup>
			    <IntermediateOutputPath>$(MSBuildProjectDirectory)\obj\</IntermediateOutputPath>
			    <_AndroidGradleResolveDependencies>true</_AndroidGradleResolveDependencies>
			  </PropertyGroup>
			  <UsingTask TaskName="ResolveAndroidGradleOutputs" AssemblyFile="{typeof (ResolveAndroidGradleOutputs).Assembly.Location}" />
			  <Import Project="{targets}" />
			  <Target Name="_CalculateAndroidGradleProjectOutputPath" />
			  <Target Name="CheckReferenceCache" DependsOnTargets="_ResolveAndroidGradleOutputs">
			    <Error Condition="!Exists('$(_AndroidGradleReferenceCacheFile)')" Text="The empty Gradle reference cache must be written." />
			  </Target>
			</Project>
			""");
		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		var result = NativeAotBootstrapTestTools.Run (dotnet, ["msbuild", project, "-t:CheckReferenceCache", "-nr:false"]);
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		Assert.AreEqual ("[]", File.ReadAllText (cache));
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void GradleReferenceCacheHandlesNullPaths (bool designTimeBuild)
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string cache = Path.Combine (directory, "gradle.references.json");
		File.WriteAllText (cache, """[{"Path":null,"Artifact":"example:dependency:1.0","BindingVersion":""}]""");
		task.ReferenceCacheFile = cache;
		task.ReadReferenceCache = true;
		task.DesignTimeBuild = designTimeBuild;
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.AreEqual (designTimeBuild, task.RunTask ());
		if (designTimeBuild) {
			Assert.IsEmpty (engine.Errors);
		} else {
			Assert.AreEqual ("XAGRDL1002", engine.Errors.Single ().Code);
		}
	}

	[TestMethod]
	public void GradleNoBuildRequiresValidLocalResults ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		File.Delete (Path.Combine (directory, ResolveAndroidGradleOutputs.ResultsFileName));
		task.ValidateOnly = true;
		task.RequireValidResults = true;
		var engine = (MockBuildEngine) task.BuildEngine;

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XAGRDL1002", engine.Errors.Single ().Code);
	}

	[TestMethod]
	public void GradleReferenceBuildReadsPrebuiltAarWithoutRunningDependencyBuild ()
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		Directory.CreateDirectory (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.ResultsFileName), """{"schemaVersion":1,"outputs":[]}""");
		string repo = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		string targets = Path.Combine (repo, "src", "Xamarin.Android.Build.Tasks", "MSBuild", "Xamarin", "Android");
		string aar = Path.Combine (directory, "reused.aar");
		using (ZipFile.Open (aar, ZipArchiveMode.Create)) {
		}
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = aar, kind = "aar", origin = "dependency", bind = true, javaArtifact = "example:dependency:1.0" } },
		}));
		string library = Path.Combine (directory, "library.csproj");
		Directory.CreateDirectory (Path.Combine (directory, "app"));
		Directory.CreateDirectory (Path.Combine (directory, "middle"));
		string middle = Path.Combine (directory, "middle", "middle.csproj");
		string app = Path.Combine (directory, "app", "app.csproj");
		string forwarded = Path.Combine (directory, "forwarded.txt");
		string copiedAarLinks = Path.Combine (directory, "copied-aar-links.txt");
		string invoked = Path.Combine (directory, "gradle-invoked.txt");
		string libraryMavenRestored = Path.Combine (directory, "library-maven-restored.txt");
		string consumerMavenRestored = Path.Combine (directory, "consumer-maven-restored.txt");
		string buildOrder = Path.Combine (directory, "build-order.txt");
		string mavenAar = Path.Combine (directory, "consumer-maven.aar");
		string appGradleResults = Path.Combine (directory, "app", ResolveAndroidGradleOutputs.ResultsFileName);
		using (ZipFile.Open (mavenAar, ZipArchiveMode.Create)) {
		}
		string properties = """
			<TargetFramework>net12.0</TargetFramework>
			<SkipResolvePackageAssets>true</SkipResolvePackageAssets>
			<EnableDefaultCompileItems>false</EnableDefaultCompileItems>
			<_AndroidGradleResolveDependencies>true</_AndroidGradleResolveDependencies>
			""";
		string imports = $"""
			<UsingTask TaskName="ResolveAndroidGradleOutputs" AssemblyFile="{typeof (ResolveAndroidGradleOutputs).Assembly.Location}" />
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
			  <ItemGroup>
			    <AndroidGradleProject Include="build.gradle.kts" />
			    <AndroidLibrary Include="{aar}" Pack="false" Bind="false" />
			  </ItemGroup>
			  {imports}
			  <Target Name="_RecordBeforeBuild" BeforeTargets="BeforeBuild">
			    <WriteLinesToFile File="{buildOrder}" Lines="BeforeBuild" Overwrite="false" />
			  </Target>
			  <Target Name="_RecordPreBuildEvent" BeforeTargets="PreBuildEvent">
			    <WriteLinesToFile File="{buildOrder}" Lines="PreBuildEvent" Overwrite="false" />
			  </Target>
			  <Target Name="_TestGradleBuild" BeforeTargets="CoreCompile" DependsOnTargets="_BuildAndroidGradleProjects" />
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
			    <WriteLinesToFile File="{buildOrder}" Lines="Gradle" Overwrite="false" />
			  </Target>
			  <Target Name="_AndroidRestoreMavenLibrariesForGradle">
			    <WriteLinesToFile File="{libraryMavenRestored}" Lines="restored" />
			  </Target>
			  <Target Name="CheckAarCopy" DependsOnTargets="_BuildAndroidGradleProjects;_CategorizeAndroidLibraries">
			    <Error Condition=" '@(None->WithMetadataValue('CopyToOutputDirectory', 'PreserveNewest')->Count())' == '0' "
			        Text="The Gradle AAR must be copied next to the library for binary references." />
			    <WriteLinesToFile File="{copiedAarLinks}" Lines="@(None->'%(Link)')" Overwrite="true" />
			  </Target>
			</Project>
			""");
		File.WriteAllText (middle, $"""
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>{properties}</PropertyGroup>
			  <ItemGroup>
			    <ProjectReference Include="../library.csproj" JavaArtifact="example:dependency:1.0" />
			  </ItemGroup>
			  {imports}
			  <Target Name="_CalculateAndroidGradleProjectOutputPath" />
			  <Target Name="_TestGradleBuild" BeforeTargets="CoreCompile" DependsOnTargets="_BuildAndroidGradleProjects" />
			</Project>
			""");
		File.WriteAllText (appGradleResults, """{"schemaVersion":1,"outputs":[]}""");
		File.WriteAllText (app, $"""
			<Project Sdk="Microsoft.NET.Sdk">
			  <PropertyGroup>{properties}</PropertyGroup>
			  <ItemGroup>
			    <ProjectReference Include="../middle/middle.csproj" ReferenceOutputAssembly="$(ReferenceOutputAssembly)" BuildReference="$(BuildReference)" JavaArtifact="example:dependency:1.0" />
			    <AndroidMavenLibrary Include="example:dependency:1.0" Condition=" '$(OmitMavenProvider)' != 'true' " />
			    <AndroidGradleProject Include="build.gradle.kts" OutputPath="$(MSBuildProjectDirectory)" Condition=" '$(NoBuild)' == 'true' " />
			  </ItemGroup>
			  {imports}
			  <Target Name="_CalculateAndroidGradleProjectOutputPath" />
			  <Target Name="_MavenRestore">
			    <ItemGroup>
			      <AndroidLibrary Include="{mavenAar}" JavaArtifact="example:dependency:1.0" Pack="false" Bind="false"
			          Condition=" '$(OmitMavenProvider)' != 'true' " />
			    </ItemGroup>
			    <WriteLinesToFile File="{consumerMavenRestored}" Lines="restored" />
			  </Target>
			  <Target Name="CollectGradlePayload" DependsOnTargets="_BuildAndroidGradleProjects">
			    <WriteLinesToFile File="{forwarded}" Lines="@(AndroidLibrary->'%(Identity)|%(Bind)')" Overwrite="true" />
			  </Target>
			</Project>
			""");
		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		Run (library, "CheckAarCopy");
		Restore (middle);
		Run (middle, "Build");
		string libraryObjDirectory = Path.Combine (directory, "obj") + Path.DirectorySeparatorChar;
		string libraryReferenceCache = Directory.EnumerateFiles (directory, "gradle.references.json", SearchOption.AllDirectories)
			.Single (path => path.StartsWith (libraryObjDirectory, StringComparison.OrdinalIgnoreCase));
		using (var referenceCacheDocument = JsonDocument.Parse (File.ReadAllText (libraryReferenceCache))) {
			string? copiedAarPath = referenceCacheDocument.RootElement [0].GetProperty ("CopiedPath").GetString ();
			string copiedAarName = Path.GetFileName (copiedAarPath ?? throw new InvalidOperationException ("The copied AAR path was not saved."));
			Assert.IsTrue (copiedAarName.StartsWith ("gradle-", StringComparison.Ordinal) &&
				copiedAarName.EndsWith ("-reused.aar", StringComparison.Ordinal));
			Assert.IsTrue (File.ReadAllLines (copiedAarLinks).Contains (copiedAarName),
				"The file copied for project references must use the path recorded in the reference cache.");
		}
		File.Delete (invoked);
		File.Delete (buildOrder);
		File.Delete (libraryMavenRestored);
		File.Delete (consumerMavenRestored);
		Run (app, "CollectGradlePayload", "-p:NoBuild=true;ReferenceOutputAssembly=true");
		Assert.AreEqual ($"{mavenAar}|false", File.ReadAllText (forwarded).Trim ());
		Assert.IsFalse (File.Exists (invoked));
		Assert.IsFalse (File.Exists (libraryMavenRestored));
		Assert.IsTrue (File.Exists (consumerMavenRestored), "The consumer's own Maven inputs must be restored before dependency selection.");
		string appObj = Path.Combine (directory, "app", "obj");
		Assert.IsFalse (Directory.Exists (appObj) && Directory.EnumerateFiles (appObj, "gradle.*", SearchOption.AllDirectories).Any (),
			"NoBuild must not write new Gradle results in the consuming project.");
		Run (app, "CollectGradlePayload", "-p:BuildReference=false;ReferenceOutputAssembly=true;OmitMavenProvider=true");
		Assert.AreEqual ($"{aar}|false", File.ReadAllText (forwarded).Trim ());
		Assert.IsFalse (File.Exists (invoked), "BuildReference=false must use the saved reference outputs.");
		Run (app, "CollectGradlePayload", "-p:BuildProjectReferences=false;ReferenceOutputAssembly=true;OmitMavenProvider=true");
		Assert.AreEqual ($"{aar}|false", File.ReadAllText (forwarded).Trim ());
		Assert.IsFalse (File.Exists (invoked));
		Run (app, "CollectGradlePayload", "-p:NoBuild=true;ReferenceOutputAssembly=true;OmitMavenProvider=true;_AndroidGradleResolveDependencies=false");
		Assert.AreEqual ("", File.ReadAllText (forwarded).Trim (), "An opted-out reference must not reuse its stale Gradle cache.");
		Run (app, "CollectGradlePayload", "-p:ReferenceOutputAssembly=false");
		Assert.AreEqual ($"{mavenAar}|false", File.ReadAllText (forwarded).Trim ());
		Assert.IsFalse (File.Exists (invoked));
		File.Delete (appGradleResults);
		Assert.Contains ("XAGRDL1002", RunExpectFailure (app, "CollectGradlePayload", "-p:NoBuild=true;ReferenceOutputAssembly=false"));
		File.WriteAllText (appGradleResults, """{"schemaVersion":1,"outputs":[]}""");
		string middleDirectory = Path.Combine (directory, "middle") + Path.DirectorySeparatorChar;
		string referenceCache = Directory.EnumerateFiles (directory, "gradle.references.json", SearchOption.AllDirectories)
			.Single (path => path.StartsWith (middleDirectory, StringComparison.OrdinalIgnoreCase));
		File.Delete (referenceCache);
		Assert.Contains ("XAGRDL1002", RunExpectFailure (app, "CollectGradlePayload", "-p:NoBuild=true;ReferenceOutputAssembly=true"));
		Restore (app);
		Restore (middle);
		Restore (library);
		Run (app, "CollectGradlePayload", "-p:ReferenceOutputAssembly=true");
		Assert.AreEqual ($"{mavenAar}|false", File.ReadAllText (forwarded).Trim ());
		Assert.IsTrue (File.Exists (invoked));
		Assert.AreSequenceEqual (new [] { "BeforeBuild", "PreBuildEvent", "Gradle" }, File.ReadAllLines (buildOrder),
			"Referenced Gradle outputs must be resolved only after the referenced project's build hooks run.");

		void Run (string project, string target, params string [] properties)
		{
			var result = NativeAotBootstrapTestTools.Run (dotnet, ["msbuild", project, $"-t:{target}", "-nr:false",
				"-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288", .. properties]);
			Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		}

		void Restore (string project)
		{
			var result = NativeAotBootstrapTestTools.Run (dotnet, ["msbuild", project, "-t:Restore", "-nr:false",
				$"-p:RestoreConfigFile={Path.Combine (repo, "NuGet.config")}"]);
			Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		}

		string RunExpectFailure (string project, string target, params string [] properties)
		{
			var result = NativeAotBootstrapTestTools.Run (dotnet, ["msbuild", project, $"-t:{target}", "-nr:false",
				"-m", "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288", .. properties]);
			Assert.AreNotEqual (0, result.ExitCode, result.Output + result.Error);
			return result.Output + result.Error;
		}
	}

	[TestMethod]
	public void GradleReferenceAarCopyNamesDoNotCollide ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string firstAar = Path.Combine (directory, "first", "dependency-1.0.aar");
		string secondAar = Path.Combine (directory, "second", "dependency-1.0.aar");
		foreach (string aar in new [] { firstAar, secondAar }) {
			Directory.CreateDirectory (Path.GetDirectoryName (aar) ?? throw new InvalidOperationException ("The AAR path has no parent directory."));
			using var archive = ZipFile.Open (aar, ZipArchiveMode.Create);
			archive.CreateEntry ("classes.jar");
		}
		var first = new TaskItem (firstAar);
		first.SetMetadata ("JavaArtifact", "example.first:dependency:1.0");
		first.SetMetadata ("Bind", "false");
		first.SetMetadata ("Pack", "false");
		var second = new TaskItem (secondAar);
		second.SetMetadata ("JavaArtifact", "example.second:dependency:1.0");
		second.SetMetadata ("Bind", "false");
		second.SetMetadata ("Pack", "false");
		task.ExistingAndroidLibraries = [first, second];
		task.ReferenceOutputDirectory = Path.Combine (directory, "output");
		task.ReferenceCacheFile = Path.Combine (directory, "gradle.references.json");
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = firstAar, kind = "aar", origin = "dependency", bind = false, javaArtifact = "example.first:dependency:1.0" },
				new { path = secondAar, kind = "aar", origin = "dependency", bind = false, javaArtifact = "example.second:dependency:1.0" },
			},
		}));

		Assert.IsTrue (task.RunTask ());
		var libraries = task.AndroidLibraries ?? [];
		Assert.HasCount (2, libraries);
		Assert.AreNotEqual (
			libraries [0].GetMetadata ("_AndroidGradleReferenceOutputName"),
			libraries [1].GetMetadata ("_AndroidGradleReferenceOutputName"));
		using var cache = JsonDocument.Parse (File.ReadAllText (task.ReferenceCacheFile));
		Assert.AreNotEqual (
			Path.GetFileName (cache.RootElement [0].GetProperty ("CopiedPath").GetString ()),
			Path.GetFileName (cache.RootElement [1].GetProperty ("CopiedPath").GetString ()));
	}

	[TestMethod]
	public void GradleReferenceJarFilenameCollisionsUseIntermediateOutputDirectoryWithoutCache ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		task.Projects = [];
		task.IntermediateOutputDirectory = Path.Combine (directory, "obj", "gradle");
		task.ReferenceOutputDirectory = Path.Combine (directory, "output");
		var firstProject = new TaskItem (Path.Combine (directory, "first.csproj"));
		firstProject.SetMetadata ("JavaArtifact", "example.first:dependency:1.0");
		var secondProject = new TaskItem (Path.Combine (directory, "second.csproj"));
		secondProject.SetMetadata ("JavaArtifact", "example.second:dependency:1.0");
		task.ProjectReferences = [firstProject, secondProject];
		string firstJar = Path.Combine (directory, "first", "dependency.jar");
		string secondJar = Path.Combine (directory, "second", "dependency.jar");
		Directory.CreateDirectory (Path.GetDirectoryName (firstJar) ?? throw new InvalidOperationException ("The first JAR path has no parent directory."));
		Directory.CreateDirectory (Path.GetDirectoryName (secondJar) ?? throw new InvalidOperationException ("The second JAR path has no parent directory."));
		File.WriteAllBytes (firstJar, []);
		File.WriteAllBytes (secondJar, []);
		var firstOutput = new TaskItem (firstJar);
		firstOutput.SetMetadata ("_AndroidGradleDependencyArtifact", "example.first:dependency:1.0");
		firstOutput.SetMetadata ("MSBuildSourceProjectFile", firstProject.ItemSpec);
		var secondOutput = new TaskItem (secondJar);
		secondOutput.SetMetadata ("_AndroidGradleDependencyArtifact", "example.second:dependency:1.0");
		secondOutput.SetMetadata ("MSBuildSourceProjectFile", secondProject.ItemSpec);
		task.ProjectReferenceLibraries = [firstOutput, secondOutput];

		Assert.IsTrue (task.RunTask ());
		var libraries = task.AndroidLibraries ?? [];
		Assert.HasCount (2, libraries);
		Assert.AreNotEqual (libraries [0].ItemSpec, libraries [1].ItemSpec);
		Assert.IsTrue (libraries.Any (library => library.ItemSpec.StartsWith (task.IntermediateOutputDirectory, StringComparison.Ordinal)));
		Assert.IsFalse (libraries.Any (library => library.ItemSpec.StartsWith (task.ReferenceOutputDirectory, StringComparison.Ordinal)));
		Assert.IsTrue (libraries.All (library => File.Exists (library.ItemSpec)));
	}

	[TestMethod]
	public void GradleCleanWithoutLocalProjectsPreservesRootFiles ()
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		Directory.CreateDirectory (directory);
		string repo = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		string targets = Path.Combine (repo, "src", "Xamarin.Android.Build.Tasks", "MSBuild", "Xamarin", "Android", "Microsoft.Android.Sdk.Bindings.Gradle.targets");
		string rootInputList = Path.Combine (directory, "gradle.inputs.files");
		string referenceCache = Path.Combine (directory, "obj", "gradle", "gradle.references.json");
		Directory.CreateDirectory (Path.GetDirectoryName (referenceCache) ?? throw new InvalidOperationException ());
		File.WriteAllText (rootInputList, "user-owned root file");
		File.WriteAllText (referenceCache, "[]");
		string project = Path.Combine (directory, "test.proj");
		File.WriteAllText (project, $"""
			<Project>
			  <PropertyGroup>
			    <IntermediateOutputPath>$(MSBuildProjectDirectory)\obj\</IntermediateOutputPath>
			  </PropertyGroup>
			  <Import Project="{targets}" />
			  <Target Name="CheckClean" DependsOnTargets="_CleanAndroidGradleProjects" />
			</Project>
			""");
		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		var result = NativeAotBootstrapTestTools.Run (dotnet, ["msbuild", project, "-t:CheckClean", "-nr:false"]);
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		Assert.IsTrue (File.Exists (rootInputList), "Clean must not delete an input-list file from the project root.");
		Assert.IsFalse (File.Exists (referenceCache), "Clean must still remove the SDK-owned reference cache.");
	}

	[TestMethod]
	public void ResolveAarsKeepsBinaryReferencesAndDeduplicatesForwardedAars ()
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		Directory.CreateDirectory (directory);
		string repo = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		string targets = Path.Combine (repo, "src", "Xamarin.Android.Build.Tasks", "Microsoft.Android.Sdk", "targets", "Microsoft.Android.Sdk.AndroidLibraries.targets");
		string binaryReferenceDirectory = Path.Combine (directory, "binary-reference");
		string projectReferenceOutputDirectory = Path.Combine (directory, "project-reference-output");
		string forwardedDirectory = Path.Combine (directory, "gradle");
		Directory.CreateDirectory (binaryReferenceDirectory);
		Directory.CreateDirectory (projectReferenceOutputDirectory);
		Directory.CreateDirectory (forwardedDirectory);
		string aar = Path.Combine (binaryReferenceDirectory, "dependency.aar");
		string unrelatedAar = Path.Combine (binaryReferenceDirectory, "unrelated.aar");
		string copiedForwardedAar = Path.Combine (projectReferenceOutputDirectory, "dependency.aar");
		string supersededForwardedAar = Path.Combine (projectReferenceOutputDirectory, "dependency-1.0.aar");
		string forwardedAar = Path.Combine (directory, "gradle", "dependency.aar");
		string assembly = Path.Combine (binaryReferenceDirectory, "dependency.dll");
		string projectReferenceAssembly = Path.Combine (projectReferenceOutputDirectory, "dependency.dll");
		string forwardedAssembly = Path.Combine (forwardedDirectory, "dependency.dll");
		File.WriteAllBytes (aar, []);
		File.WriteAllBytes (unrelatedAar, []);
		File.WriteAllBytes (copiedForwardedAar, []);
		File.WriteAllBytes (supersededForwardedAar, []);
		File.WriteAllBytes (forwardedAar, []);
		File.WriteAllBytes (assembly, []);
		File.WriteAllBytes (projectReferenceAssembly, []);
		File.WriteAllBytes (forwardedAssembly, []);
		string project = Path.Combine (directory, "test.proj");
		string discoveredAars = Path.Combine (directory, "discovered-aars.txt");
		File.WriteAllText (project, $"""
			<Project>
			  <PropertyGroup>
			    <_XamarinAndroidBuildTasksAssembly>unused.dll</_XamarinAndroidBuildTasksAssembly>
			  </PropertyGroup>
			  <ItemGroup>
			    <_ReferencePath Include="{assembly}" />
			    <_ReferencePath Include="{projectReferenceAssembly}" />
			    <_ReferencePath Include="{forwardedAssembly}" />
			    <_AndroidGradleProjectReferenceOutputs Include="{forwardedAar}" Condition=" '$(ForwardedAar)' == 'true' " />
			    <_AndroidGradleProjectReferenceOutputs Include="{copiedForwardedAar}" Condition=" '$(ForwardedAar)' == 'true' " />
			    <_AndroidGradleProjectReferenceOutputs Include="{supersededForwardedAar}" Condition=" '$(ForwardedAar)' == 'true' " />
			  </ItemGroup>
			  <Import Project="{targets}" />
			  <Target Name="CheckAarDiscovery" DependsOnTargets="_ResolveAars">
			    <Error Condition=" '@(AndroidAarLibrary->Count())' != '$(ExpectedAarCount)' "
			        Text="Expected $(ExpectedAarCount) adjacent AARs, found @(AndroidAarLibrary->Count())." />
			    <WriteLinesToFile File="{discoveredAars}" Lines="@(AndroidAarLibrary)" Overwrite="true" />
			  </Target>
			</Project>
			""");
		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		Run ("false", "5");
		var discovered = File.ReadAllLines (discoveredAars);
		Assert.HasCount (5, discovered);
		Assert.IsTrue (discovered.Contains (aar));
		Assert.IsTrue (discovered.Contains (unrelatedAar));
		Assert.IsTrue (discovered.Contains (forwardedAar));
		Assert.IsTrue (discovered.Contains (copiedForwardedAar));
		Assert.IsTrue (discovered.Contains (supersededForwardedAar));
		Run ("true", "2");
		discovered = File.ReadAllLines (discoveredAars);
		Assert.HasCount (2, discovered);
		Assert.IsTrue (discovered.Contains (aar));
		Assert.IsTrue (discovered.Contains (unrelatedAar));
		Assert.IsFalse (discovered.Contains (forwardedAar));
		Assert.IsFalse (discovered.Contains (copiedForwardedAar));
		Assert.IsFalse (discovered.Contains (supersededForwardedAar));

		void Run (string forwarded, string expected)
		{
			var result = NativeAotBootstrapTestTools.Run (dotnet, ["msbuild", project, "-t:CheckAarDiscovery", "-nr:false",
				$"-p:ForwardedAar={forwarded}", $"-p:ExpectedAarCount={expected}"]);
			Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		}
	}

	[TestMethod]
	public void ResolveAarsMatchesPathsCaseSensitivelyOnUnix ()
	{
		string directory = Path.Combine (Root, "temp", TestName, Guid.NewGuid ().ToString ("N"));
		Directory.CreateDirectory (directory);
		string repo = NativeAotBootstrapTestTools.FindRepositoryRoot ();
		string targets = Path.Combine (repo, "src", "Xamarin.Android.Build.Tasks", "Microsoft.Android.Sdk", "targets", "Microsoft.Android.Sdk.AndroidLibraries.targets");
		string referenceDirectory = Path.Combine (directory, "reference");
		Directory.CreateDirectory (referenceDirectory);
		string forwardedAar = Path.Combine (referenceDirectory, "dependency.aar");
		string retainedAar = Path.Combine (referenceDirectory, "Dependency.aar");
		string assembly = Path.Combine (referenceDirectory, "dependency.dll");
		File.WriteAllBytes (forwardedAar, []);
		if (File.Exists (retainedAar)) {
			Assert.Inconclusive ("The test directory is on a case-insensitive filesystem.");
		}
		File.WriteAllBytes (retainedAar, []);
		File.WriteAllBytes (assembly, []);
		string project = Path.Combine (directory, "test.proj");
		string discoveredAars = Path.Combine (directory, "discovered-aars.txt");
		File.WriteAllText (project, $"""
			<Project>
			  <PropertyGroup>
			    <_XamarinAndroidBuildTasksAssembly>unused.dll</_XamarinAndroidBuildTasksAssembly>
			  </PropertyGroup>
			  <ItemGroup>
			    <_ReferencePath Include="{assembly}" />
			    <_AndroidGradleProjectReferenceOutputs Include="{forwardedAar}" />
			  </ItemGroup>
			  <Import Project="{targets}" />
			  <Target Name="CheckAarDiscovery" DependsOnTargets="_ResolveAars">
			    <Error Condition=" '@(AndroidAarLibrary->Count())' != '1' "
			        Text="Expected one case-distinct AAR to remain, found @(AndroidAarLibrary->Count())." />
			    <WriteLinesToFile File="{discoveredAars}" Lines="@(AndroidAarLibrary)" Overwrite="true" />
			  </Target>
			</Project>
			""");
		string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		var result = NativeAotBootstrapTestTools.Run (dotnet, ["msbuild", project, "-t:CheckAarDiscovery", "-nr:false"]);
		Assert.AreEqual (0, result.ExitCode, result.Output + result.Error);
		Assert.AreEqual (retainedAar, File.ReadAllText (discoveredAars).Trim ());
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void GradleReusesLocalLibraryWithoutCreatingDuplicateBinding (bool existingBind)
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string localJar = Path.Combine (directory, "local.jar");
		File.WriteAllBytes (localJar, []);
		var localLibrary = new TaskItem (localJar);
		localLibrary.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		localLibrary.SetMetadata ("Bind", existingBind ? "true" : "false");
		var managedBinding = new TaskItem ("Example.Binding.dll");
		managedBinding.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ExistingAndroidLibraries = [localLibrary];
		task.References = [managedBinding];

		Assert.IsTrue (task.RunTask ());
		var engine = (MockBuildEngine) task.BuildEngine;
		Assert.AreEqual ("XAGRDL1004", engine.Warnings.Single ().Code);
		Assert.AreEqual ("example:dependency:1.0", (task.VerificationDependencies ?? []).Single ().GetMetadata ("_AndroidGradleDependencyArtifact"));
		Assert.AreEqual ("false", (task.AndroidLibraries ?? []).Single ().GetMetadata ("Bind"));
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
		var activePackage = new JsonObject {
			["Example.Binding/1.0.0"] = new JsonObject {
				["type"] = "package",
				["compile"] = new JsonObject { ["lib/netstandard2.0/example.binding.dll"] = new JsonObject () },
				["runtime"] = new JsonObject { ["lib/netstandard2.0/example.binding.dll"] = new JsonObject () },
			},
		};
		var excludedPackage = new JsonObject {
			["Example.Binding/1.0.0"] = new JsonObject {
				["type"] = "package",
				["compile"] = new JsonObject { ["ref/netstandard2.0/_._"] = new JsonObject () },
			},
		};
		var runtimeOnlyPackage = new JsonObject {
			["Example.Binding/1.0.0"] = new JsonObject {
				["type"] = "package",
				["compile"] = new JsonObject { ["ref/netstandard2.0/_._"] = new JsonObject () },
				["runtime"] = new JsonObject { ["lib/netstandard2.0/example.binding.dll"] = new JsonObject () },
			},
		};
		var xmlOnlyPackage = new JsonObject {
			["Example.Binding/1.0.0"] = new JsonObject {
				["type"] = "package",
				["compile"] = new JsonObject { ["ref/netstandard2.0/example.binding.xml"] = new JsonObject () },
			},
		};
		var assets = new JsonObject {
			["libraries"] = inventory,
			["packageFolders"] = new JsonObject { [cache] = new JsonObject () },
			["targets"] = new JsonObject {
				["net12.0"] = activePackage,
				["net12.0-android37.0"] = new JsonObject (),
				["net12.0-android37.0/android-arm64"] = activePackage.DeepClone (),
				["net12.0-android37.0/android-x64"] = excludedPackage,
				["net12.0-android37.0/android-x86"] = runtimeOnlyPackage,
				["net12.0-android37.0/android-arm"] = xmlOnlyPackage,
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
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (gradleJar, library.ItemSpec);
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
		Assert.AreEqual ("XAGRDL1004", engine.Warnings.Single ().Code);

		task.RuntimeIdentifier = "android-x86";
		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual ("true", (task.AndroidLibraries ?? []).Single ().GetMetadata ("Bind"));

		var packageReference = new TaskItem ("Example.Binding");
		packageReference.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.PackageReferences = [packageReference];
		task.RuntimeIdentifier = "android-arm";
		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual ("true", (task.AndroidLibraries ?? []).Single ().GetMetadata ("Bind"));

		packageReference.SetMetadata ("ExcludeAssets", "all");
		task.RuntimeIdentifier = "android-x64";
		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (gradleJar, (task.AndroidLibraries ?? []).Single ().ItemSpec);
		Assert.IsEmpty (task.VerificationDependencies ?? []);
	}

	[TestMethod]
	public void InvalidNuGetTargetDoesNotClaimBindingOwnership ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		var package = new TaskItem ("Example.Binding");
		package.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.PackageReferences = [package];
		task.TargetFramework = "net12.0-android";
		task.ProjectAssetsFile = Path.Combine (directory, "project.assets.json");
		File.WriteAllText (task.ProjectAssetsFile, """{"libraries":{},"targets":{}}""");

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (gradleJar, library.ItemSpec);
		Assert.AreEqual ("true", library.GetMetadata ("Bind"));
		Assert.IsEmpty (((MockBuildEngine) task.BuildEngine).Warnings);
	}

	[TestMethod]
	public void NuGetRuntimeAssemblyDoesNotReplaceGradleJavaPayload ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		var package = new TaskItem ("Example.Binding");
		package.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.PackageReferences = [package];
		task.TargetFramework = "net12.0-android";
		task.ProjectAssetsFile = Path.Combine (directory, "project.assets.json");
		File.WriteAllText (task.ProjectAssetsFile, """
			{"libraries":{},"targets":{"net12.0-android":{"Example.Binding/1.0.0":{
			  "type":"package",
			  "compile":{"lib/net12.0-android/example.binding.dll":{}},
			  "runtime":{"lib/net12.0-android/example.binding.dll":{}}
			}}}}
			""");

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (gradleJar, library.ItemSpec);
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
	}

	[TestMethod]
	public void NuGetRuntimeOnlyPackageDoesNotReplaceGradleBindings ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		var package = new TaskItem ("Example.Binding");
		package.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		package.SetMetadata ("IncludeAssets", "runtime");
		task.PackageReferences = [package];
		task.TargetFramework = "net12.0-android";
		task.ProjectAssetsFile = Path.Combine (directory, "project.assets.json");
		File.WriteAllText (task.ProjectAssetsFile, """
			{"libraries":{},"targets":{"net12.0-android":{"Example.Binding/1.0.0":{
			  "type":"package",
			  "compile":{"lib/net12.0-android/example.binding.dll":{}},
			  "runtime":{"lib/net12.0-android/example.binding.dll":{}}
			}}}}
			""");

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (gradleJar, library.ItemSpec);
		Assert.AreEqual ("true", library.GetMetadata ("Bind"));
		Assert.IsEmpty (((MockBuildEngine) task.BuildEngine).Warnings);
	}

	[TestMethod]
	public void GradleRuntimePayloadRemainsWhenNuGetOnlyProvidesCompileAssets ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		string cache = Path.Combine (directory, "packages");
		var package = new TaskItem ("Example.Binding");
		package.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		package.SetMetadata ("IncludeAssets", "compile");
		task.PackageReferences = [package];
		task.TargetFramework = "net12.0-android";
		task.ProjectAssetsFile = Path.Combine (directory, "project.assets.json");
		var assets = new JsonObject {
			["libraries"] = new JsonObject {
				["Example.Binding/1.0.0"] = new JsonObject {
					["type"] = "package",
					["path"] = "example.binding/1.0.0",
					["files"] = new JsonArray ("example.binding.nuspec"),
				},
			},
			["packageFolders"] = new JsonObject { [cache] = new JsonObject () },
			["targets"] = new JsonObject {
				["net12.0-android37.0"] = new JsonObject {
					["Example.Binding/1.0.0"] = new JsonObject {
						["type"] = "package",
						["compile"] = new JsonObject { ["ref/net12.0/example.binding.dll"] = new JsonObject () },
					},
				},
			},
			["project"] = new JsonObject {
				["frameworks"] = new JsonObject {
					["net12.0-android37.0"] = new JsonObject { ["targetAlias"] = "net12.0-android" },
				},
			},
		};
		File.WriteAllText (task.ProjectAssetsFile, assets.ToJsonString ());

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (gradleJar, library.ItemSpec);
		Assert.AreEqual ("false", library.GetMetadata ("Bind"));
	}

	[TestMethod]
	public void GradleVersionValidationUsesTheActualBindingProvider ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = gradleJar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:dependency:2.0" } },
		}));
		string payloadJar = Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (payloadJar, []);
		var payload = new TaskItem (payloadJar);
		payload.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		payload.SetMetadata ("Bind", "false");
		var binding = new TaskItem ("Example.Binding.dll");
		binding.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ExistingAndroidLibraries = [payload];
		task.References = [binding];

		Assert.IsFalse (task.RunTask ());
		var error = ((MockBuildEngine) task.BuildEngine).Errors.Single ();
		Assert.AreEqual ("XAGRDL1003", error.Code);
		Assert.Contains ("1.0", error.Message);
		Assert.Contains ("Example.Binding.dll", error.Message);
	}

	[TestMethod]
	public void GradleVersionValidationRejectsOlderPayloadWhenBindingMatches ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] { new { path = gradleJar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:dependency:2.0" } },
		}));
		string payloadJar = Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (payloadJar, []);
		var payload = new TaskItem (payloadJar);
		payload.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		payload.SetMetadata ("Bind", "false");
		var binding = new TaskItem ("Example.Binding.dll");
		binding.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		task.ExistingAndroidLibraries = [payload];
		task.References = [binding];

		Assert.IsFalse (task.RunTask ());
		var error = ((MockBuildEngine) task.BuildEngine).Errors.Single ();
		Assert.AreEqual ("XAGRDL1003", error.Code);
		Assert.Contains ("1.0", error.Message);
		Assert.Contains (payloadJar, error.Message);
	}

	[TestMethod]
	public void GradleVersionValidationRejectsOlderGradlePayloadWhenBindingIsNewer ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		var binding = new TaskItem ("Example.Binding.dll");
		binding.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		task.References = [binding];

		Assert.IsFalse (task.RunTask ());
		var error = ((MockBuildEngine) task.BuildEngine).Errors.Single ();
		Assert.AreEqual ("XAGRDL1003", error.Code);
		Assert.Contains ("Example.Binding.dll", error.Message);
		Assert.Contains ("2.0", error.Message);
	}

	[TestMethod]
	public void GradleReusesPathMatchedLibraryWhenBindingProviderExists ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, gradleJar) = CreateConsumptionTask (directory);
		var localLibrary = new TaskItem (gradleJar);
		var binding = new TaskItem ("Example.Binding.dll");
		binding.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ExistingAndroidLibraries = [localLibrary];
		task.References = [binding];

		Assert.IsTrue (task.RunTask ());
		Assert.AreSame (localLibrary, (task.ReplacedAndroidLibraries ?? []).Single ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (gradleJar, library.ItemSpec);
		Assert.AreEqual ("Existing", library.GetMetadata ("_AndroidGradleDependency"));
	}

	[TestMethod]
	public void GradleBindsExistingNuGetJavaPayloadWithoutManagedBinding ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string existingJar = Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (existingJar, []);
		var existing = new TaskItem (existingJar);
		existing.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		existing.SetMetadata ("NuGetPackageId", "Example.JavaOnly");
		existing.SetMetadata ("Bind", "false");
		task.ExistingAndroidLibraries = [existing];

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual ("true", library.GetMetadata ("Bind"));
		Assert.AreEqual ("Existing", library.GetMetadata ("_AndroidGradleDependency"));
		Assert.AreEqual (existing, (task.ReplacedAndroidLibraries ?? []).Single ());
	}

	[TestMethod]
	public void GradleDoesNotTreatPackagedPayloadAsBindingOwnerWithoutCompileAssemblies ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string existingJar = Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (existingJar, []);
		var existing = new TaskItem (existingJar);
		existing.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		existing.SetMetadata ("NuGetPackageId", "Example.Binding");
		existing.SetMetadata ("Bind", "true");
		existing.SetMetadata ("Pack", "true");
		task.ExistingAndroidLibraries = [existing];
		var package = new TaskItem ("Example.Binding");
		package.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.PackageReferences = [package];
		SetNuGetBindingAssets (task, directory, package.ItemSpec, "_._");

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual ("true", library.GetMetadata ("Bind"));
		Assert.IsEmpty (((MockBuildEngine) task.BuildEngine).Warnings);
	}

	[TestMethod]
	public void GradleBindingWarningNamesTheActualBindingProvider ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string payloadJar = Path.Combine (directory, "existing.jar");
		File.WriteAllBytes (payloadJar, []);
		var payload = new TaskItem (payloadJar);
		payload.SetMetadata ("JavaArtifact", "example:dependency:2.0");
		payload.SetMetadata ("Bind", "false");
		var binding = new TaskItem ("Example.Binding.dll");
		binding.SetMetadata ("JavaArtifact", "example:dependency:1.0");
		task.ExistingAndroidLibraries = [payload];
		task.References = [binding];

		Assert.IsTrue (task.RunTask ());
		var warning = ((MockBuildEngine) task.BuildEngine).Warnings.Single ();
		Assert.AreEqual ("XAGRDL1004", warning.Code);
		Assert.Contains ("Example.Binding.dll", warning.Message);
		Assert.Contains ("1.0", warning.Message);
		Assert.IsFalse (warning.Message.Contains (payloadJar, StringComparison.Ordinal));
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
		Assert.AreEqual ("example:dependency:1.0:extra", libraries.Single (l => l.ItemSpec == classifierJar).GetMetadata ("JavaArtifact"));
		project.SetMetadata ("_AndroidGradleResolveDependencies", "false");
		Assert.IsTrue (task.RunTask ());
		Assert.IsEmpty (task.AndroidLibraries ?? []);
		Assert.IsTrue (File.Exists (manifest));

		project.SetMetadata ("_AndroidGradleResolveDependencies", "true");
		File.Delete (classifierJar);
		task.ValidateOnly = true;
		Assert.IsTrue (task.RunTask ());
		Assert.IsFalse (File.Exists (manifest), "Deleting an invalid sidecar makes the Gradle target run again.");
		var message = ((MockBuildEngine) task.BuildEngine).Messages.Single (m => m.Message?.Contains ("Ignoring invalid or stale Gradle dependency results", StringComparison.Ordinal) == true);
		Assert.AreEqual (MessageImportance.Low, message.Importance);
	}

	[TestMethod]
	public void DistinctGradleModulesWithTheSameJarNameRemainDistinct ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string first = Path.Combine (directory, "one", "shared.jar");
		string second = Path.Combine (directory, "two", "shared.jar");
		Directory.CreateDirectory (Path.GetDirectoryName (first));
		Directory.CreateDirectory (Path.GetDirectoryName (second));
		File.WriteAllBytes (first, [1]);
		File.WriteAllBytes (second, [2]);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = first, kind = "jar", origin = "dependency", bind = true, javaArtifact = "one:shared:1.0" },
				new { path = second, kind = "jar", origin = "dependency", bind = true, javaArtifact = "two:shared:1.0" },
			},
		}));

		Assert.IsTrue (task.RunTask ());
		var libraries = task.AndroidLibraries ?? [];
		Assert.HasCount (2, libraries);
		var firstLibrary = libraries.Single (l => l.GetMetadata ("JavaArtifact") == "one:shared:1.0");
		var secondLibrary = libraries.Single (l => l.GetMetadata ("JavaArtifact") == "two:shared:1.0");
		Assert.AreEqual (first, firstLibrary.ItemSpec);
		Assert.AreNotEqual (Path.GetFileName (firstLibrary.ItemSpec), Path.GetFileName (secondLibrary.ItemSpec));
		Assert.AreSequenceEqual (File.ReadAllBytes (second), File.ReadAllBytes (secondLibrary.ItemSpec));

		File.WriteAllBytes (second, [3]);
		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (secondLibrary.ItemSpec, (task.AndroidLibraries ?? []).Single (l => l.GetMetadata ("JavaArtifact") == "two:shared:1.0").ItemSpec);
		Assert.AreSequenceEqual (new byte [] { 3 }, File.ReadAllBytes (secondLibrary.ItemSpec));

		string occupiedAlias = secondLibrary.ItemSpec;
		File.WriteAllBytes (occupiedAlias, [4]);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = first, kind = "jar", origin = "dependency", bind = true, javaArtifact = "one:shared:1.0" },
				new { path = second, kind = "jar", origin = "dependency", bind = true, javaArtifact = "two:shared:1.0" },
				new { path = occupiedAlias, kind = "jar", origin = "dependency", bind = true, javaArtifact = "three:alias:1.0" },
			},
		}));
		Assert.IsTrue (task.RunTask ());
		libraries = task.AndroidLibraries ?? [];
		string disambiguated = libraries.Single (l => l.GetMetadata ("JavaArtifact") == "two:shared:1.0").ItemSpec;
		Assert.AreNotEqual (occupiedAlias, disambiguated);
		Assert.AreEqual (occupiedAlias, libraries.Single (l => l.GetMetadata ("JavaArtifact") == "three:alias:1.0").ItemSpec);
		Assert.AreSequenceEqual (new byte [] { 4 }, File.ReadAllBytes (occupiedAlias));
		Assert.AreSequenceEqual (new byte [] { 3 }, File.ReadAllBytes (disambiguated));
		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (disambiguated, (task.AndroidLibraries ?? []).Single (l => l.GetMetadata ("JavaArtifact") == "two:shared:1.0").ItemSpec);
	}

	[TestMethod]
	public void GradleJarNameCollisionWithExistingLibraryIsDisambiguated ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string existingPath = Path.Combine (directory, "local", "dependency.jar");
		Directory.CreateDirectory (Path.GetDirectoryName (existingPath));
		File.WriteAllBytes (existingPath, [1]);
		task.ExistingAndroidLibraries = [new TaskItem (existingPath)];

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreNotEqual (Path.GetFileName (existingPath), Path.GetFileName (library.ItemSpec));
		Assert.AreEqual ("example:dependency:1.0", library.GetMetadata ("JavaArtifact"));
		Assert.AreSequenceEqual (new byte [] { 1 }, File.ReadAllBytes (existingPath));
		Assert.IsTrue (File.Exists (library.ItemSpec));

		string occupiedAlias = Path.Combine (directory, "local", Path.GetFileName (library.ItemSpec));
		File.WriteAllBytes (occupiedAlias, [2]);
		task.ExistingAndroidLibraries = [new TaskItem (existingPath), new TaskItem (occupiedAlias)];
		Assert.IsTrue (task.RunTask ());
		string disambiguated = (task.AndroidLibraries ?? []).Single ().ItemSpec;
		Assert.AreNotEqual (Path.GetFileName (occupiedAlias), Path.GetFileName (disambiguated));
		Assert.AreSequenceEqual (new byte [] { 2 }, File.ReadAllBytes (occupiedAlias));
		Assert.IsTrue (task.RunTask ());
		Assert.AreEqual (disambiguated, (task.AndroidLibraries ?? []).Single ().ItemSpec, "An occupied alias must not change its suffix on a no-op rebuild.");
	}

	[TestMethod]
	public void GradleJarNameCollisionWithAarJarIsDisambiguated ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string aarPath = Path.Combine (directory, "dependency.aar");
		using (var archive = ZipFile.Open (aarPath, ZipArchiveMode.Create)) {
			using var stream = archive.CreateEntry ("libs/dependency.jar").Open ();
			stream.WriteByte (1);
		}
		task.ExistingAndroidLibraries = [new TaskItem (aarPath)];

		Assert.IsTrue (task.RunTask ());
		var library = (task.AndroidLibraries ?? []).Single ();
		Assert.AreNotEqual ("dependency.jar", Path.GetFileName (library.ItemSpec));
		Assert.AreEqual ("example:dependency:1.0", library.GetMetadata ("JavaArtifact"));
	}

	[TestMethod]
	public void GradleJarNameCollisionWithAndroidJavaLibraryIsDisambiguated ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, _) = CreateConsumptionTask (directory);
		string existing = Path.Combine (directory, "local", "dependency.jar");
		Directory.CreateDirectory (Path.GetDirectoryName (existing));
		File.WriteAllBytes (existing, [1]);
		task.ExistingJavaLibraries = [new TaskItem (existing)];

		Assert.IsTrue (task.RunTask ());
		Assert.AreNotEqual ("dependency.jar", Path.GetFileName ((task.AndroidLibraries ?? []).Single ().ItemSpec));
	}

	[TestMethod]
	public void GradleKeepsJarAndAarForTheSameCoordinate ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		string aar = Path.Combine (directory, "dependency.aar");
		using (ZipFile.Open (aar, ZipArchiveMode.Create)) {
		}
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = jar, kind = "jar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0" },
				new { path = aar, kind = "aar", origin = "dependency", bind = false, javaArtifact = "example:dependency:1.0" },
			},
		}));

		Assert.IsTrue (task.RunTask ());
		Assert.AreSequenceEqual (new [] { aar, jar }, (task.AndroidLibraries ?? []).Select (l => l.ItemSpec).Order ().ToArray ());
	}

	[TestMethod]
	public void LibraryWithBoundAndUnboundGradleApiArtifactsReportsError ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var (task, _, jar) = CreateConsumptionTask (directory);
		string bound = Path.Combine (directory, "bound.jar");
		File.WriteAllBytes (bound, []);
		File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
			schemaVersion = 1,
			outputs = new [] {
				new { path = bound, kind = "jar", origin = "dependency", bind = false, javaArtifact = "example:bound:1.0" },
				new { path = jar, kind = "jar", origin = "dependency", bind = true, javaArtifact = "example:dependency:1.0" },
			},
		}));
		string combinedJar = Path.Combine (directory, "combined.jar");
		File.WriteAllBytes (combinedJar, []);
		var combined = new TaskItem (combinedJar);
		combined.SetMetadata ("JavaArtifact", "example:bound:1.0;example:dependency:1.0");
		var binding = new TaskItem ("Example.Binding.dll");
		binding.SetMetadata ("JavaArtifact", "example:bound:1.0");
		task.ExistingAndroidLibraries = [combined];
		task.References = [binding];

		Assert.IsFalse (task.RunTask ());
		Assert.AreEqual ("XAGRDL1007", ((MockBuildEngine) task.BuildEngine).Errors.Single ().Code);
	}

	[TestMethod]
	public void GradleResultsMergeDependenciesAcrossProjects ()
	{
		string directory = Path.Combine (Root, "temp", TestName);
		var projects = new List<ITaskItem> ();
		foreach (var (name, version, bind) in new [] { ("first", "1.0", false), ("second", "2.0", true) }) {
			string output = Path.Combine (directory, name);
			Directory.CreateDirectory (output);
			string jar = Path.Combine (output, $"{name}.jar");
			File.WriteAllBytes (jar, []);
			File.WriteAllText (Path.Combine (output, ResolveAndroidGradleOutputs.ResultsFileName), """{"schemaVersion":1,"outputs":[]}""");
			File.WriteAllText (Path.Combine (output, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
				schemaVersion = 1,
				outputs = new [] { new { path = jar, kind = "jar", origin = "dependency", bind, javaArtifact = $"example:dependency:{version}" } },
			}));
			var project = new TaskItem (Path.Combine (name, "build.gradle.kts"));
			project.SetMetadata ("OutputPath", output);
			project.SetMetadata ("_AndroidGradleResolveDependencies", "true");
			projects.Add (project);
		}
		var task = new ResolveAndroidGradleOutputs {
			BuildEngine = new MockBuildEngine (Console.Out, [], [], []),
			TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ()),
			Projects = projects.ToArray (),
		};

		Assert.IsTrue (task.RunTask ());
		var dependency = (task.AndroidLibraries ?? []).Single ();
		Assert.AreEqual (Path.Combine (directory, "second", "second.jar"), dependency.ItemSpec);
		Assert.AreEqual ("example:dependency:2.0", dependency.GetMetadata ("JavaArtifact"));
		Assert.AreEqual ("true", dependency.GetMetadata ("Bind"));
	}

	[TestMethod]
	public void InvalidGradleDependencyManifestReportsDetailsAndIsSuppressedAtDesignTime ()
	{
		foreach (bool designTime in new [] { false, true }) {
			string directory = Path.Combine (Root, "temp", TestName, designTime ? "design-time" : "build");
			var (task, _, _) = CreateConsumptionTask (directory);
			File.WriteAllText (Path.Combine (directory, ResolveAndroidGradleOutputs.DependenciesFileName), JsonSerializer.Serialize (new {
				schemaVersion = 1,
				outputs = new [] { new { origin = "dependency", path = Path.Combine (directory, "missing.jar"), kind = "jar", bind = true, javaArtifact = "example:dependency:1.0" } },
			}));
			task.DesignTimeBuild = designTime;

			Assert.AreEqual (designTime, task.RunTask ());
			var engine = (MockBuildEngine) task.BuildEngine;
			if (designTime) {
				Assert.IsEmpty (engine.Errors);
			} else {
				Assert.AreEqual ("XAGRDL1002", engine.Errors.Single ().Code);
				Assert.Contains ("outputs[0] references missing artifact", engine.Errors.Single ().Message);
			}
		}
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

	static void SetNuGetBindingAssets (ResolveAndroidGradleOutputs task, string directory, string packageName,
			string compileAsset = "lib/net12.0/binding.dll")
	{
		task.TargetFramework = "net12.0-android";
		task.ProjectAssetsFile = Path.Combine (directory, "project.assets.json");
		File.WriteAllText (task.ProjectAssetsFile, "{\"libraries\":{},\"targets\":{\"net12.0-android\":{\"" +
			packageName + "/1.0.0\":{\"type\":\"package\",\"compile\":{\"" + compileAsset + "\":{}}}}}}");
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
	[DataRow (false, "parent:lib:assembleDemoRelease", "parent:lib:netAndroidBuild")]
	[DataRow (true, ":parent:lib:assembleDemoRelease", ":parent:lib:netAndroidBuild")]
	public void DependencyExportRunsInTheRequestedModuleAndClearsStaleManifest (bool staleManifest, string gradleTask, string expectedTask)
	{
		string directory = Path.Combine (Root, "temp", "GradleExport", Guid.NewGuid ().ToString ("N"), staleManifest ? "stale" : "fresh");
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
			GradleTask = gradleTask,
			InitScript = Path.Combine (directory, "init.gradle.kts"),
			ResolveDependencies = true,
		};
		Assert.IsFalse (task.RunTask ());
		Assert.IsFalse (File.Exists (manifest));
		string arguments = File.ReadAllText (invocation).TrimStart ('"', ' ');
		Assert.StartsWith (expectedTask, arguments);
		Assert.Contains ($"-PnetAndroidAssembleTask={gradleTask}", arguments);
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
		Assert.IsTrue (inputs.Any (input => input?.EndsWith ("/project.rsp", StringComparison.Ordinal) == true), result.Output);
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
			project.SetMetadata ("ResolveDependencies", "true");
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
