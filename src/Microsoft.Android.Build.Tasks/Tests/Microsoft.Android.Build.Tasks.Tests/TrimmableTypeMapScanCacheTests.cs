#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

using Microsoft.Android.Sdk.TrimmableTypeMap;
using Microsoft.Android.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Mono.Cecil;
using Mono.Cecil.Cil;

using MethodAttributes = Mono.Cecil.MethodAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;

namespace Xamarin.Android.Build.Tests;

/// <summary>
/// Verifies that <see cref="JavaPeerScanCache"/> reuses unchanged per-assembly scan results
/// and that every cached scan matches a full uncached scan of the same inputs.
/// </summary>
[TestClass]
[DoNotParallelize]
public class TrimmableTypeMapScanCacheTests : BaseTest
{
	const string AppBase = "Lib";

	string directory = "";
	string monoAndroidPath = "";

	[TestInitialize]
	public void Setup ()
	{
		var monoAndroid = FindMonoAndroidDll ();
		if (monoAndroid is null) {
			Assert.Inconclusive ("Mono.Android.dll not found; skipping.");
			return;
		}
		directory = Path.Combine (Root, "temp", TestName);
		if (Directory.Exists (directory)) {
			Directory.Delete (directory, recursive: true);
		}
		Directory.CreateDirectory (directory);
		monoAndroidPath = Path.Combine (directory, "Mono.Android.dll");
		File.Copy (monoAndroid, monoAndroidPath);
	}

	[TestMethod]
	public void UnchangedInputsReuseEveryAssembly ()
	{
		WriteLibrary ();
		WriteApp ();
		var cache = new JavaPeerScanCache ();

		var cold = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.AreEqual (new JavaPeerScanStatistics (3, 0, 3, 3), cold.Statistics);

		var hit = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.AreEqual (new JavaPeerScanStatistics (3, 3, 0, 0), hit.Statistics);
	}

	[TestMethod]
	public void NonJavaAppEditRescansOnlyTheApp ()
	{
		WriteLibrary ();
		WriteApp (message: "first");
		var cache = new JavaPeerScanCache ();
		AssertMatchesFullScan (cache, Inputs ("Lib", "App"));

		WriteApp (message: "second");
		var result = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		// Rescanning App indexes Lib and Mono.Android to resolve its base types, but reuses their peers.
		Assert.AreEqual (new JavaPeerScanStatistics (3, 2, 1, 3), result.Statistics);
	}

	[TestMethod]
	public void AddingAndRemovingActivityAndOverrideIsObserved ()
	{
		WriteLibrary ();
		WriteApp ();
		var cache = new JavaPeerScanCache ();
		var initial = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.IsFalse (initial.Peers.Any (p => p.ManagedTypeName == "App.SecondActivity"));

		WriteApp (secondActivity: true);
		var added = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.IsTrue (added.Peers.Any (p => p.ManagedTypeName == "App.SecondActivity"));
		Assert.AreEqual (1, added.Statistics?.ScannedAssemblyCount);

		WriteApp (secondActivity: true, overrideOnCreate: true);
		var overridden = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.AreNotEqual (added.Digest, overridden.Digest, "Adding an override must change the outputs.");

		WriteApp ();
		var removed = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.AreEqual (initial.Digest, removed.Digest);
	}

	[TestMethod]
	public void ChangedDependencyBaseTypeRescansUnchangedDependent ()
	{
		WriteLibrary ();
		WriteApp ();
		var cache = new JavaPeerScanCache ();
		var initial = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));

		WriteLibrary (registeredName: "my/lib/RenamedBase");
		var changed = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.AreEqual (new JavaPeerScanStatistics (3, 1, 2, 3), changed.Statistics, "Both the library and its unchanged dependent must be rescanned.");
		Assert.AreEqual ("my/lib/RenamedBase", GetPeer (changed, "App.MainActivity").BaseJavaName);
		Assert.AreNotEqual (initial.Digest, changed.Digest);
	}

	[TestMethod]
	public void ChangedDependencyRescansEveryDependentResolvingItInOneScan ()
	{
		// App and App2 consult Lib only to compute an [Export] signature. Within one scan the second
		// lookup of Lib is served by the scanner's per-scan assembly lookup memo, so that memo hit alone
		// must record App2's dependency on Lib. Lib.BaseActivity is registered so the descriptor comes
		// from its [Register] attribute rather than a memoized base-type analysis that also records Lib.
		WriteLibrary (registeredName: "my/lib/Base");
		WriteExportingApp ("App");
		WriteExportingApp ("App2");
		var cache = new JavaPeerScanCache ();
		var inputs = Inputs ("Lib", "App", "App2");
		AssertMatchesFullScan (cache, inputs);

		WriteLibrary (registeredName: "my/lib/RenamedBase");
		var changed = AssertMatchesFullScan (cache, inputs);
		Assert.AreEqual (3, changed.Statistics?.ScannedAssemblyCount, "Lib and both unchanged dependents must be rescanned.");
		foreach (var app in new [] { "App", "App2" }) {
			Assert.AreEqual ("(Lmy/lib/RenamedBase;)V",
				GetPeer (changed, $"{app}.Exporter").MarshalMethods.Single (m => m.JniName == "take").JniSignature);
		}
	}

	[TestMethod]
	public void TypeForwarderChangesRescanUnchangedDependent ()
	{
		WriteLibrary ();
		WriteApp ();
		var cache = new JavaPeerScanCache ();
		AssertMatchesFullScan (cache, Inputs ("Lib", "App"));

		// Move Lib.BaseActivity into Lib2 and forward it from Lib; App still references Lib.
		WriteLibrary (assemblyName: "Lib2", registeredName: "my/lib2/Base");
		WriteLibrary (forwardTo: "Lib2");
		var forwarded = AssertMatchesFullScan (cache, Inputs ("Lib", "Lib2", "App"));
		Assert.AreEqual ("my/lib2/Base", GetPeer (forwarded, "App.MainActivity").BaseJavaName);

		// Change only the forwarded-to assembly.
		WriteLibrary (assemblyName: "Lib2", registeredName: "my/lib2/ChangedBase");
		var retargeted = AssertMatchesFullScan (cache, Inputs ("Lib", "Lib2", "App"));
		Assert.AreEqual ("my/lib2/ChangedBase", GetPeer (retargeted, "App.MainActivity").BaseJavaName);
		Assert.AreEqual (2, retargeted.Statistics?.ScannedAssemblyCount, "Lib2 and App must be rescanned; Lib (the forwarder) is unaffected.");
	}

	[TestMethod]
	public void EarlierDefinitionOfTypeOnlyConnectorRescansUnchangedDependent ()
	{
		// Lib.BaseActivity.OnEvent's connector names Lib.EventInvoker without an assembly, and Lib
		// does not define it, so the scanner searches every assembly in order for its first definition.
		WriteLibrary ();
		WriteApp (overrideOnEvent: true);
		WriteInvokerHost ("Late");
		var cache = new JavaPeerScanCache ();
		var late = AssertMatchesFullScan (cache, Inputs ("Lib", "App", "Late"));
		Assert.AreEqual ("Late", GetOnEvent (late).DeclaringAssemblyName);

		WriteInvokerHost ("Early");
		var early = AssertMatchesFullScan (cache, Inputs ("Early", "Lib", "App", "Late"));
		Assert.AreEqual ("Early", GetOnEvent (early).DeclaringAssemblyName);

		static MarshalMethodInfo GetOnEvent (RunResult result) =>
			GetPeer (result, "App.MainActivity").MarshalMethods.Single (m => m.JniName == "onEvent");
	}

	[TestMethod]
	public void NewlyPresentDependencyAndStaleReferenceDiagnosticsAreObserved ()
	{
		WriteApp (markedActivity: true);
		var cache = new JavaPeerScanCache ();

		// Lib is absent: MainActivity's base cannot be resolved, the IMarker reference is ignored.
		var absent = AssertMatchesFullScan (cache, Inputs ("App"));
		Assert.IsFalse (absent.Peers.Any (p => p.ManagedTypeName == "App.MainActivity"));
		Assert.IsTrue (absent.Peers.Any (p => p.ManagedTypeName == "App.MarkedActivity"));

		// Lib appears without IMarker: App must be rescanned and the stale reference reported.
		WriteLibrary (includeMarker: false);
		var stale = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.IsTrue (stale.Peers.Any (p => p.ManagedTypeName == "App.MainActivity"));
		Assert.IsFalse (stale.Peers.Any (p => p.ManagedTypeName == "App.MarkedActivity"));
		Assert.IsTrue (stale.Logs.Any (l => l.StartsWith ("LogUnresolvableJavaPeerSkippedWarning(App.MarkedActivity,App,Lib.IMarker,Lib,", StringComparison.Ordinal)));

		var replayed = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.AreEqual (new JavaPeerScanStatistics (3, 3, 0, 0), replayed.Statistics);
		Assert.AreSequenceEqual (stale.Logs.ToArray (), replayed.Logs.ToArray (), "Cached diagnostics must be replayed.");

		WriteLibrary ();
		var fixedLib = AssertMatchesFullScan (cache, Inputs ("Lib", "App"));
		Assert.IsTrue (fixedLib.Peers.Any (p => p.ManagedTypeName == "App.MarkedActivity"));
		Assert.IsFalse (fixedLib.Logs.Any (l => l.StartsWith ("LogUnresolvableJavaPeerSkippedWarning", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void ReferenceAndImplementationDuplicatesMatchFullScan ()
	{
		WriteLibrary ();
		WriteApp (fileName: "ref/App.dll", referenceAssembly: true);
		WriteApp (secondActivity: true);
		var cache = new JavaPeerScanCache ();
		var paths = new [] { monoAndroidPath, Path.Combine (directory, "ref", "App.dll"), Path.Combine (directory, "Lib.dll"), Path.Combine (directory, "App.dll") };

		var cold = AssertMatchesFullScan (cache, paths);
		Assert.IsTrue (cold.Peers.Any (p => p.ManagedTypeName == "App.SecondActivity"), "The implementation assembly must win over the reference assembly.");
		var hit = AssertMatchesFullScan (cache, paths);
		Assert.AreEqual (new JavaPeerScanStatistics (3, 3, 0, 0), hit.Statistics);

		WriteApp (fileName: "ref/App.dll", referenceAssembly: true, overrideOnCreate: true);
		AssertMatchesFullScan (cache, paths);
	}

	[TestMethod]
	public void ChangedScanContextRescansEverything ()
	{
		WriteLibrary ();
		WriteApp ();
		var cache = new JavaPeerScanCache ();
		AssertMatchesFullScan (cache, Inputs ("Lib", "App"));

		var result = AssertMatchesFullScan (cache, Inputs ("Lib", "App"), extraFrameworkAssembly: "Lib");
		Assert.AreEqual (new JavaPeerScanStatistics (3, 0, 3, 3), result.Statistics);
	}

	[TestMethod]
	public void ForcedPartialRescansMatchFullScan ()
	{
		WriteLibrary ();
		WriteApp (secondActivity: true, overrideOnCreate: true);
		var cache = new JavaPeerScanCache ();
		var inputs = Inputs ("Lib", "App");
		var full = AssertMatchesFullScan (cache, inputs);
		foreach (var name in new [] { "Mono.Android", "Lib", "App" }) {
			cache.ForceRescan = n => n == name;
			Assert.AreEqual (full.Digest, AssertMatchesFullScan (cache, inputs).Digest, $"Rescanning only {name} must not change outputs.");
		}
	}

	[TestMethod]
	public void RidSpecificCallbackMismatchIsDetectedWithCachedFacts ()
	{
		const string arm64Path = "/packages/runtimes/android-arm64/lib/net11.0-android/RidSpecificCallbacks.dll";
		const string x64Path = "/packages/runtimes/android-x64/lib/net11.0-android/RidSpecificCallbacks.dll";
		var cache = new JavaPeerScanCache ();

		List<JavaPeerInfo> Scan (bool x64Callback)
		{
			using var arm64Assembly = TrimmableTypeMapRidCallbackTests.CreateCallbackAssembly (includeCallback: true);
			using var x64Assembly = TrimmableTypeMapRidCallbackTests.CreateCallbackAssembly (includeCallback: x64Callback);
			using var arm64 = new PEReader (arm64Assembly);
			using var x64 = new PEReader (x64Assembly);
			using var scanner = new JavaPeerScanner ();
			return scanner.Scan ([
				new AssemblyInput ("RidSpecificCallbacks", arm64Path, arm64),
				new AssemblyInput ("RidSpecificCallbacks", x64Path, x64),
			], cache);
		}

		Scan (x64Callback: true);
		Scan (x64Callback: true);
		// Comparing callback metadata needs both indexes even when the scan result is reused.
		Assert.AreEqual (new JavaPeerScanStatistics (1, 1, 0, 2), cache.LastStatistics);

		var error = Assert.ThrowsExactly<InvalidOperationException> (() => Scan (x64Callback: false));
		Assert.Contains ("different Java peer callback metadata", error.Message);

		Scan (x64Callback: true);
		Assert.AreEqual (new JavaPeerScanStatistics (1, 1, 0, 2), cache.LastStatistics, "A failed scan must not poison the cache.");
	}

	[TestMethod]
	public void TaskReusesScanCacheAcrossExecutions ()
	{
		WriteLibrary ();
		WriteApp (message: "first");
		var messages = new List<BuildMessageEventArgs> ();
		// One engine for every execution shares registered task objects, as a reused MSBuild node does.
		var engine = new MockBuildEngine (Console.Out, messages: messages);
		var output = Path.Combine (directory, "typemap");

		string Run (string expectedStatistics)
		{
			messages.Clear ();
			var task = new GenerateTrimmableTypeMap {
				BuildEngine = engine,
				ResolvedAssemblies = Inputs ("Lib", "App").Select (p => (ITaskItem) new TaskItem (p)).ToArray (),
				ResolvedFrameworkAssemblies = [new TaskItem (monoAndroidPath)],
				OutputDirectory = output,
				JavaSourceOutputDirectory = Path.Combine (directory, "java"),
				AcwMapOutputFile = Path.Combine (output, "acw-map.txt"),
				TargetFrameworkVersion = "v11.0",
				TypeMapFingerprintsFile = Path.Combine (output, "typemap-fingerprints.txt"),
			};
			Assert.IsTrue (task.Execute ());
			Assert.IsTrue (messages.Any (m => m.Message == $"Java peer scan cache: {expectedStatistics}"),
				$"Expected scan cache statistics '{expectedStatistics}'.");
			return File.ReadAllText (Path.Combine (output, "acw-map.txt"));
		}

		var cold = Run ("reused 0, scanned 3, indexed 3 of 3 assemblies.");
		var hit = Run ("reused 3, scanned 0, indexed 0 of 3 assemblies.");
		Assert.AreEqual (cold, hit);
		WriteApp (message: "second", secondActivity: true);
		var edited = Run ("reused 2, scanned 1, indexed 3 of 3 assemblies.");
		Assert.Contains ("SecondActivity", edited);
	}

	[TestMethod]
	[DataRow (false)]
	[DataRow (true)]
	public void MSBuildReusesScanCacheWithinNode (bool multithreaded)
	{
		WriteLibrary ();
		WriteApp (message: "first");
		WriteApp (fileName: "App.edited.dll", message: "second", secondActivity: true);
		var taskAssembly = typeof (TrimmableTypeMapScanCacheTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute> ()
			.Single (attribute => attribute.Key == "AndroidTaskAssembly").Value
			?? throw new InvalidOperationException ("Missing task assembly path.");
		var project = Path.Combine (directory, "Build.proj");
		File.WriteAllText (project, $$"""
			<Project>
			  <UsingTask TaskName="Microsoft.Android.Tasks.GenerateTrimmableTypeMap" AssemblyFile="{{taskAssembly}}" />
			  <PropertyGroup>
			    <TypeMapDir>$(MSBuildThisFileDirectory)typemap/</TypeMapDir>
			  </PropertyGroup>
			  <ItemGroup>
			    <Inputs Include="Mono.Android.dll;Lib.dll;App.dll" />
			  </ItemGroup>
			  <Target Name="Generate">
			    <GenerateTrimmableTypeMap
			        ResolvedAssemblies="@(Inputs)"
			        ResolvedFrameworkAssemblies="Mono.Android.dll"
			        OutputDirectory="$(TypeMapDir)"
			        JavaSourceOutputDirectory="$(MSBuildThisFileDirectory)java/"
			        AcwMapOutputFile="$(TypeMapDir)acw-map.txt"
			        TypeMapFingerprintsFile="$(TypeMapDir)typemap-fingerprints.txt"
			        TargetFrameworkVersion="v11.0" />
			  </Target>
			  <Target Name="Build">
			    <CallTarget Targets="Generate" />
			    <Copy SourceFiles="App.edited.dll" DestinationFiles="App.dll" />
			    <MSBuild Projects="$(MSBuildThisFileFullPath)" Targets="Generate" Properties="Edited=true" />
			  </Target>
			</Project>
			""");
		var dotnet = Environment.GetEnvironmentVariable ("DOTNET_HOST_PATH") ?? "dotnet";
		string [] arguments = ["msbuild", project, "-nr:false", "-v:diagnostic", "-t:Build"];
		if (multithreaded) {
			arguments = [.. arguments, "-mt", "-warnaserror:MSB4286,MSB4287,MSB4288"];
		}
		var result = NativeAotBootstrapTestTools.Run (dotnet, arguments);
		var output = result.Output + result.Error;

		Assert.AreEqual (0, result.ExitCode, output);
		Assert.Contains ("Java peer scan cache: reused 0, scanned 3, indexed 3 of 3 assemblies.", output);
		Assert.Contains ("Java peer scan cache: reused 2, scanned 1, indexed 3 of 3 assemblies.", output);
		Assert.Contains ("SecondActivity", File.ReadAllText (Path.Combine (directory, "typemap", "acw-map.txt")));
	}

	sealed record RunResult (string Digest, List<string> Logs, List<JavaPeerInfo> Peers, JavaPeerScanStatistics? Statistics);

	RunResult AssertMatchesFullScan (JavaPeerScanCache cache, IReadOnlyList<string> paths, string? extraFrameworkAssembly = null)
	{
		var cached = Run (cache, paths, extraFrameworkAssembly);
		var full = Run (null, paths, extraFrameworkAssembly);
		Assert.AreSequenceEqual (full.Logs.ToArray (), cached.Logs.ToArray (), "Cached and full scans must log the same diagnostics.");
		Assert.AreEqual (full.Digest, cached.Digest, "Cached and full scans must produce identical outputs.");
		return cached;
	}

	RunResult Run (JavaPeerScanCache? cache, IReadOnlyList<string> paths, string? extraFrameworkAssembly)
	{
		var logs = new List<string> ();
		var logger = DispatchProxy.Create<ITrimmableTypeMapLogger, RecordingLogger> ();
		((RecordingLogger) (object) logger).Logs = logs;
		var inputs = new List<AssemblyInput> ();
		try {
			foreach (var path in paths) {
				var reader = new PEReader (File.OpenRead (path));
				var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader (reader);
				inputs.Add (new AssemblyInput (metadata.GetString (metadata.GetAssemblyDefinition ().Name), path, reader));
			}
			var frameworkNames = new HashSet<string> (StringComparer.OrdinalIgnoreCase) { "Mono.Android", "Java.Interop" };
			if (extraFrameworkAssembly is not null) {
				frameworkNames.Add (extraFrameworkAssembly);
			}
			var generator = new TrimmableTypeMapGenerator (logger) { ScanCache = cache };
			var result = generator.Execute (inputs, new Version (11, 0, 0, 0), frameworkNames,
				manifestConfig: new ManifestConfig ("com.example.cache", AndroidApiLevel: "35", SupportedOSPlatformVersion: "24", RuntimeProviderJavaName: "mono.MonoRuntimeProvider"),
				manifestTemplate: new XDocument (new XElement ("manifest")));
			using var hash = IncrementalHash.CreateHash (HashAlgorithmName.SHA256);
			void Append (string value) => hash.AppendData (Encoding.UTF8.GetBytes (value + "\n"));
			foreach (var assembly in result.GeneratedAssemblies) {
				Append (assembly.Name);
				using var content = new MemoryStream ();
				assembly.Content.CopyTo (content);
				assembly.Content.Dispose ();
				hash.AppendData (content.ToArray ());
			}
			foreach (var source in result.GeneratedJavaSources) {
				Append (source.RelativePath);
				Append (source.Content);
			}
			Append (result.Manifest?.Document.ToString () ?? "");
			Append (string.Join (",", result.ApplicationRegistrationTypes));
			var options = new JsonSerializerOptions { MaxDepth = 64 };
			foreach (var peer in result.AllPeers) {
				Append (JsonSerializer.Serialize (peer, options));
			}
			return new RunResult (Convert.ToHexString (hash.GetHashAndReset ()), logs, result.AllPeers.ToList (), cache?.LastStatistics);
		} finally {
			foreach (var input in inputs) {
				input.Reader.Dispose ();
			}
		}
	}

	static JavaPeerInfo GetPeer (RunResult result, string managedTypeName) =>
		result.Peers.Single (p => p.ManagedTypeName == managedTypeName);

	string [] Inputs (params string [] names) =>
		[monoAndroidPath, .. names.Select (n => Path.Combine (directory, n + ".dll"))];

	/// <summary>
	/// Writes an assembly containing <c>Lib.BaseActivity : Android.App.Activity</c> and the
	/// <c>Lib.IMarker</c> interface, or a forwarder for the activity when <paramref name="forwardTo"/> is set.
	/// </summary>
	void WriteLibrary (string assemblyName = "Lib", string? registeredName = null, string? forwardTo = null, bool includeMarker = true)
	{
		using var monoAndroid = ModuleDefinition.ReadModule (monoAndroidPath);
		using var assembly = CreateAssembly (assemblyName);
		var module = assembly.MainModule;
		if (forwardTo is not null) {
			var target = new AssemblyNameReference (forwardTo, new Version (1, 0, 0, 0));
			module.AssemblyReferences.Add (target);
			module.ExportedTypes.Add (new ExportedType (AppBase, "BaseActivity", module, target) { Attributes = (Mono.Cecil.TypeAttributes) 0x00200000 });
		} else {
			var activity = monoAndroid.GetType ("Android.App.Activity");
			var type = AddSubclass (module, AppBase, "BaseActivity", module.ImportReference (activity),
				module.ImportReference (activity.Methods.Single (m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 0)));
			var register = monoAndroid.GetType ("Android.Runtime.RegisterAttribute");
			var onEvent = new MethodDefinition ("OnEvent",
				MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot, module.TypeSystem.Void);
			onEvent.Body.GetILProcessor ().Emit (OpCodes.Ret);
			var registerMethod = new CustomAttribute (module.ImportReference (register.Methods.Single (m => m.IsConstructor && m.Parameters.Count == 3)));
			foreach (var value in new [] { "onEvent", "()V", "GetOnEventHandler:Lib.EventInvoker" }) {
				registerMethod.ConstructorArguments.Add (new CustomAttributeArgument (module.TypeSystem.String, value));
			}
			onEvent.CustomAttributes.Add (registerMethod);
			type.Methods.Add (onEvent);
			if (includeMarker) {
				module.Types.Add (new TypeDefinition (AppBase, "IMarker",
					TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract));
			}
			if (registeredName is not null) {
				var ctor = module.ImportReference (register.Methods.Single (m => m.IsConstructor && m.Parameters.Count == 1));
				var attribute = new CustomAttribute (ctor);
				attribute.ConstructorArguments.Add (new CustomAttributeArgument (module.TypeSystem.String, registeredName));
				type.CustomAttributes.Add (attribute);
			}
		}
		assembly.Write (Path.Combine (directory, assemblyName + ".dll"));
	}

	/// <summary>
	/// Writes <c>App.MainActivity : Lib.BaseActivity</c>, optionally a second activity, an
	/// <c>OnCreate</c> override, <c>App.MarkedActivity : Activity, Lib.IMarker</c>, and a non-Java
	/// type whose method body returns <paramref name="message"/>.
	/// </summary>
	void WriteApp (string fileName = "App.dll", string message = "", bool secondActivity = false, bool overrideOnCreate = false,
		bool referenceAssembly = false, bool markedActivity = false, bool overrideOnEvent = false)
	{
		using var monoAndroid = ModuleDefinition.ReadModule (monoAndroidPath);
		using var assembly = CreateAssembly ("App");
		var module = assembly.MainModule;
		if (referenceAssembly) {
			var attributeType = new TypeReference ("System.Runtime.CompilerServices", "ReferenceAssemblyAttribute", module, module.TypeSystem.CoreLibrary);
			assembly.CustomAttributes.Add (new CustomAttribute (new MethodReference (".ctor", module.TypeSystem.Void, attributeType) { HasThis = true }));
		}
		var lib = new AssemblyNameReference ("Lib", new Version (1, 0, 0, 0));
		module.AssemblyReferences.Add (lib);
		var baseType = new TypeReference (AppBase, "BaseActivity", module, lib);
		var baseCtor = new MethodReference (".ctor", module.TypeSystem.Void, baseType) { HasThis = true };
		var main = AddSubclass (module, "App", "MainActivity", baseType, baseCtor);
		if (overrideOnCreate) {
			var onCreate = new MethodDefinition ("OnCreate",
				MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.HideBySig, module.TypeSystem.Void);
			onCreate.Parameters.Add (new ParameterDefinition ("savedInstanceState", Mono.Cecil.ParameterAttributes.None,
				module.ImportReference (monoAndroid.GetType ("Android.OS.Bundle"))));
			onCreate.Body.GetILProcessor ().Emit (OpCodes.Ret);
			main.Methods.Add (onCreate);
		}
		if (overrideOnEvent) {
			var onEvent = new MethodDefinition ("OnEvent",
				MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig, module.TypeSystem.Void);
			onEvent.Body.GetILProcessor ().Emit (OpCodes.Ret);
			main.Methods.Add (onEvent);
		}
		if (secondActivity) {
			AddSubclass (module, "App", "SecondActivity", baseType, baseCtor);
		}
		if (markedActivity) {
			var activity = monoAndroid.GetType ("Android.App.Activity");
			var marked = AddSubclass (module, "App", "MarkedActivity", module.ImportReference (activity),
				module.ImportReference (activity.Methods.Single (m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 0)));
			marked.Interfaces.Add (new InterfaceImplementation (new TypeReference (AppBase, "IMarker", module, lib)));
		}
		var plain = new TypeDefinition ("App", "Plain", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
		var get = new MethodDefinition ("GetMessage", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.String);
		var il = get.Body.GetILProcessor ();
		il.Emit (OpCodes.Ldstr, message);
		il.Emit (OpCodes.Ret);
		plain.Methods.Add (get);
		module.Types.Add (plain);
		var path = Path.Combine (directory, fileName);
		Directory.CreateDirectory (Path.GetDirectoryName (path) ?? directory);
		assembly.Write (path);
	}

	/// <summary>
	/// Writes <c>{assemblyName}.Exporter : Android.App.Activity</c> with
	/// <c>[Export ("take")] void Take (Lib.BaseActivity)</c>; Lib is consulted only for that signature.
	/// </summary>
	void WriteExportingApp (string assemblyName)
	{
		using var monoAndroid = ModuleDefinition.ReadModule (monoAndroidPath);
		using var assembly = CreateAssembly (assemblyName);
		var module = assembly.MainModule;
		var activity = monoAndroid.GetType ("Android.App.Activity");
		var activityReference = module.ImportReference (activity);
		var exporter = AddSubclass (module, assemblyName, "Exporter", activityReference,
			module.ImportReference (activity.Methods.Single (m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 0)));
		var lib = new AssemblyNameReference ("Lib", new Version (1, 0, 0, 0));
		module.AssemblyReferences.Add (lib);
		var take = new MethodDefinition ("Take", MethodAttributes.Public | MethodAttributes.HideBySig, module.TypeSystem.Void);
		take.Parameters.Add (new ParameterDefinition ("value", Mono.Cecil.ParameterAttributes.None, new TypeReference (AppBase, "BaseActivity", module, lib)));
		var exportType = new TypeReference ("Java.Interop", "ExportAttribute", module, activityReference.Scope);
		var export = new CustomAttribute (new MethodReference (".ctor", module.TypeSystem.Void, exportType) {
			HasThis = true,
			Parameters = { new ParameterDefinition (module.TypeSystem.String) },
		});
		export.ConstructorArguments.Add (new CustomAttributeArgument (module.TypeSystem.String, "take"));
		take.CustomAttributes.Add (export);
		take.Body.GetILProcessor ().Emit (OpCodes.Ret);
		exporter.Methods.Add (take);
		assembly.Write (Path.Combine (directory, assemblyName + ".dll"));
	}

	/// <summary>Writes an assembly that defines <c>Lib.EventInvoker</c>.</summary>
	void WriteInvokerHost (string assemblyName)
	{
		using var assembly = CreateAssembly (assemblyName);
		var module = assembly.MainModule;
		module.Types.Add (new TypeDefinition (AppBase, "EventInvoker", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object));
		assembly.Write (Path.Combine (directory, assemblyName + ".dll"));
	}

	static AssemblyDefinition CreateAssembly (string name) =>
		AssemblyDefinition.CreateAssembly (new AssemblyNameDefinition (name, new Version (1, 0, 0, 0)), name, ModuleKind.Dll);

	static TypeDefinition AddSubclass (ModuleDefinition module, string ns, string name, TypeReference baseType, MethodReference baseCtor)
	{
		var type = new TypeDefinition (ns, name, TypeAttributes.Public | TypeAttributes.Class, baseType);
		var ctor = new MethodDefinition (".ctor",
			MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
			module.TypeSystem.Void);
		var il = ctor.Body.GetILProcessor ();
		il.Emit (OpCodes.Ldarg_0);
		il.Emit (OpCodes.Call, baseCtor);
		il.Emit (OpCodes.Ret);
		type.Methods.Add (ctor);
		module.Types.Add (type);
		return type;
	}

	static string? FindMonoAndroidDll ()
	{
		var binDirectory = Path.GetFullPath (Path.Combine (AppContext.BaseDirectory, "..", "..", "..", "bin"));
		if (!Directory.Exists (binDirectory)) {
			return null;
		}
		return Directory.EnumerateFiles (binDirectory, "Mono.Android.dll", SearchOption.AllDirectories)
			.FirstOrDefault (candidate =>
				candidate.Contains ($"{Path.DirectorySeparatorChar}Microsoft.Android.Ref.", StringComparison.Ordinal) &&
				candidate.Contains ($"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
	}

	public class RecordingLogger : DispatchProxy
	{
		public List<string> Logs { get; set; } = [];

		protected override object? Invoke (MethodInfo? targetMethod, object? []? args)
		{
			Logs.Add ($"{targetMethod?.Name}({string.Join (",", args ?? [])})");
			return null;
		}
	}
}
