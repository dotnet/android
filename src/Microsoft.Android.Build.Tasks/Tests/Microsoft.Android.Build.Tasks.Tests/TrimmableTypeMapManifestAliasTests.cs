using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

using Microsoft.Android.Sdk.TrimmableTypeMap;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Build.Tests;

[TestClass]
[DoNotParallelize]
public class TrimmableTypeMapManifestAliasTests
{
	const string GeneratedActivityName = "crc64deadbeefcafebabe.UnnamedActivity";

	[TestMethod]
	[DataRow ("${applicationId}.UnnamedAlias", "my.app.UnnamedAlias")]
	[DataRow (".legacy-alias", ".legacy-alias")]
	[DataRow ("my.app.legacy-alias", "my.app.legacy-alias")]
	[DataRow ("${applicationId}.legacy-alias", "my.app.legacy-alias")]
	[DataRow ("${applicationId}.\u00a2Alias", "my.app.\u00a2Alias")]
	[DataRow ("${applicationId}.for", "my.app.for")]
	public void ActivityAliasKeepsNameWhileRootingAndRewritingTarget (string aliasName, string expectedAliasName)
	{
		var peer = new JavaPeerInfo {
			JavaName = "crc64deadbeefcafebabe/UnnamedActivity",
			CompatJniName = "myapp/UnnamedActivity",
			ManagedTypeName = "MyApp.UnnamedActivity",
			ManagedTypeNamespace = "MyApp",
			ManagedTypeShortName = "UnnamedActivity",
			AssemblyName = "MyApp",
		};
		var peers = new List<JavaPeerInfo> { peer };
		var manifest = XDocument.Parse ($$"""
			<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="${applicationId}">
			  <application>
			    <activity-alias android:name="{{aliasName}}" android:targetActivity="${targetPackage}.UnnamedActivity" />
			  </application>
			</manifest>
			""");

		var manifestForRooting = new XDocument (manifest);
		ManifestGenerator.ResolvePackageName (manifestForRooting.Root, "my.app");
		ManifestGenerator.ApplyPlaceholders (manifestForRooting, ["targetPackage=myapp"], "my.app");
		var typeMapGenerator = new TrimmableTypeMapGenerator (new TrimmableTypeMapTestLogger ());
		typeMapGenerator.RootManifestReferencedTypes (peers, manifestForRooting);
		Assert.IsTrue (peer.IsUnconditional, "The activity-alias target must root its Java peer.");
		Assert.IsTrue (typeMapGenerator.ValidateJavaNames (peers, manifest: manifestForRooting),
			"An alias name is an arbitrary component identifier, not a Java type.");

		var manifestGenerator = new ManifestGenerator {
			PackageName = "my.app",
			MinSdkVersion = "24",
			TargetSdkVersion = "35",
			RuntimeProviderJavaName = "mono.MonoRuntimeProvider",
			ManifestPlaceholders = ["targetPackage=myapp"],
		};
		var (document, _) = manifestGenerator.Generate (manifest, peers, new AssemblyManifestInfo ());
		var alias = document.Descendants ("activity-alias").Single ();
		XNamespace android = "http://schemas.android.com/apk/res/android";
		Assert.AreEqual (expectedAliasName, (string) alias.Attribute (android + "name"));
		Assert.AreEqual (GeneratedActivityName, (string) alias.Attribute (android + "targetActivity"));
	}

	[TestMethod]
	public void PackageNameTokenIsReplacedOnlyInGeneratedAttributes ()
	{
		var provider = new JavaPeerInfo {
			JavaName = "crc64deadbeefcafebabe/TokenProvider",
			CompatJniName = "myapp/TokenProvider",
			ManagedTypeName = "MyApp.TokenProvider",
			ManagedTypeNamespace = "MyApp",
			ManagedTypeShortName = "TokenProvider",
			AssemblyName = "MyApp",
			ComponentAttribute = new ComponentInfo {
				Kind = ComponentKind.ContentProvider,
				Properties = new Dictionary<string, object?> {
					["Authorities"] = "my.app.provider",
					["ReadPermission"] = "@PACKAGE_NAME@.permission.READ",
				},
			},
		};
		var manifest = XDocument.Parse ("""
			<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="my.app">
			  <application
			    android:description="@PACKAGE_NAME@.template.description"
			    android:permission="@PACKAGE_NAME@.permission.READ" />
			</manifest>
			""");
		var assemblyInfo = new AssemblyManifestInfo {
			ApplicationProperties = new Dictionary<string, object?> {
				["Permission"] = "@PACKAGE_NAME@.permission.READ",
			},
		};
		var manifestGenerator = new ManifestGenerator {
			PackageName = "my.app",
			MinSdkVersion = "24",
			TargetSdkVersion = "35",
			RuntimeProviderJavaName = "mono.MonoRuntimeProvider",
		};

		var (document, _) = manifestGenerator.Generate (manifest, [provider], assemblyInfo);
		XNamespace android = "http://schemas.android.com/apk/res/android";
		var application = document.Root?.Element ("application");
		Assert.IsNotNull (application);
		Assert.AreEqual ("@PACKAGE_NAME@.template.description", (string) application.Attribute (android + "description"));
		Assert.AreEqual ("my.app.permission.READ", (string) application.Attribute (android + "permission"));
		var generatedProvider = application.Element ("provider");
		Assert.IsNotNull (generatedProvider);
		Assert.AreEqual ("my.app.permission.READ", (string) generatedProvider.Attribute (android + "readPermission"));
	}

	[TestMethod]
	public void InstrumentationEmitsIntentFilters ()
	{
		var peer = new JavaPeerInfo {
			JavaName = "myapp/TestInstrumentation",
			CompatJniName = "myapp/TestInstrumentation",
			ManagedTypeName = "MyApp.TestInstrumentation",
			ManagedTypeNamespace = "MyApp",
			ManagedTypeShortName = "TestInstrumentation",
			AssemblyName = "MyApp",
			ComponentAttribute = new ComponentInfo {
				Kind = ComponentKind.Instrumentation,
				MetaData = [new MetaDataInfo { Name = "instrumentation.metadata", Value = "present" }],
				IntentFilters = [new IntentFilterInfo {
					Actions = ["my.app.INSTRUMENT"],
					Categories = ["my.app.TEST"],
					Properties = new Dictionary<string, object?> { ["Priority"] = 7 },
				}],
				ManifestProperties = [new PropertyInfo { Name = "instrumentation.property", Value = "present" }],
			},
		};
		var manifestGenerator = new ManifestGenerator {
			PackageName = "my.app",
			MinSdkVersion = "24",
			TargetSdkVersion = "35",
			RuntimeProviderJavaName = "mono.MonoRuntimeProvider",
		};

		var (document, _) = manifestGenerator.Generate (null, [peer], new AssemblyManifestInfo ());
		var instrumentation = document.Root?.Element ("instrumentation");
		Assert.IsNotNull (instrumentation);
		Assert.AreSequenceEqual (new [] { "meta-data", "intent-filter", "property" }, instrumentation.Elements ().Select (element => element.Name.LocalName).ToArray ());
		var filter = instrumentation.Element ("intent-filter");
		Assert.IsNotNull (filter);
		XNamespace android = "http://schemas.android.com/apk/res/android";
		Assert.AreEqual ("7", (string) filter.Attribute (android + "priority"));
		Assert.AreEqual ("my.app.INSTRUMENT", (string) filter.Element ("action")?.Attribute (android + "name"));
		Assert.AreEqual ("my.app.TEST", (string) filter.Element ("category")?.Attribute (android + "name"));
	}

	[TestMethod]
	public void MultipleAssemblyApplicationAttributesAreRejected ()
	{
		var manifestGenerator = new ManifestGenerator {
			PackageName = "my.app",
			MinSdkVersion = "24",
			TargetSdkVersion = "35",
			RuntimeProviderJavaName = "mono.MonoRuntimeProvider",
		};
		var manifest = XDocument.Parse ("""
			<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="my.app">
			  <application />
			</manifest>
			""");
		var assemblyInfo = new AssemblyManifestInfo {
			ApplicationAttributeCount = 2,
		};

		var exception = Assert.ThrowsExactly<InvalidOperationException> (
			() => manifestGenerator.Generate (manifest, [], assemblyInfo));
		Assert.AreEqual ("There can be only one [assembly:Application] attribute defined.", exception.Message);
	}

	[TestMethod]
	[DataRow ("", "", "net.dot.android.CoreClrAppComponentFactory", "android:appComponentFactory", null)]
	[DataRow ("tools:replace=\"android:label\"", "", "net.dot.android.CoreClrAppComponentFactory", "android:label,android:appComponentFactory", null)]
	[DataRow ("android:appComponentFactory=\".Factory\"", "", "net.dot.android.CoreClrAppComponentFactory", "android:appComponentFactory", "my.app.Factory")]
	[DataRow ("", ".app.CoreComponentFactory", "net.dot.android.CoreClrAppComponentFactory", "android:appComponentFactory", "androidx.core.app.CoreComponentFactory")]
	[DataRow ("", ".app.CoreComponentFactory;.app.OtherFactory", null, null, null)]
	[DataRow ("", "${factoryClass}", "net.dot.android.CoreClrAppComponentFactory", "android:appComponentFactory", "com.lib.Factory")]
	[DataRow ("", "${applicationId}.Factory", "net.dot.android.CoreClrAppComponentFactory", "android:appComponentFactory", "my.app.Factory")]
	[DataRow ("", "${undefined}.Factory", null, null, null)]
	[DataRow ("", "overlay:.Factory", null, null, null)]
	[DataRow ("tools:replace=\"android:label\" tools:selector=\"androidx.core\"", ".app.CoreComponentFactory", "net.dot.android.CoreClrAppComponentFactory", "android:label,android:appComponentFactory", "androidx.core.app.CoreComponentFactory")]
	[DataRow ("tools:replace=\"android:label\" tools:selector=\"com.lib.one\"", ".app.CoreComponentFactory", null, "android:label", null)]
	public void AppComponentFactoryDelegatesToDeclaredFactory (string applicationAttributes, string libraryFactories, string? expectedFactory, string? expectedReplace, string? expectedDelegate)
	{
		var manifest = XDocument.Parse ($$"""
			<manifest xmlns:android="http://schemas.android.com/apk/res/android" xmlns:tools="http://schemas.android.com/tools" package="my.app">
			  <application {{applicationAttributes}} />
			</manifest>
			""");
		if (applicationAttributes.Length == 0) {
			manifest.Root?.Attribute (XNamespace.Xmlns + "tools")?.Remove ();
		}
		var directory = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
		Directory.CreateDirectory (directory);
		try {
			const string overlayPrefix = "overlay:";
			var libraryManifests = new List<string> ();
			var overlayManifests = new List<string> ();
			foreach (var entry in libraryFactories.Split (';', StringSplitOptions.RemoveEmptyEntries)) {
				bool overlay = entry.StartsWith (overlayPrefix, StringComparison.Ordinal);
				var manifests = overlay ? overlayManifests : libraryManifests;
				var path = Path.Combine (directory, $"{libraryManifests.Count + overlayManifests.Count}.xml");
				File.WriteAllText (path, $$"""
					<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="androidx.core">
					  <application android:appComponentFactory="{{(overlay ? entry.Substring (overlayPrefix.Length) : entry)}}" />
					</manifest>
					""");
				manifests.Add (path);
			}
			var manifestGenerator = new ManifestGenerator {
				PackageName = "my.app",
				MinSdkVersion = "24",
				TargetSdkVersion = "35",
				RuntimeProviderJavaName = "mono.MonoRuntimeProvider",
				AppComponentFactoryJavaName = "net.dot.android.CoreClrAppComponentFactory",
				LibraryManifestPaths = libraryManifests,
				ManifestOverlayPaths = overlayManifests,
				ManifestPlaceholders = ["factoryClass=com.lib.Factory"],
			};

			var (document, _) = manifestGenerator.Generate (manifest, [], new AssemblyManifestInfo ());
			XNamespace android = "http://schemas.android.com/apk/res/android";
			XNamespace tools = "http://schemas.android.com/tools";
			var application = document.Root?.Element ("application");
			Assert.IsNotNull (application);
			if (expectedFactory is not null) {
				Assert.AreEqual (expectedFactory, (string?) application.Attribute (android + "appComponentFactory"));
				Assert.Contains ("xmlns:tools=\"http://schemas.android.com/tools\"", document.ToString ());
			} else {
				Assert.IsNull (application.Attribute (android + "appComponentFactory"));
			}
			Assert.AreEqual (expectedReplace, (string?) application.Attribute (tools + "replace"));
			Assert.AreEqual (expectedDelegate, manifestGenerator.DelegateAppComponentFactoryJavaName);
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}

	[TestMethod]
	public void TemplateIsCompletedLikeLegacyManifestDocument ()
	{
		var activity = new JavaPeerInfo {
			JavaName = "crc64deadbeefcafebabe/MainActivity",
			CompatJniName = "myapp/MainActivity",
			ManagedTypeName = "MyApp.MainActivity",
			ManagedTypeNamespace = "MyApp",
			ManagedTypeShortName = "MainActivity",
			AssemblyName = "MyApp",
			ComponentAttribute = new ComponentInfo {
				Kind = ComponentKind.Activity,
				Properties = new Dictionary<string, object?> { ["Icon"] = "@mipmap/icon" },
			},
		};
		var manifest = XDocument.Parse ("""
			<manifest xmlns:android="http://schemas.android.com/apk/res/android" xmlns:tools="http://schemas.android.com/tools" package="com.example.my-app">
			  <uses-sdk android:minSdkVersion="24" />
			  <permission android:name="${applicationId}.permission.X" android:protectionLevel="signature" />
			  <uses-permission android:name="com.google.android.gms.permission.AD_ID" tools:node="remove" />
			  <application>
			    <activity-alias android:name=".Alias" android:targetActivity="myapp.MainActivity" />
			  </application>
			</manifest>
			""");
		var assemblyInfo = new AssemblyManifestInfo ();
		assemblyInfo.Permissions.Add (new PermissionInfo { Name = "${applicationId}.permission.X" });
		var manifestGenerator = new ManifestGenerator {
			PackageName = "com.example.my_app",
			MinSdkVersion = "24",
			TargetSdkVersion = "35",
			RuntimeProviderJavaName = "mono.MonoRuntimeProvider",
		};

		var (document, _) = manifestGenerator.Generate (manifest, [activity], assemblyInfo);
		XNamespace android = "http://schemas.android.com/apk/res/android";
		var root = document.Root;
		Assert.IsNotNull (root);
		Assert.AreEqual ("com.example.my_app", (string?) root.Attribute ("package"));
		Assert.AreEqual ("35", (string?) root.Element ("uses-sdk")?.Attribute (android + "targetSdkVersion"));
		Assert.AreEqual (1, root.Elements ("permission").Count (), "An assembly-level duplicate of a template permission must not be added.");
		Assert.AreEqual (1, root.Elements ("uses-permission").Count (), "tools:node=\"remove\" nodes must reach the manifest merger.");
		var application = root.Element ("application");
		Assert.IsNotNull (application);
		Assert.AreEqual ("@mipmap/icon", (string?) application.Attribute (android + "icon"));
		Assert.AreEqual ("true", (string?) application.Attribute (android + "allowBackup"));
		var generatedActivity = application.Element ("activity");
		Assert.IsNotNull (generatedActivity);
		Assert.AreEqual ("activity-alias", (generatedActivity.NextNode as XElement)?.Name.LocalName, "An activity-alias must follow its target activity.");
	}
}
