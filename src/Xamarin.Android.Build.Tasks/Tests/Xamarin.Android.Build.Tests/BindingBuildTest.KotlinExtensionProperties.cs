#nullable enable

using System;
using System.IO;
using System.IO.Compression;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest
	{
		[TestMethod]
		public void KotlinExtensionProperties ()
		{
			var proj = new XamarinAndroidBindingProject {
				Jars = {
					new BuildItem ("AndroidLibrary", "KotlinExtensionProperties.jar") {
						BinaryContent = CreateKotlinExtensionPropertiesJar,
					},
				},
				Sources = {
					new BuildItem.Source ("Usage.cs") {
						TextContent = () => """
							using Xat.Bytecode.Tests;

							static class Usage
							{
								static string Method (BindingPropertyTarget target) => BindingExtensionPropertiesKt.GetLocalLabel (target);
							}
							""",
					},
				},
			};
			proj.SetProperty ("LangVersion", "14.0");

			using var builder = CreateDllBuilder ();
			Assert.IsTrue (builder.Build (proj), "Build should have succeeded.");

			var cs_file = builder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Xat.Bytecode.Tests.BindingExtensionPropertiesKt.cs"));
			var code = File.ReadAllText (cs_file);
			Assert.Contains ("extension (global::Xat.Bytecode.Tests.BindingPropertyTarget obj)", code);
			Assert.Contains ("public string LocalLabel {", code);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, saveProject: false), "The unchanged build should succeed.");
			builder.Output.AssertTargetIsSkipped ("GenerateBindings");

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, parameters: ["LangVersion=13.0"]),
				"Binding generation with C# 13 should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("GenerateBindings");
			code = File.ReadAllText (cs_file);
			Assert.DoesNotContain ("extension (", code);
			Assert.Contains ("public static string GetLocalLabel (global::Xat.Bytecode.Tests.BindingPropertyTarget obj)", code);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, parameters: ["LangVersion=14.0"]),
				"Binding generation with C# 14 should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("GenerateBindings");
			code = File.ReadAllText (cs_file);
			Assert.Contains ("public string LocalLabel {", code);

			Assert.IsTrue (builder.DesignTimeBuild (proj, target: "Compile", doNotCleanupOnUpdate: true, parameters: ["LangVersion=13.0"]),
				"Design-time binding generation with C# 13 should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("GenerateBindings");
			code = File.ReadAllText (cs_file);
			Assert.DoesNotContain ("extension (", code);

			Assert.IsTrue (builder.RunTarget (proj, "Compile", doNotCleanupOnUpdate: true, parameters: ["LangVersion=13.0", "DesignTimeBuild=True", "SkipCompilerExecution=true"], saveProject: false),
				"The unchanged design-time C# 13 generation should succeed.");
			builder.Output.AssertTargetIsSkipped ("GenerateBindings");

			Assert.IsTrue (builder.DesignTimeBuild (proj, target: "Compile", doNotCleanupOnUpdate: true, parameters: ["LangVersion=14.0"]),
				"Design-time binding generation with C# 14 should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("GenerateBindings");
			code = File.ReadAllText (cs_file);
			Assert.Contains ("public string LocalLabel {", code);

			Assert.IsTrue (builder.Build (proj, doNotCleanupOnUpdate: true, parameters: ["LangVersion=13.0"]),
				"Switching from design-time C# 14 to a C# 13 build should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("GenerateBindings");
			code = File.ReadAllText (cs_file);
			Assert.DoesNotContain ("extension (", code);

			Assert.IsTrue (builder.DesignTimeBuild (proj, target: "Compile", doNotCleanupOnUpdate: true, parameters: ["LangVersion=14.0"]),
				"Switching from a C# 13 build to design-time C# 14 should succeed.");
			builder.Output.AssertTargetIsNotSkipped ("GenerateBindings");
			code = File.ReadAllText (cs_file);
			Assert.Contains ("public string LocalLabel {", code);
		}

		static byte[] CreateKotlinExtensionPropertiesJar ()
		{
			using var jar = new MemoryStream ();
			using (var archive = new ZipArchive (jar, ZipArchiveMode.Create, leaveOpen: true)) {
				AddClass ("BindingExtensionPropertiesKt");
				AddClass ("BindingPropertyTarget");

				void AddClass (string name)
				{
					var resourceName = $"Xamarin.Android.Build.Tests.kotlin-gradle.{name}.class";
					using var source = typeof (BindingBuildTest).Assembly.GetManifestResourceStream (resourceName)
						?? throw new InvalidOperationException ($"Missing Kotlin test fixture resource '{resourceName}'.");
					var entry = archive.CreateEntry ($"xat/bytecode/tests/{name}.class");
					using var destination = entry.Open ();
					source.CopyTo (destination);
				}
			}
			return jar.ToArray ();
		}
	}
}
