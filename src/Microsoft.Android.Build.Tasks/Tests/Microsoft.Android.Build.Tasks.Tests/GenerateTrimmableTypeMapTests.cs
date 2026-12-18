using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using Microsoft.Android.Sdk.TrimmableTypeMap;
using Microsoft.Android.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.Combinatorial;

namespace Xamarin.Android.Build.Tests {
	[TestClass]
	public class GenerateTrimmableTypeMapTests : BaseTest {

		[TestMethod]
		[CombinatorialData]
		public void AliasResolutionPrefersNonGenericBinding (
			[CombinatorialValues ("AGenericBinding", "Mono.Android")] string genericAssembly,
			bool reverseOrder)
		{
			JavaPeerInfo CreatePeer (string ns, string name, string assemblyName, bool generic) => new JavaPeerInfo {
				JavaName = "example/AliasPeer",
				CompatJniName = "example/AliasPeer",
				ManagedTypeName = $"{ns}.{name}",
				ManagedTypeNamespace = ns,
				ManagedTypeShortName = name,
				AssemblyName = assemblyName,
				IsGenericDefinition = generic,
				DoNotGenerateAcw = true,
				ActivationCtor = new ActivationCtorInfo {
					DeclaringTypeName = $"{ns}.{name}",
					DeclaringAssemblyName = assemblyName,
					DeclaringType = new TypeRefData { ManagedTypeName = $"{ns}.{name}", AssemblyName = assemblyName },
					Style = ActivationCtorStyle.XamarinAndroid,
				},
			};
			var genericPeer = CreatePeer ("A", "GenericPeer`1", genericAssembly, generic: true);
			var nonGenericPeer = CreatePeer ("Z", "NonGenericPeer", "ZNonGenericBinding", generic: false);
			var peers = reverseOrder
				? new List<JavaPeerInfo> { nonGenericPeer, genericPeer }
				: new List<JavaPeerInfo> { genericPeer, nonGenericPeer };

			var model = new TypeMapAssemblyGenerator (new Version (12, 0)).CreateModel (peers, "_Alias.TypeMap");
			var aliases = model.AliasHolders.Single ();
			var firstEntry = model.Entries.Single (entry => entry.MapKey == aliases.AliasKeys [0]);
			var firstProxy = model.ProxyTypes.Single (proxy =>
				firstEntry.ProxyTypeReference == $"{proxy.Namespace}.{proxy.TypeName}, _Alias.TypeMap");

			Assert.AreEqual ("Z.NonGenericPeer", firstProxy.TargetType.ManagedTypeName,
				"An untyped Java-to-managed lookup must prefer a non-generic binding, regardless of assembly or type-name order.");
			Assert.AreEqual (2, model.ProxyTypes.Count, "The generic binding must remain available for closed-generic lookups.");
		}

		[TestMethod]
		[CombinatorialData]
		public void SealedFrameworkProxiesPassIsSealedToBase (
			[CombinatorialValues ("Mono.Android", "Other")] string assemblyName,
			bool isSealed,
			bool alias,
			bool generic)
		{
			var peer = new JavaPeerInfo {
				JavaName = "example/Peer",
				CompatJniName = "example/Peer",
				ManagedTypeName = generic ? "Example.Peer`1" : "Example.Peer",
				ManagedTypeNamespace = "Example",
				ManagedTypeShortName = generic ? "Peer`1" : "Peer",
				AssemblyName = assemblyName,
				IsFrameworkAssembly = true,
				IsSealed = isSealed,
				IsGenericDefinition = generic,
				DoNotGenerateAcw = true,
				ActivationCtor = new ActivationCtorInfo {
					DeclaringTypeName = generic ? "Example.Peer`1" : "Example.Peer",
					DeclaringAssemblyName = assemblyName,
					DeclaringType = new TypeRefData {
						ManagedTypeName = generic ? "Example.Peer`1" : "Example.Peer",
						AssemblyName = assemblyName,
					},
					Style = ActivationCtorStyle.XamarinAndroid,
				},
				JavaConstructors = [new JavaConstructorInfo { JniSignature = "()V", ConstructorIndex = 0 }],
			};
			var peers = new List<JavaPeerInfo> { peer };
			if (alias) {
				peers.Add (peer with {
					ManagedTypeName = "Example.OtherPeer",
					ManagedTypeShortName = "OtherPeer",
					IsSealed = false,
					IsGenericDefinition = false,
					ActivationCtor = new ActivationCtorInfo {
						DeclaringTypeName = "Example.OtherPeer",
						DeclaringAssemblyName = assemblyName,
						DeclaringType = new TypeRefData {
							ManagedTypeName = "Example.OtherPeer",
							AssemblyName = assemblyName,
						},
						Style = ActivationCtorStyle.XamarinAndroid,
					},
				});
			}

			var generator = new TypeMapAssemblyGenerator (new Version (12, 0));
			var model = generator.CreateModel (peers, "_Example.TypeMap");
			using var stream = new MemoryStream ();
			generator.Generate (model, stream, useSharedTypemapUniverse: true);
			stream.Position = 0;
			using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly (stream);
			Assert.AreEqual (alias ? 2 : 1, model.ProxyTypes.Count, "Every peer must emit a proxy.");
			foreach (var proxy in model.ProxyTypes) {
				bool eligible = assemblyName == "Mono.Android" && isSealed && proxy.TargetType.ManagedTypeName == peer.ManagedTypeName;
				const string expectedBase = "Java.Interop.JavaPeerProxy";
				var type = assembly.MainModule.Types.Single (type => type.Name == proxy.TypeName);
				Assert.AreEqual (expectedBase, type.BaseType.FullName, type.FullName);
				var constructor = type.Methods.Single (method => method.IsConstructor);
				var baseCall = constructor.Body.Instructions
					.Single (instruction => instruction.Operand is Mono.Cecil.MethodReference { Name: ".ctor" });
				var baseConstructor = (Mono.Cecil.MethodReference) baseCall.Operand;
				Assert.AreEqual (expectedBase, baseConstructor.DeclaringType.FullName, "The constructor must call the selected base.");
				Assert.AreEqual (3, baseConstructor.Parameters.Count, "The constructor must pass IsSealed to the base.");
				Assert.AreEqual ("System.Boolean", baseConstructor.Parameters [2].ParameterType.FullName);
				var expectedIsSealed = eligible ? Mono.Cecil.Cil.Code.Ldc_I4_1 : Mono.Cecil.Cil.Code.Ldc_I4_0;
				Assert.AreEqual (expectedIsSealed, baseCall.Previous.OpCode.Code, type.FullName);
				Assert.IsFalse (type.Properties.Any (property => property.Name == "IsSealed"), "Proxies must not override IsSealed.");
			}
		}

		[TestMethod]
		[CombinatorialData]
		public void OpenGenericProxiesKeepTheReflectionActivationConstructor (
			bool generic,
			bool inherited,
			[CombinatorialValues (ActivationCtorStyle.XamarinAndroid, ActivationCtorStyle.JavaInterop)] ActivationCtorStyle style)
		{
			// JavaPeerProxy activates closed instantiations of an open generic peer through the leaf type's
			// (IntPtr, JniHandleOwnership) constructor, so the generated proxy must keep it.
			string managedTypeName = generic ? "Example.Peer`1" : "Example.Peer";
			string declaringTypeName = inherited ? "Example.BasePeer" : managedTypeName;
			var peer = new JavaPeerInfo {
				JavaName = "example/Peer",
				CompatJniName = "example/Peer",
				ManagedTypeName = managedTypeName,
				ManagedTypeNamespace = "Example",
				ManagedTypeShortName = generic ? "Peer`1" : "Peer",
				AssemblyName = "Example",
				IsGenericDefinition = generic,
				DoNotGenerateAcw = true,
				ActivationCtor = new ActivationCtorInfo {
					DeclaringTypeName = declaringTypeName,
					DeclaringAssemblyName = "Example",
					DeclaringType = new TypeRefData {
						ManagedTypeName = declaringTypeName,
						AssemblyName = "Example",
					},
					Style = style,
				},
				JavaConstructors = [new JavaConstructorInfo { JniSignature = "()V", ConstructorIndex = 0 }],
			};

			var generator = new TypeMapAssemblyGenerator (new Version (12, 0));
			var model = generator.CreateModel ([peer], "_Example.TypeMap");
			using var stream = new MemoryStream ();
			generator.Generate (model, stream, useSharedTypemapUniverse: true);
			stream.Position = 0;
			using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly (stream);

			var proxyType = assembly.MainModule.Types.Single (type => type.Name == model.ProxyTypes.Single ().TypeName);
			var overrides = proxyType.Methods.Where (method => method.Name == "GetGenericTargetTypeDefinition").ToList ();
			if (!generic || inherited || style != ActivationCtorStyle.XamarinAndroid) {
				Assert.IsEmpty (overrides, "Only leaf activation constructors of open generic peers are activated through the generic definition.");
				return;
			}

			var method = overrides.Single ();
			Assert.IsTrue (method.IsFamily && method.IsVirtual && method.IsReuseSlot, "The method must override the protected base method.");
			Assert.AreEqual ("System.Type", method.ReturnType.FullName);

			var annotation = method.MethodReturnType.CustomAttributes.Single ();
			Assert.AreEqual ("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembersAttribute", annotation.AttributeType.FullName);
			Assert.AreEqual ("System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes", annotation.ConstructorArguments [0].Type.FullName);
			Assert.AreEqual (0x0003 | 0x0004, annotation.ConstructorArguments [0].Value, "PublicConstructors | NonPublicConstructors");

			var target = (Mono.Cecil.TypeReference) method.Body.Instructions.Single (i => i.OpCode == Mono.Cecil.Cil.OpCodes.Ldtoken).Operand;
			Assert.AreEqual ("Example.Peer`1", target.FullName);
			Assert.AreEqual ("Example", target.Scope.Name);
		}

		[TestMethod]
		public void AssemblyQualifiedApplicationTypeReferencesSelectCorrectPeer ()
		{
			var wrongPeer = new JavaPeerInfo {
				JavaName = "wrong/Agent",
				CompatJniName = "wrong/Agent",
				ManagedTypeName = "Example.Agent",
				ManagedTypeNamespace = "Example",
				ManagedTypeShortName = "Agent",
				AssemblyName = "Wrong",
				BaseJavaName = "android/app/Activity",
			};
			var expectedPeer = new JavaPeerInfo {
				JavaName = "expected/Agent",
				CompatJniName = "expected/Agent",
				ManagedTypeName = "Example.Agent",
				ManagedTypeNamespace = "Example",
				ManagedTypeShortName = "Agent",
				AssemblyName = "Expected",
				BaseJavaName = "android/app/backup/BackupAgent",
			};
			var peers = new List<JavaPeerInfo> { wrongPeer, expectedPeer };
			var properties = new Dictionary<string, object?> {
				["BackupAgent"] = "Example.Agent, Expected",
			};

			TrimmableTypeMapGenerator.RootAssemblyApplicationTypeReferences (peers, properties);
			Assert.IsFalse (wrongPeer.IsUnconditional);
			Assert.IsTrue (expectedPeer.IsUnconditional);

			var application = new XElement ("application");
			AssemblyLevelElementBuilder.ApplyApplicationProperties (application, properties, peers);
			XNamespace android = "http://schemas.android.com/apk/res/android";
			Assert.AreEqual ("expected.Agent", (string?)application.Attribute (android + "backupAgent"));
		}

		[TestMethod]
		[DataRow ("GetZzaHandler")]
		[DataRow ("")]
		[DataRow (null)]
		public void RegisteredMethodsDoNotRequireJavaOverrides (string? connector)
		{
			var peer = new JavaPeerInfo {
				JavaName = "example/Listener",
				CompatJniName = "example/Listener",
				ManagedTypeName = "Example.Listener",
				ManagedTypeNamespace = "Example",
				ManagedTypeShortName = "Listener",
				AssemblyName = "Example",
				BaseJavaName = "java/lang/Object",
				ImplementedInterfaceJavaNames = ["example/ListenerInterface"],
				MarshalMethods = [new MarshalMethodInfo {
					JniName = "zza",
					JniSignature = "(Ljava/lang/String;)V",
					NativeCallbackName = "n_zza",
					ManagedMethodName = "Zza",
					Connector = connector,
					IsInterfaceImplementation = true,
				}],
			};

			using var writer = new StringWriter ();
			new JcwJavaSourceGenerator ().Generate (peer, writer);
			var java = writer.ToString ();

			Assert.Contains ("example.ListenerInterface", java);
			Assert.Contains ("public void zza (java.lang.String p0)", java);
			Assert.Contains ("n_zza (p0);", java);
			Assert.Contains ("public native void n_zza (java.lang.String p0);", java);
			Assert.DoesNotContain ("@Override", java,
				"A registered compatibility method can exist only in the managed interface, not its Java counterpart.");
		}

		[TestMethod]
		[DataRow ("method", true, false)]
		[DataRow ("method", true, true)]
		[DataRow ("constructor", true, false)]
		[DataRow ("constructor", true, true)]
		[DataRow ("register", false, false)]
		[DataRow ("register", false, true)]
		[DataRow ("binding", false, false)]
		[DataRow ("binding", false, true)]
		[DataRow ("interface", false, false)]
		[DataRow ("interface", false, true)]
		public void ExplicitExportsAreUnconditionalEntries (string shape, bool unconditional, bool alias)
		{
			var peer = new JavaPeerInfo {
				JavaName = "example/Peer",
				CompatJniName = "example/Peer",
				ManagedTypeName = "Example.Peer",
				ManagedTypeNamespace = "Example",
				ManagedTypeShortName = "Peer",
				AssemblyName = "Example",
				BaseJavaName = "java/lang/Object",
				DoNotGenerateAcw = shape == "binding",
				IsInterface = shape == "interface",
				ActivationCtor = new ActivationCtorInfo {
					DeclaringTypeName = "Example.Peer",
					DeclaringAssemblyName = "Example",
					DeclaringType = new TypeRefData { ManagedTypeName = "Example.Peer", AssemblyName = "Example" },
					Style = ActivationCtorStyle.XamarinAndroid,
				},
				JavaConstructors = [new JavaConstructorInfo { JniSignature = "()V", ConstructorIndex = 0 }],
				MarshalMethods = [new MarshalMethodInfo {
					JniName = shape == "constructor" ? ".ctor" : "call",
					JniSignature = "()V",
					NativeCallbackName = "n_call",
					ManagedMethodName = shape == "constructor" ? ".ctor" : "Call",
					IsConstructor = shape == "constructor",
					IsExport = shape != "register",
				}],
			};
			var peers = new List<JavaPeerInfo> { peer };
			if (alias) {
				peers.Add (peer with {
					ManagedTypeName = "Example.OtherPeer",
					ManagedTypeShortName = "OtherPeer",
					MarshalMethods = [],
				});
			}

			var generator = new TypeMapAssemblyGenerator (new Version (11, 0));
			var model = generator.CreateModel (peers, "_Example.TypeMap");
			var entry = model.Entries.Single (entry => entry.MapKey == (alias ? "example/Peer[1]" : "example/Peer"));
			Assert.AreEqual (unconditional, entry.TargetTypeReference is null);
			if (alias) {
				Assert.AreEqual (unconditional, model.Entries.Single (entry => entry.MapKey == "example/Peer").TargetTypeReference is null,
					"The alias holder must survive when an explicitly exporting alias survives.");
				Assert.IsNotNull (model.Entries.Single (entry => entry.MapKey == "example/Peer[0]").TargetTypeReference,
					"An export on one alias must not unconditionally retain another alias.");
			}

			using var stream = new MemoryStream ();
			generator.Generate (model, stream, useSharedTypemapUniverse: true);
			stream.Position = 0;
			using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly (stream);
			var attribute = assembly.CustomAttributes.Single (attribute =>
				attribute.AttributeType.Name == "TypeMapAttribute`1" &&
				(string) attribute.ConstructorArguments [0].Value == entry.MapKey);
			Assert.AreEqual (unconditional ? 2 : 3, attribute.ConstructorArguments.Count,
				"Only unconditional entries should use the rooting two-argument TypeMap attribute.");
		}

		[TestMethod]
		[DataRow (false, false, false)]
		[DataRow (false, false, true)]
		[DataRow (false, true, false)]
		[DataRow (false, true, true)]
		[DataRow (true, false, false)]
		[DataRow (true, false, true)]
		[DataRow (true, true, false)]
		[DataRow (true, true, true)]
		public void ConstructorCallbacksMatchJavaCallSites (bool isAbstract, bool deferred, bool hasCallback)
		{
			var constructor = new MarshalMethodInfo {
				JniName = ".ctor",
				JniSignature = "()V",
				NativeCallbackName = "n_ctor",
				ManagedMethodName = ".ctor",
				IsConstructor = true,
			};
			var callback = new MarshalMethodInfo {
				JniName = "onCallback",
				JniSignature = "()V",
				NativeCallbackName = "n_onCallback",
				ManagedMethodName = "OnCallback",
				Connector = "GetOnCallbackHandler",
			};
			var peer = new JavaPeerInfo {
				JavaName = "example/Peer",
				CompatJniName = "example/Peer",
				ManagedTypeName = "Example.Peer",
				ManagedTypeNamespace = "Example",
				ManagedTypeShortName = "Peer",
				AssemblyName = "Example",
				BaseJavaName = "java/lang/Object",
				IsAbstract = isAbstract,
				CannotRegisterInStaticConstructor = deferred,
				ActivationCtor = new ActivationCtorInfo {
					DeclaringTypeName = "Example.Peer",
					DeclaringAssemblyName = "Example",
					DeclaringType = new TypeRefData { ManagedTypeName = "Example.Peer", AssemblyName = "Example" },
					Style = ActivationCtorStyle.XamarinAndroid,
				},
				JavaConstructors = [new JavaConstructorInfo { JniSignature = "()V", ConstructorIndex = 0 }],
				MarshalMethods = hasCallback ? [constructor, callback] : [constructor],
			};
			using var writer = new StringWriter ();
			new JcwJavaSourceGenerator ().Generate (peer, writer);
			var java = writer.ToString ();
			Assert.Contains ("public Peer ()", java);
			Assert.Contains ("super ();", java);
			Assert.Contains ("mono.android.IGCUserPeer", java);
			Assert.Contains ("private java.util.ArrayList refList;", java);
			Assert.DoesNotContain ("__md_methods", java);

			bool hasNativeConstructor = !isAbstract && !deferred;
			Assert.AreEqual (hasNativeConstructor, java.Contains ("if (getClass () == Peer.class) nctor_0 ();", StringComparison.Ordinal));
			Assert.AreEqual (hasNativeConstructor, java.Contains ("private native void nctor_0 ();", StringComparison.Ordinal));
			Assert.AreEqual (deferred && hasCallback, java.Contains ("private static boolean __md_natives_registered;", StringComparison.Ordinal));
			Assert.AreEqual (deferred && hasCallback, java.Contains ("private static synchronized void __md_registerNatives ()", StringComparison.Ordinal));
			Assert.AreEqual (deferred && hasCallback, java.Contains ("__md_registerNatives ();", StringComparison.Ordinal));
			Assert.AreEqual (hasCallback, java.Contains ("public native void n_onCallback ();", StringComparison.Ordinal));

			var generator = new TypeMapAssemblyGenerator (new Version (11, 0));
			var model = generator.CreateModel ([peer], "_Example.TypeMap");
			var proxy = model.ProxyTypes.Single ();
			Assert.AreEqual (hasNativeConstructor ? 1 : 0, proxy.UcoConstructors.Count);
			string [] expectedRegistrations = hasNativeConstructor
				? (hasCallback ? ["nctor_0", "n_onCallback"] : ["nctor_0"])
				: (hasCallback ? ["n_onCallback"] : []);
			Assert.AreSequenceEqual (expectedRegistrations, proxy.NativeRegistrations.Select (registration => registration.JniMethodName).ToArray (), SequenceOrder.InAnyOrder);
			Assert.IsNotNull (proxy.ActivationCtor, "Managed peer creation must retain its activation constructor.");

			using var stream = new MemoryStream ();
			generator.Generate (model, stream, useSharedTypemapUniverse: false);
			stream.Position = 0;
			using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly (stream);
			var emittedProxy = assembly.MainModule.Types.Single (type => type.Name == proxy.TypeName);
			Assert.AreEqual (hasNativeConstructor, emittedProxy.Methods.Any (method => method.Name == "nctor_0_uco"));
			Assert.IsTrue (emittedProxy.Methods.Any (method => method.Name == "CreateInstance"));
			foreach (var uco in proxy.UcoMethods) {
				var wrapper = emittedProxy.Methods.Single (method => method.Name == uco.WrapperName);
				var handler = wrapper.Body.ExceptionHandlers.Single ();
				Assert.AreEqual (wrapper.Body.Instructions [0], handler.TryStart, "No bridge wait is needed before the callback.");
				var unhandledException = wrapper.Body.Instructions.Select (instruction => instruction.Operand)
					.OfType<Mono.Cecil.MethodReference> ().Single (method => method.Name == "UnhandledException");
				Assert.AreEqual ("Android.Runtime.AndroidEnvironment", unhandledException.DeclaringType.FullName);
				Assert.AreEqual ("Mono.Android", unhandledException.DeclaringType.Scope.Name);
			}
			Console.Out.WriteLine ($"abstract={isAbstract}, deferred={deferred}, callback={hasCallback}: Java nctor={hasNativeConstructor}, native registrations=[{string.Join (", ", proxy.NativeRegistrations.Select (registration => registration.JniMethodName))}]");
		}

		[TestMethod]
		public void Execute_EmptyAssemblyList_Succeeds ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");

			var task = CreateTask ([], outputDir, javaDir);

			Assert.IsTrue (task.Execute (), "Task should succeed with empty assembly list.");
			Assert.IsEmpty (task.GeneratedAssemblies);
			Assert.IsEmpty (task.GeneratedJavaFiles);
		}

		[TestMethod]
		[DataRow ("java", "java/../java", DisplayName = "Execute_EquivalentJavaDirectoriesAreRejected_DotSegments")]
		[DataRow ("java", "java/", DisplayName = "Execute_EquivalentJavaDirectoriesAreRejected_OutputSeparator")]
		[DataRow ("java/", "java", DisplayName = "Execute_EquivalentJavaDirectoriesAreRejected_InputSeparator")]
		public void Execute_EquivalentJavaDirectoriesAreRejected (string inputDirectory, string outputDirectory)
		{
			var directory = Path.Combine (Root, "temp", TestName);
			var javaDirectory = Path.Combine (directory, "java");
			Directory.CreateDirectory (javaDirectory);
			var inputFile = Path.Combine (javaDirectory, "Input.java");
			File.WriteAllText (inputFile, "input");
			var errors = new List<BuildErrorEventArgs> ();
			var task = CreateTask ([], "typemap", outputDirectory, errors: errors);
			task.TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ());
			task.JavaSourceInputDirectory = inputDirectory;
			task.CleanJavaSourceOutputDirectory = true;

			Assert.IsFalse (task.Execute (), "Equivalent input and output directories must be rejected before cleanup.");
			Assert.IsTrue (errors.Any (error => error.Code == "XA4254"));
			Assert.IsTrue (File.Exists (inputFile), "Cleanup must not delete input Java sources.");
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void Execute_DeletesOnlyStaleJavaSources (bool cleanOutput)
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var assembly = CreateRegisteredPeerAssembly (directory);
			var generatedPath = Path.Combine (directory, "java", "com", "example", "Peer.java");
			var stalePath = Path.Combine (directory, "java", "old", "Stale.java");
			Directory.CreateDirectory (Path.GetDirectoryName (generatedPath));
			Directory.CreateDirectory (Path.GetDirectoryName (stalePath));
			File.WriteAllText (generatedPath, "old generated content");
			File.WriteAllText (stalePath, "stale");
			var task = CreateTask ([new TaskItem (assembly)], "typemap", "java");
			task.TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ());
			task.GenerateTypeMapAssemblies = false;
			task.CleanJavaSourceOutputDirectory = cleanOutput;

			Assert.IsTrue (task.Execute ());
			Assert.AreEqual (1, task.GeneratedJavaFiles.Length);
			Assert.IsTrue (File.Exists (generatedPath), "A regenerated Java source must not be deleted as stale.");
			Assert.IsFalse (File.Exists (stalePath));
			var deleted = task.DeletedJavaFiles.Single ();
			Assert.AreEqual (stalePath, deleted.ItemSpec);
			Assert.AreEqual (Path.Combine ("old", "Stale.java"), deleted.GetMetadata ("RelativePath"));
		}

		[TestMethod]
		public void Execute_EquivalentAssemblyPathsAreRecognized ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			CreateRegisteredPeerAssembly (directory);
			var messages = new List<BuildMessageEventArgs> ();
			var task = CreateTask ([
				new TaskItem ("Fixture.dll"),
				new TaskItem (Path.Combine (".", "Fixture.dll")),
			], "typemap", "java", messages: messages);
			task.TaskEnvironment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ());
			task.ResolvedFrameworkAssemblies = [new TaskItem (Path.Combine (".", ".", "Fixture.dll"))];

			Assert.IsTrue (task.Execute ());
			Assert.IsTrue (messages.Any (message => message.Message?.Contains ("Scanned 1 assemblies", StringComparison.Ordinal) == true));
			using var typeMap = Mono.Cecil.AssemblyDefinition.ReadAssembly (Path.Combine (directory, "typemap", "_Fixture.TypeMap.dll"));
			var peer = typeMap.CustomAttributes.Single (attribute =>
				attribute.AttributeType.Name == "TypeMapAttribute`1" &&
				(string) attribute.ConstructorArguments [0].Value == "com/example/Peer");
			Assert.AreEqual (3, peer.ConstructorArguments.Count, "The equivalent framework path must identify the peer as a framework type.");
		}

		[TestMethod]
		public void Execute_RelativePathsUseTaskDirectory ()
		{
			var monoAndroidItem = FindMonoAndroidDll ();
			if (monoAndroidItem is null) {
				Assert.Inconclusive ("Mono.Android.dll not found; skipping.");
				return;
			}

			for (int i = 0; i < 2; i++) {
				var directory = Path.Combine (Root, "temp", TestName, $"project{i}");
				Directory.CreateDirectory (Path.Combine (directory, "input"));
				File.Copy (monoAndroidItem.ItemSpec, Path.Combine (directory, "input", "Mono.Android.dll"));
				File.WriteAllText (Path.Combine (directory, "input", "AndroidManifest.xml"),
					$"""<manifest xmlns:android="http://schemas.android.com/apk/res/android"><application android:label="Project{i}" /></manifest>""");
				File.WriteAllText (Path.Combine (directory, "input", "custom-view-map.txt"), "Android.Views.View;android.view.View\n");
				var environment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (directory, new Dictionary<string, string> ());
				var output = Path.Combine ($"obj{i}", "typemap");
				var java = Path.Combine ($"obj{i}", "java");
				var linkedJava = Path.Combine ($"obj{i}", "linked-java");
				var assemblies = new ITaskItem [] { new TaskItem (Path.Combine ("input", "Mono.Android.dll")) };
				var first = CreateTask (assemblies, output, java);
				first.TaskEnvironment = environment;
				first.ResolvedFrameworkAssemblies = [new TaskItem (Path.Combine ("input", ".", "Mono.Android.dll"))];
				first.ManifestTemplate = Path.Combine ("input", "AndroidManifest.xml");
				first.CustomViewMapFile = Path.Combine ("input", "custom-view-map.txt");
				first.MergedAndroidManifestOutput = Path.Combine (output, "AndroidManifest.xml");
				first.AcwMapOutputFile = Path.Combine (output, "acw-map.txt");
				first.ApplicationRegistrationOutputFile = Path.Combine (output, "ApplicationRegistration.java");
				first.GeneratedAssembliesListFile = Path.Combine (output, "assemblies.txt");
				first.PackageName = $"com.project{i}";
				first.AndroidApiLevel = "35";
				first.SupportedOSPlatformVersion = "24";
				first.RuntimeProviderJavaName = "mono.MonoRuntimeProvider";

				Assert.IsTrue (first.Execute ());
				Assert.AreSequenceEqual (first.GeneratedAssemblies.Select (item => item.ItemSpec).ToArray (), File.ReadAllLines (Path.Combine (directory, first.GeneratedAssembliesListFile)));
				Assert.IsTrue (first.GeneratedAssemblies.All (item => !Path.IsPathRooted (item.ItemSpec)));
				Assert.IsTrue (File.Exists (Path.Combine (directory, first.AcwMapOutputFile)));
				Assert.IsTrue (File.Exists (Path.Combine (directory, first.ApplicationRegistrationOutputFile)));
				Assert.Contains ($"Project{i}", File.ReadAllText (Path.Combine (directory, first.MergedAndroidManifestOutput)));
				using (var typeMap = Mono.Cecil.AssemblyDefinition.ReadAssembly (Path.Combine (directory, output, "_Mono.Android.TypeMap.dll"))) {
					var view = typeMap.CustomAttributes.Single (attribute =>
						attribute.AttributeType.Name == "TypeMapAttribute`1" &&
						(string) attribute.ConstructorArguments [0].Value == "android/view/View");
					Assert.AreEqual (2, view.ConstructorArguments.Count, "The custom-view map must root View.");
				}

				var javaItem = first.GeneratedJavaFiles.First ();
				Assert.IsFalse (Path.IsPathRooted (javaItem.ItemSpec));
				File.AppendAllText (Path.Combine (directory, javaItem.ItemSpec), "\n// copied input");
				var staleRelativePath = Path.Combine ("old", "Stale.java");
				var stalePath = Path.Combine (directory, linkedJava, staleRelativePath);
				Directory.CreateDirectory (Path.GetDirectoryName (stalePath));
				File.WriteAllText (stalePath, "stale");
				var messages = new List<BuildMessageEventArgs> ();
				var second = CreateTask (assemblies, output, linkedJava, messages: messages);
				second.TaskEnvironment = environment;
				second.ResolvedFrameworkAssemblies = first.ResolvedFrameworkAssemblies;
				second.CustomViewMapFile = first.CustomViewMapFile;
				second.JavaSourceInputDirectory = java;
				second.CleanJavaSourceOutputDirectory = i == 1;

				Assert.IsTrue (second.Execute ());
				Assert.IsTrue (messages.Any (message => message.Message?.Contains ("_Mono.Android.TypeMap: unchanged, skipping emission", StringComparison.Ordinal) == true));
				var copiedPath = Path.Combine (directory, linkedJava, Path.GetRelativePath (java, javaItem.ItemSpec));
				Assert.Contains ("// copied input", File.ReadAllText (copiedPath));
				Assert.IsFalse (File.Exists (stalePath));
				var deleted = second.DeletedJavaFiles.Single ();
				Assert.AreEqual (stalePath, deleted.ItemSpec);
				Assert.AreEqual (staleRelativePath, deleted.GetMetadata ("RelativePath"));
			}
		}

		[TestMethod]
		public void Execute_InvalidTargetFrameworkVersion_Fails ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");

			var errors = new List<BuildErrorEventArgs> ();
			var task = new GenerateTrimmableTypeMap {
				BuildEngine = new MockBuildEngine (Console.Out, errors),
				ResolvedAssemblies = [],
				OutputDirectory = outputDir,
				JavaSourceOutputDirectory = javaDir,
				TargetFrameworkVersion = "not-a-version",
			};

			Assert.IsFalse (task.Execute (), "Task should fail with invalid TargetFrameworkVersion.");
			Assert.IsNotEmpty (errors, "Should have logged an error.");
		}

		[TestMethod]
		public void LoadCustomViewTypeNames_ParsesKeysAndIgnoresBlankLines ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			var mapFile = Path.Combine (directory, "custom-view-map.txt");
			Directory.CreateDirectory (directory);
			File.WriteAllText (mapFile, "Example.View;example.View\n\nExample.View;example.OtherView\nOther.View;other.View\n");

			var typeNames = GenerateTrimmableTypeMap.LoadCustomViewTypeNames (mapFile);

			Assert.AreSequenceEqual (new [] { "Example.View", "Other.View" }, typeNames.ToArray (), SequenceOrder.InAnyOrder);
		}

		[TestMethod]
		public void LoadCustomViewTypeNames_InvalidEntryThrows ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			var mapFile = Path.Combine (directory, "custom-view-map.txt");
			Directory.CreateDirectory (directory);
			File.WriteAllText (mapFile, "invalid");

			var exception = Assert.ThrowsExactly<InvalidDataException> (() => GenerateTrimmableTypeMap.LoadCustomViewTypeNames (mapFile));

			Assert.Contains ("Invalid custom view map entry 'invalid'", exception?.Message);
		}

		[TestMethod]
		public void ScannerRecordsIsSealedFromTypeMetadata ()
		{
			var pe = new PEAssemblyBuilder (new Version (11, 0, 0, 0));
			pe.EmitPreamble ("ScannerPeers", "ScannerPeers.dll");
			var registerAttribute = pe.Metadata.AddTypeReference (
				pe.MonoAndroidRef,
				pe.Metadata.GetOrAddString ("Android.Runtime"),
				pe.Metadata.GetOrAddString ("RegisterAttribute"));
			var registerCtor = pe.AddMemberRef (registerAttribute, ".ctor",
				sig => sig.MethodSignature (isInstanceMethod: true).Parameters (1,
					rt => rt.Void (),
					p => p.AddParameter ().Type ().String ()));
			var objectType = pe.Metadata.AddTypeReference (
				pe.SystemRuntimeRef,
				pe.Metadata.GetOrAddString ("System"),
				pe.Metadata.GetOrAddString ("Object"));
			var nonsealedType = pe.Metadata.AddTypeDefinition (
				TypeAttributes.Public | TypeAttributes.Class,
				pe.Metadata.GetOrAddString ("Example"),
				pe.Metadata.GetOrAddString ("NonsealedPeer"),
				objectType,
				MetadataTokens.FieldDefinitionHandle (1),
				MetadataTokens.MethodDefinitionHandle (1));
			var sealedType = pe.Metadata.AddTypeDefinition (
				TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed,
				pe.Metadata.GetOrAddString ("Example"),
				pe.Metadata.GetOrAddString ("SealedPeer"),
				nonsealedType,
				MetadataTokens.FieldDefinitionHandle (1),
				MetadataTokens.MethodDefinitionHandle (1));
			foreach (var (type, javaName) in new [] {
				(nonsealedType, "example/NonsealedPeer"),
				(sealedType, "example/SealedPeer"),
			}) {
				pe.Metadata.AddCustomAttribute (type, registerCtor, pe.BuildAttributeBlob (blob => blob.WriteSerializedString (javaName)));
			}

			using var stream = new MemoryStream ();
			pe.WritePE (stream);
			stream.Position = 0;
			using var reader = new PEReader (stream);
			using var scanner = new JavaPeerScanner ();
			var peers = scanner.Scan ([new AssemblyInput ("ScannerPeers", "", reader)]);

			var sealedPeer = peers.Single (peer => peer.JavaName == "example/SealedPeer");
			var nonsealedPeer = peers.Single (peer => peer.JavaName == "example/NonsealedPeer");
			Assert.IsTrue (sealedPeer.IsSealed, sealedPeer.ManagedTypeName);
			Assert.IsFalse (nonsealedPeer.IsSealed, nonsealedPeer.ManagedTypeName);
		}

		[TestMethod]
		public void Execute_WithMonoAndroid_ProducesOutputs ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");

			var monoAndroidItem = FindMonoAndroidDll ();
			if (monoAndroidItem is null) {
				Assert.Inconclusive ("Mono.Android.dll not found; skipping.");
				return;
			}

			var task = CreateTask (new [] { monoAndroidItem }, outputDir, javaDir);

			Assert.IsTrue (task.Execute (), "Task should succeed.");
			Assert.IsNotNull (task.GeneratedAssemblies);
			Assert.IsNotEmpty (task.GeneratedAssemblies);

			var assemblyPaths = task.GeneratedAssemblies.Select (i => i.ItemSpec).ToList ();
			Assert.IsTrue (assemblyPaths.Any (p => p.Contains ("_Microsoft.Android.TypeMaps.dll")),
				"Should produce root _Microsoft.Android.TypeMaps.dll");
			Assert.IsTrue (assemblyPaths.Any (p => p.Contains ("_Mono.Android.TypeMap.dll")),
				"Should produce _Mono.Android.TypeMap.dll");

			foreach (var assembly in task.GeneratedAssemblies) {
				Assert.IsTrue (File.Exists (assembly.ItemSpec));
			}
		}

		[TestMethod]
		public void Execute_SecondRun_OutputsAreUpToDate ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");

			var monoAndroidItem = FindMonoAndroidDll ();
			if (monoAndroidItem is null) {
				Assert.Inconclusive ("Mono.Android.dll not found; skipping.");
				return;
			}

			var assemblies = new [] { monoAndroidItem };

			// First run: generates everything
			var task1 = CreateTask (assemblies, outputDir, javaDir);
			Assert.IsTrue (task1.Execute (), "First run should succeed.");

			var typeMapPath = task1.GeneratedAssemblies
				.Select (i => i.ItemSpec)
				.First (p => p.Contains ("_Mono.Android.TypeMap.dll"));
			var firstWriteTime = File.GetLastWriteTimeUtc (typeMapPath);

			// Second run: the persisted model fingerprint should avoid PE emission entirely.
			var messages = new List<BuildMessageEventArgs> ();
			var task2 = CreateTask (assemblies, outputDir, javaDir, messages: messages);
			Assert.IsTrue (task2.Execute (), "Second run should succeed.");

			var secondWriteTime = File.GetLastWriteTimeUtc (typeMapPath);
			Assert.AreEqual (firstWriteTime, secondWriteTime,
				"Typemap assembly should NOT be rewritten when content hasn't changed.");
			Assert.IsTrue (messages.Any (message => message.Message?.Contains ("_Mono.Android.TypeMap: unchanged, skipping emission", StringComparison.Ordinal) == true),
				"Second run should skip typemap PE emission based on the persisted model fingerprint.");
		}

		[TestMethod]
		public void Execute_MissingTypeMapAssembly_RegeneratesWithMatchingFingerprint ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");

			var monoAndroidItem = FindMonoAndroidDll ();
			if (monoAndroidItem is null) {
				Assert.Inconclusive ("Mono.Android.dll not found; skipping.");
				return;
			}

			var assemblies = new [] { monoAndroidItem };
			var task1 = CreateTask (assemblies, outputDir, javaDir);
			Assert.IsTrue (task1.Execute (), "First run should succeed.");

			var typeMapPath = task1.GeneratedAssemblies
				.Select (i => i.ItemSpec)
				.First (p => p.Contains ("_Mono.Android.TypeMap.dll"));
			File.Delete (typeMapPath);

			var messages = new List<BuildMessageEventArgs> ();
			var task2 = CreateTask (assemblies, outputDir, javaDir, messages: messages);
			Assert.IsTrue (task2.Execute (), "Second run should recover the missing typemap assembly.");

			Assert.IsTrue (File.Exists (typeMapPath), "A missing typemap assembly should be regenerated even when its persisted fingerprint matches.");
			Assert.IsTrue (messages.Any (message => message.Message?.Contains ("_Mono.Android.TypeMap: changed, generating", StringComparison.Ordinal) == true),
				"A missing typemap assembly should be reported as changed rather than unchanged.");
		}

		[TestMethod]
		public void ReadTypeMapFingerprints_UnreadableCache_Regenerates ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");
			var fingerprintsFile = Path.Combine (outputDir, "typemap-fingerprints.txt");
			Directory.CreateDirectory (outputDir);
			File.WriteAllText (fingerprintsFile, "_Existing.TypeMap\tfingerprint");

			using var fingerprintsLock = File.Open (fingerprintsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
			var task = CreateTask ([], outputDir, javaDir);

			Assert.IsEmpty (task.ReadTypeMapFingerprints (), "An unreadable incremental cache should regenerate every typemap assembly.");
		}

		[TestMethod]
		public void ReadTypeMapFingerprints_InvalidCache_Regenerates ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");
			Directory.CreateDirectory (outputDir);
			File.WriteAllText (Path.Combine (outputDir, "typemap-fingerprints.txt"), "invalid");
			var task = CreateTask ([], outputDir, javaDir);

			Assert.IsEmpty (task.ReadTypeMapFingerprints (), "An invalid incremental cache should regenerate every typemap assembly.");
		}

		[TestMethod]
		public void Execute_MissingJavaSource_DoesNotPruneExistingOutput ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaInputDir = Path.Combine (Root, path, "java");
			var javaOutputDir = Path.Combine (Root, path, "linked-java");

			var monoAndroidItem = FindMonoAndroidDll ();
			if (monoAndroidItem is null) {
				Assert.Inconclusive ("Mono.Android.dll not found; skipping.");
				return;
			}

			var firstTask = CreateTask (new [] { monoAndroidItem }, outputDir, javaInputDir);
			Assert.IsTrue (firstTask.Execute (), "First run should generate Java inputs.");
			Assert.IsNotEmpty (firstTask.GeneratedJavaFiles, "Test setup should generate Java sources.");

			var missingInput = firstTask.GeneratedJavaFiles [0].ItemSpec;
			var relativePath = Path.GetRelativePath (javaInputDir, missingInput);
			var existingOutput = Path.Combine (javaOutputDir, relativePath);
			var existingOutputDirectory = Path.GetDirectoryName (existingOutput);
			if (existingOutputDirectory is null) {
				throw new InvalidOperationException ("Could not determine the linked Java output directory.");
			}
			Directory.CreateDirectory (existingOutputDirectory);
			File.Copy (missingInput, existingOutput);
			File.Delete (missingInput);

			var errors = new List<BuildErrorEventArgs> ();
			var secondTask = CreateTask (new [] { monoAndroidItem }, outputDir, javaOutputDir, errors: errors);
			secondTask.JavaSourceInputDirectory = javaInputDir;
			secondTask.GenerateTypeMapAssemblies = false;

			Assert.IsFalse (secondTask.Execute (), "The missing pre-trim Java source should fail with XA4255.");
			Assert.IsTrue (errors.Any (e => e.Code == "XA4255"), "The task should report the missing Java source.");
			Assert.IsTrue (File.Exists (existingOutput), "A failing in-place update should preserve the last known-good linked Java source.");
		}

		[TestMethod]
		public void Execute_WritesGeneratedAssembliesListFile ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");
			var listFile = Path.Combine (outputDir, "typemap-assemblies.txt");
			var staleAssembly = Path.Combine (outputDir, "_Stale.TypeMap.dll");

			var monoAndroidItem = FindMonoAndroidDll ();
			if (monoAndroidItem is null) {
				Assert.Inconclusive ("Mono.Android.dll not found; skipping.");
				return;
			}

			Directory.CreateDirectory (outputDir);
			File.WriteAllText (staleAssembly, "stale");

			var task = CreateTask (new [] { monoAndroidItem }, outputDir, javaDir);
			task.GeneratedAssembliesListFile = listFile;

			Assert.IsTrue (task.Execute (), "Task should succeed.");

			var generatedAssemblies = task.GeneratedAssemblies.Select (i => i.ItemSpec).ToArray ();
			var listedAssemblies = File.ReadAllLines (listFile);
			Assert.AreSequenceEqual (generatedAssemblies, listedAssemblies);
			Assert.DoesNotContain (staleAssembly, listedAssemblies);
		}

		[TestMethod]
		public void Execute_GeneratesFrameworkJcws ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");

			var monoAndroidItem = FindMonoAndroidDll ();
			if (monoAndroidItem is null) {
				Assert.Inconclusive ("Mono.Android.dll not found; skipping.");
				return;
			}

			var task = CreateTask (new [] { monoAndroidItem }, outputDir, javaDir);
			task.ResolvedFrameworkAssemblies = new [] { monoAndroidItem };

			Assert.IsTrue (task.Execute (), "Task should succeed.");

			var generatedJavaFiles = task.GeneratedJavaFiles.Select (i => i.ItemSpec).ToArray ();
			Assert.Contains (
				Path.Combine (javaDir, "android/runtime/JavaProxyThrowable.java"),
				generatedJavaFiles);
			Assert.Contains (
				Path.Combine (javaDir, "xamarin/android/net/ServerCertificateCustomValidator_TrustManager.java"),
				generatedJavaFiles);
			Assert.Contains (
				Path.Combine (javaDir, "xamarin/android/net/ServerCertificateCustomValidator_TrustManager_FakeSSLSession.java"),
				generatedJavaFiles);
			Assert.Contains (
				Path.Combine (javaDir, "xamarin/android/net/ServerCertificateCustomValidator_AlwaysAcceptingHostnameVerifier.java"),
				generatedJavaFiles);
			Assert.DoesNotContain (
				Path.Combine (javaDir, "android/app/Activity.java"),
				generatedJavaFiles);
		}

		[TestMethod]
		[DataRow ("v11.0")]
		[DataRow ("v10.0")]
		[DataRow ("11.0")]
		public void Execute_ParsesTargetFrameworkVersion (string tfv)
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");

			var task = CreateTask ([], outputDir, javaDir, tfv: tfv);
			Assert.IsTrue (task.Execute (), $"Task should succeed with TargetFrameworkVersion='{tfv}'.");
		}

		[TestMethod]
		public void Execute_ManifestPlaceholdersAreResolvedForRooting ()
		{
			var path = Path.Combine ("temp", TestName);
			var outputDir = Path.Combine (Root, path, "typemap");
			var javaDir = Path.Combine (Root, path, "java");
			var manifestTemplate = Path.Combine (Root, path, "AndroidManifest.xml");
			var mergedManifest = Path.Combine (Root, path, "obj", "android", "AndroidManifest.xml");
			var applicationRegistration = Path.Combine (Root, path, "src", "net", "dot", "android", "ApplicationRegistration.java");
			var warnings = new List<BuildWarningEventArgs> ();

			var monoAndroidItem = FindMonoAndroidDll ();
			if (monoAndroidItem is null) {
				Assert.Inconclusive ("Mono.Android.dll not found; skipping.");
				return;
			}

			var manifestDirectory = Path.GetDirectoryName (manifestTemplate);
			if (manifestDirectory is null) {
				Assert.Fail ("Could not determine manifest template directory.");
			}
			Directory.CreateDirectory (manifestDirectory);
			File.WriteAllText (manifestTemplate, """
				<?xml version="1.0" encoding="utf-8"?>
				<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="${applicationId}">
				  <application android:name=".Application" />
				  <instrumentation android:name=".Instrumentation" />
				</manifest>
				""");

			var task = CreateTask (new [] { monoAndroidItem }, outputDir, javaDir, warnings: warnings);
			task.ManifestTemplate = manifestTemplate;
			task.MergedAndroidManifestOutput = mergedManifest;
			task.ApplicationRegistrationOutputFile = applicationRegistration;
			task.PackageName = "android.app";
			task.AndroidApiLevel = "35";
			task.SupportedOSPlatformVersion = "24";
			task.RuntimeProviderJavaName = "mono.MonoRuntimeProvider";
			task.ManifestPlaceholders = ["applicationId=android.app"];

			Assert.IsTrue (task.Execute (), "Task should succeed.");
			Assert.IsTrue (File.Exists (applicationRegistration));

			var registrationText = File.ReadAllText (applicationRegistration);
			Assert.Contains ("mono.android.Runtime.registerNatives (android.app.Application.class);", registrationText);
			Assert.Contains ("mono.android.Runtime.registerNatives (android.app.Instrumentation.class);", registrationText);
			Assert.DoesNotContain ("android.test.InstrumentationTestRunner.class", registrationText);
			Assert.DoesNotContain ("android.test.mock.MockApplication.class", registrationText);
			Assert.IsFalse (warnings.Any (w => w.Code == "XA4250"), "Resolved placeholder-based manifest references should not log XA4250.");
		}

		GenerateTrimmableTypeMap CreateTask (ITaskItem [] assemblies, string outputDir, string javaDir,
			IList<BuildMessageEventArgs>? messages = null, IList<BuildWarningEventArgs>? warnings = null,
			IList<BuildErrorEventArgs>? errors = null, string tfv = "v11.0")
		{
			return new GenerateTrimmableTypeMap {
				BuildEngine = new MockBuildEngine (Console.Out, errors: errors, warnings: warnings, messages: messages),
				ResolvedAssemblies = assemblies,
				OutputDirectory = outputDir,
				JavaSourceOutputDirectory = javaDir,
				TargetFrameworkVersion = tfv,
				TypeMapFingerprintsFile = Path.Combine (outputDir, "typemap-fingerprints.txt"),
			};
		}

		static string CreateRegisteredPeerAssembly (string directory)
		{
			var path = Path.Combine (directory, "Fixture.dll");
			using var assembly = Mono.Cecil.AssemblyDefinition.CreateAssembly (
				new Mono.Cecil.AssemblyNameDefinition ("Fixture", new Version (1, 0)),
				"Fixture", Mono.Cecil.ModuleKind.Dll);
			var module = assembly.MainModule;
			var interop = new Mono.Cecil.AssemblyNameReference ("Java.Interop", new Version (1, 0));
			module.AssemblyReferences.Add (interop);
			var attributeType = new Mono.Cecil.TypeReference ("Java.Interop", "JniTypeSignatureAttribute", module, interop);
			var constructor = new Mono.Cecil.MethodReference (".ctor", module.TypeSystem.Void, attributeType) { HasThis = true };
			constructor.Parameters.Add (new Mono.Cecil.ParameterDefinition (module.TypeSystem.String));
			var attribute = new Mono.Cecil.CustomAttribute (constructor);
			attribute.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (module.TypeSystem.String, "com/example/Peer"));
			var peer = new Mono.Cecil.TypeDefinition ("Example", "Peer",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
			peer.CustomAttributes.Add (attribute);
			module.Types.Add (peer);
			assembly.Write (path);
			return path;
		}

		static ITaskItem? FindMonoAndroidDll ()
		{
			var repositoryRoot = Path.GetFullPath (Path.Combine (AppContext.BaseDirectory, "..", "..", ".."));
			var binDirectory = Path.Combine (repositoryRoot, "bin");
			if (!Directory.Exists (binDirectory)) {
				return null;
			}
			var path = Directory.EnumerateFiles (binDirectory, "Mono.Android.dll", SearchOption.AllDirectories)
				.FirstOrDefault (candidate =>
					candidate.Contains ($"{Path.DirectorySeparatorChar}Microsoft.Android.Ref.", StringComparison.Ordinal) &&
					candidate.Contains ($"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
			if (path is null) {
				return null;
			}
			var item = new TaskItem (path);
			item.SetMetadata ("HasMonoAndroidReference", "True");
			return item;
		}

		[TestMethod]
		public void SynthesizesSuperArgumentsForSimpleBaseConstructorChains ()
		{
			var tempDir = Path.Combine (Path.GetTempPath (), "TrimmableTypeMapSuperArgs_" + Guid.NewGuid ().ToString ("N"));
			Directory.CreateDirectory (tempDir);
			try {
				var rTxtPath = Path.Combine (tempDir, "R.txt");
				var designerPath = Path.Combine (tempDir, "_Microsoft.Android.Resource.Designer.dll");
				File.WriteAllText (rTxtPath, "int layout my_fragment 0x7f0b001c\nint attr my_style 0x7f030001\n");
				var designerTask = new GenerateResourceDesignerAssembly {
					BuildEngine = new MockBuildEngine (Console.Out),
					RTxtFile = new TaskItem (rTxtPath),
					OutputFile = new TaskItem (designerPath),
					CaseMapFile = Path.Combine (tempDir, "case_map.txt"),
					ProjectDir = tempDir,
					ResourceDirectory = Path.Combine (tempDir, "res"),
					TargetFrameworkIdentifier = ".NETCoreApp",
					TargetFrameworkVersion = "v11.0",
					Deterministic = true,
					IsApplication = true,
					AssemblyName = "TestApp",
				};
				Assert.IsTrue (designerTask.Execute ());

				var frameworkPath = Path.Combine (tempDir, "Mono.Android.dll");
				var peerLibPath = Path.Combine (tempDir, "PeerLib.dll");
				var userPath = Path.Combine (tempDir, "UserApp.dll");
				BuildConstructorSuperArgsFixtures (frameworkPath, designerPath, peerLibPath, userPath, peerLibIsMcw: false);

				var cache = new JavaPeerScanCache ();
				(List<JavaPeerInfo> Peers, Dictionary<string, string> Sources) ScanWithCache ()
				{
					using var frameworkStream = File.OpenRead (frameworkPath);
					using var frameworkPe = new System.Reflection.PortableExecutable.PEReader (frameworkStream);
					using var designerStream = File.OpenRead (designerPath);
					using var designerPe = new System.Reflection.PortableExecutable.PEReader (designerStream);
					using var peerLibStream = File.OpenRead (peerLibPath);
					using var peerLibPe = new System.Reflection.PortableExecutable.PEReader (peerLibStream);
					using var userStream = File.OpenRead (userPath);
					using var userPe = new System.Reflection.PortableExecutable.PEReader (userStream);

					using var scanner = new JavaPeerScanner (frameworkAssemblyNames: new HashSet<string> (StringComparer.OrdinalIgnoreCase) { "Mono.Android" });
					var peers = scanner.Scan ([
						new AssemblyInput ("Mono.Android", frameworkPath, frameworkPe),
						new AssemblyInput ("_Microsoft.Android.Resource.Designer", designerPath, designerPe),
						new AssemblyInput ("PeerLib", peerLibPath, peerLibPe),
						new AssemblyInput ("UserApp", userPath, userPe),
					], cache);
					return (peers, new JcwJavaSourceGenerator ().GenerateContent (peers)
						.ToDictionary (s => Path.GetFileName (s.RelativePath), s => s.Content, StringComparer.Ordinal));
				}

				var (scannedPeers, jcwSources) = ScanWithCache ();

				Assert.Contains ("super (2131427356);", jcwSources ["AppFragment.java"]);
				Assert.Contains ("super (p0);", jcwSources ["AppFragment.java"]);
				Assert.Contains ("super (2131427356);", jcwSources ["LibFragment.java"]);
				Assert.Contains ("super (p0, ((java.lang.String) null), 2130903041);", jcwSources ["StyledPeer.java"]);
				Assert.Contains ("super (p0, ((java.lang.String) null), 2130903041);", jcwSources ["ReorderedPeer.java"]);
				Assert.Contains ("super (((java.lang.Object) \"hello\"));", jcwSources ["CharSequencePeer.java"]);
				Assert.Contains ("super (((java.lang.CharSequence) p0), 1);", jcwSources ["CharSequencePeer.java"]);
				Assert.Contains ("super (((com.example.Outer$NestedPeer) null));", jcwSources ["NestedNullPeer.java"]);
				Assert.Contains ("super (((com.example.Outer$Peer_Inner) null));", jcwSources ["ComputedNestedNullPeer.java"]);
				Assert.Contains ("super (((android.app.DatePickerDialog.OnDateSetListener) null));", jcwSources ["NestedInterfaceNullPeer.java"]);
				Assert.Contains ("super (((com.example.LibOuter$Peer) null));", jcwSources ["CrossAssemblyNullPeer.java"]);
				Assert.Contains ("super (p0, p1);", jcwSources ["MiddleNoDefaultView.java"]);
				Assert.Contains ("super (p0, true);", jcwSources ["DerivedNoDefaultView.java"]);
				Assert.Contains ("public ConflictingFragment ()\n\t{\n\t\tsuper ();", jcwSources ["ConflictingFragment.java"].Replace ("\r\n", "\n"));
				Assert.IsFalse (jcwSources ["ConflictingFragment.java"].Contains ("2131427356", StringComparison.Ordinal));
				Assert.Contains ("public RegisteredSiblingFragment ()\n\t{\n\t\tsuper ();", jcwSources ["RegisteredSiblingFragment.java"].Replace ("\r\n", "\n"));
				Assert.IsFalse (jcwSources ["RegisteredSiblingFragment.java"].Contains ("2131427356", StringComparison.Ordinal));
				Assert.Contains ("public IntermediateConflictPeer ()\n\t{\n\t\tsuper ();", jcwSources ["IntermediateConflictPeer.java"].Replace ("\r\n", "\n"));
				Assert.Contains ("public IntermediateConflictPeer (java.lang.String p0)\n\t{\n\t\tsuper (p0);", jcwSources ["IntermediateConflictPeer.java"].Replace ("\r\n", "\n"));
				Assert.IsFalse (jcwSources ["IntermediateConflictPeer.java"].Contains ("2131427356", StringComparison.Ordinal));
				Assert.Contains ("public DerivedFromUnfaithfulFragment ()\n\t{\n\t\tsuper ();", jcwSources ["DerivedFromUnfaithfulFragment.java"].Replace ("\r\n", "\n"));
				Assert.IsFalse (jcwSources ["DerivedFromUnfaithfulFragment.java"].Contains ("super (7);", StringComparison.Ordinal));
				Assert.Contains ("public MutatedParamPeer (java.lang.String p0, boolean p1)\n\t{\n\t\tsuper ();", jcwSources ["MutatedParamPeer.java"].Replace ("\r\n", "\n"));
				Assert.Contains ("public MutatedParamPeer (int p0, boolean p1)\n\t{\n\t\tsuper ();", jcwSources ["MutatedParamPeer.java"].Replace ("\r\n", "\n"));
				Assert.IsFalse (jcwSources ["MutatedParamPeer.java"].Contains ("2130903041", StringComparison.Ordinal));
				Assert.Contains ("super (2131427356);", jcwSources ["DeepLeafFragment.java"]);
				Assert.Contains ("public CharSeqDerivedFromUnfaithful ()\n\t{\n\t\tsuper ();", jcwSources ["CharSeqDerivedFromUnfaithful.java"].Replace ("\r\n", "\n"));
				Assert.IsFalse (jcwSources ["CharSeqDerivedFromUnfaithful.java"].Contains ("\"x\"", StringComparison.Ordinal));
				Assert.Contains ("super (((java.lang.CharSequence) \"x\"));", jcwSources ["CharSeqDerivedFromFaithful.java"]);
				Assert.Contains ("super (p0, ((java.lang.String) null), 2130903041);", jcwSources ["DisplayClassPeer.java"]);
				Assert.Contains ("super (p0, ((java.lang.String) null), 2130903041);", jcwSources ["StructDisplayClassPeer.java"]);
				Assert.Contains ("public EscapedDisplayClassPeer (java.lang.String p0, boolean p1)\n\t{\n\t\tsuper ();", jcwSources ["EscapedDisplayClassPeer.java"].Replace ("\r\n", "\n"));
				Assert.IsFalse (jcwSources ["EscapedDisplayClassPeer.java"].Contains ("2130903041", StringComparison.Ordinal));
				Assert.Contains ("public EscapedThisCapturedFieldPeer (java.lang.String p0, boolean p1)\n\t{\n\t\tsuper ();", jcwSources ["EscapedThisCapturedFieldPeer.java"].Replace ("\r\n", "\n"));
				Assert.IsFalse (jcwSources ["EscapedThisCapturedFieldPeer.java"].Contains ("2130903041", StringComparison.Ordinal));
				Assert.Contains ("super (((p0.Widget) null));", jcwSources ["P0PackageNullPeer.java"]);
				Assert.IsEmpty (scannedPeers.Single (p => p.ManagedTypeName == "Example.P0PackageNullPeer").ConstructorDiagnostics);
				var invalidExportDiags = scannedPeers.Single (p => p.ManagedTypeName == "Example.P0PackageInvalidExportPeer").ConstructorDiagnostics;
				Assert.HasCount (3, invalidExportDiags);
				Assert.IsTrue (invalidExportDiags.All (d => d.Kind == ConstructorDiagnosticKind.InvalidSuperArgumentsString));
				Assert.Contains ("super (((com.peerlib.Widget) null));", jcwSources ["SameDisplayNameOverloadPeer.java"]);
				Assert.Contains ("super (p0, ((java.lang.String) null), 2130903041);", jcwSources ["CallvirtCapturedParamPeer.java"]);
				Assert.Contains ("public ThrowsDerivedFragment ()\n\t\tthrows java.io.IOException", jcwSources ["ThrowsDerivedFragment.java"].Replace ("\r\n", "\n"));
				Assert.Contains ("public ThrowsRewrittenSeedFragment (int p0)\n\t\tthrows java.io.IOException\n\t{\n\t\tsuper (2L);", jcwSources ["ThrowsRewrittenSeedFragment.java"].Replace ("\r\n", "\n"));
				Assert.Contains ("public ThrowsSeedDerivedFragment (long p0)\n\t\tthrows java.io.IOException", jcwSources ["ThrowsSeedDerivedFragment.java"].Replace ("\r\n", "\n"));
				Assert.Contains ("public ThrowsIdentityMiddle ()\n\t\tthrows java.io.IOException\n\t{\n\t\tsuper (1);", jcwSources ["ThrowsIdentityMiddle.java"].Replace ("\r\n", "\n"));
				Assert.Contains ("public ThrowsIdentityLeaf ()\n\t\tthrows java.io.IOException\n\t{\n\t\tsuper ();", jcwSources ["ThrowsIdentityLeaf.java"].Replace ("\r\n", "\n"));
				Assert.Contains ("public ThrowsIdentityGreatLeaf ()\n\t\tthrows java.io.IOException\n\t{\n\t\tsuper ();", jcwSources ["ThrowsIdentityGreatLeaf.java"].Replace ("\r\n", "\n"));
				foreach (var parameters in new [] { "", "java.lang.String p0", "boolean p0", "int p0" }) {
					Assert.Contains ($"public ThrowsInheritedSeedLeaf ({parameters})\n\t\tthrows java.io.IOException\n\t{{\n\t\tsuper ();", jcwSources ["ThrowsInheritedSeedLeaf.java"].Replace ("\r\n", "\n"));
				}

				// Rewriting only PeerLib with DoNotGenerateAcw=true must invalidate UserApp in JavaPeerScanCache via TryResolveType.
				WritePeerLibFixture (frameworkPath, peerLibPath, peerLibIsMcw: true);
				var (_, updatedSources) = ScanWithCache ();
				Assert.Contains ("super (((com.example.LibOuter.Peer) null));", updatedSources ["CrossAssemblyNullPeer.java"]);
			} finally {
				if (Directory.Exists (tempDir)) {
					Directory.Delete (tempDir, recursive: true);
				}
			}
		}

		static void WritePeerLibFixture (string frameworkPath, string peerLibPath, bool peerLibIsMcw)
		{
			const Mono.Cecil.MethodAttributes CtorAttrs =
				Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig |
				Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName;

			using var framework = Mono.Cecil.AssemblyDefinition.ReadAssembly (frameworkPath);
			var regType = framework.MainModule.GetType ("Android.Runtime.RegisterAttribute");
			var regCtor1 = regType.Methods.Single (m => m.IsConstructor && m.Parameters.Count == 1);
			var regCtor3 = regType.Methods.Single (m => m.IsConstructor && m.Parameters.Count == 3);
			var jlo = framework.MainModule.GetType ("Java.Lang.Object");
			var jloCtor = jlo.Methods.Single (m => m.IsConstructor && m.Parameters.Count == 0);
			var fwP0Widget = framework.MainModule.GetType ("P0.Widget");

			using var peerLib = Mono.Cecil.AssemblyDefinition.CreateAssembly (
				new Mono.Cecil.AssemblyNameDefinition ("PeerLib", new Version (1, 0)),
				"PeerLib.dll", Mono.Cecil.ModuleKind.Dll);
			var pMod = peerLib.MainModule;
			var pRegCtor1 = pMod.ImportReference (regCtor1);
			var pRegCtor3 = pMod.ImportReference (regCtor3);
			var pJlo = pMod.ImportReference (jlo);
			var pJloCtor = pMod.ImportReference (jloCtor);
			var pFwP0Widget = pMod.ImportReference (fwP0Widget);

			var libPeer = new Mono.Cecil.TypeDefinition ("PeerLib", "LibPeer",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, pJlo);
			var libAttr = new Mono.Cecil.CustomAttribute (pRegCtor1);
			libAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.String, "com/example/LibOuter$Peer"));
			if (peerLibIsMcw) {
				libAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
					new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.Boolean, true)));
			}
			libPeer.CustomAttributes.Add (libAttr);
			var libCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, pMod.TypeSystem.Void);
			libCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			libCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, pJloCtor));
			libCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			libPeer.Methods.Add (libCtor);
			pMod.Types.Add (libPeer);

			var baseWithLibPeer = new Mono.Cecil.TypeDefinition ("PeerLib", "BaseWithLibPeer",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, pJlo);
			var baseAttr = new Mono.Cecil.CustomAttribute (pRegCtor1);
			baseAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.String, "com/example/BaseWithLibPeer"));
			baseWithLibPeer.CustomAttributes.Add (baseAttr);
			var baseCtor0 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, pMod.TypeSystem.Void);
			baseCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			baseCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, pJloCtor));
			baseCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			baseWithLibPeer.Methods.Add (baseCtor0);
			var baseCtorPeer = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, pMod.TypeSystem.Void);
			baseCtorPeer.Parameters.Add (new Mono.Cecil.ParameterDefinition (libPeer));
			baseCtorPeer.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			baseCtorPeer.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, pJloCtor));
			baseCtorPeer.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			baseWithLibPeer.Methods.Add (baseCtorPeer);
			pMod.Types.Add (baseWithLibPeer);

			var peerLibP0Widget = new Mono.Cecil.TypeDefinition ("P0", "Widget",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, pJlo);
			var plwAttr = new Mono.Cecil.CustomAttribute (pRegCtor1);
			plwAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.String, "com/peerlib/Widget"));
			plwAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
				new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.Boolean, true)));
			peerLibP0Widget.CustomAttributes.Add (plwAttr);
			pMod.Types.Add (peerLibP0Widget);

			var sameNameOverloadBase = new Mono.Cecil.TypeDefinition ("PeerLib", "SameNameOverloadBase",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, pJlo);
			var snobAttr = new Mono.Cecil.CustomAttribute (pRegCtor1);
			snobAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.String, "com/peerlib/SameNameOverloadBase"));
			snobAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
				new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.Boolean, true)));
			sameNameOverloadBase.CustomAttributes.Add (snobAttr);

			void AddPeerLibRegCtor (Mono.Cecil.TypeDefinition owner, string sig, params Mono.Cecil.TypeReference [] pts)
			{
				var c = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, pMod.TypeSystem.Void);
				foreach (var pt in pts) {
					c.Parameters.Add (new Mono.Cecil.ParameterDefinition (pt));
				}
				var ca = new Mono.Cecil.CustomAttribute (pRegCtor3);
				ca.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.String, ".ctor"));
				ca.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.String, sig));
				ca.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (pMod.TypeSystem.String, ""));
				c.CustomAttributes.Add (ca);
				c.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
				owner.Methods.Add (c);
			}

			AddPeerLibRegCtor (sameNameOverloadBase, "()V");
			AddPeerLibRegCtor (sameNameOverloadBase, "(Lp0/Widget;)V", pFwP0Widget);
			AddPeerLibRegCtor (sameNameOverloadBase, "(Lcom/peerlib/Widget;)V", peerLibP0Widget);
			pMod.Types.Add (sameNameOverloadBase);

			peerLib.Write (peerLibPath);
		}

		static void BuildConstructorSuperArgsFixtures (string frameworkPath, string designerPath, string peerLibPath, string userPath, bool peerLibIsMcw)
		{
			const Mono.Cecil.MethodAttributes CtorAttrs =
				Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig |
				Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName;

			using var framework = Mono.Cecil.AssemblyDefinition.CreateAssembly (
				new Mono.Cecil.AssemblyNameDefinition ("Mono.Android", new Version (1, 0)),
				"Mono.Android.dll", Mono.Cecil.ModuleKind.Dll);
			var fwMod = framework.MainModule;

			var registerAttr = new Mono.Cecil.TypeDefinition ("Android.Runtime", "RegisterAttribute",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, fwMod.TypeSystem.Object);
			var regCtor1 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, fwMod.TypeSystem.Void);
			regCtor1.Parameters.Add (new Mono.Cecil.ParameterDefinition (fwMod.TypeSystem.String));
			regCtor1.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			registerAttr.Methods.Add (regCtor1);

			var regCtor3 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, fwMod.TypeSystem.Void);
			for (int i = 0; i < 3; i++) {
				regCtor3.Parameters.Add (new Mono.Cecil.ParameterDefinition (fwMod.TypeSystem.String));
			}
			regCtor3.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			registerAttr.Methods.Add (regCtor3);
			registerAttr.Properties.Add (new Mono.Cecil.PropertyDefinition ("DoNotGenerateAcw", Mono.Cecil.PropertyAttributes.None, fwMod.TypeSystem.Boolean));
			fwMod.Types.Add (registerAttr);

			var exportAttr = new Mono.Cecil.TypeDefinition ("Java.Interop", "ExportAttribute",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, fwMod.ImportReference (typeof (Attribute)));
			var exportCtor0 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, fwMod.TypeSystem.Void);
			exportCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			exportAttr.Methods.Add (exportCtor0);
			exportAttr.Properties.Add (new Mono.Cecil.PropertyDefinition ("SuperArgumentsString", Mono.Cecil.PropertyAttributes.None, fwMod.TypeSystem.String));
			exportAttr.Properties.Add (new Mono.Cecil.PropertyDefinition ("ThrownNames", Mono.Cecil.PropertyAttributes.None, new Mono.Cecil.ArrayType (fwMod.TypeSystem.String)));
			fwMod.Types.Add (exportAttr);

			Mono.Cecil.MethodDefinition AddRegCtor (Mono.Cecil.TypeDefinition owner, string jniSig, params Mono.Cecil.TypeReference [] paramTypes)
			{
				var ctor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, fwMod.TypeSystem.Void);
				foreach (var pt in paramTypes) {
					ctor.Parameters.Add (new Mono.Cecil.ParameterDefinition (pt));
				}
				var ca = new Mono.Cecil.CustomAttribute (regCtor3);
				ca.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, ".ctor"));
				ca.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, jniSig));
				ca.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, ""));
				ctor.CustomAttributes.Add (ca);
				ctor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
				owner.Methods.Add (ctor);
				return ctor;
			}

			var jlo = new Mono.Cecil.TypeDefinition ("Java.Lang", "Object",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, fwMod.TypeSystem.Object);
			var jloAttr = new Mono.Cecil.CustomAttribute (regCtor1);
			jloAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, "java/lang/Object"));
			jloAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
				new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.Boolean, true)));
			jlo.CustomAttributes.Add (jloAttr);
			AddRegCtor (jlo, "()V");
			fwMod.Types.Add (jlo);

			var charSeq = new Mono.Cecil.TypeDefinition ("Java.Lang", "ICharSequence",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Interface | Mono.Cecil.TypeAttributes.Abstract, null);
			var csAttr = new Mono.Cecil.CustomAttribute (regCtor1);
			csAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, "java/lang/CharSequence"));
			csAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
				new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.Boolean, true)));
			charSeq.CustomAttributes.Add (csAttr);
			fwMod.Types.Add (charSeq);

			// Registered nested interface WITHOUT DoNotGenerateAcw=true (`android/app/DatePickerDialog$OnDateSetListener`).
			var dateListener = new Mono.Cecil.TypeDefinition ("Android.App", "IOnDateSetListener",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Interface | Mono.Cecil.TypeAttributes.Abstract, null);
			var dlAttr = new Mono.Cecil.CustomAttribute (regCtor1);
			dlAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, "android/app/DatePickerDialog$OnDateSetListener"));
			dateListener.CustomAttributes.Add (dlAttr);
			fwMod.Types.Add (dateListener);

			var noDefaultView = new Mono.Cecil.TypeDefinition ("Android.Views", "NoDefaultView",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, jlo);
			var ndvAttr = new Mono.Cecil.CustomAttribute (regCtor1);
			ndvAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, "android/view/NoDefaultView"));
			ndvAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
				new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.Boolean, true)));
			noDefaultView.CustomAttributes.Add (ndvAttr);
			AddRegCtor (noDefaultView, "(Ljava/lang/String;I)V", fwMod.TypeSystem.String, fwMod.TypeSystem.Int32);
			var ndvCtor3 = AddRegCtor (noDefaultView, "(Ljava/lang/String;Ljava/lang/String;I)V",
				fwMod.TypeSystem.String, fwMod.TypeSystem.String, fwMod.TypeSystem.Int32);
			fwMod.Types.Add (noDefaultView);

			var fragmentType = new Mono.Cecil.TypeDefinition ("AndroidX.Fragment.App", "Fragment",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, jlo);
			var fragAttr = new Mono.Cecil.CustomAttribute (regCtor1);
			fragAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, "androidx/fragment/app/Fragment"));
			fragAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
				new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.Boolean, true)));
			fragmentType.CustomAttributes.Add (fragAttr);
			var fragCtor0 = AddRegCtor (fragmentType, "()V");
			var fragCtorInt = AddRegCtor (fragmentType, "(I)V", fwMod.TypeSystem.Int32);
			AddRegCtor (fragmentType, "(Ljava/lang/String;)V", fwMod.TypeSystem.String);
			var fragCtorCsInt = AddRegCtor (fragmentType, "(Ljava/lang/CharSequence;I)V", fwMod.TypeSystem.String, fwMod.TypeSystem.Int32);
			var fragCtorObj = AddRegCtor (fragmentType, "(Ljava/lang/Object;)V", fwMod.TypeSystem.Object);
			var fragCtorListener = AddRegCtor (fragmentType, "(Landroid/app/DatePickerDialog$OnDateSetListener;)V", dateListener);
			var fragCtor3 = AddRegCtor (fragmentType, "(Ljava/lang/String;Ljava/lang/String;I)V",
				fwMod.TypeSystem.String, fwMod.TypeSystem.String, fwMod.TypeSystem.Int32);
			fwMod.Types.Add (fragmentType);

			var charSeqSeedBase = new Mono.Cecil.TypeDefinition ("Example", "CharSeqSeedBase",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, fragmentType);
			var cssAttr = new Mono.Cecil.CustomAttribute (regCtor1);
			cssAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, "com/example/CharSeqSeedBase"));
			cssAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
				new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.Boolean, true)));
			charSeqSeedBase.CustomAttributes.Add (cssAttr);
			AddRegCtor (charSeqSeedBase, "()V");
			var cssCtor1 = AddRegCtor (charSeqSeedBase, "(Ljava/lang/CharSequence;)V", fwMod.TypeSystem.String);
			var cssCtor2 = AddRegCtor (charSeqSeedBase, "(Ljava/lang/CharSequence;I)V", fwMod.TypeSystem.String, fwMod.TypeSystem.Int32);
			fwMod.Types.Add (charSeqSeedBase);

			var p0Widget = new Mono.Cecil.TypeDefinition ("P0", "Widget",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, jlo);
			var p0wAttr = new Mono.Cecil.CustomAttribute (regCtor1);
			p0wAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.String, "p0/Widget"));
			p0wAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
				new Mono.Cecil.CustomAttributeArgument (fwMod.TypeSystem.Boolean, true)));
			p0Widget.CustomAttributes.Add (p0wAttr);
			fwMod.Types.Add (p0Widget);
			var fragCtorP0Widget = AddRegCtor (fragmentType, "(Lp0/Widget;)V", p0Widget);

			framework.Write (frameworkPath);
			WritePeerLibFixture (frameworkPath, peerLibPath, peerLibIsMcw);

			using var peerLibAsm = Mono.Cecil.AssemblyDefinition.ReadAssembly (peerLibPath);
			var peerLibType = peerLibAsm.MainModule.GetType ("PeerLib.LibPeer");
			var baseWithLibPeerType = peerLibAsm.MainModule.GetType ("PeerLib.BaseWithLibPeer");
			var baseWithLibPeerCtor = baseWithLibPeerType.Methods.Single (m => m.IsConstructor && m.Parameters.Count == 1);
			var sameNameOverloadBaseType = peerLibAsm.MainModule.GetType ("PeerLib.SameNameOverloadBase");
			var sameNameSecondOverloadCtor = sameNameOverloadBaseType.Methods.Single (m =>
				m.IsConstructor && m.Parameters.Count == 1 && m.Parameters [0].ParameterType is Mono.Cecil.TypeDefinition);

			using var designerAsm = Mono.Cecil.AssemblyDefinition.ReadAssembly (designerPath);
			var designerResource = designerAsm.MainModule.GetType ("_Microsoft.Android.Resource.Designer.Resource");
			var getMyFragment = designerResource.NestedTypes.Single (t => t.Name == "Layout").Methods.Single (m => m.Name == "get_my_fragment");
			var getMyStyle = designerResource.NestedTypes.Single (t => t.Name == "Attribute").Methods.Single (m => m.Name == "get_my_style");

			using var userAsm = Mono.Cecil.AssemblyDefinition.CreateAssembly (
				new Mono.Cecil.AssemblyNameDefinition ("UserApp", new Version (1, 0)),
				"UserApp.dll", Mono.Cecil.ModuleKind.Dll);
			var uMod = userAsm.MainModule;
			var uRegCtor1 = uMod.ImportReference (regCtor1);
			var uRegCtor3 = uMod.ImportReference (regCtor3);
			var uExportCtor0 = uMod.ImportReference (exportCtor0);
			var uFrag = uMod.ImportReference (fragmentType);
			var uFragCtor0 = uMod.ImportReference (fragCtor0);
			var uFragCtorInt = uMod.ImportReference (fragCtorInt);
			var uFragCtorObj = uMod.ImportReference (fragCtorObj);
			var uFragCtorListener = uMod.ImportReference (fragCtorListener);
			var uFragCtorCsInt = uMod.ImportReference (fragCtorCsInt);
			var uFragCtor3 = uMod.ImportReference (fragCtor3);
			var uCharSeqSeedBase = uMod.ImportReference (charSeqSeedBase);
			var uCssCtor1 = uMod.ImportReference (cssCtor1);
			var uCssCtor2 = uMod.ImportReference (cssCtor2);
			var uFragCtorP0Widget = uMod.ImportReference (fragCtorP0Widget);
			var uNoDefaultView = uMod.ImportReference (noDefaultView);
			var uNdvCtor3 = uMod.ImportReference (ndvCtor3);
			var uBaseWithLibPeer = uMod.ImportReference (baseWithLibPeerType);
			var uBaseWithLibPeerCtor = uMod.ImportReference (baseWithLibPeerCtor);
			var uGetMyFragment = uMod.ImportReference (getMyFragment);
			var uGetMyStyle = uMod.ImportReference (getMyStyle);

			Mono.Cecil.TypeDefinition AddPeerType (string name, Mono.Cecil.TypeReference? baseType = null)
			{
				var td = new Mono.Cecil.TypeDefinition ("Example", name,
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, baseType ?? uFrag);
				var ca = new Mono.Cecil.CustomAttribute (uRegCtor1);
				ca.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, $"com/example/{name}"));
				td.CustomAttributes.Add (ca);
				uMod.Types.Add (td);
				return td;
			}

			var appFragment = AddPeerType ("AppFragment");
			var appFragCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			appFragCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			appFragCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4, 0x7f0b001c));
			appFragCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorInt));
			appFragCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			appFragment.Methods.Add (appFragCtor);

			// Sibling `: this()` constructor must not block synthesis on `AppFragment()`.
			var appFragSelfCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			appFragSelfCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			appFragSelfCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			appFragSelfCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, appFragCtor));
			appFragSelfCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			appFragment.Methods.Add (appFragSelfCtor);

			// A mismatched JNI signature rewrites the inherited int seed and retains the target's throws clause.
			var throwsSeedBase = AddPeerType ("ThrowsSeedBaseFragment");
			throwsSeedBase.CustomAttributes.Single ().Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("DoNotGenerateAcw",
				new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.Boolean, true)));
			var throwsSeedCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			throwsSeedCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
			var throwsSeedRegAttr = new Mono.Cecil.CustomAttribute (uRegCtor3);
			throwsSeedRegAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, ".ctor"));
			throwsSeedRegAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "(I)V"));
			throwsSeedRegAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, ""));
			throwsSeedCtor.CustomAttributes.Add (throwsSeedRegAttr);
			throwsSeedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			throwsSeedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			throwsSeedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorInt));
			throwsSeedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			throwsSeedBase.Methods.Add (throwsSeedCtor);

			var throwsBaseFragment = new Mono.Cecil.TypeDefinition ("Example", "ThrowsBaseFragment",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, throwsSeedBase);
			var throwsBaseAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			throwsBaseAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/ThrowsBaseFragment"));
			throwsBaseFragment.CustomAttributes.Add (throwsBaseAttr);
			var throwsBaseCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			throwsBaseCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int64));
			var throwsAttr = new Mono.Cecil.CustomAttribute (uExportCtor0);
			throwsAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("SuperArgumentsString",
				new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "0")));
			throwsAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("ThrownNames",
				new Mono.Cecil.CustomAttributeArgument (new Mono.Cecil.ArrayType (uMod.TypeSystem.String), new Mono.Cecil.CustomAttributeArgument [] {
					new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "java/io/IOException"),
				})));
			throwsBaseCtor.CustomAttributes.Add (throwsAttr);
			throwsBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			throwsBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4_0));
			throwsBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, throwsSeedCtor));
			throwsBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			throwsBaseFragment.Methods.Add (throwsBaseCtor);
			uMod.Types.Add (throwsBaseFragment);

			var throwsDerivedFragment = new Mono.Cecil.TypeDefinition ("Example", "ThrowsDerivedFragment",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, throwsBaseFragment);
			var throwsDerivedAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			throwsDerivedAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/ThrowsDerivedFragment"));
			throwsDerivedFragment.CustomAttributes.Add (throwsDerivedAttr);
			var throwsDerivedCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			throwsDerivedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			throwsDerivedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I8, 1L));
			throwsDerivedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, throwsBaseCtor));
			throwsDerivedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			throwsDerivedFragment.Methods.Add (throwsDerivedCtor);
			uMod.Types.Add (throwsDerivedFragment);

			var throwsRewrittenSeed = new Mono.Cecil.TypeDefinition ("Example", "ThrowsRewrittenSeedFragment",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, throwsBaseFragment);
			var throwsRewrittenSeedAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			throwsRewrittenSeedAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/ThrowsRewrittenSeedFragment"));
			throwsRewrittenSeed.CustomAttributes.Add (throwsRewrittenSeedAttr);
			var throwsRewrittenSeedCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			throwsRewrittenSeedCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int32));
			throwsRewrittenSeedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			throwsRewrittenSeedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I8, 2L));
			throwsRewrittenSeedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, throwsBaseCtor));
			throwsRewrittenSeedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			throwsRewrittenSeed.Methods.Add (throwsRewrittenSeedCtor);
			uMod.Types.Add (throwsRewrittenSeed);

			var throwsSeedDerived = new Mono.Cecil.TypeDefinition ("Example", "ThrowsSeedDerivedFragment",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, throwsBaseFragment);
			var throwsSeedAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			throwsSeedAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/ThrowsSeedDerivedFragment"));
			throwsSeedDerived.CustomAttributes.Add (throwsSeedAttr);
			uMod.Types.Add (throwsSeedDerived);

			var throwsIdentityBase = AddPeerType ("ThrowsIdentityBase");
			var throwsIdentityBaseCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			throwsIdentityBaseCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int32));
			var throwsIdentityAttr = new Mono.Cecil.CustomAttribute (uExportCtor0);
			throwsIdentityAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("SuperArgumentsString",
				new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "")));
			throwsIdentityAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("ThrownNames",
				new Mono.Cecil.CustomAttributeArgument (new Mono.Cecil.ArrayType (uMod.TypeSystem.String), new Mono.Cecil.CustomAttributeArgument [] {
					new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "java/io/IOException"),
				})));
			throwsIdentityBaseCtor.CustomAttributes.Add (throwsIdentityAttr);
			throwsIdentityBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			throwsIdentityBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			throwsIdentityBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			throwsIdentityBase.Methods.Add (throwsIdentityBaseCtor);

			var throwsIdentityMiddle = new Mono.Cecil.TypeDefinition ("Example", "ThrowsIdentityMiddle",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, throwsIdentityBase);
			var throwsIdentityMiddleAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			throwsIdentityMiddleAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/ThrowsIdentityMiddle"));
			throwsIdentityMiddle.CustomAttributes.Add (throwsIdentityMiddleAttr);
			var throwsIdentityMiddleCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			throwsIdentityMiddleCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			throwsIdentityMiddleCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4_1));
			throwsIdentityMiddleCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, throwsIdentityBaseCtor));
			throwsIdentityMiddleCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			throwsIdentityMiddle.Methods.Add (throwsIdentityMiddleCtor);
			uMod.Types.Add (throwsIdentityMiddle);

			var throwsIdentityLeaf = new Mono.Cecil.TypeDefinition ("Example", "ThrowsIdentityLeaf",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, throwsIdentityMiddle);
			var throwsIdentityLeafAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			throwsIdentityLeafAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/ThrowsIdentityLeaf"));
			throwsIdentityLeaf.CustomAttributes.Add (throwsIdentityLeafAttr);
			var throwsIdentityLeafCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			throwsIdentityLeafCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			throwsIdentityLeafCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, throwsIdentityMiddleCtor));
			throwsIdentityLeafCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			throwsIdentityLeaf.Methods.Add (throwsIdentityLeafCtor);
			uMod.Types.Add (throwsIdentityLeaf);

			Mono.Cecil.MethodDefinition AddCtorCallingBase (Mono.Cecil.TypeDefinition owner, Mono.Cecil.MethodAttributes attributes, Mono.Cecil.MethodReference baseCtor, params Mono.Cecil.TypeReference [] parameterTypes)
			{
				var ctor = new Mono.Cecil.MethodDefinition (".ctor", attributes, uMod.TypeSystem.Void);
				foreach (var parameterType in parameterTypes) {
					ctor.Parameters.Add (new Mono.Cecil.ParameterDefinition (parameterType));
				}
				ctor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
				ctor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, baseCtor));
				ctor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
				owner.Methods.Add (ctor);
				return ctor;
			}

			// Identity forwarding one level below ThrowsIdentityLeaf keeps the inherited throws clause.
			AddCtorCallingBase (AddPeerType ("ThrowsIdentityGreatLeaf", throwsIdentityLeaf), CtorAttrs, throwsIdentityLeafCtor);

			// This leaf has no identity constructor. Its inherited ()V wrapper, a synthesized constructor, a super ()
			// fallback (internal constructors are not synthesized) and an [Export] constructor all call the throwing ThrowsIdentityMiddle ().
			const Mono.Cecil.MethodAttributes InternalCtorAttrs =
				Mono.Cecil.MethodAttributes.Assembly | Mono.Cecil.MethodAttributes.HideBySig |
				Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName;
			var throwsInheritedSeedLeaf = AddPeerType ("ThrowsInheritedSeedLeaf", throwsIdentityMiddle);
			AddCtorCallingBase (throwsInheritedSeedLeaf, CtorAttrs, throwsIdentityMiddleCtor, uMod.TypeSystem.String);
			AddCtorCallingBase (throwsInheritedSeedLeaf, InternalCtorAttrs, throwsIdentityMiddleCtor, uMod.TypeSystem.Boolean);
			var throwsExportLeafCtor = AddCtorCallingBase (throwsInheritedSeedLeaf, CtorAttrs, throwsIdentityMiddleCtor, uMod.TypeSystem.Int32);
			var throwsExportLeafAttr = new Mono.Cecil.CustomAttribute (uExportCtor0);
			throwsExportLeafAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("SuperArgumentsString",
				new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "")));
			throwsExportLeafCtor.CustomAttributes.Add (throwsExportLeafAttr);

			var libFragCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			libFragCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			libFragCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uGetMyFragment));
			libFragCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorInt));
			libFragCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			AddPeerType ("LibFragment").Methods.Add (libFragCtor);

			// Captured C# 12 primary-constructor parameter (`ldarg.0; ldarg.1; stfld <p>P` then `ldarg.0; ldarg.0; ldfld <p>P`).
			var styledPeer = AddPeerType ("StyledPeer");
			var capturedField = new Mono.Cecil.FieldDefinition ("<p>P", Mono.Cecil.FieldAttributes.Private, uMod.TypeSystem.String);
			styledPeer.Fields.Add (capturedField);
			var styledCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			styledCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stfld, capturedField));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldfld, capturedField));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uGetMyStyle));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor3));
			styledCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			styledPeer.Methods.Add (styledCtor);

			// Reordered named arguments spilling to local (`ldarg.0; call get_my_style; stloc.0; ldarg.1; ldnull; ldloc.0; call uFragCtor3`).
			var reorderedCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			reorderedCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			reorderedCtor.Body.InitLocals = true;
			reorderedCtor.Body.Variables.Add (new Mono.Cecil.Cil.VariableDefinition (uMod.TypeSystem.Int32));
			reorderedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			reorderedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uGetMyStyle));
			reorderedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stloc_0));
			reorderedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			reorderedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			reorderedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldloc_0));
			reorderedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor3));
			reorderedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			AddPeerType ("ReorderedPeer").Methods.Add (reorderedCtor);

			// String literal and String parameter forwarded to `Object`/`CharSequence` overloads when `(String)` also exists on Fragment.
			var csPeer = AddPeerType ("CharSequencePeer");
			var csLitCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			csLitCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			csLitCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldstr, "hello"));
			csLitCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorObj));
			csLitCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			csPeer.Methods.Add (csLitCtor);

			var csParamCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			csParamCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			csParamCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			csParamCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			csParamCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4_1));
			csParamCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorCsInt));
			csParamCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			csPeer.Methods.Add (csParamCtor);

			// Generated nested peer (`com/example/Outer$NestedPeer`) preserves `$` in null cast.
			var nestedPeer = AddPeerType ("Outer$NestedPeer");
			var nestedBaseCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			nestedBaseCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (nestedPeer));
			nestedBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			nestedBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			nestedBaseCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			var nestedBase = AddPeerType ("NestedBase");
			nestedBase.Methods.Add (nestedBaseCtor);

			var nestedNullPeer = new Mono.Cecil.TypeDefinition ("Example", "NestedNullPeer",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, nestedBase);
			var nnpAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			nnpAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/NestedNullPeer"));
			nestedNullPeer.CustomAttributes.Add (nnpAttr);
			var nnpCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			nnpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			nnpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			nnpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, nestedBaseCtor));
			nnpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			nestedNullPeer.Methods.Add (nnpCtor);
			uMod.Types.Add (nestedNullPeer);

			// Intermediate managed ACW base without `()V` (`BaseNoDefaultView(string, bool)` -> `MiddleNoDefaultView(string, bool)` -> `DerivedNoDefaultView(string, int)`).
			var baseNoDefaultView = new Mono.Cecil.TypeDefinition ("Example", "BaseNoDefaultView",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, uNoDefaultView);
			var bndAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			bndAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/BaseNoDefaultView"));
			baseNoDefaultView.CustomAttributes.Add (bndAttr);
			var bndCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			bndCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			bndCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
			bndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			bndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			bndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			bndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4, 123));
			bndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uNdvCtor3));
			bndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			baseNoDefaultView.Methods.Add (bndCtor);
			uMod.Types.Add (baseNoDefaultView);

			var middleNoDefaultView = new Mono.Cecil.TypeDefinition ("Example", "MiddleNoDefaultView",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, baseNoDefaultView);
			var mndAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			mndAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/MiddleNoDefaultView"));
			middleNoDefaultView.CustomAttributes.Add (mndAttr);
			var mndCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			mndCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			mndCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
			mndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			mndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			mndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_2));
			mndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, bndCtor));
			mndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			middleNoDefaultView.Methods.Add (mndCtor);
			uMod.Types.Add (middleNoDefaultView);

			var derivedNoDefaultView = new Mono.Cecil.TypeDefinition ("Example", "DerivedNoDefaultView",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, middleNoDefaultView);
			var dndAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			dndAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/DerivedNoDefaultView"));
			derivedNoDefaultView.CustomAttributes.Add (dndAttr);
			var dndCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			dndCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			dndCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int32));
			dndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			dndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			dndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4_1));
			dndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, mndCtor));
			dndCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			derivedNoDefaultView.Methods.Add (dndCtor);
			uMod.Types.Add (derivedNoDefaultView);

			// Computed nested peer (`Outer` registered as `com/example/Outer$Peer`, `Inner` unannotated -> `com/example/Outer$Peer_Inner`).
			var outerPeer = AddPeerType ("Outer$Peer");
			var computedInner = new Mono.Cecil.TypeDefinition ("", "Inner",
				Mono.Cecil.TypeAttributes.NestedPublic | Mono.Cecil.TypeAttributes.Class, uFrag);
			var ciCtor0 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			ciCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			ciCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			ciCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			computedInner.Methods.Add (ciCtor0);
			outerPeer.NestedTypes.Add (computedInner);

			var computedNestedBase = AddPeerType ("ComputedNestedBase");
			var cnbCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			cnbCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (computedInner));
			cnbCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			cnbCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			cnbCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			computedNestedBase.Methods.Add (cnbCtor);

			var computedNestedNullPeer = new Mono.Cecil.TypeDefinition ("Example", "ComputedNestedNullPeer",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, computedNestedBase);
			var cnnAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			cnnAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/ComputedNestedNullPeer"));
			computedNestedNullPeer.CustomAttributes.Add (cnnAttr);
			var cnnCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			cnnCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			cnnCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			cnnCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, cnbCtor));
			cnnCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			computedNestedNullPeer.Methods.Add (cnnCtor);
			uMod.Types.Add (computedNestedNullPeer);

			// Registered nested interface (`android/app/DatePickerDialog$OnDateSetListener`) uses Java nested source name `.OnDateSetListener`.
			var ifaceNullCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			ifaceNullCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			ifaceNullCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			ifaceNullCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorListener));
			ifaceNullCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			AddPeerType ("NestedInterfaceNullPeer").Methods.Add (ifaceNullCtor);

			// Cross-assembly peer reference (`PeerLib.LibPeer`) invalidates `UserApp` in `JavaPeerScanCache` via `TryResolveType`.
			var crossNullPeer = new Mono.Cecil.TypeDefinition ("Example", "CrossAssemblyNullPeer",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, uBaseWithLibPeer);
			var crossAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			crossAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/CrossAssemblyNullPeer"));
			crossNullPeer.CustomAttributes.Add (crossAttr);
			var crossCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			crossCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			crossCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			crossCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uBaseWithLibPeerCtor));
			crossCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			crossNullPeer.Methods.Add (crossCtor);
			uMod.Types.Add (crossNullPeer);

			// Registered sibling constructor calling `base()` protects `()V` wrapper from being rewritten.
			var regSiblingFrag = AddPeerType ("RegisteredSiblingFragment");
			var rsCtor0 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			rsCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			rsCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4, 0x7f0b001c));
			rsCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorInt));
			rsCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			regSiblingFrag.Methods.Add (rsCtor0);

			var rsCtorReg = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			rsCtorReg.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			var rsRegAttr = new Mono.Cecil.CustomAttribute (uRegCtor3);
			rsRegAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, ".ctor"));
			rsRegAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "(Ljava/lang/String;)V"));
			rsRegAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, ""));
			rsCtorReg.CustomAttributes.Add (rsRegAttr);
			rsCtorReg.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			rsCtorReg.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			rsCtorReg.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			regSiblingFrag.Methods.Add (rsCtorReg);

			// Intermediate ACW constructor reaching bound `()V` protects `()V` wrapper from being rewritten.
			var interBase = AddPeerType ("IntermediateBase");
			var ibCtorInt = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			ibCtorInt.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int32));
			ibCtorInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			ibCtorInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			ibCtorInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorInt));
			ibCtorInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			interBase.Methods.Add (ibCtorInt);

			const Mono.Cecil.MethodAttributes ProtectedCtorAttrs =
				Mono.Cecil.MethodAttributes.Family | Mono.Cecil.MethodAttributes.HideBySig |
				Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName;
			var ibCtorStr = new Mono.Cecil.MethodDefinition (".ctor", ProtectedCtorAttrs, uMod.TypeSystem.Void);
			ibCtorStr.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			ibCtorStr.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			ibCtorStr.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			ibCtorStr.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			interBase.Methods.Add (ibCtorStr);

			var interConflict = new Mono.Cecil.TypeDefinition ("Example", "IntermediateConflictPeer",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, interBase);
			var icAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			icAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/IntermediateConflictPeer"));
			interConflict.CustomAttributes.Add (icAttr);
			var icCtor0 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			icCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			icCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4, 0x7f0b001c));
			icCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, ibCtorInt));
			icCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			interConflict.Methods.Add (icCtor0);

			var icCtorStr = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			icCtorStr.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			icCtorStr.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			icCtorStr.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			icCtorStr.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, ibCtorStr));
			icCtorStr.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			interConflict.Methods.Add (icCtorStr);
			uMod.Types.Add (interConflict);

			// Unfaithful intermediate ACW constructor (`UnfaithfulBaseFragment(int) : Fragment(42)`) must not be synthesized through.
			var unfaithfulBase = AddPeerType ("UnfaithfulBaseFragment");
			var ubCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			ubCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int32));
			ubCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			ubCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4_S, (sbyte) 42));
			ubCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorInt));
			ubCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			unfaithfulBase.Methods.Add (ubCtor);

			var derivedUnfaithful = new Mono.Cecil.TypeDefinition ("Example", "DerivedFromUnfaithfulFragment",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, unfaithfulBase);
			var duAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			duAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/DerivedFromUnfaithfulFragment"));
			derivedUnfaithful.CustomAttributes.Add (duAttr);
			var duCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			duCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			duCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4_7));
			duCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, ubCtor));
			duCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			derivedUnfaithful.Methods.Add (duCtor);
			uMod.Types.Add (derivedUnfaithful);

			// Parameters mutated via `starg.s` or escaped via `ldarga.s` before `: base(...)` must not forward original `p0`.
			var mutatedPeer = AddPeerType ("MutatedParamPeer");
			var mutatedCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			var mutatedParam = new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String);
			mutatedCtor.Parameters.Add (mutatedParam);
			mutatedCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
			mutatedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldstr, "replaced"));
			mutatedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Starg_S, mutatedParam));
			mutatedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			mutatedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			mutatedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			mutatedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uGetMyStyle));
			mutatedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor3));
			mutatedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			mutatedPeer.Methods.Add (mutatedCtor);

			var escapedCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			var escapedParam = new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int32);
			escapedCtor.Parameters.Add (escapedParam);
			escapedCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
			escapedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarga_S, escapedParam));
			escapedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Pop));
			escapedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			escapedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			escapedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorInt));
			escapedCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			mutatedPeer.Methods.Add (escapedCtor);

			// 10-level multi-overload intermediate ACW chain forwarding `(int)` and `(string, int)` works in linear time via memoization.
			Mono.Cecil.TypeReference currentDeepBase = uFrag;
			Mono.Cecil.MethodReference currentDeepIntCtor = uFragCtorInt;
			Mono.Cecil.MethodReference currentDeepCsIntCtor = uFragCtorCsInt;
			for (int level = 1; level <= 10; level++) {
				var deepType = new Mono.Cecil.TypeDefinition ("Example", $"DeepBase{level}",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, currentDeepBase);
				var deepAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
				deepAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, $"com/example/DeepBase{level}"));
				deepType.CustomAttributes.Add (deepAttr);

				var deepCtorInt = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
				deepCtorInt.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int32));
				deepCtorInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
				deepCtorInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
				deepCtorInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, currentDeepIntCtor));
				deepCtorInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
				deepType.Methods.Add (deepCtorInt);

				var deepCtorCsInt = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
				deepCtorCsInt.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
				deepCtorCsInt.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int32));
				deepCtorCsInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
				deepCtorCsInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
				deepCtorCsInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_2));
				deepCtorCsInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, currentDeepCsIntCtor));
				deepCtorCsInt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
				deepType.Methods.Add (deepCtorCsInt);

				var deepCtorAlt = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
				deepCtorAlt.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Int32));
				deepCtorAlt.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
				deepCtorAlt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
				deepCtorAlt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
				deepCtorAlt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, currentDeepIntCtor));
				deepCtorAlt.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
				deepType.Methods.Add (deepCtorAlt);

				uMod.Types.Add (deepType);
				currentDeepBase = deepType;
				currentDeepIntCtor = deepCtorInt;
				currentDeepCsIntCtor = deepCtorCsInt;
			}

			var deepLeaf = new Mono.Cecil.TypeDefinition ("Example", "DeepLeafFragment",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, currentDeepBase);
			var deepLeafAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			deepLeafAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/DeepLeafFragment"));
			deepLeaf.CustomAttributes.Add (deepLeafAttr);
			var deepLeafCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			deepLeafCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			deepLeafCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4, 0x7f0b001c));
			deepLeafCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, currentDeepIntCtor));
			deepLeafCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			deepLeaf.Methods.Add (deepLeafCtor);
			uMod.Types.Add (deepLeaf);

			// Seeded C# `(string)` registered as `(Ljava/lang/CharSequence;)V`: non-identity `M(string) : base(s, 1)` is unfaithful, while identity `M(string) : base(s)` emits CharSequence cast.
			var csUnfaithfulMid = new Mono.Cecil.TypeDefinition ("Example", "CharSeqUnfaithfulMiddle",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, uCharSeqSeedBase);
			var csumAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			csumAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/CharSeqUnfaithfulMiddle"));
			csUnfaithfulMid.CustomAttributes.Add (csumAttr);
			var csumCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			csumCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			csumCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			csumCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			csumCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4_1));
			csumCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uCssCtor2));
			csumCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			csUnfaithfulMid.Methods.Add (csumCtor);
			uMod.Types.Add (csUnfaithfulMid);

			var csDerivedUnfaithful = new Mono.Cecil.TypeDefinition ("Example", "CharSeqDerivedFromUnfaithful",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, csUnfaithfulMid);
			var csduAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			csduAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/CharSeqDerivedFromUnfaithful"));
			csDerivedUnfaithful.CustomAttributes.Add (csduAttr);
			var csduCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			csduCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			csduCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldstr, "x"));
			csduCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, csumCtor));
			csduCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			csDerivedUnfaithful.Methods.Add (csduCtor);
			uMod.Types.Add (csDerivedUnfaithful);

			var csFaithfulMid = new Mono.Cecil.TypeDefinition ("Example", "CharSeqFaithfulMiddle",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, uCharSeqSeedBase);
			var csfmAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			csfmAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/CharSeqFaithfulMiddle"));
			csFaithfulMid.CustomAttributes.Add (csfmAttr);
			var csfmCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			csfmCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			csfmCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			csfmCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			csfmCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uCssCtor1));
			csfmCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			csFaithfulMid.Methods.Add (csfmCtor);
			uMod.Types.Add (csFaithfulMid);

			var csDerivedFaithful = new Mono.Cecil.TypeDefinition ("Example", "CharSeqDerivedFromFaithful",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, csFaithfulMid);
			var csdfAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			csdfAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/CharSeqDerivedFromFaithful"));
			csDerivedFaithful.CustomAttributes.Add (csdfAttr);
			var csdfCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			csdfCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			csdfCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldstr, "x"));
			csdfCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, csfmCtor));
			csdfCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			csDerivedFaithful.Methods.Add (csdfCtor);
			uMod.Types.Add (csDerivedFaithful);

			// Display-class closure capture (`newobj <>c__DisplayClass0_0; stloc.0; ldloc.0; ldarg.1; stfld p; ldarg.0; ldloc.0; ldfld p`) forwards `p0`.
			var displayPeer = AddPeerType ("DisplayClassPeer");
			var displayNested = new Mono.Cecil.TypeDefinition ("", "<>c__DisplayClass0_0",
				Mono.Cecil.TypeAttributes.NestedPrivate | Mono.Cecil.TypeAttributes.Sealed | Mono.Cecil.TypeAttributes.BeforeFieldInit,
				uMod.TypeSystem.Object);
			var displayCtor0 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			displayCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			displayNested.Methods.Add (displayCtor0);
			var displayField = new Mono.Cecil.FieldDefinition ("p", Mono.Cecil.FieldAttributes.Public, uMod.TypeSystem.String);
			displayNested.Fields.Add (displayField);
			displayPeer.NestedTypes.Add (displayNested);

			var dpCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			dpCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			dpCtor.Body.InitLocals = true;
			dpCtor.Body.Variables.Add (new Mono.Cecil.Cil.VariableDefinition (displayNested));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Newobj, displayCtor0));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stloc_0));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldloc_0));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stfld, displayField));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldloc_0));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldfld, displayField));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uGetMyStyle));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor3));
			dpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			displayPeer.Methods.Add (dpCtor);

			// Struct display-class closure capture (`ldloca.s 0; ldarg.1; stfld p; ldarg.0; ldloc.0; ldfld p`) forwards `p0`.
			var structDisplayPeer = AddPeerType ("StructDisplayClassPeer");
			var structDisplayNested = new Mono.Cecil.TypeDefinition ("", "<>c__DisplayClass0_0",
				Mono.Cecil.TypeAttributes.NestedPrivate | Mono.Cecil.TypeAttributes.Sealed | Mono.Cecil.TypeAttributes.SequentialLayout,
				uMod.ImportReference (typeof (ValueType)));
			var structDisplayField = new Mono.Cecil.FieldDefinition ("p", Mono.Cecil.FieldAttributes.Public, uMod.TypeSystem.String);
			structDisplayNested.Fields.Add (structDisplayField);
			structDisplayPeer.NestedTypes.Add (structDisplayNested);

			var sdpCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			sdpCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			sdpCtor.Body.InitLocals = true;
			var sdpLoc = new Mono.Cecil.Cil.VariableDefinition (structDisplayNested);
			sdpCtor.Body.Variables.Add (sdpLoc);
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldloca_S, sdpLoc));
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stfld, structDisplayField));
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldloc_0));
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldfld, structDisplayField));
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uGetMyStyle));
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor3));
			sdpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			structDisplayPeer.Methods.Add (sdpCtor);

			// Display-class local escaping before `base(...)` invalidates its field mapping.
			var escapedDisplayPeer = AddPeerType ("EscapedDisplayClassPeer");
			var escapedDisplayNested = new Mono.Cecil.TypeDefinition ("", "<>c__DisplayClass0_0",
				Mono.Cecil.TypeAttributes.NestedPrivate | Mono.Cecil.TypeAttributes.Sealed | Mono.Cecil.TypeAttributes.BeforeFieldInit,
				uMod.TypeSystem.Object);
			var escapedDisplayCtor0 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			escapedDisplayCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			escapedDisplayNested.Methods.Add (escapedDisplayCtor0);
			var escapedDisplayField = new Mono.Cecil.FieldDefinition ("p", Mono.Cecil.FieldAttributes.Public, uMod.TypeSystem.String);
			escapedDisplayNested.Fields.Add (escapedDisplayField);
			escapedDisplayPeer.NestedTypes.Add (escapedDisplayNested);

			var edpCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			edpCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			edpCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
			edpCtor.Body.InitLocals = true;
			edpCtor.Body.Variables.Add (new Mono.Cecil.Cil.VariableDefinition (escapedDisplayNested));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Newobj, escapedDisplayCtor0));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stloc_0));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldloc_0));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stfld, escapedDisplayField));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldloc_0));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Pop));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldloc_0));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldfld, escapedDisplayField));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uGetMyStyle));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor3));
			edpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			escapedDisplayPeer.Methods.Add (edpCtor);

			// `this` escaping after `<p>P` capture before `base(...)` invalidates `capturedParamFields`.
			var escapedThisPeer = AddPeerType ("EscapedThisCapturedFieldPeer");
			var escapedThisField = new Mono.Cecil.FieldDefinition ("<p>P", Mono.Cecil.FieldAttributes.Private, uMod.TypeSystem.String);
			escapedThisPeer.Fields.Add (escapedThisField);
			var etpCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			etpCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			etpCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stfld, escapedThisField));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Pop));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Pop));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldfld, escapedThisField));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uGetMyStyle));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor3));
			etpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			escapedThisPeer.Methods.Add (etpCtor);

			var conflictFrag = AddPeerType ("ConflictingFragment");
			var conflictCtor0 = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			conflictCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			conflictCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldc_I4, 0x7f0b001c));
			conflictCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorInt));
			conflictCtor0.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			conflictFrag.Methods.Add (conflictCtor0);

			var conflictCtorBool = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			conflictCtorBool.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
			conflictCtorBool.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			conflictCtorBool.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			conflictCtorBool.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			conflictFrag.Methods.Add (conflictCtorBool);

			// Bound parameter type in package `p0` (`p0/Widget`) produces `((p0.Widget) null)` without tripping `p0` parameter validation.
			var p0NullPeer = AddPeerType ("P0PackageNullPeer");
			var p0NullCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			p0NullCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			p0NullCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			p0NullCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtorP0Widget));
			p0NullCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			p0NullPeer.Methods.Add (p0NullCtor);

			var p0InvalidExportPeer = AddPeerType ("P0PackageInvalidExportPeer");
			var invalidCastOperandCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			invalidCastOperandCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.ImportReference (p0Widget)));
			var invalidCastAttr = new Mono.Cecil.CustomAttribute (uExportCtor0);
			invalidCastAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("SuperArgumentsString",
				new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "((p0.Widget) p1)")));
			invalidCastOperandCtor.CustomAttributes.Add (invalidCastAttr);
			invalidCastOperandCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			invalidCastOperandCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			invalidCastOperandCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			p0InvalidExportPeer.Methods.Add (invalidCastOperandCtor);

			var invalidMethodCallCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			var invalidCallAttr = new Mono.Cecil.CustomAttribute (uExportCtor0);
			invalidCallAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("SuperArgumentsString",
				new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "(p1.hashCode())")));
			invalidMethodCallCtor.CustomAttributes.Add (invalidCallAttr);
			invalidMethodCallCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			invalidMethodCallCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			invalidMethodCallCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			p0InvalidExportPeer.Methods.Add (invalidMethodCallCtor);

			var invalidNotEqualsCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			invalidNotEqualsCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.Boolean));
			var invalidNeAttr = new Mono.Cecil.CustomAttribute (uExportCtor0);
			invalidNeAttr.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("SuperArgumentsString",
				new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "(p1) != null ? 1 : 0")));
			invalidNotEqualsCtor.CustomAttributes.Add (invalidNeAttr);
			invalidNotEqualsCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			invalidNotEqualsCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor0));
			invalidNotEqualsCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			p0InvalidExportPeer.Methods.Add (invalidNotEqualsCtor);

			var sameDisplayNamePeer = new Mono.Cecil.TypeDefinition ("Example", "SameDisplayNameOverloadPeer",
				Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, uMod.ImportReference (sameNameOverloadBaseType));
			var sdnpAttr = new Mono.Cecil.CustomAttribute (uRegCtor1);
			sdnpAttr.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (uMod.TypeSystem.String, "com/example/SameDisplayNameOverloadPeer"));
			sameDisplayNamePeer.CustomAttributes.Add (sdnpAttr);
			var sdnpCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			sdnpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			sdnpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			sdnpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uMod.ImportReference (sameNameSecondOverloadCtor)));
			sdnpCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			sameDisplayNamePeer.Methods.Add (sdnpCtor);
			uMod.Types.Add (sameDisplayNamePeer);

			// Field initializer invoking `callvirt` on a captured `<p>P` parameter (`string? name = c.PackageName;`) preserves `<p>P` mapping.
			var callvirtPeer = AddPeerType ("CallvirtCapturedParamPeer");
			var cvCapturedField = new Mono.Cecil.FieldDefinition ("<p>P", Mono.Cecil.FieldAttributes.Private, uMod.TypeSystem.String);
			var cvLenField = new Mono.Cecil.FieldDefinition ("nameLen", Mono.Cecil.FieldAttributes.Private, uMod.TypeSystem.Int32);
			callvirtPeer.Fields.Add (cvCapturedField);
			callvirtPeer.Fields.Add (cvLenField);
			var getHashCodeMethod = typeof (object).GetMethod (nameof (object.GetHashCode), Type.EmptyTypes);
			Assert.IsNotNull (getHashCodeMethod);
			var uObjectGetHashCode = uMod.ImportReference (getHashCodeMethod);
			var cvCtor = new Mono.Cecil.MethodDefinition (".ctor", CtorAttrs, uMod.TypeSystem.Void);
			cvCtor.Parameters.Add (new Mono.Cecil.ParameterDefinition (uMod.TypeSystem.String));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_1));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stfld, cvCapturedField));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldfld, cvCapturedField));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Callvirt, uObjectGetHashCode));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Stfld, cvLenField));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldarg_0));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldfld, cvCapturedField));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ldnull));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uGetMyStyle));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Call, uFragCtor3));
			cvCtor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
			callvirtPeer.Methods.Add (cvCtor);

			userAsm.Write (userPath);
		}
	}
}
