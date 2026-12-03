#nullable enable

using System;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Microsoft.Android.Build.Tasks;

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
		public bool UseTypeMapProguardConfiguration { get; set; }
		public bool UseScopedTypeMapMembers { get; set; }
		public string ObfuscationMode { get; set; } = "private-members";

		// 'private-members' keeps the names of the [Register] types in these assemblies only.
		public ITaskItem []? ManagedAssemblies { get; set; }

		// User-authored AndroidJavaSource (Bind != true) .java files. These have no managed peer and are
		// therefore absent from the acw-map, so they must be kept explicitly when shrinking is enabled.
		public ITaskItem []? JavaSourceFiles { get; set; }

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
				bool runtimeRemapping = string.Equals (ObfuscationMode, "runtime-remapping", StringComparison.OrdinalIgnoreCase);
				if (UseTypeMapProguardConfiguration && !runtimeRemapping) {
					WriteArg (response, "--no-minification");
				}
				if (UseTypeMapProguardConfiguration && !ProguardGeneratedApplicationConfiguration.IsNullOrEmpty ()) {
					// Class roots come from retained typemap keys, not the complete ACW map.
					// User-authored AndroidJavaSource (Bind != true) has no managed peer
					// and is absent from that map, so keep it here explicitly; otherwise R8 shrinks it away
					// (e.g. dropping large unreferenced sources so an app that needs multidex no longer does).
					using (var appcfg = File.CreateText (ProguardGeneratedApplicationConfiguration)) {
						appcfg.WriteLine ("# Class keep rules are generated from retained typemap keys.");
						foreach (var java in GetUserJavaTypes ()) {
							appcfg.WriteLine ($"{KeepOption} class {java} {{ *; }}");
						}
					}
				} else if (!UseTypeMapProguardConfiguration && !AcwMapFile.IsNullOrEmpty ()) {
					var acwMap      = MonoAndroidHelper.LoadMapFile (BuildEngine4, Path.GetFullPath (AcwMapFile), StringComparer.OrdinalIgnoreCase);
					var javaTypes   = new List<string> (acwMap.Values.Count);
					foreach (var v in acwMap.Values) {
						javaTypes.Add (v);
					}
					javaTypes.Sort (StringComparer.Ordinal);
					using (var appcfg = File.CreateText (ProguardGeneratedApplicationConfiguration)) {
						foreach (var java in javaTypes) {
							appcfg.WriteLine ($"{KeepOption} class {java} {{ *; }}");
						}
						// User-authored AndroidJavaSource (Bind != true) has no managed peer and is absent
						// from the acw-map, so keep it explicitly; otherwise shrinking removes it.
						foreach (var java in GetUserJavaTypes ()) {
							appcfg.WriteLine ($"{KeepOption} class {java} {{ *; }}");
						}
					}
				}
				if (!ProguardCommonXamarinConfiguration.IsNullOrWhiteSpace ()) {
					using (var xamcfg = File.CreateText (ProguardCommonXamarinConfiguration)) {
						var obfuscationMode = UseTypeMapProguardConfiguration && !runtimeRemapping ? "disabled" : ObfuscationMode;
						var registeredTypes = new SortedDictionary<string, bool> (StringComparer.Ordinal);
						if (string.Equals (obfuscationMode, "private-members", StringComparison.OrdinalIgnoreCase)) {
							foreach (var assembly in ManagedAssemblies ?? []) {
								ReadRegisteredTypes (assembly.ItemSpec, registeredTypes, Log);
							}
						}
						WriteObfuscationRules (xamcfg, obfuscationMode, registeredTypes);
						xamcfg.WriteLine ();
						xamcfg.Flush ();
						if (UseTypeMapProguardConfiguration) {
							using var stream = GetEmbeddedResourceStream (UseScopedTypeMapMembers ? "proguard_typemap_coreclr.cfg" : "proguard_typemap.cfg");
							stream.CopyTo (xamcfg.BaseStream);
						} else {
							using var stream = GetEmbeddedResourceStream ("proguard_xamarin.cfg");
							stream.CopyTo (xamcfg.BaseStream);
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
				tempFiles.Add (temp);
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

		internal string KeepOption => string.Equals (ObfuscationMode, "runtime-remapping", StringComparison.OrdinalIgnoreCase) ? "-keep,allowobfuscation" : "-keep";

		// registeredTypes: Java name of each [Register] type -> true if it is an interface.
		internal static void WriteObfuscationRules (TextWriter writer, string obfuscationMode, IDictionary<string, bool> registeredTypes)
		{
			if (string.Equals (obfuscationMode, "disabled", StringComparison.OrdinalIgnoreCase)) {
				writer.WriteLine ("-dontobfuscate");
				return;
			}

			if (string.Equals (obfuscationMode, "runtime-remapping", StringComparison.OrdinalIgnoreCase)) {
				// Keep names used by bootstrap JNI and resource/interface lookups that do not
				// pass through the generated member-remapping tables.
				writer.WriteLine ("-keep class mono.NativeLibraryHelper { *; <init>(...); }");
				writer.WriteLine ("-keep class mono.android.Runtime { *; }");
				writer.WriteLine ("-keep class mono.android.GCUserPeer { <init>(); }");
				writer.WriteLine ("-keepclassmembernames interface * { *; }");
				writer.WriteLine ("-keepclassmembernames,includedescriptorclasses class * { native <methods>; }");
				// Inherited field lookups try the original name before base remaps. A renamed
				// subclass field can reuse the base field's original name and resolve to the
				// wrong field, even when the declaring base's remap is retained.
				writer.WriteLine ("-keepclassmembernames class * { <fields>; }");
				// Kotlin value-class structs call these helpers by name over JNI.
				writer.WriteLine ("-keepclassmembernames class * { *** box?impl(...); *** unbox?impl(...); *** constructor?impl(...); }");
				// Kotlin default-argument overloads call these helpers by name over JNI.
				writer.WriteLine ("-keepclassmembernames class * { static *** *$default(...); }");
				return;
			}
			if (!string.Equals (obfuscationMode, "private-members", StringComparison.OrdinalIgnoreCase)) {
				throw new InvalidOperationException ($"Unsupported R8 obfuscation mode '{obfuscationMode}'.");
			}

			// Managed code finds bound Java types and members by name and JNI signature, so keep the
			// [Register] types in the managed assemblies and the types in their member signatures.
			// R8 can rename all other types.
			foreach (var type in registeredTypes) {
				if (!type.Value) {
					writer.WriteLine ($"-keep,allowshrinking,allowoptimization,includedescriptorclasses class {type.Key} {{ public protected *; }}");
					continue;
				}
				// Managed interface proxy selection observes Class.getInterfaces(), which R8 cannot infer.
				// It matches interface names only, so implementing classes can be renamed.
				writer.WriteLine ($"-keep,allowoptimization,includedescriptorclasses interface {type.Key} {{ public protected *; }}");
				writer.WriteLine ($"-keep,allowshrinking,allowobfuscation class * implements {type.Key}");
			}
		}

		static void ReadRegisteredTypes (string assemblyPath, IDictionary<string, bool> registeredTypes, TaskLoggingHelper log)
		{
			using var stream = File.OpenRead (assemblyPath);
			using var pe = new PEReader (stream);
			if (!pe.HasMetadata) {
				return;
			}
			var reader = pe.GetMetadataReader ();
			if (!reader.IsAssembly || !ContainsRegisteredTypes (reader)) {
				return;
			}
			foreach (var handle in reader.TypeDefinitions) {
				var type = reader.GetTypeDefinition (handle);
				foreach (var attributeHandle in type.GetCustomAttributes ()) {
					var attribute = reader.GetCustomAttribute (attributeHandle);
					var attributeName = reader.GetCustomAttributeFullName (attribute, log);
					if (attributeName != "Android.Runtime.RegisterAttribute" && attributeName != "Java.Interop.JniTypeSignatureAttribute") {
						continue;
					}
					var args = attribute.GetCustomAttributeArguments ();
					if (IsArrayOrKeyword (args)) {
						break;
					}
					if (args.FixedArguments.Length > 0 && args.FixedArguments [0].Value is string jniName && jniName.Length > 0) {
						bool isInterface = (type.Attributes & TypeAttributes.Interface) != 0;
						// Static members of interfaces are bound on a companion class registered as
						// "mono/internal/<interface>"; it finds the real interface by name.
						if (jniName.StartsWith ("mono/internal/", StringComparison.Ordinal)) {
							jniName = jniName.Substring ("mono/internal/".Length);
							isInterface = true;
						}
						var javaName = jniName.Replace ('/', '.');
						// An interface and its *Invoker class have the same [Register] name.
						if (isInterface || !registeredTypes.ContainsKey (javaName)) {
							registeredTypes [javaName] = isInterface;
						}
					}
					break;
				}
			}
		}

		// [JniTypeSignature] can describe arrays and primitive keywords, which are not Java classes.
		static bool IsArrayOrKeyword (CustomAttributeValue<object?> args)
		{
			foreach (var named in args.NamedArguments) {
				if ((named.Name == "ArrayRank" && named.Value is int rank && rank > 0) ||
				    (named.Name == "IsKeyword" && named.Value is bool isKeyword && isKeyword)) {
					return true;
				}
			}
			return false;
		}

		// Only Mono.Android, Java.Interop, and the assemblies that reference them can declare Java peer types.
		static bool ContainsRegisteredTypes (MetadataReader reader)
		{
			if (IsJavaPeerAssembly (reader, reader.GetAssemblyDefinition ().Name)) {
				return true;
			}
			foreach (var handle in reader.AssemblyReferences) {
				if (IsJavaPeerAssembly (reader, reader.GetAssemblyReference (handle).Name)) {
					return true;
				}
			}
			return false;
		}

		static bool IsJavaPeerAssembly (MetadataReader reader, StringHandle name) =>
			reader.StringComparer.Equals (name, "Mono.Android") || reader.StringComparer.Equals (name, "Java.Interop");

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
