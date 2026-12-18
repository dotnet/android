#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Xamarin.ProjectTools;

namespace Microsoft.Android.TrimmingTests;

[TestClass]
[TestCategory ("UsesDevice")]
public class JavaCallableWrapperTests : TrimmingTestBase
{
	// A peer reachable only through [Export] methods called from Java is kept.
	[TestMethod]
	[CombinatorialData]
	public void ExportOnlyPeerIsCallableFromJavaWithoutWarnings ([TrimmingConfigurations] TrimmingConfiguration configuration)
	{
		var app = BuildAndRun ("Cases/ExportOnlyPeer.cs", configuration);
		AssertTrimmingExpectations (app);
	}

	// [JavascriptInterface] reaches the Java callable wrapper as @JavascriptInterface.
	[TestMethod]
	[CombinatorialData]
	public void JavascriptInterfaceAnnotationIsGeneratedWithoutWarnings ([TrimmingConfigurations] TrimmingConfiguration configuration)
	{
		var app = BuildAndRun ("Cases/JavascriptInterfaceAnnotation.cs", configuration);
		AssertTrimmingExpectations (app);
	}

	// Java callable wrapper signatures use the Java name given by [Service (Name = ...)].
	[TestMethod]
	[CombinatorialData]
	public void NamedComponentIsUsedInSignaturesWithoutWarnings ([TrimmingConfigurations] TrimmingConfiguration configuration)
	{
		var app = BuildAndRun ("Cases/NamedComponentInSignature.cs", configuration);
		AssertTrimmingExpectations (app);
	}

	// [Export (Throws = ...)] reaches the generated Java constructor and method.
	[TestMethod]
	[CombinatorialData]
	public void ExportThrowsIsGeneratedWithoutWarnings ([TrimmingConfigurations] TrimmingConfiguration configuration)
	{
		var app = BuildAndRun ("Cases/ExportThrows/ExportThrows.cs", configuration);
		AssertTrimmingExpectations (app);
	}

	// Java peers with non-ASCII names keep their names and are activated from Java.
	[TestMethod]
	[CombinatorialData]
	public void UnicodeJavaNamesAreActivatedWithoutWarnings ([TrimmingConfigurations] TrimmingConfiguration configuration)
	{
		var app = BuildAndRun ("Cases/UnicodeJavaNames.cs", configuration);
		AssertTrimmingExpectations (app);
	}

	// A Java peer whose constructors and type map proxy were trimmed doesn't keep its Java callable wrapper either. Partial
	// trimming keeps the app assembly whole, so the peer stays activatable there; other cases cover activation from Java.
	[TestMethod]
	[DataRow (TrimmingConfiguration.CoreClrFullTrimming)]
	[DataRow (TrimmingConfiguration.NativeAot)]
	public void OrphanedJavaCallableWrapperIsRemovedWithoutWarnings (TrimmingConfiguration configuration)
	{
		var app = BuildAndRun ("Cases/OrphanedJavaCallableWrapper.cs", configuration);
		AssertTrimmingExpectations (app);
	}

	[TestMethod]
	public void OrphanedJavaCallableWrapperIsRemovedWithNativeAotRuntimeRemapping ()
	{
		var app = BuildAndRun ("Cases/OrphanedJavaCallableWrapper.cs", TrimmingConfiguration.NativeAot,
			androidR8ObfuscationMode: "runtime-remapping", androidLinkTool: "r8", applicationIdSuffix: ".runtimeremapping");
		AssertTrimmingExpectations (app);
		AssertOrphanedJavaPeerRemovedFromDex (app);
	}

	[TestMethod]
	public void OrphanedJavaCallableWrapperIsRemovedWithCoreClrRuntimeRemapping ()
	{
		var app = BuildAndRun ("Cases/OrphanedJavaCallableWrapper.cs", TrimmingConfiguration.CoreClrFullTrimming,
			androidR8ObfuscationMode: "runtime-remapping", androidLinkTool: "r8", applicationIdSuffix: ".runtimeremapping");
		AssertTrimmingExpectations (app);
		AssertOrphanedJavaPeerRemovedFromDex (app);
	}

	static void AssertOrphanedJavaPeerRemovedFromDex (TrimmedApp app)
	{
		const string originalClassName = "net.dot.trimmingtests.OrphanPeer";
		string originalDescriptor = $"L{originalClassName.Replace ('.', '/')};";
		string artifactDirectory = Path.GetFullPath (Path.Combine (app.IntermediateDirectory, "..", "..", ".."));
		string mappingFile = Directory.GetFiles (artifactDirectory, "mapping.txt", SearchOption.AllDirectories).Single ();
		string? mappedClassName = GetMappedClassName (mappingFile, originalClassName);
		string mappedDescriptor = $"L{(mappedClassName ?? originalClassName).Replace ('.', '/')};";
		var dexDirectory = Path.Combine (app.IntermediateDirectory, "android", "bin");
		var dexFiles = Directory.GetFiles (dexDirectory, "classes*.dex");
		Assert.IsNotEmpty (dexFiles, "R8 should produce DEX files.");
		var descriptors = new HashSet<string> (dexFiles.SelectMany (DexUtils.GetClassDescriptors), StringComparer.Ordinal);

		Assert.DoesNotContain (originalDescriptor, descriptors, "The original Java name should not remain in DEX.");
		Assert.DoesNotContain (mappedDescriptor, descriptors, "The mapped Java name should not remain in DEX.");
	}

	static string? GetMappedClassName (string mappingFile, string originalClassName)
	{
		foreach (string line in File.ReadLines (mappingFile)) {
			if (!line.EndsWith (":", StringComparison.Ordinal)) {
				continue;
			}
			int separator = line.IndexOf (" -> ", StringComparison.Ordinal);
			if (separator >= 0 && string.Equals (line [..separator], originalClassName, StringComparison.Ordinal)) {
				return line [(separator + 4)..^1];
			}
		}
		return null;
	}
}
