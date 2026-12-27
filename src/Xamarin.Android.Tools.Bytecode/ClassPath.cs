using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using System.Text;

namespace Xamarin.Android.Tools.Bytecode {

	public enum JavaDocletType {
		DroidDoc,
		DroidDoc2,
		Java6,
		Java7,
		Java8,
		_ApiXml,
		JavaApiParameterNamesXml,
	}

	public class ClassPath {

		IList<ClassFile> classFiles = new List<ClassFile> ();

		public string? ApiSource { get; set; }

		public IEnumerable<string>? DocumentationPaths { get; set; }

		public string? AndroidFrameworkPlatform { get; set; }

		public bool AutoRename { get; set; }

		// Kotlin opt-in marker annotations (JNI name to `@RequiresOptIn` message), for example from reference .jar files.
		// Markers declared in this ClassPath are found automatically.
		public IDictionary<string, string> OptInMarkers { get; } = new Dictionary<string, string> (StringComparer.Ordinal);

		public ClassPath (string? path = null)
		{
			if (path == null || string.IsNullOrEmpty (path))
				return;

			Load (path);
		}

		public void Load (string filePath)
		{
			if (IsJmodFile (filePath)) {
				using (var source   = File.OpenRead (filePath)) {
					var slice       = new PartialStream (source, 4);
					Load (slice);
				}
				return;
			}
			if (IsJarFile (filePath)) {
				using (var jarStream = File.OpenRead (filePath)) {
					Load (jarStream);
				}
				return;
			}
			throw new ArgumentException ($"`{filePath}` is not a supported file format.", nameof (filePath));
		}

		public void Load (Stream jarStream, bool leaveOpen = false)
		{
			ArgumentNullException.ThrowIfNull (jarStream);

			using (var jar = CreateZipArchive (jarStream, leaveOpen)) {
				foreach (var entry in jar.Entries) {
					if (!ShouldLoadEntry (entry))
						continue;

					using (var entry_stream = entry.Open ())
					using (var s = new BufferedStream (entry_stream)) {
						try {
							var c   = new ClassFile (s);
							Add (c);
						} catch (Exception e) {
							Log.Warning (0, "class-parse: warning: Could not load .jar entry '{0}': {1}",
									entry.Name, e);
						}
					}
				}
			}
		}

		static bool ShouldLoadEntry (ZipArchiveEntry entry)
		{
			if (entry.Length == 0)
				return false;

			if (entry.Name.EndsWith (".jnilib", StringComparison.OrdinalIgnoreCase))
				return false;

			using var s = entry.Open ();

			return ClassFile.IsClassFile (s);
		}

		static ZipArchive CreateZipArchive (Stream jarStream, bool leaveOpen)
		{
			var encoding    = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false);

			return new ZipArchive (jarStream, ZipArchiveMode.Read, leaveOpen: leaveOpen, entryNameEncoding: encoding);
		}

		public void Add (ClassFile classFile)
		{
			classFiles.Add (classFile);
		}

		public void Add (ClassPath classPath, bool removeModules = true)
		{
			classPath.FixupModuleVisibility (removeModules);
			foreach (var c in classPath.classFiles) {
				Add (c);
			}
		}

		public ReadOnlyDictionary<string, List<ClassFile>> GetPackages ()
		{
			var packages = new Dictionary<string, List<ClassFile>> ();
			foreach (var c in classFiles) {
				if (!packages.TryGetValue (c.PackageName, out var list))
					packages.Add (c.PackageName, list = new List<ClassFile> ());
				list.Add (c);
			}
			return new ReadOnlyDictionary<string, List<ClassFile>> (packages);
		}

		// Returns the `package-info.class` for the given package, if any.
		public ClassFile? GetPackageInfo (string packageName)
		{
			foreach (var c in classFiles) {
				if (c.IsPackageInfo && c.PackageName == packageName)
					return c;
			}
			return null;
		}

		public static bool IsJarFile (string jarFile)
		{
			ArgumentNullException.ThrowIfNull (jarFile);
			try {
				using (var f = File.OpenRead (jarFile))
				using (new ZipArchive (f)) {
					return true;
				}
			}
			catch (Exception) {
				return false;
			}
		}

		public static bool IsJmodFile (string jmodFile)
		{
			ArgumentNullException.ThrowIfNull (jmodFile);
			try {
				using var f = File.OpenRead (jmodFile);
				var h = new byte[4];
				if (f.Read (h, 0, h.Length) != 4) {
					return false;
				}
				return h[0] == 0x4a && h[1] == 0x4d && h[2] == 0x01 && h[3] == 0x00;
			}
			catch (Exception) {
				return false;
			}
		}

		XAttribute? GetApiSource ()
		{
			if (string.IsNullOrEmpty (ApiSource))
				return null;
			return new XAttribute ("api-source", ApiSource);
		}

		XAttribute? GetPlatform ()
		{
			if (string.IsNullOrEmpty (AndroidFrameworkPlatform))
				return null;
			return new XAttribute ("platform", AndroidFrameworkPlatform);
		}

		bool IsGeneratedName (string parameterName)
		{
			return parameterName.StartsWith ("p", StringComparison.Ordinal) && parameterName.Length > 1 && Char.IsDigit (parameterName [1]);
		}

		IEnumerable<ClassFile> GetDescendants (ClassFile theClass, IList<ClassFile> classFiles)
		{
			for (var c = classFiles.FirstOrDefault(x => IsDescendedFrom (x, theClass.ThisClass)); 
					c != null;
					c = classFiles.FirstOrDefault(x => IsDescendedFrom (x, c.ThisClass)))
				yield return c;
		}

		IEnumerable<ClassFile> GetInterfaceImplemetations (ClassFile iface, IList<ClassFile> classFiles)
		{
			return classFiles.Where (x =>  ImplementsInterface(x, iface));
		}

		public bool IsDescendedFrom (ClassFile classToCheck, ConstantPoolClassItem baseClass)
		{
			if (classToCheck.SuperClass == null && baseClass == null)
				return true;
			if (classToCheck.SuperClass == null || baseClass == null)
				return false;
			return classToCheck.SuperClass.Name.Value == baseClass.Name.Value;
		}

		public bool ImplementsInterface (ClassFile classToCheck, ClassFile targetInteface)
		{
			return classToCheck.GetInterfaces ().Any (iface => targetInteface.ThisClass.Name.Value == iface.BinaryName);
		}

		void FixUpParameters (ClassFile toUpdate, List<ClassFile> implementations)
		{
			foreach (var method in toUpdate.Methods) {
				var targetParams = method.GetParameters ();
				if (targetParams.All (p => !IsGeneratedName (p.Name)))
					continue;
				var candidates =
					(from  candidateMethod in implementations.SelectMany (x => x.Methods)
					 where candidateMethod.Name == method.Name
					 where candidateMethod.Descriptor == method.Descriptor
					 let   candidateParams = candidateMethod.GetParameters ()
					 where candidateParams.Length == targetParams.Length
					 where candidateParams.All (p => !IsGeneratedName (p.Name))
					 select candidateParams);
				if (!candidates.Any ())
					continue;

				var parameters = new List<ParameterInfo> [targetParams.Length];
				foreach (var candidate in candidates) {
					for (int i = 0; i < candidate.Length; i++) {
						if (parameters [i] == null)
							parameters [i] = new List<ParameterInfo> ();
						parameters [i].Add (candidate [i]);
					}
				}

				for (int i = 0; i < parameters.Length; i++) {
					var r  = parameters [i].GroupBy (x => x.Name)
						.Select (group => new { 
							Name = group.Key, 
							Count = group.Count () 
						})
						.OrderByDescending (x => x.Count)
						.FirstOrDefault ();
					if (r != null)
						targetParams [i].Name = r.Name;
				}
			}
		}

		void FixUpParametersFromClasses ()
		{
			// Fix up the Parameters on all the abstract classes
			// and interfaces. We do the abstact classes first because
			// many interfaces are implemented in abstract classes. This
			// is the easiest way to ensure that the parameter name changes
			// percolate up.
			foreach (var abstractClass in classFiles.Where(c =>
							(c.AccessFlags & ClassAccessFlags.Abstract) != 0 &&
							(c.AccessFlags & ClassAccessFlags.Interface) == 0)) {

				List<ClassFile> implementations = GetDescendants (abstractClass, classFiles)
					.ToList();
				if (!implementations.Any ())
					continue;
				FixUpParameters (abstractClass, implementations);
			}
			foreach (var iface in classFiles.Where(c =>
						(c.AccessFlags & ClassAccessFlags.Abstract) != 0 &&
						(c.AccessFlags & ClassAccessFlags.Interface) != 0)) {
				List<ClassFile> implementations = GetInterfaceImplemetations (iface, classFiles)
					.ToList();
				if (!implementations.Any ())
					continue;
				for (int i=0; i < implementations.Count; i++) {
					implementations.AddRange ( GetDescendants (implementations [i], classFiles)
							.Where (x => !implementations.Contains(x)));
				}
				FixUpParameters (iface, implementations);
			}
		}

		void FixupParametersFromDocs (XElement api)
		{
			if (DocumentationPaths == null)
				return;
			foreach (var path in DocumentationPaths) {
				if (!Directory.Exists (path) && !File.Exists (path))
					continue;
				FixupParametersFromDocs (api, path);
			}
		}

		IJavaMethodParameterNameProvider CreateDocScraper (string src)
		{
			switch (JavaMethodParameterNameProvider.GetDocletType (src)) {
			default: return new DroidDoc2Scraper (src);
			case JavaDocletType.DroidDoc: return new DroidDocScraper (src);
			case JavaDocletType.Java6: return new JavaDocScraper (src);
			case JavaDocletType.Java7: return new Java7DocScraper (src);
			case JavaDocletType.Java8: return new Java8DocScraper (src);
			case JavaDocletType._ApiXml: return new ApiXmlDocScraper (src);
			case JavaDocletType.JavaApiParameterNamesXml: return new JavaParameterNamesLoader (src);
			}
		}

		void FixupParametersFromDocs (XElement api, string path)
		{
			var jdoc = CreateDocScraper (path);
			var elements = api.XPathSelectElements ("./package/class[@visibility = 'public' or @visibility = 'protected']").ToList ();
			elements.AddRange (api.XPathSelectElements ("./package/interface[@visibility = 'public' or @visibility = 'protected']"));
			foreach (var elem in elements) {
				var currentpackage = elem.Parent?.Attribute ("name")?.Value ?? "";
				var className = elem.Attribute ("name")?.Value;

				if (className == null)
					continue;

				var methodsAndConstructors = elem.XPathSelectElements ("./method[@visibility = 'public' or @visibility = 'protected']").ToList ();
				methodsAndConstructors.AddRange (elem.XPathSelectElements ("./constructor[@visibility = 'public' or @visibility = 'protected']"));

				foreach (var method in methodsAndConstructors) {
					var currentMethod = method.Attribute ("name")?.Value;
					if (currentMethod == null)
						continue;

					var parameterElements = method.Elements ("parameter").ToList ();
					if (!parameterElements.Select (x => x.Attribute ("name")?.Value).Any (p => p != null && IsGeneratedName (p)))
						continue;

					var parameterTypes = parameterElements
						.Select (p => new JavaMethodParameterTypeInfo (
								jniType: (string?) p.Attribute ("jni-type") ?? "",
								javaType: (string?) p.Attribute ("type") ?? ""))
						.ToArray ();

					if (!parameterTypes.Any ())
						continue;

					var nameInfo = new JavaMethodParameterNameInfo (
							currentpackage,
							className,
							currentMethod,
							(string?) method.Attribute ("jni-signature"),
							parameterTypes,
							isVarArgs: false
					);

					var pnames = jdoc.GetParameterNames (nameInfo);
					if (pnames == null || pnames.Length != parameterElements.Count)
						continue;
					for (int i = 0; i < parameterElements.Count; i++) {
						var a = parameterElements [i].Attribute ("name");
						if (a == null)
							continue;
						a.Value = pnames [i];
					}
				}
			}
		}

		public XElement ToXElement ()
		{
			// In general, don't do this. It brings metadata fixup incompatibility.
			// API XML incompatibility makes adoption of class-parse impossible and
			// goes against the entire purpose of class-parse existence.
			// Bringing metadata fixup incompatibility means more API difference bugs.
			// This optional behavior is to bring compatibility with old behavior.
			if (AutoRename)
				FixUpParametersFromClasses ();

			KotlinFixups.Fixup (classFiles);
			FixupModuleVisibility (removeModules: true);

			var optInMarkers = new Dictionary<string, string> (OptInMarkers, StringComparer.Ordinal);
			foreach (var marker in GetOptInMarkers ())
				optInMarkers [marker.Key] = marker.Value;

			var packagesDictionary = GetPackages ();
			var packageInfos = packagesDictionary.ToDictionary (
				kv => kv.Key,
				kv => kv.Value.FirstOrDefault (c => c.IsPackageInfo));
			var api = new XElement ("api",
					GetApiSource (),
					GetPlatform (),
					packagesDictionary.Keys.OrderBy (p => p, StringComparer.OrdinalIgnoreCase)
					.Select (p => new XElement ("package",
						new XAttribute ("name", p),
						new XAttribute ("jni-name", p.Replace ('.', '/')),
						packagesDictionary [p].Where (c => !c.IsPackageInfo)
						.OrderBy (c => c.ThisClass.Name.Value, StringComparer.OrdinalIgnoreCase)
						.Select (c => new XmlClassDeclarationBuilder (c, packageInfos [p]) { OptInMarkers = optInMarkers }.ToXElement ()))));
			FixupParametersFromDocs (api);
			return api;
		}

		// An opt-in marker is an annotation class that has `@kotlin.RequiresOptIn` or `@androidx.annotation.RequiresOptIn`.
		// Returns the JNI name of each marker and its `message`, or "" if it has no message.
		public IEnumerable<KeyValuePair<string, string>> GetOptInMarkers ()
		{
			foreach (var c in classFiles) {
				if ((c.AccessFlags & ClassAccessFlags.Annotation) == 0)
					continue;
				var requiresOptIn = XmlClassDeclarationBuilder.EnumerateDeclarationAnnotations (c.Attributes)
					.FirstOrDefault (a => a.Type == "Lkotlin/RequiresOptIn;" || a.Type == "Landroidx/annotation/RequiresOptIn;");
				if (requiresOptIn == null)
					continue;
				var message = requiresOptIn.Values.FirstOrDefault (v => v.Key == "message").Value as AnnotationStringElementConstant;
				yield return new KeyValuePair<string, string> (c.ThisClass.Name.Value, message?.Value ?? "");
			}
		}

		public void FixupModuleVisibility (bool removeModules)
		{
			var publicPackages  = new HashSet<string> ();

			var moduleFiles     = classFiles.Where (c => c.AccessFlags == ClassAccessFlags.Module)
				.ToList ();
			if (moduleFiles.Count == 0) {
				return;
			}
			foreach (var moduleFile in moduleFiles) {
				if (removeModules) {
					classFiles.Remove (moduleFile);
				}
				foreach (var moduleAttr in moduleFile.Attributes.OfType<ModuleAttribute> ()) {
					foreach (var export in moduleAttr.Exports) {
						publicPackages.Add (export.Exports);
					}
				}
			}

			foreach (var c in classFiles) {
				if (!c.AccessFlags.HasFlag (ClassAccessFlags.Public)) {
					continue;
				}
				var jniName     = c.ThisClass.Name.Value;
				var packageEnd  = jniName.LastIndexOf ('/');
				if (packageEnd < 0) {
					continue;
				}
				var package     = jniName.Substring (0, packageEnd);
				if (!publicPackages.Contains (package)) {
					c.AccessFlags = KotlinFixups.SetVisibility (c.AccessFlags, ClassAccessFlags.Internal);
				}
			}
		}

		public void SaveXmlDescription (string fileName)
		{
			var encoding    = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false);
			using (var output = new StreamWriter (fileName, append:false, encoding:encoding)) {
				SaveXmlDescription (output);
			}
		}

		public void SaveXmlDescription (TextWriter textWriter)
		{
			var settings = new XmlWriterSettings () {
				Indent              = true,
				OmitXmlDeclaration  = true,
				NewLineOnAttributes = true,
			};
			var contents    = ToXElement ();
			using (var writer = XmlWriter.Create (textWriter, settings))
				contents.Save (writer);
			textWriter.WriteLine ();
		}

		public IEnumerable<ClassFile> GetClassFiles () => classFiles;
	}
}
