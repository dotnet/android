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
		public void Execute_DisablesPruningWhenGeneratingJavaSources ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var javaOutputDir = Path.Combine (directory, "java");
			var task = CreateTask ([new TaskItem (CreateRegisteredPeerAssembly (directory))], Path.Combine (directory, "typemap"), javaOutputDir);
			var retainedJavaTypes = Path.Combine (directory, "retained-java-types.txt");
			File.WriteAllText (retainedJavaTypes, "");
			var acwMap = Path.Combine (directory, "acw-map.txt");
			task.RetainedJavaTypesFile = retainedJavaTypes;
			task.AcwMapOutputFile = acwMap;

			Assert.IsTrue (task.Execute ());
			Assert.IsTrue (File.Exists (Path.Combine (javaOutputDir, "com", "example", "Peer.java")));
			Assert.Contains ("com.example.Peer", File.ReadAllText (acwMap));
		}

		[TestMethod]
		public void Execute_PreservesJavaPeerWhenUserSourceReferencesIt ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var outputDir = Path.Combine (directory, "typemap");
			var javaInputDir = Path.Combine (directory, "java");
			var javaOutputDir = Path.Combine (directory, "linked-java");
			var assembly = CreateRegisteredPeerAssembly (directory);
			var javaSource = Path.Combine (directory, "User.java");
			File.WriteAllText (javaSource, """
				package example;
				public class User {
					public void accept (Peer peer) {}
				}
				""");

			var firstTask = CreateTask ([new TaskItem (assembly)], outputDir, javaInputDir);
			Assert.IsTrue (firstTask.Execute (), "First run should generate Java inputs.");

			var retainedJavaTypes = Path.Combine (directory, "retained-java-types.txt");
			File.WriteAllText (retainedJavaTypes, "");
			var acwMap = Path.Combine (directory, "acw-map.txt");
			var task = CreateTask ([new TaskItem (assembly)], outputDir, javaOutputDir);
			task.JavaSourceInputDirectory = javaInputDir;
			task.RetainedJavaTypesFile = retainedJavaTypes;
			task.AcwMapOutputFile = acwMap;
			task.UserJavaSourceFiles = [new TaskItem (javaSource)];
			task.GenerateTypeMapAssemblies = false;

			Assert.IsTrue (task.Execute (), "The linked typemap should be regenerated.");
			Assert.IsTrue (File.Exists (Path.Combine (javaOutputDir, "com", "example", "Peer.java")),
				"A generated peer referenced from Java source must remain available to javac.");
			Assert.Contains ("com.example.Peer", File.ReadAllText (acwMap),
				"The referenced peer must remain in acw-map.txt.");
		}

		[TestMethod]
		public void Execute_DisablesPruningWhenJavaLibrariesArePresent ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var outputDir = Path.Combine (directory, "typemap");
			var javaInputDir = Path.Combine (directory, "java");
			var javaOutputDir = Path.Combine (directory, "linked-java");
			var assembly = CreateRegisteredPeerAssembly (directory);

			var firstTask = CreateTask ([new TaskItem (assembly)], outputDir, javaInputDir);
			Assert.IsTrue (firstTask.Execute (), "First run should generate Java inputs.");

			var retainedJavaTypes = Path.Combine (directory, "retained-java-types.txt");
			File.WriteAllText (retainedJavaTypes, "");
			var acwMap = Path.Combine (directory, "acw-map.txt");
			var task = CreateTask ([new TaskItem (assembly)], outputDir, javaOutputDir);
			task.JavaSourceInputDirectory = javaInputDir;
			task.RetainedJavaTypesFile = retainedJavaTypes;
			task.JavaLibraryFiles = [new TaskItem (Path.Combine (directory, "library.aar"))];
			task.AcwMapOutputFile = acwMap;
			task.GenerateTypeMapAssemblies = false;

			Assert.IsTrue (task.Execute (), "The linked typemap should be regenerated.");
			Assert.IsTrue (File.Exists (Path.Combine (javaOutputDir, "com", "example", "Peer.java")),
				"Java libraries may contain references to generated peers, so pruning must remain disabled.");
			Assert.Contains ("com.example.Peer", File.ReadAllText (acwMap));
		}

		[TestMethod]
		public void Execute_PreservesPeerReferencedByGeneratedWrapper ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var outputDir = Path.Combine (directory, "typemap");
			var javaInputDir = Path.Combine (directory, "java");
			var javaOutputDir = Path.Combine (directory, "linked-java");
			var assembly = CreateRegisteredPeerAssembly (directory, includeHostReference: true);

			var firstTask = CreateTask ([new TaskItem (assembly)], outputDir, javaInputDir);
			Assert.IsTrue (firstTask.Execute (), "First run should generate Java inputs.");
			Assert.Contains ("throws com.example.Callback", File.ReadAllText (Path.Combine (javaInputDir, "com", "example", "Host.java")));
			Assert.Contains ("new com.example.ArgumentPeer ()", File.ReadAllText (Path.Combine (javaInputDir, "com", "example", "Host.java")));

			var retainedJavaTypes = Path.Combine (directory, "retained-java-types.txt");
			File.WriteAllText (retainedJavaTypes, "com/example/Host\n");
			var acwMap = Path.Combine (directory, "acw-map.txt");
			var linkedAssembly = CreateRegisteredPeerAssembly (directory, includeHostReference: true,
				includeHostConstructor: false, includeHostMethod: false);
			var task = CreateTask ([new TaskItem (linkedAssembly)], outputDir, javaOutputDir);
			task.JavaSourceInputDirectory = javaInputDir;
			task.RetainedJavaTypesFile = retainedJavaTypes;
			task.AcwMapOutputFile = acwMap;
			task.GenerateTypeMapAssemblies = false;

			Assert.IsTrue (task.Execute (), "The linked typemap should be regenerated.");
			Assert.IsTrue (File.Exists (Path.Combine (javaOutputDir, "com", "example", "Callback.java")),
				"A generated peer referenced by another wrapper must remain available to javac.");
			Assert.IsTrue (File.Exists (Path.Combine (javaOutputDir, "com", "example", "ArgumentPeer.java")),
				"A generated peer referenced by raw constructor arguments must remain available to javac.");
			Assert.Contains ("com.example.Callback", File.ReadAllText (acwMap),
				"The referenced peer must remain in acw-map.txt.");
			Assert.IsFalse (File.Exists (Path.Combine (javaOutputDir, "com", "example", "Unused.java")),
				"An unreferenced peer should still be removed.");
			Assert.DoesNotContain ("com.example.Unused", File.ReadAllText (acwMap),
				"An unreferenced peer should not remain in acw-map.txt.");
		}

		[TestMethod]
		[DataRow ("com/example/£Peer", "new com.example.£Peer ()", DisplayName = "CurrencySymbol")]
		[DataRow ("com/example/Outer$Inner", "new Outer.Inner ()", DisplayName = "SamePackageNestedType")]
		[DataRow ("other/pkg/Peer", "new other.pkg . Peer.class.getName ()", DisplayName = "QualifiedNameWhitespace")]
		[DataRow ("other/pkg/Peer", "new other /* comment */ . pkg.Peer.class.getName ()", DisplayName = "QualifiedNameComments")]
		[DataRow ("other/pkg/Peer", "new java.lang.Object[] { \"prefix // text\", new other.pkg.Peer () }", DisplayName = "CommentMarkerInString")]
		public void Execute_PreservesPeerReferencedByRawJavaExpression (string argumentPeerJavaName, string superArgumentsString)
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var outputDir = Path.Combine (directory, "typemap");
			var javaInputDir = Path.Combine (directory, "java");
			var javaOutputDir = Path.Combine (directory, "linked-java");
			var assembly = CreateRegisteredPeerAssembly (directory, includeHostReference: true,
				argumentPeerJavaName: argumentPeerJavaName, superArgumentsString: superArgumentsString);

			var firstTask = CreateTask ([new TaskItem (assembly)], outputDir, javaInputDir);
			Assert.IsTrue (firstTask.Execute (), "First run should generate Java inputs.");

			var retainedJavaTypes = Path.Combine (directory, "retained-java-types.txt");
			File.WriteAllText (retainedJavaTypes, "com/example/Host\n");
			var acwMap = Path.Combine (directory, "acw-map.txt");
			var task = CreateTask ([new TaskItem (assembly)], outputDir, javaOutputDir);
			task.JavaSourceInputDirectory = javaInputDir;
			task.RetainedJavaTypesFile = retainedJavaTypes;
			task.AcwMapOutputFile = acwMap;
			task.GenerateTypeMapAssemblies = false;

			Assert.IsTrue (task.Execute (), "The linked typemap should be regenerated.");
			string relativePath = argumentPeerJavaName.Replace ('/', Path.DirectorySeparatorChar) + ".java";
			Assert.IsTrue (File.Exists (Path.Combine (javaOutputDir, relativePath)),
				"A peer referenced by a generated Java expression must remain available to javac.");
			Assert.Contains (argumentPeerJavaName.Replace ('/', '.'), File.ReadAllText (acwMap),
				"The referenced peer must remain in acw-map.txt.");
		}

		[TestMethod]
		public void Execute_PrunesSuperclassesOfOrphanedPeers ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var outputDir = Path.Combine (directory, "typemap");
			var javaInputDir = Path.Combine (directory, "java");
			var javaOutputDir = Path.Combine (directory, "linked-java");
			var assembly = CreateRegisteredPeerAssembly (directory, includeBaseAndDerived: true);

			var firstTask = CreateTask ([new TaskItem (assembly)], outputDir, javaInputDir);
			Assert.IsTrue (firstTask.Execute (), "First run should generate Java inputs.");

			var retainedJavaTypes = Path.Combine (directory, "retained-java-types.txt");
			File.WriteAllText (retainedJavaTypes, "");
			var acwMap = Path.Combine (directory, "acw-map.txt");
			var task = CreateTask ([new TaskItem (assembly)], outputDir, javaOutputDir);
			task.JavaSourceInputDirectory = javaInputDir;
			task.RetainedJavaTypesFile = retainedJavaTypes;
			task.AcwMapOutputFile = acwMap;
			task.GenerateTypeMapAssemblies = false;

			Assert.IsTrue (task.Execute (), "The linked typemap should be regenerated.");
			foreach (string name in new [] { "Base", "Derived" }) {
				Assert.IsFalse (File.Exists (Path.Combine (javaOutputDir, "com", "example", name + ".java")),
					$"Orphaned {name} wrapper should be removed.");
				Assert.DoesNotContain ($"com.example.{name}", File.ReadAllText (acwMap),
					$"Orphaned {name} wrapper should not remain in acw-map.txt.");
			}
		}

		[TestMethod]
		public void Execute_PreservesDeferredApplicationRegistrationType ()
		{
			var directory = Path.Combine (Root, "temp", TestName);
			Directory.CreateDirectory (directory);
			var outputDir = Path.Combine (directory, "typemap");
			var javaInputDir = Path.Combine (directory, "java");
			var javaOutputDir = Path.Combine (directory, "linked-java");
			var assembly = CreateRegisteredPeerAssembly (directory, includeApplicationPeer: true);
			var applicationRegistration = Path.Combine (directory, "ApplicationRegistration.java");
			var firstTask = CreateTask ([new TaskItem (assembly)], outputDir, javaInputDir);
			firstTask.ApplicationRegistrationOutputFile = applicationRegistration;
			Assert.IsTrue (firstTask.Execute (), "First run should generate Java inputs.");
			Assert.Contains ("com.example.App.class", File.ReadAllText (applicationRegistration));

			var retainedJavaTypes = Path.Combine (directory, "retained-java-types.txt");
			File.WriteAllText (retainedJavaTypes, "");
			var task = CreateTask ([new TaskItem (assembly)], outputDir, javaOutputDir);
			task.JavaSourceInputDirectory = javaInputDir;
			task.RetainedJavaTypesFile = retainedJavaTypes;
			task.ApplicationRegistrationOutputFile = applicationRegistration;
			task.GenerateTypeMapAssemblies = false;

			Assert.IsTrue (task.Execute (), "The linked typemap should be regenerated.");
			Assert.IsTrue (File.Exists (Path.Combine (javaOutputDir, "com", "example", "App.java")),
				"A type referenced by ApplicationRegistration.java must remain available to javac.");
			Assert.Contains ("com.example.App.class", File.ReadAllText (applicationRegistration));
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

		static string CreateRegisteredPeerAssembly (
			string directory,
			bool includeHostReference = false,
			bool includeApplicationPeer = false,
			bool includeHostConstructor = true,
			bool includeHostMethod = true,
			string argumentPeerJavaName = "com/example/ArgumentPeer",
			string? superArgumentsString = null,
			bool includeBaseAndDerived = false)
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
			Mono.Cecil.CustomAttribute CreateJniTypeSignature (string name)
			{
				var attribute = new Mono.Cecil.CustomAttribute (constructor);
				attribute.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (module.TypeSystem.String, name));
				return attribute;
			}

			if (includeHostReference) {
				var callback = new Mono.Cecil.TypeDefinition ("Example", "Callback",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
				callback.CustomAttributes.Add (CreateJniTypeSignature ("com/example/Callback"));
				module.Types.Add (callback);

				var argumentPeer = new Mono.Cecil.TypeDefinition ("Example", "ArgumentPeer",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
				argumentPeer.CustomAttributes.Add (CreateJniTypeSignature (argumentPeerJavaName));
				module.Types.Add (argumentPeer);

				var host = new Mono.Cecil.TypeDefinition ("Example", "Host",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
				host.CustomAttributes.Add (CreateJniTypeSignature ("com/example/Host"));
				var exportAttributeType = new Mono.Cecil.TypeReference ("Java.Interop", "ExportAttribute", module, interop);
				var exportConstructor = new Mono.Cecil.MethodReference (".ctor", module.TypeSystem.Void, exportAttributeType) { HasThis = true };
				exportConstructor.Parameters.Add (new Mono.Cecil.ParameterDefinition (module.TypeSystem.String));
				if (includeHostConstructor) {
					var hostConstructor = new Mono.Cecil.MethodDefinition (".ctor",
						Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig |
						Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName,
						module.TypeSystem.Void);
					var constructorExport = new Mono.Cecil.CustomAttribute (exportConstructor);
					constructorExport.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (module.TypeSystem.String, ".ctor"));
					constructorExport.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("SuperArgumentsString",
						new Mono.Cecil.CustomAttributeArgument (module.TypeSystem.String,
							superArgumentsString ?? $"new {argumentPeerJavaName.Replace ('/', '.')} ()")));
					hostConstructor.CustomAttributes.Add (constructorExport);
					hostConstructor.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
					host.Methods.Add (hostConstructor);
				}
				if (includeHostMethod) {
					var accept = new Mono.Cecil.MethodDefinition ("Accept",
						Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig, module.TypeSystem.Void);
					accept.Parameters.Add (new Mono.Cecil.ParameterDefinition (argumentPeer));
					var export = new Mono.Cecil.CustomAttribute (exportConstructor);
					export.ConstructorArguments.Add (new Mono.Cecil.CustomAttributeArgument (module.TypeSystem.String, "accept"));
					accept.CustomAttributes.Add (export);
					export.Properties.Add (new Mono.Cecil.CustomAttributeNamedArgument ("ThrownNames",
						new Mono.Cecil.CustomAttributeArgument (new Mono.Cecil.ArrayType (module.TypeSystem.String), new Mono.Cecil.CustomAttributeArgument [] {
							new Mono.Cecil.CustomAttributeArgument (module.TypeSystem.String, "com/example/Callback"),
						})));
					accept.Body.Instructions.Add (Mono.Cecil.Cil.Instruction.Create (Mono.Cecil.Cil.OpCodes.Ret));
					host.Methods.Add (accept);
				}
				module.Types.Add (host);

				var unused = new Mono.Cecil.TypeDefinition ("Example", "Unused",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
				unused.CustomAttributes.Add (CreateJniTypeSignature ("com/example/Unused"));
				module.Types.Add (unused);
			} else {
				var peer = new Mono.Cecil.TypeDefinition ("Example", "Peer",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
				peer.CustomAttributes.Add (CreateJniTypeSignature ("com/example/Peer"));
				module.Types.Add (peer);
			}
			if (includeBaseAndDerived) {
				var basePeer = new Mono.Cecil.TypeDefinition ("Example", "Base",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
				basePeer.CustomAttributes.Add (CreateJniTypeSignature ("com/example/Base"));
				module.Types.Add (basePeer);

				var derivedPeer = new Mono.Cecil.TypeDefinition ("Example", "Derived",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, basePeer);
				derivedPeer.CustomAttributes.Add (CreateJniTypeSignature ("com/example/Derived"));
				module.Types.Add (derivedPeer);
			}
			if (includeApplicationPeer) {
				var applicationBase = new Mono.Cecil.TypeDefinition ("Example", "ApplicationBase",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
				applicationBase.CustomAttributes.Add (CreateJniTypeSignature ("android/app/Application"));
				module.Types.Add (applicationBase);

				var app = new Mono.Cecil.TypeDefinition ("Example", "App",
					Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, applicationBase);
				app.CustomAttributes.Add (CreateJniTypeSignature ("com/example/App"));
				module.Types.Add (app);
			}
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
	}
}
