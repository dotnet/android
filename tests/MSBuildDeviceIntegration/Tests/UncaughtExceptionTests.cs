using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Xamarin.Android.Tasks;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[TestCategory ("UsesDevice")]
	public class UncaughtExceptionTests : DeviceTest
	{
		class LogcatLine
		{
			public string Text;
			public bool Found = false;
			public int SequenceNumber = -1;
			public int Count = 0;
		};

		[TestMethod]
		[CombinatorialData]
		public void FatalManagedExceptionTerminatesProcess ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			string packageName = PackageUtils.MakePackageName (runtime).ToLowerInvariant ();
			var app = new XamarinAndroidApplicationProject (packageName: packageName) {
				IsRelease = true,
			};
			app.SetRuntime (runtime);
			app.SetRuntimeIdentifiers (new [] { DeviceAbi });
			app.SetDefaultTargetDevice ();
			app.OtherBuildItems.Add (new BuildItem ("AndroidEnvironment", "logging.env") {
				TextContent = () => "debug.dotnet.log=timing\ndebug.dotnet.max_grefc=1234",
			});
			app.MainActivity = app.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", """
				#pragma warning disable CS0618
				using var timing = new Android.Runtime.TimingLogger ("FatalExceptionTiming");
				#pragma warning restore CS0618
				throw new InvalidOperationException ("FatalManagedExceptionTerminatesProcess");
				""");

			using var builder = CreateApkBuilder (packageName: packageName);
			Assert.IsTrue (builder.Install (app), "Install should have succeeded.");
			ClearAdbLogcat ();

			string logcatPath = Path.Combine (Root, builder.ProjectDirectory, "fatal-exception-logcat.log");
			var deviceProperties = new Dictionary<string, string> ();
			try {
				foreach (string name in new [] { "debug.dotnet.log", "debug.dotnet.max_grefc" }) {
					var (code, output, error) = RunAdbCommandWithExitCode ($"shell getprop {name}");
					Assert.AreEqual (0, code, $"Could not read {name}: {error}");
					deviceProperties.Add (name, output.TrimEnd ('\r', '\n'));
					Assert.IsEmpty (ClearShellProp (name), $"Could not clear {name}.");
				}
				Assert.IsTrue (MonitorAdbLogcat (
					line => line.Contains ("System.InvalidOperationException") && line.Contains ("FatalManagedExceptionTerminatesProcess"),
					logcatPath,
					timeout: ActivityStartTimeoutInSeconds,
					onMonitoringStarted: () => StartActivityAndAssert (app)),
					"The expected managed exception should have been logged.");
			} finally {
				var restoreFailures = new List<string> ();
				foreach (var property in deviceProperties) {
					string value = property.Value.Replace ("'", "'\\''");
					var (code, output, error) = RunAdbCommandWithExitCode ($"shell setprop {property.Key} '{value}'");
					if (code != 0)
						restoreFailures.Add ($"Could not restore {property.Key}: {output}{error}");
				}
				Assert.IsEmpty (restoreFailures, string.Join (Environment.NewLine, restoreFailures));
			}
			string remainingPids = "";
			bool processExited = false;
			var timeout = TimeSpan.FromSeconds (30);
			var stopwatch = Stopwatch.StartNew ();
			while (stopwatch.Elapsed < timeout) {
				int queryTimeout = (int) (timeout - stopwatch.Elapsed).TotalSeconds;
				if (queryTimeout < 1) {
					break;
				}
				var (exitCode, output, error) = RunAdbCommandWithExitCode ($"shell pidof {app.PackageName}", timeout: queryTimeout);
				Assert.IsTrue (exitCode == 0 || exitCode == 1,
					$"Could not query the app process: exit code {exitCode}, stdout: {output}, stderr: {error}");
				Assert.IsEmpty (error, "Querying the app process should not write to stderr.");
				remainingPids = output.Trim ();
				processExited = exitCode == 1 && remainingPids.Length == 0 && stopwatch.Elapsed < timeout;
				if (processExited || stopwatch.Elapsed >= timeout) {
					break;
				}
				Thread.Sleep ((int) Math.Min (1000, Math.Max (0, (timeout - stopwatch.Elapsed).TotalMilliseconds)));
			}
			Console.Out.WriteLine (RunAdbCommand ("logcat -d -b crash"));

			Assert.IsTrue (processExited,
				$"A fatal managed exception should terminate {app.PackageName} within 30 seconds. Remaining PIDs: {remainingPids}");
			var (logExitCode, logOutput, logError) = RunAdbCommandWithExitCode ("logcat -d");
			Assert.AreEqual (0, logExitCode, $"Could not read logcat: {logError}");
			Assert.MatchesRegex (@"\bW\s+DOTNET-gc\s*:\s+Overriding max JNI Global Reference count to 1234", logOutput,
				"Native GC diagnostics should retain their warning level under the DOTNET-gc tag.");
			Assert.MatchesRegex (@"\bI\s+DOTNET-timing\s*:\s+FatalExceptionTiming", logOutput,
				"Managed timing diagnostics should use the DOTNET-timing tag when timing is enabled.");
			Assert.IsFalse (logOutput.Contains (
				"No implementation found for void net.dot.android.Runtime.propagateUncaughtException"),
				"The uncaught exception handler should not call a missing native method.");
		}

		[TestMethod]
		[CombinatorialData]
		public void EnsureUncaughtExceptionWorks ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			bool isRelease = runtime == AndroidRuntime.NativeAOT;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}

			var lib = new XamarinAndroidBindingProject {
				ProjectName = "Scratch.Try",
				AndroidClassParser = "class-parse",
			};
			lib.SetRuntime (runtime);

			lib.Imports.Add (
				new Import (() => "Directory.Build.targets") {
					TextContent = () =>
@"<Project>
	<PropertyGroup>
		<JavacSourceVersion>1.8</JavacSourceVersion>
		<JavacTargetVersion>1.8</JavacTargetVersion>
		<Javac>javac</Javac>
		<Jar>jar</Jar>
	</PropertyGroup>
	<ItemGroup>
		<JavaSource Include=""java\**\*.java"" />
		<AndroidJavaSource Include=""@(JavaSource)"" Bind=""False"" />
	</ItemGroup>
	<ItemGroup>
		<EmbeddedJar Include=""$(OutputPath)try.jar"" />
	</ItemGroup>
	<Target Name=""_BuildJar""
		AfterTargets=""ResolveAssemblyReferences""
		Inputs=""@(JavaSource);$(MSBuildThisFile)""
		Outputs=""$(OutputPath)try.jar"">
		<PropertyGroup>
			<_Classes>$(IntermediateOutputPath)classes</_Classes>
		</PropertyGroup>
		<RemoveDir Directories=""$(_Classes)""/>
		<MakeDir Directories=""$(_Classes)"" />
		<Exec Command=""$(Javac) -source $(JavacSourceVersion) -target $(JavacTargetVersion) -d &quot;$(_Classes)&quot; @(JavaSource->'&quot;%(Identity)&quot;', ' ')"" />
		<Exec Command=""$(Jar) cf &quot;$(OutputPath)try.jar&quot; -C &quot;$(_Classes)&quot; ."" />
	</Target>
</Project>
"
			});

			lib.Sources.Add (
				new BuildItem.NoActionResource ("java\\testing\\Run.java") {
					Encoding = new System.Text.UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
					TextContent = () =>
@"package testing;

public final class Run {
	private Run() {
	}

	public static interface CatchThrowableHandler {
		void onCatch(Throwable t);
	}

	public static final void tryCatchFinally (Runnable r, CatchThrowableHandler c, Runnable f) {
		try {
			r.run();
		}
		catch (Throwable t) {
			c.onCatch(t);
		}
		finally {
			f.run();
		}
	}
}
"
			});

			var app = new XamarinAndroidApplicationProject (packageName: PackageUtils.MakePackageName (runtime)) {
				IsRelease = isRelease,
				ProjectName = "Scratch.JMJMException",
			};
			app.SetRuntime (runtime);

			app.SetDefaultTargetDevice ();
			app.AddReference (lib);

			app.Sources.Remove (app.GetItem ("MainActivity.cs"));

			string mainActivityTemplate = @"using System;
using Android.App;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Widget;
using Testing;

namespace Scratch.JMJMException
{
	[Register (""${JAVA_PACKAGENAME}.MainActivity""), Activity (Label = ""${PROJECT_NAME}"", MainLauncher = true, Icon = ""@drawable/icon"")]
	public class MainActivity : Activity
	{
		protected override void OnCreate (Bundle savedInstanceState)
		{
			base.OnCreate(savedInstanceState);
			Button b = new Button (this) {
				Text = ""Click Me!"",
			};

			Testing.Run.TryCatchFinally (
				new Java.Lang.Runnable (() => {
					Console.WriteLine (""#UET-1# jon: Should be in a Java > Managed [MainActivity.OnCreate] > Java [Run.tryCatchFinally] > Managed [Run] frame. Throwing an exception..."");
					Console.WriteLine (new System.Diagnostics.StackTrace(fNeedFileInfo: true).ToString());
					throw new Exception (""Should be in a Java > Managed [MainActivity.OnCreate] > Java [Run.tryCatchFinally] > Managed [Run] frame. Throwing an exception..."");
				}),
				new MyCatchHandler (),
				new Java.Lang.Runnable (() => {
					Console.WriteLine ($""#UET-3# jon: from Java finally block"");
				})
			);

			SetContentView (b);
		}
	}

	class MyCatchHandler : Java.Lang.Object, Run.ICatchThrowableHandler
	{
		public void OnCatch (Java.Lang.Throwable t)
		{
			Console.WriteLine ($""#UET-2# jon: MyCatchHandler.OnCatch: t={t.ToString()}"");
		}
	}
}
";
			string mainActivity = app.ProcessSourceTemplate (mainActivityTemplate);
			app.Sources.Add (
				new BuildItem.Source ("MainActivity.cs") {
					TextContent = () => mainActivity
				}
			);

			var expectedLogLines = new LogcatLine[] {
				new LogcatLine { Text = "#UET-1#" },
				new LogcatLine { Text = "#UET-2#" },
				new LogcatLine { Text = "#UET-3#" },
			};

			string path = Path.Combine ("temp", TestName);
			using (var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName)))
			using (var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName))) {
				Assert.IsTrue (libBuilder.Build (lib), "Library should have built.");
				Assert.IsTrue (appBuilder.Install (app), "Install should have succeeded.");
				ClearAdbLogcat ();

				string logcatPath = Path.Combine (Root, appBuilder.ProjectDirectory, "logcat.log");
				int sequenceCounter = 0;
				MonitorAdbLogcat (
					(string line) => {
						foreach (LogcatLine ll in expectedLogLines) {
							if (line.IndexOf (ll.Text, StringComparison.Ordinal) < 0) {
								continue;
							}
							ll.Found = true;
							ll.Count++;
							ll.SequenceNumber = sequenceCounter++;
							break;
						}
						return false; // we must examine all the lines, and returning `true` aborts the monitoring process
					},
					logcatPath,
					timeout: 15,
					onMonitoringStarted: () => StartActivityAndAssert (app)
				);
			}

			AssertValidLine (0, 0);
			AssertValidLine (1, 1);
			AssertValidLine (2, 2);

			void AssertValidLine (int idx, int expectedSequence)
			{
				LogcatLine ll = expectedLogLines [idx];
				Assert.IsTrue (ll.Found, $"Logcat line {idx} was not found");
				Assert.IsTrue (ll.Count == 1, $"Logcat line {idx} should have been found only once but it was found {ll.Count} times");
				Assert.IsTrue (ll.SequenceNumber == expectedSequence, $"Logcat line {idx} sequence number should be {expectedSequence} but it was {ll.SequenceNumber}");
			}
		}
	}
}
