using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;
using Microsoft.Android.Tasks.JniRemapping;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[TestCategory ("UsesDevice")]
	public class R8ObfuscationTests : DeviceTest
	{
		const string SuccessMarker = "# R8_SELECTIVE_OBFUSCATION_RESULT 21";
		const string JavaClassName = "example/ObfuscationProbe";

		[TestMethod]
		[DataRow (AndroidRuntime.CoreCLR)]
		[DataRow (AndroidRuntime.NativeAOT)]
		public void PrivateJavaMembersAreObfuscated (AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime, "r8obfuscation")) {
				IsRelease = isRelease,
				OtherBuildItems = {
					new AndroidItem.AndroidJavaSource ("ObfuscationProbe.java") {
						Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
						TextContent = () => """
							package example;

							public class ObfuscationProbe {
								public static int publicEntry (int value) {
									return protectedEntry (value) + packagePrivateEntry (value) + privateEntry (value);
								}

								protected static int protectedEntry (int value) {
									return value + 1;
								}

								static int packagePrivateEntry (int value) {
									return value + 2;
								}

								private static int privateEntry (int value) {
									return value + 3;
								}
							}
							""",
						Metadata = {
							{ "Bind", "False" },
						},
					},
					new BuildItem (AndroidBuildActions.ProguardConfiguration, "proguard.cfg") {
						// The probe has no managed binding, so R8 can rename all of its names.
						// Keep only the names that the app finds by string.
						TextContent = () => """
							-keep,allowobfuscation class example.ObfuscationProbe {
							   <methods>;
							   <fields>;
							}
							-keepnames class example.ObfuscationProbe {
							   public static int publicEntry(int);
							}
							""",
					},
				},
			};
			proj.Imports.Add (new Import (() => "R8Obfuscation.targets") {
				TextContent = () => """
					<Project>
					  <Target Name="_RemoveObfuscationProbeFromR8Rooting" AfterTargets="_CompileJava">
					    <ItemGroup>
					      <AndroidJavaSource Remove="ObfuscationProbe.java" />
					    </ItemGroup>
					  </Target>
					</Project>
					""",
			});
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (new [] { DeviceAbi });
			proj.SetProperty ("AndroidLinkTool", "r8");
			// Exercise the general selective-obfuscation policy, not the retained-typemap path
			// which intentionally disables all minification.
			proj.SetProperty ("_AndroidEnableTypemapR8Trimming", "false");
			proj.SetProperty ("AndroidCreateProguardMappingFile", "true");
			proj.SetDefaultTargetDevice ();
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"//${AFTER_ONCREATE}",
				"""
				using var probeClass = Java.Lang.Class.ForName (
					"example.ObfuscationProbe",
					initialize: true,
					Android.App.Application.Context.ClassLoader);
				IntPtr publicEntry = Android.Runtime.JNIEnv.GetStaticMethodID (probeClass.Handle, "publicEntry", "(I)I");
				int result = Android.Runtime.JNIEnv.CallStaticIntMethod (probeClass.Handle, publicEntry, new Android.Runtime.JValue (5));
				Console.WriteLine ($"# R8_SELECTIVE_OBFUSCATION_RESULT {result}");
				if (result != 21) {
					throw new InvalidOperationException ($"Unexpected R8 obfuscation probe result: {result}");
				}
				""");

			using var builder = CreateApkBuilder ();
			bool installed = false;
			try {
				installed = builder.Install (proj);
				Assert.IsTrue (installed, "Project should have installed.");

				var projectDirectory = Path.Combine (Root, builder.ProjectDirectory);
				var mappingFiles = Directory.GetFiles (
					Path.Combine (projectDirectory, proj.OutputPath),
					"mapping.txt",
					SearchOption.AllDirectories);
				Assert.AreEqual (1, mappingFiles.Length, "The R8 build should produce one mapping file.");
				var mapping = R8Mapping.Load (mappingFiles [0]);

				string mappedProtectedMethod = GetRenamedMethod (mapping, "protectedEntry");
				string mappedPackagePrivateMethod = GetRenamedMethod (mapping, "packagePrivateEntry");
				string mappedPrivateMethod = GetRenamedMethod (mapping, "privateEntry");

				var dexFiles = Directory.GetFiles (
					Path.Combine (projectDirectory, proj.IntermediateOutputPath),
					"classes*.dex",
					SearchOption.AllDirectories);
				Assert.IsNotEmpty (dexFiles, "R8 should produce at least one DEX file.");
				AssertDexContainsMethod (dexFiles, "publicEntry");
				AssertDexContainsMethod (dexFiles, mappedProtectedMethod);
				AssertDexContainsMethod (dexFiles, mappedPackagePrivateMethod);
				AssertDexContainsMethod (dexFiles, mappedPrivateMethod);
				AssertDexDoesNotContainMethod (dexFiles, "protectedEntry");
				AssertDexDoesNotContainMethod (dexFiles, "packagePrivateEntry");
				AssertDexDoesNotContainMethod (dexFiles, "privateEntry");

				RunProjectAndAssert (proj, builder, doNotCleanupOnUpdate: true);
				Assert.IsTrue (WaitForActivityToStart (proj.PackageName, "MainActivity",
					Path.Combine (projectDirectory, "logcat.log"), ActivityStartTimeoutInSeconds), "Activity should have started.");
				Assert.IsTrue (MonitorAdbLogcat (line => line.Contains (SuccessMarker),
					Path.Combine (projectDirectory, "startup-logcat.log"), 45), $"Output did not contain {SuccessMarker}.");
			} finally {
				if (installed) {
					try {
						builder.ThrowOnBuildFailure = false;
						if (!builder.Uninstall (proj)) {
							Console.Error.WriteLine ($"Failed to uninstall '{proj.PackageName}' during test cleanup.");
						}
					} catch (Exception ex) {
						Console.Error.WriteLine ($"Failed to uninstall '{proj.PackageName}' during test cleanup: {ex}");
					}
				}
			}
		}

		static string GetRenamedMethod (R8Mapping mapping, string methodName)
		{
			Assert.IsTrue (mapping.TryGetRenamedMethod (JavaClassName, methodName, new [] { "int" }, "int", out string mappedMethodName),
				$"R8 mapping should contain {methodName}(int).");
			Assert.AreNotEqual (methodName, mappedMethodName, $"{methodName}(int) should be renamed.");
			return mappedMethodName;
		}

		void AssertDexContainsMethod (string [] dexFiles, string methodName)
		{
			Assert.IsTrue (dexFiles.Any (dex => DexUtils.ContainsClassWithMethod (
				$"L{JavaClassName};", methodName, "(I)I", dex, AndroidSdkPath)),
				$"DEX should contain {JavaClassName}.{methodName}(int).");
		}

		void AssertDexDoesNotContainMethod (string [] dexFiles, string methodName)
		{
			Assert.IsFalse (dexFiles.Any (dex => DexUtils.ContainsClassWithMethod (
				$"L{JavaClassName};", methodName, "(I)I", dex, AndroidSdkPath)),
				$"DEX should not contain {JavaClassName}.{methodName}(int).");
		}
	}
}
