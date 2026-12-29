#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using Microsoft.Android.Sdk.TrimmableTypeMap;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Build.Tests;

/// <summary>
/// Compiles C# with Roslyn and checks the <c>super (...)</c> calls of the generated Java constructors.
/// </summary>
[TestClass]
public class TrimmableTypeMapSuperArgumentsTests
{
	const string Framework = """
		using System;
		using Android.Runtime;

		namespace Android.Runtime
		{
			public sealed class RegisterAttribute : Attribute
			{
				public RegisterAttribute (string name) { }
				public RegisterAttribute (string name, string signature, string connector) { }
				public bool DoNotGenerateAcw { get; set; }
			}
		}

		namespace Java.Lang
		{
			[Register ("java/lang/Object", DoNotGenerateAcw = true)]
			public class Object
			{
				[Register (".ctor", "()V", "")]
				public Object () { }
			}
		}

		namespace P0
		{
			[Register ("p0/Widget", DoNotGenerateAcw = true)]
			public class Widget : Java.Lang.Object { }
		}

		namespace AndroidX.Fragment.App
		{
			[Register ("androidx/fragment/app/Fragment", DoNotGenerateAcw = true)]
			public class Fragment : Java.Lang.Object
			{
				[Register (".ctor", "()V", "")]
				public Fragment () { }

				[Register (".ctor", "(I)V", "")]
				public Fragment (int contentLayoutId) { }

				[Register (".ctor", "(Ljava/lang/String;)V", "")]
				public Fragment (string tag) { }

				[Register (".ctor", "(Ljava/lang/String;Ljava/lang/String;I)V", "")]
				public Fragment (string context, string? attrs, int style) { }

				// Bindings use a C# string for a Java CharSequence or Object.
				[Register (".ctor", "(Ljava/lang/CharSequence;I)V", "")]
				public Fragment (string text, int flags) { }

				[Register (".ctor", "(Ljava/lang/Object;)V", "")]
				public Fragment (object value) { }

				[Register (".ctor", "(Lp0/Widget;)V", "")]
				public Fragment (P0.Widget? widget) { }
			}

			// It has no ()V constructor.
			[Register ("androidx/fragment/app/TextFragment", DoNotGenerateAcw = true)]
			public class TextFragment : Java.Lang.Object
			{
				[Register (".ctor", "(Ljava/lang/CharSequence;)V", "")]
				public TextFragment (string text) { }
			}
		}
		""";

	const string Designer = """
		namespace _Microsoft.Android.Resource.Designer
		{
			// Libraries read resource IDs from properties.
			public class Resource
			{
				public class Attribute { public static int my_style => 0x7f030001; }
				public class Layout { public static int my_fragment => 0x7f0b001c; }
			}

			// Applications use constants.
			public class ResourceConstant
			{
				public class Layout { public const int my_fragment = 0x7f0b001c; }
			}
		}
		""";

	const string App = """
		using System;
		using Android.Runtime;
		using AndroidX.Fragment.App;
		using _Microsoft.Android.Resource.Designer;

		namespace Example;

		public class AppFragment () : Fragment (ResourceConstant.Layout.my_fragment)
		{
			public AppFragment (string tag) : this () { }
		}

		public class LibFragment () : Fragment (Resource.Layout.my_fragment);

		// C# keeps `context` in a field because a property uses it.
		public class StyledPeer (string context) : Fragment (context, null, Resource.Attribute.my_style)
		{
			readonly int length = context.Length;
			public string Context => context;
		}

		// C# keeps the resource ID in a local, because it calls the property before it reads `context`.
		public class ReorderedPeer (string context) : Fragment (style: Resource.Attribute.my_style, attrs: null, context: context);

		// C# keeps `context` in a closure class.
		public class LambdaPeer : Fragment
		{
			public Func<string>? Reader;
			public LambdaPeer (string context) : base (context, null, Resource.Attribute.my_style) => Reader = () => context;
		}

		// C# keeps `context` in a closure struct.
		public class LocalFunctionPeer : Fragment
		{
			public LocalFunctionPeer (string context) : base (context, null, Resource.Attribute.my_style)
			{
				int Length () => context.Length;
				Length ();
			}
		}

		public class CastPeer : Fragment
		{
			public CastPeer () : base ((object) "hello") { }
			public CastPeer (string text) : base (text, 1) { }
		}

		// `p0.Widget` is not a reference to the parameter `p0`.
		public class P0PackagePeer () : Fragment ((P0.Widget?) null);

		// The JCW of each class gives its parameter to its base class, as the managed constructor does.
		public class Deep1 (int id) : Fragment (id);
		public class Deep2 (int id) : Deep1 (id);
		public class Deep3 (int id) : Deep2 (id);
		public class Deep4 (int id) : Deep3 (id);
		public class Deep5 (int id) : Deep4 (id);
		public class Deep6 (int id) : Deep5 (id);
		public class DeepFragment () : Deep6 (ResourceConstant.Layout.my_fragment);

		public class TextMiddle (string text) : TextFragment (text);
		public class TextLeaf () : TextMiddle ("x");

		// The JCW of UnfaithfulBase (int) gives its parameter to Fragment, not 42.
		public class UnfaithfulBase : Fragment
		{
			public UnfaithfulBase (int id) : base (42) { }
		}
		public class DerivedFromUnfaithful () : UnfaithfulBase (7);

		// Another constructor uses the ()V JCW constructor to call Fragment ().
		public class ConflictingFragment : Fragment
		{
			public ConflictingFragment () : base (ResourceConstant.Layout.my_fragment) { }
			public ConflictingFragment (bool flag) : base () { }
		}

		public class RegisteredSiblingFragment : Fragment
		{
			public RegisteredSiblingFragment () : base (ResourceConstant.Layout.my_fragment) { }
			[Register (".ctor", "(Ljava/lang/String;)V", "")]
			public RegisteredSiblingFragment (string tag) : base () { }
		}

		public class IntermediateBase : Fragment
		{
			public IntermediateBase (int id) : base (id) { }
			protected IntermediateBase (string tag) : base () { }
		}
		public class IntermediateConflictPeer : IntermediateBase
		{
			public IntermediateConflictPeer () : base (ResourceConstant.Layout.my_fragment) { }
			public IntermediateConflictPeer (string tag) : base (tag) { }
		}

		// Field initializers change `context` before the base call.
		public class AssignedParameterPeer (string context) : Fragment (context, null, Resource.Attribute.my_style)
		{
			readonly int length = (context = "replaced").Length;
		}
		public class RefParameterPeer (string context) : Fragment (context, null, Resource.Attribute.my_style)
		{
			readonly string replaced = Replace (ref context);
			static string Replace (ref string value) => value = "replaced";
		}

		// The JCW of the nested class has the generated name com.example.Outer$Peer_Inner.
		[Register ("com/example/Outer$Peer")]
		public class Outer : Java.Lang.Object
		{
			public class Inner : Java.Lang.Object { }
		}
		[Register ("com/example/NestedBase", DoNotGenerateAcw = true)]
		public class NestedBase : Java.Lang.Object
		{
			[Register (".ctor", "(Lcom/example/Outer$Peer_Inner;)V", "")]
			public NestedBase (Outer.Inner? inner) { }
		}
		public class NestedNullPeer () : NestedBase (null);

		public class CrossAssemblyNullPeer () : PeerLib.LibBase (null);
		""";

	static string PeerLib (bool isBound) => $$"""
		using Android.Runtime;

		namespace PeerLib;

		[Register ("com/example/LibOuter$Peer", DoNotGenerateAcw = {{(isBound ? "true" : "false")}})]
		public class LibPeer : Java.Lang.Object { }

		[Register ("com/example/LibBase", DoNotGenerateAcw = true)]
		public class LibBase : Java.Lang.Object
		{
			[Register (".ctor", "(Lcom/example/LibOuter$Peer;)V", "")]
			public LibBase (LibPeer? peer) { }
		}
		""";

	[TestMethod]
	[DataRow (OptimizationLevel.Debug)]
	[DataRow (OptimizationLevel.Release)]
	public void JavaConstructorsGiveManagedBaseArgumentsToSuper (OptimizationLevel optimization)
	{
		var framework = Compile ("Mono.Android", Framework, optimization);
		var designer = Compile ("_Microsoft.Android.Resource.Designer", Designer, optimization);
		var peerLib = Compile ("PeerLib", PeerLib (isBound: false), optimization, framework);
		var app = Compile ("App", App, optimization, framework, designer, peerLib);
		var cache = new JavaPeerScanCache ();
		var (peers, java) = Generate (cache, framework, designer, peerLib, app);

		AssertSuper (java, "AppFragment", "", "2131427356");
		AssertSuper (java, "LibFragment", "", "2131427356");
		foreach (var type in new [] { "StyledPeer", "ReorderedPeer", "LambdaPeer", "LocalFunctionPeer" }) {
			AssertSuper (java, type, "java.lang.String p0", "p0, ((java.lang.String) null), 2130903041");
		}
		AssertSuper (java, "CastPeer", "", "((java.lang.Object) \"hello\")");
		AssertSuper (java, "CastPeer", "java.lang.String p0", "((java.lang.CharSequence) p0), 1");
		AssertSuper (java, "P0PackagePeer", "", "((p0.Widget) null)");
		Assert.IsEmpty (peers.Single (p => p.ManagedTypeName == "Example.P0PackagePeer").ConstructorDiagnostics);
		AssertSuper (java, "DeepFragment", "", "2131427356");
		AssertSuper (java, "TextLeaf", "", "((java.lang.CharSequence) \"x\")");
		AssertSuper (java, "NestedNullPeer", "", "((com.example.Outer$Peer_Inner) null)");
		AssertSuper (java, "CrossAssemblyNullPeer", "", "((com.example.LibOuter$Peer) null)");

		// The JCW cannot give the managed arguments to super (...).
		foreach (var type in new [] { "DerivedFromUnfaithful", "ConflictingFragment", "RegisteredSiblingFragment", "IntermediateConflictPeer" }) {
			AssertSuper (java, type, "", "");
		}
		AssertSuper (java, "AssignedParameterPeer", "java.lang.String p0", "p0");
		AssertSuper (java, "RefParameterPeer", "java.lang.String p0", "p0");

		// The Java name of LibPeer comes from PeerLib, so a change in PeerLib must cause a new scan of App.
		var boundPeerLib = Compile ("PeerLib", PeerLib (isBound: true), optimization, framework);
		(_, java) = Generate (cache, framework, designer, boundPeerLib, app);
		AssertSuper (java, "CrossAssemblyNullPeer", "", "((com.example.LibOuter.Peer) null)");
	}

	static void AssertSuper (Dictionary<string, string> java, string type, string parameters, string arguments) =>
		Assert.Contains ($"public {type} ({parameters})\n\t{{\n\t\tsuper ({arguments});", java [type]);

	static (string Name, byte [] Image) Compile (string name, string source, OptimizationLevel optimization, params (string Name, byte [] Image) [] references)
	{
		var compilation = CSharpCompilation.Create (name,
			[CSharpSyntaxTree.ParseText (source)],
			[MetadataReference.CreateFromFile (typeof (object).Assembly.Location), .. references.Select (r => MetadataReference.CreateFromImage (r.Image))],
			new CSharpCompilationOptions (OutputKind.DynamicallyLinkedLibrary, optimizationLevel: optimization, nullableContextOptions: NullableContextOptions.Enable));
		using var stream = new MemoryStream ();
		var result = compilation.Emit (stream);
		Assert.IsTrue (result.Success, string.Join (Environment.NewLine, result.Diagnostics));
		return (name, stream.ToArray ());
	}

	static (List<JavaPeerInfo> Peers, Dictionary<string, string> Java) Generate (JavaPeerScanCache cache, params (string Name, byte [] Image) [] assemblies)
	{
		var inputs = assemblies.Select (a => new AssemblyInput (a.Name, "", new PEReader (ImmutableArray.Create (a.Image)))).ToList ();
		try {
			using var scanner = new JavaPeerScanner (frameworkAssemblyNames: new HashSet<string> (StringComparer.OrdinalIgnoreCase) { "Mono.Android" });
			var peers = scanner.Scan (inputs, cache);
			var java = new JcwJavaSourceGenerator ().GenerateContent (peers)
				.ToDictionary (s => Path.GetFileNameWithoutExtension (s.RelativePath), s => s.Content.Replace ("\r\n", "\n"));
			return (peers, java);
		} finally {
			foreach (var input in inputs) {
				input.Reader.Dispose ();
			}
		}
	}
}
