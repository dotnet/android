#nullable enable

using System;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.Android.Build.Tasks;
using Mono.Cecil;

namespace Xamarin.Android.Tasks
{
	/// <summary>
	/// This task invokes r8 in order to:
	/// - Compile to dex format + code shrinking (replacement for proguard)
	/// - Enable multi-dex, even if code shrinking is not used
	/// </summary>
	public class R8 : D8
	{
		public override string TaskPrefix => "R8S";

		[Required]
		public string AndroidSdkBuildToolsPath { get; set; } = "";

		// multidex
		public bool EnableMultiDex { get; set; }
		public ITaskItem []? CustomMainDexListFiles { get; set; }
		public string? MultiDexMainDexListFile { get; set; }

		// proguard-like configuration settings
		public bool EnableShrinking { get; set; } = true;
		public bool IgnoreWarnings { get; set; }
		public string? AcwMapFile { get; set; }
		public string? ProguardGeneratedReferenceConfiguration { get; set; }
		public string? ProguardGeneratedApplicationConfiguration { get; set; }
		public string? ProguardCommonXamarinConfiguration { get; set; }
		public string? ProguardMappingFileOutput { get; set; }
		public string? BuildMetadataFileOutput { get; set; }
		public ITaskItem []? ProguardConfigurationFiles { get; set; }
		public bool UseTrimmableNativeAotProguardConfiguration { get; set; }
		public string ObfuscationMode { get; set; } = "private-members";

		// User-authored AndroidJavaSource (Bind != true) .java files. These have no managed peer and are
		// therefore absent from the acw-map, so they must be kept explicitly when shrinking is enabled.
		public ITaskItem []? JavaSourceFiles { get; set; }

		// mono.android.jar and the (trimmed) Mono.Android.dll that holds the managed peers of its classes.
		public string? MonoPlatformJarPath { get; set; }
		public ITaskItem []? MonoAndroidAssemblies { get; set; }

		// Escape hatch: keep all of mono.android.jar with the wildcard rules used before.
		public bool UseLegacyKeepRules { get; set; }

		protected override string MainClass => "com.android.tools.r8.R8";

		readonly List<string> tempFiles = new List<string> ();

		public override bool RunTask ()
		{
			try {
				return base.RunTask ();
			} finally {
				foreach (var temp in tempFiles) {
					File.Delete (temp);
				}
			}
		}

		// Derive the fully-qualified Java type name from each user .java source file. Java requires the
		// public top-level type name to match the file name, so '<package>.<FileNameWithoutExtension>' is
		// the type to keep. Files that no longer exist are skipped. Only the public top-level type is kept;
		// secondary/non-public types in the same file rely on the public type's '{ *; }' or being unused.
		IEnumerable<string> GetUserJavaTypes ()
		{
			if (JavaSourceFiles == null) {
				yield break;
			}
			var seen = new HashSet<string> (StringComparer.Ordinal);
			var javaTypes = new List<string> ();
			foreach (var item in JavaSourceFiles) {
				var path = item.ItemSpec;
				if (path.IsNullOrEmpty () || !File.Exists (path)) {
					continue;
				}
				var typeName = Path.GetFileNameWithoutExtension (path);
				var package = ReadJavaPackage (path);
				if (!package.IsNullOrEmpty ()) {
					typeName = $"{package}.{typeName}";
				}
				if (seen.Add (typeName)) {
					javaTypes.Add (typeName);
				}
			}
			javaTypes.Sort (StringComparer.Ordinal);
			foreach (var javaType in javaTypes) {
				yield return javaType;
			}
		}

		internal static string? ReadJavaPackage (string path)
		{
			foreach (var raw in File.ReadLines (path)) {
				var line = raw.Trim ();
				if (line.Length == 0 || line.StartsWith ("//", StringComparison.Ordinal) || line.StartsWith ("*", StringComparison.Ordinal) || line.StartsWith ("/*", StringComparison.Ordinal)) {
					continue;
				}
				if (line.StartsWith ("package ", StringComparison.Ordinal)) {
					var end = line.IndexOf (';');
					if (end > "package ".Length) {
						return line.Substring ("package ".Length, end - "package ".Length).Trim ();
					}
				}
				// The package declaration, if present, must precede any type declaration. This is a
				// lightweight scan (not a full Java parser): the first 'import'/type keyword ends the
				// search, and earlier comment lines are skipped, so package always wins in practice.
				if (line.StartsWith ("import ", StringComparison.Ordinal) || line.Contains ("class ") || line.Contains ("interface ") || line.Contains ("enum ")) {
					break;
				}
			}
			return null;
		}

		// Classes in mono.android.jar are Java peers of types in Mono.Android.dll. Return the classes
		// whose managed peers survive trimming, so R8 can remove the others.
		IEnumerable<string> GetMonoPlatformJarPeers ()
		{
			if (MonoPlatformJarPath.IsNullOrEmpty () || MonoAndroidAssemblies == null || MonoAndroidAssemblies.Length == 0) {
				return [];
			}
			var jarClasses = new HashSet<string> (StringComparer.Ordinal);
			using (var jar = ZipFile.OpenRead (MonoPlatformJarPath)) {
				foreach (var entry in jar.Entries) {
					if (entry.FullName.EndsWith (".class", StringComparison.Ordinal)) {
						jarClasses.Add (entry.FullName.Substring (0, entry.FullName.Length - ".class".Length).Replace ('/', '.'));
					}
				}
			}
			var peers = new SortedSet<string> (StringComparer.Ordinal);
			foreach (var assemblyPath in MonoAndroidHelper.DistinctFilesByContent (MonoAndroidAssemblies.Select (a => a.ItemSpec))) {
				using var assembly = AssemblyDefinition.ReadAssembly (assemblyPath);
				foreach (var type in assembly.MainModule.Types) {
					AddJarPeers (type, null, jarClasses, peers);
				}
			}
			return peers;
		}

		// Use the [Register] name, else the name the Java callable wrapper generator gives Mono.Android types.
		static void AddJarPeers (TypeDefinition type, string? parentJavaName, HashSet<string> jarClasses, SortedSet<string> peers)
		{
			string javaName;
			var register = type.CustomAttributes.FirstOrDefault (a => a.AttributeType.FullName == "Android.Runtime.RegisterAttribute");
			if (register != null && register.ConstructorArguments.Count > 0 && register.ConstructorArguments [0].Value is string name) {
				javaName = name.Replace ('/', '.');
			} else if (parentJavaName != null) {
				javaName = $"{parentJavaName}_{type.Name}";
			} else {
				javaName = $"{type.Namespace.ToLowerInvariant ()}.{type.Name}";
			}
			javaName = javaName.Replace ('`', '_');
			if (jarClasses.Contains (javaName)) {
				peers.Add (javaName);
			}
			foreach (var nested in type.NestedTypes) {
				AddJarPeers (nested, javaName, jarClasses, peers);
			}
		}

		/// <summary>
		/// Override CreateResponseFile to add R8-specific arguments to the response file.
		/// This ensures all arguments are passed via response file to avoid command line length limits.
		/// </summary>
		protected override string CreateResponseFile ()
		{
			// First, get the base response file path and write base D8 arguments
			var responseFile = base.CreateResponseFile ();

			// Now append R8-specific arguments to the response file
			using var response = new StreamWriter (responseFile, append: true, encoding: Files.UTF8withoutBOM);

			if (!BuildMetadataFileOutput.IsNullOrEmpty ()) {
				WriteArg (response, "--build-metadata-output");
				WriteArg (response, Path.GetFullPath (BuildMetadataFileOutput));
			}

			if (EnableMultiDex) {
				if (MinSdkVersion >= 21) {
					if (CustomMainDexListFiles?.Length > 0) {
						Log.LogCodedWarning ("XA4306", Properties.Resources.XA4306);
					}
				} else if (MultiDexMainDexListFile.IsNullOrEmpty ()) {
					Log.LogCodedWarning ("XA4305", Properties.Resources.XA4305);
				} else {
					var content = new List<string> ();
					var temp = Path.GetTempFileName ();
					tempFiles.Add (temp);
					if (CustomMainDexListFiles != null) {
						foreach (var file in CustomMainDexListFiles) {
							if (File.Exists (file.ItemSpec)) {
								content.Add (File.ReadAllText (file.ItemSpec));
							} else {
								Log.LogCodedWarning ("XA4309", file.ItemSpec, 0, Properties.Resources.XA4309, file.ItemSpec);
							}
						}
					}
					File.WriteAllText (temp, string.Concat (content));

					WriteArg (response, "--main-dex-list");
					WriteArg (response, temp);
					WriteArg (response, "--main-dex-rules");
					WriteArg (response, Path.Combine (AndroidSdkBuildToolsPath, "mainDexClasses.rules"));
					WriteArg (response, "--main-dex-list-output");
					WriteArg (response, MultiDexMainDexListFile);
				}
			}

			if (EnableShrinking) {
				if (UseTrimmableNativeAotProguardConfiguration && !ProguardGeneratedApplicationConfiguration.IsNullOrEmpty ()) {
					// ACW keep rules come from the DGML/acw-map-driven proguard_project_references.cfg on
					// the trimmable path. User-authored AndroidJavaSource (Bind != true) has no managed peer
					// and is absent from that map, so keep it here explicitly; otherwise R8 shrinks it away
					// (e.g. dropping large unreferenced sources so an app that needs multidex no longer does).
					using (var appcfg = File.CreateText (ProguardGeneratedApplicationConfiguration)) {
						appcfg.WriteLine ("# ACW keep rules are generated from NativeAOT ILC metadata.");
						foreach (var java in GetUserJavaTypes ()) {
							appcfg.WriteLine ($"-keep class {java} {{ *; }}");
						}
					}
				} else if (!AcwMapFile.IsNullOrEmpty ()) {
					var acwMap      = MonoAndroidHelper.LoadMapFile (BuildEngine4, Path.GetFullPath (AcwMapFile), StringComparer.OrdinalIgnoreCase);
					var javaTypes   = new SortedSet<string> (acwMap.Values, StringComparer.Ordinal);
					using (var appcfg = File.CreateText (ProguardGeneratedApplicationConfiguration)) {
						// Managed code reaches only public, protected, and native members by name.
						// The first rule keeps private [Export] methods of Java callable wrappers.
						appcfg.WriteLine ("-keepclassmembers class * implements mono.android.IGCUserPeer { private <methods>; }");
						foreach (var java in javaTypes) {
							appcfg.WriteLine ($"-keep class {java} {{ public protected *; native <methods>; }}");
						}
						// User-authored AndroidJavaSource (Bind != true) has no managed peer and is absent
						// from the acw-map, so keep it explicitly; otherwise shrinking removes it.
						foreach (var java in GetUserJavaTypes ()) {
							appcfg.WriteLine ($"-keep class {java} {{ *; }}");
						}
						if (!UseLegacyKeepRules) {
							foreach (var java in GetMonoPlatformJarPeers ()) {
								appcfg.WriteLine ($"-keep class {java} {{ *; <init>(...); }}");
							}
						}
					}
				}
				if (!ProguardCommonXamarinConfiguration.IsNullOrWhiteSpace ()) {
					using (var xamcfg = File.CreateText (ProguardCommonXamarinConfiguration)) {
						WriteObfuscationRules (xamcfg, ObfuscationMode);
						xamcfg.WriteLine ();
						xamcfg.Flush ();
						if (UseTrimmableNativeAotProguardConfiguration) {
							using var stream = GetEmbeddedResourceStream ("proguard_trimmable_nativeaot.cfg");
							stream.CopyTo (xamcfg.BaseStream);
						} else {
							using var stream = GetEmbeddedResourceStream ("proguard_xamarin.cfg");
							stream.CopyTo (xamcfg.BaseStream);
							if (UseLegacyKeepRules) {
								xamcfg.WriteLine ("-keep class mono.android.** { *; <init>(...); }");
								xamcfg.WriteLine ("-keep class mono.java.** { *; <init>(...); }");
								xamcfg.WriteLine ("-keep class mono.javax.** { *; <init>(...); }");
								xamcfg.WriteLine ("-keep class xamarin.android.net.ServerCertificateCustomValidator_* { *; <init>(...); }");
							}
						}
						if (IgnoreWarnings) {
							xamcfg.WriteLine ("-ignorewarnings");
						}
						if (!ProguardMappingFileOutput.IsNullOrEmpty ()) {
							xamcfg.WriteLine ("-keepattributes SourceFile");
							xamcfg.WriteLine ("-keepattributes LineNumberTable");
							xamcfg.WriteLine ($"-printmapping \"{Path.GetFullPath (ProguardMappingFileOutput)}\"");
						}
					}
				}
			} else {
				//NOTE: we may be calling r8 *only* for multi-dex, and all shrinking is disabled
				WriteArg (response, "--no-tree-shaking");
				WriteArg (response, "--no-minification");
				// Rules to turn off optimizations
				var temp = Path.GetTempFileName ();
				var lines = new List<string> {
					"-dontoptimize",
					"-dontpreverify",
					"-keepattributes **"
				};
				if (IgnoreWarnings) {
					lines.Add ("-ignorewarnings");
				}
				if (!ProguardMappingFileOutput.IsNullOrEmpty ()) {
					lines.Add ("-keepattributes SourceFile");
					lines.Add ("-keepattributes LineNumberTable");
					lines.Add ($"-printmapping \"{Path.GetFullPath (ProguardMappingFileOutput)}\"");
				}
				File.WriteAllLines (temp, lines);
				tempFiles.Add (temp);
				WriteArg (response, "--pg-conf");
				WriteArg (response, temp);
			}
			if (ProguardConfigurationFiles != null) {
				foreach (var item in ProguardConfigurationFiles) {
					var file = item.ItemSpec;
					if (!File.Exists (file)) {
						Log.LogCodedWarning ("XA4304", file, 0, Properties.Resources.XA4304, file);
						continue;
					}
					if (HasDisallowedLibraryProguardOption (item, out var option)) {
						Log.LogCodedWarning ("XA4322", file, 0, Properties.Resources.XA4322,
							option, file, DescribeProguardSource (item));
						continue;
					}
					WriteArg (response, "--pg-conf");
					WriteArg (response, file);
				}
			}

			return responseFile;
		}

		internal static void WriteObfuscationRules (TextWriter writer, string obfuscationMode)
		{
			if (string.Equals (obfuscationMode, "disabled", StringComparison.OrdinalIgnoreCase)) {
				writer.WriteLine ("-dontobfuscate");
				return;
			}

			writer.WriteLine ("-keep,allowshrinking,allowoptimization class **");
			writer.WriteLine ("-keepclassmembers,allowshrinking,allowoptimization class ** {");
			writer.WriteLine ("   public protected *;");
			writer.WriteLine ("}");
			// Managed interface proxy selection observes Class.getInterfaces(), which R8 cannot infer.
			writer.WriteLine ("-keep,allowoptimization interface ** {");
			writer.WriteLine ("   public protected *;");
			writer.WriteLine ("}");
			writer.WriteLine ("-keep,allowshrinking class * implements **");
		}

		// ProGuard "global" options that affect the whole build and are not allowed inside
		// a library's proguard.txt (the file packaged inside an .aar's root). AGP 9.0
		// introduced the same restriction — see "Behavior changes" in the AGP 9.0 release
		// notes:
		//   https://developer.android.com/build/releases/agp-9-0-0-release-notes#behavior-changes
		// We skip the whole offending file and emit a warning naming the source library
		// so the build can still succeed.
		static readonly string [] DisallowedLibraryProguardOptions = {
			"-dontobfuscate",
			"-dontoptimize",
			"-dump",
			"-printconfiguration",
			"-printmapping",
			"-printseeds",
			"-printusage",
		};

		bool HasDisallowedLibraryProguardOption (ITaskItem item, out string option)
		{
			option = "";
			// Only library-provided proguard.txt files (extracted from .aar) carry OriginalFile
			// metadata. Skip files we generate ourselves or that the user added directly.
			if (item.GetMetadata ("OriginalFile").IsNullOrEmpty ()) {
				return false;
			}
			foreach (var raw in File.ReadLines (item.ItemSpec)) {
				if (TryGetDisallowedOption (raw, out var found)) {
					option = found;
					return true;
				}
			}
			return false;
		}

		internal static bool TryGetDisallowedOption (string line, out string option)
		{
			var trimmed = line.TrimStart ();
			foreach (var candidate in DisallowedLibraryProguardOptions) {
				if (trimmed.Length < candidate.Length)
					continue;
				if (!trimmed.StartsWith (candidate, StringComparison.OrdinalIgnoreCase))
					continue;
				// Require an end-of-token boundary so "-printmappingFoo" does not match "-printmapping".
				if (trimmed.Length == candidate.Length || char.IsWhiteSpace (trimmed [candidate.Length])) {
					option = candidate;
					return true;
				}
			}
			option = "";
			return false;
		}

		static string DescribeProguardSource (ITaskItem item)
		{
			var packageId = item.GetMetadata ("NuGetPackageId");
			if (!packageId.IsNullOrEmpty ()) {
				var version = item.GetMetadata ("NuGetPackageVersion");
				return version.IsNullOrEmpty ()
					? $"NuGet package '{packageId}'"
					: $"NuGet package '{packageId}' {version}";
			}
			var originalFile = item.GetMetadata ("OriginalFile");
			if (!originalFile.IsNullOrEmpty ()) {
				return $"'{originalFile}'";
			}
			return $"'{item.ItemSpec}'";
		}

		Stream GetEmbeddedResourceStream (string resourceName)
		{
			var stream = typeof (R8).Assembly.GetManifestResourceStream (resourceName);
			if (stream == null) {
				throw new InvalidOperationException ($"Missing embedded resource '{resourceName}'.");
			}
			return stream;
		}

		// Note: We do not want to call the base.LogEventsFromTextOutput as it will incorrectly identify
		// Warnings and Info messages as errors.
		protected override void LogEventsFromTextOutput (string singleLine, MessageImportance messageImportance)
		{
			CheckForError (singleLine);
			Log.LogMessage (messageImportance, singleLine);
		}
	}

}
