using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests;

[TestClass]
[TestCategory ("UsesDevice")]
// Preserve existing guest users on shared devices.
[NoClassCleanup]
public class ScopedTypeMapR8Tests : DeviceTest
{
	[TestMethod]
	public void PreservesJniMembersAndShrinksJavaOnlyDependencies ()
	{
		var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (AndroidRuntime.CoreCLR, "scopedr8")) {
			IsRelease = true,
		};
		proj.SetRuntime (AndroidRuntime.CoreCLR);
		proj.SetRuntimeIdentifiers ([DeviceAbi]);
		proj.SetProperty ("AndroidLinkTool", "r8");
		proj.SetProperty ("AndroidR8ObfuscationMode", "private-members");
		proj.SetProperty ("_AndroidEnableTypemapR8Trimming", "true");
		proj.SetProperty ("TrimMode", "full");
		proj.SetProperty ("AndroidSdkDirectory", AndroidSdkResolver.GetAndroidSdkPath ());
		proj.SetProperty ("JavaSdkDirectory", AndroidSdkResolver.GetJavaSdkPath ());
		proj.SetDefaultTargetDevice ();
		proj.AndroidJavaSources.Add (JavaSource ("ScopedBase.java", """
			package example;
			public class ScopedBase {
			    public int inheritedField = 11;
			    public static int staticField = 17;
			    public int inheritedMethod() { return 19; }
			    protected int protectedMethod() { return 23; }
			}
			"""));
		proj.AndroidJavaSources.Add (JavaSource ("ScopedContract.java", """
			package example;
			public interface ScopedContract {
			    default int defaultMethod() { return 29; }
			}
			"""));
		proj.AndroidJavaSources.Add (JavaSource ("ParentContract.java", """
			package example;
			public interface ParentContract {
			    int PARENT_VALUE = Integer.parseInt("47");
			}
			"""));
		proj.AndroidJavaSources.Add (JavaSource ("InheritedContract.java", """
			package example;
			public interface InheritedContract extends ParentContract {
			    static int ownMethod() { return 1; }
			}
			"""));
		proj.AndroidJavaSources.Add (JavaSource ("LegacyParentContract.java", """
			package example;
			public interface LegacyParentContract extends LegacyGrandParentContract {}
			""", bind: false));
		proj.AndroidJavaSources.Add (JavaSource ("LegacyGrandParentContract.java", """
			package example;
			public interface LegacyGrandParentContract {
			    int PARENT_VALUE = Integer.parseInt("53");
			}
			""", bind: false));
		proj.AndroidJavaSources.Add (JavaSource ("LegacyInheritedContract.java", """
			package example;
			public interface LegacyInheritedContract extends LegacyParentContract {}
			""", bind: false));
		proj.Imports.Add (new Import (() => "RemoveLegacyInterfaceSourcesFromR8Roots.targets") {
			TextContent = () => """
				<Project>
				  <Target Name="_RemoveLegacyInterfaceSourcesFromR8Roots" AfterTargets="_CompileJava">
				    <ItemGroup>
				      <AndroidJavaSource Remove="LegacyParentContract.java;LegacyGrandParentContract.java;LegacyInheritedContract.java" />
				    </ItemGroup>
				  </Target>
				</Project>
				""",
		});
		proj.AndroidJavaSources.Add (JavaSource ("ScopedPeer.java", """
			package example;
			public class ScopedPeer extends ScopedBase implements ScopedContract {
			    public ScopedPeer() {}
			    public int keptMethod() { return Helper.used(); }
			    public int jniOnly() { return 3; }
			    public DescriptorOnly echoDescriptor(DescriptorOnly value) { return value; }
			}
			class Helper {
			    static int used() { return 7; }
			    static int unused() { return UnusedDependency.value(); }
			}
			class UnusedDependency {
			    static int value() { return 42; }
			}
			class DescriptorOnly {}
			"""));
		var legacyBinding = new XamarinAndroidLibraryProject { ProjectName = "LegacyInterfaceBinding" };
		legacyBinding.AndroidResources.Clear ();
		legacyBinding.SetProperty ("AndroidGenerateResourceDesigner", "false");
		legacyBinding.Sources.Add (new BuildItem.Source ("LegacyInheritedContract.cs") {
			TextContent = () => """
				using Android.Runtime;
				using Java.Interop;

				namespace LegacyInterfaceBinding;

				[Register ("example/LegacyInheritedContract", DoNotGenerateAcw = true)]
				public interface ILegacyInheritedContract : IJavaObject, IJavaPeerable
				{
				}

				[Register ("mono/internal/example/LegacyInheritedContract", DoNotGenerateAcw = true)]
				public abstract class LegacyInheritedContract : Java.Lang.Object
				{
					internal LegacyInheritedContract () { }

					static readonly JniPeerMembers _members = new JniPeerMembers (
						"example/LegacyInheritedContract", typeof (LegacyInheritedContract));

					public static int ParentValue => _members.StaticFields.GetInt32Value ("PARENT_VALUE.I");
				}
				""",
		});
		proj.AddReference (legacyBinding);
		using var legacyBuilder = CreateDllBuilder (Path.Combine ("temp", TestName, legacyBinding.ProjectName));
		Assert.IsTrue (legacyBuilder.Build (legacyBinding), "The precompiled legacy binding should build.");
		var marker = "R8_SCOPED_MEMBERS_PASS " + Guid.NewGuid ().ToString ("N");
		proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
			using var peer = new Example.ScopedPeer ();
			Require (peer.KeptMethod (), 7);
			Require (((Example.IScopedContract) peer).DefaultMethod (), 29);
			Require (Example.InheritedContract.ParentValue, 47);
			Require (typeof (LegacyInterfaceBinding.ILegacyInheritedContract).IsInterface ? 1 : 0, 1);
			Require (LegacyInterfaceBinding.LegacyInheritedContract.ParentValue, 53);
			var klass = Android.Runtime.JNIEnv.GetObjectClass (peer.Handle);
			try {
				Require (Invoke ("jniOnly"), 3);
				Require (Invoke ("inheritedMethod"), 19);
				Require (Invoke ("protectedMethod"), 23);
				Require (Invoke ("defaultMethod"), 29);
				var descriptorMethod = Android.Runtime.JNIEnv.GetMethodID (
					klass, "echoDescriptor", "(Lexample/DescriptorOnly;)Lexample/DescriptorOnly;");
				if (descriptorMethod == IntPtr.Zero) {
					throw new InvalidOperationException ("The JNI method descriptor type must keep its original name.");
				}
				var descriptorResult = Android.Runtime.JNIEnv.CallObjectMethod (
					peer.Handle, descriptorMethod, new Android.Runtime.JValue (IntPtr.Zero));
				Require (descriptorResult == IntPtr.Zero ? 1 : 0, 1);
				Require (ReadField ("inheritedField"), 11);
				var field = Android.Runtime.JNIEnv.GetStaticFieldID (klass, "staticField", "I");
				Require (Android.Runtime.JNIEnv.GetStaticIntField (klass, field), 17);
				Console.WriteLine ("${MARKER}");
			} finally {
				Android.Runtime.JNIEnv.DeleteLocalRef (klass);
			}

			int Invoke (string name) {
				var method = Android.Runtime.JNIEnv.GetMethodID (klass, name, "()I");
				return Android.Runtime.JNIEnv.CallIntMethod (peer.Handle, method);
			}
			int ReadField (string name) {
				var field = Android.Runtime.JNIEnv.GetFieldID (klass, name, "I");
				return Android.Runtime.JNIEnv.GetIntField (peer.Handle, field);
			}
			static void Require (int actual, int expected) {
				if (actual != expected) {
					throw new InvalidOperationException ($"JNI result {actual}, expected {expected}.");
				}
			}
			""".Replace ("${MARKER}", marker, StringComparison.Ordinal));

		using var builder = CreateApkBuilder (Path.Combine ("temp", TestName, "App"));
		bool installed = false;
		try {
			installed = builder.Install (proj);
			Assert.IsTrue (installed, "The scoped-retention app should install.");
			var projectDirectory = Path.Combine (Root, builder.ProjectDirectory);
			var keys = Directory.GetFiles (
				Path.Combine (projectDirectory, proj.IntermediateOutputPath),
				"typemap.keys.txt",
				SearchOption.AllDirectories).SelectMany (File.ReadAllLines).ToArray ();
			Assert.Contains ("net/dot/android/internal/example/InheritedContract", keys);
			Assert.Contains ("example/ParentContract", keys);
			Assert.DoesNotContain ("net/dot/android/internal/example/ParentContract", keys);
			Assert.Contains ("example/LegacyInheritedContract", keys);
			Assert.Contains ("mono/internal/example/LegacyInheritedContract", keys);
			Assert.DoesNotContain ("example/LegacyParentContract", keys);
			Assert.DoesNotContain ("example/LegacyGrandParentContract", keys);
			Assert.DoesNotContain ("example/DescriptorOnly", keys);
			var memberRuleFiles = Directory.GetFiles (
				Path.Combine (projectDirectory, proj.IntermediateOutputPath),
				"proguard_typemap_members.cfg",
				SearchOption.AllDirectories);
			Assert.AreEqual (1, memberRuleFiles.Length, "CoreCLR should generate one scoped typemap member configuration.");
			var memberRules = File.ReadAllText (memberRuleFiles [0]);
			Assert.Contains ("-keepclasseswithmembers,allowobfuscation interface * { public static <fields>; }", memberRules);
			Assert.Contains ("-keepclassmembers,includedescriptorclasses interface * { public static <fields>; }", memberRules);
			Assert.Contains ("-keepclassmembers,includedescriptorclasses class example.ScopedBase { public protected *; native <methods>; }", memberRules);
			Assert.Contains ("-keepclassmembers,includedescriptorclasses interface example.ScopedContract { public protected *; native <methods>; }", memberRules);
			Assert.Contains ("-keepclassmembers,includedescriptorclasses class example.ScopedPeer { public protected *; native <methods>; }", memberRules);
			var primaryRuleFiles = Directory.GetFiles (
				Path.Combine (projectDirectory, proj.IntermediateOutputPath),
				"proguard_project_primary.cfg",
				SearchOption.AllDirectories);
			Assert.AreEqual (1, primaryRuleFiles.Length);
			Assert.DoesNotContain ("LegacyParentContract", File.ReadAllText (primaryRuleFiles [0]));
			Assert.DoesNotContain ("LegacyGrandParentContract", File.ReadAllText (primaryRuleFiles [0]));
			var dexFiles = Directory.GetFiles (Path.Combine (projectDirectory, proj.IntermediateOutputPath), "classes*.dex", SearchOption.AllDirectories);
			Assert.IsNotEmpty (dexFiles);
			Assert.IsFalse (dexFiles.Any (dex => DexUtils.ContainsClass ("Lexample/LegacyParentContract;", dex, AndroidSdkPath)));
			Assert.IsFalse (dexFiles.Any (dex => DexUtils.ContainsClass ("Lexample/LegacyGrandParentContract;", dex, AndroidSdkPath)));
			Assert.IsTrue (dexFiles.Any (dex => DexUtils.ContainsClassWithMethod ("Lexample/ScopedPeer;", "keptMethod", "()I", dex, AndroidSdkPath)),
				"The JNI entry point must survive, even when R8 inlines its Java-only helper.");
			Assert.IsFalse (dexFiles.Any (dex => DexUtils.ContainsClassWithMethod ("Lexample/Helper;", "unused", "()I", dex, AndroidSdkPath)),
				"Preserving JNI-facing peers must not keep unused members of Java-only dependencies.");
			Assert.IsFalse (dexFiles.Any (dex => DexUtils.ContainsClass ("Lexample/UnusedDependency;", dex, AndroidSdkPath)));
			Assert.IsTrue (MonitorAdbLogcat (line => line.Contains (marker, StringComparison.Ordinal),
				Path.Combine (projectDirectory, "scoped-members-logcat.log"), ActivityStartTimeoutInSeconds,
				onMonitoringStarted: () => StartActivityAndAssert (proj)),
				"The app must successfully invoke preserved JNI methods and fields, including inherited members.");
		} finally {
			if (installed) {
				RunAdbCommand ($"uninstall {proj.PackageName}");
			}
		}
	}

	static AndroidItem.AndroidJavaSource JavaSource (string name, string source, bool bind = true) => new (name) {
		Encoding = Encoding.ASCII,
		TextContent = () => source,
		Metadata = {
			{ "Bind", bind.ToString () },
		},
	};
}
