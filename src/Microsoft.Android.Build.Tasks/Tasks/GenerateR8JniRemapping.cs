#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Xml;

using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;

using Xamarin.Android.Tasks;
using Microsoft.Android.Tasks.JniRemapping;
using Properties = Xamarin.Android.Tasks.Properties;

namespace Microsoft.Android.Tasks
{
	/// <summary>
	/// Converts an R8 mapping file into runtime JNI remapping XML without modifying managed
	/// assemblies.
	/// </summary>
	[MSBuildMultiThreadableTask]
	public class GenerateR8JniRemapping : MultithreadedAndroidTask
	{
		public override string TaskPrefix => "GR8JR";

		[Required]
		public string MappingFile { get; set; } = "";

		[Required]
		public string OutputFile { get; set; } = "";

		public ITaskItem []? LinkedAssemblies { get; set; }

		readonly HashSet<string> emittedEntries = new HashSet<string> (StringComparer.Ordinal);
		readonly JniTypeHierarchy hierarchy = new JniTypeHierarchy ();

		public override bool RunTask ()
		{
			MappingFile = TaskEnvironment.GetAbsolutePath (MappingFile).Value;
			OutputFile = TaskEnvironment.GetAbsolutePath (OutputFile).Value;
			emittedEntries.Clear ();

			R8Mapping mapping;
			try {
				using var stream = File.OpenRead (TaskEnvironment.GetAbsolutePath (MappingFile));
				using var reader = new StreamReader (stream);
				mapping = R8Mapping.Parse (reader, MappingFile);
			} catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException) {
				LogR8JniRemappingError (string.Format (CultureInfo.InvariantCulture, Properties.Resources.XA4325_MappingDataFailure, MappingFile, ex.Message));
				return false;
			}

			ScanLinkedAssemblies (mapping);
			HashSet<string>? requiredEntries = LinkedAssemblies?.Length > 0
				? new HashSet<string> (mapping.AccessedEntries, StringComparer.Ordinal)
				: null;
			if (Log.HasLoggedErrors) {
				return false;
			}

			string content = GenerateContent (mapping, requiredEntries);
			if (Log.HasLoggedErrors) {
				return false;
			}
			string? directory = Path.GetDirectoryName (OutputFile);
			if (!directory.IsNullOrEmpty ()) {
				Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (directory));
			}
			File.WriteAllText (TaskEnvironment.GetAbsolutePath (OutputFile), content, Files.UTF8withoutBOM);
			return !Log.HasLoggedErrors;
		}

		void ScanLinkedAssemblies (R8Mapping mapping)
		{
			if (LinkedAssemblies == null) {
				return;
			}

			var seen = new HashSet<string> (StringComparer.OrdinalIgnoreCase);
			foreach (ITaskItem assembly in LinkedAssemblies) {
				string path = TaskEnvironment.GetAbsolutePath (assembly.ItemSpec).Value;
				if (!seen.Add (path)) {
					continue;
				}
				try {
					using var stream = File.OpenRead (TaskEnvironment.GetAbsolutePath (path));
					using var peReader = new PEReader (stream);
					JniRemappingAssemblyScanner.Scan (peReader.GetMetadataReader (), mapping, hierarchy, Log);
				} catch (Exception ex) when (ex is BadImageFormatException || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException) {
					LogR8JniRemappingError (string.Format (CultureInfo.InvariantCulture, Properties.Resources.XA4325_AssemblyReadFailure, path, ex.Message));
				}
			}
		}

		string GenerateContent (R8Mapping mapping, HashSet<string>? requiredEntries)
		{
			var allClassMappings = new List<R8ClassMapping> (mapping.EnumerateClassMappings ());
			var classMappings = new List<R8ClassMapping> ();
			foreach (R8ClassMapping classMapping in allClassMappings) {
				if (requiredEntries == null || requiredEntries.Contains (R8Mapping.BuildClassEntry (classMapping.OriginalJniName))) {
					classMappings.Add (classMapping);
				}
			}
			var classRenames = new Dictionary<string, string> (StringComparer.Ordinal);
			var requiredOriginalClasses = new Dictionary<string, string?> (StringComparer.Ordinal);
			foreach (R8ClassMapping classMapping in allClassMappings) {
				classRenames [classMapping.OriginalJniName] = classMapping.ObfuscatedJniName;
			}
			foreach (R8ClassMapping classMapping in classMappings) {
				if (requiredOriginalClasses.TryGetValue (classMapping.ObfuscatedJniName, out string? existing) &&
						!string.Equals (existing, classMapping.OriginalJniName, StringComparison.Ordinal)) {
					requiredOriginalClasses [classMapping.ObfuscatedJniName] = null;
				} else if (!requiredOriginalClasses.ContainsKey (classMapping.ObfuscatedJniName)) {
					requiredOriginalClasses [classMapping.ObfuscatedJniName] = classMapping.OriginalJniName;
				}
			}
			var classMappingsByName = new Dictionary<string, R8ClassMapping> (StringComparer.Ordinal);
			foreach (R8ClassMapping classMapping in allClassMappings) {
				classMappingsByName [classMapping.OriginalJniName] = classMapping;
			}
			string? RenameClass (string className)
				=> classRenames.TryGetValue (className, out string? renamed) ? renamed : null;

			var settings = new XmlWriterSettings {
				Encoding = Files.UTF8withoutBOM,
				Indent = true,
				IndentChars = "  ",
				NewLineChars = "\n",
				OmitXmlDeclaration = true,
			};

			var output = new StringBuilder ();
			using (var writer = XmlWriter.Create (output, settings)) {
				writer.WriteStartElement ("replacements");
				foreach (R8ClassMapping classMapping in classMappings) {
					WriteClass (writer, classMapping, requiredOriginalClasses);
				}
				foreach (R8ClassMapping classMapping in classMappings) {
					foreach (R8MethodMapping method in classMapping.Methods) {
						string methodKey = R8Mapping.BuildMethodKey (method.OriginalName, method.JavaParameterTypes, method.JavaReturnType);
						if (requiredEntries != null &&
								!requiredEntries.Contains (R8Mapping.BuildMethodEntry (classMapping.OriginalJniName, methodKey))) {
							continue;
						}
						WriteMethod (writer, classMapping, method, RenameClass);
					}
					WriteInheritedMethodCollisions (writer, classMapping, classMappingsByName, requiredEntries, RenameClass);
				}
				writer.WriteEndElement ();
			}
			output.Append ('\n');
			return output.ToString ();
		}

		void WriteClass (XmlWriter writer, R8ClassMapping classMapping, Dictionary<string, string?> requiredOriginalClasses)
		{
			if (!classMapping.IsRenamed) {
				return;
			}

			if (TryClaimEntry ("replace-type", $"T\t{classMapping.OriginalJniName}")) {
				writer.WriteStartElement ("replace-type");
				writer.WriteAttributeString ("from", classMapping.OriginalJniName);
				writer.WriteAttributeString ("to", classMapping.ObfuscatedJniName);
				writer.WriteEndElement ();
			}

			if (!requiredOriginalClasses.TryGetValue (classMapping.ObfuscatedJniName, out string? originalJniName) ||
					!string.Equals (originalJniName, classMapping.OriginalJniName, StringComparison.Ordinal)) {
				return;
			}

			if (TryClaimEntry ("reverse-type", $"R\t{classMapping.ObfuscatedJniName}")) {
				writer.WriteStartElement ("reverse-type");
				writer.WriteAttributeString ("from", classMapping.ObfuscatedJniName);
				writer.WriteAttributeString ("to", classMapping.OriginalJniName);
				writer.WriteEndElement ();
			}
		}

		void WriteMethod (XmlWriter writer, R8ClassMapping classMapping, R8MethodMapping method, Func<string, string?> renameClass)
		{
			string sourceSignature;
			try {
				sourceSignature = JniDescriptorText.JavaSourceTypesToMethodDescriptor (method.JavaParameterTypes, method.JavaReturnType);
			} catch (ArgumentException ex) {
				LogR8JniRemappingError (string.Format (CultureInfo.InvariantCulture, Properties.Resources.XA4325_MappingDataFailure, MappingFile, ex.Message));
				return;
			}

			JniDescriptorText.TryRewriteDescriptor (sourceSignature, renameClass, out string targetSignature);
			if (!classMapping.IsRenamed && !method.IsRenamed &&
					string.Equals (sourceSignature, targetSignature, StringComparison.Ordinal)) {
				return;
			}

			if (!TryClaimEntry ("replace-method", $"M\t{classMapping.ObfuscatedJniName}\t{method.OriginalName}\t{sourceSignature}")) {
				return;
			}

			writer.WriteStartElement ("replace-method");
			writer.WriteAttributeString ("source-type", classMapping.ObfuscatedJniName);
			writer.WriteAttributeString ("source-method-name", method.OriginalName);
			writer.WriteAttributeString ("source-method-signature", sourceSignature);
			writer.WriteAttributeString ("target-type", classMapping.ObfuscatedJniName);
			writer.WriteAttributeString ("target-method-name", method.ObfuscatedName);
			writer.WriteAttributeString ("target-method-signature", targetSignature);
			writer.WriteAttributeString ("target-method-instance-to-static", "false");
			writer.WriteEndElement ();
		}

		// A subclass member can be renamed to the original name of an inherited, renamed base
		// method. A JNI lookup of that original name through the subclass would then find the
		// unrelated subclass member, so map it explicitly to the base method's new name.
		void WriteInheritedMethodCollisions (XmlWriter writer, R8ClassMapping classMapping,
			Dictionary<string, R8ClassMapping> classMappingsByName, HashSet<string>? requiredEntries, Func<string, string?> renameClass)
		{
			var residualNames = new HashSet<string> (StringComparer.Ordinal);
			var declaredKeys = new HashSet<string> (StringComparer.Ordinal);
			foreach (R8MethodMapping method in classMapping.Methods) {
				if (method.IsRenamed) {
					residualNames.Add (method.ObfuscatedName);
				}
				declaredKeys.Add (R8Mapping.BuildMethodKey (method.OriginalName, method.JavaParameterTypes, method.JavaReturnType));
			}
			if (residualNames.Count == 0) {
				return;
			}

			foreach (string baseType in hierarchy.GetBaseTypes (classMapping.OriginalJniName)) {
				if (!classMappingsByName.TryGetValue (baseType, out R8ClassMapping? baseMapping)) {
					continue;
				}
				foreach (R8MethodMapping method in baseMapping.Methods) {
					string methodKey = R8Mapping.BuildMethodKey (method.OriginalName, method.JavaParameterTypes, method.JavaReturnType);
					if (!method.IsRenamed || !residualNames.Contains (method.OriginalName) || !declaredKeys.Add (methodKey)) {
						continue;
					}
					if (requiredEntries != null &&
							!requiredEntries.Contains (R8Mapping.BuildMethodEntry (baseMapping.OriginalJniName, methodKey))) {
						continue;
					}
					WriteMethod (writer, classMapping, method, renameClass);
				}
			}
		}

		bool TryClaimEntry (string elementName, string key)
		{
			if (emittedEntries.Add (key)) {
				return true;
			}

			Log.LogDebugMessage ($"Skipping duplicate `{elementName}` entry for `{key.Replace ('\t', ' ')}`.");
			return false;
		}

		void LogR8JniRemappingError (string detail)
			=> Log.LogCodedError ("XA4325", Properties.Resources.XA4325, detail);
	}
}
