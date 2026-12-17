using System.IO;

using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests;

[TestClass]
[DoNotParallelize]
public class EnvironmentBuilderTests : BaseTest
{
	[TestMethod]
	public void NullEnvironmentFilesAreIgnored ()
	{
		var builder = new EnvironmentBuilder ();

		builder.Read (null);
		Assert.AreEqual (0, builder.EnvironmentVariables.Count);
		Assert.AreEqual (0, builder.SystemProperties.Count);
	}

	[TestMethod]
	public void ReadsMultipleEnvironmentFiles ()
	{
		string firstEnvironmentFile = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
		string secondEnvironmentFile = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
		try {
			File.WriteAllText (firstEnvironmentFile, "FOO=BAR");
			string path = """C:\app\"quoted"\settings.json""";
			File.WriteAllLines (secondEnvironmentFile, [
				"BAZ=QUX",
				$"PATH_VALUE={path}",
				$"debug.path={path}",
			]);

			var builder = new EnvironmentBuilder ();
			builder.Read ([
				new TaskItem (firstEnvironmentFile),
				new TaskItem (secondEnvironmentFile),
			]);

			Assert.AreEqual (3, builder.EnvironmentVariables.Count);
			Assert.AreEqual ("BAR", builder.EnvironmentVariables ["FOO"]);
			Assert.AreEqual ("QUX", builder.EnvironmentVariables ["BAZ"]);
			Assert.AreEqual (path, builder.EnvironmentVariables ["PATH_VALUE"]);
			Assert.AreEqual (1, builder.SystemProperties.Count);
			Assert.AreEqual (path, builder.SystemProperties ["debug.path"]);
		} finally {
			File.Delete (firstEnvironmentFile);
			File.Delete (secondEnvironmentFile);
		}
	}

	[TestMethod]
	public void MergesDotNetStartupHooksFromAllFiles ()
	{
		string userEnvironmentFile = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
		string generatedEnvironmentFile = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
		try {
			File.WriteAllText (userEnvironmentFile, "DOTNET_STARTUP_HOOKS=MyStartupHook:SharedHook:SharedHook");
			File.WriteAllText (generatedEnvironmentFile, "DOTNET_STARTUP_HOOKS=Microsoft.Extensions.DotNetDeltaApplier:SharedHook");

			var builder = new EnvironmentBuilder ();
			builder.Read ([
				new TaskItem (userEnvironmentFile),
				new TaskItem (generatedEnvironmentFile),
			]);

			Assert.AreEqual ("MyStartupHook:SharedHook:Microsoft.Extensions.DotNetDeltaApplier", builder.EnvironmentVariables ["DOTNET_STARTUP_HOOKS"]);
		} finally {
			File.Delete (userEnvironmentFile);
			File.Delete (generatedEnvironmentFile);
		}
	}

	[TestMethod]
	public void PreservesDotNetDiagnosticsSettings ()
	{
		string environmentFile = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
		try {
			File.WriteAllLines (environmentFile, [
				"DOTNET_EnableDiagnostics=1",
				"debug.dotnet.log=gref",
			]);

			var builder = new EnvironmentBuilder ();
			builder.Read ([new TaskItem (environmentFile)]);

			Assert.AreEqual ("1", builder.EnvironmentVariables ["DOTNET_EnableDiagnostics"]);
			Assert.AreEqual ("gref", builder.SystemProperties ["debug.dotnet.log"]);
			Assert.IsFalse (builder.EnvironmentVariables.ContainsKey ("MONO_LOG_LEVEL"));
			Assert.IsFalse (builder.EnvironmentVariables.ContainsKey ("MONO_DEBUG"));
			Assert.IsFalse (builder.EnvironmentVariables.ContainsKey ("MONO_GC_PARAMS"));
		} finally {
			File.Delete (environmentFile);
		}
	}
}
