using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Microsoft.Android.Tasks;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Microsoft.Android.Build.Tasks;
using TPL = System.Threading.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[DoNotParallelize]
	public class Aapt2Tests : BaseTest
	{
		void CallAapt2Compile (IBuildEngine engine, string dir, string outputPath, string flatFilePath, List<ITaskItem> output = null, int maxInstances = 0, bool keepInDomain = false)
		{
			var errors = new List<BuildErrorEventArgs> ();
			ITaskItem item;
			if (File.Exists (dir)) {
				item = CreateTaskItemForResourceFile (dir);
			} else {
				item = new TaskItem(dir, new Dictionary<string, string> {
					{ "ResourceDirectory", dir },
					{ "Hash", output != null ? Files.HashString (dir) : "compiled" },
					{ "_FlatFile", output != null ? Files.HashString (dir) + ".flata" : "compiled.flata" },
					{ "_ArchiveDirectory", outputPath }
				});
			}
			var task = new Aapt2Compile {
				BuildEngine = engine,
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				ResourcesToCompile = new ITaskItem [] {
					item,
				},
				ResourceDirectories = new ITaskItem [] {
					new TaskItem (dir),
				},
				FlatArchivesDirectory = outputPath,
				FlatFilesDirectory = flatFilePath,
				DaemonMaxInstanceCount = maxInstances,
				DaemonKeepInDomain = keepInDomain,
			};
			MockBuildEngine mockEngine = (MockBuildEngine)engine;
			Assert.IsTrue (task.Execute (), $"task should have succeeded. {string.Join (" ", mockEngine.Errors.Select (x => x.Message))}");
			output?.AddRange (task.CompiledResourceFlatArchives);
		}

		ITaskItem CreateTaskItemForResourceFile (string root, string dir, string file)
		{
			string ext = Path.GetExtension (file);
			if (dir.StartsWith ("values", StringComparison.Ordinal))
				ext = ".arsc";
			return new TaskItem (Path.Combine (root, dir, file), new Dictionary<string, string> { { "_FlatFile", $"{dir}_{Path.GetFileNameWithoutExtension (file)}{ext}.flat" } } );
		}

		ITaskItem CreateTaskItemForResourceFile (string file)
		{
			string ext = Path.GetExtension (file);
			string dir = Path.GetFileName (Path.GetDirectoryName (file));
			if (dir.StartsWith ("values", StringComparison.Ordinal))
				ext = ".arsc";
			return new TaskItem (file, new Dictionary<string, string> { { "_FlatFile", $"{dir}_{Path.GetFileNameWithoutExtension (file)}{ext}.flat" } } );
		}

		[TestMethod]
		[DataRow (6, 6, 3, 2)]
		[DataRow (6, 6, 2, 1)]
		[DataRow (6, 6, 6, 50)]
		[DataRow (1, 1, 1, 10)]
		public void Aapt2DaemonInstances (int maxInstances, int expectedMax, int expectedInstances, int numLayouts)
		{
			var path = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (path);
			var resPath = Path.Combine (path, "res");
			var archivePath = Path.Combine (path, "flata");
			var flatFilePath = Path.Combine(path, "flat");
			Directory.CreateDirectory (resPath);
			Directory.CreateDirectory (archivePath);
			Directory.CreateDirectory (flatFilePath);
			Directory.CreateDirectory (Path.Combine (resPath, "values"));
			Directory.CreateDirectory (Path.Combine (resPath, "layout"));
			File.WriteAllText (Path.Combine (resPath, "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo'>foo</string></resources>");
			for (int i = 0; i < numLayouts; i++)
				File.WriteAllText (Path.Combine (resPath, "layout", $"main{i}.xml"), @"<?xml version='1.0' ?><LinearLayout xmlns:android='http://schemas.android.com/apk/res/android' />");
			File.WriteAllText (Path.Combine (path, "AndroidManifest.xml"), @"<?xml version='1.0' ?><manifest xmlns:android='http://schemas.android.com/apk/res/android' package='Foo.Foo' />");
			File.WriteAllText (Path.Combine (path, "foo.map"), @"a\nb");
			var errors = new List<BuildErrorEventArgs> ();
			var warnings = new List<BuildWarningEventArgs> ();
			List<ITaskItem> files = new List<ITaskItem> ();
			IBuildEngine4 engine = new MockBuildEngine (System.Console.Out, errors, warnings);
			files.Add (CreateTaskItemForResourceFile (resPath, "values", "strings.xml"));
			for (int i = 0; i < numLayouts; i++)
				files.Add (CreateTaskItemForResourceFile (resPath, "layout", $"main{i}.xml"));
			var task = new Aapt2CompileWithProcessorCount (processorCount: 8) {
				BuildEngine = engine,
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				ResourcesToCompile = files.ToArray (),
				ResourceDirectories = new ITaskItem [] { new TaskItem (resPath) },
				FlatArchivesDirectory = archivePath,
				FlatFilesDirectory = flatFilePath,
				DaemonMaxInstanceCount = maxInstances,
				DaemonKeepInDomain = false,
			};
			Assert.IsTrue (task.Execute (), $"task should have succeeded. {string.Join (";", errors.Select (x => x.Message))}");
			var daemon = engine.GetRegisteredTaskObjectAssemblyLocal<Aapt2Daemon> (Aapt2Daemon.RegisterTaskObjectKey, RegisteredTaskObjectLifetime.Build);
			Assert.IsNotNull (daemon, "Should have got a Daemon");
			Assert.AreEqual (expectedMax, daemon.MaxInstances, $"Expected {expectedMax} but was {daemon.MaxInstances}");
			Assert.AreEqual (expectedInstances, daemon.CurrentInstances, $"Expected {expectedInstances} but was {daemon.CurrentInstances}");
			Directory.Delete (Path.Combine (Root, path), recursive: true);
		}

		[TestMethod]
		public void CancellingAapt2WithBlockedJob ()
		{
			// The fake daemon reads stdin but never writes stderr, so the job blocks until it is killed.
			var task = new BlockingAapt2 {
				BuildEngine = new MockBuildEngine (TextWriter.Null),
				ToolPath = OperatingSystem.IsWindows () ? Environment.SystemDirectory : "/usr/bin",
				ToolExe = OperatingSystem.IsWindows () ? "findstr.exe" : "grep",
				DaemonMaxInstanceCount = 1,
			};
			var execution = TPL.Task.Run (task.Execute);
			try {
				Assert.IsTrue (SpinWait.SpinUntil (() => task.Queued && task.Daemon.JobsRunning, TimeSpan.FromSeconds (10)), "The first job did not start.");
			} finally {
				task.Cancel ();
			}
			Assert.IsTrue (execution.Wait (TimeSpan.FromSeconds (10)), "Cancelling a blocked task did not finish.");
			Assert.IsFalse (execution.Result, "A cancelled task must not succeed.");
			// Disposing the pool at the end of the build must stop the blocked daemon.
			task.Daemon.Dispose ();
			Assert.IsTrue (TPL.Task.Run (() => task.Daemon.WaitForJobsToComplete (task.Jobs)).Wait (TimeSpan.FromSeconds (10)), "Disposing the pool did not stop the blocked job.");
		}

#nullable enable
		[TestMethod]
		[OSCondition (OperatingSystems.Linux | OperatingSystems.OSX)]
		public void CancellingAapt2JobRestartsDaemonForOtherJobs ()
		{
			var executable = CreateFakeAapt2 ();
			try {
				using var daemon = new Aapt2Daemon (executable, 1, 1, _ => {});
				using var cancellation = new CancellationTokenSource ();
				var blocked = daemon.QueueCommand (["block"], "", cancellation.Token);
				Assert.IsTrue (SpinWait.SpinUntil (() => daemon.JobsRunning, TimeSpan.FromSeconds (10)), "The first job did not start.");
				cancellation.Cancel ();
				var next = daemon.QueueCommand (["success"], "", CancellationToken.None);

				var completion = TPL.Task.Run (() => daemon.WaitForJobsToComplete ([blocked, next]));
				Assert.IsTrue (completion.Wait (TimeSpan.FromSeconds (10)), "Cancellation left the daemon blocked.");
				Assert.IsFalse (completion.Result [0].Succeeded);
				Assert.IsTrue (completion.Result [1].Succeeded, "An unrelated job should run on a replacement daemon.");
			} finally {
				File.Delete (executable);
			}
		}

		[TestMethod]
		[OSCondition (OperatingSystems.Linux | OperatingSystems.OSX)]
		public void Aapt2UnexpectedEofFailsJobAndRestartsDaemon ()
		{
			var executable = CreateFakeAapt2 ();
			var output = Path.GetTempFileName ();
			try {
				using var daemon = new Aapt2Daemon (executable, 1, 1, _ => {});
				var failed = daemon.QueueCommand (["exit"], output, CancellationToken.None);
				var next = daemon.QueueCommand (["success"], "", CancellationToken.None);

				var completion = TPL.Task.Run (() => daemon.WaitForJobsToComplete ([failed, next]));
				Assert.IsTrue (completion.Wait (TimeSpan.FromSeconds (10)), "An unexpected EOF left the job blocked.");
				Assert.IsFalse (completion.Result [0].Succeeded, "An unexpected EOF must not accept a stale output.");
				Assert.IsNotEmpty (completion.Result [0].Output, "The failed job should report the daemon failure.");
				Assert.IsTrue (completion.Result [1].Succeeded, "The next job should run on a replacement daemon.");
			} finally {
				File.Delete (output);
				File.Delete (executable);
			}
		}

		static string CreateFakeAapt2 ()
		{
			if (OperatingSystem.IsWindows ())
				throw new PlatformNotSupportedException ();
			var executable = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
			File.WriteAllText (executable, """
				#!/bin/sh
				while IFS= read -r command; do
					case "$command" in
						block) exec sleep 60 ;;
						exit) exit 0 ;;
						success) echo Done >&2 ;;
						quit) exit 0 ;;
					esac
				done
				""");
			File.SetUnixFileMode (executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			return executable;
		}
#nullable restore

		class BlockingAapt2 : Aapt2
		{
			public override string TaskPrefix => "A2T";
			public volatile bool Queued;
			public long [] Jobs = [];

			public override TPL.Task RunTaskAsync ()
			{
				Jobs = [RunAapt (["command"], ""), RunAapt (["command"], "")];
				Queued = true;
				ProcessOutput ();
				return TPL.Task.CompletedTask;
			}
		}

		class Aapt2CompileWithProcessorCount : Aapt2Compile
		{
			protected override int ProcessorCount { get; }

			public Aapt2CompileWithProcessorCount (int processorCount) => ProcessorCount = processorCount;
		}

		class ApiMetadataBuildEngine : MockBuildEngine, IBuildEngine4
		{
			readonly IBuildEngine4 cache = new MockBuildEngine (TextWriter.Null);
			readonly int taskThread = Environment.CurrentManagedThreadId;
			bool yielded;
			int metadataLookups;

			public int MetadataLookups => metadataLookups;
			public bool MetadataAccessBeforeYield { get; private set; } = true;
			public bool Yielded => yielded;
			public AndroidVersions Versions { get; private set; }

			public ApiMetadataBuildEngine (IList<BuildErrorEventArgs> errors, IList<BuildWarningEventArgs> warnings)
				: base (Console.Out, errors, warnings)
			{
			}

			static bool IsApiMetadataKey (object key) =>
				key is ValueTuple<string, object> localKey &&
				localKey.Item2 is ValueTuple<string, string, string> metadataKey &&
				metadataKey.Item2 == nameof (AndroidVersions);

			void CheckMetadataThread ()
			{
				if (yielded || Environment.CurrentManagedThreadId != taskThread)
					MetadataAccessBeforeYield = false;
			}

			object IBuildEngine4.GetRegisteredTaskObject (object key, RegisteredTaskObjectLifetime lifetime)
			{
				if (IsApiMetadataKey (key)) {
					Assert.AreEqual (RegisteredTaskObjectLifetime.Build, lifetime);
					System.Threading.Interlocked.Increment (ref metadataLookups);
					CheckMetadataThread ();
				}
				return cache.GetRegisteredTaskObject (key, lifetime);
			}

			void IBuildEngine4.RegisterTaskObject (object key, object value, RegisteredTaskObjectLifetime lifetime, bool allowEarlyCollection)
			{
				if (value is AndroidVersions versions) {
					Assert.AreEqual (RegisteredTaskObjectLifetime.Build, lifetime);
					Versions = versions;
					CheckMetadataThread ();
				}
				cache.RegisterTaskObject (key, value, lifetime, allowEarlyCollection);
			}

			object IBuildEngine4.UnregisterTaskObject (object key, RegisteredTaskObjectLifetime lifetime) =>
				cache.UnregisterTaskObject (key, lifetime);

			void IBuildEngine3.Yield () => yielded = true;

			void IBuildEngine3.Reacquire () { }
		}

		[TestMethod]
		[CombinatorialData]
		public void Aapt2Link ([CombinatorialValues (true, false)] bool compilePerFile)
		{
			var path = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (path);
			var resPath = Path.Combine (path, "res");
			var archivePath = Path.Combine (path, "flata");
			var flatFilePath = Path.Combine(path, "flat");
			Directory.CreateDirectory (resPath);
			Directory.CreateDirectory (archivePath);
			Directory.CreateDirectory (flatFilePath);
			Directory.CreateDirectory (Path.Combine (resPath, "values"));
			Directory.CreateDirectory (Path.Combine (resPath, "layout"));
			File.WriteAllText (Path.Combine (resPath, "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo'>foo</string></resources>");
			File.WriteAllText (Path.Combine (resPath, "layout", "main.xml"), @"<?xml version='1.0' ?><LinearLayout xmlns:android='http://schemas.android.com/apk/res/android' />");
			var libPath = Path.Combine (path, "lp");
			Directory.CreateDirectory (libPath);
			Directory.CreateDirectory (Path.Combine (libPath, "0", "res", "values"));
			Directory.CreateDirectory (Path.Combine (libPath, "1", "res", "values"));
			File.WriteAllText (Path.Combine (libPath, "0", "res", "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo1'>foo1</string></resources>");
			File.WriteAllText (Path.Combine (libPath, "1", "res", "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo2'>foo2</string></resources>");
			File.WriteAllText (Path.Combine (path, "AndroidManifest.xml"), @"<?xml version='1.0' ?><manifest xmlns:android='http://schemas.android.com/apk/res/android' package='Foo.Foo' />");
			File.WriteAllText (Path.Combine (path, "foo.map"), @"a\nb");
			var errors = new List<BuildErrorEventArgs> ();
			var warnings = new List<BuildWarningEventArgs> ();
			var engine = new ApiMetadataBuildEngine (errors, warnings);
			var archives = new List<ITaskItem>();
			if (compilePerFile) {
				foreach (var file in Directory.EnumerateFiles (resPath, "*.*", SearchOption.AllDirectories)) {
					CallAapt2Compile (engine, file, archivePath, flatFilePath);
				}
			} else {
				CallAapt2Compile (engine, resPath, archivePath, flatFilePath);
			}
			CallAapt2Compile (engine, Path.Combine (libPath, "0", "res"), archivePath, flatFilePath, archives);
			CallAapt2Compile (engine, Path.Combine (libPath, "1", "res"), archivePath, flatFilePath, archives);
			List<ITaskItem> items = new List<ITaskItem> ();
			if (compilePerFile) {
				// collect all the flat archives
				foreach (var file in Directory.EnumerateFiles (flatFilePath, "*.flat", SearchOption.AllDirectories)) {
					items.Add (new TaskItem (file));
				}
			}
			var outputFile = Path.Combine (path, "resources.apk");
			var referencePath = Path.Combine (path, "references", "MonoAndroid");
			Directory.CreateDirectory (Path.Combine (referencePath, "v9.0"));
			File.WriteAllText (Path.Combine (referencePath, "v9.0", "AndroidApiInfo.xml"),
				"<AndroidApiInfo><Id>28</Id><Level>28</Level><Name>Pie</Name><Version>v9.0</Version><Stable>True</Stable></AndroidApiInfo>");
			var manifestFile = Path.Combine (path, "AndroidManifest.xml");
			var task = new Aapt2Link {
				BuildEngine = engine,
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				YieldDuringToolExecution = true,
				ReferenceAssemblyPaths = [Path.GetRelativePath (Directory.GetCurrentDirectory (), referencePath)],
				CreatePackagePerAbi = true,
				SupportedAbis = ["arm64-v8a", "x86_64"],
				AndroidManifestFile = new TaskItem (manifestFile),
				ResourceDirectories = new ITaskItem [] { new TaskItem (resPath) },
				ManifestFiles = new ITaskItem [] { new TaskItem (manifestFile) },
				AdditionalResourceArchives = !compilePerFile ? archives.ToArray () : null,
				CompiledResourceFlatArchive = !compilePerFile ? new TaskItem (Path.Combine (archivePath, "compiled.flata")) : null,
				CompiledResourceFlatFiles = compilePerFile ? items.ToArray () : null,
				OutputFile = outputFile,
				AssemblyIdentityMapFile = Path.Combine (path, "foo.map"),
				JavaPlatformJarPath = AndroidSdkTestHelper.GetAndroidJarPath (),
			};
			Assert.IsTrue (task.Execute (), $"task should have succeeded. {string.Join (";", errors.Select (x => x.Message))}");
			Assert.AreEqual (1, engine.MetadataLookups, "All ABI links must share one API metadata lookup.");
			Assert.IsTrue (engine.MetadataAccessBeforeYield, "Resolve API metadata on the calling thread before yielding.");
			Assert.IsTrue (engine.Yielded);
			Assert.IsNotNull (engine.Versions);
			Assert.Contains (referencePath, engine.Versions.FrameworkDirectories.ToArray ());
			Assert.IsTrue (File.Exists (outputFile + "-arm64-v8a"));
			Assert.IsTrue (File.Exists (outputFile + "-x86_64"));
			Assert.AreEqual (0, errors.Count, "There should be no errors.");
			Assert.IsLessThanOrEqualTo (warnings.Count, 0, "There should be 0 warnings.");
			Assert.IsTrue (File.Exists (outputFile), $"{outputFile} should have been created.");
			using (var apk = ZipFile.OpenRead (outputFile)) {
				Assert.AreEqual (3, apk.Entries.Count, $"{outputFile} should have 3 entries.");
			}
			Directory.Delete (Path.Combine (Root, path), recursive: true);
		}

		[TestMethod]
		[DataRow ("Aapt2Compile")]
		[DataRow ("Aapt2CompileÜmläüt")]
		public void Aapt2Compile (string directoryName)
		{
			var path = Path.Combine (Root, "temp", directoryName);
			Directory.CreateDirectory (path);
			var resPath = Path.Combine (path, "res");
			var archivePath = Path.Combine(path, "flata");
			var flatFilePath = Path.Combine(path, "flat");
			Directory.CreateDirectory(resPath);
			Directory.CreateDirectory(archivePath);
			Directory.CreateDirectory (Path.Combine (resPath, "values"));
			Directory.CreateDirectory (Path.Combine (resPath, "layout"));
			File.WriteAllText (Path.Combine (resPath, "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo'>foo</string></resources>");
			File.WriteAllText (Path.Combine (resPath, "layout", "main.xml"), @"<?xml version='1.0' ?><LinearLayout xmlns:android='http://schemas.android.com/apk/res/android' />");
			var errors = new List<BuildErrorEventArgs> ();
			IBuildEngine engine = new MockBuildEngine (Console.Out, errors);
			var task = new Aapt2Compile {
				BuildEngine = engine,
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				ResourcesToCompile = new ITaskItem [] {
						new TaskItem (resPath, new Dictionary<string, string> () {
								{ "ResourceDirectory", resPath },
							}
						)
					},
				ResourceDirectories = new ITaskItem [] { new TaskItem (resPath) },
				FlatArchivesDirectory = archivePath,
				FlatFilesDirectory = flatFilePath,
			};
			Assert.IsTrue (task.Execute (), "task should have succeeded.");
			var flatArchive = Path.Combine (archivePath, "compiled.flata");
			Assert.IsTrue (File.Exists (flatArchive), $"{flatArchive} should have been created.");
			using (var apk = ZipFile.OpenRead (flatArchive)) {
				Assert.AreEqual (2, apk.Entries.Count, $"{flatArchive} should have 2 entries.");
			}
			Assert.AreEqual (0, Directory.GetFiles (path, "*.zip", SearchOption.AllDirectories).Length, "Temporary resource archives should have been deleted.");
			Directory.Delete (Path.Combine (Root, path), recursive: true);
		}

		[TestMethod]
		public void Aapt2CompileUmlautsAndSpaces ()
		{
			var path = Path.Combine (Root, "temp", "Aapt2CompileÜmläüt Files");
			Directory.CreateDirectory (path);
			var resPath = Path.Combine (path, "res");
			var archivePath = Path.Combine(path, "flata");
			var flatFilePath = Path.Combine(path, "flat");
			Directory.CreateDirectory(resPath);
			Directory.CreateDirectory(archivePath);
			Directory.CreateDirectory(flatFilePath);
			Directory.CreateDirectory (Path.Combine (resPath, "values"));
			Directory.CreateDirectory (Path.Combine (resPath, "layout"));
			File.WriteAllText (Path.Combine (resPath, "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo'>foo</string></resources>");
			File.WriteAllText (Path.Combine (resPath, "layout", "main.xml"), @"<?xml version='1.0' ?><LinearLayout xmlns:android='http://schemas.android.com/apk/res/android' />");
			List<ITaskItem> files = new List<ITaskItem> ();
			files.Add (CreateTaskItemForResourceFile (resPath, "values", "strings.xml"));
			files.Add (CreateTaskItemForResourceFile (resPath, "layout", "main.xml"));
			var errors = new List<BuildErrorEventArgs> ();
			IBuildEngine engine = new MockBuildEngine (Console.Out, errors);
			var task = new Aapt2Compile {
				BuildEngine = engine,
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				ResourcesToCompile = files.ToArray (),
				ResourceDirectories = new ITaskItem [] { new TaskItem (resPath) },
				FlatArchivesDirectory = archivePath,
				FlatFilesDirectory = flatFilePath,
			};
			Assert.IsTrue (task.Execute (), $"task should have succeeded. {string.Join (";", errors.Select (x => x.Message))}");
			var flatArchive = Path.Combine (archivePath, "compiled.flata");
			Assert.IsFalse (File.Exists (flatArchive), $"{flatArchive} should not have been created.");
			foreach (var file in files) {
				string f = Path.Combine (flatFilePath, file.GetMetadata ("_FlatFile"));
				Assert.IsTrue (File.Exists (f), $"{f} should have been created.");
			}
			Directory.Delete (Path.Combine (Root, path), recursive: true);
		}

		[TestMethod]
		public void Aapt2CompileFiles ()
		{
			var path = Path.Combine (Root, "temp", "Aapt2CompileFiles");
			Directory.CreateDirectory (path);
			var resPath = Path.Combine (path, "res");
			var archivePath = Path.Combine(path, "flata");
			var flatFilePath = Path.Combine(path, "flat");
			Directory.CreateDirectory(resPath);
			Directory.CreateDirectory(archivePath);
			Directory.CreateDirectory(flatFilePath);
			Directory.CreateDirectory (Path.Combine (resPath, "values"));
			Directory.CreateDirectory (Path.Combine (resPath, "layout"));
			File.WriteAllText (Path.Combine (resPath, "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo'>foo</string></resources>");
			File.WriteAllText (Path.Combine (resPath, "layout", "main.xml"), @"<?xml version='1.0' ?><LinearLayout xmlns:android='http://schemas.android.com/apk/res/android' />");
			List<ITaskItem> files = new List<ITaskItem> ();
			files.Add (CreateTaskItemForResourceFile (resPath, "values", "strings.xml"));
			files.Add (CreateTaskItemForResourceFile (resPath, "layout", "main.xml"));
			var errors = new List<BuildErrorEventArgs> ();
			IBuildEngine engine = new MockBuildEngine (Console.Out, errors);
			var task = new Aapt2Compile {
				BuildEngine = engine,
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				ResourcesToCompile = files.ToArray (),
				ResourceDirectories = new ITaskItem [] { new TaskItem (resPath) },
				FlatArchivesDirectory = archivePath,
				FlatFilesDirectory = flatFilePath,
			};
			Assert.IsTrue (task.Execute (), $"task should have succeeded. {string.Join (";", errors.Select (x => x.Message))}");
			var flatArchive = Path.Combine (archivePath, "compiled.flata");
			Assert.IsFalse (File.Exists (flatArchive), $"{flatArchive} should not have been created.");
			foreach (var file in files) {
				string f = Path.Combine (flatFilePath, file.GetMetadata ("_FlatFile"));
				Assert.IsTrue (File.Exists (f), $"{f} should have been created.");
			}
			Directory.Delete (Path.Combine (Root, path), recursive: true);
		}

		[TestMethod]
		public void Aapt2CompileFixesUpErrors ()
		{
			var path = Path.Combine (Root, "temp", "Aapt2CompileFixesUpErrors");
			Directory.CreateDirectory (path);
			var resPath = Path.Combine (path, "res");
			var archivePath = Path.Combine(path, "flata");
			var flatFilePath = Path.Combine(path, "flat");
			Directory.CreateDirectory(resPath);
			Directory.CreateDirectory(archivePath);
			Directory.CreateDirectory (Path.Combine (resPath, "values"));
			Directory.CreateDirectory (Path.Combine (resPath, "layout"));
			File.WriteAllText (Path.Combine (resPath, "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo'>foo</string</resources>");
			File.WriteAllText (Path.Combine (resPath, "layout", "main.xml"), @"<?xml version='1.0' ?>
<LinearLayout xmlns:android='http://schemas.android.com/apk/res/android'
	android:orientation='vertical'
	android:layout_width='fill_parent'
	android:layout_height='fill_parent'
	>
<Button
	android:id='@+id/myButton'
	android:layout_width='fill_parent'
	android:layout_height='wrap_content'
	android:text='@string/hello'
	/>
</LinearLayout>
");
			var errors = new List<BuildErrorEventArgs> ();
			var engine = new MockBuildEngine (Console.Out, errors);
			var directorySeperator = Path.DirectorySeparatorChar;
			var task = new Aapt2Compile {
				BuildEngine = engine,
				ResourceCaseMap = new ITaskItem [] {
					new TaskItem ($"values{directorySeperator}strings.xml", new Dictionary<string, string> {
						{ "OriginalName", $"Values{directorySeperator}Strings.xml" },
					}),
				},
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				ResourceDirectories = new ITaskItem [] {
					new TaskItem (resPath, new Dictionary<string, string> () {
							{ "ResourceDirectory", resPath },
						}
					)
				},
				FlatArchivesDirectory = archivePath,
				FlatFilesDirectory = flatFilePath,
			};
			Assert.IsFalse (task.Execute (), "task should not have succeeded.");
			Assert.AreEqual (2, errors.Count, $"Two Error should have been raised. {string.Join (" ", errors.Select (e => e.Message))}");
			Assert.AreEqual ($"Resources{directorySeperator}Values{directorySeperator}Strings.xml", errors[0].File, $"`values{directorySeperator}strings.xml` should have been replaced with `Resources{directorySeperator}Values{directorySeperator}Strings.xml`");
			Assert.AreEqual ($"Resources{directorySeperator}Values{directorySeperator}Strings.xml", errors [1].File, $"`values{directorySeperator}strings.xml` should have been replaced with `Resources{directorySeperator}Values{directorySeperator}Strings.xml`");
			Assert.AreEqual (1, errors [0].LineNumber);
			Assert.AreEqual (0, errors [1].LineNumber);
			Directory.Delete (Path.Combine (Root, path), recursive: true);
		}

		[TestMethod]
		public void Aapt2AndroidResgenExtraArgsAreInvalid ()
		{
			var path = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (path);
			var resPath = Path.Combine (path, "res");
			var archivePath = Path.Combine(path, "flata");
			var flatFilePath = Path.Combine(path, "flat");
			Directory.CreateDirectory(resPath);
			Directory.CreateDirectory(archivePath);
			Directory.CreateDirectory (Path.Combine (resPath, "values"));
			Directory.CreateDirectory (Path.Combine (resPath, "layout"));
			File.WriteAllText (Path.Combine (resPath, "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo'>foo</string></resources>");
			File.WriteAllText (Path.Combine (resPath, "layout", "main.xml"), @"<?xml version='1.0' ?><LinearLayout xmlns:android='http://schemas.android.com/apk/res/android' />");
			File.WriteAllText (Path.Combine (path, "AndroidManifest.xml"), @"<?xml version='1.0' ?><manifest xmlns:android='http://schemas.android.com/apk/res/android' package='Foo.Foo' />");
			File.WriteAllText (Path.Combine (path, "foo.map"), @"a\nb");
			var errors = new List<BuildErrorEventArgs> ();
			var warnings = new List<BuildWarningEventArgs> ();
			var messages = new List<BuildMessageEventArgs> ();
			IBuildEngine engine = new MockBuildEngine (Console.Out, errors, warnings, messages);
			var archives = new List<ITaskItem>();
			CallAapt2Compile (engine, resPath, archivePath, flatFilePath);
			var outputFile = Path.Combine (path, "resources.apk");
			var task = new Aapt2Link {
				BuildEngine = engine,
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				ResourceDirectories = new ITaskItem [] { new TaskItem (resPath) },
				ManifestFiles = new ITaskItem [] { new TaskItem (Path.Combine (path, "AndroidManifest.xml")) },
				CompiledResourceFlatArchive = new TaskItem (Path.Combine (path, "compiled.flata")),
				OutputFile = outputFile,
				AssemblyIdentityMapFile = Path.Combine (path, "foo.map"),
				JavaPlatformJarPath = AndroidSdkTestHelper.GetAndroidJarPath (),
				ExtraArgs = "--no-crunch "
			};
			Assert.IsFalse (task.Execute (), "task should have failed.");
			Assert.AreEqual (1, errors.Count, $"One error should have been raised. {string.Join (" ", errors.Select (e => e.Message))}");
			Directory.Delete (Path.Combine (Root, path), recursive: true);
		}

		[TestMethod]
		public void Aapt2AndroidResgenExtraArgsAreSplit ()
		{
			var path = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (path);
			var resPath = Path.Combine (path, "res");
			var archivePath = Path.Combine(path, "flata");
			var flatFilePath = Path.Combine(path, "flat");
			Directory.CreateDirectory(resPath);
			Directory.CreateDirectory(archivePath);
			Directory.CreateDirectory (Path.Combine (resPath, "values"));
			Directory.CreateDirectory (Path.Combine (resPath, "layout"));
			File.WriteAllText (Path.Combine (resPath, "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo'>foo</string></resources>");
			File.WriteAllText (Path.Combine (resPath, "layout", "main.xml"), @"<?xml version='1.0' ?><LinearLayout xmlns:android='http://schemas.android.com/apk/res/android' />");
			File.WriteAllText (Path.Combine (path, "AndroidManifest.xml"), @"<?xml version='1.0' ?><manifest xmlns:android='http://schemas.android.com/apk/res/android' package='Foo.Foo' />");
			File.WriteAllText (Path.Combine (path, "foo.map"), @"a\nb");
			var errors = new List<BuildErrorEventArgs> ();
			var warnings = new List<BuildWarningEventArgs> ();
			var messages = new List<BuildMessageEventArgs> ();
			IBuildEngine engine = new MockBuildEngine (Console.Out, errors, warnings, messages);
			var archives = new List<ITaskItem>();
			CallAapt2Compile (engine, resPath, archivePath, flatFilePath);
			var outputFile = Path.Combine (path, "resources.apk");
			string emitids = Path.Combine (path, "emitids.txt");
			string Rtxt = Path.Combine (path, "R.txt");
			var task = new Aapt2Link {
				BuildEngine = engine,
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				ResourceDirectories = new ITaskItem [] { new TaskItem (resPath) },
				ManifestFiles = new ITaskItem [] { new TaskItem (Path.Combine (path, "AndroidManifest.xml")) },
				CompiledResourceFlatArchive = new TaskItem (Path.Combine (archivePath, "compiled.flata")),
				OutputFile = outputFile,
				AssemblyIdentityMapFile = Path.Combine (path, "foo.map"),
				JavaPlatformJarPath = AndroidSdkTestHelper.GetAndroidJarPath (),
				ExtraArgs = $@"--no-version-vectors -v --emit-ids ""{emitids}"" --output-text-symbols '{Rtxt}'"
			};
			Assert.IsTrue (task.Execute (), $"task should have succeeded. {string.Join (" ", errors.Select (e => e.Message))}");
			Assert.AreEqual (0, errors.Count, $"No errors should have been raised. {string.Join (" ", errors.Select (e => e.Message))}");
			Assert.IsTrue (File.Exists (emitids), $"{emitids} should have been created.");
			Assert.IsTrue (File.Exists (Rtxt), $"{Rtxt} should have been created.");
			Directory.Delete (Path.Combine (Root, path), recursive: true);
		}

		[TestMethod]
		[DataRow ("1.0", "", "XA0003")]
		[DataRow ("-1", "", "XA0004")]
		[DataRow ("2100000001", "", "XA0004")]
		[DataRow ("1.0", "{abi}{versionCode:D5}", "XA0003")]
		[DataRow ("-1", "{abi}{versionCode:D5}", "XA0004")]
		[DataRow ("2100000001", "{abi}{versionCode:D5}", "XA0004")]
		public void CheckForInvalidVersionCode (string versionCode, string versionCodePattern, string errorCode)
		{
			var path = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (path);
			var resPath = Path.Combine (path, "res");
			var archivePath = Path.Combine (path, "flata");
			var flatFilePath = Path.Combine(path, "flat");
			Directory.CreateDirectory (resPath);
			Directory.CreateDirectory (archivePath);
			Directory.CreateDirectory (Path.Combine (resPath, "values"));
			Directory.CreateDirectory (Path.Combine (resPath, "layout"));
			File.WriteAllText (Path.Combine (resPath, "values", "strings.xml"), @"<?xml version='1.0' ?><resources><string name='foo'>foo</string></resources>");
			File.WriteAllText (Path.Combine (resPath, "layout", "main.xml"), @"<?xml version='1.0' ?><LinearLayout xmlns:android='http://schemas.android.com/apk/res/android' />");
			File.WriteAllText (Path.Combine (path, "AndroidManifest.xml"), $@"<?xml version='1.0' ?><manifest xmlns:android='http://schemas.android.com/apk/res/android' package='Foo.Foo' android:versionCode='{versionCode}' />");
			File.WriteAllText (Path.Combine (path, "foo.map"), @"a\nb");
			var errors = new List<BuildErrorEventArgs> ();
			IBuildEngine engine = new MockBuildEngine (Console.Out, errors);
			var archives = new List<ITaskItem> ();
			CallAapt2Compile (engine, resPath, archivePath, flatFilePath);
			var outputFile = Path.Combine (path, "resources.apk");
			var manifestFile = Path.Combine (path, "AndroidManifest.xml");
			var task = new Aapt2Link {
				BuildEngine = engine,
				ToolPath = AndroidSdkTestHelper.GetAapt2Directory (),
				ResourceDirectories = new ITaskItem [] { new TaskItem (resPath) },
				ManifestFiles = new ITaskItem [] { new TaskItem (manifestFile) },
				CompiledResourceFlatArchive = new TaskItem (Path.Combine (path, "compiled.flata")),
				OutputFile = outputFile,
				AssemblyIdentityMapFile = Path.Combine (path, "foo.map"),
				VersionCodePattern = versionCodePattern,
			};
			Assert.IsFalse (task.Execute (), "task should have failed.");
			Assert.AreEqual (1, errors.Count, $"One error should have been raised. {string.Join (" ", errors.Select (e => e.Message))}");
			Assert.AreEqual (errorCode, errors [0].Code, $"Error Code should have been {errorCode}");
			Assert.AreEqual (manifestFile, errors [0].File, $"Error File should have been {manifestFile}");
			Directory.Delete (Path.Combine (Root, path), recursive: true);
		}
	}
}
