using System;
using Java.Interop.Tools.Maven;
using Java.Interop.Tools.Maven.Models;
using Java.Interop.Tools.Maven_Tests.Extensions;

namespace Java.Interop.Tools.Maven_Tests;

[TestClass]
public class ProjectResolverTests
{
	[TestMethod]
	public void ResolveRawProject_Success ()
	{
		var artifact = new Artifact ("bar", "foo", "1.0");
		var project = TestDataExtensions.CreateProject (artifact);
		var resolver = new DefaultProjectResolver ();

		resolver.Register (project);

		var result = resolver.Resolve (artifact);

		Assert.AreEqual (project, result);
	}

	[TestMethod]
	public void ResolveRawProject_ClassifiedArtifactUsesUnclassifiedPom ()
	{
		var artifact = new Artifact ("bar", "foo", "1.0");
		var project = TestDataExtensions.CreateProject (artifact);
		var resolver = new DefaultProjectResolver ();
		resolver.Register (project);
		if (!Artifact.TryParse ("bar:foo:1.0:extra", allowClassifier: true, out var classifiedArtifact))
			throw new InvalidOperationException ("Expected a classified artifact.");
		Assert.AreEqual (project, resolver.Resolve (classifiedArtifact));
	}

	[TestMethod]
	public void ResolveRawProject_PomNotFound ()
	{
		var resolver = new DefaultProjectResolver ();

		Assert.ThrowsExactly<InvalidOperationException> (() => resolver.Resolve (new Artifact ("bar", "foo", "1.0")));
	}

	[TestMethod]
	public void Resolve_Success ()
	{
		var artifact = new Artifact ("bar", "foo", "1.0");
		var parent_artifact = new Artifact ("bar-parent", "foo", "1.0");

		var parent_project = TestDataExtensions.CreateProject (parent_artifact);
		var project = TestDataExtensions.CreateProject (artifact, parent_project);

		var resolver = new DefaultProjectResolver ();

		resolver.Register (project);
		resolver.Register (parent_project);

		var result = ResolvedProject.FromArtifact (artifact, resolver);

		Assert.AreEqual (project, result.Raw);
		Assert.AreEqual (parent_project, result.Parent.Raw);
	}

	[TestMethod]
	public void Resolve_ParentPomNotFound ()
	{
		var artifact = new Artifact ("bar", "foo", "1.0");
		var parent_artifact = new Artifact ("bar-parent", "foo", "1.0");

		var parent_project = TestDataExtensions.CreateProject (parent_artifact);
		var project = TestDataExtensions.CreateProject (artifact, parent_project);

		var resolver = new DefaultProjectResolver ();

		// Note we are not adding the parent project to the resolver, so it will not be found
		resolver.Register (project);

		Assert.ThrowsExactly<InvalidOperationException> (() => ResolvedProject.FromArtifact (artifact, resolver));
	}

	[TestMethod]
	public void Resolve_ParentIsSelf ()
	{
		var artifact = new Artifact ("com.example", "a", "1.0");
		var project = TestDataExtensions.CreateProject (artifact, TestDataExtensions.CreateProject (artifact));

		var resolver = new DefaultProjectResolver ();
		resolver.Register (project);

		var ex = Assert.ThrowsExactly<InvalidOperationException> (() => ResolvedProject.FromArtifact (artifact, resolver));
		Assert.Contains ("cycle", ex.Message);
	}

	[TestMethod]
	public void Resolve_ParentCycle ()
	{
		var a = new Artifact ("com.example", "a", "1.0");
		var b = new Artifact ("com.example", "b", "1.0");
		var c = new Artifact ("com.example", "c", "1.0");

		var resolver = new DefaultProjectResolver ();
		resolver.Register (TestDataExtensions.CreateProject (a, TestDataExtensions.CreateProject (b)));
		resolver.Register (TestDataExtensions.CreateProject (b, TestDataExtensions.CreateProject (c)));
		resolver.Register (TestDataExtensions.CreateProject (c, TestDataExtensions.CreateProject (a)));

		var ex = Assert.ThrowsExactly<InvalidOperationException> (() => ResolvedProject.FromArtifact (a, resolver));
		Assert.Contains ("cycle", ex.Message);
	}
}
