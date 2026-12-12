#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.NoEmit;
using Microsoft.Android.Sdk.TrimmableTypeMap;
using Microsoft.Android.Tasks;

namespace Xamarin.Android.Tools.Benchmarks;

[MemoryDiagnoser]
[MedianColumn]
[Config (typeof (BenchmarkConfig))]
public class TrimmableTypeMapBenchmarks
{
	public sealed class BenchmarkConfig : ManualConfig
	{
		public BenchmarkConfig ()
		{
			AddJob (Job.Default.WithToolchain (InProcessNoEmitToolchain.Instance));
		}
	}

	readonly Version runtimeVersion = new (12, 0, 0, 0);
	readonly HashSet<string> frameworkNames = new (StringComparer.OrdinalIgnoreCase) {
		"Mono.Android", "Java.Interop", "System.IO.Hashing",
	};
	readonly TrimmableTypeMapGenerator generator = new (new BenchmarkLogger ());
	readonly TypeMapAssemblyGenerator assemblyGenerator = new (new Version (12, 0, 0, 0));
	readonly JcwJavaSourceGenerator javaGenerator = new ();
	List<AssemblyInput> inputs = [];
	List<JavaPeerInfo> peers = [];
	List<JavaPeerInfo> jcwPeers = [];
	List<TypeMapAssemblyData> models = [];
	IReadOnlyList<string> registrations = [];
	Func<IReadOnlyList<string>, string>? writeRegistrations;
	delegate bool TypeResolver (string typeName, string assemblyName, out TypeDefinitionHandle handle, out AssemblyIndex? index);
	JavaPeerScanner? resolutionScanner;
	TypeResolver? resolveType;
	(string TypeName, string AssemblyName) [] references = [];

	[GlobalSetup]
	public void Setup ()
	{
		string path = Environment.GetEnvironmentVariable ("TYPEMAP_BENCHMARK_INPUTS")
			?? throw new InvalidOperationException ("Set TYPEMAP_BENCHMARK_INPUTS to an assembly directory or a path|framework list file.");
		IEnumerable<(string Path, bool Framework)> paths = Directory.Exists (path)
			? Directory.GetFiles (path, "*.dll").OrderBy (p => p, StringComparer.Ordinal).Select (p => (p, false))
			: File.ReadLines (path).Where (line => line.Length > 0).Select (line => {
				var parts = line.Split ('|');
				return (Path.GetFullPath (parts [0], Path.GetDirectoryName (Path.GetFullPath (path)) ?? ""), parts.Length > 1 && parts [1] == "1");
			});
		foreach (var item in paths) {
			var reader = new PEReader (ImmutableArray.Create (File.ReadAllBytes (item.Path)));
			if (!reader.HasMetadata || !reader.GetMetadataReader ().IsAssembly) {
				reader.Dispose ();
				continue;
			}
			var metadata = reader.GetMetadataReader ();
			string name = metadata.GetString (metadata.GetAssemblyDefinition ().Name);
			inputs.Add (new AssemblyInput (name, item.Path, reader));
			if (item.Framework) {
				frameworkNames.Add (name);
			}
		}
		var result = Execute ();
		peers = result.AllPeers.ToList ();
		jcwPeers = peers.Where (p => !p.DoNotGenerateAcw && !p.IsInterface && !p.IsKotlinValueClass).ToList ();
		registrations = result.ApplicationRegistrationTypes;
		models = peers.GroupBy (p => p.AssemblyName, StringComparer.Ordinal)
			.Select (group => assemblyGenerator.CreateModel (group.ToList (), $"_{group.Key}.TypeMap")).ToList ();
		DisposeAssemblies (result);
		var method = typeof (GenerateTrimmableTypeMap).GetMethod ("GenerateApplicationRegistrationJava", BindingFlags.Static | BindingFlags.NonPublic)
			?? throw new MissingMethodException (nameof (GenerateTrimmableTypeMap), "GenerateApplicationRegistrationJava");
		writeRegistrations = method.CreateDelegate<Func<IReadOnlyList<string>, string>> ();
		resolutionScanner = new JavaPeerScanner (null, null, frameworkNames, true, collectMarshalMethodsForNonAcw: false);
		resolutionScanner.Scan (inputs);
		var resolveMethod = typeof (JavaPeerScanner).GetMethod ("TryResolveType", BindingFlags.Instance | BindingFlags.NonPublic)
			?? throw new MissingMethodException (nameof (JavaPeerScanner), "TryResolveType");
		resolveType = resolveMethod.CreateDelegate<TypeResolver> (resolutionScanner);
		var typeReferences = new List<(string, string)> ();
		foreach (var input in inputs) {
			using var index = AssemblyIndex.Create (input.Reader, input.Name, input.Path);
			foreach (var handle in index.Reader.TypeReferences) {
				var type = index.GetTypeRef (handle, rawTypeKind: 0);
				typeReferences.Add ((type.ManagedTypeName, type.AssemblyName));
			}
		}
		references = typeReferences.ToArray ();
		if (peers.Count == 0 || jcwPeers.Count == 0) {
			throw new InvalidOperationException ("Inputs must include Java peers and at least one ACW (for example Mono.Android.dll and an Android test assembly).");
		}
		Console.WriteLine ($"Inputs: {inputs.Count} assemblies, {peers.Count} peers, {jcwPeers.Count} JCWs.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		resolutionScanner?.Dispose ();
		foreach (var input in inputs) {
			input.Reader.Dispose ();
		}
		inputs.Clear ();
	}

	[Benchmark]
	public int AssemblyIndexing ()
	{
		int count = 0;
		foreach (var input in inputs) {
			using var index = AssemblyIndex.Create (input.Reader, input.Name, input.Path);
			count += index.TypesByFullName.Count;
		}
		return count;
	}

	[Benchmark]
	public int Scan ()
	{
		using var scanner = new JavaPeerScanner (null, null, frameworkNames, true, collectMarshalMethodsForNonAcw: false);
		return scanner.Scan (inputs).Count;
	}

	[Benchmark]
	public int TypeResolution ()
	{
		var resolver = resolveType ?? throw new InvalidOperationException ("Setup has not run.");
		int count = 0;
		foreach (var reference in references) {
			if (resolver (reference.TypeName, reference.AssemblyName, out _, out _)) {
				count++;
			}
		}
		return count;
	}

	[Benchmark]
	public int Pipeline ()
	{
		var result = Execute ();
		DisposeAssemblies (result);
		return result.GeneratedJavaSources.Count;
	}

	[Benchmark]
	public int IncrementalPipeline ()
	{
		var result = Execute (emit: false);
		DisposeAssemblies (result);
		return result.GeneratedJavaSources.Count;
	}

	[Benchmark]
	public int AssemblyModelBuilding ()
	{
		int count = 0;
		foreach (var group in peers.GroupBy (p => p.AssemblyName, StringComparer.Ordinal)) {
			count += assemblyGenerator.CreateModel (group.ToList (), $"_{group.Key}.TypeMap").Entries.Count;
		}
		return count;
	}

	[Benchmark]
	public long AssemblyEmission ()
	{
		long size = 0;
		foreach (var model in models) {
			using var stream = assemblyGenerator.GenerateToStream (model, useSharedTypemapUniverse: false);
			size += stream.Length;
		}
		return size;
	}

	[Benchmark]
	public int JcwSources () => javaGenerator.GenerateContent (jcwPeers).Count;

	[Benchmark]
	public int AcwMap ()
	{
		using var writer = new StringWriter ();
		AcwMapWriter.Write (writer, peers);
		return writer.GetStringBuilder ().Length;
	}

	[Benchmark]
	public int JavaInterfaces ()
	{
		using var writer = new StringWriter ();
		AcwMapWriter.WriteInterfaces (writer, peers);
		return writer.GetStringBuilder ().Length;
	}

	[Benchmark]
	public string ApplicationRegistration () =>
		(writeRegistrations ?? throw new InvalidOperationException ("Setup has not run.")) (registrations);

	TrimmableTypeMapResult Execute (bool emit = true) => generator.Execute (
		inputs, runtimeVersion, frameworkNames,
		manifestConfig: new ManifestConfig ("com.example.benchmark",
			AndroidApiLevel: "37", SupportedOSPlatformVersion: "26", RuntimeProviderJavaName: "mono.MonoRuntimeProvider", Debug: true),
		manifestTemplate: new XDocument (new XElement ("manifest")),
		collectMarshalMethodsForNonAcw: false,
		includeBuiltInValueTypeUniverses: true,
		shouldGenerateTypeMapAssembly: emit ? null : (_, _) => false);

	static void DisposeAssemblies (TrimmableTypeMapResult result)
	{
		foreach (var assembly in result.GeneratedAssemblies) {
			assembly.Content.Dispose ();
		}
	}

	public void WriteSnapshot (string directory)
	{
		if (Directory.Exists (directory)) {
			throw new IOException ($"Snapshot directory already exists: {directory}");
		}
		Directory.CreateDirectory (directory);
		var result = Execute ();
		try {
			foreach (var assembly in result.GeneratedAssemblies) {
				using var file = File.Create (Path.Combine (directory, assembly.Name + ".dll"));
				assembly.Content.CopyTo (file);
			}
			foreach (var source in result.GeneratedJavaSources) {
				string path = Path.Combine (directory, "java", source.RelativePath);
				Directory.CreateDirectory (Path.GetDirectoryName (path) ?? throw new InvalidOperationException (path));
				File.WriteAllText (path, source.Content);
			}
			using (var writer = File.CreateText (Path.Combine (directory, "acw-map.txt"))) {
				AcwMapWriter.Write (writer, result.AllPeers);
			}
			using (var writer = File.CreateText (Path.Combine (directory, "java-interfaces.txt"))) {
				AcwMapWriter.WriteInterfaces (writer, result.AllPeers);
			}
			File.WriteAllText (Path.Combine (directory, "ApplicationRegistration.java"), ApplicationRegistration ());
			File.WriteAllText (Path.Combine (directory, "AndroidManifest.xml"),
				result.Manifest?.Document.ToString () ?? throw new InvalidOperationException ("No manifest generated."));
		} finally {
			DisposeAssemblies (result);
		}
	}

	sealed class BenchmarkLogger : ITrimmableTypeMapLogger
	{
		public void LogNoJavaPeerTypesFound () { }
		public void LogJavaPeerScanInfo (int assemblyCount, int peerCount) { }
		public void LogGeneratingJcwFilesInfo (int jcwPeerCount, int totalPeerCount) { }
		public void LogDeferredRegistrationTypesInfo (int typeCount) { }
		public void LogGeneratedTypeMapAssemblyInfo (string assemblyName, int typeCount) { }
		public void LogGeneratedRootTypeMapInfo (int assemblyReferenceCount) { }
		public void LogGeneratedTypeMapAssembliesInfo (int assemblyCount) { }
		public void LogGeneratedJcwFilesInfo (int sourceCount) { }
		public void LogRootingManifestReferencedTypeInfo (string javaTypeName, string managedTypeName) { }
		public void LogManifestReferencedTypeNotFoundWarning (string javaTypeName) { }
		public void LogInvalidManifestPlaceholderWarning (string placeholders) { }
		public void LogUnresolvableJavaPeerSkippedWarning (string managedTypeName, string assemblyName, string unresolvedTypeName, string unresolvedAssemblyName, string unresolvedAssemblyPath) { }
		public void LogInvalidJavaNameError (string javaName, string invalidIdentifier) => throw new InvalidOperationException ($"{javaName}: {invalidIdentifier}");
		public void LogDuplicateJavaTypeError (string javaName) => throw new InvalidOperationException (javaName);
		public void LogDuplicateJavaTypeDetailsError (string javaName, string managedTypeName) => throw new InvalidOperationException ($"{javaName}: {managedTypeName}");
		public void LogExportFieldWithParametersError () => throw new InvalidOperationException ("Export field with parameters.");
		public void LogExportOnGenericTypeError () => throw new InvalidOperationException ("Export on generic type.");
		public void LogExportFieldOnGenericTypeError () => throw new InvalidOperationException ("Export field on generic type.");
		public void LogExportFieldReturnsVoidError () => throw new InvalidOperationException ("Export field returns void.");
		public void LogUnsupportedExportSignatureError (string memberName, string managedTypeName) => throw new InvalidOperationException ($"{managedTypeName}.{memberName}");
		public void LogAmbiguousConstructorSignatureError (string managedTypeName, string jniSignature) => throw new InvalidOperationException ($"{managedTypeName}: {jniSignature}");
		public void LogUnsupportedConstructorParameterTypeError (string managedTypeName, string parameterType) => throw new InvalidOperationException ($"{managedTypeName}: {parameterType}");
		public void LogMissingBaseConstructorError (string managedTypeName, string jniSignature) => throw new InvalidOperationException ($"{managedTypeName}: {jniSignature}");
		public void LogInvalidSuperArgumentsStringError (string managedTypeName, string superArgumentsString) => throw new InvalidOperationException ($"{managedTypeName}: {superArgumentsString}");
		public void LogRidSpecificCallbackMetadataMismatchError (string assemblyName, string firstPath, string secondPath) => throw new InvalidOperationException ($"{assemblyName}: {firstPath}, {secondPath}");
		public void LogCustomJavaObjectError (string managedTypeName) => throw new InvalidOperationException (managedTypeName);
		public void LogCustomJavaObjectWarning (string managedTypeName) { }
	}
}
