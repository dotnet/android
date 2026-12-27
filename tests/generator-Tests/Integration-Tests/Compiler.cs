using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	public static class Compiler
	{
		private static string supportFilePath = typeof (Compiler).Assembly.Location;
		private static string unitTestFrameworkAssemblyPath = typeof (Assert).Assembly.Location;

		public static Assembly Compile (Xamarin.Android.Binder.CodeGeneratorOptions options,
			string assemblyFileName, IEnumerable<string> AdditionalSourceDirectories,
			out bool hasErrors, out string output, bool allowWarnings)
		{
			// Gather all the files we need to compile
			var generatedCodePath = options.ManagedCallableWrapperSourceOutputDirectory;
			var sourceFiles = Directory.EnumerateFiles (generatedCodePath, "*.cs",
				SearchOption.AllDirectories).ToList ();
			sourceFiles = sourceFiles.Select (x => Path.GetFullPath (x)).ToList ();

			var supportFiles = Directory.EnumerateFiles (Path.Combine (Path.GetDirectoryName (supportFilePath), "SupportFiles"),
				"*.cs", SearchOption.AllDirectories);
			sourceFiles.AddRange (supportFiles);

			foreach (var dir in AdditionalSourceDirectories) {
				var additonal = Directory.EnumerateFiles (dir, "*.cs", SearchOption.AllDirectories);
				sourceFiles.AddRange (additonal);
			}

			var preprocessorSymbols = new List<string> ();
			preprocessorSymbols.Add ("NET");

			var parseOptions = new CSharpParseOptions (preprocessorSymbols:preprocessorSymbols);


			// Parse the source files
			var syntax_trees = sourceFiles.Distinct ()
				.Select (s => CSharpSyntaxTree.ParseText (File.ReadAllText (s), options:parseOptions))
				.ToArray ();

			// Set up the assemblies we need to reference
			var referencePaths = GetReferencePaths ();

			var references = referencePaths.Select (p => MetadataReference.CreateFromFile (p)).ToArray ();

			string testCommandLine =
				$"csc -noconfig -nostdlib \"-out:{Path.GetFileName (assemblyFileName)}\" " +
				$"-unsafe -t:library " +
				string.Join (" ", preprocessorSymbols.Select (p => $"\"-define:{p}\"")) + " " +
				string.Join (" ", referencePaths.Select (p => $"\"-r:{p}\"")) + " " +
				string.Join (" ", sourceFiles)
				;

			Console.WriteLine ($"# Trying to compile: {testCommandLine}");

			return Compile (Path.GetFileName (assemblyFileName), syntax_trees, references, out hasErrors, out output, allowWarnings);
		}

		public static Assembly CompileSources (IEnumerable<string> sources, out bool hasErrors, out string output)
			=> CompileSources (sources, out hasErrors, out output, out _);

		public static Assembly CompileSources (IEnumerable<string> sources, out bool hasErrors, out string output, out byte [] assemblyImage,
			bool allowWarnings = true, string referenceWithSupportFiles = null)
		{
			var supportFiles = Directory.EnumerateFiles (Path.Combine (Path.GetDirectoryName (supportFilePath), "SupportFiles"),
				"*.cs", SearchOption.AllDirectories);
			var parseOptions = new CSharpParseOptions (preprocessorSymbols: new [] { "NET" });
			if (referenceWithSupportFiles == null)
				sources = sources.Concat (supportFiles.Select (File.ReadAllText));
			var syntaxTrees = sources.Select (s => CSharpSyntaxTree.ParseText (s, parseOptions));
			var referencePaths = GetReferencePaths ().AsEnumerable ();
			if (referenceWithSupportFiles != null)
				referencePaths = referencePaths.Append (referenceWithSupportFiles);
			var references = referencePaths.Select (p => MetadataReference.CreateFromFile (p));

			return Compile ("GeneratedCallbacks_" + Guid.NewGuid ().ToString ("N"), syntaxTrees, references,
				out hasErrors, out output, allowWarnings, out assemblyImage);
		}

		static string [] GetReferencePaths ()
		{
			var binDir = Path.GetDirectoryName (typeof (BaseGeneratorTest).Assembly.Location);
			var facDir = GetFacadesPath ();
			return new [] {
				unitTestFrameworkAssemblyPath,
				typeof (object).Assembly.Location,
				typeof (Enumerable).Assembly.Location,
				typeof (Uri).Assembly.Location,
				Path.Combine (binDir, "Java.Interop.dll"),
				Path.Combine (facDir, "netstandard.dll"),
				Path.Combine (facDir, "System.Runtime.dll"),
			};
		}

		static Assembly Compile (string assemblyName, IEnumerable<SyntaxTree> syntaxTrees, IEnumerable<MetadataReference> references,
			out bool hasErrors, out string output, bool allowWarnings)
			=> Compile (assemblyName, syntaxTrees, references, out hasErrors, out output, allowWarnings, out _);

		static Assembly Compile (string assemblyName, IEnumerable<SyntaxTree> syntaxTrees, IEnumerable<MetadataReference> references,
			out bool hasErrors, out string output, bool allowWarnings, out byte [] assemblyImage)
		{
			// Compile!
			var compilation = CSharpCompilation.Create (
			    assemblyName,
			    syntaxTrees: syntaxTrees,
			    references: references,
			    options: new CSharpCompilationOptions (OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

			// Save assembly to a memory stream and load it with reflection
			using (var ms = new MemoryStream ()) {
				var result = compilation.Emit (ms);
				var success = result.Success && (allowWarnings || !result.Diagnostics.Any (d => d.Severity == DiagnosticSeverity.Warning));

				if (!success) {
					var failures = result.Diagnostics.Where (diagnostic =>
					     diagnostic.Severity == DiagnosticSeverity.Warning ||
					     diagnostic.Severity == DiagnosticSeverity.Error);

					hasErrors = true;
					output = OutputDiagnostics (failures);
					assemblyImage = null;
				} else {
					assemblyImage = ms.ToArray ();

					hasErrors = false;
					output = null;

					return Assembly.Load (assemblyImage);
				}
			}

			return null;
		}

		static string GetFacadesPath ()
		{
			var env = Environment.GetEnvironmentVariable ("FACADES_PATH");
			if (env != null)
				return env;

			var dir = Path.GetDirectoryName (typeof (object).Assembly.Location);
			var facades = Path.Combine (dir, "Facades");
			if (Directory.Exists (facades))
				return facades;

			return dir;
		}

		static string OutputDiagnostics (IEnumerable<Diagnostic> diagnostics)
		{
			var sb = new StringBuilder ();

			foreach (var d in diagnostics)
				sb.AppendLine ($"{d.Id}: {d.GetMessage ()} ({d.Location})");

			return sb.ToString ();
		}
	}
}
