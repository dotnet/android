#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Android.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Build.Tests.Tasks
{
	[TestClass]
	[DoNotParallelize]
	public class FindLayoutsToBindTests
	{
		string root = "";

		[TestInitialize]
		public void SetUp ()
		{
			root = Path.Combine (Path.GetTempPath (), "FindLayoutsToBindTests", Guid.NewGuid ().ToString ("N"));
			Directory.CreateDirectory (root);
		}

		[TestCleanup]
		public void TearDown ()
		{
			Directory.Delete (root, recursive: true);
		}

		string CreateFile (params string [] parts)
		{
			string path = Path.Combine (root, Path.Combine (parts));
			Directory.CreateDirectory (Path.GetDirectoryName (path) ?? root);
			File.WriteAllText (path, "<LinearLayout />");
			return path;
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void CollectsLayoutsFromResourcesBoundLayoutsAndCache (bool projectRelativePaths)
		{
			string InputPath (string path) => projectRelativePaths ? Path.GetRelativePath (root, path) : path;
			string layout = CreateFile ("Resources", "layout", "main.xml");
			string qualified = CreateFile ("Resources", "layout-land-v21", "main.axml");
			string upper = CreateFile ("Resources", "Layout-Port", "other.XML");
			string drawable = CreateFile ("Resources", "drawable", "icon.xml");
			string notLayout = CreateFile ("Resources", "notlayout", "main.xml");
			string json = CreateFile ("Resources", "layout", "data.json");
			string missing = Path.Combine (root, "Resources", "layout", "missing.xml");
			string cached = CreateFile ("Cached", "layout", "cached.xml");
			string cacheFile = Path.Combine (root, "deps.cache");
			File.WriteAllLines (cacheFile, [InputPath (cached), InputPath (drawable), ""]);

			var bound = new TaskItem ("Bound.xml");
			bound.SetMetadata ("ClassName", "Foo.Bar");

			var task = new FindLayoutsToBind {
				BuildEngine = new MockBuildEngine (Console.Out),
				TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (root, new Dictionary<string, string> ()),
				GenerateLayoutBindings = true,
				ResourceFiles = new [] { layout, qualified, upper, drawable, notLayout, json, missing }
					.Select (f => (ITaskItem) new TaskItem (InputPath (f))).ToArray (),
				BoundLayouts = [bound, new TaskItem (InputPath (layout).ToUpperInvariant ())],
				BindingDependenciesCacheFile = InputPath (cacheFile),
			};

			Assert.IsTrue (task.Execute ());
			var actual = task.LayoutsToBind?.Select (i => i.ItemSpec).ToArray ();
			Assert.AreSequenceEqual (new [] { InputPath (layout), InputPath (qualified), InputPath (upper), "Bound.xml", InputPath (cached) }, actual);
			Assert.AreEqual ("Foo.Bar", task.LayoutsToBind? [3].GetMetadata ("ClassName"));
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void ShortTaskNameResolves (bool projectRelativePaths)
		{
			string repo = NativeAotBootstrapTestTools.FindRepositoryRoot ();
			var common = XDocument.Load (Path.Combine (repo, "src", "Xamarin.Android.Build.Tasks", "Xamarin.Android.Common.targets"));
			var usingTasks = common.Descendants ()
				.Where (e => e.Name.LocalName == "UsingTask" && (string?) e.Attribute ("TaskName") == "Microsoft.Android.Tasks.FindLayoutsToBind")
				.Select (e => new XElement (e.Name.LocalName, e.Attributes ()))
				.ToArray ();
			Assert.AreEqual (2, usingTasks.Length);
			Assert.AreEqual ("TaskHostFactory", (string?) usingTasks.Single (u => ((string?) u.Attribute ("Condition"))?.Contains ("'Full'") == true).Attribute ("TaskFactory"));
			Assert.IsNull (usingTasks.Single (u => ((string?) u.Attribute ("Condition"))?.Contains ("'Core'") == true).Attribute ("TaskFactory"));

			string layout = CreateFile ("Resources", "layout", "main.xml");
			string cached = CreateFile ("Cached", "layout", "cached.xml");
			string cacheFile = CreateFile ("obj", "deps.cache");
			string InputPath (string path) => projectRelativePaths ? Path.GetRelativePath (root, path) : path;
			File.WriteAllLines (cacheFile, [InputPath (cached)]);
			XElement Invoke (string taskName, string itemName) =>
				new XElement (taskName,
					new XAttribute ("GenerateLayoutBindings", "true"),
					new XAttribute ("ResourceFiles", "@(AndroidResource)"),
					new XAttribute ("BindingDependenciesCacheFile", "$(IntermediateOutputPath)deps.cache"),
					new XElement ("Output", new XAttribute ("ItemName", itemName), new XAttribute ("TaskParameter", "LayoutsToBind")));
			string projectFile = Path.Combine (root, "names.proj");
			new XDocument (
				new XElement ("Project",
					new XElement ("PropertyGroup",
						new XElement ("_MicrosoftAndroidBuildTasksAssembly", typeof (FindLayoutsToBind).Assembly.Location),
						new XElement ("IntermediateOutputPath", InputPath (Path.GetDirectoryName (cacheFile) ?? root) + Path.DirectorySeparatorChar)),
					new XElement ("ItemGroup",
						new XElement ("AndroidResource", new XAttribute ("Include", InputPath (layout)))),
					usingTasks,
					new XElement ("Target", new XAttribute ("Name", "Bind"),
						Invoke ("FindLayoutsToBind", "Short"))))
				.Save (projectFile);

			string dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
			string workingDirectory = Path.Combine (root, "invocation");
			Directory.CreateDirectory (workingDirectory);
			var startInfo = new ProcessStartInfo (dotnet) {
				WorkingDirectory = workingDirectory,
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
			};
			foreach (string argument in new [] { "msbuild", projectFile, "-t:Bind", "-getItem:Short", "-v:quiet", "-nr:false" }) {
				startInfo.ArgumentList.Add (argument);
			}
			var result = NativeToolTestHelper.Capture (startInfo, TimeSpan.FromMinutes (2));
			Assert.AreEqual (0, result.ExitCode, result.StandardOutput + result.StandardError);
			using var json = JsonDocument.Parse (result.StandardOutput);
			var identities = json.RootElement.GetProperty ("Items").GetProperty ("Short").EnumerateArray ()
				.Select (i => i.GetProperty ("Identity").GetString ()).ToArray ();
			Assert.AreSequenceEqual (new [] { InputPath (layout), InputPath (cached) }, identities);
		}

		[TestMethod]
		public void SkipsResourcesWhenLayoutBindingsAreDisabled ()
		{
			string layout = CreateFile ("Resources", "layout", "main.xml");

			var task = new FindLayoutsToBind {
				BuildEngine = new MockBuildEngine (Console.Out),
				GenerateLayoutBindings = false,
				ResourceFiles = [new TaskItem (layout)],
			};

			Assert.IsTrue (task.Execute ());
			Assert.AreEqual (0, task.LayoutsToBind?.Length);
		}
	}
}
