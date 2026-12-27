using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security;
using System.Text;
using System.Text.Json;
using Java.Interop.Tools.Cecil;
using Microsoft.Build.Utilities;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Linker;
using Mono.Tuner;
using MonoDroid.Tuner;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;
using Xamarin.ProjectTools;
using SR = System.Reflection;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class LinkerTests : BaseTest
	{
		void Logger (TraceLevel level, string message) =>
			Console.WriteLine ($"{level}: {message}");

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void LinkAssembliesNoShrinkLegacyCompatibilityFixups (bool enabled)
		{
			var task = new TestableLinkAssembliesNoShrink {
				AddKeepAlives = true,
				BuildEngine = new MockBuildEngine (Console.Out),
				EnableLegacyCompatibilityAssemblyFixups = enabled,
				UseDesignerAssembly = true,
			};
			var resolver = new DirectoryAssemblyResolver (Logger, false);
			using var pipeline = new AssemblyPipeline (resolver);
			var context = new MSBuildLinkContext (resolver, task.Log);

			task.BuildPipelineForTest (pipeline, context);

			Assert.AreEqual (enabled, pipeline.Steps.Any (step => step is FixAbstractMethodsStep),
				$"{nameof (FixAbstractMethodsStep)} presence should match the compatibility fixup setting.");
			Assert.AreEqual (enabled, pipeline.Steps.Any (step => step is FixLegacyResourceDesignerStep),
				$"{nameof (FixLegacyResourceDesignerStep)} presence should match the compatibility fixup setting.");
			Assert.AreEqual (enabled, pipeline.Steps.Any (step => step is AddKeepAlivesStep),
				$"{nameof (AddKeepAlivesStep)} presence should match the compatibility fixup setting.");
			Assert.AreEqual (enabled ? 4 : 1, pipeline.Steps.Count,
				"Only requested compatibility fixups and the assembly-copy step should run; JCW generation is handled by the trimmable generator.");
			Assert.IsTrue (pipeline.Steps.Any (step => step is SaveChangedAssemblyStep), $"{nameof (SaveChangedAssemblyStep)} should always run.");
		}

		sealed class TestableLinkAssembliesNoShrink : LinkAssembliesNoShrink
		{
			public void BuildPipelineForTest (AssemblyPipeline pipeline, MSBuildLinkContext context) =>
				BuildPipeline (pipeline, context);
		}

#nullable enable
		[TestMethod]
		public void LinkAssembliesNoShrinkPreservesDefaultEnumerator ()
		{
			var path = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (path);
			var loadContext = new AssemblyLoadContext (TestName, isCollectible: true);
			try {
				var androidPath = Path.Combine (path, "Mono.Android.dll");
				var sourcePath = Path.Combine (path, "EnumerableBinding.dll");
				var destinationPath = Path.Combine (path, "linked", "EnumerableBinding.dll");
				using (var android = CreateFauxMonoAndroidAssembly ())
				using (var library = AssemblyDefinition.CreateAssembly (new AssemblyNameDefinition ("EnumerableBinding", new Version ()), "EnumerableBinding", ModuleKind.Dll)) {
					var javaObject = android.MainModule.GetType ("Java.Lang.Object");
					javaObject.BaseType = android.MainModule.TypeSystem.Object;
					var error = android.MainModule.GetType ("Java.Lang.AbstractMethodError");
					error.BaseType = android.MainModule.ImportReference (typeof (Exception));
					var ctor = error.Methods.Single ();
					ctor.Attributes |= MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
					ctor.Body.Instructions.Add (Instruction.Create (OpCodes.Ldarg_0));
					ctor.Body.Instructions.Add (Instruction.Create (OpCodes.Call, android.MainModule.ImportReference (typeof (Exception).GetConstructor (Type.EmptyTypes))));
					ctor.Body.Instructions.Add (Instruction.Create (OpCodes.Ret));
					android.Write (androidPath);

					var module = library.MainModule;
					var iterable = new TypeDefinition ("Example", "IIterable", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
					var enumerable = module.ImportReference (typeof (System.Collections.IEnumerable));
					iterable.Interfaces.Add (new InterfaceImplementation (enumerable));
					var getEnumerator = module.ImportReference (typeof (System.Collections.IEnumerable).GetMethod (nameof (System.Collections.IEnumerable.GetEnumerator)));
					var defaultEnumerator = new MethodDefinition ("System.Collections.IEnumerable.GetEnumerator",
						MethodAttributes.Private | MethodAttributes.Final | MethodAttributes.Virtual, getEnumerator.ReturnType);
					defaultEnumerator.Overrides.Add (getEnumerator);
					defaultEnumerator.Body.Instructions.Add (Instruction.Create (OpCodes.Ldstr, "x"));
					defaultEnumerator.Body.Instructions.Add (Instruction.Create (OpCodes.Callvirt, module.ImportReference (typeof (string).GetMethod (nameof (string.GetEnumerator)))));
					defaultEnumerator.Body.Instructions.Add (Instruction.Create (OpCodes.Ret));
					iterable.Methods.Add (defaultEnumerator);
					iterable.Methods.Add (new MethodDefinition ("MissingMethod",
						MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual | MethodAttributes.NewSlot, module.TypeSystem.Void));
					module.Types.Add (iterable);

					var peer = new TypeDefinition ("Example", "Peer", TypeAttributes.Public, module.ImportReference (javaObject));
					peer.Interfaces.Add (new InterfaceImplementation (iterable));
					// Roslyn also lists inherited interfaces in the class's InterfaceImpl table.
					peer.Interfaces.Add (new InterfaceImplementation (enumerable));
					module.Types.Add (peer);
					library.Write (sourcePath);
				}

				var source = new TaskItem (sourcePath);
				source.SetMetadata ("Abi", "arm64-v8a");
				source.SetMetadata ("TargetFrameworkIdentifier", "MonoAndroid");
				var androidItem = new TaskItem (androidPath);
				androidItem.SetMetadata ("Abi", "arm64-v8a");
				var runtime = new TaskItem (typeof (object).Assembly.Location);
				runtime.SetMetadata ("Abi", "arm64-v8a");
				var destination = new TaskItem (destinationPath);
				destination.SetMetadata ("Abi", "arm64-v8a");
				var task = new LinkAssembliesNoShrink {
					BuildEngine = new MockBuildEngine (Console.Out),
					EnableLegacyCompatibilityAssemblyFixups = true,
					DestinationFiles = [destination],
					ResolvedAssemblies = [source, androidItem, runtime],
					ResolvedUserAssemblies = [source],
					SourceFiles = [source],
					TargetName = "App",
				};

				Assert.IsTrue (task.Execute ());
				using var androidStream = File.OpenRead (androidPath);
				using var bindingStream = File.OpenRead (destinationPath);
				loadContext.LoadFromStream (androidStream);
				var peerType = loadContext.LoadFromStream (bindingStream).GetType ("Example.Peer");
				Assert.IsNotNull (peerType);
				Assert.IsNotNull (peerType.GetMethod ("MissingMethod"), "The fixup must still repair missing abstract members.");
				var instance = (System.Collections.IEnumerable) RuntimeHelpers.GetUninitializedObject (peerType);
				Assert.AreEqual ('x', instance.OfType<char> ().Single ());
			} finally {
				loadContext.Unload ();
				Directory.Delete (path, recursive: true);
			}
		}
#nullable restore

		[TestMethod]
		public void LinkAssembliesNoShrinkCopiesJavaPeersWithoutLegacyImport ()
		{
			var path = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (path);
			try {
				var androidPath = Path.Combine (path, "Mono.Android.dll");
				var assemblyPath = Path.Combine (path, "App.dll");
				var destinationPath = Path.Combine (path, "linked", "App.dll");
				using (var android = CreateFauxMonoAndroidAssembly ())
				using (var assembly = AssemblyDefinition.CreateAssembly (new AssemblyNameDefinition ("App", new Version ()), "App", ModuleKind.Dll)) {
					android.Write (androidPath);
					var module = assembly.MainModule;
					var peer = new TypeDefinition ("Example", "Peer", TypeAttributes.Public,
						module.ImportReference (android.MainModule.GetType ("Java.Lang.Object")));
					module.Types.Add (peer);
					var method = new MethodDefinition ("Callback", MethodAttributes.Public | MethodAttributes.Virtual, module.TypeSystem.Void);
					method.Body.Instructions.Add (Instruction.Create (OpCodes.Ret));
					var registerType = new TypeReference ("Android.Runtime", "RegisterAttribute", module, peer.BaseType.Scope);
					var registerConstructor = new MethodReference (".ctor", module.TypeSystem.Void, registerType) { HasThis = true };
					registerConstructor.Parameters.Add (new ParameterDefinition (module.TypeSystem.String));
					var register = new CustomAttribute (registerConstructor);
					register.ConstructorArguments.Add (new CustomAttributeArgument (module.TypeSystem.String, "callback"));
					method.CustomAttributes.Add (register);
					peer.Methods.Add (method);
					assembly.Write (assemblyPath);
				}

				var source = new TaskItem (assemblyPath);
				source.SetMetadata ("Abi", "arm64-v8a");
				source.SetMetadata ("TargetFrameworkIdentifier", "MonoAndroid");
				var destination = new TaskItem (destinationPath);
				destination.SetMetadata ("Abi", "arm64-v8a");
				var androidItem = new TaskItem (androidPath);
				androidItem.SetMetadata ("Abi", "arm64-v8a");
				var task = new LinkAssembliesNoShrink {
					BuildEngine = new MockBuildEngine (Console.Out),
					CodeGenerationTarget = "XAJavaInterop1",
					DestinationFiles = [destination],
					EnableLegacyCompatibilityAssemblyFixups = false,
					ResolvedAssemblies = [source, androidItem],
					ResolvedUserAssemblies = [source],
					SourceFiles = [source],
					TargetName = "App",
				};

				Assert.IsTrue (task.Execute (), "Assembly copying must not reimport Java peers using legacy JNI signatures or connectors.");
				Assert.AreSequenceEqual (File.ReadAllBytes (assemblyPath), File.ReadAllBytes (destinationPath));
				Assert.IsFalse (File.Exists (Path.ChangeExtension (destinationPath, ".jlo.xml")),
					"Legacy Java-object XML should not be generated.");
			} finally {
				Directory.Delete (path, recursive: true);
			}
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void LinkAssembliesNoShrinkConcurrentProjectsUseRelativePaths (bool multithreaded)
		{
			var path = Path.Combine (Root, "temp", TestName);
			TestOutputDirectories [TestId] = path;
			var tasks = SecurityElement.Escape (Path.Combine (TestEnvironment.AndroidMSBuildDirectory, "Xamarin.Android.Build.Tasks.dll"));
			var resources = new List<ProjectResource> ();
			foreach (string name in new [] { "first", "second" }) {
				string input = Path.Combine (path, name, "input");
				Directory.CreateDirectory (input);
				using (var android = CreateFauxMonoAndroidAssembly ()) {
					// Make each project's Mono.Android.dll unique, to detect copies from the wrong project
					android.MainModule.Types.Add (new TypeDefinition ("Marker", name, TypeAttributes.Public));
					android.Write (Path.Combine (input, "Mono.Android.dll"));
					CreateAbstractIfaceImplementation (Path.Combine (input, "DimTest.dll"), android, writeSymbols: true);
				}
				resources.Add (new ProjectResource {
					Path = Path.Combine (name, "link.proj"),
					Content = $"""
						<Project>
						  <UsingTask TaskName="Xamarin.Android.Tasks.LinkAssembliesNoShrink" AssemblyFile="{tasks}" />
						  <ItemGroup>
						    <Source Include="input/DimTest.dll" Abi="arm64-v8a" TargetFrameworkIdentifier="MonoAndroid" />
						    <Source Include="input/Mono.Android.dll" Abi="arm64-v8a" />
						  </ItemGroup>
						  <Target Name="Build">
						    <LinkAssembliesNoShrink SourceFiles="@(Source)" DestinationFiles="@(Source->'linked/%(Filename)%(Extension)')"
						        ResolvedAssemblies="@(Source)" ResolvedUserAssemblies="input/DimTest.dll" TargetName="App" Deterministic="true" ReadSymbols="true" />
						  </Target>
						</Project>
						""",
				});
			}
			resources.Add (new ProjectResource {
				Path = "driver.proj",
				Content = """
					<Project>
					  <Target Name="Build">
					    <MSBuild Projects="first/link.proj;second/link.proj" BuildInParallel="true" />
					  </Target>
					</Project>
					""",
			});
			new XamarinAndroidApplicationProject ().UpdateProjectFiles (path, resources, doNotCleanup: true);

			var dotnet = new DotNetCLI (Path.Combine (path, "driver.proj")) { Verbosity = "diagnostic" };
			dotnet.EnvironmentVariables ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
			dotnet.EnvironmentVariables ["MSBUILDDISABLENODEREUSE"] = "1";
			string [] arguments = multithreaded ?
				["--no-restore", "-m:2", "-mt", "-nr:false", "-warnaserror:MSB4286,MSB4287,MSB4288"] :
				["--no-restore", "-m:2", "-nr:false"];
			Assert.IsTrue (dotnet.Build (msbuildArguments: arguments),
				string.Join (Environment.NewLine, dotnet.LastBuildOutput) + File.ReadAllText (dotnet.ProcessLogFile));
			if (multithreaded) {
				Assert.IsEmpty (dotnet.LastBuildOutput.Where (line =>
					line.Contains (nameof (LinkAssembliesNoShrink), StringComparison.Ordinal) && line.Contains ("ran in TaskHost process", StringComparison.Ordinal)),
					"LinkAssembliesNoShrink must run in-process with -mt.");
			}

			foreach (string name in new [] { "first", "second" }) {
				string root = Path.Combine (path, name);
				Assert.AreSequenceEqual (File.ReadAllBytes (Path.Combine (root, "input", "Mono.Android.dll")), File.ReadAllBytes (Path.Combine (root, "linked", "Mono.Android.dll")), "Unmodified assemblies should be copied from this project's directory.");
				Assert.IsTrue (File.Exists (Path.Combine (root, "linked", "DimTest.pdb")));
				using var assembly = AssemblyDefinition.ReadAssembly (Path.Combine (root, "linked", "DimTest.dll"));
				var type = assembly.MainModule.GetType ("MyNamespace.MyClass");
				Assert.IsTrue (type.Methods.Any (m => m.Name == "MyAbstractMethod"), "FixAbstractMethodsStep should write the modified assembly.");
			}
		}

		[TestMethod]
		public void PostTrimmingSkipsLegacyAbstractFixupsButWarnsAboutAppDomain ()
		{
			var path = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (path);
			try {
				var assemblyPath = Path.Combine (path, "LegacyApp.dll");
				using (var monoAndroid = CreateFauxMonoAndroidAssembly ()) {
					CreateAbstractIfaceImplementation (assemblyPath, monoAndroid);
				}

				using (var assembly = AssemblyDefinition.ReadAssembly (assemblyPath, new ReaderParameters { InMemory = true })) {
					var createDomain = typeof (AppDomain).GetMethod ("CreateDomain", new [] { typeof (string) });
					if (createDomain is null)
						throw new InvalidOperationException ("System.AppDomain.CreateDomain(string) not found.");

					var module = assembly.MainModule;
					var method = new MethodDefinition ("CreateAppDomain", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
					method.Body.Instructions.Add (Instruction.Create (OpCodes.Ldstr, "example"));
					method.Body.Instructions.Add (Instruction.Create (OpCodes.Call, module.ImportReference (createDomain)));
					method.Body.Instructions.Add (Instruction.Create (OpCodes.Pop));
					method.Body.Instructions.Add (Instruction.Create (OpCodes.Ret));
					module.GetType ("MyNamespace.MyClass").Methods.Add (method);
					assembly.Write (assemblyPath);
				}

				using (var assembly = AssemblyDefinition.ReadAssembly (assemblyPath)) {
					var warnings = new List<string> ();
					var step = new PostTrimmingFixAbstractMethodsStep (
						new TypeDefinitionCache (),
						() => throw new InvalidOperationException ("Legacy abstract-method fixup should not run."),
						_ => {},
						warnings.Add,
						enableLegacyCompatibilityAssemblyFixups: false);
					var item = new TaskItem (assemblyPath);
					var context = new StepContext (item, item);
					step.ProcessAssembly (assembly, context);

					Assert.IsFalse (context.IsAssemblyModified);
					Assert.IsFalse (assembly.MainModule.GetType ("MyNamespace.MyClass").Methods.Any (m => m.Name == "MyAbstractMethod"));
					Assert.HasCount (1, warnings);
					Assert.Contains ("AppDomain.CreateDomain()", warnings [0]);
				}
			} finally {
				Directory.Delete (path, true);
			}
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void RuntimeEventSourceFeatureSwitch (bool enabled)
		{
			var path = Path.Combine (Root, "temp", TestName);
			var lib = new XamarinAndroidLibraryProject {
				IsRelease = true,
				ProjectName = "EventSourceCallPath",
				Sources = {
					new BuildItem.Source ("EventSourceCallPath.cs") {
						TextContent = () => """
							using System;
							using System.Diagnostics.CodeAnalysis;

							namespace EventSourceCallPath;

							public static class Instrumentation
							{
								[FeatureSwitchDefinition ("System.Diagnostics.Tracing.EventSource.IsSupported")]
								static bool EventSourceSupport { get; } =
									!AppContext.TryGetSwitch ("System.Diagnostics.Tracing.EventSource.IsSupported", out bool isEnabled) || isEnabled;

								public static void Invoke ()
								{
									if (!EventSourceSupport) {
										return;
									}
									PreserveRuntimeEventSource ();
								}

								[DynamicDependency (DynamicallyAccessedMemberTypes.All, "Microsoft.Android.Runtime.RuntimeEventSource", "Mono.Android")]
								static void PreserveRuntimeEventSource ()
								{
								}
							}
							""",
					},
				},
			};
			lib.SetRuntime (AndroidRuntime.CoreCLR);
			lib.SetProperty ("IsTrimmable", "true");

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (AndroidRuntime.CoreCLR);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			proj.AddReference (lib);
			proj.SetProperty ("AndroidEnableAssemblyCompression", "false");
			proj.SetProperty ("AndroidPackageFormat", "apk");
			proj.SetProperty ("AndroidUseAssemblyStore", "true");
			proj.SetProperty ("PublishReadyToRun", "false");
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}", "EventSourceCallPath.Instrumentation.Invoke ();");

			using var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName));
			Assert.IsTrue (libBuilder.Build (lib), "library build should have succeeded.");
			using var builder = CreateApkBuilder (Path.Combine (path, proj.ProjectName));
			Assert.IsTrue (
				builder.Build (proj, parameters: [$"EventSourceSupport={enabled.ToString ().ToLowerInvariant ()}"]),
				"build should have succeeded.");

			var outputDirectory = Path.Combine (Root, builder.ProjectDirectory, proj.OutputPath);
			var runtimeConfigFiles = Directory.GetFiles (outputDirectory, $"{proj.ProjectName}.runtimeconfig.json", SearchOption.AllDirectories);
			Assert.AreEqual (1, runtimeConfigFiles.Length, $"{outputDirectory} should contain one runtimeconfig.json.");

			using (var runtimeConfig = JsonDocument.Parse (File.ReadAllText (runtimeConfigFiles [0]))) {
				var configProperties = runtimeConfig.RootElement
					.GetProperty ("runtimeOptions")
					.GetProperty ("configProperties");
				Assert.AreEqual (
					enabled,
					configProperties.GetProperty ("System.Diagnostics.Tracing.EventSource.IsSupported").GetBoolean (),
					"the standard EventSource feature switch should match EventSourceSupport");
			}

			var linkedRuntimeAssembly = Path.Combine (
				Root,
				builder.ProjectDirectory,
				proj.IntermediateOutputPath,
				"android-arm64",
				"linked",
				"Mono.Android.dll");
			Assert.IsTrue (File.Exists (linkedRuntimeAssembly));

			using var assembly = AssemblyDefinition.ReadAssembly (linkedRuntimeAssembly);
			var eventSourceType = assembly.MainModule.GetType ("Microsoft.Android.Runtime.RuntimeEventSource");
			var registeredPeersType = assembly.MainModule.GetType ("Microsoft.Android.Runtime.JavaMarshalRegisteredPeers");
			var bridgeType = assembly.MainModule.GetType ("Microsoft.Android.Runtime.JavaMarshalGCBridge");
			Assert.IsNotNull (registeredPeersType);
			Assert.IsNotNull (bridgeType);
			var initializeBridge = bridgeType.Methods.Single (method => method.Name == "Initialize");
			var jniEnvInitType = assembly.MainModule.GetType ("Android.Runtime.JNIEnvInit");
			Assert.IsNotNull (jniEnvInitType);
			var initialize = jniEnvInitType.Methods.Single (method => method.Name == "Initialize");
			Assert.IsTrue (
				initialize.HasBody && initialize.Body.Instructions.Any (instruction =>
					instruction.Operand is MethodReference reference &&
					reference.DeclaringType.FullName == bridgeType.FullName &&
					reference.Name == "Initialize"),
				"runtime startup should initialize the GC bridge regardless of EventSourceSupport");
			var processBridge = bridgeType.Methods.Single (method => method.Name == "ProcessBridge");
			var trimmableTypeMapType = assembly.MainModule.GetType ("Microsoft.Android.Runtime.TrimmableTypeMap");
			Assert.IsNotNull (trimmableTypeMapType);
			var createJniProxyCacheEntry = trimmableTypeMapType.Methods.Single (method => method.Name == "CreateJniProxyCacheEntry");
			var createManagedProxyCacheEntry = trimmableTypeMapType.Methods.Single (method => method.Name == "CreateManagedProxyCacheEntry");
			var referenceManagerType = assembly.MainModule.GetType ("Android.Runtime.ManagedObjectReferenceManager");
			Assert.IsNotNull (referenceManagerType);
			var createGlobalReference = referenceManagerType.Methods.Single (method => method.Name == "CreateGlobalReference");
			var createLocalReference = referenceManagerType.Methods.Single (method => method.Name == "CreateLocalReference");
			if (enabled) {
				Assert.IsNotNull (eventSourceType, "the enabled synthetic call path should retain the runtime EventSource facade");
				var implementationType = eventSourceType.NestedTypes.FirstOrDefault (type => type.Name == "RuntimeEventSourceImplementation");
				Assert.IsNotNull (implementationType, "the enabled runtime EventSource implementation should remain in the linked assembly");
				Assert.IsTrue (CallsRuntimeEventSource (initializeBridge, "Initialize"), "the enabled build should initialize the runtime EventSource before GC bridge processing");
				Assert.IsTrue (CallsRuntimeEventSource (processBridge, "GCBridgeStart"), "the enabled build should retain the GC bridge Start call site");
				Assert.IsTrue (CallsRuntimeEventSource (processBridge, "GCBridgeStop"), "the enabled build should retain the GC bridge Stop call site");
				Assert.IsTrue (CallsRuntimeEventSource (createJniProxyCacheEntry), "the enabled build should retain the Java-to-managed type-map timing call sites");
				Assert.IsTrue (CallsRuntimeEventSource (createManagedProxyCacheEntry), "the enabled build should retain the managed-to-Java type-map timing call sites");
				Assert.IsTrue (CallsRuntimeEventSource (createGlobalReference), "the enabled build should retain global reference instrumentation");
				Assert.IsTrue (CallsRuntimeEventSource (createLocalReference), "the enabled build should retain local reference instrumentation");
			} else {
				Assert.IsNull (eventSourceType, "the disabled synthetic call path and runtime EventSource should be removed from the linked assembly");
				Assert.IsFalse (CallsRuntimeEventSource (initializeBridge, "Initialize"), "the disabled build should remove runtime EventSource initialization");
				Assert.IsFalse (CallsRuntimeEventSource (processBridge, "GCBridgeStart"), "the disabled build should remove the GC bridge Start call site");
				Assert.IsFalse (CallsRuntimeEventSource (processBridge, "GCBridgeStop"), "the disabled build should remove the GC bridge Stop call site");
				Assert.IsFalse (CallsRuntimeEventSource (createJniProxyCacheEntry), "the disabled build should remove the Java-to-managed type-map timing call sites");
				Assert.IsFalse (CallsRuntimeEventSource (createManagedProxyCacheEntry), "the disabled build should remove the managed-to-Java type-map timing call sites");
				Assert.IsFalse (CallsRuntimeEventSource (createGlobalReference), "the disabled build should remove global reference instrumentation");
				Assert.IsFalse (CallsRuntimeEventSource (createLocalReference), "the disabled build should remove local reference instrumentation");
			}

			static bool CallsRuntimeEventSource (MethodDefinition method, string? methodName = null) =>
				method.HasBody && method.Body.Instructions.Any (instruction =>
					instruction.Operand is MethodReference reference &&
					reference.DeclaringType.FullName == "Microsoft.Android.Runtime.RuntimeEventSource" &&
					(methodName == null || reference.Name == methodName));
		}

		[TestMethod]
		public void FixAbstractMethodsStep_SkipDimMembers ()
		{
			var path = Path.Combine (Root, "temp", TestName);
			var step = new FixAbstractMethodsStep ();

			Directory.CreateDirectory (path);

			using (var resolver = new DirectoryAssemblyResolver (Logger, false))
			using (var context = new LinkContext (resolver)) {
				step.Initialize (context);
				resolver.SearchDirectories.Add (path);

				var myAssemblyPath = Path.Combine (path, "MyAssembly.dll");

				using (var android = CreateFauxMonoAndroidAssembly ()) {
					android.Write (Path.Combine (path, "Mono.Android.dll"));
					CreateAbstractIfaceImplementation (myAssemblyPath, android);
				}

				using (var assm = context.Resolve ("MyAssembly")) {
					step.FixAbstractMethods (assm);

					var impl = assm.MainModule.GetType ("MyNamespace.MyClass");

					Assert.IsTrue (impl.Methods.Any (m => m.Name == "MyAbstractMethod"), "We should have generated an override for MyAbstractMethod");
					Assert.IsFalse (impl.Methods.Any (m => m.Name == "MyDefaultMethod"), "We should not have generated an override for MyDefaultMethod");
				}
			}

			Directory.Delete (path, true);
		}

		static void CreateAbstractIfaceImplementation (string assemblyPath, AssemblyDefinition android, bool writeSymbols = false)
		{
			using (var assm = AssemblyDefinition.CreateAssembly (new AssemblyNameDefinition ("DimTest", new Version ()), "DimTest", ModuleKind.Dll)) {
				var void_type = assm.MainModule.ImportReference (typeof (void));

				// Create interface
				var iface = new TypeDefinition ("MyNamespace", "IMyInterface", TypeAttributes.Interface);

				var abstract_method = new MethodDefinition ("MyAbstractMethod", MethodAttributes.Abstract, void_type);
				var default_method = new MethodDefinition ("MyDefaultMethod", MethodAttributes.Public, void_type);

				iface.Methods.Add (abstract_method);
				iface.Methods.Add (default_method);

				assm.MainModule.Types.Add (iface);

				// Create implementing class
				var jlo = assm.MainModule.ImportReference (android.MainModule.GetType ("Java.Lang.Object"));
				var impl = new TypeDefinition ("MyNamespace", "MyClass", TypeAttributes.Public, jlo);
				impl.Interfaces.Add (new InterfaceImplementation (iface));

				assm.MainModule.Types.Add (impl);
				var parameters = new WriterParameters { WriteSymbols = writeSymbols };
				if (writeSymbols) {
					parameters.SymbolWriterProvider = new PortablePdbWriterProvider ();
				}
				assm.Write (assemblyPath, parameters);
			}
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void PreTrimmingFixLegacyBindingsWritesOnlyModifiedCopies (bool writeSymbols)
		{
			var path = Path.Combine (Root, "temp", TestName);
			var outputDirectory = Path.Combine (path, "prelink");
			Directory.CreateDirectory (path);
			try {
				var androidPath = Path.Combine (path, "Mono.Android.dll");
				var libraryPath = Path.Combine (path, "MyAssembly.dll");
				using (var android = CreateFauxMonoAndroidAssembly ()) {
					android.Write (androidPath);
					CreateAbstractIfaceImplementation (libraryPath, android, writeSymbols);
				}
				var originalBytes = File.ReadAllBytes (libraryPath);
				var originalWriteTime = File.GetLastWriteTimeUtc (libraryPath);
				var inputSymbols = Path.ChangeExtension (libraryPath, ".pdb");
				var originalSymbols = writeSymbols ? File.ReadAllBytes (inputSymbols) : null;
				var originalSymbolWriteTime = File.GetLastWriteTimeUtc (inputSymbols);

				var library = new TaskItem (libraryPath);
				library.SetMetadata ("PostprocessAssembly", "true");
				library.SetMetadata ("RelativePath", "MyAssembly.dll");
				library.SetMetadata ("IsTrimmable", "false");
				var task = new PreTrimmingFixLegacyBindings {
					Assemblies = [new TaskItem (typeof (object).Assembly.Location),
						new TaskItem (androidPath), library],
					TargetName = "MyAssembly",
					OutputDirectory = outputDirectory,
					Deterministic = true,
					BuildEngine = new MockBuildEngine (Console.Out),
				};
				Assert.IsTrue (task.Execute ());
				Assert.IsEmpty (task.ModifiedAssemblies, "the main assembly must not be repaired");

				task.TargetName = "App";
				Assert.IsTrue (task.Execute ());
				var copy = Path.Combine (outputDirectory, "MyAssembly.dll");
				var outputSymbols = Path.ChangeExtension (copy, ".pdb");
				Assert.IsTrue (File.Exists (copy));
				var outputItem = task.ModifiedAssemblies.Single ();
				Assert.AreEqual (copy, outputItem.ItemSpec);
				Assert.AreEqual ("MyAssembly.dll", outputItem.GetMetadata ("RelativePath"));
				Assert.AreEqual ("true", outputItem.GetMetadata ("PostprocessAssembly"));
				Assert.AreEqual ("false", outputItem.GetMetadata ("IsTrimmable"));
				Assert.IsFalse (File.Exists (Path.Combine (outputDirectory, "Mono.Android.dll")));
				Assert.AreSequenceEqual (originalBytes, File.ReadAllBytes (libraryPath), "input assemblies must not be rewritten");
				Assert.AreEqual (originalWriteTime, File.GetLastWriteTimeUtc (libraryPath));

				using (var original = AssemblyDefinition.ReadAssembly (libraryPath))
				using (var modified = AssemblyDefinition.ReadAssembly (copy)) {
					Assert.IsFalse (original.MainModule.GetType ("MyNamespace.MyClass").Methods.Any (method => method.Name == "MyAbstractMethod"));
					var newMethod = modified.MainModule.GetType ("MyNamespace.MyClass").Methods.Single (method => method.Name == "MyAbstractMethod");
					Assert.IsTrue (newMethod.Body.Instructions.Any (instruction =>
						instruction.Operand is MethodReference constructor &&
						constructor.DeclaringType.FullName == "Java.Lang.AbstractMethodError"));
				}

				File.SetLastWriteTimeUtc (copy, DateTime.UtcNow.AddMinutes (-2));
				var writeTime = File.GetLastWriteTimeUtc (copy);
				if (writeSymbols) {
					Assert.IsTrue (File.Exists (outputSymbols));
					File.SetLastWriteTimeUtc (outputSymbols, DateTime.UtcNow.AddMinutes (-2));
					Assert.AreSequenceEqual (originalSymbols, File.ReadAllBytes (inputSymbols));
					Assert.AreEqual (originalSymbolWriteTime, File.GetLastWriteTimeUtc (inputSymbols));
				}
				var symbolWriteTime = File.GetLastWriteTimeUtc (outputSymbols);
				Assert.IsTrue (task.Execute ());
				Assert.AreEqual (writeTime, File.GetLastWriteTimeUtc (copy),
					"unchanged abstract-method fixups must not invalidate FastDeploy inputs");
				Assert.AreEqual (symbolWriteTime, File.GetLastWriteTimeUtc (outputSymbols));
				Assert.IsFalse (File.Exists (copy + ".tmp.dll"));
				Assert.IsFalse (File.Exists (Path.ChangeExtension (copy + ".tmp.dll", ".pdb")));

				var updatedLibraryPath = Path.Combine (path, "UpdatedMyAssembly.dll");
				using (var assembly = AssemblyDefinition.ReadAssembly (libraryPath)) {
					var implementation = assembly.MainModule.GetType ("MyNamespace.MyClass");
					var method = new MethodDefinition ("MyAbstractMethod", MethodAttributes.Public | MethodAttributes.Virtual,
						assembly.MainModule.TypeSystem.Void);
					method.Body.Instructions.Add (Instruction.Create (OpCodes.Ret));
					implementation.Methods.Add (method);
					assembly.Write (updatedLibraryPath);
				}
				File.Copy (updatedLibraryPath, libraryPath, overwrite: true);
				if (File.Exists (inputSymbols))
					File.Delete (inputSymbols);
				Assert.IsTrue (task.Execute ());
				Assert.IsEmpty (task.ModifiedAssemblies);
				Assert.IsFalse (File.Exists (copy), "stale prelink copies must not replace updated libraries");
				Assert.IsFalse (File.Exists (outputSymbols), "stale symbols must be removed with the repaired copy");
			} finally {
				Directory.Delete (path, recursive: true);
			}
		}

		[TestMethod]
		public void PreTrimmingFixLegacyBindingsUsesSelectedBindingVersion ()
		{
			var path = Path.Combine (Root, "temp", TestName);
			var oldDirectory = Path.Combine (path, "old");
			var newDirectory = Path.Combine (path, "new");
			Directory.CreateDirectory (oldDirectory);
			Directory.CreateDirectory (newDirectory);
			try {
				var androidPath = Path.Combine (path, "Mono.Android.dll");
				var oldBindingPath = Path.Combine (oldDirectory, "TestBinding.dll");
				var newBindingPath = Path.Combine (newDirectory, "TestBinding.dll");
				var libraryPath = Path.Combine (oldDirectory, "LegacyLibrary.dll");
				var nativePath = Path.Combine (oldDirectory, "NativeDependency.dll");
				File.WriteAllBytes (nativePath, [0, 1, 2, 3]);
				using (var android = CreateFauxMonoAndroidAssembly ()) {
					android.Write (androidPath);
					CreateBindingInterface (oldBindingPath, includeNewMethod: false);
					CreateBindingInterface (newBindingPath, includeNewMethod: true);
					using var oldBinding = AssemblyDefinition.ReadAssembly (oldBindingPath);
					using var library = AssemblyDefinition.CreateAssembly (
						new AssemblyNameDefinition ("LegacyLibrary", new Version (1, 0)), "LegacyLibrary", ModuleKind.Dll);
					var implementation = new TypeDefinition ("Legacy", "Cursor", TypeAttributes.Public,
						library.MainModule.ImportReference (android.MainModule.GetType ("Java.Lang.Object")));
					implementation.Interfaces.Add (new InterfaceImplementation (
						library.MainModule.ImportReference (oldBinding.MainModule.GetType ("Test.Bindings.ICursor"))));
					var method = new MethodDefinition ("Method", MethodAttributes.Public | MethodAttributes.Virtual,
						library.MainModule.TypeSystem.Void);
					method.Body.Instructions.Add (Instruction.Create (OpCodes.Ret));
					implementation.Methods.Add (method);
					library.MainModule.Types.Add (implementation);
					library.Write (libraryPath);
				}

				var oldLibrary = new TaskItem (libraryPath);
				oldLibrary.SetMetadata ("PostprocessAssembly", "true");
				var newBinding = new TaskItem (newBindingPath);
				newBinding.SetMetadata ("PostprocessAssembly", "true");
				var task = new PreTrimmingFixLegacyBindings {
					Assemblies = [new TaskItem (nativePath), oldLibrary, newBinding,
						new TaskItem (androidPath), new TaskItem (typeof (object).Assembly.Location)],
					TargetName = "App",
					OutputDirectory = Path.Combine (path, "prelink"),
					BuildEngine = new MockBuildEngine (Console.Out),
				};

				Assert.IsTrue (task.Execute ());
				var copy = Path.Combine (task.OutputDirectory, "LegacyLibrary.dll");
				Assert.IsTrue (File.Exists (copy));
				using var modified = AssemblyDefinition.ReadAssembly (copy);
				Assert.IsTrue (modified.MainModule.GetType ("Legacy.Cursor").Methods.Any (member => member.Name == "NewMethod"),
					"the selected binding interface, not the nearby older DLL, must determine missing methods");
			} finally {
				Directory.Delete (path, recursive: true);
			}
		}

		static void CreateBindingInterface (string path, bool includeNewMethod)
		{
			using var assembly = AssemblyDefinition.CreateAssembly (
				new AssemblyNameDefinition ("TestBinding", new Version (1, 0)), "TestBinding", ModuleKind.Dll);
			var cursor = new TypeDefinition ("Test.Bindings", "ICursor",
				TypeAttributes.Interface | TypeAttributes.Abstract | TypeAttributes.Public);
			cursor.Methods.Add (new MethodDefinition ("Method",
				MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual,
				assembly.MainModule.TypeSystem.Void));
			if (includeNewMethod) {
				cursor.Methods.Add (new MethodDefinition ("NewMethod",
					MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual,
					assembly.MainModule.TypeSystem.Void));
			}
			assembly.MainModule.Types.Add (cursor);
			assembly.Write (path);
		}

		[TestMethod]
		public void FixAbstractMethodsStep_Explicit ()
		{
			var path = Path.Combine (Root, "temp", TestName);
			var step = new FixAbstractMethodsStep ();

			Directory.CreateDirectory (path);

			using (var resolver = new DirectoryAssemblyResolver (Logger, false))
			using (var context = new LinkContext (resolver)) {
				step.Initialize (context);
				resolver.SearchDirectories.Add (path);

				var myAssemblyPath = Path.Combine (path, "MyAssembly.dll");

				using (var android = CreateFauxMonoAndroidAssembly ()) {
					android.Write (Path.Combine (path, "Mono.Android.dll"));
					CreateExplicitInterface (myAssemblyPath, android);
				}

				using (var assm = context.Resolve ("MyAssembly")) {
					step.FixAbstractMethods (assm);

					var impl = assm.MainModule.GetType ("MyNamespace.MyClass");
					Assert.AreEqual (2, impl.Methods.Count, "MyClass should contain 2 methods");
					var method = impl.Methods.FirstOrDefault (m => m.Name == "MyNamespace.IMyInterface.MyMethod");
					Assert.IsNotNull (method, "MyNamespace.IMyInterface.MyMethod should exist");
					method = impl.Methods.FirstOrDefault (m => m.Name == "MyMissingMethod");
					Assert.IsNotNull (method, "MyMissingMethod should exist");
				}
			}

			Directory.Delete (path, true);
		}

		static void CreateExplicitInterface (string assemblyPath, AssemblyDefinition android)
		{
			using (var assm = AssemblyDefinition.CreateAssembly (new AssemblyNameDefinition ("NestedIFaceTest", new Version ()), "NestedIFaceTest", ModuleKind.Dll)) {
				var void_type = assm.MainModule.ImportReference (typeof (void));

				// Create interface
				var iface = new TypeDefinition ("MyNamespace", "IMyInterface", TypeAttributes.Interface);

				var iface_method = new MethodDefinition ("MyMethod", MethodAttributes.Abstract, void_type);
				iface.Methods.Add (iface_method);
				iface.Methods.Add (new MethodDefinition ("MyMissingMethod", MethodAttributes.Abstract, void_type));

				assm.MainModule.Types.Add (iface);

				// Create implementing class
				var jlo = assm.MainModule.ImportReference (android.MainModule.GetType ("Java.Lang.Object"));
				var impl = new TypeDefinition ("MyNamespace", "MyClass", TypeAttributes.Public, jlo);
				impl.Interfaces.Add (new InterfaceImplementation (iface));

				var explicit_method = new MethodDefinition ("MyNamespace.IMyInterface.MyMethod", MethodAttributes.Abstract, void_type);
				explicit_method.Overrides.Add (iface_method);
				impl.Methods.Add (explicit_method);

				assm.MainModule.Types.Add (impl);
				assm.Write (assemblyPath);
			}
		}

		static AssemblyDefinition CreateFauxMonoAndroidAssembly ()
		{
			var assm = AssemblyDefinition.CreateAssembly (new AssemblyNameDefinition ("Mono.Android", new Version ()), "DimTest", ModuleKind.Dll);
			var void_type = assm.MainModule.ImportReference (typeof (void));

			// Create fake JLO type
			var jlo = new TypeDefinition ("Java.Lang", "Object", TypeAttributes.Public);
			assm.MainModule.Types.Add (jlo);

			// Create fake Java.Lang.AbstractMethodError type
			var ame = new TypeDefinition ("Java.Lang", "AbstractMethodError", TypeAttributes.Public);
			ame.Methods.Add (new MethodDefinition (".ctor", MethodAttributes.Public, void_type));
			assm.MainModule.Types.Add (ame);

			return assm;
		}

		[TestMethod]
		[CombinatorialData]
		public void WarnAboutAppDomains ([ValidRuntimeConfigurations] (bool isRelease, AndroidRuntime runtime) configuration)
		{
			var (isRelease, runtime) = configuration;
			if (runtime == AndroidRuntime.NativeAOT) {
				Assert.Inconclusive ("NativeAOT does not report AppDomain.CreateDomain usage.");
			}
			var path = Path.Combine (Root, "temp", TestName);
			var lib = new XamarinAndroidLibraryProject {
				IsRelease = isRelease,
				ProjectName = "Library",
				Sources = {
					new BuildItem.Source ("Foo.cs") {
						TextContent = () => "class Foo { System.AppDomain Bar => System.AppDomain.CreateDomain (\"myDomain\"); }",
					}
				}
			};
			lib.SetRuntime (runtime);

			var app = new XamarinAndroidApplicationProject { IsRelease = isRelease };
			app.SetRuntime (runtime);
			app.SetRuntimeIdentifiers (new[] { "arm64-v8a" });
			app.AddReference (lib);
			using var libBuilder = CreateDllBuilder (Path.Combine (path, lib.ProjectName));
			Assert.IsTrue (libBuilder.Build (lib), "library build should have succeeded.");
			// AppDomain.CreateDomain() is [Obsolete]
			Assert.IsTrue (StringAssertEx.ContainsText (libBuilder.LastBuildOutput, "1 Warning(s)"), "MSBuild should count 1 warnings.");

			using var appBuilder = CreateApkBuilder (Path.Combine (path, app.ProjectName));
			Assert.IsTrue (appBuilder.Build (app), "app build should have succeeded.");

			if (isRelease) {
				string code = "XA2000";
				Assert.IsTrue (StringAssertEx.ContainsText (appBuilder.LastBuildOutput, "1 Warning(s)"), "MSBuild should count 1 warnings.");
				Assert.IsTrue (StringAssertEx.ContainsText (appBuilder.LastBuildOutput, $"warning {code}: Use of AppDomain.CreateDomain()"), $"Should warn {code} about creating AppDomain.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void RemoveDesigner ([CombinatorialValues (true, false)] bool useAssemblyStore, [CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			if (!useAssemblyStore && runtime == AndroidRuntime.CoreCLR) {
				Assert.Inconclusive ("CoreCLR supports only assembly stores");
				return;
			}

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
			};
			proj.SetRuntime (runtime);
			proj.SetProperty ("AndroidEnableAssemblyCompression", "False");
			proj.SetProperty ("AndroidLinkResources", "True");
			proj.SetProperty ("AndroidUseAssemblyStore", useAssemblyStore.ToString ());
			string assemblyName = proj.ProjectName;

			using var b = CreateApkBuilder ();
			Assert.IsTrue (b.Build (proj), "build should have succeeded.");
			var apk = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
			Assert.IsTrue (File.Exists (apk));
			var helper = new ArchiveAssemblyHelper (apk, useAssemblyStore);
			foreach (string abi in proj.GetRuntimeIdentifiersAsAbis ()) {
				Assert.IsTrue (helper.Exists ($"assemblies/{abi}/{assemblyName}.dll"), $"{assemblyName}.dll should exist in apk!");

				using var stream = helper.ReadEntry ($"assemblies/{assemblyName}.dll");
				stream.Position = 0;

				using var assembly = AssemblyDefinition.ReadAssembly (stream);
				var type = assembly.MainModule.GetType ($"{assemblyName}.Resource");
				var intType = typeof(int);
				foreach (var nestedType in type.NestedTypes) {
					int count = 0;
					foreach (var field in nestedType.Fields) {
						if (field.FieldType.FullName == intType.FullName)
						count++;
					}
					Assert.AreEqual (0, count, "All Nested Resource Type int fields should be removed.");
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void LinkDescription ([CombinatorialValues (true, false)] bool useAssemblyStore, [CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			if (!useAssemblyStore && runtime == AndroidRuntime.CoreCLR) {
				Assert.Inconclusive ("CoreCLR doesn't support builds without assembly stores.");
				return;
			}

			string assembly_name = "System.Console";
			string linker_xml = "<linker/>";

			var proj = new XamarinAndroidApplicationProject {
				IsRelease = true,
				OtherBuildItems = {
					new BuildItem ("LinkDescription", "linker.xml") {
						TextContent = () => linker_xml
					}
				}
			};
			proj.SetRuntime (runtime);

			// So we can use Mono.Cecil to open assemblies directly
			proj.SetProperty ("AndroidEnableAssemblyCompression", "False");
			proj.SetProperty ("AndroidUseAssemblyStore", useAssemblyStore.ToString ());

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "first build should have succeeded.");

				linker_xml =
$@"<linker>
	<assembly fullname=""{assembly_name}"">
		<type fullname=""System.Console"">
			<method name=""Beep"" />
		</type>
	</assembly>
</linker>";
				proj.Touch ("linker.xml");

				Assert.IsTrue (b.Build (proj, doNotCleanupOnUpdate: true), "second build should have succeeded.");

				var apk = Path.Combine (Root, b.ProjectDirectory, proj.OutputPath, $"{proj.PackageName}-Signed.apk");
				Assert.IsTrue (File.Exists (apk));
				var helper = new ArchiveAssemblyHelper (apk, useAssemblyStore);
				foreach (string abi in proj.GetRuntimeIdentifiersAsAbis ()) {
					Assert.IsTrue (helper.Exists ($"assemblies/{abi}/{assembly_name}.dll"), $"{assembly_name}.dll should exist in apk!");
				}
				using (var stream = helper.ReadEntry ($"assemblies/{assembly_name}.dll")) {
					stream.Position = 0;
					using (var assembly = AssemblyDefinition.ReadAssembly (stream)) {
						var type = assembly.MainModule.GetType ("System.Console");
						var method = type.Methods.FirstOrDefault (p => p.Name == "Beep");
						Assert.IsNotNull (method, "System.Console.Beep should exist!");
					}
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void LinkWithNullAttribute ([CombinatorialValues (AndroidRuntime.CoreCLR, AndroidRuntime.NativeAOT)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			if (IgnoreUnsupportedConfiguration (runtime, release: isRelease)) {
				return;
			}
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem ("Compile", "NullAttribute.cs") { TextContent = () => @"
using System;
using Android.Content;
using Android.Widget;
namespace UnnamedProject {
	public class MyAttribute : Attribute
	{
		Type[] types;

		public Type[] Types {
			get { return types; }
		}

		public MyAttribute (Type[] ta)
		{
			types = ta;
		}
	}

	[MyAttribute (null)]
	public class AttributedButtonStub : Button
	{
		public AttributedButtonStub (Context context) : base (context)
		{
		}
	}
}"
					},
				}
			};

			proj.SetRuntime (runtime);
			proj.MainActivity = proj.DefaultMainActivity.Replace ("//${AFTER_ONCREATE}",
$@"			var myButton = new AttributedButtonStub (this);
			myButton.Text = ""Bug #35710"";
");

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Building a project with a null attribute value should have succeded.");
			}
		}

		static IEnumerable<object[]> Get_AndroidAddKeepAlivesData ()
		{
			var ret = new List<object[]> ();

			foreach (AndroidRuntime runtime in new[] { AndroidRuntime.CoreCLR }) {
				// Debug configuration
				AddTestData (isRelease: false, setAndroidAddKeepAlivesTrue: false, setLinkModeNone: false, shouldAddKeepAlives: false, runtime);

				// The default trimmable path does not run legacy assembly fixups without trimming.
				AddTestData (isRelease: false, setAndroidAddKeepAlivesTrue: true,  setLinkModeNone: false, shouldAddKeepAlives: false, runtime);

				// Release configuration
				AddTestData (isRelease: true,  setAndroidAddKeepAlivesTrue: false, setLinkModeNone: false, shouldAddKeepAlives: true,  runtime);

				// Release configuration, AndroidLinkMode=None
				AddTestData (isRelease: true,  setAndroidAddKeepAlivesTrue: false, setLinkModeNone: true,  shouldAddKeepAlives: false, runtime);
			}

			AddTestData (isRelease: false, setAndroidAddKeepAlivesTrue: true, setLinkModeNone: false,
				shouldAddKeepAlives: true, AndroidRuntime.CoreCLR,
				enableLegacyCompatibilityAssemblyFixups: true);

			return ret;

			void AddTestData (bool isRelease, bool setAndroidAddKeepAlivesTrue, bool setLinkModeNone,
				bool shouldAddKeepAlives, AndroidRuntime runtime, bool enableLegacyCompatibilityAssemblyFixups = false)
			{
				ret.Add (new object[] {
					isRelease,
					setAndroidAddKeepAlivesTrue,
					setLinkModeNone,
					shouldAddKeepAlives,
					runtime,
					enableLegacyCompatibilityAssemblyFixups,
				});
			}
		}

		[TestMethod]
		[DynamicData (nameof (Get_AndroidAddKeepAlivesData))]
		public void AndroidAddKeepAlives (bool isRelease, bool setAndroidAddKeepAlivesTrue, bool setLinkModeNone,
			bool shouldAddKeepAlives, AndroidRuntime runtime, bool enableLegacyCompatibilityAssemblyFixups)
		{
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				OtherBuildItems = {
					new BuildItem ("Compile", "Method.cs") { TextContent = () => @"
using System;
using Java.Interop;

namespace UnnamedProject {
	public class MyClass : Java.Lang.Object
	{
		[Android.Runtime.Register(""MyMethod"")]
		public unsafe bool MyMethod (Android.OS.IBinder windowToken, [global::Android.Runtime.GeneratedEnum] Android.Views.InputMethods.HideSoftInputFlags flags)
        {
            const string __id = ""hideSoftInputFromWindow.(Landroid/os/IBinder;I)Z"";
            try {
                JniArgumentValue* __args = stackalloc JniArgumentValue [1];
                __args [0] = new JniArgumentValue ((windowToken == null) ? IntPtr.Zero : ((global::Java.Lang.Object) windowToken).Handle);
                __args [1] = new JniArgumentValue ((int) flags);
                var __rm = JniPeerMembers.InstanceMethods.InvokeAbstractBooleanMethod (__id, this, __args);
                return __rm;
            } finally {
            }
        }
	}
}"
					},
				}
			};

			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			proj.SetProperty ("AllowUnsafeBlocks", "True");
			// We don't want `[TargetPlatform ("android35")]` to get set because we don't do AddKeepAlives on .NET for Android assemblies
			proj.SetProperty ("GenerateAssemblyInfo", "False");

			if (setAndroidAddKeepAlivesTrue)
				proj.SetProperty ("AndroidAddKeepAlives", "True");

			if (setLinkModeNone)
				proj.SetProperty (isRelease ? proj.ReleaseProperties : proj.DebugProperties, "AndroidLinkMode", "None");

			if (enableLegacyCompatibilityAssemblyFixups)
				proj.SetProperty ("AndroidEnableLegacyCompatibilityAssemblyFixups", "True");

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Building a project should have succeded.");

				string projectDir = Path.Combine (proj.Root, b.ProjectDirectory);
				var assemblyFile = "UnnamedProject.dll";
				if (!isRelease || setLinkModeNone) {
					foreach (string abi in proj.GetRuntimeIdentifiersAsAbis ()) {
						string assemblyDir = runtime switch {
							AndroidRuntime.NativeAOT => Path.Combine (MonoAndroidHelper.AbiToRid (abi), "linked"),
							_ => Path.Combine ("android", "assets", abi)
						};

						CheckAssembly (b.Output.GetIntermediaryPath (Path.Combine (assemblyDir, assemblyFile)), projectDir);
					}
				} else {
					CheckAssembly (BuildTest.GetLinkedPath (b,  true, assemblyFile), projectDir);
				}
			}

			void CheckAssembly (string assemblyPath, string projectDir)
			{
				string shortAssemblyPath = Path.GetRelativePath (projectDir, assemblyPath);
				Console.WriteLine ($"CheckAssembly for '{shortAssemblyPath}'");
				using var assembly = AssemblyDefinition.ReadAssembly (assemblyPath);
				Assert.IsTrue (assembly != null, $"Assembly '${shortAssemblyPath}' should have been loaded");

				var td = assembly.MainModule.GetType ("UnnamedProject.MyClass");
				Assert.IsTrue (td != null, $"`UnnamedProject.MyClass` type definition should have been found in assembly '{shortAssemblyPath}'");

				var mr = td.GetMethods ().Where (m => m.Name == "MyMethod").FirstOrDefault ();
				Assert.IsTrue (mr != null, $"`MyMethod` method reference should have been found (assembly '{shortAssemblyPath}')");

				var md = mr.Resolve ();
				Assert.IsTrue (md != null, $"`MyMethod` method reference should have been resolved (assembly '{shortAssemblyPath}')");

				bool hasKeepAliveCall = false;
				foreach (var i in md.Body.Instructions) {
					if (i.OpCode.Code != Mono.Cecil.Cil.Code.Call)
						continue;

					if (!i.Operand.ToString ().Contains ("System.GC::KeepAlive"))
						continue;

					hasKeepAliveCall = true;
					break;
				}

				string not = shouldAddKeepAlives ? String.Empty : " not";
				Assert.IsTrue (hasKeepAliveCall == shouldAddKeepAlives, $"KeepAlive call should{not} have been found (assembly '{shortAssemblyPath}')");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void StartupNoGCRegionFeatureSwitch ([CombinatorialValues (true, false, null)] bool? enabled)
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var proj = new XamarinAndroidApplicationProject { IsRelease = true };
			proj.SetRuntime (runtime);
			// Keep the completion path reachable so it cannot accidentally retain the disabled helper.
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"base.OnCreate (bundle);",
				"base.OnCreate (bundle);\nReportFullyDrawn ();");
			if (enabled.HasValue) {
				proj.SetProperty ("_AndroidEnableStartupNoGCRegion", enabled.Value.ToString ());
			}

			using var b = CreateApkBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
			using var assembly = AssemblyDefinition.ReadAssembly (BuildTest.GetLinkedPath (b, true, "Mono.Android.dll"));
			var type = assembly.MainModule.GetType ("Android.Runtime.StartupNoGCRegion");
			if (enabled != false) {
				Assert.IsNotNull (type, "StartupNoGCRegion should be retained when enabled or unspecified.");
			} else {
				Assert.IsNull (type, "StartupNoGCRegion should be trimmed away completely when disabled.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void PreserveIX509TrustManagerSubclasses ([CombinatorialValues ("", "ServerCertificateCustomValidationCallback = (message, certificate, chain, errors) => true", "CheckCertificateRevocationList = true")] string handlerConfiguration, [CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			var proj = new XamarinAndroidApplicationProject { IsRelease = isRelease };
			proj.SetRuntime (runtime);
			proj.AddReferences ("System.Net.Http");
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"base.OnCreate (bundle);",
				"base.OnCreate (bundle);\n" +
				$"var handler = new Xamarin.Android.Net.AndroidMessageHandler {{ {handlerConfiguration} }};\n" +
				"var client = new System.Net.Http.HttpClient (handler);\n" +
				"client.GetAsync (\"https://microsoft.com\").GetAwaiter ().GetResult ();");

			using (var b = CreateApkBuilder ()) {
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");
				var assemblyPath = BuildTest.GetLinkedPath (b, true, "Mono.Android.dll");

				using (var assembly = AssemblyDefinition.ReadAssembly (assemblyPath)) {
					Assert.IsTrue (assembly != null);

					var types = new[] { "Javax.Net.Ssl.X509ExtendedTrustManager", "Javax.Net.Ssl.IX509TrustManagerInvoker" };
					foreach (var typeName in types) {
						var td = assembly.MainModule.GetType (typeName);
						if (handlerConfiguration.Length > 0) {
							Assert.IsNotNull (td, $"{typeName} shouldn't have been linked out");
						} else {
							Assert.IsNull (td, $"{typeName} should have been linked out");
						}
					}
				}
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void PreserveServices ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			var proj = new XamarinAndroidApplicationProject {
				IsRelease = isRelease,
				TrimModeRelease = TrimMode.Full,
				PackageReferences = {
					new Package { Id = "Plugin.Firebase.CloudMessaging", Version = "3.0.0" },
				}
			};
			proj.SetRuntime (runtime);
			proj.MainActivity = proj.DefaultMainActivity
				.Replace ("//${FIELDS}",
					"""
					protected override void OnNewIntent (Android.Content.Intent? intent)
					{
						base.OnNewIntent (intent);
						Plugin.Firebase.CloudMessaging.FirebaseCloudMessagingImplementation.OnNewIntent (intent);
					}
					""")
				.Replace ("//${AFTER_ONCREATE}", "Plugin.Firebase.Core.Platforms.Android.CrossFirebase.Initialize (this);");

			using var b = CreateApkBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var assemblyPath = BuildTest.GetLinkedPath (b, isRelease: true, "Plugin.Firebase.CloudMessaging.dll");
			Assert.IsTrue (File.Exists (assemblyPath));
			using var assembly = AssemblyDefinition.ReadAssembly (assemblyPath);
			var types = new [] { "Plugin.Firebase.CloudMessaging.Platforms.Android.MyFirebaseMessagingService" };
			foreach (var typeName in types) {
				var td = assembly.MainModule.GetType (typeName);
				Assert.IsNotNull (td, $"{typeName} should not have been linked out!");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void DoNotErrorOnPerArchJavaTypeDuplicates (
			[CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			var path = Path.Combine (Root, "temp", TestName);
			var lib = new XamarinAndroidLibraryProject { IsRelease = true, ProjectName = "Lib1" };
			lib.SetRuntime (runtime);
			lib.SetProperty ("IsTrimmable", "true");
			lib.Sources.Add (new BuildItem.Source ("Library1.cs") {
				TextContent = () => @"
namespace Lib1;
public class Library1 : Com.Example.Androidlib.MyRunner {
	private static bool Is64Bits = IntPtr.Size >= 8;

	public static bool Is64 () {
		return Is64Bits;
	}

	public override void Run () => Console.WriteLine (Is64Bits);
}",
			});
			lib.Sources.Add (new BuildItem ("AndroidJavaSource", "MyRunner.java") {
				Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
				TextContent = () => @"
package com.example.androidlib;

public abstract class MyRunner {
	public abstract void run();
}"
			});
			var proj = new XamarinAndroidApplicationProject { IsRelease = true, ProjectName = "App1" };
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (AndroidTargetArch.Arm64, AndroidTargetArch.X86_64);
			proj.References.Add(new BuildItem.ProjectReference (Path.Combine ("..", "Lib1", "Lib1.csproj"), "Lib1"));
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"base.OnCreate (bundle);",
				"base.OnCreate (bundle);\n" +
				"if (Lib1.Library1.Is64 ()) Console.WriteLine (\"Hello World!\");");


			using var lb = CreateDllBuilder (Path.Combine (path, "Lib1"));
			using var b = CreateApkBuilder (Path.Combine (path, "App1"));
			Assert.IsTrue (lb.Build (lib), "build should have succeeded.");
			Assert.IsTrue (b.Build (proj), "build should have succeeded.");

			var intermediate = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath);
			var dll = $"{lib.ProjectName}.dll";
			Assert64Bit ("android-arm64", expected64: true);
			Assert64Bit ("android-x64", expected64: true);

			void Assert64Bit(string rid, bool expected64)
			{
				string libDir = Path.Combine (intermediate, rid, "linked");
				var assembly = AssemblyDefinition.ReadAssembly (Path.Combine (libDir, dll));
				var type = assembly.MainModule.FindType ("Lib1.Library1");
				Assert.IsNotNull (type, "Should find Lib1.Library1!");
				var cctor = type.GetTypeConstructor ();
				Assert.IsNotNull (type, "Should find Lib1.Library1.cctor!");
				Assert.AreNotEqual (0, cctor.Body.Instructions.Count);

				/*
				 * IL snippet
				 * .method private hidebysig specialname rtspecialname static
				 * void .cctor () cil managed
				 * {
				 *   // Is64Bits = 4 >= 8;
				 *   IL_0000: ldc.i4 4
				 *   IL_0005: ldc.i4.8
				 *   ...
				 */
				var instruction = cctor.Body.Instructions [0];
				Assert.AreEqual (OpCodes.Ldc_I4, instruction.OpCode);
				if (expected64) {
					Assert.AreEqual (8, instruction.Operand, $"Expected 64-bit: {expected64}");
				} else {
					Assert.AreEqual (4, instruction.Operand, $"Expected 64-bit: {expected64}");
				}
			}
		}

		[TestMethod]
		public void TrimUnusedJavaCallableMethods ()
		{
			const AndroidRuntime runtime = AndroidRuntime.CoreCLR;
			if (IgnoreUnsupportedConfiguration (runtime, release: true)) {
				return;
			}

			var path = Path.Combine (Root, "temp", TestName);
			var lib = new XamarinAndroidLibraryProject { IsRelease = true, ProjectName = "Lib1" };
			lib.SetRuntime (runtime);
			lib.SetProperty ("IsTrimmable", "true");
			lib.Sources.Add (new BuildItem.Source ("Library1.cs") {
				TextContent = () => """
					namespace Lib1;

					public class Library1 : Com.Example.Androidlib.MyRunner {
						public static Library1 Create () => new Library1 ();

						// Overrides an abstract Java method, so it is only ever invoked from Java.
						public override void Run () => Console.WriteLine ("Run");

						// Not an override, and unreachable from managed code.
						public void UnusedMethod () => Console.WriteLine ("UnusedMethod");
					}

					// Android instantiates this through its Java Callable Wrapper, so the
					// default constructor is never referenced from managed code.
					[Android.App.Service]
					public class Service1 : Android.App.Service {
						public override Android.OS.IBinder? OnBind (Android.Content.Intent? intent) => null;
					}
					""",
			});
			lib.Sources.Add (new BuildItem ("AndroidJavaSource", "MyRunner.java") {
				Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
				TextContent = () => """
					package com.example.androidlib;

					public abstract class MyRunner {
						public abstract void run();
					}
					""",
			});

			var proj = new XamarinAndroidApplicationProject { IsRelease = true, ProjectName = "App1" };
			proj.SetRuntime (runtime);
			proj.SetRuntimeIdentifiers (["arm64-v8a"]);
			proj.References.Add (new BuildItem.ProjectReference (Path.Combine ("..", "Lib1", "Lib1.csproj"), "Lib1"));
			proj.MainActivity = proj.DefaultMainActivity.Replace (
				"base.OnCreate (bundle);",
				"base.OnCreate (bundle);\n" +
				"Console.WriteLine (Lib1.Library1.Create ());");

			using var lb = CreateDllBuilder (Path.Combine (path, "Lib1"));
			using var b = CreateApkBuilder (Path.Combine (path, "App1"));
			Assert.IsTrue (lb.Build (lib), "library build should have succeeded.");
			Assert.IsTrue (b.Build (proj), "app build should have succeeded.");

			var linked = Path.Combine (Root, b.ProjectDirectory, proj.IntermediateOutputPath, "android-arm64", "linked", $"{lib.ProjectName}.dll");
			Assert.IsTrue (File.Exists (linked));

			using var assembly = AssemblyDefinition.ReadAssembly (linked);
			var type = assembly.MainModule.FindType ("Lib1.Library1");
			Assert.IsNotNull (type, "Lib1.Library1 should not have been linked out.");
			Assert.IsNotNull (type.Methods.FirstOrDefault (m => m.Name == "Run"),
				"Run() overrides a Java method and must be preserved, because it is only called from Java.");
			Assert.IsNull (type.Methods.FirstOrDefault (m => m.Name == "UnusedMethod"),
				"UnusedMethod() is not callable from Java and is unused, so it should have been trimmed.");

			var service = assembly.MainModule.FindType ("Lib1.Service1");
			Assert.IsNotNull (service, "Lib1.Service1 should not have been linked out.");
			Assert.IsNotNull (service.Methods.FirstOrDefault (m => m.IsConstructor && !m.IsStatic && !m.HasParameters),
				"Service1's default constructor must be preserved, because Android instantiates it from Java.");
		}

		[TestMethod]
		[CombinatorialData]
		public void WarnWithReferenceToLegacyPreserveAttribute ([CombinatorialValues (AndroidRuntime.CoreCLR)] AndroidRuntime runtime)
		{
			const bool isRelease = true;
			var path = Path.Combine (Root, "temp", TestName);
			var lib = new XamarinAndroidLibraryProject { IsRelease = isRelease, ProjectName = "Lib1" };
			lib.SetRuntime (runtime);
			lib.Sources.Add (new BuildItem.Source ("PreserveAttribute.cs") {
				TextContent = () => """
					using System;
					namespace Android.Runtime;
					[AttributeUsage (AttributeTargets.Method)]
					public sealed class PreserveAttribute : Attribute {}
					""",
			});
			var proj = new XamarinAndroidApplicationProject { IsRelease = isRelease, ProjectName = "App1" };
			proj.SetRuntime (runtime);
			proj.AddReferences ("System.Net.Http");
			var legacyAttributeReference = new BuildItem.ProjectReference (Path.Combine ("..", "Lib1", "Lib1.csproj"), "Lib1");
			legacyAttributeReference.Metadata.Add ("Aliases", "global,LegacyPreserve");
			proj.References.Add (legacyAttributeReference);
			proj.MainActivity = "extern alias LegacyPreserve;\n" + proj.DefaultMainActivity.Replace (
				"protected override void OnCreate",
				"[LegacyPreserve::Android.Runtime.PreserveAttribute]\n\t\tprotected override void OnCreate"
			);

			using (var lb = CreateDllBuilder (Path.Combine (path, "Lib1")))
			using (var b = CreateApkBuilder (Path.Combine (path, "App1"))) {
				Assert.IsTrue (lb.Build (lib), "Library build should have succeeded.");
				var bo = proj.CreateBuildOutput (b);
				Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

				// Verify the trimmer logged our custom warning from WarnOnPreserveAttribute
				var output = b.LastBuildOutput;
				Assert.IsTrue (StringAssertEx.ContainsText (output, "obsolete attribute 'Android.Runtime.PreserveAttribute'"), "Should warn about obsolete PreserveAttribute usage");
				Assert.IsTrue (StringAssertEx.ContainsText (output, "warning IL6001"), "Should include IL6001 warning code");
			}
		}
	}
}
