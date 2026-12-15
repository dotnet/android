using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using MethodDefinitionHandle = System.Reflection.Metadata.MethodDefinitionHandle;
using Microsoft.Android.Sdk.TrimmableTypeMap;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Build.Tests;

[TestClass]
[DoNotParallelize]
public class CallbackBoundaryOwnershipTests
{
	[TestMethod]
	[DataRow ("raw", false)]
	[DataRow ("helper", true)]
	[DataRow ("helper-debug", true)]
	[DataRow ("helper-debug-wrong-local", false)]
	[DataRow ("helper-debug-escape", false)]
	[DataRow ("typed", true)]
	[DataRow ("inline", true)]
	[DataRow ("inline-debug", true)]
	[DataRow ("inline-debug-wrong-guard", false)]
	[DataRow ("inline-debug-wrong-return", false)]
	[DataRow ("inline-guard-nop", true)]
	[DataRow ("missing-attribute", false)]
	[DataRow ("fake-attribute", false)]
	[DataRow ("fake-helper", false)]
	[DataRow ("unsigned-helper", false)]
	[DataRow ("wrong-helper-signature", false)]
	[DataRow ("modified-helper", false)]
	[DataRow ("wrong-arguments", false)]
	[DataRow ("helper-before", false)]
	[DataRow ("helper-after", false)]
	[DataRow ("narrow-catch", false)]
	[DataRow ("missing-guard", false)]
	[DataRow ("wrong-environment", false)]
	[DataRow ("wrong-transition", false)]
	[DataRow ("mutated-runtime", false)]
	[DataRow ("mutated-transition", false)]
	[DataRow ("boundary-local-exposed", false)]
	[DataRow ("fake-transition-scope", false)]
	[DataRow ("conditional-escape", false)]
	[DataRow ("switch-escape", false)]
	[DataRow ("extra-finally", false)]
	[DataRow ("before-inline", false)]
	[DataRow ("after-inline", false)]
	[DataRow ("missing-finally", false)]
	[DataRow ("missing-notify", false)]
	[DataRow ("rethrow", false)]
	[DataRow ("skipped-notify", false)]
	[DataRow ("reference-stub", false)]
	public void RecognizesOnlyCompleteTrustedBoundaries (string shape, bool protectedCallback)
	{
		using var stream = CreateFixture (shape, shape.StartsWith ("helper-debug", StringComparison.Ordinal) ? "System.Int32" : "System.Void");
		using var pe = new PEReader (stream);
		var index = AssemblyIndex.Create (pe, "BoundaryFixture");
		var result = index.ClassifyCallback (FindCallback (index));
		Assert.AreEqual (protectedCallback, result.IsProtected, result.Reason);
		if (shape == "reference-stub")
			Assert.AreEqual (CallbackBoundaryKind.Unavailable, result.Kind);
	}

	[TestMethod]
	[DataRow ("System.Int32", "I")]
	[DataRow ("System.IntPtr", "Ljava/lang/Object;")]
	[DataRow ("System.Boolean", "Z")]
	[DataRow ("System.Char", "C")]
	[DataRow ("System.Int64", "J")]
	[DataRow ("System.Single", "F")]
	[DataRow ("System.Double", "D")]
	[DataRow ("System.Void", "V")]
	public void InlineReturnDefaultsAreRecognized (string type, string jniReturn)
	{
		foreach (string shape in new [] { "inline", "inline-debug" }) {
			using var stream = CreateFixture (shape, type);
			using var pe = new PEReader (stream);
			var index = AssemblyIndex.Create (pe, "BoundaryFixture");
			Assert.IsTrue (index.ClassifyCallback (FindCallback (index)).IsProtected, $"{shape}: {type}");
		}
	}

	[TestMethod]
	[DataRow ("System.Int32")]
	[DataRow ("System.IntPtr")]
	[DataRow ("System.Boolean")]
	[DataRow ("System.Char")]
	[DataRow ("System.Double")]
	public void BlockBodiedHelperReturnIsRecognized (string type)
	{
		using var stream = CreateFixture ("helper-debug", type);
		using var pe = new PEReader (stream);
		var index = AssemblyIndex.Create (pe, "BoundaryFixture");
		Assert.AreEqual (CallbackBoundaryKind.ProtectedHelper, index.ClassifyCallback (FindCallback (index)).Kind);
	}

	[TestMethod]
	[DataRow ("missing-attribute")]
	[DataRow ("fake-attribute")]
	[DataRow ("narrow-catch")]
	[DataRow ("wrong-transition")]
	[DataRow ("mutated-runtime")]
	[DataRow ("mutated-transition")]
	[DataRow ("conditional-escape")]
	[DataRow ("extra-finally")]
	[DataRow ("before-inline")]
	[DataRow ("after-inline")]
	[DataRow ("missing-finally")]
	[DataRow ("missing-notify")]
	public void UnoptimizedLoweringDoesNotWeakenBoundaryProof (string shape)
	{
		using var stream = CreateFixture (shape, "System.Int32", unoptimized: true);
		using var pe = new PEReader (stream);
		var index = AssemblyIndex.Create (pe, "BoundaryFixture");
		Assert.IsFalse (index.ClassifyCallback (FindCallback (index)).IsProtected, shape);
	}

	[TestMethod]
	public void UnmarkedUcoIsNeverManagedCallable ()
	{
		using var stream = CreateFixture ("uco");
		using var pe = new PEReader (stream);
		var index = AssemblyIndex.Create (pe, "BoundaryFixture");
		Assert.AreEqual (CallbackBoundaryKind.UnmanagedCallersOnly, index.ClassifyCallback (FindCallback (index)).Kind);
	}

	[TestMethod]
	[DataRow ("helper", false)]
	[DataRow ("inline", false)]
	[DataRow ("inline-debug", false)]
	[DataRow ("helper-debug", false)]
	[DataRow ("raw", true)]
	[DataRow ("missing-attribute", true)]
	[DataRow ("reference-stub", true)]
	public void EmittedForwarderUsesClassifiedOwnership (string shape, bool safeInvoke)
	{
		using var fixture = CreateFixture (shape, shape == "helper-debug" ? "System.Int32" : "System.Void");
		using var pe = new PEReader (fixture);
		var index = AssemblyIndex.Create (pe, "BoundaryFixture");
		var peer = CreatePeer (index.ClassifyCallback (FindCallback (index)));
		if (shape == "helper-debug")
			peer = peer with { MarshalMethods = [peer.MarshalMethods.Single () with {
				JniSignature = "()I", NativeCallbackReturnTypeName = "System.Int32",
			}] };
		var generator = new TypeMapAssemblyGenerator (new Version (11, 0));
		using var output = new MemoryStream ();
		generator.Generate ([peer], output, "_BoundaryFixture.TypeMap");
		output.Position = 0;
		using var emitted = AssemblyDefinition.ReadAssembly (output);
		var forwarder = emitted.MainModule.Types.SelectMany (t => t.Methods).Single (m => m.Name == "n_Invoke_uco_0");
		Assert.IsEmpty (forwarder.Body.ExceptionHandlers);
		Assert.AreEqual (safeInvoke, Calls (forwarder).Any (m => m.Name == "SafeInvokeAction"));
		Assert.AreEqual (!safeInvoke, Calls (forwarder).Any (m => m.Name == "n_Invoke"));
		Assert.AreEqual (safeInvoke, forwarder.Body.Instructions.Any (i => i.OpCode == OpCodes.Ldftn));
		Assert.IsFalse (Calls (forwarder).Any (m => m.Name is "BeginMarshalMethod" or "EndMarshalMethod" or "WaitForBridgeProcessing" or "UnhandledException"));
		Assert.IsFalse (emitted.MainModule.GetMemberReferences ().Any (m => m.Name == "GetInvokeHandler"), "Connectors are not invoked or rooted.");
	}

	[TestMethod]
	[DataRow ("System.Boolean", "Z", "System.Byte")]
	[DataRow ("System.SByte", "Z", "System.Byte")]
	[DataRow ("System.Byte", "Z", "System.Byte")]
	[DataRow ("System.Char", "C", "System.UInt16")]
	[DataRow ("System.UInt16", "C", "System.UInt16")]
	[DataRow ("System.IntPtr", "Ljava/lang/Object;", "System.IntPtr")]
	[DataRow ("System.Double", "D", "System.Double")]
	public void SafeInvokeFunctionPointerUsesManagedSignature (string managedType, string jniType, string abiType)
	{
		var peer = CreatePeer (CallbackBoundary.Unavailable) with {
			MarshalMethods = [CreateMethod (CallbackBoundary.Unavailable) with {
				JniSignature = $"({jniType}){jniType}",
				NativeCallbackParameterTypeNames = [managedType],
				NativeCallbackReturnTypeName = managedType,
			}],
		};
		using var stream = Emit (peer);
		using var assembly = AssemblyDefinition.ReadAssembly (stream);
		var forwarder = assembly.MainModule.Types.SelectMany (t => t.Methods).Single (m => m.Name == "n_Invoke_uco_0");
		Assert.AreEqual (abiType, forwarder.ReturnType.FullName);
		Assert.AreEqual (abiType, forwarder.Parameters [2].ParameterType.FullName);
		var target = (MethodReference) forwarder.Body.Instructions.Single (i => i.OpCode == OpCodes.Ldftn).Operand;
		Assert.AreEqual (managedType, target.ReturnType.FullName);
		Assert.AreEqual (managedType, target.Parameters [2].ParameterType.FullName);
		var helper = Calls (forwarder).OfType<GenericInstanceMethod> ().Single (m => m.Name == "SafeInvokeFunc");
		Assert.AreSequenceEqual (new [] { managedType, managedType }, helper.GenericArguments.Select (a => a.FullName).ToArray ());
		var pointer = (FunctionPointerType) helper.ElementMethod.Parameters [^1].ParameterType;
		Assert.AreEqual (MethodCallingConvention.Default, pointer.CallingConvention);
		Assert.AreEqual (3, pointer.Parameters.Count);
		Assert.AreEqual ("!!0", pointer.Parameters [2].ParameterType.FullName);
		Assert.AreEqual ("!!1", pointer.ReturnType.FullName);
	}

	[TestMethod]
	[DataRow (true, false)]
	[DataRow (true, true)]
	[DataRow (false, false)]
	[DataRow (false, true)]
	public void SafeInvokeMetadataIsSharedBySignature (bool isVoid, bool hasParameter)
	{
		var methods = Enumerable.Range (0, 4).Select (i => {
			string type = i % 2 == 0 ? "System.Int32" : "System.Double";
			string jniType = i % 2 == 0 ? "I" : "D";
			return CreateMethod (CallbackBoundary.Unavailable) with {
				JniName = $"invoke{i}", NativeCallbackName = $"n_Invoke{i}",
				JniSignature = $"({(hasParameter ? jniType : "")}){(isVoid ? "V" : jniType)}",
				NativeCallbackParameterTypeNames = hasParameter ? [type] : [],
				NativeCallbackReturnTypeName = isVoid ? "System.Void" : type,
			};
		}).ToArray ();
		using var stream = Emit (CreatePeer (CallbackBoundary.Unavailable) with { MarshalMethods = methods });
		using var assembly = AssemblyDefinition.ReadAssembly (stream);
		var module = assembly.MainModule;
		Assert.AreEqual (1, module.GetTypeReferences ().Count (t => t.FullName == "Java.Interop.JniMarshal"));
		Assert.AreEqual (1, module.GetMemberReferences ().Count (m => m.Name is "SafeInvokeAction" or "SafeInvokeFunc"));
		var helpers = module.Types.SelectMany (t => t.Methods).Where (m => m.HasBody).SelectMany (Calls)
			.Where (m => m.Name is "SafeInvokeAction" or "SafeInvokeFunc").ToArray ();
		Assert.AreEqual (4, helpers.Length);
		Assert.AreEqual (isVoid && !hasParameter ? 1 : 2, helpers.Select (m => m.MetadataToken).Distinct ().Count ());
	}

	[TestMethod]
	[DataRow (17, "System.Int32")]
	[DataRow (1, "System.Void*")]
	public void HelperIneligibleSignaturesKeepFullPolicy (int count, string returnType)
	{
		var peer = CreatePeer (CallbackBoundary.Unavailable) with {
			MarshalMethods = [CreateMethod (CallbackBoundary.Unavailable) with {
				JniSignature = $"({new string ('I', count)}){(returnType == "System.Int32" ? "I" : "Ljava/lang/Object;")}",
				NativeCallbackParameterTypeNames = Enumerable.Repeat ("System.Int32", count).ToArray (),
				NativeCallbackReturnTypeName = returnType,
			}],
		};
		using var stream = Emit (peer);
		using var assembly = AssemblyDefinition.ReadAssembly (stream);
		var forwarder = assembly.MainModule.Types.SelectMany (t => t.Methods).Single (m => m.Name == "n_Invoke_uco_0");
		Assert.AreSequenceEqual (new [] { ExceptionHandlerType.Catch, ExceptionHandlerType.Finally },
			forwarder.Body.ExceptionHandlers.Select (h => h.HandlerType).ToArray (), SequenceOrder.InAnyOrder);
		foreach (var name in new [] { "BeginMarshalMethod", "OnUserUnhandledException", "EndMarshalMethod", "n_Invoke" })
			Assert.AreEqual (1, Calls (forwarder).Count (m => m.Name == name));
		Assert.IsTrue (forwarder.CustomAttributes.Any (a => a.AttributeType.Name == "DebuggerDisableUserUnhandledExceptionsAttribute"));
		Assert.IsFalse (Calls (forwarder).Any (m => m.Name is "UnhandledException" or "WaitForBridgeProcessing"));
	}

	[TestMethod]
	public void BodyOnlyOwnershipChangeInvalidatesModelFingerprint ()
	{
		var generator = new TypeMapAssemblyGenerator (new Version (11, 0));
		var raw = generator.CreateModel (ScanFixture ("raw"), "_BoundaryFixture.TypeMap");
		var inline = generator.CreateModel (ScanFixture ("inline"), "_BoundaryFixture.TypeMap");
		Assert.AreNotSequenceEqual (generator.ComputeFingerprints (raw, false, true).Content, generator.ComputeFingerprints (inline, false, true).Content);
	}

	[TestMethod]
	[DataRow (true)]
	[DataRow (false)]
	public void ImplementationWinsOverReferenceRegardlessOfOrdering (bool referenceFirst)
	{
		using var reference = CreateFixture ("reference-stub");
		using var implementation = CreateFixture ("inline");
		using var refReader = new PEReader (reference);
		using var implReader = new PEReader (implementation);
		using var scanner = new JavaPeerScanner ();
		var inputs = new [] {
			new AssemblyInput ("BoundaryFixture", "/ref/BoundaryFixture.dll", refReader),
			new AssemblyInput ("BoundaryFixture", "/impl/BoundaryFixture.dll", implReader),
		};
		var peer = scanner.Scan (referenceFirst ? inputs : inputs.Reverse ()).Single ();
		Assert.IsNotNull (peer.MarshalMethods);
		var callback = peer.MarshalMethods.Single (m => m.NativeCallbackName == "n_Invoke");
		Assert.AreEqual (CallbackBoundaryKind.ProtectedInline, callback.NativeCallbackBoundary.Kind);
		Assert.IsEmpty (callback.NativeCallbackParameterTypeNames);
		Assert.AreEqual ("System.Void", callback.NativeCallbackReturnTypeName);
	}

	static List<JavaPeerInfo> ScanFixture (string shape)
	{
		using var fixture = CreateFixture (shape);
		using var pe = new PEReader (fixture);
		using var scanner = new JavaPeerScanner ();
		var peers = scanner.Scan ([new AssemblyInput ("BoundaryFixture", "/impl/BoundaryFixture.dll", pe)]);
		Assert.AreEqual (1, peers.Count);
		return peers;
	}

	[TestMethod]
	public void RidSpecificLegacyOwnershipMismatchIsRejected ()
	{
		using var raw = CreateFixture ("raw");
		using var inline = CreateFixture ("inline");
		using var left = new PEReader (raw);
		using var right = new PEReader (inline);
		using var scanner = new JavaPeerScanner ();
		var exception = Assert.ThrowsExactly<InvalidOperationException> (() => scanner.Scan ([
			new AssemblyInput ("BoundaryFixture", "/arm64/BoundaryFixture.dll", left),
			new AssemblyInput ("BoundaryFixture", "/x64/BoundaryFixture.dll", right),
		]));
		Assert.Contains ("different Java peer callback metadata", exception.Message);
	}

	[TestMethod]
	public void DifferentProtectedBodiesHaveEquivalentRidCodegenDecisions ()
	{
		using var helper = CreateFixture ("helper");
		using var inline = CreateFixture ("inline");
		using var left = new PEReader (helper);
		using var right = new PEReader (inline);
		var types = new HashSet<(string Assembly, string Type)> { ("BoundaryFixture", "Test.BoundaryFixture") };
		Assert.AreSequenceEqual (AssemblyIndex.Create (left, "BoundaryFixture").GetCallbackMetadata (types).ToArray (),
			AssemblyIndex.Create (right, "BoundaryFixture").GetCallbackMetadata (types).ToArray ());
	}

	[TestMethod]
	[DataRow (true)]
	[DataRow (false)]
	public void RidSpecificQualifiedConnectorOwnershipMismatchIsRejected (bool connectorFirst)
	{
		MemoryStream CallbackHost (string shape)
		{
			using var input = CreateFixture (shape);
			using var assembly = AssemblyDefinition.ReadAssembly (input);
			assembly.Name.Name = "CallbackHost";
			var owner = assembly.MainModule.Types.Single (t => t.Name == "BoundaryFixture");
			owner.CustomAttributes.Clear ();
			owner.Methods.Single (m => m.Name == "Invoke").CustomAttributes.Clear ();
			var output = new MemoryStream ();
			assembly.Write (output);
			output.Position = 0;
			return output;
		}
		using var registrationInput = CreateFixture ("raw");
		using var registration = AssemblyDefinition.ReadAssembly (registrationInput);
		var peer = registration.MainModule.Types.Single (t => t.Name == "BoundaryFixture");
		var attribute = peer.Methods.Single (m => m.Name == "Invoke").CustomAttributes.Single ();
		attribute.ConstructorArguments [2] = new CustomAttributeArgument (registration.MainModule.TypeSystem.String,
			"GetInvokeHandler:Test.BoundaryFixture, CallbackHost");
		using var registrationStream = new MemoryStream ();
		registration.Write (registrationStream);
		registrationStream.Position = 0;
		using var registrationReader = new PEReader (registrationStream);
		using var raw = CallbackHost ("raw");
		using var inline = CallbackHost ("inline");
		using var left = new PEReader (raw);
		using var right = new PEReader (inline);
		using var scanner = new JavaPeerScanner ();
		var inputs = new [] {
			new AssemblyInput ("BoundaryFixture", "/BoundaryFixture.dll", registrationReader),
			new AssemblyInput ("CallbackHost", "/arm64/CallbackHost.dll", left),
			new AssemblyInput ("CallbackHost", "/x64/CallbackHost.dll", right),
		};
		Assert.ThrowsExactly<InvalidOperationException> (() => scanner.Scan (connectorFirst ? inputs : inputs.Reverse ()));
	}

	[TestMethod]
	[DataRow ("no-java-references")]
	[DataRow ("java-references-only")]
	[DataRow ("unrelated-type")]
	[DataRow ("instance")]
	[DataRow ("wrong-signature")]
	[DataRow ("non-jni-uco")]
	public void RidSpecificNonJavaCallbacksAreIgnored (string shape)
	{
		using var original = CreateFixture ("raw");
		using var modified = AssemblyDefinition.ReadAssembly (original);
		var module = modified.MainModule;
		var peer = module.Types.Single (t => t.Name == "BoundaryFixture");
		if (shape is "no-java-references" or "java-references-only") {
			peer.CustomAttributes.Clear ();
			foreach (var method in peer.Methods)
				method.CustomAttributes.Clear ();
			if (shape == "no-java-references")
				peer.Methods.Remove (peer.Methods.Single (m => m.Name == ".ctor"));
			if (shape == "no-java-references")
				foreach (var reference in module.AssemblyReferences.Where (r => r.Name is "Mono.Android" or "Java.Interop").ToArray ())
					module.AssemblyReferences.Remove (reference);
		}
		using var leftStream = new MemoryStream ();
		modified.Write (leftStream);
		leftStream.Position = 0;
		var owner = peer;
		if (shape == "unrelated-type") {
			owner = new TypeDefinition ("Test", "NativeHost", TypeAttributes.Public, module.TypeSystem.Object);
			module.Types.Add (owner);
		}
		var native = new MethodDefinition (shape == "non-jni-uco" ? "NativeInvoke" : "n_Platform",
			MethodAttributes.Public | (shape == "instance" ? 0 : MethodAttributes.Static), module.TypeSystem.Void);
		if (shape != "wrong-signature") {
			native.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
			native.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
		}
		native.CustomAttributes.Add (new CustomAttribute (module.ImportReference (
			typeof (System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute).GetConstructor (Type.EmptyTypes)
				?? throw new InvalidOperationException ("Missing UCO attribute constructor."))));
		native.Body.GetILProcessor ().Emit (OpCodes.Ret);
		owner.Methods.Add (native);
		using var rightStream = new MemoryStream ();
		modified.Write (rightStream);
		rightStream.Position = 0;
		using var left = new PEReader (leftStream);
		using var right = new PEReader (rightStream);
		using var scanner = new JavaPeerScanner ();
		scanner.Scan ([
			new AssemblyInput ("BoundaryFixture", "/arm64/BoundaryFixture.dll", left),
			new AssemblyInput ("BoundaryFixture", "/x64/BoundaryFixture.dll", right),
		]);
	}

	[TestMethod]
	[TestCategory ("OptionalCorpus")]
	public void ProductionClassifierMatchesImplementationCorpus ()
	{
		if (Environment.GetEnvironmentVariable ("JNI_CALLBACK_MONO_ANDROID") == null &&
		    Environment.GetEnvironmentVariable ("JNI_CALLBACK_CORPUS") == null)
			Assert.Inconclusive ("Set JNI_CALLBACK_MONO_ANDROID and JNI_CALLBACK_CORPUS to opt into the local implementation corpus; never downloads packages.");
		string mono = Environment.GetEnvironmentVariable ("JNI_CALLBACK_MONO_ANDROID")
			?? throw new InvalidOperationException ("Set JNI_CALLBACK_MONO_ANDROID to the locally built implementation DLL.");
		string corpus = Environment.GetEnvironmentVariable ("JNI_CALLBACK_CORPUS")
			?? throw new InvalidOperationException ("Set JNI_CALLBACK_CORPUS to the extracted pinned public-package corpus.");
		var framework = ClassifyAssembly (mono);
		// Snapshot of the in-tree API 37.2 implementation; package assets below are pinned separately.
		Assert.AreEqual (30156, framework.Count (b => b.Kind == CallbackBoundaryKind.ProtectedHelper));
		Assert.AreEqual (9, framework.Count (b => b.Kind == CallbackBoundaryKind.ProtectedInline));
		Assert.AreEqual (30165, framework.Count);
		foreach (var (asset, count, kind) in new [] {
			("karamunting.android.chrisbanes.photoview.2.3.0/lib/monoandroid90", 78, CallbackBoundaryKind.Raw),
			("square.okhttp3.4.12.0.1/lib/monoandroid12.0", 120, CallbackBoundaryKind.Raw),
			("square.okhttp3.4.12.0.1/lib/net6.0-android31.0", 120, CallbackBoundaryKind.Raw),
			("square.okhttp3.4.12.0.1/lib/net7.0-android33.0", 120, CallbackBoundaryKind.Raw),
			("square.okhttp3.android.5.5.0/lib/net9.0-android35.0", 174, CallbackBoundaryKind.Raw),
			("square.okhttp3.android.5.5.0/lib/net10.0-android36.0", 174, CallbackBoundaryKind.ProtectedInline),
			("xamarin.androidx.appcompat.1.6.1.5/lib/monoandroid12.0", 1600, CallbackBoundaryKind.Raw),
			("xamarin.androidx.appcompat.1.6.1.5/lib/net6.0-android31.0", 1600, CallbackBoundaryKind.Raw),
			("xamarin.androidx.appcompat.1.7.1.4/lib/net9.0-android35.0", 1638, CallbackBoundaryKind.Raw),
			("xamarin.androidx.appcompat.1.7.1.4/lib/net10.0-android36.0", 1638, CallbackBoundaryKind.ProtectedInline),
		}) {
			string path = Directory.GetFiles (Path.Combine (corpus, asset), "*.dll").Single ();
			var boundaries = ClassifyAssembly (path);
			Console.WriteLine ($"{asset}: {boundaries.Count} callbacks, {boundaries.Count (b => b.Kind == kind)} {kind}");
			Assert.AreEqual (count, boundaries.Count, asset);
			Assert.IsTrue (boundaries.All (b => b.Kind == kind), asset);
		}
	}

	static List<CallbackBoundary> ClassifyAssembly (string path)
	{
		using var stream = File.OpenRead (path);
		using var pe = new PEReader (stream);
		var index = AssemblyIndex.Create (pe, Path.GetFileNameWithoutExtension (path));
		var results = new List<CallbackBoundary> ();
		foreach (var handle in index.Reader.MethodDefinitions) {
			var method = index.Reader.GetMethodDefinition (handle);
			if (!index.Reader.GetString (method.Name).StartsWith ("n_", StringComparison.Ordinal) ||
			    (method.Attributes & System.Reflection.MethodAttributes.Static) == 0)
				continue;
			var signature = method.DecodeSignature (SignatureTypeProvider.Instance, null);
			if (signature.ParameterTypes.Length < 2 || signature.ParameterTypes [0] != "System.IntPtr" || signature.ParameterTypes [1] != "System.IntPtr")
				continue;
			var result = index.ClassifyCallback (handle);
			results.Add (result);
			if (!result.IsProtected && result.Kind != CallbackBoundaryKind.Raw)
				Console.WriteLine ($"{index.Reader.GetString (method.Name)}: {result.Kind}: {result.Reason}");
		}
		return results;
	}

	static IEnumerable<MethodReference> Calls (MethodDefinition method)
		=> method.Body.Instructions.Where (i => i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt).Select (i => (MethodReference) i.Operand);

	static MethodDefinitionHandle FindCallback (AssemblyIndex index)
		=> index.Reader.MethodDefinitions.Single (h => index.Reader.GetString (index.Reader.GetMethodDefinition (h).Name) == "n_Invoke");

	static MemoryStream Emit (JavaPeerInfo peer)
	{
		var output = new MemoryStream ();
		new TypeMapAssemblyGenerator (new Version (11, 0)).Generate ([peer], output, "_BoundaryFixture.TypeMap");
		output.Position = 0;
		return output;
	}

	static JavaPeerInfo CreatePeer (CallbackBoundary boundary) => new () {
		JavaName = "test/BoundaryFixture", CompatJniName = "test/BoundaryFixture",
		ManagedTypeName = "Test.BoundaryFixture", ManagedTypeNamespace = "Test", ManagedTypeShortName = "BoundaryFixture",
		AssemblyName = "BoundaryFixture", BaseJavaName = "java/lang/Object", MarshalMethods = [CreateMethod (boundary)],
		ActivationCtor = new ActivationCtorInfo {
			DeclaringTypeName = "Test.BoundaryFixture", DeclaringAssemblyName = "BoundaryFixture",
			DeclaringType = new TypeRefData { ManagedTypeName = "Test.BoundaryFixture", AssemblyName = "BoundaryFixture" },
			Style = ActivationCtorStyle.XamarinAndroid,
		},
	};
	static MarshalMethodInfo CreateMethod (CallbackBoundary boundary) => new () {
		JniName = "Invoke", JniSignature = "()V", NativeCallbackName = "n_Invoke", ManagedMethodName = "Invoke",
		Connector = "GetInvokeHandler", NativeCallbackParameterTypeNames = [], NativeCallbackReturnTypeName = "System.Void",
		NativeCallbackBoundary = boundary,
	};

	internal static MemoryStream CreateFixture (string shape, string returnType = "System.Void", bool unoptimized = false)
	{
		using var assembly = AssemblyDefinition.CreateAssembly (new AssemblyNameDefinition ("BoundaryFixture", new Version (1, 0)), "BoundaryFixture", ModuleKind.Dll);
		var module = assembly.MainModule;
		var runtime = new AssemblyNameReference ("System.Runtime", new Version (11, 0)) { PublicKeyToken = Convert.FromHexString ("B03F5F7F11D50A3A") };
		var interop = new AssemblyNameReference (shape == "fake-helper" ? "Not.Java.Interop" : "Java.Interop", new Version (1, 0)) {
			PublicKeyToken = shape == "unsigned-helper" ? [] : Convert.FromHexString ("84E04FF9CFB79065"),
		};
		module.AssemblyReferences.Add (runtime);
		module.AssemblyReferences.Add (interop);
		TypeReference Type (string name, IMetadataScope scope, bool valueType = false)
		{
			int dot = name.LastIndexOf ('.');
			return new TypeReference (name.Substring (0, dot), name.Substring (dot + 1), module, scope, valueType);
		}
		var owner = new TypeDefinition ("Test", "BoundaryFixture", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
		module.Types.Add (owner);
		TypeReference resultType = returnType switch {
			"System.Void" => module.TypeSystem.Void, "System.Int32" => module.TypeSystem.Int32, "System.Int64" => module.TypeSystem.Int64,
			"System.IntPtr" => module.TypeSystem.IntPtr, "System.Boolean" => module.TypeSystem.Boolean, "System.Char" => module.TypeSystem.Char,
			"System.Single" => module.TypeSystem.Single, "System.Double" => module.TypeSystem.Double,
			_ => throw new ArgumentException (returnType),
		};
		var target = new MethodDefinition ("Body", MethodAttributes.Private | MethodAttributes.Static, resultType);
		var callback = new MethodDefinition ("n_Invoke", MethodAttributes.Public | MethodAttributes.Static, resultType);
		foreach (var method in new [] { target, callback }) {
			method.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
			method.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
			owner.Methods.Add (method);
		}
		void Attribute (ICustomAttributeProvider provider, string name, IMetadataScope scope)
			=> provider.CustomAttributes.Add (new CustomAttribute (new MethodReference (".ctor", module.TypeSystem.Void, Type (name, scope)) { HasThis = true }));
		var android = new AssemblyNameReference ("Mono.Android", new Version (1, 0)) {
			PublicKeyToken = Convert.FromHexString ("84E04FF9CFB79065"),
		};
		module.AssemblyReferences.Add (android);
		void Register (ICustomAttributeProvider provider, string name, string signature, string connector)
		{
			var constructor = new MethodReference (".ctor", module.TypeSystem.Void, Type ("Android.Runtime.RegisterAttribute", android)) { HasThis = true };
			for (int i = 0; i < 3; i++)
				constructor.Parameters.Add (new ParameterDefinition (module.TypeSystem.String));
			var attribute = new CustomAttribute (constructor);
			foreach (var argument in new [] { name, signature, connector })
				attribute.ConstructorArguments.Add (new CustomAttributeArgument (module.TypeSystem.String, argument));
			provider.CustomAttributes.Add (attribute);
		}
		Register (owner, "test/BoundaryFixture", "", "");
		var managedMethod = new MethodDefinition ("Invoke", MethodAttributes.Public | MethodAttributes.Virtual, resultType);
		owner.Methods.Add (managedMethod);
		Register (managedMethod, "invoke", returnType == "System.Void" ? "()V" : "()I", "GetInvokeHandler");
		var activation = new MethodDefinition (".ctor", MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void);
		activation.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
		activation.Parameters.Add (new ParameterDefinition (Type ("Android.Runtime.JniHandleOwnership", android, true)));
		activation.Body.GetILProcessor ().Emit (OpCodes.Ret);
		owner.Methods.Add (activation);
		var il = callback.Body.GetILProcessor ();
		bool debug = unoptimized || shape.Contains ("debug", StringComparison.Ordinal);
		void Default ()
		{
			switch (returnType) {
			case "System.Void": break;
			case "System.Single": il.Emit (OpCodes.Ldc_R4, 0f); break;
			case "System.Double": il.Emit (OpCodes.Ldc_R8, 0d); break;
			case "System.IntPtr": il.Emit (OpCodes.Ldc_I4_0); il.Emit (OpCodes.Conv_I); break;
			case "System.Int64": il.Emit (OpCodes.Ldc_I4_0); il.Emit (OpCodes.Conv_I8); break;
			default: il.Emit (OpCodes.Ldc_I4_0); break;
			}
		}
		if (shape == "reference-stub") {
			Attribute (assembly, "System.Runtime.CompilerServices.ReferenceAssemblyAttribute", runtime);
			il.Emit (OpCodes.Ldnull);
			il.Emit (OpCodes.Throw);
		} else if (shape == "raw" || shape == "uco") {
			Default ();
			il.Emit (OpCodes.Ret);
			if (shape == "uco")
				Attribute (callback, "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute", runtime);
		} else if (shape.Contains ("helper", StringComparison.Ordinal) || shape is "wrong-arguments" or "typed") {
			if (shape == "helper-before")
				il.Emit (OpCodes.Call, target);
			bool typed = shape == "typed";
			var monoAndroid = new AssemblyNameReference ("Mono.Android", new Version (1, 0)) {
				PublicKeyToken = Convert.FromHexString ("84E04FF9CFB79065"),
			};
			module.AssemblyReferences.Add (monoAndroid);
			var helperOwner = typed ? Type ("Java.Interop.JniMarshalTyped", monoAndroid) : Type ("Java.Interop.JniMarshal", interop);
			bool returnsValue = returnType != "System.Void";
			var helper = new MethodReference (typed ? "Invoke_X" : returnsValue ? "SafeInvokeFunc" : "SafeInvokeAction", module.TypeSystem.Void, helperOwner);
			if (returnsValue) {
				var generic = new GenericParameter (helper);
				helper.GenericParameters.Add (generic);
				helper.ReturnType = generic;
			}
			if (shape == "wrong-helper-signature")
				helper.Name = "SafeInvokeFunc";
			helper.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
			helper.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
			if (shape == "modified-helper")
				helper.Parameters [0].ParameterType = new RequiredModifierType (Type ("System.Runtime.CompilerServices.IsReadOnlyAttribute", runtime), module.TypeSystem.IntPtr);
			var pointer = new FunctionPointerType { ReturnType = helper.ReturnType };
			if (typed) {
				var generic = new GenericParameter (helper);
				helper.GenericParameters.Add (generic);
				pointer.Parameters.Add (new ParameterDefinition (generic));
				target.Parameters.Clear ();
				target.Parameters.Add (new ParameterDefinition (module.TypeSystem.Object));
			} else {
				pointer.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
				pointer.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
			}
			helper.Parameters.Add (new ParameterDefinition (pointer));
			MethodReference helperCall = helper;
			if (typed || returnsValue) {
				var instance = new GenericInstanceMethod (helper);
				instance.GenericArguments.Add (typed ? module.TypeSystem.Object : resultType);
				helperCall = instance;
			}
			il.Emit (shape == "wrong-arguments" ? OpCodes.Ldarg_1 : OpCodes.Ldarg_0);
			il.Emit (shape == "wrong-arguments" ? OpCodes.Ldarg_0 : OpCodes.Ldarg_1);
			il.Emit (OpCodes.Ldftn, target);
			il.Emit (OpCodes.Call, helperCall);
			if (shape == "helper-after")
				il.Emit (OpCodes.Call, target);
			if (debug && returnsValue) {
				callback.Body.InitLocals = true;
				callback.Body.Variables.Add (new VariableDefinition (resultType));
				callback.Body.Variables.Add (new VariableDefinition (resultType));
				var load = Instruction.Create (OpCodes.Ldloc_0);
				il.Emit (OpCodes.Stloc_0);
				il.Emit (OpCodes.Br_S, shape == "helper-debug-escape" ? callback.Body.Instructions [0] : load);
				il.Append (load);
				if (shape == "helper-debug-wrong-local")
					load.OpCode = OpCodes.Ldloc_1;
			}
			il.Emit (OpCodes.Ret);
		} else {
			var transition = Type ("Java.Interop.JniTransition", shape == "fake-transition-scope" ? runtime : interop, true);
			var jniRuntime = Type ("Java.Interop.JniRuntime", interop);
			var environment = Type ("Java.Interop.JniEnvironment", interop);
			var exception = Type ("System.Exception", runtime);
			var begin = new MethodReference ("BeginMarshalMethod", module.TypeSystem.Boolean, environment);
			begin.Parameters.Add (new ParameterDefinition (module.TypeSystem.IntPtr));
			begin.Parameters.Add (new ParameterDefinition (new ByReferenceType (transition)));
			begin.Parameters.Add (new ParameterDefinition (new ByReferenceType (jniRuntime)));
			var end = new MethodReference ("EndMarshalMethod", module.TypeSystem.Void, environment);
			end.Parameters.Add (new ParameterDefinition (new ByReferenceType (transition)));
			var notify = new MethodReference ("OnUserUnhandledException", module.TypeSystem.Void, jniRuntime) { HasThis = true };
			notify.Parameters.Add (new ParameterDefinition (new ByReferenceType (transition)));
			notify.Parameters.Add (new ParameterDefinition (exception));
			callback.Body.InitLocals = true;
			callback.Body.Variables.Add (new VariableDefinition (transition));
			callback.Body.Variables.Add (new VariableDefinition (jniRuntime));
			callback.Body.Variables.Add (new VariableDefinition (exception));
			callback.Body.Variables.Add (new VariableDefinition (resultType == module.TypeSystem.Void ? module.TypeSystem.Int32 : resultType));
			callback.Body.Variables.Add (new VariableDefinition (transition));
			callback.Body.Variables.Add (new VariableDefinition (module.TypeSystem.Boolean));
			var start = Instruction.Create (OpCodes.Ldarg_0);
			var guardNop = Instruction.Create (OpCodes.Nop);
			var catchStart = Instruction.Create (OpCodes.Stloc_2);
			var finallyStart = Instruction.Create (OpCodes.Ldloca_S, callback.Body.Variables [shape == "wrong-transition" ? 4 : 0]);
			var after = Instruction.Create (resultType == module.TypeSystem.Void ? OpCodes.Ret : OpCodes.Ldloc_3);
			if (shape == "before-inline")
				il.Emit (OpCodes.Call, target);
			il.Emit (shape == "wrong-environment" ? OpCodes.Ldarg_1 : OpCodes.Ldarg_0);
			il.Emit (OpCodes.Ldloca_S, callback.Body.Variables [0]);
			il.Emit (OpCodes.Ldloca_S, callback.Body.Variables [1]);
			il.Emit (OpCodes.Call, begin);
			if (shape == "missing-guard")
				il.Emit (OpCodes.Pop);
			else if (debug) {
				il.Emit (OpCodes.Ldc_I4_0);
				il.Emit (OpCodes.Ceq);
				il.Emit (OpCodes.Stloc_S, callback.Body.Variables [5]);
				il.Emit (OpCodes.Ldloc_S, callback.Body.Variables [5]);
				il.Emit (shape == "inline-debug-wrong-guard" ? OpCodes.Brtrue : OpCodes.Brfalse, start);
			} else
				il.Emit (OpCodes.Brtrue, shape == "inline-guard-nop" ? guardNop : start);
			Default ();
			if (debug) {
				if (returnType != "System.Void")
					il.Emit (OpCodes.Stloc, callback.Body.Variables [3]);
				il.Emit (OpCodes.Br, shape == "inline-debug-wrong-return" ? start : after);
			} else
				il.Emit (OpCodes.Ret);
			if (shape == "inline-guard-nop")
				il.Append (guardNop);
			il.Append (start);
			il.Emit (OpCodes.Ldarg_1);
			if (shape == "conditional-escape") {
				il.Emit (OpCodes.Ldc_I4_0);
				il.Emit (OpCodes.Ldc_I4_0);
				il.Emit (OpCodes.Beq, after);
			}
			if (shape == "switch-escape") {
				il.Emit (OpCodes.Ldc_I4_0);
				il.Emit (OpCodes.Switch, new [] { after });
			}
			if (shape == "mutated-runtime") {
				il.Emit (OpCodes.Ldnull);
				il.Emit (OpCodes.Stloc_1);
			}
			if (shape == "mutated-transition" || shape == "boundary-local-exposed") {
				il.Emit (OpCodes.Ldloca_S, callback.Body.Variables [0]);
				if (shape == "mutated-transition")
					il.Emit (OpCodes.Initobj, transition);
				else
					il.Emit (OpCodes.Pop);
			}
			il.Emit (OpCodes.Call, target);
			if (returnType != "System.Void")
				il.Emit (OpCodes.Stloc_3);
			il.Emit (OpCodes.Leave, after);
			il.Append (catchStart);
			if (shape == "skipped-notify")
				il.Emit (OpCodes.Br, finallyStart);
			il.Emit (OpCodes.Ldloc_1);
			il.Emit (OpCodes.Ldloca_S, callback.Body.Variables [0]);
			il.Emit (OpCodes.Ldloc_2);
			if (shape == "missing-notify") {
				il.Emit (OpCodes.Pop);
				il.Emit (OpCodes.Pop);
				il.Emit (OpCodes.Pop);
			} else {
				il.Emit (OpCodes.Callvirt, notify);
			}
			if (shape == "rethrow")
				il.Emit (OpCodes.Rethrow);
			if (returnType != "System.Void") {
				Default ();
				il.Emit (OpCodes.Stloc_3);
			}
			il.Emit (OpCodes.Leave, after);
			il.Append (finallyStart);
			il.Emit (OpCodes.Call, end);
			if (shape == "extra-finally")
				il.Emit (OpCodes.Call, target);
			il.Emit (OpCodes.Endfinally);
			il.Append (after);
			if (shape == "after-inline")
				il.Emit (OpCodes.Call, target);
			if (returnType != "System.Void")
				il.Emit (OpCodes.Ret);
			callback.Body.ExceptionHandlers.Add (new ExceptionHandler (ExceptionHandlerType.Catch) {
				CatchType = shape == "narrow-catch" ? Type ("System.InvalidOperationException", runtime) : exception,
				TryStart = start, TryEnd = catchStart, HandlerStart = catchStart, HandlerEnd = finallyStart,
			});
			if (shape != "missing-finally")
				callback.Body.ExceptionHandlers.Add (new ExceptionHandler (ExceptionHandlerType.Finally) {
					TryStart = start, TryEnd = finallyStart, HandlerStart = finallyStart, HandlerEnd = after,
				});
			if (shape != "missing-attribute")
				Attribute (callback, "System.Diagnostics.DebuggerDisableUserUnhandledExceptionsAttribute",
					shape == "fake-attribute" ? interop : runtime);
		}
		var output = new MemoryStream ();
		assembly.Write (output);
		output.Position = 0;
		return output;
	}
}
