using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Mono.Cecil;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Xamarin.Android.AssemblyStore;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests {
	[TestClass]
	[TestCategory ("Node-2")]
	public class TrimmableTypeMapBuildTests : BaseTest {

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void Build_RegisteredCompatibilityMethods_DoNotRequireJavaOverrides (AndroidRuntime runtime)
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (runtime);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			proj.PackageReferences.Add (new Package {
				Id = "Xamarin.GooglePlayServices.Ads.Lite",
				Version = "123.4.0",
			});
			proj.Sources.Add (new BuildItem.Source ("AdsListener.cs") {
				TextContent = () => """
					using Android.Gms.Ads;
					using Android.Gms.Ads.Mediation;
					using Android.Runtime;

					[Register ("example/AdsListener")]
					public class AdsListener : Java.Lang.Object, IMediationBannerListener
					{
						public void OnAdClicked (IMediationBannerAdapter adapter) { }
						public void OnAdClosed (IMediationBannerAdapter adapter) { }
						public void OnAdFailedToLoad (IMediationBannerAdapter adapter, int errorCode) { }
						public void OnAdFailedToLoad2 (IMediationBannerAdapter adapter, AdError errorCode) { }
						public void OnAdLeftApplication (IMediationBannerAdapter adapter) { }
						public void OnAdLoaded (IMediationBannerAdapter adapter) { }
						public void OnAdOpened (IMediationBannerAdapter adapter) { }
						public void Zzb (IMediationBannerAdapter adapter, string first, string second) { }
					}
					""",
			});
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", "using var listener = new AdsListener ();");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Registered compatibility methods must not require a matching Java interface member.");

			var javaDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "typemap", "java"));
			string [] wrappers = [
				Path.Combine (javaDirectory, "mono", "com", "google", "android", "gms", "ads", "mediation", "MediationBannerListenerImplementor.java"),
				Path.Combine (javaDirectory, "example", "AdsListener.java"),
			];
			foreach (var wrapper in wrappers) {
				Assert.IsTrue (File.Exists (wrapper));
				var source = File.ReadAllText (wrapper);
				Assert.Contains ("public void zza (", source, "The managed compatibility callback must still be emitted.");
				Assert.Contains ("public void zzb (", source, "The real Java interface method must still be implemented.");
				Assert.DoesNotContain ("@Override", source);
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void RetainedTypeMapRulesDriveR8 (AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject { IsRelease = true };
			proj.SetRuntime (runtime);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			proj.SetProperty (KnownProperties.AndroidLinkTool, "r8");
			proj.SetProperty ("TrimMode", "full");
			proj.SetProperty ("AndroidR8ObfuscationMode", "private-members");
			proj.SetProperty ("_AndroidEnableTypemapR8Trimming", "true");
			if (runtime == AndroidRuntime.NativeAOT) {
				proj.SetProperty ("_SkipNdkResolution", "false");
			}
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj));

			var intermediate = builder.Output.GetIntermediaryPath ("android-arm64");
			var keysFile = Path.Combine (intermediate, "typemap.keys.txt");
			var keys = File.ReadAllLines (keysFile);
			var live = keys.Single (key => key.EndsWith ("/MainActivity", StringComparison.Ordinal));
			const string dead = "mono/android/animation/Animator_AnimatorListenerImplementor";
			Assert.DoesNotContain (dead, keys);
			var configuration = Path.Combine (intermediate, "proguard", "proguard_project_references.cfg");
			Assert.AreSequenceEqual (
				keys.OrderBy (key => key, StringComparer.Ordinal).SelectMany (key => {
					var name = key.Replace ('/', '.');
					string [] rules = ["-keep class " + name, "-keep interface " + name];
					return runtime != AndroidRuntime.CoreCLR ? rules :
						[.. rules, "-if interface " + name, "-keep,allowshrinking,allowobfuscation class * implements " + name];
				}).ToArray (), File.ReadAllLines (configuration));
			var common = File.ReadAllText (Path.Combine (intermediate, "proguard", "proguard_xamarin.cfg"));
			Assert.AreEqual (runtime == AndroidRuntime.NativeAOT, common.Contains ("-dontobfuscate"));
			var members = Path.Combine (intermediate, "proguard", "proguard_typemap_members.cfg");
			if (runtime == AndroidRuntime.CoreCLR) {
				Assert.DoesNotContain ("-keepclassmembers class * {", common);
				Assert.AreSequenceEqual (
					new [] {
						"-keepclasseswithmembers,allowobfuscation interface * { public static <fields>; }",
						"-keepclassmembers,includedescriptorclasses interface * { public static <fields>; }",
						"-keepclassmembers,includedescriptorclasses class * implements mono.android.IGCUserPeer { private <methods>; }",
					}.Concat (
					keys.OrderBy (key => key, StringComparer.Ordinal).SelectMany (key => new [] {
						"-keepclassmembers,includedescriptorclasses class " + key.Replace ('/', '.') + " { public protected *; native <methods>; }",
						"-keepclassmembers,includedescriptorclasses interface " + key.Replace ('/', '.') + " { public protected *; native <methods>; }",
					})).ToArray (),
					File.ReadAllLines (members));
			} else {
				Assert.Contains ("-keepclassmembers class * {", common);
				Assert.Contains ("-keepclassmembers interface * {", common);
				Assert.IsFalse (File.Exists (members));
			}
			Assert.DoesNotContain ("-keep class mono.android.**", common);
			Assert.DoesNotContain ("-keep class net.dot.jni.**", common);
			var dex = Path.Combine (intermediate, "android", "bin", "classes.dex");
			Assert.IsTrue (DexUtils.ContainsClass ($"L{live};", dex, AndroidSdkPath), "Live class names must not be obfuscated.");
			Assert.IsFalse (DexUtils.ContainsClass ($"L{dead};", dex, AndroidSdkPath), "Dead wrappers must not be rooted by runtime package rules.");
			using (var metadata = JsonDocument.Parse (File.ReadAllText (Path.Combine (intermediate, "r8.json")))) {
				var options = metadata.RootElement.GetProperty ("options");
				Assert.IsTrue (options.GetProperty ("isShrinkingEnabled").GetBoolean ());
				Assert.AreEqual (runtime == AndroidRuntime.CoreCLR, options.GetProperty ("isObfuscationEnabled").GetBoolean ());
				Assert.AreEqual (runtime == AndroidRuntime.CoreCLR, options.GetProperty ("isOptimizationsEnabled").GetBoolean ());
			}

			Assert.IsTrue (builder.Build (proj));
			builder.Output.AssertTargetIsSkipped ("_AndroidExtractTypeMapKeys");
			builder.Output.AssertTargetIsSkipped ("_AndroidGenerateTypeMapProguardConfiguration");
			if (runtime == AndroidRuntime.CoreCLR) {
				builder.Output.AssertTargetIsSkipped ("_AndroidGenerateTypeMapMemberProguardConfiguration");
				File.Delete (members);
				Assert.IsTrue (builder.Build (proj));
				builder.Output.AssertTargetIsNotSkipped ("_AndroidGenerateTypeMapMemberProguardConfiguration");
				builder.Output.AssertTargetIsNotSkipped ("_CompileToDalvik");
				Assert.IsTrue (File.Exists (members));
			}
			File.Delete (configuration);
			Assert.IsTrue (builder.Build (proj));
			builder.Output.AssertTargetIsNotSkipped ("_AndroidGenerateTypeMapProguardConfiguration");
			Assert.IsTrue (File.Exists (configuration));
		}

		[TestMethod]
		[CombinatorialData]
		public void Build_WithTrimmableTypeMap_Succeeds (
			[ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should use the trimmable type map.");

			var intermediateDir = builder.Output.GetIntermediaryPath ("typemap");
			AssertTrimmableTypeMapOutputs (intermediateDir);
			if (!isRelease) {
				var frameworkJcw = Path.Combine (intermediateDir, "java", "android", "app", "ActivityTracker.java");
				Assert.IsTrue (File.Exists (frameworkJcw));
				var source = File.ReadAllText (frameworkJcw);
				Assert.Contains ("mono.android.Runtime.registerNatives (ActivityTracker.class)", source);
				Assert.DoesNotContain ("mono.android.TypeManager.Activate", source);
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void ApplicationMetadataIsGenerated (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			if (runtime == AndroidRuntime.NativeAOT) {
				proj.SetProperty ("_SkipNdkResolution", "false");
			}
			proj.Sources.Add (new BuildItem.Source ("MetadataApplication.cs") {
				TextContent = () => """
					using System;
					using Android.App;
					using Android.Runtime;

					[assembly: MetaData ("assembly.metadata", Value = "assembly-present")]

					namespace UnnamedProject;

					[Application]
					[MetaData ("application.value", Value = "application-present")]
					[MetaData ("application.resource", Resource = "@string/application_metadata_resource")]
					public class MetadataApplication : Application
					{
						public MetadataApplication (IntPtr handle, JniHandleOwnership transfer)
							: base (handle, transfer)
						{
						}
					}
					""",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\metadata.xml") {
				TextContent = () => """
					<?xml version="1.0" encoding="utf-8"?>
					<resources>
						<string name="application_metadata_resource">application-resource-present</string>
					</resources>
					""",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), $"{runtime} build should have succeeded.");

			var intermediate = builder.Output.GetIntermediaryPath ("android-arm64");
			var manifest = XDocument.Load (Path.Combine (intermediate, "android", "AndroidManifest.xml"));
			var application = manifest.Root?.Element ("application");
			Assert.IsNotNull (application);
			XNamespace android = "http://schemas.android.com/apk/res/android";
			Assert.IsNotNull (application.Attribute (android + "name"));

			var valueMetadata = application.Elements ("meta-data")
				.Single (element => (string) element.Attribute (android + "name") == "application.value");
			Assert.AreEqual ("application-present", (string) valueMetadata.Attribute (android + "value"));

			var resourceMetadata = application.Elements ("meta-data")
				.Single (element => (string) element.Attribute (android + "name") == "application.resource");
			Assert.AreEqual ("@string/application_metadata_resource", (string) resourceMetadata.Attribute (android + "resource"));

			var assemblyMetadata = application.Elements ("meta-data")
				.Single (element => (string) element.Attribute (android + "name") == "assembly.metadata");
			Assert.AreEqual ("assembly-present", (string) assemblyMetadata.Attribute (android + "value"));
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void TypeLevelManifestAttributeLookalikesAreIgnored (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject { IsRelease = isRelease };
			proj.SetRuntime (runtime);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			if (runtime == AndroidRuntime.NativeAOT) {
				proj.SetProperty ("_SkipNdkResolution", "false");
			}
			string [] componentAttributes = ["Activity", "Service", "BroadcastReceiver", "ContentProvider", "Application", "Instrumentation"];
			var lookalikes = string.Join ("\n", componentAttributes.Select (name => $$"""
				public sealed class {{name}}Attribute : System.Attribute, Java.Interop.IJniNameProviderAttribute
				{
					public string? Name { get; set; }
				}

				[{{name}}]
				public class Fake{{name}} : Java.Lang.Object {}

				[{{name}} (Name = "parity.FakeNamed{{name}}")]
				public class FakeNamed{{name}} : Java.Lang.Object {}
				"""));
			proj.Sources.Add (new BuildItem.Source ("LookalikeAttributes.cs") {
				TextContent = () => $$"""
					namespace UserAttributes;

					{{lookalikes}}

					public sealed class IntentFilterAttribute : System.Attribute {}
					public sealed class LayoutAttribute : System.Attribute {}
					public sealed class RegisterAttribute : System.Attribute {}
					public sealed class JniTypeSignatureAttribute : System.Attribute {}

					[Activity (Name = "parity.FakeNamedActivity")]
					[IntentFilter]
					[Layout]
					[Register]
					[JniTypeSignature]
					[Android.App.Activity (Name = "parity.RealActivity", Exported = true)]
					[Android.App.IntentFilter (new [] { "parity.REAL" })]
					public class RealActivity : Android.App.Activity {}
					""",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), $"{runtime} should ignore non-Android attribute lookalikes.");
			var intermediate = builder.Output.GetIntermediaryPath ("android-arm64");
			var manifest = XDocument.Load (Path.Combine (intermediate, "android", "AndroidManifest.xml"));
			Assert.IsFalse (manifest.Descendants ().Attributes ()
				.Any (attribute => attribute.Value.Contains ("Fake", StringComparison.Ordinal)),
				"Lookalike component attributes must not create manifest declarations.");
			XNamespace android = "http://schemas.android.com/apk/res/android";
			var activity = manifest.Descendants ("activity")
				.Single (element => (string) element.Attribute (android + "name") == "parity.RealActivity");
			Assert.IsNull (activity.Element ("layout"));
			var filter = activity.Elements ("intent-filter").Single ();
			Assert.AreEqual ("parity.REAL", (string) filter.Element ("action")?.Attribute (android + "name"));
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void ManifestAttributesAreGeneratedForTrimmableComponents (AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject { IsRelease = isRelease };
			proj.SetRuntime (runtime);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			proj.SetProperty ("TrimMode", "full");
			proj.AndroidManifest = proj.AndroidManifest.Replace (
				"<application ",
				"""<application android:taskAffinity="template.affinity" android:permission="template.permission" """);
			if (runtime == AndroidRuntime.NativeAOT) {
				proj.SetProperty ("_SkipNdkResolution", "false");
			}
			proj.Sources.Add (new BuildItem.Source ("AssemblyAliases.cs") {
				TextContent = () => """
					using System;

					namespace AssemblyAliases;

					[AttributeUsage (AttributeTargets.Assembly)]
					public sealed class ApplicationAttribute : Attribute {}

					[AttributeUsage (AttributeTargets.Assembly)]
					public sealed class InstrumentationAttribute : Attribute
					{
						public InstrumentationAttribute (string name) => Name = name;
						public string Name { get; }
					}

					[AttributeUsage (AttributeTargets.Assembly)]
					public sealed class MetaDataAttribute : Attribute
					{
						public MetaDataAttribute (string name) => Name = name;
						public string Name { get; }
						public string? Value { get; set; }
					}
					""",
			});
			proj.AndroidManifest = proj.AndroidManifest
				.Replace (
					"</application>",
					"""
					  <uses-library android:name="template.library" android:required="true" />
					</application>
					""")
				.Replace (
					"</manifest>",
					"""
					  <instrumentation android:name="assembly.instrumentation" android:targetPackage="template.target" android:roundIcon="@drawable/assembly_round" />
					</manifest>
					""");
			proj.Sources.Add (new BuildItem.Source ("ManifestParity.cs") {
				TextContent = () => """
					using System;
					using Android.App;
					using Android.App.Backup;
					using Android.Content;
					using Android.Content.PM;
					using Android.OS;
					using Android.Runtime;

					[assembly: Instrumentation (Name = "assembly.instrumentation", TargetPackage = "assembly.target", RoundIcon = "@drawable/assembly_round")]
					[assembly: Instrumentation (Name = "assembly.generated", TargetPackage = "assembly.generated.target", RoundIcon = "@drawable/assembly_round")]
					[assembly: Instrumentation (Name = "shared.instrumentation", TargetPackage = "assembly.shared.target", RoundIcon = "@drawable/assembly_round")]
					[assembly: UsesLibrary (Name = "application.library", Required = true)]
					[assembly: AssemblyAliases.Application]
					[assembly: AssemblyAliases.Instrumentation ("user.instrumentation")]
					[assembly: AssemblyAliases.MetaData ("user.assembly.metadata", Value = "user-metadata")]

					namespace UnnamedProject;

					public static class UserAttributes
					{
						[AttributeUsage (AttributeTargets.Class, AllowMultiple = true)]
						public sealed class PropertyAttribute : Attribute
						{
							public PropertyAttribute (string name) => Name = name;
							public string Name { get; }
							public string? Value { get; set; }
						}

						[AttributeUsage (AttributeTargets.Class, AllowMultiple = true)]
						public sealed class UsesLibraryAttribute : Attribute
						{
							public UsesLibraryAttribute (string name) => Name = name;
							public string Name { get; }
							public bool Required { get; set; }
						}

						[AttributeUsage (AttributeTargets.Class, AllowMultiple = true)]
						public sealed class GrantUriPermissionAttribute : Attribute
						{
							public string? Path { get; set; }
						}

						[AttributeUsage (AttributeTargets.Class, AllowMultiple = true)]
						public sealed class MetaDataAttribute : Attribute
						{
							public MetaDataAttribute (string name) => Name = name;
							public string Name { get; }
							public string? Value { get; set; }
						}
					}

					[Application (
						Name = "",
						Description = "@string/application_description",
						Process = "application-process",
						TaskAffinity = "",
						Permission = "",
						Banner = "@drawable/application_banner",
						Logo = "@drawable/application_logo",
						RestoreAnyVersion = true,
						Enabled = false,
						ExtractNativeLibs = false,
						UiOptions = UiOptions.SplitActionBarWhenNarrow,
						DataExtractionRules = "@xml/application_rules",
						AppCategory = ApplicationCategories.Game,
						GwpAsanMode = GwpAsan.Default,
						AllowClearUserData = true,
						BackupInForeground = true,
						FullBackupContent = true,
						HasCode = true,
						Persistent = true,
						TestOnly = true,
						BackupAgent = typeof (ParityBackupAgent),
						ManageSpaceActivity = typeof (ParityManageActivity))]
					[UsesLibrary (Name = "application.library", Required = false)]
					[UsesLibrary (Name = "template.library", Required = false)]
					[Property ("application.property", Value = "application-property")]
					[UserAttributes.Property ("user.property", Value = "user-property")]
					[UserAttributes.UsesLibrary ("user.library", Required = true)]
					[UserAttributes.MetaData ("user.application.metadata", Value = "user-metadata")]
					public class ParityApplication : Application
					{
						public ParityApplication (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) {}
					}

					[Activity (
						Exported = true,
						CanDisplayOnRemoteDevices = true,
						EnableOnBackInvokedCallback = true,
						RequireContentUriPermissionFromCaller = RequiredContentUriPermission.Read)]
					[IntentFilter (
						new [] { Intent.ActionView },
						Categories = new [] { Intent.CategoryDefault, Intent.CategoryBrowsable },
						DataSchemes = new [] { "https" },
						DataHosts = new [] { "example.com" },
						AutoVerify = true,
						RoundIcon = "@drawable/assembly_round")]
					[Property ("activity.property", Resource = "@string/activity_property")]
					public class ParityActivity : Activity {}

					[ContentProvider (
						new [] { "parity.provider" },
						ReadPermission = "@PACKAGE_NAME@.permission.READ",
						WritePermission = "@PACKAGE_NAME@.permission.WRITE")]
					[GrantUriPermission (Path = "/path")]
					[Property ("provider.property", Value = "provider-property")]
					[UserAttributes.GrantUriPermission (Path = "/user-path")]
					public class ParityProvider : ContentProvider
					{
						public override bool OnCreate () => true;
						public override Android.Database.ICursor? Query (Android.Net.Uri? uri, string[]? projection, string? selection, string[]? selectionArgs, string? sortOrder) => null;
						public override string? GetType (Android.Net.Uri? uri) => null;
						public override Android.Net.Uri? Insert (Android.Net.Uri? uri, ContentValues? values) => null;
						public override int Delete (Android.Net.Uri? uri, string? selection, string[]? selectionArgs) => 0;
						public override int Update (Android.Net.Uri? uri, ContentValues? values, string? selection, string[]? selectionArgs) => 0;
					}

					[Instrumentation (Name = "shared.instrumentation", RoundIcon = "@drawable/instrumentation_round", TargetProcesses = "parity")]
					[MetaData ("instrumentation.metadata", Value = "instrumentation-value")]
					[UserAttributes.MetaData ("user.instrumentation.metadata", Value = "user-metadata")]
					public class ParityInstrumentation : Instrumentation {}

					public class ParityManageActivity : Activity {}

					public class ParityBackupAgent : BackupAgent
					{
						public override void OnBackup (ParcelFileDescriptor oldState, BackupDataOutput data, ParcelFileDescriptor newState) {}
						public override void OnRestore (BackupDataInput data, int appVersionCode, ParcelFileDescriptor newState) {}
					}
					""",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\parity.xml") {
				TextContent = () => """
					<?xml version="1.0" encoding="utf-8"?>
					<resources>
						<string name="activity_property">activity-resource</string>
						<string name="application_description">application-description</string>
					</resources>
					""",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\drawable\\application_banner.xml") {
				TextContent = () => """
						<shape xmlns:android="http://schemas.android.com/apk/res/android" android:shape="rectangle">
							<solid android:color="#FF0000" />
						</shape>
						""",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\drawable\\application_logo.xml") {
				TextContent = () => """
						<shape xmlns:android="http://schemas.android.com/apk/res/android" android:shape="rectangle">
							<solid android:color="#00FF00" />
						</shape>
						""",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\drawable\\instrumentation_round.xml") {
				TextContent = () => """
						<shape xmlns:android="http://schemas.android.com/apk/res/android" android:shape="rectangle">
							<solid android:color="#0000FF" />
						</shape>
						""",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\drawable\\assembly_round.xml") {
				TextContent = () => """
						<shape xmlns:android="http://schemas.android.com/apk/res/android" android:shape="rectangle">
							<solid android:color="#FFFF00" />
						</shape>
						""",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\xml\\application_rules.xml") {
				TextContent = () => """
						<resources />
						""",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), $"{runtime} build should have succeeded.");

			var intermediate = builder.Output.GetIntermediaryPath ("android-arm64");
			var manifest = XDocument.Load (Path.Combine (intermediate, "android", "AndroidManifest.xml"));
			var root = manifest.Root;
			Assert.IsNotNull (root);
			var application = root.Element ("application");
			Assert.IsNotNull (application);
			XNamespace android = "http://schemas.android.com/apk/res/android";

			Assert.EndsWith (".ParityApplication", (string) application.Attribute (android + "name"));
			Assert.AreEqual ("@string/application_description", (string) application.Attribute (android + "description"));
			Assert.AreEqual ("", (string) application.Attribute (android + "permission"));
			Assert.AreEqual ("application-process", (string) application.Attribute (android + "process"));
			Assert.AreEqual ("", (string) application.Attribute (android + "taskAffinity"));
			Assert.AreEqual ("@drawable/application_banner", (string) application.Attribute (android + "banner"));
			Assert.AreEqual ("@drawable/application_logo", (string) application.Attribute (android + "logo"));
			Assert.AreEqual ("true", (string) application.Attribute (android + "restoreAnyVersion"));
			Assert.AreEqual ("false", (string) application.Attribute (android + "enabled"));
			Assert.AreEqual ("false", (string) application.Attribute (android + "extractNativeLibs"));
			Assert.AreEqual ("splitActionBarWhenNarrow", (string) application.Attribute (android + "uiOptions"));
			Assert.AreEqual ("@xml/application_rules", (string) application.Attribute (android + "dataExtractionRules"));
			Assert.AreEqual ("game", (string) application.Attribute (android + "appCategory"));
			Assert.AreEqual ("never", (string) application.Attribute (android + "gwpAsanMode"));
			Assert.AreEqual ("true", (string) application.Attribute (android + "allowClearUserData"));
			Assert.AreEqual ("true", (string) application.Attribute (android + "backupInForeground"));
			Assert.AreEqual ("true", (string) application.Attribute (android + "fullBackupContent"));
			Assert.AreEqual ("true", (string) application.Attribute (android + "hasCode"));
			Assert.AreEqual ("true", (string) application.Attribute (android + "persistent"));
			Assert.AreEqual ("true", (string) application.Attribute (android + "testOnly"));
			var usesLibrary = application.Elements ("uses-library").Single (element => (string) element.Attribute (android + "name") == "application.library");
			Assert.AreEqual ("true", (string) usesLibrary.Attribute (android + "required"));
			var templateUsesLibrary = application.Elements ("uses-library").Single (element => (string) element.Attribute (android + "name") == "template.library");
			Assert.AreEqual ("true", (string) templateUsesLibrary.Attribute (android + "required"));
			Assert.IsFalse (application.Elements ("uses-library").Any (element => (string) element.Attribute (android + "name") == "user.library"));
			Assert.AreEqual ("application-property", (string) application.Elements ("property").Single (element => (string) element.Attribute (android + "name") == "application.property").Attribute (android + "value"));
			Assert.IsFalse (application.Elements ("property").Any (element => (string) element.Attribute (android + "name") == "user.property"));
			Assert.IsFalse (application.Elements ("meta-data").Any (element => ((string) element.Attribute (android + "name")).StartsWith ("user.", StringComparison.Ordinal)));

			var activity = application.Elements ("activity").Single (element => ((string) element.Attribute (android + "name")).EndsWith (".ParityActivity", StringComparison.Ordinal));
			Assert.AreEqual ("true", (string) activity.Attribute (android + "canDisplayOnRemoteDevices"));
			Assert.AreEqual ("true", (string) activity.Attribute (android + "enableOnBackInvokedCallback"));
			Assert.AreEqual ("read", (string) activity.Attribute (android + "requireContentUriPermissionFromCaller"));
			var intentFilter = activity.Elements ("intent-filter").Single ();
			Assert.AreEqual ("true", (string) intentFilter.Attribute (android + "autoVerify"));
			Assert.AreEqual ("@drawable/assembly_round", (string) intentFilter.Attribute (android + "roundIcon"));
			Assert.AreEqual ("@string/activity_property", (string) activity.Element ("property").Attribute (android + "resource"));

			var provider = application.Elements ("provider").Single (element => ((string) element.Attribute (android + "name")).EndsWith (".ParityProvider", StringComparison.Ordinal));
			Assert.AreEqual ($"{proj.PackageName}.permission.READ", (string) provider.Attribute (android + "readPermission"));
			Assert.AreEqual ($"{proj.PackageName}.permission.WRITE", (string) provider.Attribute (android + "writePermission"));
			Assert.AreEqual ("/path", (string) provider.Element ("grant-uri-permission").Attribute (android + "path"));
			Assert.IsFalse (provider.Elements ("grant-uri-permission").Any (element => (string) element.Attribute (android + "path") == "/user-path"));
			Assert.AreEqual ("provider-property", (string) provider.Element ("property").Attribute (android + "value"));

			var instrumentation = root.Elements ("instrumentation").Single (element => (string) element.Attribute (android + "name") == "assembly.instrumentation");
			Assert.AreEqual ("template.target", (string) instrumentation.Attribute (android + "targetPackage"));
			Assert.AreEqual ("@drawable/assembly_round", (string) instrumentation.Attribute (android + "roundIcon"));

			var generatedInstrumentation = root.Elements ("instrumentation").Single (element => (string) element.Attribute (android + "name") == "assembly.generated");
			Assert.AreEqual ("assembly.generated.target", (string) generatedInstrumentation.Attribute (android + "targetPackage"));
			Assert.AreEqual ("@drawable/assembly_round", (string) generatedInstrumentation.Attribute (android + "roundIcon"));
			Assert.IsFalse (root.Elements ("instrumentation").Any (element => (string) element.Attribute (android + "name") == "user.instrumentation"));
			Assert.IsFalse (application.Elements ("meta-data").Any (element => (string) element.Attribute (android + "name") == "user.assembly.metadata"));

			var sharedInstrumentations = root.Elements ("instrumentation")
				.Where (element => (string) element.Attribute (android + "name") == "shared.instrumentation")
				.ToList ();
			Assert.AreEqual (2, sharedInstrumentations.Count);
			var assemblySharedInstrumentation = sharedInstrumentations.Single (
				element => (string) element.Attribute (android + "targetPackage") == "assembly.shared.target");
			Assert.AreEqual ("assembly.shared.target", (string) assemblySharedInstrumentation.Attribute (android + "targetPackage"));
			Assert.AreEqual ("@drawable/assembly_round", (string) assemblySharedInstrumentation.Attribute (android + "roundIcon"));
			var typeInstrumentation = sharedInstrumentations.Single (element => element.Attribute (android + "targetProcesses") is not null);
			Assert.AreEqual ("parity", (string) typeInstrumentation.Attribute (android + "targetProcesses"));
			Assert.AreEqual ("@drawable/instrumentation_round", (string) typeInstrumentation.Attribute (android + "roundIcon"));
			Assert.AreEqual ("instrumentation-value", (string) typeInstrumentation.Element ("meta-data").Attribute (android + "value"));
			Assert.IsFalse (typeInstrumentation.Elements ("meta-data").Any (element => (string) element.Attribute (android + "name") == "user.instrumentation.metadata"));

			var linkedAssembly = runtime == AndroidRuntime.NativeAOT
				? Path.Combine (intermediate, "android", "assets", "shrunk", "arm64-v8a", $"{proj.ProjectName}.dll")
				: Path.Combine (intermediate, "linked", $"{proj.ProjectName}.dll");
			Assert.IsTrue (File.Exists (linkedAssembly));
			using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly (linkedAssembly);
			Assert.IsNotNull (assembly.MainModule.GetType ("UnnamedProject.ParityBackupAgent"),
				"Type-level Application.BackupAgent should preserve the referenced type through trimming.");
			Assert.IsNotNull (assembly.MainModule.GetType ("UnnamedProject.ParityManageActivity"),
				"Type-level Application.ManageSpaceActivity should preserve the referenced type through trimming.");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void AssemblyApplicationOverridesManifestTemplate (AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject { IsRelease = isRelease };
			proj.SetRuntime (runtime);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			proj.SetProperty ("TrimMode", "full");
			proj.SetProperty (
				"AndroidManifestPlaceholders",
				$"AppClass=${{applicationId}}.AssemblyNamedApplication;InstrumentationClass=@PACKAGE_NAME@.AssemblyNamedInstrumentation");
			if (runtime == AndroidRuntime.NativeAOT) {
				proj.SetProperty ("_SkipNdkResolution", "false");
			}
			proj.AndroidManifest = proj.AndroidManifest.Replace (
				"<application ",
				"""<application android:description="@string/template_description" android:backupAgent="template.BackupAgent" android:manageSpaceActivity="template.ManageSpaceActivity" """);
			proj.Sources.Add (new BuildItem.Source ("AssemblyApplication.cs") {
				TextContent = () => $$"""
					using System;
					using Android.App;
					using Android.App.Backup;
					using Android.OS;

					[assembly: Application (
						Name = "${AppClass}",
						Description = "@string/assembly_description",
						BackupAgent = typeof (UnnamedProject.ParityBackupAgent),
						ManageSpaceActivity = typeof (UnnamedProject.ParityManageActivity))]
					[assembly: Instrumentation (Name = "${InstrumentationClass}")]

					namespace UnnamedProject;

					[Activity]
					public class ParityActivity : Activity {}

					[Android.Runtime.Register ("{{proj.PackageName}}.AssemblyNamedApplication")]
					public class AssemblyNamedApplication : Application
					{
						public AssemblyNamedApplication (IntPtr handle, Android.Runtime.JniHandleOwnership transfer) : base (handle, transfer) {}
					}

					[Android.Runtime.Register ("{{proj.PackageName}}.AssemblyNamedInstrumentation")]
					public class AssemblyNamedInstrumentation : Instrumentation {}

					public class ParityManageActivity : Activity {}

					public class ParityBackupAgent : BackupAgent
					{
						public override void OnBackup (ParcelFileDescriptor oldState, BackupDataOutput data, ParcelFileDescriptor newState) {}
						public override void OnRestore (BackupDataInput data, int appVersionCode, ParcelFileDescriptor newState) {}
					}
					""",
			});
			proj.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\values\\application.xml") {
				TextContent = () => """
					<?xml version="1.0" encoding="utf-8"?>
					<resources>
						<string name="assembly_description">assembly-description</string>
						<string name="template_description">template-description</string>
					</resources>
					""",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), $"{runtime} build should have succeeded.");

			var intermediate = builder.Output.GetIntermediaryPath ("android-arm64");
			var manifest = XDocument.Load (Path.Combine (intermediate, "android", "AndroidManifest.xml"));
			var root = manifest.Root;
			Assert.IsNotNull (root);
			var application = root.Element ("application");
			Assert.IsNotNull (application);
			XNamespace android = "http://schemas.android.com/apk/res/android";
			Assert.AreEqual ($"{proj.PackageName}.AssemblyNamedApplication", (string) application.Attribute (android + "name"));
			Assert.IsTrue (root.Elements ("instrumentation")
				.Any (element => (string) element.Attribute (android + "name") == $"{proj.PackageName}.AssemblyNamedInstrumentation"));
			Assert.AreEqual ("@string/assembly_description", (string) application.Attribute (android + "description"));
			Assert.EndsWith (".ParityBackupAgent", (string) application.Attribute (android + "backupAgent"));
			Assert.EndsWith (".ParityManageActivity", (string) application.Attribute (android + "manageSpaceActivity"));

			var linkedAssembly = runtime == AndroidRuntime.NativeAOT
				? Path.Combine (intermediate, "android", "assets", "shrunk", "arm64-v8a", $"{proj.ProjectName}.dll")
				: Path.Combine (intermediate, "linked", $"{proj.ProjectName}.dll");
			Assert.IsTrue (File.Exists (linkedAssembly));
			using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly (linkedAssembly);
			Assert.IsNotNull (assembly.MainModule.GetType ("UnnamedProject.ParityBackupAgent"),
				"Assembly-level Application.BackupAgent should preserve the referenced type through trimming.");
			Assert.IsNotNull (assembly.MainModule.GetType ("UnnamedProject.ParityManageActivity"),
				"Assembly-level Application.ManageSpaceActivity should preserve the referenced type through trimming.");
			Assert.IsNotNull (assembly.MainModule.GetType ("UnnamedProject.AssemblyNamedApplication"),
				"Assembly-level Application.Name should preserve the referenced type through trimming.");
			Assert.IsNotNull (assembly.MainModule.GetType ("UnnamedProject.AssemblyNamedInstrumentation"),
				"Assembly-level Instrumentation.Name should preserve the referenced type through trimming.");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR, "BackupAgent")]
		[DataRow (AndroidRuntime.CoreCLR, "AppCategory")]
		[DataRow (AndroidRuntime.CoreCLR, "GwpAsan")]
		[DataRow (AndroidRuntime.CoreCLR, "RequiredContentUriPermission")]
		[DataRow (AndroidRuntime.CoreCLR, "UiOptions")]
		[DataRow (AndroidRuntime.CoreCLR, "TypeApplicationConflict")]
		[DataRow (AndroidRuntime.CoreCLR, "MixedApplicationConflict")]
		[DataRow (AndroidRuntime.CoreCLR, "InstrumentationProperty")]
		[DataRow (AndroidRuntime.CoreCLR, "InstrumentationIntentFilter")]
		[DataRow (AndroidRuntime.CoreCLR, "ApplicationBaseType")]
		[DataRow (AndroidRuntime.CoreCLR, "ApplicationMetadataConflict")]
		[DataRow (AndroidRuntime.CoreCLR, "ApplicationPropertyConflict")]
		[DataRow (AndroidRuntime.CoreCLR, "PackageTokenDuplicateConflict")]
		[DataRow (AndroidRuntime.NativeAOT, "BackupAgent")]
		[DataRow (AndroidRuntime.NativeAOT, "AppCategory")]
		[DataRow (AndroidRuntime.NativeAOT, "GwpAsan")]
		[DataRow (AndroidRuntime.NativeAOT, "RequiredContentUriPermission")]
		[DataRow (AndroidRuntime.NativeAOT, "UiOptions")]
		[DataRow (AndroidRuntime.NativeAOT, "TypeApplicationConflict")]
		[DataRow (AndroidRuntime.NativeAOT, "MixedApplicationConflict")]
		[DataRow (AndroidRuntime.NativeAOT, "InstrumentationProperty")]
		[DataRow (AndroidRuntime.NativeAOT, "InstrumentationIntentFilter")]
		[DataRow (AndroidRuntime.NativeAOT, "ApplicationBaseType")]
		[DataRow (AndroidRuntime.NativeAOT, "ApplicationMetadataConflict")]
		[DataRow (AndroidRuntime.NativeAOT, "ApplicationPropertyConflict")]
		[DataRow (AndroidRuntime.NativeAOT, "PackageTokenDuplicateConflict")]
		public void InvalidManifestAttributeFails (AndroidRuntime runtime, string invalidProperty)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject { IsRelease = isRelease };
			proj.SetRuntime (runtime);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			if (runtime == AndroidRuntime.NativeAOT) {
				proj.SetProperty ("_SkipNdkResolution", "false");
			}
			var applicationAttribute = invalidProperty switch {
				"BackupAgent" => "[Application (BackupAgent = typeof (InvalidBackupAgent))]",
				"AppCategory" => "[Application (AppCategory = ApplicationCategories.Undefined)]",
				"GwpAsan" => "[Application (GwpAsanMode = (GwpAsan) 99)]",
				"UiOptions" => "[Application (UiOptions = (UiOptions) 99)]",
				"MixedApplicationConflict" => "[Application]",
				"TypeApplicationConflict" => "[Application]",
				"ApplicationBaseType" => "",
				_ => "[Application]",
			};
			var assemblyAttributes = invalidProperty switch {
				"MixedApplicationConflict" => "[assembly: Application]",
				"ApplicationMetadataConflict" => "[assembly: MetaData (\"duplicate.metadata\", Value = \"assembly\")]",
				"ApplicationPropertyConflict" => "[assembly: Property (\"duplicate.property\", Value = \"assembly\")]",
				"PackageTokenDuplicateConflict" => "[assembly: MetaData (\"duplicate.package\", Value = \"@PACKAGE_NAME@\")]",
				_ => "",
			};
			var applicationChildAttributes = invalidProperty switch {
				"ApplicationMetadataConflict" => "[MetaData (\"duplicate.metadata\", Value = \"type\")]",
				"ApplicationPropertyConflict" => "[Property (\"duplicate.property\", Value = \"type\")]",
				_ => "",
			};
			var additionalApplication = invalidProperty == "TypeApplicationConflict"
				? """
					[Application]
					public class AdditionalApplication : Application {}
					"""
				: "";
			var additionalInstrumentation = invalidProperty switch {
				"InstrumentationProperty" => """
					[Instrumentation]
					[Property ("instrumentation.property", Value = "instrumentation-property")]
					public class InvalidInstrumentation : Instrumentation {}
					""",
				"InstrumentationIntentFilter" => """
					[Instrumentation]
					[IntentFilter (new [] { "parity.INSTRUMENT" })]
					public class InvalidInstrumentation : Instrumentation {}
					""",
				_ => "",
			};
			var invalidApplicationType = invalidProperty == "ApplicationBaseType"
				? """
					[Application]
					public class InvalidApplicationType : Activity {}
					"""
				: "";
			var activityAttribute = invalidProperty == "RequiredContentUriPermission"
				? "[Activity (RequireContentUriPermissionFromCaller = (RequiredContentUriPermission) 99)]"
				: "[Activity]";
			if (invalidProperty == "PackageTokenDuplicateConflict") {
				proj.AndroidManifest = proj.AndroidManifest.Replace (
					"</application>",
					"""<meta-data android:name="duplicate.package" android:value="@PACKAGE_NAME@" /></application>""");
			}
			proj.Sources.Add (new BuildItem.Source ("InvalidApplication.cs") {
				TextContent = () => $$"""
					using System;
					using Android.App;
					using Android.Content.PM;
					using Android.Runtime;

					{{assemblyAttributes}}

					namespace UnnamedProject;

					{{applicationAttribute}}
					{{applicationChildAttributes}}
					public class InvalidApplication : Application
					{
						public InvalidApplication (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) {}
					}

					{{additionalApplication}}

					{{additionalInstrumentation}}

					{{invalidApplicationType}}

					{{activityAttribute}}
					public class InvalidBackupAgent : Activity {}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), $"{runtime} build should reject {invalidProperty}.");
			var expectedError = invalidProperty switch {
				"BackupAgent" => "must be a subclass of the type Android.App.Backup.BackupAgent",
				"AppCategory" => "Unsupported ApplicationCategories value 'Undefined'",
				"TypeApplicationConflict" => "There can be only one type with an [Application] attribute",
				"MixedApplicationConflict" => "Application cannot have both a type with an [Application] attribute and an [assembly:Application] attribute.",
				"InstrumentationProperty" => "unexpected element <property> found in <manifest><instrumentation>",
				"InstrumentationIntentFilter" => "unexpected element <intent-filter> found in <manifest><instrumentation>",
				"ApplicationBaseType" => "[Application] can only be used on subclasses of Application.",
				"ApplicationMetadataConflict" => "Element meta-data#duplicate.metadata",
				"ApplicationPropertyConflict" => "Element property#duplicate.property",
				"PackageTokenDuplicateConflict" => "Element meta-data#duplicate.package",
				_ => $"Unsupported {invalidProperty} value '99'",
			};
			Assert.IsTrue (builder.LastBuildOutput.ContainsText (expectedError), $"Build output should contain '{expectedError}'.");
			if (invalidProperty == "InstrumentationIntentFilter") {
				var intermediate = builder.Output.GetIntermediaryPath ("android-arm64");
				var manifest = XDocument.Load (Path.Combine (intermediate, "android", "AndroidManifest.xml"));
				var filter = manifest.Root?.Element ("instrumentation")?.Element ("intent-filter");
				Assert.IsNotNull (filter);
				XNamespace android = "http://schemas.android.com/apk/res/android";
				Assert.AreEqual ("parity.INSTRUMENT", (string) filter.Element ("action")?.Attribute (android + "name"));
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void Build_TrimmableTypeMap_WithCollectionExport_Succeeds ([CombinatorialValues (false, true)] bool isRelease)
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				Sources = {
					new BuildItem.Source ("CollectionExport.cs") {
						TextContent = () => """
							using System.Collections;
							using Java.Interop;

							public class CollectionExport : Java.Lang.Object
							{
								[Export ("makeList")]
								public IList MakeList () => new ArrayList { "alpha" };
							}
							""",
					},
				},
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", "using var peer = new CollectionExport ();");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build with an IList export should have succeeded.");

			var intermediateDir = builder.Output.GetIntermediaryPath ("typemap");
			AssertTrimmableTypeMapOutputs (intermediateDir);
		}

		static IEnumerable<TestDataRow<(AndroidRuntime runtime, bool separateAssemblies, string componentSource, string componentSimpleName)>> ComponentNameSignatureCases ()
		{
			var components = new (string Attribute, string Source) [] {
				("Activity", """
					[Activity (Name = "example.components.NamedComponent", Exported = false)]
					public class NamedComponent : Activity { }
					"""),
				("Service", """
					[Service (Name = "example.components.NamedComponent", Exported = false)]
					public class NamedComponent : Service
					{
						public override IBinder? OnBind (Intent? intent) => null;
					}
					"""),
				("BroadcastReceiver", """
					[BroadcastReceiver (Name = "example.components.NamedComponent", Exported = false)]
					public class NamedComponent : BroadcastReceiver
					{
						public override void OnReceive (Context? context, Intent? intent) { }
					}
					"""),
				("ContentProvider", """
					[ContentProvider (["example.components.provider"], Name = "example.components.NamedComponent", Exported = false)]
					public class NamedComponent : ContentProvider
					{
						public override bool OnCreate () => true;
						public override ICursor? Query (Android.Net.Uri uri, string[]? projection, string? selection, string[]? selectionArgs, string? sortOrder) => null;
						public override string? GetType (Android.Net.Uri uri) => null;
						public override Android.Net.Uri? Insert (Android.Net.Uri uri, ContentValues? values) => null;
						public override int Delete (Android.Net.Uri uri, string? selection, string[]? selectionArgs) => 0;
						public override int Update (Android.Net.Uri uri, ContentValues? values, string? selection, string[]? selectionArgs) => 0;
					}
					"""),
				("Application", """
					[Application (Name = "example.components.NamedComponent")]
					public class NamedComponent : Application
					{
						public NamedComponent (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) { }
					}
					"""),
				("Instrumentation", """
					[Instrumentation (Name = "example.components.NamedComponent", TargetPackage = "${applicationId}")]
					public class NamedComponent : Instrumentation
					{
						public NamedComponent (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) { }
					}
					"""),
			};
			foreach (var component in components) {
				foreach (var runtime in new [] { AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT }) {
					foreach (bool separateAssemblies in new [] { false, true }) {
						foreach (string componentSimpleName in new [] { "NamedComponent", "Outer$NamedComponent", "Outer$for" }) {
							// Run fewer NativeAOT cases to reduce CI time.
							if (runtime == AndroidRuntime.NativeAOT && componentSimpleName != (separateAssemblies ? "Outer$for" : "NamedComponent")) {
								continue;
							}
							yield return new ((runtime, separateAssemblies, component.Source, componentSimpleName)) {
								DisplayName = $"Build_ComponentNameIsUsedInSignatures({component.Attribute},{runtime},{separateAssemblies},{componentSimpleName})",
							};
						}
					}
				}
			}
		}

		[TestMethod]
		[DynamicData (nameof (ComponentNameSignatureCases))]
		public void Build_ComponentNameIsUsedInSignatures (AndroidRuntime runtime, bool separateAssemblies, string componentSource, string componentSimpleName)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}
			string componentJavaName = $"example.components.{componentSimpleName}";
			var component = new BuildItem.Source ("NamedComponent.cs") {
				TextContent = () => """
					using System;
					using Android.App;
					using Android.Content;
					using Android.Database;
					using Android.OS;
					using Android.Runtime;

					namespace Example.Components;

					""" + Environment.NewLine + componentSource.Replace ("example.components.NamedComponent", componentJavaName),
			};
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				Sources = {
					new BuildItem.Source ("ComponentBinder.cs") {
						TextContent = () => """
							using Android.OS;
							using Android.Runtime;
							using Example.Components;
							using Java.Interop;

							namespace Example.Services;

							[Register ("example/components/ComponentBinder")]
							public class ComponentBinder : Binder
							{
								public ComponentBinder (NamedComponent? component) { }
								public ComponentBinder (NamedComponent[] components) { }

								[Export ("echo")]
								public NamedComponent? Echo (NamedComponent? component) => component;

								[Export ("echoArray")]
								public NamedComponent[] EchoArray (NamedComponent[] components) => components;

								[Export ("echoConfig")]
								public Android.Graphics.Bitmap.Config? EchoConfig (Android.Graphics.Bitmap.Config? config) => config;

								[ExportField ("component")]
								public NamedComponent? CreateComponent () => null;
							}
							""",
					},
				},
			};
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
				Example.Components.NamedComponent? component = null;
				Example.Components.NamedComponent[] components = [];
				using var binder = new Example.Services.ComponentBinder (component);
				using var arrayBinder = new Example.Services.ComponentBinder (components);
				System.GC.KeepAlive (binder.Echo (component));
				System.GC.KeepAlive (arrayBinder.EchoArray (components));
				System.GC.KeepAlive (binder.EchoConfig (null));
				System.GC.KeepAlive (binder.CreateComponent ());
				""");
			var testRoot = Path.Combine ("temp", TestName);
			if (separateAssemblies) {
				var library = new XamarinAndroidLibraryProject {
					ProjectName = "NamedComponents",
					IsRelease = true,
					Sources = { component },
				};
				library.SetRuntime (runtime);
				using var libraryBuilder = CreateDllBuilder (Path.Combine (testRoot, library.ProjectName), cleanupAfterSuccessfulBuild: false);
				Assert.IsTrue (libraryBuilder.Build (library), "The named component library must build.");
				proj.References.Add (new BuildItem.ProjectReference (
					$"..\\{library.ProjectName}\\{library.ProjectName}.csproj", library.ProjectName, library.ProjectGuid));
			} else {
				proj.Sources.Add (component);
			}

			using var builder = CreateApkBuilder (Path.Combine (testRoot, proj.ProjectName));
			Assert.IsTrue (builder.Build (proj), "Explicit component names must compile in constructor and export signatures.");
			builder.Output.AssertTargetIsNotSkipped ("_CompileJava");
			var javaDirectory = builder.Output.GetIntermediaryPath (Path.Combine (
				"typemap", runtime == AndroidRuntime.CoreCLR ? "linked-java" : "java", "example", "components"));
			string componentJava = File.ReadAllText (Path.Combine (javaDirectory, componentSimpleName + ".java"));
			Assert.Contains ($"public class {componentSimpleName}", componentJava);
			string binderJava = File.ReadAllText (Path.Combine (javaDirectory, "ComponentBinder.java"));
			Assert.Contains ($"public ComponentBinder ({componentJavaName} p0)", binderJava);
			Assert.Contains ($"public ComponentBinder ({componentJavaName}[] p0)", binderJava);
			Assert.Contains ($"public {componentJavaName} echo ({componentJavaName} p0)", binderJava);
			Assert.Contains ($"public {componentJavaName}[] echoArray ({componentJavaName}[] p0)", binderJava);
			Assert.Contains ($"public {componentJavaName} component = CreateComponent ();", binderJava);
			Assert.Contains ("public android.graphics.Bitmap.Config echoConfig (android.graphics.Bitmap.Config p0)", binderJava);
			var dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			const string binderName = "Lexample/components/ComponentBinder;";
			string componentName = $"Lexample/components/{componentSimpleName};";
			Assert.IsTrue (DexUtils.ContainsClass (componentName, dexFile, AndroidSdkPath), "The named component must be packaged.");
			foreach (var (method, signature) in new [] {
				("<init>", $"({componentName})V"),
				("<init>", $"([{componentName})V"),
				("echo", $"({componentName}){componentName}"),
				("echoArray", $"([{componentName})[{componentName}"),
				("echoConfig", "(Landroid/graphics/Bitmap$Config;)Landroid/graphics/Bitmap$Config;"),
			}) {
				Assert.IsTrue (DexUtils.ContainsClassWithMethod (binderName, method, signature, dexFile, AndroidSdkPath),
					$"The packaged binder must contain {method}{signature}.");
			}
		}

		[TestMethod]
		public void Build_TrimmableTypeMap_UsesMonoAndroidImplementationMetadata ()
		{
			var proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty (KnownProperties.RuntimeIdentifiers, "android-arm64;android-x64");
			var directoryBuildTargets = proj.Imports.Single (import => import.Project () == "Directory.Build.targets");
			directoryBuildTargets.TextContent = () => """
				<Project>
				  <Target Name="_AddRidSpecificTypeMapImplementation"
				      Condition=" '$(_ComputeFilesToPublishForRuntimeIdentifiers)' == 'true' and '$(RuntimeIdentifier)' != '' "
				      AfterTargets="ResolveReferences">
				    <ItemGroup>
				      <_MonoAndroidRuntimePack Include="@(RuntimeCopyLocalItems)" Condition=" '%(Filename)' == 'Mono.Android' " />
				    </ItemGroup>
				    <PropertyGroup>
				      <_RidSpecificTypeMapImplementation>$(IntermediateOutputPath)rid-specific\$(RuntimeIdentifier)\RidSpecific.dll</_RidSpecificTypeMapImplementation>
				    </PropertyGroup>
				    <MakeDir Directories="$([System.IO.Path]::GetDirectoryName('$(_RidSpecificTypeMapImplementation)'))" />
				    <Copy SourceFiles="@(_MonoAndroidRuntimePack)" DestinationFiles="$(_RidSpecificTypeMapImplementation)" />
				    <ItemGroup>
				      <ReferenceCopyLocalPaths Include="$(_RidSpecificTypeMapImplementation)" />
				    </ItemGroup>
				  </Target>
				  <Target Name="_AssertTrimmableTypeMapMonoAndroidImplementation"
				      AfterTargets="_GenerateTrimmableTypeMapInputs">
				    <ItemGroup>
				      <_MonoAndroidImplementation
				          Include="@(_AndroidTrimmableTypeMapExtraFrameworkAssembly)"
				          Condition=" '%(Filename)' == 'Mono.Android' and $([System.String]::Copy('%(FullPath)').Contains('runtimes')) " />
				    </ItemGroup>
				    <Error
				        Condition=" '@(_MonoAndroidImplementation->Count())' == '0' "
				        Text="The trimmable typemap did not select the Mono.Android implementation assembly." />
				  </Target>
				</Project>
				""";

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Restore (proj), "Restore should have succeeded.");
			builder.AutomaticNuGetRestore = false;
			Assert.IsTrue (
				builder.Build (proj, doNotCleanupOnUpdate: true, parameters: ["RuntimeIdentifiers=android-arm64"], saveProject: false),
				"Single-RID build should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_AssertTrimmableTypeMapMonoAndroidImplementation");

			var frameworkImplementations = builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "framework-implementation-assemblies.txt"));
			var referenceImplementations = builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "reference-implementation-assemblies.txt"));
			Assert.IsTrue (File.Exists (frameworkImplementations));
			Assert.IsTrue (File.Exists (referenceImplementations));
			var referenceImplementationPaths = File.ReadAllLines (referenceImplementations);
			Assert.IsTrue (referenceImplementationPaths.Any (path => path.Contains ("android-arm64", StringComparison.OrdinalIgnoreCase)),
				"The trimmable typemap should resolve package implementations for android-arm64.");
			Assert.IsFalse (referenceImplementationPaths.Any (path => path.Contains ("android-x64", StringComparison.OrdinalIgnoreCase)),
				"The single-RID build should not resolve package implementations for android-x64.");

			Assert.IsTrue (
				builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false),
				"Multi-RID build should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_ResolveImplementationAssembliesForTrimmableTypeMap");
			referenceImplementationPaths = File.ReadAllLines (referenceImplementations);
			Assert.IsTrue (referenceImplementationPaths.Any (path => path.Contains ("android-x64", StringComparison.OrdinalIgnoreCase)),
				"The trimmable typemap should resolve package implementations for android-x64.");

			Assert.IsTrue (
				builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false),
				"Incremental build should have succeeded.");
			builder.Output.AssertTargetIsSkipped ("_ResolveImplementationAssembliesForTrimmableTypeMap");

			Assert.IsTrue (
				builder.Build (proj, doNotCleanupOnUpdate: true, parameters: ["RuntimeIdentifier=android-arm64"], saveProject: false),
				"Build with a global RuntimeIdentifier should have succeeded.");
			var explicitRidReferenceImplementations = builder.Output.GetIntermediaryPath (
				Path.Combine ("android-arm64", "typemap", "reference-implementation-assemblies.txt"));
			Assert.IsTrue (File.Exists (explicitRidReferenceImplementations));
			referenceImplementationPaths = File.ReadAllLines (explicitRidReferenceImplementations);
			Assert.IsTrue (referenceImplementationPaths.Any (path => path.Contains ("android-arm64", StringComparison.OrdinalIgnoreCase)),
				"The trimmable typemap should resolve package implementations for android-arm64.");
			Assert.IsFalse (referenceImplementationPaths.Any (path => path.Contains ("android-x64", StringComparison.OrdinalIgnoreCase)),
				"A global RuntimeIdentifier should override the project RID list for the typemap, matching the packaging RID set.");
			Assert.IsTrue (File.Exists (frameworkImplementations));
			Assert.IsTrue (File.Exists (referenceImplementations));
		}

		[TestMethod]
		public void BindingCallbackFormatSupportsDefaultConsumer ()
		{
			var testRoot = Path.Combine ("temp", $"{TestName}_{Guid.NewGuid ():N}");
			var binding = new XamarinAndroidBindingProject {
				ProjectName = "UcoBinding",
				Jars = {
					new AndroidItem.AndroidLibrary ("javaclasses.jar") {
						BinaryContent = () => ResourceData.JavaSourceJarTestJar,
					},
				},
			};
			binding.SetRuntime (AndroidRuntime.CoreCLR);
			binding.SetProperty ("_AndroidEnableUnmanagedCallersOnlyCallbacks", "true");
			binding.SetProperty ("ProduceReferenceAssembly", "true");
			binding.SetProperty ("ProduceReferenceAssemblyInOutDir", "true");
			var bindingDirectoryBuildTargets = binding.Imports.Single (import => import.Project () == "Directory.Build.targets");
			bindingDirectoryBuildTargets.TextContent = () => """
				<Project>
				  <PropertyGroup>
				    <TargetsForTfmSpecificContentInPackage>$(TargetsForTfmSpecificContentInPackage);_AddReferenceAssemblyToPackage</TargetsForTfmSpecificContentInPackage>
				  </PropertyGroup>
				  <Target Name="_AddReferenceAssemblyToPackage">
				    <ItemGroup>
				      <TfmSpecificPackageFile Include="$(OutputPath)ref\$(AssemblyName).dll">
				        <PackagePath>ref\$(TargetFramework)$(TargetPlatformVersion)</PackagePath>
				      </TfmSpecificPackageFile>
				    </ItemGroup>
				  </Target>
				</Project>
				""";

			using var bindingBuilder = CreateDllBuilder (Path.Combine (testRoot, binding.ProjectName));
			bindingBuilder.Target = "Pack";
			Assert.IsTrue (bindingBuilder.Build (binding), "UCO binding package should have succeeded.");
			var packageDirectory = Path.Combine (Root, bindingBuilder.ProjectDirectory, binding.OutputPath);
			var packagePath = Path.Combine (packageDirectory, $"{binding.ProjectName}.1.0.0.nupkg");
			Assert.IsTrue (File.Exists (packagePath));
			using (var package = System.IO.Compression.ZipFile.OpenRead (packagePath)) {
				Assert.IsTrue (package.Entries.Any (entry => entry.FullName.StartsWith ("ref/", StringComparison.Ordinal) && entry.Name == $"{binding.ProjectName}.dll"));
				Assert.IsTrue (package.Entries.Any (entry => entry.FullName.StartsWith ("lib/", StringComparison.Ordinal) && entry.Name == $"{binding.ProjectName}.dll"));
			}

			var trimmableApp = new XamarinAndroidApplicationProject {
				ProjectName = "TrimmableApp",
			};
			trimmableApp.SetRuntime (AndroidRuntime.CoreCLR);
			trimmableApp.SetProperty ("RestoreAdditionalProjectSources", packageDirectory);
			trimmableApp.PackageReferences.Add (new Package {
				Id = binding.ProjectName,
				Version = "1.0.0",
			});

			using (var builder = CreateApkBuilder (Path.Combine (testRoot, trimmableApp.ProjectName))) {
				Assert.IsTrue (builder.Build (trimmableApp), "Trimmable app should consume the UCO binding implementation.");
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void Build_JavaTypeOnlyIdentifierStarts_MatchManifestLimitation (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("ManifestIdentifierStarts.cs") {
				TextContent = () => """
					using Android.App;
					using Android.Runtime;

					namespace UnnamedProject;

					[Register ("com/example/\u00a2Peer")]
					[Activity]
					public class CurrencyComponent : Activity
					{
						public CurrencyComponent () { }
					}

					[Register ("com/example/\u203fPeer")]
					[Activity]
					public class ConnectorComponent : Activity
					{
						public ConnectorComponent () { }
					}

					[Register ("com/example/\U00010428Peer")]
					[Activity]
					public class SupplementaryComponent : Activity
					{
						public SupplementaryComponent () { }
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (
				builder.Build (proj),
				$"{runtime} should reject Java-only starts in manifest component names.");
			StringAssertEx.Contains ("error XA4258", builder.LastBuildOutput);
			StringAssertEx.Contains ("\u00a2Peer", builder.LastBuildOutput);
			StringAssertEx.Contains ("\u203fPeer", builder.LastBuildOutput);
			StringAssertEx.Contains ("\U00010428Peer", builder.LastBuildOutput);
			AssertNoUnicodeOutputs (builder, "\u00a2Peer");
			AssertNoUnicodeOutputs (builder, "\u203fPeer");
			AssertNoUnicodeOutputs (builder, "\U00010428Peer");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void Build_SupplementaryJavaIdentifier_MatchesRuntimeLimitation (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("SupplementaryJavaIdentifier.cs") {
				TextContent = () => """
					using Android.Runtime;

					namespace UnnamedProject;

					[Register ("com/example/\U00010428Peer\U00010400")]
					public class SupplementaryJavaIdentifier : Java.Lang.Object
					{
						public SupplementaryJavaIdentifier () { }
					}
					""",
			});
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				"System.GC.KeepAlive (new UnnamedProject.SupplementaryJavaIdentifier ());");

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), $"{runtime} should reject the unsupported supplementary Java identifier.");
			StringAssertEx.Contains ("error XA4258", builder.LastBuildOutput);
			StringAssertEx.Contains ("\U00010428Peer\U00010400", builder.LastBuildOutput);
			AssertNoUnicodeOutputs (builder, "\U00010428Peer\U00010400");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void Build_InvalidOrUnsupportedUnicodeIdentifiers_ReportDiagnosticWithoutTrimmableOutputs (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			string projectSource = """
				using Android.Runtime;

				namespace UnnamedProject;

				[Register ("com/example/1Peer")]
				public class InvalidDigitStart : Java.Lang.Object
				{
					public InvalidDigitStart () { }
				}

				[Register ("com/example/\u0301Peer")]
				public class InvalidCombiningStart : Java.Lang.Object
				{
					public InvalidCombiningStart () { }
				}

				[Register ("com/e\u0301xample/Cafe\u0301")]
				public class UnsupportedCombiningMark : Java.Lang.Object
				{
					public UnsupportedCombiningMark () { }
				}

				[Register ("com/example/A\u0cf3")]
				public class Unicode15CombiningMark : Java.Lang.Object
				{
					public Unicode15CombiningMark () { }
				}

				[Register ("com/example/\u1c89Peer")]
				public class NewerUnicodeLetter : Java.Lang.Object
				{
					public NewerUnicodeLetter () { }
				}

				[Register ("com/example/\u212bPeer")]
				public class NonNfcIdentifier : Java.Lang.Object
				{
					public NonNfcIdentifier () { }
				}
				""";
			proj.Sources.Add (new BuildItem.Source ("InvalidUnicodeIdentifiers.cs") {
				TextContent = () => projectSource,
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (
				builder.Build (proj),
				$"{runtime} should reject invalid or unsupported Java identifiers.");
			StringAssertEx.Contains ("error XA4258", builder.LastBuildOutput);
			StringAssertEx.Contains ("1Peer", builder.LastBuildOutput);
			StringAssertEx.Contains ("\u0301Peer", builder.LastBuildOutput);
			StringAssertEx.Contains ("e\u0301xample", builder.LastBuildOutput);
			StringAssertEx.Contains ("A\u0cf3", builder.LastBuildOutput);
			StringAssertEx.Contains ("\u1c89Peer", builder.LastBuildOutput);
			StringAssertEx.Contains ("\u212bPeer", builder.LastBuildOutput);
			AssertNoUnicodeOutputs (builder, "1Peer");
			AssertNoUnicodeOutputs (builder, "\u0301Peer");
			AssertNoUnicodeOutputs (builder, "Cafe\u0301");
			AssertNoUnicodeOutputs (builder, "A\u0cf3");
			AssertNoUnicodeOutputs (builder, "\u1c89Peer");
			AssertNoUnicodeOutputs (builder, "\u212bPeer");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void Build_CanonicallyEquivalentJavaNames_DoNotOverwriteOutputs (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("CanonicalJavaIdentifiers.cs") {
				TextContent = () => """
					using Android.Runtime;

					namespace UnnamedProject;

					[Register ("com/example/\u00c5Peer")]
					public class ComposedIdentifier : Java.Lang.Object
					{
						public ComposedIdentifier () { }
					}

					[Register ("com/example/\u212bPeer")]
					public class CanonicalEquivalentIdentifier : Java.Lang.Object
					{
						public CanonicalEquivalentIdentifier () { }
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), $"{runtime} should reject canonical-equivalent Java names.");
			StringAssertEx.Contains ("error XA4258", builder.LastBuildOutput);
			StringAssertEx.Contains ("\u212bPeer", builder.LastBuildOutput);
			AssertNoUnicodeOutputs (builder, "\u00c5Peer");
			AssertNoUnicodeOutputs (builder, "\u212bPeer");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR, "parameters", "XA4205")]
		[DataRow (AndroidRuntime.NativeAOT, "parameters", "XA4205")]
		[DataRow (AndroidRuntime.CoreCLR, "void", "XA4208")]
		[DataRow (AndroidRuntime.NativeAOT, "void", "XA4208")]
		[DataRow (AndroidRuntime.CoreCLR, "generic", "XA4207")]
		[DataRow (AndroidRuntime.NativeAOT, "generic", "XA4207")]
		[DataRow (AndroidRuntime.CoreCLR, "parameters-and-void", "XA4205")]
		[DataRow (AndroidRuntime.NativeAOT, "parameters-and-void", "XA4205")]
		[DataRow (AndroidRuntime.CoreCLR, "generic-parameters-and-void", "XA4207")]
		[DataRow (AndroidRuntime.NativeAOT, "generic-parameters-and-void", "XA4207")]
		public void Build_InvalidExportField_ReportsLegacyDiagnostic (
			AndroidRuntime runtime,
			string invalidShape,
			string expectedCode)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var initializer = invalidShape switch {
				"parameters" => "public int InitialValue (int value) => value;",
				"void" => "public void InitialValue () { }",
				"generic" => "public int InitialValue () => 42;",
				"parameters-and-void" => "public void InitialValue (int value) { }",
				"generic-parameters-and-void" => "public void InitialValue (int value) { }",
				_ => throw new InvalidOperationException ($"Unknown invalid [ExportField] shape '{invalidShape}'."),
			};
			var proj = CreateExportFieldValidationProject (runtime, $"""
						[ExportField ("VALUE")]
						{initializer}
				""", genericType: invalidShape.StartsWith ("generic", StringComparison.Ordinal));

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), $"{runtime} should reject {invalidShape} [ExportField] initializers.");
			StringAssertEx.Contains ($"error {expectedCode}", builder.LastBuildOutput, $"The build should report {expectedCode}.");
			if (invalidShape == "parameters-and-void") {
				Assert.IsFalse (
					builder.LastBuildOutput.Any (line => line.Contains ("error XA4208", StringComparison.Ordinal)),
					"XA4205 should take precedence over XA4208."
				);
			} else if (invalidShape == "generic-parameters-and-void") {
				Assert.IsFalse (
					builder.LastBuildOutput.Any (line =>
						line.Contains ("error XA4205", StringComparison.Ordinal) ||
						line.Contains ("error XA4208", StringComparison.Ordinal)),
					"XA4207 should take precedence over initializer signature diagnostics."
				);
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR, "arbitrary-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "arbitrary-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "arbitrary-return", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "arbitrary-return", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "arbitrary-field", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "arbitrary-field", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "generic-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "generic-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "generic-instantiation", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "generic-instantiation", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "function-pointer", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "function-pointer", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "by-ref-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "by-ref-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "pointer-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "pointer-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "rectangular-array-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "rectangular-array-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "generic-declaring-type", "XA4206")]
		[DataRow (AndroidRuntime.NativeAOT, "generic-declaring-type", "XA4206")]
		[DataRow (AndroidRuntime.CoreCLR, "mismatched-export-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "mismatched-export-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "generic-export-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "generic-export-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "function-pointer-export-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "function-pointer-export-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "mismatched-field-export-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "mismatched-field-export-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "special-array-parameter", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "special-array-parameter", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "special-array-return", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "special-array-return", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "special-array-field", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "special-array-field", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "special-xml-array-return", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "special-xml-array-return", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "export-static-constructor", "success")]
		[DataRow (AndroidRuntime.NativeAOT, "export-static-constructor", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "export-constructor-arbitrary", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "export-constructor-arbitrary", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "export-constructor-invalid-kind", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "export-constructor-invalid-kind", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "export-constructor-valid-kind", "success")]
		[DataRow (AndroidRuntime.NativeAOT, "export-constructor-valid-kind", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "export-named-constructor-arbitrary", "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "export-named-constructor-arbitrary", "XA4263")]
		[DataRow (AndroidRuntime.CoreCLR, "export-named-constructor-valid-kind", "success")]
		[DataRow (AndroidRuntime.NativeAOT, "export-named-constructor-valid-kind", "success")]
		public void Build_ExportSignature_MatchesRuntimeClassification (
			AndroidRuntime runtime,
			string invalidShape,
			string expectedCode)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var (additionalTypes, member, marker, typeParameters) = invalidShape switch {
				"arbitrary-parameter" => (
					"public sealed class ManagedOnly { }",
					"""[Export ("unsupported")] public void UnsupportedMember (ManagedOnly value) { }""",
					"unsupported",
					""),
				"arbitrary-return" => (
					"public sealed class ManagedOnly { }",
					"""[Export ("unsupported")] public ManagedOnly UnsupportedMember () => new ();""",
					"unsupported",
					""),
				"arbitrary-field" => (
					"public sealed class ManagedOnly { }",
					"""[ExportField ("UNSUPPORTED_FIELD")] public ManagedOnly UnsupportedMember () => new ();""",
					"UNSUPPORTED_FIELD",
					""),
				"generic-parameter" => (
					"",
					"""[Export ("unsupported")] public T UnsupportedMember<T> (T value) => value;""",
					"unsupported",
					""),
				"generic-instantiation" => (
					"",
					"""[Export ("unsupported")] public List<string> UnsupportedMember (List<string> value) => value;""",
					"unsupported",
					""),
				"function-pointer" => (
					"",
					"""[Export ("unsupported")] public unsafe delegate* unmanaged<void> UnsupportedMember (delegate* unmanaged<void> value) => value;""",
					"unsupported",
					""),
				"by-ref-parameter" => (
					"",
					"""[Export ("unsupported")] public void UnsupportedMember (ref int value) { }""",
					"unsupported",
					""),
				"pointer-parameter" => (
					"",
					"""[Export ("unsupported")] public unsafe void UnsupportedMember (int* value) { }""",
					"unsupported",
					""),
				"rectangular-array-parameter" => (
					"",
					"""[Export ("unsupported")] public void UnsupportedMember (string [,] value) { }""",
					"unsupported",
					""),
				"generic-declaring-type" => (
					"",
					"""[Export ("unsupported")] public int UnsupportedMember () => 0;""",
					"unsupported",
					"<T>"),
				"mismatched-export-parameter" => (
					"public sealed class ManagedOnly { }",
					"""
					[Export ("unsupported")]
					public ManagedOnly UnsupportedMember (
						[ExportParameter (ExportParameterKind.InputStream)] ManagedOnly value)
						=> value;
					""",
					"unsupported",
					""),
				"generic-export-parameter" => (
					"",
					"""
					[Export ("unsupported")]
					public T UnsupportedMember<T> (
						[ExportParameter (ExportParameterKind.InputStream)] T value)
						=> value;
					""",
					"unsupported",
					""),
				"function-pointer-export-parameter" => (
					"",
					"""
					[Export ("unsupported")]
					public unsafe delegate* unmanaged<void> UnsupportedMember (
						[ExportParameter (ExportParameterKind.InputStream)] delegate* unmanaged<void> value)
						=> value;
					""",
					"unsupported",
					""),
				"mismatched-field-export-parameter" => (
					"public sealed class ManagedOnly { }",
					"""
					[return: ExportParameter (ExportParameterKind.OutputStream)]
					[ExportField ("UNSUPPORTED_FIELD")]
					public ManagedOnly UnsupportedMember () => new ();
					""",
					"UNSUPPORTED_FIELD",
					""),
				"special-array-parameter" => (
					"",
					"""
					[Export ("unsupported")]
					public void UnsupportedMember (
						[ExportParameter (ExportParameterKind.InputStream)] Stream [] value)
					{
					}
					""",
					"unsupported",
					""),
				"special-array-return" => (
					"",
					"""
					[return: ExportParameter (ExportParameterKind.OutputStream)]
					[Export ("unsupported")]
					public Stream [] UnsupportedMember () => [];
					""",
					"unsupported",
					""),
				"special-array-field" => (
					"",
					"""
					[return: ExportParameter (ExportParameterKind.OutputStream)]
					[ExportField ("UNSUPPORTED_FIELD")]
					public Stream [] UnsupportedMember () => [];
					""",
					"UNSUPPORTED_FIELD",
					""),
				"special-xml-array-return" => (
					"",
					"""
					[return: ExportParameter (ExportParameterKind.XmlPullParser)]
					[Export ("unsupported")]
					public XmlReader [] UnsupportedMember () => [];
					""",
					"unsupported",
					""),
				"export-static-constructor" => (
					"",
					"""
					[Export]
					static SignaturePeer ()
					{
					}
					""",
					".cctor",
					""),
				"export-constructor-arbitrary" => (
					"public sealed class ManagedOnly { }",
					"""
					[Export (".ctor", SuperArgumentsString = "")]
					public SignaturePeer (ManagedOnly value)
					{
					}
					""",
					"SignaturePeer",
					""),
				"export-constructor-invalid-kind" => (
					"public sealed class ManagedOnly { }",
					"""
					[Export (".ctor", SuperArgumentsString = "")]
					public SignaturePeer (
						[ExportParameter (ExportParameterKind.InputStream)] ManagedOnly value)
					{
					}
					""",
					"SignaturePeer",
					""),
				"export-constructor-valid-kind" => (
					"",
					"""
					[Export (".ctor", SuperArgumentsString = "")]
					public SignaturePeer (
						[ExportParameter (ExportParameterKind.InputStream)] Stream value)
					{
					}
					""",
					"java.io.InputStream",
					""),
				"export-named-constructor-arbitrary" => (
					"public sealed class ManagedOnly { }",
					"""
					[Export ("notAConstructor", SuperArgumentsString = "")]
					public SignaturePeer (ManagedOnly value)
					{
					}
					""",
					"SignaturePeer",
					""),
				"export-named-constructor-valid-kind" => (
					"",
					"""
					[Export ("notAConstructor", SuperArgumentsString = "")]
					public SignaturePeer (
						[ExportParameter (ExportParameterKind.InputStream)] Stream value)
					{
					}
					""",
					"java.io.InputStream",
					""),
				_ => throw new InvalidOperationException ($"Unknown unsupported [Export] shape '{invalidShape}'."),
			};
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("AllowUnsafeBlocks", "true");
			proj.Sources.Add (new BuildItem.Source ("ExportSignatureValidation.cs") {
				TextContent = () => $$"""
					using System.Collections.Generic;
					using System.IO;
					using System.Xml;
					using Android.Runtime;
					using Java.Interop;

					namespace ExportSignatureValidation {
						{{additionalTypes}}

						[Register ("com/example/exports/SignaturePeer")]
						public class SignaturePeer{{typeParameters}} : Java.Lang.Object {
							public SignaturePeer () {
							}

							{{member}}
						}
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			var succeeded = builder.Build (proj);
			if (expectedCode == "success") {
				Assert.IsTrue (succeeded, $"{runtime} should support {invalidShape}.");
				return;
			}

			Assert.IsFalse (succeeded, $"{runtime} should reject {invalidShape}.");
			StringAssertEx.Contains ($"error {expectedCode}", builder.LastBuildOutput, $"The build should report {expectedCode}.");
			if (expectedCode == "XA4263") {
				var expectedMemberName = invalidShape.Contains ("constructor", StringComparison.Ordinal)
					? "ExportSignatureValidation.SignaturePeer.ctor"
					: "ExportSignatureValidation.SignaturePeer.UnsupportedMember";
				StringAssertEx.Contains (
					expectedMemberName,
					builder.LastBuildOutput,
					"The diagnostic should identify the unsupported managed member."
				);
			}
			AssertNoExportOutputs (builder, marker);
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void Build_SpecialMappingLookalikeTypes_ReportXA4263WithoutPartialOutputs (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("SpecialMappingLookalikes.cs") {
				TextContent = () => """
					using Android.Runtime;
					using Java.Interop;

					namespace System.IO {
						public class Stream {
						}
					}

					namespace System.Xml {
						public class XmlReader {
						}
					}

					namespace Java.Lang {
						public interface ICharSequence {
						}
					}

					namespace System.Collections {
						public interface IList {
						}

						public interface IDictionary {
						}

						public interface ICollection {
						}
					}

					namespace SpecialMappingLookalikes {
						[Register ("com/example/exports/SpecialMappingLookalikePeer")]
						public class SpecialMappingLookalikePeer : Java.Lang.Object {
							[return: ExportParameter (ExportParameterKind.OutputStream)]
							[Export ("invalidStream")]
							public System.IO.Stream InvalidStream (
								[ExportParameter (ExportParameterKind.InputStream)] System.IO.Stream value)
								=> value;

							[return: ExportParameter (ExportParameterKind.XmlPullParser)]
							[ExportField ("INVALID_XML_FIELD")]
							public System.Xml.XmlReader InvalidXmlField () => new ();

							[Export ("invalidCharSequence")]
							public Java.Lang.ICharSequence InvalidCharSequence (Java.Lang.ICharSequence value) => value;

							[Export ("invalidList")]
							public System.Collections.IList InvalidList (System.Collections.IList value) => value;

							[Export ("invalidDictionary")]
							public System.Collections.IDictionary InvalidDictionary (System.Collections.IDictionary value) => value;

							[Export ("invalidCollection")]
							public System.Collections.ICollection InvalidCollection (System.Collections.ICollection value) => value;

							[Export ("notAConstructor", SuperArgumentsString = "")]
							public SpecialMappingLookalikePeer (
								[ExportParameter (ExportParameterKind.InputStream)] System.IO.Stream value)
							{
							}
						}
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), $"{runtime}/trimmable should reject special-mapping lookalike types.");
			foreach (var memberName in new [] {
				"SpecialMappingLookalikes.SpecialMappingLookalikePeer.InvalidStream",
				"SpecialMappingLookalikes.SpecialMappingLookalikePeer.InvalidXmlField",
				"SpecialMappingLookalikes.SpecialMappingLookalikePeer.InvalidCharSequence",
				"SpecialMappingLookalikes.SpecialMappingLookalikePeer.InvalidList",
				"SpecialMappingLookalikes.SpecialMappingLookalikePeer.InvalidDictionary",
				"SpecialMappingLookalikes.SpecialMappingLookalikePeer.InvalidCollection",
				"SpecialMappingLookalikes.SpecialMappingLookalikePeer.ctor",
			}) {
				Assert.IsTrue (
					builder.LastBuildOutput.Any (line =>
						line.Contains ("error XA4263", StringComparison.Ordinal) &&
						line.Contains (memberName, StringComparison.Ordinal)),
					$"The build should report XA4263 for '{memberName}'."
				);
			}
			AssertNoExportOutputs (builder, "invalidStream");
		}

		static XamarinAndroidApplicationProject CreateExportFieldValidationProject (
			AndroidRuntime runtime,
			string members,
			bool genericType = false)
		{
			var typeParameters = genericType ? "<T>" : "";
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = runtime == AndroidRuntime.NativeAOT,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("ExportFieldValidation.cs") {
				TextContent = () => $$"""
					using Android.Runtime;
					using Java.Interop;

					namespace ExportFieldValidation {
						[Register ("com/example/exportfields/ValidationPeer")]
						class ValidationPeer{{typeParameters}} : Java.Lang.Object {
							public ValidationPeer () {
							}

					{{members}}
						}
					}
					""",
			});
			return proj;
		}

		[TestMethod]
		public void FindExportOutputs_FindsEveryArtifactKind ()
		{
			var root = Path.Combine (Root, "temp", TestName);
			var typemapDirectory = Path.Combine (root, "typemap");
			var acwMapFile = Path.Combine (root, "acw-map.txt");
			var trimmableJavaDirectory = Path.Combine (typemapDirectory, "java", "com", "example");
			Directory.CreateDirectory (trimmableJavaDirectory);

			var expected = new [] {
				Path.Combine (typemapDirectory, "_Example.TypeMap.dll"),
				Path.Combine (typemapDirectory, "_Microsoft.Android.TypeMaps.dll"),
				acwMapFile,
				Path.Combine (trimmableJavaDirectory, "TrimmablePeer.java"),
			};
			File.WriteAllBytes (expected [0], []);
			File.WriteAllBytes (expected [1], []);
			File.WriteAllText (expected [2], "Managed, Assembly;com/example/Peer");
			File.WriteAllText (expected [3], "public int VALUE = InitialValue ();");

			Assert.AreSequenceEqual (
				expected,
				FindExportOutputs (typemapDirectory, acwMapFile, Path.Combine (root, "android", "src"), "VALUE"),
				SequenceOrder.InAnyOrder);
		}

		static void AssertNoExportOutputs (ProjectBuilder builder, string memberName)
		{
			var typemapDirectory = builder.Output.GetIntermediaryPath ("typemap");
			var acwMapFile = builder.Output.GetIntermediaryPath ("acw-map.txt");
			var androidSourceDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android", "src"));
			var outputs = FindExportOutputs (typemapDirectory, acwMapFile, androidSourceDirectory, memberName);
			Assert.IsEmpty (
				outputs,
				"Invalid exported metadata should not produce typemap assemblies, ACW maps, or partial Java output:" +
				Environment.NewLine + string.Join (Environment.NewLine, outputs)
			);
		}

		static string [] FindExportOutputs (string typemapDirectory, string acwMapFile, string androidSourceDirectory, string memberName)
		{
			var outputs = new List<string> ();
			if (Directory.Exists (typemapDirectory)) {
				outputs.AddRange (Directory.GetFiles (typemapDirectory, "*.TypeMap.dll", SearchOption.AllDirectories));
				outputs.AddRange (Directory.GetFiles (typemapDirectory, "_Microsoft.Android.TypeMaps.dll", SearchOption.AllDirectories));
			}
			if (File.Exists (acwMapFile)) {
				outputs.Add (acwMapFile);
			}

			foreach (var javaDirectory in new [] { Path.Combine (typemapDirectory, "java"), androidSourceDirectory }) {
				if (!Directory.Exists (javaDirectory)) {
					continue;
				}
				foreach (var javaFile in Directory.GetFiles (javaDirectory, "*.java", SearchOption.AllDirectories)) {
					if (File.ReadAllText (javaFile).Contains (memberName, StringComparison.Ordinal)) {
						outputs.Add (javaFile);
					}
				}
			}
			return outputs.ToArray ();
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR, "XA4262", "XA4258")]
		[DataRow (AndroidRuntime.NativeAOT, "XA4262", "XA4258")]
		public void Build_IndependentConstructorAndJavaNameDiagnostics_AreBothReported (
			AndroidRuntime runtime,
			string constructorCode,
			string javaNameCode)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("IndependentDiagnostics.cs") {
				TextContent = () => """
					using Android.Runtime;
					using Java.Interop;

					namespace UnnamedProject;

					[Register ("my/app/InvalidConstructor")]
					public class InvalidConstructor : Java.Lang.Object
					{
						[Export (".ctor", SuperArgumentsString = "p1 +")]
						public InvalidConstructor (string value) { }
					}

					[Register ("my/app/for")]
					public class ReservedName : Java.Lang.Object { }
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), $"{runtime} should report both independent errors.");
			StringAssertEx.Contains ($"error {constructorCode}", builder.LastBuildOutput);
			StringAssertEx.Contains ($"error {javaNameCode}", builder.LastBuildOutput);
			AssertNoExportOutputs (builder, "InvalidConstructor");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void Build_ExplicitExportConstructorAttributeOrders_PreserveJniSignatures (
			AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("ExplicitExportConstructors.cs") {
				TextContent = () => """
					using Android.App;
					using Android.Runtime;
					using Java.Interop;

					namespace UnnamedProject;

					[Register ("my/app/RegisterFirst")]
					public class RegisterFirst : Activity {
						[Register (".ctor", "(I)V", "")]
						[Export (".ctor", SuperArgumentsString = "")]
						public RegisterFirst (uint value) { }
					}

					[Register ("my/app/ExportFirst")]
					public class ExportFirst : Activity {
						[Export (".ctor", SuperArgumentsString = "")]
						[JniConstructorSignature ("(I)V")]
						public ExportFirst (uint value) { }
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), $"{runtime} should preserve explicit constructor metadata.");
			var javaDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "java", "my", "app"));
			foreach (var typeName in new [] { "RegisterFirst", "ExportFirst" }) {
				var javaFile = Path.Combine (javaDirectory, $"{typeName}.java");
				Assert.IsTrue (File.Exists (javaFile));
				Assert.Contains ($"public {typeName} (int p0)", File.ReadAllText (javaFile),
					$"{typeName} should use the explicit (I)V JNI constructor signature.");
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void Build_ImplicitConstructorUsesCompatibleBaseJniSignature (AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject { IsRelease = isRelease };
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("CompatibleBaseConstructor.cs") {
				TextContent = () => """
					using Android.Runtime;

					namespace UnnamedProject;

					[Register ("my/app/IntBase", DoNotGenerateAcw = true)]
					public class IntBase : Java.Lang.Object {
						[Register (".ctor", "(I)V", "")]
						public IntBase (int value) { }
					}

					public class UIntDerived : IntBase {
						public UIntDerived (uint value) : base ((int)value) { }
					}
					""",
			});
			proj.AndroidJavaSources.Add (new AndroidItem.AndroidJavaSource ("my\\app\\IntBase.java") {
				Encoding = Encoding.ASCII,
				TextContent = () => """
					package my.app;

					public class IntBase {
						public IntBase (int value) {}
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), $"{runtime} should use a compatible JNI base constructor.");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR, "lambda", "success")]
		[DataRow (AndroidRuntime.NativeAOT, "lambda", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "parenthesized-lambda", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "typed-lambda", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "literal-comma", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "method-reference", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "generic-method-reference", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "generic-construction", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "nested-generic", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "instanceof-generic", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "comparison", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "shift", "success")]
		[DataRow (AndroidRuntime.CoreCLR, "ordinary-bare", "XA4262")]
		[DataRow (AndroidRuntime.NativeAOT, "ordinary-bare", "XA4262")]
		[DataRow (AndroidRuntime.CoreCLR, "ordinary-call", "XA4262")]
		[DataRow (AndroidRuntime.CoreCLR, "ordinary-arithmetic", "XA4262")]
		public void Build_SuperArgumentsLambdaAndMethodReference_MatchJavac (
			AndroidRuntime runtime,
			string shape,
			string expectedCode)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var superArguments = shape switch {
				"lambda" => "p1 -> p1",
				"parenthesized-lambda" => "(p1) -> p1",
				"typed-lambda" => "(String p1, String p2) -> p1 + p2",
				"literal-comma" => "p1 -> \\\"a,b\\\"",
				"method-reference" => "Helper::p1",
				"generic-method-reference" => "Helper::<String>p1",
				"generic-construction" => "(p1) -> new SimpleEntry<String, String>(p1, p1)",
				"nested-generic" => "(p1) -> new SimpleEntry<String, java.util.List<String>>(p1, java.util.Arrays.asList(\\\"a,b\\\", p1))",
				"instanceof-generic" => "(p1) -> p1 instanceof java.util.Map<?, ?> ? p1 : p1",
				"comparison" => "(int p1) -> p1 < 2 ? p1 : 2",
				"shift" => "(int p1) -> p1 >> 1",
				"ordinary-bare" => "p1",
				"ordinary-call" => "p1.hashCode()",
				"ordinary-arithmetic" => "p1 + 1",
				_ => throw new InvalidOperationException ($"Unknown super argument shape '{shape}'."),
			};
			var functionalType = shape switch {
				"typed-lambda" => "java.util.function.BiFunction<String, String, String>",
				"comparison" or "shift" => "java.util.function.IntUnaryOperator",
				"instanceof-generic" => "java.util.function.Function<Object, ?>",
				"method-reference" or "generic-method-reference" => "java.util.function.Supplier<String>",
				_ => "java.util.function.Function<String, ?>",
			};
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("SuperArgumentsPeer.cs") {
				TextContent = () => $$"""
					using Android.Runtime;
					using Java.Interop;

					namespace UnnamedProject;

					[Register ("my/app/SuperArgumentsBase", DoNotGenerateAcw = true)]
					public class SuperArgumentsBase : Java.Lang.Object
					{
						[Register (".ctor", "(Ljava/util/function/Function;Ljava/lang/Object;)V", "")]
						public SuperArgumentsBase () { }
					}

					[Register ("my/app/SuperArgumentsPeer")]
					public class SuperArgumentsPeer : SuperArgumentsBase
					{
						[Export (".ctor", SuperArgumentsString = "{{superArguments}}")]
						public SuperArgumentsPeer () { }
					}
					""",
			});
			proj.AndroidJavaSources.Add (new AndroidItem.AndroidJavaSource ("my\\app\\SuperArgumentsBase.java") {
				Encoding = Encoding.ASCII,
				TextContent = () => $$"""
					package my.app;

					public class SuperArgumentsBase {
						public SuperArgumentsBase (
							{{functionalType}} function) {}
						public SuperArgumentsBase (
							java.util.function.Function function,
							Object value) {}

						public static class Helper {
							public static <T> T p1 () { return null; }
						}

						public static class SimpleEntry<K, V> extends java.util.AbstractMap.SimpleEntry<K, V> {
							public SimpleEntry (K key, V value) { super (key, value); }
						}
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			var succeeded = builder.Build (proj);
			if (expectedCode == "success") {
				Assert.IsTrue (succeeded, $"{runtime} should compile {shape} super arguments.");
			} else {
				Assert.IsFalse (succeeded, $"{runtime} should reject the bare p1 reference.");
				StringAssertEx.Contains ($"error {expectedCode}", builder.LastBuildOutput);
				AssertNoExportOutputs (builder, "SuperArgumentsPeer");
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR, "XA4263")]
		[DataRow (AndroidRuntime.NativeAOT, "XA4263")]
		public void Build_UnsupportedExportConstructorOverloads_ReportOnlyExportDiagnostics (
			AndroidRuntime runtime,
			string expectedCode)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("UnsupportedExportConstructors.cs") {
				TextContent = () => """
					using Android.Runtime;
					using Java.Interop;

					namespace UnnamedProject;

					public sealed class UnsupportedOne { }
					public sealed class UnsupportedTwo { }

					[Register ("my/app/NoDefaultBase", DoNotGenerateAcw = true)]
					public class NoDefaultBase : Java.Lang.Object
					{
						[Register (".ctor", "(I)V", "")]
						public NoDefaultBase (int value) { }
					}

					[Register ("my/app/UnsupportedExportConstructorOverloads")]
					public class UnsupportedExportConstructorOverloads : NoDefaultBase
					{
						[Export (".ctor")]
						public UnsupportedExportConstructorOverloads (
							[ExportParameter (ExportParameterKind.InputStream)] UnsupportedOne value) : base (0) { }

						[Export (".ctor")]
						public UnsupportedExportConstructorOverloads (
							[ExportParameter (ExportParameterKind.InputStream)] UnsupportedTwo value) : base (0) { }
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), $"{runtime} should reject unsupported exported constructors.");
			StringAssertEx.Contains ($"error {expectedCode}", builder.LastBuildOutput);
			StringAssertEx.Contains ("unsupported signature type 'UnnamedProject.UnsupportedOne'", builder.LastBuildOutput);
			StringAssertEx.Contains ("unsupported signature type 'UnnamedProject.UnsupportedTwo'", builder.LastBuildOutput);
			Assert.IsFalse (builder.LastBuildOutput.Any (line =>
				line.Contains ("Type 'UnnamedProject.UnsupportedExportConstructorOverloads'", StringComparison.Ordinal) &&
				(line.Contains ("error XA4259", StringComparison.Ordinal) ||
				 line.Contains ("error XA4260", StringComparison.Ordinal) ||
				 line.Contains ("error XA4261", StringComparison.Ordinal))));
			AssertNoExportOutputs (builder, "UnsupportedExportConstructorOverloads");
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void Build_WithCollidingConstructorSignatures_ReportsXA4259 (
			AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("ConstructorCollision.cs") {
				TextContent = () => """
					using Android.App;

					namespace UnnamedProject;

					public class ConstructorCollision : Activity
					{
						public enum Kind { None }
						public ConstructorCollision (int value) { }
						public ConstructorCollision (uint value) { }
						public ConstructorCollision (Kind value) { }
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), $"{runtime} should reject colliding constructor signatures.");
			StringAssertEx.Contains ("error XA4259", builder.LastBuildOutput);

			var typemapDirectory = builder.Output.GetIntermediaryPath ("typemap");
			Assert.IsFalse (Directory.Exists (typemapDirectory) && Directory.EnumerateFiles (typemapDirectory, "*.java", SearchOption.AllDirectories).Any (),
				"Constructor diagnostics must be reported before partial Java output is written.");
		}

		[TestMethod]
		[DataRow ("rectangular-in-sz-array", false)]
		[DataRow ("pointer-array", true)]
		[DataRow ("function-pointer-array", true)]
		public void Build_WithUnsupportedNestedConstructorParameter_FailsBeforeWritingTrimmableOutputs (string shape, bool isUnsafe)
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: false)) {
				return;
			}

			var parameterType = shape switch {
				"rectangular-in-sz-array" => "string[][,]",
				"pointer-array" => "int*[]",
				"function-pointer-array" => "delegate* unmanaged<void>[]",
				_ => throw new InvalidOperationException ($"Unknown nested constructor shape '{shape}'."),
			};
			var proj = new XamarinAndroidApplicationProject {
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			if (isUnsafe) {
				proj.SetProperty ("AllowUnsafeBlocks", "true");
			}
			proj.Sources.Add (new BuildItem.Source ("NestedConstructorShape.cs") {
				TextContent = () => $$"""
					using Android.App;
					using Java.Interop;

					namespace UnnamedProject;

					public {{(isUnsafe ? "unsafe " : "")}}class NestedConstructorShape : Activity
					{
						[Export (".ctor", SuperArgumentsString = "")]
						public NestedConstructorShape ({{parameterType}} value) { }
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			builder.ThrowOnBuildFailure = false;
			Assert.IsFalse (builder.Build (proj), $"Build should fail for nested constructor parameter '{parameterType}'.");
			StringAssertEx.Contains ("error XA4260", builder.LastBuildOutput);

			var typemapDirectory = builder.Output.GetIntermediaryPath ("typemap");
			Assert.IsFalse (Directory.Exists (typemapDirectory) && Directory.EnumerateFiles (typemapDirectory, "*.java", SearchOption.AllDirectories).Any (),
				"Constructor diagnostics must be reported before partial Java output is written.");
		}

		[TestMethod]
		public void Build_PublishAotProject_UsesTrimmableTypeMapForCoreClrDebug ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: false)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = false,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty (KnownProperties.PublishAot, "true");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var intermediateDir = builder.Output.GetIntermediaryPath ("typemap");
			AssertTrimmableTypeMapOutputs (intermediateDir);
		}

		[TestMethod]
		[CombinatorialData]
		public void Build_WithTrimmableTypeMap_IncrementalBuild ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
			};
			proj.MainActivity = proj.DefaultMainActivity;
			proj.SetRuntime (runtime);
			proj.SetProperty ("_AndroidEnableTypemapR8Trimming", "true");
			if (runtime == AndroidRuntime.NativeAOT) {
				proj.SetProperty ("_SkipNdkResolution", "false");
			}
			bool trimNativeAotJavaCode = isRelease && runtime == AndroidRuntime.NativeAOT;

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");

			var intermediateDir = builder.Output.GetIntermediaryPath ("typemap");
			AssertTrimmableTypeMapOutputs (intermediateDir);
			var typemapDlls = Directory.GetFiles (intermediateDir, "*.dll");
			Assert.IsNotEmpty (typemapDlls, "First build should have generated typemap DLL(s).");
			var typemapFingerprints = Path.Combine (intermediateDir, "typemap-fingerprints.txt");
			Assert.IsTrue (File.Exists (typemapFingerprints), "First build should persist typemap fingerprints.");
			var typemapFingerprintContent = File.ReadAllText (typemapFingerprints);
			var typemapWriteTimes = typemapDlls.ToDictionary (path => path, File.GetLastWriteTimeUtc);

			string nativeObject = "";
			DateTime nativeObjectTimestamp = default;
			if (trimNativeAotJavaCode) {
				var ridIntermediateDir = builder.Output.GetIntermediaryPath ("android-arm64");
				nativeObject = Path.Combine (ridIntermediateDir, "native", $"{proj.ProjectName}.o");
				var scanDgml = Path.Combine (ridIntermediateDir, "native", $"{proj.ProjectName}.scan.dgml.xml");
				var codegenDgml = Path.Combine (ridIntermediateDir, "native", $"{proj.ProjectName}.codegen.dgml.xml");
				Assert.IsTrue (File.Exists (nativeObject));
				Assert.IsFalse (File.Exists (scanDgml), "Typemap extraction should not request a scan DGML.");
				Assert.IsFalse (File.Exists (codegenDgml), "Typemap extraction should not request a codegen DGML.");
				nativeObjectTimestamp = File.GetLastWriteTimeUtc (nativeObject);
			}

			Assert.IsTrue (builder.Build (proj), "Second build should have succeeded.");

			Assert.IsTrue (
				builder.Output.IsTargetSkipped ("_GenerateJavaStubs"),
				"_GenerateJavaStubs should be skipped on incremental build.");
			if (trimNativeAotJavaCode) {
				builder.Output.AssertTargetIsSkipped ("_AndroidExtractTypeMapKeys");
				builder.Output.AssertTargetIsSkipped ("_AndroidGenerateTypeMapProguardConfiguration");
				Assert.AreEqual (nativeObjectTimestamp, File.GetLastWriteTimeUtc (nativeObject), "No-op builds should not rewrite the ILC object.");
			}
			if (isRelease && runtime == AndroidRuntime.CoreCLR) {
				builder.Output.AssertTargetIsSkipped ("_RemoveRegisterAttributeCoreClr");
			}
			if (isRelease && runtime == AndroidRuntime.NativeAOT) {
				builder.Output.AssertTargetIsNotSkipped ("_RemoveRegisterAttributeNativeAot");
			}
			foreach (var typemapDll in typemapDlls) {
				Assert.IsTrue (File.Exists (typemapDll), $"No-op builds should preserve generated typemap assembly {typemapDll} when _GenerateTrimmableTypeMap is skipped.");
			}

			Assert.IsTrue (File.Exists (typemapFingerprints), "IncrementalClean should preserve typemap fingerprints on a no-op build.");
			Assert.AreEqual (typemapFingerprintContent, File.ReadAllText (typemapFingerprints), "A no-op build should not change typemap fingerprints.");

			proj.MainActivity += Environment.NewLine + "// Force trimmable typemap regeneration.";
			proj.Touch ("MainActivity.cs");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Changed-input build should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateTrimmableTypeMap");
			foreach (var typemapDll in typemapDlls) {
				Assert.AreEqual (typemapWriteTimes [typemapDll], File.GetLastWriteTimeUtc (typemapDll),
					$"A source change that does not affect the typemap model should skip PE emission for {typemapDll}.");
			}
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_MissingJavaListPreservesGeneratedJava ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: false)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject ();
			proj.MainActivity = proj.DefaultMainActivity;
			proj.SetRuntime (AndroidRuntime.CoreCLR);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");

			var typemapDirectory = builder.Output.GetIntermediaryPath ("typemap");
			var javaDirectory = Path.Combine (typemapDirectory, "java");
			var javaFiles = Directory.GetFiles (javaDirectory, "*.java", SearchOption.AllDirectories);
			var javaFilesList = Path.Combine (typemapDirectory, "java-files.txt");
			Assert.IsNotEmpty (javaFiles, "First build should have generated pre-trim Java sources.");
			Assert.IsTrue (File.Exists (javaFilesList), "First build should have persisted the pre-trim Java file list.");
			foreach (var path in File.ReadAllLines (javaFilesList)) {
				Assert.IsTrue (Path.IsPathFullyQualified (path), $"The persisted Java path should be fully qualified: {path}");
			}
			File.Delete (javaFilesList);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "No-op build should have succeeded.");
			builder.Output.AssertTargetIsSkipped ("_GenerateTrimmableTypeMap");
			foreach (var javaFile in javaFiles) {
				Assert.IsTrue (File.Exists (javaFile), $"IncrementalClean should preserve {javaFile} when upgrading an obj directory without java-files.txt.");
			}
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_PostCompileRewriteKeepsNoOpBuildIncremental ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: false)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			var directoryBuildTargets = proj.Imports.Single (import => import.Project () == "Directory.Build.targets");
			var originalTargets = directoryBuildTargets.TextContent;
			// Mirrors post-compile assembly rewriters such as XamlC.
			directoryBuildTargets.TextContent = () => originalTargets ().Replace ("</Project>", """
				  <PropertyGroup>
				    <CompileDependsOn>$(CompileDependsOn);_RewriteIntermediateAssembly</CompileDependsOn>
				  </PropertyGroup>
				  <Target Name="_RewriteIntermediateAssembly"
				      Inputs="@(IntermediateAssembly)"
				      Outputs="$(IntermediateOutputPath)rewrite.stamp">
				    <Touch Files="@(IntermediateAssembly)" />
				    <Touch Files="$(IntermediateOutputPath)rewrite.stamp" AlwaysCreate="true" />
				  </Target>
				</Project>
				""");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_RewriteIntermediateAssembly");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateTrimmableTypeMap");

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "No-op build should have succeeded.");
			builder.Output.AssertTargetIsSkipped ("_RewriteIntermediateAssembly");
			builder.Output.AssertTargetIsSkipped ("_GenerateTrimmableTypeMap");
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_PublishTrimmed_MissingLinkedJavaListRegenerates ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty ("PublishTrimmed", "true");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");

			var typemapDirectory = builder.Output.GetIntermediaryPath ("typemap");
			var linkedJavaDirectory = Path.Combine (typemapDirectory, "linked-java");
			var linkedJavaFiles = Directory.GetFiles (linkedJavaDirectory, "*.java", SearchOption.AllDirectories);
			var linkedJavaFilesList = Path.Combine (typemapDirectory, "linked-java-files.txt");
			Assert.IsNotEmpty (linkedJavaFiles, "First build should have generated post-trim Java sources.");
			Assert.IsTrue (File.Exists (linkedJavaFilesList), "First build should have persisted the post-trim Java file list.");
			foreach (var path in File.ReadAllLines (linkedJavaFilesList)) {
				Assert.IsTrue (Path.IsPathFullyQualified (path), $"The persisted linked Java path should be fully qualified: {path}");
			}
			File.Delete (linkedJavaFilesList);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Migration rebuild should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_GeneratePostTrimTrimmableTypeMapJavaSources");
			builder.Output.AssertTargetIsSkipped ("_CompileJava");
			Assert.IsTrue (File.Exists (linkedJavaFilesList), "Post-trim generation should recreate linked-java-files.txt.");
			foreach (var javaFile in linkedJavaFiles) {
				Assert.IsTrue (File.Exists (javaFile), $"IncrementalClean should preserve {javaFile} until post-trim generation recreates its list.");
			}
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_KeepsNativeAotRuntimeHostAcws ()
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.NativeAOT, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				LinkTool = "r8",
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (File.Exists (dexFile));

			// Regression test: the NativeAOT runtime host assembly (Microsoft.Android.Runtime.NativeAOT) is
			// resolved only in the per-RID inner build, so the RID-independent outer-build trimmable typemap
			// generator never scanned it. Its only Java Callable Wrapper type, UncaughtExceptionMarshaler,
			// therefore had no JCW and no typemap entry -> the runtime ACW is absent from classes.dex and the
			// app crashes at startup in JavaInteropRuntime.init (setDefaultUncaughtExceptionHandler). A
			// reference assembly for the host is now shipped in the SDK pack and fed to the generator. The JCW
			// name is CRC-hashed (e.g. `scrc64...UncaughtExceptionMarshaler`), so match on the type name suffix.
			Assert.IsTrue (DexUtils.ContainsClass ("UncaughtExceptionMarshaler;", dexFile, AndroidSdkPath),
				$"`{dexFile}` should include the UncaughtExceptionMarshaler runtime ACW.");
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_KeepsNativeAotGcBridgeTemporaryPeer ()
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.NativeAOT, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				LinkTool = "r8",
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var dexDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin"));
			var dexFiles = Directory.GetFiles (dexDirectory, "classes*.dex");
			Assert.IsNotEmpty (dexFiles, "R8 should produce DEX files.");
			foreach (var (method, signature) in new [] {
				("<init>", "()V"),
				("monodroidAddReference", "(Ljava/lang/Object;)V"),
				("monodroidClearReferences", "()V"),
			}) {
				Assert.IsTrue (dexFiles.Any (dex => DexUtils.ContainsClassWithMethod (
					"Lmono/android/GCUserPeer;", method, signature, dex, AndroidSdkPath)),
					$"R8 must preserve GCUserPeer.{method}{signature} for the native GC bridge.");
			}
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_DeletesStaleGeneratedJavaSources ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: false)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (AndroidRuntime.CoreCLR);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");

			var staleRelativePath = Path.Combine ("crc64stale", "Old.java");
			var staleClassPath = Path.Combine ("crc64stale", "Old.class");
			var staleGeneratedJava = builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "java", staleRelativePath));
			var staleCompiledClass = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes", staleClassPath));
			var staleGeneratedJavaDirectory = Path.GetDirectoryName (staleGeneratedJava);
			var staleCompiledClassDirectory = Path.GetDirectoryName (staleCompiledClass);
			if (staleGeneratedJavaDirectory is null || staleCompiledClassDirectory is null) {
				throw new InvalidOperationException ("Could not determine stale Java output directories.");
			}
			Directory.CreateDirectory (staleGeneratedJavaDirectory);
			Directory.CreateDirectory (staleCompiledClassDirectory);
			File.WriteAllText (staleGeneratedJava, "package crc64stale; public class Old {}");
			File.WriteAllBytes (staleCompiledClass, []);

			proj.MainActivity += Environment.NewLine + "// Force trimmable typemap regeneration.";
			proj.Touch ("MainActivity.cs");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Second build should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateTrimmableTypeMap");
			builder.Output.AssertTargetIsNotSkipped ("_CompileJava");

			Assert.IsFalse (File.Exists (staleGeneratedJava), "Regenerated trimmable typemap should delete stale Java sources.");
			Assert.IsFalse (File.Exists (staleCompiledClass), "Deleting stale generated Java sources should force Java recompilation and remove stale class outputs.");
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_RecompilesUpdatedGeneratedJavaSources ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: false)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject ();
			proj.SetRuntime (AndroidRuntime.CoreCLR);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");

			var generatedJavaDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "java"));
			var generatedJavaFiles = Directory.GetFiles (generatedJavaDirectory, "*.java", SearchOption.AllDirectories);
			Assert.IsNotEmpty (generatedJavaFiles, "Test setup should have generated trimmable typemap Java sources.");

			var generatedJava = generatedJavaFiles [0];
			var typeMapStamp = builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "_GenerateTrimmableTypeMap.stamp"));
			var javaStubsStamp = builder.Output.GetIntermediaryPath (Path.Combine ("stamp", "_GenerateJavaStubs.stamp"));
			Assert.IsTrue (File.Exists (typeMapStamp), "First build should have written the trimmable typemap output stamp.");
			Assert.IsTrue (File.Exists (javaStubsStamp), "First build should have written the Java stubs output stamp.");

			var updatedJava = File.ReadAllText (generatedJava) + "\n// Force generated Java recompilation regression.\n";
			File.WriteAllText (generatedJava, updatedJava);
			var stampTime = DateTime.UtcNow;
			File.SetLastWriteTimeUtc (typeMapStamp, stampTime);
			File.SetLastWriteTimeUtc (javaStubsStamp, stampTime.AddSeconds (-5));

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Second build should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateJavaStubs");
			builder.Output.AssertTargetIsNotSkipped ("_CompileJava");
			Assert.AreEqual (updatedJava, File.ReadAllText (generatedJava), "Updated generated Java sources should be compiled in place from the generator output directory even when typemap assemblies do not change.");

			var relativePath = Path.GetRelativePath (generatedJavaDirectory, generatedJava);
			var compiledClass = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes", Path.ChangeExtension (relativePath, ".class")));
			Assert.IsTrue (File.Exists (compiledClass), "Updated generated Java sources should be compiled in place into android/bin/classes.");
		}

		// The JCWs that actually get compiled and packaged are the generated Java sources compiled
		// in place from their output directory (no longer copied into $(IntermediateOutputPath)android/src).
		// For CoreCLR + PublishTrimmed those come from the post-trim `typemap/linked-java` directory,
		// which `_GeneratePostTrimTrimmableTypeMapJavaSources` (re)generates from the linked assemblies
		// and `_CompileJava` compiles via the Javac AdditionalStubSourceDirectories parameter.
		static void AssertLinkedJavaCompiledInPlace (ProjectBuilder builder, string message)
		{
			var linkedJavaDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "linked-java"));
			Assert.IsTrue (Directory.Exists (linkedJavaDirectory), $"{message}: post-trim linked-java directory should exist.");

			var linkedJavaFiles = Directory.GetFiles (linkedJavaDirectory, "*.java", SearchOption.AllDirectories);
			Assert.IsNotEmpty (linkedJavaFiles, $"{message}: post-trim build should have generated linked-java JCWs.");

			var androidSrcDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android", "src"));
			var classesDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes"));
			foreach (var linkedJava in linkedJavaFiles) {
				var relativePath = Path.GetRelativePath (linkedJavaDirectory, linkedJava);
				var copiedJava = Path.Combine (androidSrcDirectory, relativePath);
				Assert.IsFalse (File.Exists (copiedJava), $"{message}: linked-java JCW '{relativePath}' should be compiled in place, not copied to android/src.");

				var compiledClass = Path.Combine (classesDirectory, Path.ChangeExtension (relativePath, ".class"));
				Assert.IsTrue (File.Exists (compiledClass), $"{message}: linked-java JCW '{relativePath}' should be compiled in place into android/bin/classes.");
			}
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_PublishTrimmed_CompilesLinkedJavaInPlace ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty ("PublishTrimmed", "true");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");
			AssertLinkedJavaCompiledInPlace (builder, "After first build");

			// A no-op rebuild must not start copying linked-java into android/src, even though
			// the post-trim Java generation may run again.
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "No-op rebuild should have succeeded.");
			AssertLinkedJavaCompiledInPlace (builder, "After no-op rebuild");
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_PublishTrimmed_DeletesStaleLinkedJavaWhenLinkedJavaShrinks ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty ("PublishTrimmed", "true");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");

			// Simulate a JCW the post-trim pass produced on a previous build but no longer
			// produces (e.g. its type was trimmed away). It lives in the post-trim
			// `linked-java` source directory (compiled in place), with a compiled .class.
			var staleRelativePath = Path.Combine ("crc64stale", "Old.java");
			var staleClassPath = Path.Combine ("crc64stale", "Old.class");
			var staleLinkedJava = builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "linked-java", staleRelativePath));
			var staleCompiledClass = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes", staleClassPath));
			var staleLinkedJavaDirectory = Path.GetDirectoryName (staleLinkedJava);
			var staleCompiledClassDirectory = Path.GetDirectoryName (staleCompiledClass);
			if (staleLinkedJavaDirectory is null || staleCompiledClassDirectory is null) {
				throw new InvalidOperationException ("Could not determine stale Java output directories.");
			}
			Directory.CreateDirectory (staleLinkedJavaDirectory);
			Directory.CreateDirectory (staleCompiledClassDirectory);
			File.WriteAllText (staleLinkedJava, "package crc64stale; public class Old {}");
			File.WriteAllBytes (staleCompiledClass, []);

			// Force the post-trim Java generation to re-run by removing its stamp (without a source
			// change, which would trigger an unrelated incremental CrossGen rebuild). It updates
			// linked-java in place (dropping the stale JCW); the JCWs are compiled in place, so
			// busting the compile stamp must drop the stale .class too.
			var postTrimStamp = builder.Output.GetIntermediaryPath (Path.Combine ("stamp", "_GeneratePostTrimTrimmableTypeMapJavaSources.stamp"));
			Assert.IsTrue (File.Exists (postTrimStamp), "First build should have written the post-trim Java stamp.");
			File.Delete (postTrimStamp);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Second build should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_GeneratePostTrimTrimmableTypeMapJavaSources");
			builder.Output.AssertTargetIsNotSkipped ("_CompileJava");

			Assert.IsFalse (File.Exists (staleLinkedJava), "Post-trim regeneration should drop the stale linked-java JCW.");
			Assert.IsFalse (File.Exists (staleCompiledClass), "Dropping the stale linked-java JCW should force Java recompilation and remove the stale class output.");
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_PublishTrimmed_PostTrimJavaGenerationIsIncremental ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty ("PublishTrimmed", "true");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");

			// A no-op rebuild should not regenerate the post-trim JCWs or recompile them. If
			// _GeneratePostTrimTrimmableTypeMapJavaSources runs on every build, the JCWs that feed
			// _GenerateJavaStubs are rewritten each time, which both wastes work and means
			// _GenerateJavaStubs must re-run to stay consistent (otherwise the compiled JCWs go stale).
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "No-op rebuild should have succeeded.");
			builder.Output.AssertTargetIsSkipped ("_GeneratePostTrimTrimmableTypeMapJavaSources");
			builder.Output.AssertTargetIsSkipped ("_GenerateJavaStubs");

			var postTrimStamp = builder.Output.GetIntermediaryPath (Path.Combine ("stamp", "_GeneratePostTrimTrimmableTypeMapJavaSources.stamp"));
			var oldInputTimestamp = new DateTimeOffset (File.GetLastWriteTimeUtc (postTrimStamp).AddSeconds (-10), TimeSpan.Zero);
			proj.AndroidJavaSources.Add (new AndroidItem.AndroidJavaSource ("LateAdded.java") {
				TextContent = () => "class LateAdded {}",
				Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
				Timestamp = oldInputTimestamp,
			});
			builder.Save (proj, doNotCleanupOnUpdate: true);
			File.SetLastWriteTimeUtc (Path.Combine (Root, builder.ProjectDirectory, proj.ProjectFilePath), oldInputTimestamp.UtcDateTime);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Build with a newly added Java source should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_GeneratePostTrimTrimmableTypeMapJavaSources");

			var acwMap = builder.Output.GetIntermediaryPath ("acw-map.txt");
			Assert.IsTrue (File.Exists (acwMap), "First build should have generated the post-trim ACW map.");
			var linkedJava = Directory.GetFiles (
				builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "linked-java")),
				"*.java",
				SearchOption.AllDirectories).First ();
			File.Delete (acwMap);
			File.Delete (linkedJava);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Missing-output recovery build should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_GeneratePostTrimTrimmableTypeMapJavaSources");
			Assert.IsTrue (File.Exists (acwMap), "Post-trim generation should restore a missing ACW map even when linked assemblies are unchanged.");
			Assert.IsTrue (File.Exists (linkedJava), "Post-trim generation should restore a missing linked Java source even when linked assemblies are unchanged.");
			Assert.IsGreaterThan (0, new FileInfo (acwMap).Length, "The restored ACW map should contain the linked mappings.");
		}

		[TestMethod]
		[DataRow (false, false, DisplayName = "ProguardConfiguration item")]
		[DataRow (true, false, DisplayName = "ProguardConfigFiles property")]
		[DataRow (false, true, DisplayName = "Multiple runtime identifiers")]
		public void Build_WithTrimmableTypeMap_PublishTrimmed_RuntimeRemappingJavaPeerRetention (bool useProperty, bool multiRid)
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty ("PublishTrimmed", "true");
			proj.SetProperty ("TrimMode", "full");
			if (multiRid) {
				proj.SetRuntimeIdentifiers (AndroidTargetArch.Arm64, AndroidTargetArch.X86_64);
			} else {
				proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			}
			proj.SetProperty (KnownProperties.AndroidLinkTool, "r8");
			proj.SetProperty ("AndroidR8ObfuscationMode", "runtime-remapping");
			proj.SetProperty ("AndroidCreateProguardMappingFile", "true");
			proj.Sources.Add (new BuildItem.Source ("OrphanPeer.cs") {
				TextContent = () => """
					[Android.Runtime.Register ("net/dot/trimmingtests/OrphanPeer")]
					public class OrphanPeer : Java.Lang.Object
					{
						public static bool Created;

						public OrphanPeer () => Created = true;
					}
					""",
			});
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				"if (global::OrphanPeer.Created) { System.Console.WriteLine (); }");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "The initial build should succeed.");

			string intermediatePath = multiRid ? "" : "android-arm64";
			var linkedJavaDirectory = builder.Output.GetIntermediaryPath (Path.Combine (intermediatePath, "typemap", "linked-java"));
			Assert.IsTrue (Directory.Exists (linkedJavaDirectory), "The post-trim Java source directory should exist.");
			Assert.IsGreaterThan (0, Directory.GetFiles (linkedJavaDirectory, "*.java", SearchOption.AllDirectories).Length,
				"The post-trim Java source directory should contain retained wrappers.");
			var javaPeer = builder.Output.GetIntermediaryPath (Path.Combine (
				intermediatePath, "typemap", "linked-java", "net", "dot", "trimmingtests", "OrphanPeer.java"));
			Assert.IsFalse (File.Exists (javaPeer), "Without user rules, the unreferenced wrapper should be pruned.");

			if (multiRid) {
				return;
			}

			const string originalDescriptor = "Lnet/dot/trimmingtests/OrphanPeer;";
			var dexDirectory = builder.Output.GetIntermediaryPath (Path.Combine (intermediatePath, "android", "bin"));
			var dexFiles = Directory.GetFiles (dexDirectory, "classes*.dex");
			Assert.IsNotEmpty (dexFiles, "R8 should produce DEX files.");
			Assert.IsFalse (
				dexFiles.Any (dex => DexUtils.ContainsClass (originalDescriptor, dex, AndroidSdkPath)),
				"The unreferenced wrapper should not be in DEX before a user keep rule is added.");

			const string keepRule = "-keep class net.dot.trimmingtests.OrphanPeer { *; }";
			if (useProperty) {
				proj.OtherBuildItems.Add (new BuildItem ("None", "keep-orphan.rules") {
					TextContent = () => keepRule,
				});
				proj.SetProperty ("ProguardConfigFiles", Path.Combine (Root, builder.ProjectDirectory, "keep-orphan.rules"));
			} else {
				proj.OtherBuildItems.Add (new BuildItem ("ProguardConfiguration", "orphan-keep.pro") {
					TextContent = () => keepRule,
				});
			}
			proj.Touch ("MainActivity.cs");
			builder.Save (proj, doNotCleanupOnUpdate: true, saveProject: true);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "The build with a user keep rule should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("_GeneratePostTrimTrimmableTypeMapJavaSources");
			Assert.IsTrue (File.Exists (javaPeer), "A user keep rule must prevent pre-javac pruning.");
			dexFiles = Directory.GetFiles (dexDirectory, "classes*.dex");
			Assert.IsTrue (
				dexFiles.Any (dex => DexUtils.ContainsClass (originalDescriptor, dex, AndroidSdkPath)),
				"R8 should keep the Java peer named by the user's rule.");

			var inputSet = File.ReadAllLines (builder.Output.GetIntermediaryPath (Path.Combine (intermediatePath, "post-trim-java-input-set.txt")));
			Assert.IsTrue (
				inputSet.Any (line => line.StartsWith (useProperty ? "proguard-property:" : "proguard-item:", StringComparison.Ordinal)),
				"The post-trim input set must record the user ProGuard input that changes pruning.");
		}

		[TestMethod]
		public void Build_RemovesUnusedCoreClrRuntimeProviders ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: false)) {
				return;
			}

			var receiver = new BuildItem.Source ("RemoteReceiver.cs") {
				TextContent = () => """
					using Android.Content;

					[BroadcastReceiver (Process = ":remote", Name = "example.RemoteReceiver")]
					public class RemoteReceiver : BroadcastReceiver
					{
						public override void OnReceive (Context context, Intent intent) { }
					}
					""",
			};
			var proj = new XamarinAndroidApplicationProject {
				Sources = { receiver },
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "The initial build should succeed.");
			var provider = builder.Output.GetIntermediaryPath (Path.Combine ("android", "src", "mono", "MonoRuntimeProvider_1.java"));
			var providerClass = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes", "mono", "MonoRuntimeProvider_1.class"));
			Assert.IsTrue (File.Exists (provider));
			Assert.IsTrue (File.Exists (providerClass));

			var receiverSource = receiver.TextContent ();
			receiver.TextContent = () => receiverSource.Replace ("Process = \":remote\", ", "");
			proj.Touch ("RemoteReceiver.cs");
			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "The incremental build should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("_CompileJava");
			Assert.IsFalse (File.Exists (provider));
			Assert.IsFalse (File.Exists (providerClass));

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "The unchanged build should succeed.");
			builder.Output.AssertTargetIsSkipped ("_CompileJava");
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_PublishTrimmed_IncrementalChangesAvoidUnnecessaryJavaWork ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty ("PublishTrimmed", "true");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "First build should have succeeded.");

			var linkedJavaDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "linked-java"));
			var linkedJavaBefore = Directory.GetFiles (linkedJavaDirectory, "*.java", SearchOption.AllDirectories)
				.ToDictionary (
					path => Path.GetRelativePath (linkedJavaDirectory, path),
					path => (Hash: ComputeFileHash (path), WriteTime: File.GetLastWriteTimeUtc (path)),
					StringComparer.Ordinal);
			Assert.IsNotEmpty (linkedJavaBefore, "First build should have generated post-trim Java sources.");

			var updatedMainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				"System.Console.WriteLine (\"Managed-only incremental change.\");");
			Assert.AreNotEqual (proj.DefaultMainActivity, updatedMainActivity, "Test setup should update the managed MainActivity body.");
			proj.MainActivity = updatedMainActivity;
			proj.Touch ("MainActivity.cs");

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "Managed-only rebuild should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_GeneratePostTrimTrimmableTypeMapJavaSources");
			builder.Output.AssertTargetIsNotSkipped ("_RemoveRegisterAttributeCoreClr");
			builder.Output.AssertTargetIsSkipped ("_CompileJava");
			builder.Output.AssertTargetIsSkipped ("_CompileToDalvik");

			var linkedJavaAfter = Directory.GetFiles (linkedJavaDirectory, "*.java", SearchOption.AllDirectories)
				.ToDictionary (
					path => Path.GetRelativePath (linkedJavaDirectory, path),
					path => (Hash: ComputeFileHash (path), WriteTime: File.GetLastWriteTimeUtc (path)),
					StringComparer.Ordinal);
			Assert.AreSequenceEqual (linkedJavaBefore.Keys, linkedJavaAfter.Keys, SequenceOrder.InAnyOrder, "A managed method-body change should not alter the JCW set.");
			foreach (var pair in linkedJavaBefore) {
				var current = linkedJavaAfter [pair.Key];
				Assert.IsTrue (pair.Value.Hash.SequenceEqual (current.Hash), $"{pair.Key} content should be unchanged.");
				Assert.AreEqual (pair.Value.WriteTime, current.WriteTime, $"{pair.Key} timestamp should remain stable.");
			}

			var acwMap = builder.Output.GetIntermediaryPath ("acw-map.txt");
			var applicationRegistration = builder.Output.GetIntermediaryPath (Path.Combine ("android", "src", "net", "dot", "android", "ApplicationRegistration.java"));
			var postTrimAcwMap = ComputeFileHash (acwMap);
			var postTrimApplicationRegistration = ComputeFileHash (applicationRegistration);

			var updatedManifest = proj.AndroidManifest.Replace (
				"</manifest>",
				"<uses-permission android:name=\"android.permission.CAMERA\" /></manifest>");
			Assert.AreNotEqual (proj.AndroidManifest, updatedManifest, "Test setup should update AndroidManifest.xml.");
			proj.AndroidManifest = updatedManifest;
			proj.Touch ("Properties\\AndroidManifest.xml");

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true), "Manifest-only rebuild should have succeeded.");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateTrimmableTypeMap");
			builder.Output.AssertTargetIsSkipped ("_GeneratePostTrimTrimmableTypeMapJavaSources");
			builder.Output.AssertTargetIsNotSkipped ("_GenerateJavaStubs");
			builder.Output.AssertTargetIsSkipped ("_RemoveRegisterAttributeCoreClr");
			builder.Output.AssertTargetIsSkipped ("_CompileJava");
			builder.Output.AssertTargetIsSkipped ("_CompileToDalvik");
			Assert.IsTrue (postTrimAcwMap.SequenceEqual (ComputeFileHash (acwMap)), "The pre-trim pass should not overwrite the linked acw-map.txt.");
			Assert.IsTrue (
				postTrimApplicationRegistration.SequenceEqual (ComputeFileHash (applicationRegistration)),
				"The pre-trim pass should not overwrite the linked ApplicationRegistration.java.");

			var mergedManifest = builder.Output.GetIntermediaryPath (Path.Combine ("android", "AndroidManifest.xml"));
			Assert.Contains ("android.permission.CAMERA", File.ReadAllText (mergedManifest), "The manifest-only change should flow into the packaged manifest.");
		}


		[TestMethod]
		[CombinatorialData]
		public void Build_WithTrimmableTypeMap_DoesNotHitCopyIfChangedMismatch ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (runtime);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			Assert.IsFalse (
				StringAssertEx.ContainsText (builder.LastBuildOutput, "source and destination count mismatch"),
				$"{builder.BuildLogFile} should not fail with XACIC7004.");
			Assert.IsFalse (
				StringAssertEx.ContainsText (builder.LastBuildOutput, "Internal error: architecture"),
				$"{builder.BuildLogFile} should keep trimmable typemap assemblies aligned across ABIs.");
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_AssemblyStoreMappingsStayInRange ()
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			EnvironmentHelper.ReadCoreClrBootstrap (builder.Output.GetIntermediaryPath (""));
			foreach (var abi in proj.GetRuntimeIdentifiersAsAbis ()) {
				var manifestFile = builder.Output.GetIntermediaryPath (Path.Combine ("app_shared_libraries", abi, "assembly-store.so.manifest"));
				Assert.IsTrue (File.Exists (manifestFile));

				using var storeReader = new BinaryReader (File.OpenRead (Path.ChangeExtension (manifestFile, null)));
				Assert.AreEqual (0x41424158u, storeReader.ReadUInt32 ());
				storeReader.ReadUInt32 (); // format version
				uint runtimeDataCount = storeReader.ReadUInt32 ();
				var maxMappingIndex = File.ReadLines (manifestFile)
					.Select (line => Regex.Match (line, @"\bmi:(\d+)\b"))
					.Where (match => match.Success)
					.Select (match => int.Parse (match.Groups [1].Value, CultureInfo.InvariantCulture))
					.Max ();

				Assert.IsGreaterThan ((long) maxMappingIndex, (long) runtimeDataCount,
					$"{Path.GetFileName (manifestFile)} should describe enough runtime-owned slots for its mapping indices.");
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.NativeAOT)]
		[DataRow (AndroidRuntime.CoreCLR)]
		public void TrimmableTypeMap_PreservesJniOnlyConstructorThroughR8 (AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("AndroidLinkTool", "r8");
			proj.SetProperty ("_AndroidEnableTypemapR8Trimming", "true");
			proj.SetProperty ("_SkipNdkResolution", "false");
			proj.Sources.Add (new BuildItem.Source ("JniConstructorPeer.cs") {
				TextContent = () => """
					using Android.Runtime;

					namespace UnnamedProject;

					[Register ("example/JniConstructorPeer")]
					public class JniConstructorPeer : Java.Lang.Object
					{
						public JniConstructorPeer (int value) { }
					}
					""",
			});
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				"System.GC.KeepAlive (typeof (UnnamedProject.JniConstructorPeer));");
			var typeMapProguardTargets = Path.Combine (
				XABuildPaths.TopDirectory,
				"src",
				"Xamarin.Android.Build.Tasks",
				"Microsoft.Android.Sdk",
				"targets",
				"Microsoft.Android.Sdk.TypeMap.Proguard.targets");
			var buildTasksAssembly = Path.Combine (
				TestEnvironment.AndroidMSBuildDirectory,
				"net",
				"Microsoft.Android.Build.Tasks.dll");
			Assert.IsTrue (File.Exists (buildTasksAssembly));
			var directoryBuildTargets = proj.Imports.Single (import => import.Project () == "Directory.Build.targets");
			directoryBuildTargets.TextContent = () => $"""
				<Project>
				  <PropertyGroup>
				    <_MicrosoftAndroidBuildTasksAssembly>{SecurityElement.Escape (buildTasksAssembly)}</_MicrosoftAndroidBuildTasksAssembly>
				    <AfterMicrosoftNETSdkTargets>$(AfterMicrosoftNETSdkTargets);{SecurityElement.Escape (typeMapProguardTargets)}</AfterMicrosoftNETSdkTargets>
				  </PropertyGroup>
				</Project>
				""";

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var memberRules = builder.Output.GetIntermediaryPath (
				Path.Combine ("proguard", "proguard_typemap_members.cfg"));
			if (runtime == AndroidRuntime.CoreCLR) {
				Assert.IsTrue (File.Exists (memberRules));
				Assert.Contains ("-keepclassmembers,includedescriptorclasses class example.JniConstructorPeer { public protected *; native <methods>; }", File.ReadAllText (memberRules));
			} else {
				Assert.IsFalse (File.Exists (memberRules));
			}

			var dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (File.Exists (dexFile));
			Assert.IsTrue (
				DexUtils.ContainsClassWithMethod ("Lexample/JniConstructorPeer;", "<init>", "(I)V", dexFile, AndroidSdkPath),
				$"`{dexFile}` should retain the JNI-only `example.JniConstructorPeer(int)` constructor.");
		}

		[TestMethod]
		public void NativeAotTrimmableTypeMap_DoesNotExportFrameworkTypeMaps ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.NativeAOT, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var ridIntermediateDir = builder.Output.GetIntermediaryPath ("android-arm64");
			var rspFiles = Directory.GetFiles (ridIntermediateDir, "*.ilc.rsp", SearchOption.AllDirectories);
			Assert.IsNotEmpty (rspFiles, $"{ridIntermediateDir} should contain an ILC response file.");

			var rspText = File.ReadAllText (rspFiles [0]);
			// Release merges Java.Interop's remaining peer aliases into the Mono.Android typemap.
			Assert.DoesNotContain ("_Java.Interop.TypeMap.dll", rspText);
			Assert.Contains ("_Mono.Android.TypeMap.dll", rspText);
			Assert.DoesNotContain ("--generateunmanagedentrypoints:_Java.Interop.TypeMap", rspText);
			Assert.DoesNotContain ("--generateunmanagedentrypoints:_Mono.Android.TypeMap", rspText);
			Assert.Contains ($"--generateunmanagedentrypoints:_{proj.ProjectName}.TypeMap", rspText);
		}

		[TestMethod]
		[CombinatorialData]
		public void TrimmableTypeMap_PackagesAndroidJavaProxyThrowable (
			[CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (runtime);

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android", "bin", "classes.dex"));
			Assert.IsTrue (File.Exists (dexFile));
			Assert.IsTrue (
				DexUtils.ContainsClassWithMethod ("Landroid/runtime/JavaProxyThrowable;", "<init>", "(Ljava/lang/String;)V", dexFile, AndroidSdkPath),
				$"`{dexFile}` should include `android.runtime.JavaProxyThrowable`.");
			Assert.IsFalse (DexUtils.ContainsClass ("Lnet/dot/jni/internal/JavaProxyThrowable;", dexFile, AndroidSdkPath));
			Assert.IsFalse (DexUtils.ContainsClass ("Lnet/dot/jni/internal/JavaProxyObject;", dexFile, AndroidSdkPath));
		}

		[TestMethod]
		public void CoreClrTrimmableTypeMap_PackagesReadyToRunTypeMap ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty ("RuntimeIdentifier", "android-arm64");
			proj.SetProperty ("AndroidEnableAssemblyCompression", "false");

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var r2rTypeMap = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "R2R", "_Microsoft.Android.TypeMaps.dll"));
			Assert.IsTrue (File.Exists (r2rTypeMap), "ReadyToRun should compile the generated TypeMap entry assembly.");
			using (var r2rStream = File.OpenRead (r2rTypeMap)) {
				using var r2rReader = new System.Reflection.PortableExecutable.PEReader (r2rStream);
				Assert.IsTrue (
					r2rReader.PEHeaders.CorHeader.ManagedNativeHeaderDirectory.Size > 0,
					"ReadyToRun output for _Microsoft.Android.TypeMaps.dll should have a managed native header.");
			}

			var apk = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath, "android-arm64", $"{proj.PackageName}-Signed.apk");
			Assert.IsTrue (File.Exists (apk));

			var helper = new ArchiveAssemblyHelper (apk, useAssemblyStores: true);
			var packagedTypeMapEntries = helper.ListArchiveContents ("lib/", arch: AndroidTargetArch.Arm64)
				.Where (entry => entry.StartsWith ("lib/arm64-v8a/lib__", StringComparison.Ordinal) &&
					entry.EndsWith (".dll.so", StringComparison.Ordinal) &&
					entry.Contains ("TypeMap", StringComparison.Ordinal))
				.ToArray ();
			Assert.AreEqual (
				packagedTypeMapEntries.Distinct ().Count (),
				packagedTypeMapEntries.Length,
				"TypeMap assemblies should be packaged only once; do not include both linked IL and ReadyToRun copies.");
			Assert.AreEqual (
				1,
				packagedTypeMapEntries.Count (entry => entry == "lib/arm64-v8a/lib__Microsoft.Android.TypeMaps.dll.so"),
				"_Microsoft.Android.TypeMaps.dll should be packaged only once.");

			Assert.IsTrue (helper.Exists ("assemblies/arm64-v8a/_Microsoft.Android.TypeMaps.dll"), "_Microsoft.Android.TypeMaps.dll should exist in the APK.");
			using (var packagedTypeMap = helper.ReadEntry ("assemblies/arm64-v8a/_Microsoft.Android.TypeMaps.dll", AndroidTargetArch.Arm64)) {
				Assert.IsNotNull (packagedTypeMap, "_Microsoft.Android.TypeMaps.dll should be readable from the APK.");
				using var packagedReader = new System.Reflection.PortableExecutable.PEReader (packagedTypeMap);
				Assert.IsTrue (
					packagedReader.PEHeaders.CorHeader.ManagedNativeHeaderDirectory.Size > 0,
					"Packaged _Microsoft.Android.TypeMaps.dll should be the ReadyToRun image, not the linked IL image.");
			}
		}

		[TestMethod]
		public void ReleaseCoreClrTrimmableTypeMap_SupportsExplicitDynamicCodeSupportOff ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var dynamicCodeDisabledTrimmable = BuildDynamicCodeSupportProfile (dynamicCodeSupport: false);

			using var runtimeConfigJson = JsonDocument.Parse (dynamicCodeDisabledTrimmable.RuntimeConfig);
			Assert.IsTrue (
				runtimeConfigJson.RootElement.TryGetProperty ("runtimeOptions", out var runtimeOptions),
				"runtimeconfig.json should include runtimeOptions.");
			Assert.IsTrue (
				runtimeOptions.TryGetProperty ("configProperties", out var configProperties),
				"runtimeconfig.json should include runtimeOptions.configProperties.");
			Assert.IsTrue (
				configProperties.TryGetProperty ("System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported", out var dynamicCodeSupportProperty),
				"runtimeconfig.json should include RuntimeFeature.IsDynamicCodeSupported.");
			Assert.IsFalse (
				dynamicCodeSupportProperty.GetBoolean (),
				"trimmable typemap builds should honor explicit DynamicCodeSupport=false.");
		}

		[TestMethod]
		public void ReleaseCoreClrTrimmableTypeMap_SingleRuntimeIdentifier_PackagesLinkedOrReadyToRunTypeMapAssemblies ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				PackageName = "com.xamarin.typemapcomparison",
				ProjectName = "TypemapComparison",
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			proj.SetProperty ("AndroidPackageFormat", "apk");
			proj.SetProperty ("AndroidEnableAssemblyCompression", "false");
			proj.SetProperty (KnownProperties.AndroidLinkTool, "r8");
			proj.SetProperty ("TrimMode", "full");

			using var builder = CreateApkBuilder (Path.Combine ("temp", $"TypemapComparison_trimmable_single_rid_{Guid.NewGuid ():N}"));
			Assert.IsTrue (builder.Build (proj), "trimmable single-RID build should have succeeded.");

			var apkDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath);
			var apkPath = Directory.GetFiles (apkDirectory, "*-Signed.apk", SearchOption.AllDirectories).Single ();
			var typeMapDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "typemap"));
			var linkedAssemblyDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "linked"));
			var readyToRunAssemblyDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "R2R"));
			var javaSourceDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "typemap", "linked-java"));
			var dexFile = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "android", "bin", "classes.dex"));
			var acwMapPath = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "acw-map.txt"));
			var proguardPrimaryPath = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "proguard", "proguard_project_primary.cfg"));

			Assert.IsTrue (Directory.Exists (typeMapDirectory), "trimmable build should generate typemap assemblies.");
			Assert.IsTrue (Directory.Exists (linkedAssemblyDirectory), "Release trimmable build should run ILLink.");

			var generatedTypeMapAssemblies = Directory.GetFiles (typeMapDirectory, "*.dll")
				.Where (IsTypeMapAssemblyPath)
				.ToDictionary (Path.GetFileName, StringComparer.Ordinal);
			var linkedTypeMapAssemblies = Directory.GetFiles (linkedAssemblyDirectory, "*.dll")
				.Where (IsTypeMapAssemblyPath)
				.ToDictionary (Path.GetFileName, StringComparer.Ordinal);
			var expectedPackagedTypeMapAssemblies = linkedTypeMapAssemblies.ToDictionary (
				pair => pair.Key,
				pair => File.Exists (Path.Combine (readyToRunAssemblyDirectory, pair.Key))
					? Path.Combine (readyToRunAssemblyDirectory, pair.Key)
					: pair.Value,
				StringComparer.Ordinal);
			var postLinkModifiedTypeMapAssemblies = expectedPackagedTypeMapAssemblies
				.Where (pair => generatedTypeMapAssemblies.TryGetValue (pair.Key, out var generatedPath) && !FileContentsAreEqual (generatedPath, pair.Value))
				.OrderBy (pair => pair.Key, StringComparer.Ordinal)
				.ToArray ();
			Assert.IsNotEmpty (postLinkModifiedTypeMapAssemblies, "Test setup should include typemap assemblies changed by ILLink or ReadyToRun.");

			var packagedAssemblyNames = ReadPackagedManagedAssemblyNames (apkPath, AndroidTargetArch.Arm64);
			var packagedUnexpectedTypeMapAssemblies = packagedAssemblyNames
				.Where (IsTypeMapAssemblyName)
				.Except (expectedPackagedTypeMapAssemblies.Keys, StringComparer.Ordinal)
				.OrderBy (name => name, StringComparer.Ordinal)
				.ToArray ();
			Assert.IsEmpty (
				packagedUnexpectedTypeMapAssemblies,
				$"{apkPath} should package post-link typemap assemblies, not generated typemap assemblies absent from ILLink output.");
			var helper = new ArchiveAssemblyHelper (apkPath, useAssemblyStores: true);
			foreach (var pair in postLinkModifiedTypeMapAssemblies) {
				using var packagedAssembly = helper.ReadEntry ($"assemblies/arm64-v8a/{pair.Key}", AndroidTargetArch.Arm64);
				Assert.IsNotNull (packagedAssembly, $"{pair.Key} should be packaged in the APK.");
				var expectedHash = ComputeFileHash (pair.Value);
				var packagedHash = ComputeHash (packagedAssembly);
				Assert.IsTrue (
					expectedHash.SequenceEqual (packagedHash),
					$"{apkPath} should package post-link typemap assembly {pair.Key} from {pair.Value}, not the generated pre-link copy.");
			}

			AssertPostTrimR8InputsExcludeDeadFrameworkImplementor (dexFile, javaSourceDirectory, acwMapPath, proguardPrimaryPath);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void ReleaseCoreClrTrimmableTypeMap_RemovesUnreferencedBindingOutputs (bool readyToRun)
		{
			const string removedTypeMap = "_RemovedBinding.TypeMap.dll";
			var testRoot = Path.Combine ("temp", TestName);
			var binding = new XamarinAndroidLibraryProject {
				IsRelease = true,
				ProjectName = "RemovedBinding",
				Sources = {
					new BuildItem.Source ("RemovedPeer.cs") {
						TextContent = () => """
							namespace RemovedBinding {
								[Android.Runtime.Register ("com/example/RemovedPeer")]
								public class RemovedPeer : Java.Lang.Object { }
							}
							""",
					},
				},
			};
			binding.SetRuntime (AndroidRuntime.CoreCLR);
			using var bindingBuilder = CreateDllBuilder (Path.Combine (testRoot, binding.ProjectName), cleanupAfterSuccessfulBuild: false);
			Assert.IsTrue (bindingBuilder.Build (binding), "The binding should build.");

			var app = new XamarinAndroidApplicationProject { IsRelease = true };
			app.SetRuntime (AndroidRuntime.CoreCLR);
			app.SetRuntimeIdentifiers (["arm64-v8a", "x86_64"]);
			app.SetProperty ("PublishReadyToRun", readyToRun.ToString ());
			var reference = new BuildItem.ProjectReference ($"..\\{binding.ProjectName}\\{binding.ProjectName}.csproj", binding.ProjectName, binding.ProjectGuid);
			app.References.Add (reference);
			app.MainActivity = app.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}", "System.GC.KeepAlive (new RemovedBinding.RemovedPeer ());");

			using var builder = CreateApkBuilder (Path.Combine (testRoot, app.ProjectName));
			Assert.IsTrue (builder.Build (app), "The app should build with the binding.");
			var apk = FindOutputFile (builder, app, $"{app.PackageName}-Signed.apk");
			var architectures = new [] { AndroidTargetArch.Arm64, AndroidTargetArch.X86_64 };
			foreach (var arch in architectures) {
				Assert.Contains (removedTypeMap, ReadPackagedManagedAssemblyNames (apk, arch).ToArray ());
			}
			foreach (var rid in app.GetRuntimeIdentifiers ()) {
				Assert.IsTrue (File.Exists (builder.Output.GetIntermediaryPath (Path.Combine (rid, "linked", removedTypeMap))));
				if (readyToRun) {
					Assert.IsTrue (File.Exists (builder.Output.GetIntermediaryPath (Path.Combine (rid, "R2R", removedTypeMap))));
				}
			}

			app.References.Remove (reference);
			app.MainActivity = app.DefaultMainActivity;
			app.Touch ("MainActivity.cs");
			Assert.IsTrue (builder.Build (app, doNotCleanupOnUpdate: true), "Removing the binding should build incrementally.");
			var inventory = File.ReadAllLines (builder.Output.GetIntermediaryPath (Path.Combine ("typemap", "typemap-assemblies.txt")))
				.Select (Path.GetFileName).ToArray ();
			Assert.DoesNotContain (removedTypeMap, inventory);
			var incrementalTypeMaps = new Dictionary<AndroidTargetArch, string []> ();
			foreach (var arch in architectures) {
				var typeMaps = ReadPackagedManagedAssemblyNames (apk, arch).Where (IsTypeMapAssemblyName).ToArray ();
				Assert.DoesNotContain (removedTypeMap, typeMaps, "Removed bindings must not leave packaged typemaps.");
				Assert.AreSequenceEqual (inventory, typeMaps, SequenceOrder.InAnyOrder, "Only current typemap assemblies should be packaged.");
				incrementalTypeMaps.Add (arch, typeMaps);
			}
			foreach (var rid in app.GetRuntimeIdentifiers ()) {
				foreach (var directory in new [] { "linked", "R2R" }) {
					Assert.IsFalse (File.Exists (builder.Output.GetIntermediaryPath (Path.Combine (rid, directory, removedTypeMap))),
						"Obsolete intermediate typemap images should be removed.");
				}
			}

			Assert.IsTrue (builder.Build (app, doNotCleanupOnUpdate: true, saveProject: false), "A no-change rebuild should succeed.");
			foreach (var arch in architectures) {
				Assert.AreSequenceEqual (incrementalTypeMaps [arch], ReadPackagedManagedAssemblyNames (apk, arch).Where (IsTypeMapAssemblyName).ToArray (), SequenceOrder.InAnyOrder);
			}
			Assert.IsTrue (builder.Clean (app, doNotCleanupOnUpdate: true));
			Assert.IsTrue (builder.Build (app, doNotCleanupOnUpdate: true), "A clean build without the binding should succeed.");
			foreach (var arch in architectures) {
				Assert.AreSequenceEqual (incrementalTypeMaps [arch], ReadPackagedManagedAssemblyNames (apk, arch).Where (IsTypeMapAssemblyName).ToArray (), SequenceOrder.InAnyOrder, "Clean and incremental builds should package the same typemap inventory.");
			}
		}

		[TestMethod]
		public void ReleaseCoreClrTrimmableTypeMap_TrimsUnusedBindingListenerImplementors ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var testRoot = Path.Combine ("temp", $"{TestName}_{Guid.NewGuid ():N}");
			var binding = new XamarinAndroidBindingProject {
				IsRelease = true,
				ProjectName = "ListenerBinding",
				AndroidClassParser = "class-parse",
			};
			binding.SetRuntime (AndroidRuntime.CoreCLR);

			var javaRoot = Path.Combine (Root, testRoot, "java");
			var javaSource = Path.Combine ("com", "example", "listener", "Widget.java");
			Directory.CreateDirectory (Path.Combine (javaRoot, Path.GetDirectoryName (javaSource) ?? ""));
			binding.Jars.Add (new AndroidItem.EmbeddedJar (Path.Combine ("java", "listener.jar")) {
				BinaryContent = new JarContentBuilder {
					BaseDirectory = javaRoot,
					JarFileName = "listener.jar",
					JavaSourceFileName = javaSource,
					JavaSourceText = """
						package com.example.listener;

						public class Widget {
							public interface OnChangedListener {
								void onChanged ();
							}

							public void setOnChangedListener (OnChangedListener listener) {
							}
						}
						""",
				}.Build,
			});

			using var bindingBuilder = CreateDllBuilder (Path.Combine (testRoot, binding.ProjectName));
			Assert.IsTrue (bindingBuilder.Build (binding), "Listener binding build should have succeeded.");

			foreach (bool useListener in new [] { false, true }) {
				var app = new XamarinAndroidApplicationProject {
					IsRelease = true,
					PackageName = useListener ? "com.xamarin.listenerused" : "com.xamarin.listenerunused",
					ProjectName = useListener ? "ListenerUsed" : "ListenerUnused",
				};
				app.SetRuntime (AndroidRuntime.CoreCLR);
				app.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
				app.SetProperty ("AndroidPackageFormat", "apk");
				app.SetProperty (KnownProperties.AndroidLinkTool, "r8");
				app.SetProperty ("TrimMode", "full");
				app.SetProperty ("PublishReadyToRun", "false");
				app.References.Add (new BuildItem.ProjectReference ($"..\\{binding.ProjectName}\\{binding.ProjectName}.csproj", binding.ProjectName, binding.ProjectGuid));
				if (useListener) {
					app.MainActivity = app.DefaultMainActivity.Replace (
						"//${AFTER_ONCREATE}",
						"""
									var widget = new Com.Example.Listener.Widget ();
									widget.Changed += (sender, args) => { };
						""");
				}

				using var builder = CreateApkBuilder (Path.Combine (testRoot, app.ProjectName));
				Assert.IsTrue (builder.Build (app), $"{app.ProjectName} build should have succeeded.");

				var linkedDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "linked"));
				var linkedBinding = Path.Combine (linkedDirectory, $"{binding.ProjectName}.dll");
				var javaDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "typemap", "linked-java"));
				var implementorJava = Path.Combine (javaDirectory, "mono", "com", "example", "listener", "Widget_OnChangedListenerImplementor.java");
				var acwMapPath = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "acw-map.txt"));
				var proguardPath = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "proguard", "proguard_project_references.cfg"));
				var dexPath = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "android", "bin", "classes.dex"));

				Assert.AreEqual (
					useListener,
					AssemblyContainsType (linkedBinding, "Com.Example.Listener.Widget/IOnChangedListenerImplementor"),
					$"{app.ProjectName} linked managed output should {(useListener ? "retain" : "trim")} the listener implementor.");
				Assert.AreEqual (
					useListener,
					File.Exists (implementorJava),
					$"{app.ProjectName} post-trim Java output should {(useListener ? "retain" : "trim")} the listener implementor.");
				AssertFileContains (
					acwMapPath,
					"IOnChangedListenerImplementor",
					useListener,
					$"{app.ProjectName} ACW map");
				AssertFileContains (
					proguardPath,
					"mono.com.example.listener.Widget_OnChangedListenerImplementor",
					useListener,
					$"{app.ProjectName} ProGuard configuration");
				Assert.AreEqual (
					useListener,
					DexUtils.ContainsClass ("Lmono/com/example/listener/Widget_OnChangedListenerImplementor;", dexPath, AndroidSdkPath),
					$"{app.ProjectName} DEX should {(useListener ? "retain" : "trim")} the listener implementor.");
			}
		}

		[TestMethod]
		public void ReleaseCoreClrTrimmableTypeMap_UsesExternalJavaRoots ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.CoreCLR, release: true)) {
				return;
			}

			var app = new XamarinAndroidApplicationProject {
				IsRelease = true,
				PackageName = "com.xamarin.externaljavaroots",
				ProjectName = "ExternalJavaRoots",
			};
			app.SetRuntime (AndroidRuntime.CoreCLR);
			app.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			app.SetProperty ("AndroidPackageFormat", "apk");
			app.SetProperty ("TrimMode", "full");
			app.SetProperty ("PublishReadyToRun", "false");
			app.Sources.Add (new BuildItem.Source ("Views.cs") {
				TextContent = () => """
					using Android.Content;
					using Android.Runtime;
					using Android.Util;
					using Android.Views;

					namespace ExternalJavaRoots;

					public class LayoutOnlyView : View
					{
						public LayoutOnlyView (Context context, IAttributeSet attributes) : base (context, attributes)
						{
						}
					}

					[Register ("com.example.RegisteredLayoutOnlyView")]
					public class RegisteredLayoutOnlyView : View
					{
						public RegisteredLayoutOnlyView (Context context, IAttributeSet attributes) : base (context, attributes)
						{
						}
					}

					public class UnusedView : View
					{
						public UnusedView (Context context) : base (context)
						{
						}
					}
					""",
			});
			app.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\layout\\layout_only.xml") {
				TextContent = () => """
					<?xml version="1.0" encoding="utf-8"?>
					<ExternalJavaRoots.LayoutOnlyView
						xmlns:android="http://schemas.android.com/apk/res/android"
						android:layout_width="match_parent"
						android:layout_height="match_parent" />
					""",
			});
			app.AndroidResources.Add (new AndroidItem.AndroidResource ("Resources\\layout\\registered_layout_only.xml") {
				TextContent = () => """
					<?xml version="1.0" encoding="utf-8"?>
					<com.example.RegisteredLayoutOnlyView
						xmlns:android="http://schemas.android.com/apk/res/android"
						android:layout_width="match_parent"
						android:layout_height="match_parent" />
					""",
			});

			using var builder = CreateApkBuilder (Path.Combine ("temp", $"{TestName}_{Guid.NewGuid ():N}"));
			Assert.IsTrue (builder.Build (app), "External Java roots build should have succeeded.");

			var linkedApp = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "linked", $"{app.ProjectName}.dll"));
			Assert.IsTrue (AssemblyContainsType (linkedApp, "ExternalJavaRoots.LayoutOnlyView"), "The XML-only custom view should survive linking.");
			Assert.IsTrue (AssemblyContainsType (linkedApp, "ExternalJavaRoots.RegisteredLayoutOnlyView"), "The XML-only custom view referenced by its explicit Java name should survive linking.");
			Assert.IsFalse (AssemblyContainsType (linkedApp, "ExternalJavaRoots.UnusedView"), "An unreferenced ACW should be trimmed.");

			var javaDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "typemap", "linked-java"));
			Assert.IsNotEmpty (Directory.GetFiles (javaDirectory, "LayoutOnlyView.java", SearchOption.AllDirectories));
			Assert.IsNotEmpty (Directory.GetFiles (javaDirectory, "RegisteredLayoutOnlyView.java", SearchOption.AllDirectories));
			Assert.IsEmpty (Directory.GetFiles (javaDirectory, "UnusedView.java", SearchOption.AllDirectories));
		}

		[TestMethod]
		[TestCategory ("SmokeTests")]
		public void TrimmableTypeMap_PreserveLists_ArePackagedInSdk ()
		{
			foreach (var file in new [] {
				"Trimmable.CoreCLR.xml",
				"System.Private.CoreLib.xml",
			}) {
				var path = Path.Combine (TestEnvironment.DotNetPreviewAndroidSdkDirectory, "PreserveLists", file);
				Assert.IsTrue (File.Exists (path), $"{path} should exist in the SDK pack.");
			}
		}

		[TestMethod]
		public void TrimmableTypeMap_ReferencePack_DoesNotShipLegacyPlatformJcws ()
		{
			var referenceDirectory = TestEnvironment.MonoAndroidFrameworkDirectory;
			Assert.IsFalse (File.Exists (Path.Combine (referenceDirectory, "mono.android.jar")));
			Assert.IsFalse (File.Exists (Path.Combine (referenceDirectory, "mono.android.dex")));
		}

		[TestMethod]
		public void TrimmableTypeMap_RuntimeArtifacts_ArePackagedInSdk ()
		{
			var toolsDir = TestEnvironment.AndroidMSBuildDirectory;

			foreach (var file in new [] {
				"java_runtime_trimmable.jar",
				"java_runtime_trimmable.dex",
			}) {
				Assert.IsTrue (File.Exists (Path.Combine (toolsDir, file)), $"{file} should exist in the SDK pack.");
			}

			foreach (var file in new [] {
				"java_runtime.jar",
				"java_runtime.dex",
				"java_runtime_fastdev.jar",
				"java_runtime_fastdev.dex",
				"java_runtime_clr.jar",
				"java_runtime_clr.dex",
				"java_runtime_fastdev_clr.jar",
				"java_runtime_fastdev_clr.dex",
			}) {
				Assert.IsFalse (File.Exists (Path.Combine (toolsDir, file)), $"{file} should not exist in the SDK pack.");
			}

			using var runtimeJar = ZipFile.OpenRead (Path.Combine (toolsDir, "java_runtime_trimmable.jar"));
			foreach (var entry in new [] {
				"mono/android/Runtime.class",
				"mono/android/IGCUserPeer.class",
				"mono/android/GCUserPeer.class",
				"mono/MonoPackageManager.class",
				"mono/NativeLibraryHelper.class",
			}) {
				Assert.IsNotNull (runtimeJar.GetEntry (entry), $"{entry} must remain in the runtime JAR.");
			}
			foreach (var entry in new [] {
				"mono/android/DebugRuntime.class",
				"mono/android/BuildConfig.class",
				"mono/android/app/XamarinAndroidEnvironmentVariables.class",
				"mono/MonoPackageManager_Resources.class",
				"net/dot/android/ApplicationRegistration.class",
				"classes.dex",
			}) {
				Assert.IsNull (runtimeJar.GetEntry (entry), $"{entry} must not be packaged in the runtime JAR.");
			}
		}

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void FullTrim_PreservesExplicitExportsWithoutManagedCallers (AndroidRuntime runtime)
		{
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var app = new XamarinAndroidApplicationProject {
				IsRelease = true,
				ProjectName = "JavaOnlyExports",
			};
			app.SetRuntime (runtime);
			app.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			app.SetProperty ("TrimMode", "full");
			app.SetProperty ("PublishReadyToRun", "false");
			app.SetProperty (KnownProperties.AndroidLinkTool, "r8");
			app.SetProperty ("AndroidR8ObfuscationMode", "disabled");
			app.SetProperty ("_AndroidEnableTypemapR8Trimming", "true");
			if (runtime == AndroidRuntime.NativeAOT) {
				app.SetProperty ("_SkipNdkResolution", "false");
			}
			app.Sources.Add (new BuildItem.Source ("Exports.cs") {
				TextContent = () => """
					using Android.Runtime;
					using Java.Interop;

					namespace JavaOnlyExports;

					[Register ("example.MethodPeer")]
					public class MethodPeer : Java.Lang.Object
					{
						int value;
						public MethodPeer () { value = 42; }
						public MethodPeer (int value) { this.value = value; }
						[Export ("getValue")]
						public int GetValue () => value;
						[Export ("echo")]
						public string Echo (string text) => text + "!";
						public int UnusedMethod () => -1;
					}

					[Register ("example.FieldPeer")]
					public class FieldPeer : Java.Lang.Object
					{
						[ExportField ("VALUE")]
						public static int InitialValue ()
						{
							System.Console.WriteLine ("Initializing exported field");
							return 43;
						}
						public int UnusedMethod () => -1;
					}

					[Register ("example.ConstructorPeer")]
					public class ConstructorPeer : Java.Lang.Object
					{
						[Export (".ctor", SuperArgumentsString = "")]
						public ConstructorPeer (int value) { }
					}

					[Register ("example.UnusedPeer")]
					public class UnusedPeer : Java.Lang.Object { }

					[Register ("example.InheritedPeer")]
					public class InheritedPeer : MethodPeer { }
					""",
			});
			app.AndroidJavaSources.Add (new AndroidItem.AndroidJavaSource ("example/JavaCaller.java") {
				Encoding = Encoding.ASCII,
				Metadata = { { "Bind", "False" } },
				TextContent = () => """
					package example;
					public class JavaCaller {
					    public static int run() {
					        new ConstructorPeer(42);
					        return new MethodPeer().getValue() + new MethodPeer(41).getValue() + FieldPeer.VALUE;
					    }
					}
					""",
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (app), "Java-only exports should survive full trimming.");

			var keys = File.ReadAllLines (builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "typemap.keys.txt")));
			Assert.ContainsAll (new [] { "example/MethodPeer", "example/FieldPeer", "example/ConstructorPeer" }, keys,
				"Exported peers must have surviving typemap entries, including in the NativeAOT object.");
			Assert.DoesNotContain ("example/UnusedPeer", keys);
			Assert.DoesNotContain ("example/InheritedPeer", keys);
			var dex = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "android", "bin", "classes.dex"));
			Assert.IsTrue (DexUtils.ContainsClassWithMethod ("Lexample/MethodPeer;", "getValue", "()I", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClassWithMethod ("Lexample/MethodPeer;", "echo", "(Ljava/lang/String;)Ljava/lang/String;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClass ("Lexample/FieldPeer;", dex, AndroidSdkPath));
			Assert.IsTrue (DexUtils.ContainsClassWithMethod ("Lexample/ConstructorPeer;", "<init>", "(I)V", dex, AndroidSdkPath));

			if (runtime == AndroidRuntime.CoreCLR) {
				var linkedApp = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "linked", $"{app.ProjectName}.dll"));
				using var assembly = AssemblyDefinition.ReadAssembly (linkedApp);
				var methodPeer = assembly.MainModule.GetType ("JavaOnlyExports.MethodPeer");
				Assert.IsNotNull (methodPeer);
				Assert.ContainsAll (new [] { "GetValue", "Echo" }, methodPeer.Methods.Select (method => method.Name).ToArray ());
				Assert.AreEqual (2, methodPeer.Methods.Count (method => method.IsConstructor && !method.IsStatic),
					"Both Java-visible constructors should survive.");
				Assert.IsFalse (methodPeer.Methods.Any (method => method.Name == "UnusedMethod"));
				var fieldPeer = assembly.MainModule.GetType ("JavaOnlyExports.FieldPeer");
				Assert.IsNotNull (fieldPeer);
				Assert.IsTrue (fieldPeer.Methods.Any (method => method.Name == "InitialValue"));
				Assert.IsFalse (fieldPeer.Methods.Any (method => method.Name == "UnusedMethod"));
				Assert.IsNotNull (assembly.MainModule.GetType ("JavaOnlyExports.ConstructorPeer"));
				Assert.IsNull (assembly.MainModule.GetType ("JavaOnlyExports.UnusedPeer"), "[Register] alone must not root a peer.");
				Assert.IsNull (assembly.MainModule.GetType ("JavaOnlyExports.InheritedPeer"), "Inherited exports must not root a derived peer.");

				var linkedJava = builder.Output.GetIntermediaryPath (Path.Combine ("android-arm64", "typemap", "linked-java", "example"));
				foreach (var name in new [] { "MethodPeer", "FieldPeer", "ConstructorPeer" }) {
					Assert.IsTrue (File.Exists (Path.Combine (linkedJava, name + ".java")));
				}
				var fieldJava = File.ReadAllText (Path.Combine (linkedJava, "FieldPeer.java"));
				Assert.Contains ("VALUE", fieldJava);
				Assert.Contains ("InitialValue", fieldJava);
				Assert.IsFalse (File.Exists (Path.Combine (linkedJava, "UnusedPeer.java")));
				Assert.IsFalse (File.Exists (Path.Combine (linkedJava, "InheritedPeer.java")));
			}
		}

		// T1: end-to-end build coverage for [Export] and [ExportField] under trimmable.
		// The trimmable typemap path emits a per-assembly typemap DLL and JCW Java
		// sources for user peer types. This test confirms that, for a project that
		// uses both [Export] (instance method) and [ExportField] (static getter),
		// the JCW Java file the build generates contains the expected `native`
		// method declaration AND a static field declaration referencing the field
		// initializer method. If either side regresses, the runtime would silently
		// fail to wire up the user's exports.
		[TestMethod]
		public void Build_WithExportAndExportField_GeneratesJcwAndTypeMap ()
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = false,
			};
			proj.SetRuntime (runtime);
			proj.Sources.Add (new BuildItem.Source ("ExportShapes.cs") {
				TextContent = () => @"using System;
using Java.Interop;

namespace UnnamedProject {
	class ExportShapes : Java.Lang.Object {
		[Export]
		public string EchoString (string x) => ""<"" + x + "">"";

		[ExportField (""FOO"")]
		public static int InitialFoo () => 42;
	}
}"
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var javaDir = Path.Combine (builder.Output.GetIntermediaryPath ("typemap"), "java");
			Assert.IsTrue (Directory.Exists (javaDir), "Trimmable JCW Java output directory should exist.");

			var allJavaFiles = Directory.GetFiles (javaDir, "*.java", SearchOption.AllDirectories);
			Assert.IsNotEmpty (allJavaFiles, "At least one JCW Java source file should be generated.");

			// The JCW Java file for ExportShapes lives under a crc64<hash>/ECDH directory
			// matching the CRC64 hash of the type. Search by content (one of the method
			// names that must appear in the generated source) rather than by filename
			// to avoid coupling to the hash.
			string? exportShapesJava = null;
			string? exportShapesText = null;
			foreach (var f in allJavaFiles) {
				var text = File.ReadAllText (f);
				if (text.Contains ("EchoString") && text.Contains ("InitialFoo")) {
					exportShapesJava = f;
					exportShapesText = text;
					break;
				}
			}
			Assert.IsNotNull (exportShapesJava,
				$"Could not find a generated JCW Java file referencing both EchoString and InitialFoo under {javaDir}.");
			Assert.IsNotNull (exportShapesText,
				$"Could not find a generated JCW Java file referencing both EchoString and InitialFoo under {javaDir}.");
			var javaText = exportShapesText;

			// [Export] EchoString — Java side must declare a `native` method matching
			// the C# signature (String -> String). The trimmable emitter generates
			// `public native` for instance [Export] methods.
			Assert.Contains ("native", javaText,
				"Generated JCW should contain a native method declaration for [Export].");
			Assert.Contains ("EchoString", javaText,
				"Generated JCW should contain the [Export] method name.");

			// [ExportField] FOO — Java side must declare a static field initialized
			// by calling the C# initializer method (`InitialFoo`). Without this,
			// the [ExportField] is silently dropped and Java callers see no FOO.
			Assert.Contains ("FOO", javaText,
				"Generated JCW should contain the [ExportField] declaration.");
			Assert.Contains ("InitialFoo", javaText,
				"Generated JCW should reference the [ExportField] initializer method.");

			// A per-assembly typemap DLL should be present (named after the app
			// assembly + .TypeMap suffix). We only check that *some* user typemap
			// assembly was produced — the exact name varies based on app assembly.
			var typemapDir = builder.Output.GetIntermediaryPath ("typemap");
			var typemapDlls = Directory.GetFiles (typemapDir, "*.TypeMap.dll");
			Assert.IsNotEmpty (typemapDlls, "Trimmable typemap should produce at least one *.TypeMap.dll.");
		}

		// T6: trim-warning baseline for [Export] under trimmable.
		// The trimmable [Export] code generator emits IL that reaches into
		// Mono.Android via [IgnoresAccessChecksTo] and dispatches through
		// member references built from System.Reflection.Metadata. If the
		// emitter starts producing reflection-style patterns that the trim
		// analyzer cannot track (e.g. missing [DynamicallyAccessedMembers] on
		// helper signatures), IL2xxx / IL3xxx warnings will appear pointing
		// at the generated `_<App>.TypeMap.dll` or at the user's [Export]
		// source. The baseline is: zero such warnings reference either of
		// those locations. This is a targeted assertion (not a full no-IL-warnings
		// guarantee), so unrelated framework warnings don't fail the test.
		[TestMethod]
		public void Build_WithExport_ProducesNoTrimWarningsTargetingExportCodegen ()
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("TrimMode", "full");
			proj.SetProperty ("TrimmerSingleWarn", "false");
			proj.Sources.Add (new BuildItem.Source ("ExportShapes.cs") {
				TextContent = () => @"using System;
using Java.Interop;

namespace UnnamedProject {
	class ExportShapes : Java.Lang.Object {
		[Export]
		public string EchoString (string x) => ""<"" + x + "">"";

		[ExportField (""FOO"")]
		public static int InitialFoo () => 42;
	}
}"
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			// Match actual IL2xxx and IL3xxx warning lines (trim + AOT analysis), then
			// keep only those whose message text references either the generated
			// trimmable typemap assembly or the [Export] source file.
			// The regex requires ": warning IL" to avoid matching CSC command lines
			// that mention IL codes in /nowarn switches.
			// Exclude IL2026 about ExportAttribute/ExportFieldAttribute constructors
			// themselves — those are expected (the attributes carry [RequiresUnreferencedCode]).
			var ilWarningRegex = new Regex (@":\s*warning\s+(IL[23]\d{3})\b", RegexOptions.Compiled);
			var offending = new List<string> ();
			foreach (var line in builder.LastBuildOutput) {
				if (!ilWarningRegex.IsMatch (line)) {
					continue;
				}
				if (line.Contains ("ExportAttribute", StringComparison.Ordinal)
						&& line.Contains ("RequiresUnreferencedCode", StringComparison.Ordinal)) {
					continue;
				}
				bool mentionsTypeMap = line.Contains (".TypeMap.dll", StringComparison.OrdinalIgnoreCase)
					|| line.Contains ("_Microsoft.Android.TypeMaps", StringComparison.OrdinalIgnoreCase);
				bool mentionsExportSource = line.Contains ("ExportShapes.cs", StringComparison.OrdinalIgnoreCase);
				if (mentionsTypeMap || mentionsExportSource) {
					offending.Add (line.Trim ());
				}
			}

			Assert.IsEmpty (offending,
				"Trimmable [Export] codegen should not introduce IL2xxx / IL3xxx warnings against the generated typemap " +
				"assembly or the user's [Export] source. Offending warning lines:\n  " +
				string.Join ("\n  ", offending));
		}

		[TestMethod]
		public void Build_WithTrimmableTypeMap_AbstractTypeWithProtectedCtor_Succeeds ()
		{
			if (IgnoreUnsupportedConfiguration (AndroidRuntime.NativeAOT, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.NativeAOT);
			proj.Sources.Add (new BuildItem.Source ("AbstractProvider.cs") {
				TextContent = () => @"
namespace UnnamedProject {
	public abstract class AbstractProvider : Java.Lang.Object {
		protected AbstractProvider (Android.Content.Context context) { }
		public abstract string GetData ();
	}

	public class ConcreteProvider : AbstractProvider {
		public ConcreteProvider (Android.Content.Context context) : base (context) { }
		public override string GetData () => ""hello"";
	}
}"
			});

			using var builder = CreateApkBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded — abstract types with protected ctors should not cause XAGTT7009.");
		}

		[TestMethod]
		public void DexUtils_RejectsDex041Containers ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var dexFile = Path.Combine (directory, "classes.dex");
			var header = new byte [112];
			Encoding.ASCII.GetBytes ("dex\n041\0").CopyTo (header, 0);
			File.WriteAllBytes (dexFile, header);

			Assert.ThrowsExactly<NotSupportedException> (() => DexUtils.GetClassDescriptors (dexFile));
		}

		[TestMethod]
		[DataRow ("magic-terminator")]
		[DataRow ("header-size")]
		[DataRow ("file-size")]
		[DataRow ("map-missing")]
		[DataRow ("map-section")]
		[DataRow ("string-section")]
		[DataRow ("data-section")]
		public void DexUtils_RejectsMalformedHeaders (string malformedField)
		{
			var dex = CreateMinimalDex ([(byte) 'L', (byte) 'x', (byte) ';'], utf16Length: 3);
			switch (malformedField) {
				case "magic-terminator":
					dex [7] = 1;
					break;
				case "header-size":
					WriteUInt32 (dex, 36, 111);
					break;
				case "file-size":
					WriteUInt32 (dex, 32, checked ((uint) dex.Length - 1));
					break;
				case "map-missing":
					WriteUInt32 (dex, 52, 0);
					break;
				case "map-section":
					WriteUInt32 (dex, checked ((int) ReadUInt32 (dex, 52)), uint.MaxValue);
					break;
				case "string-section":
					WriteUInt32 (dex, 56, uint.MaxValue);
					break;
				case "data-section":
					WriteUInt32 (dex, 104, uint.MaxValue);
					break;
				default:
					throw new InvalidOperationException ($"Unknown malformed DEX field '{malformedField}'.");
			}

			var dexFile = WriteDexFile (dex, malformedField);
			Assert.ThrowsExactly<InvalidDataException> (() => DexUtils.GetClassDescriptors (dexFile));
		}

		[TestMethod]
		public void DexUtils_DecodesModifiedUtf8 ()
		{
			var bmpDex = CreateMinimalDex (
				[(byte) 'L', 0xc2, 0x80, 0xe0, 0xa0, 0x80, (byte) ';'],
				utf16Length: 4);
			var nullDex = CreateMinimalDex (
				[(byte) 'L', 0xc0, 0x80, (byte) ';'],
				utf16Length: 3);
			var supplementaryDex = CreateMinimalDex (
				[(byte) 'L', (byte) 'x', (byte) '/', 0xed, 0xa0, 0x81, 0xed, 0xb0, 0x80, (byte) ';'],
				utf16Length: 6);

			Assert.AreEqual ("L\u0080\u0800;", DexUtils.GetClassDescriptors (WriteDexFile (bmpDex, "bmp")).Single ());
			Assert.AreEqual ("L\0;", DexUtils.GetClassDescriptors (WriteDexFile (nullDex, "null")).Single ());
			Assert.AreEqual ("Lx/\U00010400;", DexUtils.GetClassDescriptors (WriteDexFile (supplementaryDex, "supplementary")).Single ());
		}

		[TestMethod]
		public void DexUtils_RejectsMalformedModifiedUtf8 ()
		{
			foreach (var (name, bytes, length) in new [] {
				("raw-null", new byte [] { (byte) 'L', 0, (byte) 'x', (byte) ';' }, 4u),
				("two-byte-overlong", new byte [] { (byte) 'L', 0xc0, 0x81, (byte) ';' }, 3u),
				("two-byte-overlong-c1", new byte [] { (byte) 'L', 0xc1, 0xbf, (byte) ';' }, 3u),
				("three-byte-overlong", new byte [] { (byte) 'L', 0xe0, 0x81, 0x81, (byte) ';' }, 3u),
				("unmatched-high", new byte [] { (byte) 'L', 0xed, 0xa0, 0x81, (byte) ';' }, 3u),
				("unmatched-low", new byte [] { (byte) 'L', 0xed, 0xb0, 0x80, (byte) ';' }, 3u),
			}) {
				var dexFile = WriteDexFile (CreateMinimalDex (bytes, length), name);
				Assert.ThrowsExactly<InvalidDataException> (() => DexUtils.GetClassDescriptors (dexFile));
			}
		}

		[TestMethod]
		public void DexUtils_RejectsUnboundedDeclaredStringLength ()
		{
			var dex = CreateMinimalDex ([], uint.MaxValue);
			var dexFile = WriteDexFile (dex, "huge-string");

			Assert.ThrowsExactly<InvalidDataException> (() => DexUtils.GetClassDescriptors (dexFile));
		}

		string WriteDexFile (byte [] dex, string name)
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var path = Path.Combine (directory, name + ".dex");
			File.WriteAllBytes (path, dex);
			return path;
		}

		static byte [] CreateMinimalDex (byte [] modifiedUtf8, uint utf16Length)
		{
			var length = EncodeUnsignedLeb128 (utf16Length);
			const int stringIdsOffset = 112;
			const int typeIdsOffset = 116;
			const int classDefsOffset = 120;
			const int stringDataOffset = 152;
			int mapOffset = stringDataOffset + length.Length + modifiedUtf8.Length + 1;
			var dex = new byte [mapOffset + 16];
			Encoding.ASCII.GetBytes ("dex\n039\0").CopyTo (dex, 0);
			WriteUInt32 (dex, 32, checked ((uint) dex.Length));
			WriteUInt32 (dex, 36, 112);
			WriteUInt32 (dex, 40, 0x12345678);
			WriteUInt32 (dex, 52, checked ((uint) mapOffset));
			WriteUInt32 (dex, 56, 1);
			WriteUInt32 (dex, 60, stringIdsOffset);
			WriteUInt32 (dex, 64, 1);
			WriteUInt32 (dex, 68, typeIdsOffset);
			WriteUInt32 (dex, 96, 1);
			WriteUInt32 (dex, 100, classDefsOffset);
			WriteUInt32 (dex, 104, checked ((uint) (dex.Length - stringDataOffset)));
			WriteUInt32 (dex, 108, stringDataOffset);
			WriteUInt32 (dex, stringIdsOffset, stringDataOffset);
			length.CopyTo (dex, stringDataOffset);
			modifiedUtf8.CopyTo (dex, stringDataOffset + length.Length);
			WriteUInt32 (dex, mapOffset, 1);
			dex [mapOffset + 4] = 0x00;
			dex [mapOffset + 5] = 0x10;
			WriteUInt32 (dex, mapOffset + 8, 1);
			WriteUInt32 (dex, mapOffset + 12, checked ((uint) mapOffset));
			return dex;
		}

		static byte [] EncodeUnsignedLeb128 (uint value)
		{
			var bytes = new List<byte> ();
			do {
				byte next = (byte) (value & 0x7f);
				value >>= 7;
				if (value != 0) {
					next |= 0x80;
				}
				bytes.Add (next);
			} while (value != 0);
			return bytes.ToArray ();
		}

		static void WriteUInt32 (byte [] data, int offset, uint value)
		{
			data [offset] = (byte) value;
			data [offset + 1] = (byte) (value >> 8);
			data [offset + 2] = (byte) (value >> 16);
			data [offset + 3] = (byte) (value >> 24);
		}

		static uint ReadUInt32 (byte [] data, int offset) =>
			(uint) (
				data [offset] |
				data [offset + 1] << 8 |
				data [offset + 2] << 16 |
				data [offset + 3] << 24);

		static void AssertNoUnicodeOutputs (ProjectBuilder builder, string memberName)
		{
			var typemapDirectory = builder.Output.GetIntermediaryPath ("typemap");
			var acwMapFile = builder.Output.GetIntermediaryPath ("acw-map.txt");
			var androidSourceDirectory = builder.Output.GetIntermediaryPath (Path.Combine ("android", "src"));
			var outputs = new List<string> ();
			if (Directory.Exists (typemapDirectory)) {
				outputs.AddRange (Directory.GetFiles (typemapDirectory, "*.TypeMap.dll", SearchOption.AllDirectories));
				outputs.AddRange (Directory.GetFiles (typemapDirectory, "_Microsoft.Android.TypeMaps.dll", SearchOption.AllDirectories));
			}
			if (File.Exists (acwMapFile)) {
				outputs.Add (acwMapFile);
			}

			foreach (var javaDirectory in new [] { Path.Combine (typemapDirectory, "java"), androidSourceDirectory }) {
				if (!Directory.Exists (javaDirectory)) {
					continue;
				}
				foreach (var javaFile in Directory.GetFiles (javaDirectory, "*.java", SearchOption.AllDirectories)) {
					if (File.ReadAllText (javaFile).Contains (memberName, StringComparison.Ordinal)) {
						outputs.Add (javaFile);
					}
				}
			}
			Assert.IsEmpty (
				outputs,
				"Invalid Unicode Java names should not produce typemap assemblies, ACW maps, or partial Java output:" +
				Environment.NewLine + string.Join (Environment.NewLine, outputs)
			);
		}

		static void AssertTrimmableTypeMapOutputs (string typemapDir)
		{
			Assert.IsTrue (Directory.Exists (typemapDir));
			Assert.IsTrue (File.Exists (Path.Combine (typemapDir, "_Microsoft.Android.TypeMaps.dll")));
			Assert.IsTrue (File.Exists (Path.Combine (typemapDir, "_Mono.Android.TypeMap.dll")));

			var javaDir = Path.Combine (typemapDir, "java");
			Assert.IsTrue (Directory.Exists (javaDir), "Trimmable JCW Java output directory should exist.");

			var javaFiles = Directory.GetFiles (javaDir, "*.java", SearchOption.AllDirectories);
			Assert.IsNotEmpty (javaFiles, "At least one trimmable JCW Java source file should be generated.");
		}

		static bool AssemblyContainsType (string assemblyPath, string typeFullName)
		{
			if (!File.Exists (assemblyPath)) {
				return false;
			}

			using var assembly = AssemblyDefinition.ReadAssembly (assemblyPath);
			return ContainsType (assembly.MainModule.Types, typeFullName);
		}

		static bool ContainsType (IEnumerable<TypeDefinition> types, string typeFullName)
		{
			foreach (var type in types) {
				if (type.FullName == typeFullName || ContainsType (type.NestedTypes, typeFullName)) {
					return true;
				}
			}

			return false;
		}

		static void AssertFileContains (string path, string value, bool expected, string description)
		{
			Assert.IsTrue (File.Exists (path), $"{description} should exist.");
			var contents = File.ReadAllText (path);
			Assert.AreEqual (
				expected,
				contents.Contains (value, StringComparison.Ordinal),
				$"{description} should {(expected ? "contain" : "exclude")} '{value}'.");
		}

		DynamicCodeSupportProfile BuildDynamicCodeSupportProfile (bool? dynamicCodeSupport)
		{
			var dynamicCodeSuffix = dynamicCodeSupport.HasValue ? $"_{dynamicCodeSupport.Value.ToString ().ToLowerInvariant ()}" : "";
			var projectName = $"DynamicCodeSupport{dynamicCodeSuffix}";
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				PackageName = "com.xamarin.dynamiccodesupport",
				ProjectName = projectName,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetProperty (KnownProperties.RuntimeIdentifier, "android-arm64");
			proj.SetProperty ("AndroidPackageFormat", "apk");
			proj.SetProperty (KnownProperties.AndroidLinkTool, "r8");
			proj.SetProperty ("TrimMode", "full");
			proj.SetProperty ("PublishReadyToRun", "false");
			if (dynamicCodeSupport.HasValue) {
				proj.SetProperty ("DynamicCodeSupport", dynamicCodeSupport.Value.ToString ().ToLowerInvariant ());
			}

			using var builder = CreateApkBuilder (Path.Combine ("temp", $"{projectName}_{Guid.NewGuid ():N}"));
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var runtimeConfigPath = FindOutputFile (builder, proj, $"{proj.ProjectName}.runtimeconfig.json");
			return new DynamicCodeSupportProfile (File.ReadAllText (runtimeConfigPath));
		}

		ISet<string> ReadPackagedManagedAssemblyNames (string apkPath, AndroidTargetArch targetArch)
		{
			(var explorers, var errorMessage) = AssemblyStoreExplorer.Open (apkPath);
			Assert.IsNull (errorMessage, $"{apkPath} should contain readable assembly stores.");
			Assert.IsNotNull (explorers, $"{apkPath} should contain assembly stores.");

			var explorer = explorers.FirstOrDefault (e => e.TargetArch == targetArch);
			Assert.IsNotNull (explorer, $"{apkPath} should contain an {targetArch} assembly store.");

			return explorer.Assemblies
				.Where (a => !a.Ignore && a.Name.EndsWith (".dll", StringComparison.OrdinalIgnoreCase))
				.Select (a => a.Name)
				.ToHashSet (StringComparer.Ordinal);
		}

		void AssertPostTrimR8InputsExcludeDeadFrameworkImplementor (string dexFile, string javaSourceDirectory, string acwMapPath, string proguardPrimaryPath)
		{
			const string deadManagedType = "Android.Animation.Animator+IAnimatorListenerImplementor";
			const string deadJavaName = "Lmono/android/animation/Animator_AnimatorListenerImplementor;";
			const string deadJavaDotName = "mono.android.animation.Animator_AnimatorListenerImplementor";

			Assert.IsTrue (
				Directory.EnumerateFiles (javaSourceDirectory, "MainActivity.java", SearchOption.AllDirectories).Any (),
				"Post-trim Java source generation should keep the app activity JCW.");
			Assert.IsFalse (File.Exists (Path.Combine (javaSourceDirectory, "mono", "android", "animation", "Animator_AnimatorListenerImplementor.java")),
				"Post-trim Java source generation should not generate framework listener implementors removed by ILLink.");

			Assert.IsTrue (File.Exists (acwMapPath), "Post-trim scan should rewrite acw-map.txt for R8.");
			var acwMap = File.ReadAllText (acwMapPath);
			Assert.IsFalse (acwMap.Contains (deadManagedType, StringComparison.Ordinal), $"{acwMapPath} should be based on linked assemblies.");
			Assert.IsFalse (acwMap.Contains (deadJavaDotName, StringComparison.Ordinal), $"{acwMapPath} should not keep removed framework listener implementors.");

			Assert.IsTrue (File.Exists (proguardPrimaryPath), "R8 should generate a separate configuration for user Java sources.");
			Assert.IsFalse (
				File.ReadAllText (proguardPrimaryPath).Contains (deadJavaDotName, StringComparison.Ordinal),
				$"{proguardPrimaryPath} should not keep removed framework listener implementors.");
			var proguardDirectory = Path.GetDirectoryName (proguardPrimaryPath);
			Assert.IsNotNull (proguardDirectory);
			var references = Path.Combine (proguardDirectory, "proguard_project_references.cfg");
			var rules = File.ReadAllLines (references);
			Assert.IsNotEmpty (rules, "Retained typemap keys should provide type roots.");
			Assert.IsTrue (rules.All (line =>
				(line.StartsWith ("-keep class ", StringComparison.Ordinal) ||
				line.StartsWith ("-keep interface ", StringComparison.Ordinal) ||
				line.StartsWith ("-if interface ", StringComparison.Ordinal) ||
				line.StartsWith ("-keep,allowshrinking,allowobfuscation class * implements ", StringComparison.Ordinal)) &&
				!line.Contains ('{')),
				"Typemap ProGuard rules must contain only class, interface, and interface-implementation roots, not member rules.");
			Assert.IsFalse (rules.Any (line => line.Contains (deadJavaDotName, StringComparison.Ordinal)),
				"Retained typemap type roots should exclude trimmed framework implementors.");
			var common = File.ReadAllText (Path.Combine (proguardDirectory, "proguard_xamarin.cfg"));
			Assert.DoesNotContain ("-dontobfuscate", common);
			Assert.DoesNotContain ("-keep,allowshrinking,allowoptimization class **", common);

			Assert.IsTrue (File.Exists (dexFile), "R8 should produce classes.dex.");
			Assert.IsFalse (
				DexUtils.ContainsClass (deadJavaName, dexFile, AndroidSdkPath),
				$"{dexFile} should not contain the removed framework listener implementor.");
		}

		string FindOutputFile (ProjectBuilder builder, XamarinAndroidApplicationProject proj, string fileName)
		{
			var outputDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath);
			var files = Directory.GetFiles (outputDirectory, fileName, SearchOption.AllDirectories);
			Assert.AreEqual (1, files.Length, $"{outputDirectory} should contain one {fileName}.");
			return files [0];
		}

		bool IsTypeMapAssemblyPath (string file)
		{
			return IsTypeMapAssemblyName (Path.GetFileName (file));
		}

		bool IsTypeMapAssemblyName (string fileName)
		{
			return fileName.EndsWith (".TypeMap.dll", StringComparison.Ordinal) ||
				fileName.StartsWith ("_Microsoft.Android.TypeMap", StringComparison.Ordinal);
		}

		static bool FileContentsAreEqual (string first, string second)
		{
			return ComputeFileHash (first).SequenceEqual (ComputeFileHash (second));
		}

		static byte [] ComputeFileHash (string path)
		{
			using var stream = File.OpenRead (path);
			return ComputeHash (stream);
		}

		static byte [] ComputeHash (Stream stream)
		{
			return SHA256.HashData (stream);
		}

		sealed record DynamicCodeSupportProfile (string RuntimeConfig);
	}
}
