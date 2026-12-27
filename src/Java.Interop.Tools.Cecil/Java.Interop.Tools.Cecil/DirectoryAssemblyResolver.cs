//
// AssemblyResolver.cs
//
// Author:
//   Jb Evain (jbevain@novell.com)
//   Jonathan Pryor (jpryor@novell.com)
//
// (C) 2010 Novell, Inc.
//
// Permission is hereby granted, free of charge, to any person obtaining
// a copy of this software and associated documentation files (the
// "Software"), to deal in the Software without restriction, including
// without limitation the rights to use, copy, modify, merge, publish,
// distribute, sublicense, and/or sell copies of the Software, and to
// permit persons to whom the Software is furnished to do so, subject to
// the following conditions:
//
// The above copyright notice and this permission notice shall be
// included in all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
// EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
// MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
// NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
// LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
// OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
// WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
//

using System.Globalization;
using System;
using System.Diagnostics;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Reflection;

using Java.Interop.Tools.Diagnostics;

using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Java.Interop.Tools.Cecil {

	public static class AssemblyResolverCoda {

		public static AssemblyDefinition GetAssembly (this IAssemblyResolver resolver, string fileName)
		{
			return resolver.Resolve (AssemblyNameReference.Parse (Path.GetFileNameWithoutExtension (fileName)));
		}
	}

	/*
	 * IAssemblyResolver which looks for assembly references within
	 * DirectoryAssemblyResolver.SearchDirectories, in SearchDirectories order.
	 *
	 * Can't use Mono.Cecil.BaseAssemblyResolver as that special-cases
	 * mscorlib.dll and tries a directory based on
	 * `typeof (object).Module.FullyQualifiedName`, which will never be valid.
	 */
	public class DirectoryAssemblyResolver : IAssemblyResolver {

		public ICollection<string> SearchDirectories {get; private set;}

		readonly List<MemoryMappedViewStream> viewStreams = new List<MemoryMappedViewStream> ();
		Dictionary<string, AssemblyDefinition?> cache;
		bool loadDebugSymbols;
		Action<TraceLevel, string>              logger;

		ReaderParameters                        loadReaderParameters;

		static  readonly    ReaderParameters    DefaultLoadReaderParameters = new ReaderParameters {
		};

		[Obsolete ("Use DirectoryAssemblyResolver(Action<TraceLevel, string>, bool, ReaderParameters)")]
		public DirectoryAssemblyResolver (Action<string, object[]> logWarnings, bool loadDebugSymbols, ReaderParameters? loadReaderParameters = null)
			: this ((TraceLevel level, string value) => logWarnings?.Invoke ("{0}", new[]{value}), loadDebugSymbols, loadReaderParameters)
		{
			if (logWarnings == null)
				throw new ArgumentNullException (nameof (logWarnings));
		}

		public DirectoryAssemblyResolver (Action<TraceLevel, string> logger, bool loadDebugSymbols, ReaderParameters? loadReaderParameters = null)
		{
			if (logger == null)
				throw new ArgumentNullException (nameof (logger));
			cache = new Dictionary<string, AssemblyDefinition?> ();
			this.loadDebugSymbols = loadDebugSymbols;
			this.logger       = logger;
			SearchDirectories = new List<string> ();
			this.loadReaderParameters = loadReaderParameters ?? DefaultLoadReaderParameters;
		}

		public void Dispose ()
		{
			Dispose (disposing: true);
			GC.SuppressFinalize (this);
		}

		protected virtual void Dispose (bool disposing)
		{
			if (!disposing || cache == null)
				return;
			foreach (var e in cache) {
				e.Value?.Dispose ();
			}
			cache.Clear ();
			foreach (var viewStream in viewStreams) {
				viewStream.Dispose ();
			}
			viewStreams.Clear ();
		}

		public Dictionary<string, AssemblyDefinition?> ToResolverCache ()
		{
			return new Dictionary<string, AssemblyDefinition?>(cache);
		}

		public bool AddToCache (AssemblyDefinition assembly)
		{
			var name = Path.GetFileNameWithoutExtension (assembly.MainModule.FileName);

			if (cache.ContainsKey (name))
				return false;

			cache [name] = assembly;

			return true;
		}

		public virtual AssemblyDefinition? Load (string fileName, bool forceLoad = false)
		{
			AssemblyDefinition? assembly = null;
			var name = Path.GetFileNameWithoutExtension (fileName);
			if (!forceLoad && cache.TryGetValue (name, out assembly))
				return assembly;

			try {
				assembly  = ReadAssembly (fileName);
			} catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException) {
				// These are ok, we can return null
				return null;
			} catch (Exception e) {
				Diagnostic.Error (9, e, Localization.Resources.CecilResolver_XA0009, fileName);
			}
			cache [name] = assembly;
			return assembly;
		}

		protected virtual AssemblyDefinition ReadAssembly (string file)
		{
			var reader_parameters = new ReaderParameters () {
				ApplyWindowsRuntimeProjections  = loadReaderParameters.ApplyWindowsRuntimeProjections,
				AssemblyResolver                = this,
				MetadataImporterProvider        = loadReaderParameters.MetadataImporterProvider,
				InMemory                        = loadReaderParameters.InMemory,
				MetadataResolver                = loadReaderParameters.MetadataResolver,
				ReadingMode                     = loadReaderParameters.ReadingMode,
				ReadWrite                       = loadReaderParameters.ReadWrite,
				ReflectionImporterProvider      = loadReaderParameters.ReflectionImporterProvider,
				SymbolReaderProvider            = loadReaderParameters.SymbolReaderProvider,
			};
			try {
				return LoadFromMemoryMappedFile (file, reader_parameters, loadDebugSymbols);
			} catch (Exception ex) {
				if (!loadDebugSymbols)
					throw;
				logger (
						TraceLevel.Verbose,
						$"Failed to read '{file}' with debugging symbols. Retrying to load it without it. Error details are logged below.");
				logger (TraceLevel.Verbose, ex.ToString ());
				reader_parameters.ReadSymbols = false;
				reader_parameters.SymbolReaderProvider = null;
				return LoadFromMemoryMappedFile (file, reader_parameters, loadSymbols: false);
			} finally {
				reader_parameters.SymbolStream?.Dispose ();
			}
		}

		AssemblyDefinition LoadFromMemoryMappedFile (string file, ReaderParameters options, bool loadSymbols)
		{
			// We can't use MemoryMappedFile when ReadWrite is true
			if (options.ReadWrite) {
				if (loadSymbols) {
					LoadSymbols (file, options, File.OpenRead);
				}
				return AssemblyDefinition.ReadAssembly (file, options);
			}

			// We know the capacity for disposables
			var disposables = new List<IDisposable> (
				(1 + (loadSymbols ? 1 : 0)) * OpenMemoryMappedViewStream_disposables_Add_calls);
			try {
				if (loadSymbols) {
					LoadSymbols (file, options, f => OpenMemoryMappedViewStream (f, disposables));
				}

				var viewStream = OpenMemoryMappedViewStream (file, disposables);
				AssemblyDefinition result = ModuleDefinition.ReadModule (viewStream, options).Assembly;

				// Transfer ownership to `viewStreams` collection
				viewStreams.Add (viewStream);
				disposables.Remove (viewStream);
				if (options.SymbolStream is MemoryMappedViewStream m) {
					viewStreams.Add (m);
					disposables.Remove (m);
					options.SymbolStream = null; // Prevents caller from disposing
				}
				return result;
			} finally {
				for (int i = disposables.Count - 1; i >= 0; i--) {
					disposables [i].Dispose ();
				}
			}
		}

		static void LoadSymbols (string assemblyPath, ReaderParameters options, Func<string, Stream> getStream)
		{
			var symbolStream = options.SymbolStream;
			if (symbolStream == null) {
				var symbolPath = Path.ChangeExtension (assemblyPath, ".pdb");
				if (File.Exists (symbolPath)) {
					symbolStream = getStream (symbolPath);
				}
			}
			if (symbolStream == null) {
				options.SymbolReaderProvider ??= EmbeddedSymbolReaderProvider.Instance;
			}
			options.ReadSymbols = true;
			options.SymbolStream = symbolStream;
		}

		// Reads only embedded portable PDBs; returns null when there is none.
		sealed class EmbeddedSymbolReaderProvider : ISymbolReaderProvider
		{
			public static readonly EmbeddedSymbolReaderProvider Instance = new EmbeddedSymbolReaderProvider ();

			static readonly EmbeddedPortablePdbReaderProvider embedded = new EmbeddedPortablePdbReaderProvider ();

			public ISymbolReader? GetSymbolReader (ModuleDefinition module, string fileName)
			{
				if (!module.HasDebugHeader)
					return null;
				foreach (var entry in module.GetDebugHeader ().Entries) {
					if (entry.Directory.Type == ImageDebugType.EmbeddedPortablePdb)
						return embedded.GetSymbolReader (module, fileName);
				}
				return null;
			}

			public ISymbolReader? GetSymbolReader (ModuleDefinition module, Stream symbolStream) => null;
		}

		/// <summary>
		/// Number of times OpenMemoryMappedViewStream() calls disposables.Add()
		/// </summary>
		const int OpenMemoryMappedViewStream_disposables_Add_calls = 3;

		static MemoryMappedViewStream OpenMemoryMappedViewStream (string file, List<IDisposable> disposables)
		{
			// Create stream because CreateFromFile(string, ...) uses FileShare.None which is too strict
			var fileStream = new FileStream (file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: false);
			disposables.Add (fileStream);

			var mappedFile = MemoryMappedFile.CreateFromFile (
				fileStream, null, fileStream.Length, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
			disposables.Add (mappedFile);

			var viewStream = mappedFile.CreateViewStream (0, 0, MemoryMappedFileAccess.Read);
			disposables.Add (viewStream);

			return viewStream;
		}

		public AssemblyDefinition GetAssembly (string fileName)
		{
			return Resolve (Path.GetFileNameWithoutExtension (fileName));
		}

		public AssemblyDefinition Resolve (string fullName)
		{
			return Resolve (fullName, null);
		}

		public AssemblyDefinition Resolve (string fullName, ReaderParameters? parameters)
		{
			return Resolve (AssemblyNameReference.Parse (fullName), parameters);
		}

		public AssemblyDefinition Resolve (AssemblyNameReference reference)
		{
			return Resolve (reference, null);
		}

		public string FindAssemblyFile (string fullName)
		{
			return FindAssemblyFile (AssemblyNameReference.Parse (fullName));
		}

		public string FindAssemblyFile (AssemblyNameReference reference)
		{
			var name = reference.Name;

			string? assembly;
			foreach (var dir in SearchDirectories)
				if ((assembly = SearchDirectory (name, dir)) != null)
					return assembly;

			throw new System.IO.FileNotFoundException (
				string.Format (CultureInfo.InvariantCulture, "Could not load assembly '{0}, Version={1}, Culture={2}, PublicKeyToken={3}'. Perhaps it doesn't exist in the Mono for Android profile?",
						name,
						reference.Version,
						string.IsNullOrEmpty (reference.Culture) ? "neutral" : reference.Culture,
						reference.PublicKeyToken == null
						? "null"
						: string.Join ("", reference.PublicKeyToken.Select(b => b.ToString ("x2", CultureInfo.InvariantCulture)))),
				name + ".dll");
		}

		public AssemblyDefinition Resolve (AssemblyNameReference reference, ReaderParameters? parameters)
		{
			var name = reference.Name;

			AssemblyDefinition? assembly;
			if (cache.TryGetValue (name, out assembly)) {
				if (assembly is null)
					throw CreateLoadException (reference);

				return assembly;
			}

			string? assemblyFile;
			AssemblyDefinition? candidate = null;
			foreach (var dir in SearchDirectories) {
				if ((assemblyFile = SearchDirectory (name, dir)) != null) {
					var loaded = Load (assemblyFile);
					if (Array.Equals (loaded?.Name.MetadataToken, reference.MetadataToken))
						return loaded;
					candidate = candidate ?? loaded;
				}
			}
			// signature mismatch, but return it as it used to do.
			if (candidate != null)
				return candidate;

			throw CreateLoadException (reference);
		}

		static FileNotFoundException CreateLoadException (AssemblyNameReference reference)
		{
			return new System.IO.FileNotFoundException (
					string.Format (CultureInfo.InvariantCulture, "Could not load assembly '{0}, Version={1}, Culture={2}, PublicKeyToken={3}'. Perhaps it doesn't exist in the Mono for Android profile?",
						reference.Name,
						reference.Version,
						string.IsNullOrEmpty (reference.Culture) ? "neutral" : reference.Culture,
						reference.PublicKeyToken == null
						? "null"
						: string.Join ("", reference.PublicKeyToken.Select (b => b.ToString ("x2", CultureInfo.InvariantCulture)))),
					reference.Name + ".dll");
		}

		string? SearchDirectory (string name, string directory)
		{
			if (Path.IsPathRooted (name) && File.Exists (name))
				return name;

			var file = Path.Combine (directory, name + ".dll");
			if (File.Exists (file))
				return file;

			file = Path.Combine (directory, name + ".exe");
			if (File.Exists (file))
				return file;

			return null;
		}
	}
}
