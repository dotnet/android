using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Android.Tasks;

namespace Xamarin.Android.Build.Tests;

[TestClass]
[DoNotParallelize]
public class GenerateCoreClrRuntimeProviderSourcesTests : BaseTest
{
	[TestMethod]
	public void GeneratesAdditionalProcessProvider ()
	{
		var outputDirectory = Path.Combine (Root, "temp", TestName, "android");
		var task = new GenerateCoreClrRuntimeProviderSources {
			BuildEngine = new MockBuildEngine (Console.Out),
			AdditionalProviderSources = ["CoreClrRuntimeProvider_1"],
			OutputDirectory = outputDirectory,
		};

		Assert.IsTrue (task.Execute (), "The additional provider should be generated.");
		var provider = Path.Combine (outputDirectory, "src", "net", "dot", "android", "CoreClrRuntimeProvider_1.java");
		Assert.IsTrue (File.Exists (provider));
		Assert.Contains ("class CoreClrRuntimeProvider_1", File.ReadAllText (provider));
	}

	[TestMethod]
	public void RemovesObsoleteNumberedProviders ()
	{
		var outputDirectory = Path.Combine (Root, "temp", TestName, "android");
		var task = new GenerateCoreClrRuntimeProviderSources {
			BuildEngine = new MockBuildEngine (Console.Out),
			AdditionalProviderSources = ["CoreClrRuntimeProvider_1", "CoreClrRuntimeProvider_2"],
			OutputDirectory = outputDirectory,
		};

		Assert.IsTrue (task.Execute ());
		var sourceDirectory = Path.Combine (outputDirectory, "src", "net", "dot", "android");
		var first = Path.Combine (sourceDirectory, "CoreClrRuntimeProvider_1.java");
		var second = Path.Combine (sourceDirectory, "CoreClrRuntimeProvider_2.java");
		var unrelated = Path.Combine (sourceDirectory, "CoreClrRuntimeProvider_custom.java");
		var similarName = Path.Combine (sourceDirectory, "CoreClrRuntimeProvider_1backup.java");
		File.WriteAllText (unrelated, "unrelated");
		File.WriteAllText (similarName, "unrelated");

		task.AdditionalProviderSources = ["CoreClrRuntimeProvider_1"];
		Assert.IsTrue (task.Execute ());
		Assert.IsTrue (File.Exists (first));
		Assert.IsFalse (File.Exists (second));
		Assert.IsTrue (File.Exists (unrelated));
		Assert.IsTrue (File.Exists (similarName));
		Assert.AreSequenceEqual (new [] { second }, task.DeletedSources, SequenceOrder.InAnyOrder);

		task.AdditionalProviderSources = [];
		Assert.IsTrue (task.Execute ());
		Assert.IsFalse (File.Exists (first));
		Assert.AreSequenceEqual (new [] { first }, task.DeletedSources, SequenceOrder.InAnyOrder);
	}
}
