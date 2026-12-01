#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Xamarin.Android.Tasks
{
	/// <summary>
	/// Adds managed resource references to the proto archive passed to R8.
	/// R8 reads the generated tools:keep file but omits it from its output.
	/// </summary>
	[MSBuildMultiThreadableTask]
	public class GenerateR8ResourcesInput : MultithreadedAndroidTask
	{
		const string DesignerNamespace = "_Microsoft.Android.Resource.Designer";
		const string KeepFileEntryPrefix = "res/raw/dot_net_android_r8_keep";

		public override string TaskPrefix => "GRI";

		/// <summary>
		/// The proto-format archive from aapt2 (resources.pb, res/, assets/, AndroidManifest.xml).
		/// </summary>
		[Required]
		public string ResourcesArchive { get; set; } = "";

		[Required]
		public string RTxtFile { get; set; } = "";

		[Required]
		public string OutputFile { get; set; } = "";

		/// <summary>
		/// The final assemblies of the app, including _Microsoft.Android.Resource.Designer.dll.
		/// </summary>
		public ITaskItem []? Assemblies { get; set; }

		readonly Dictionary<int, string> resourcesById = new ();
		readonly Dictionary<string, List<string>> resourcesByName = new (StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, List<int>> designerMembers = new (StringComparer.Ordinal);
		readonly SortedSet<string> keep = new (StringComparer.Ordinal);

		public override bool RunTask ()
		{
			ReadRTxt ();

			var assemblies = new List<string> ();
			foreach (var item in Assemblies ?? []) {
				var path = TaskEnvironment.GetAbsolutePath (item.ItemSpec).Value;
				if (string.Equals (Path.GetFileNameWithoutExtension (path), DesignerNamespace, StringComparison.OrdinalIgnoreCase)) {
					ReadDesigner (path);
				} else {
					assemblies.Add (path);
				}
			}
			foreach (var path in assemblies) {
				ScanAssembly (path);
			}

			Log.LogDebugMessage ($"Keeping {keep.Count} resources used by managed code: {string.Join (",", keep)}");
			WriteArchive ();
			return !Log.HasLoggedErrors;
		}

		// Styleable values are array indexes, not resource IDs.
		void ReadRTxt ()
		{
			foreach (var line in File.ReadLines (TaskEnvironment.GetAbsolutePath (RTxtFile))) {
				var items = line.Split ([' '], 4, StringSplitOptions.RemoveEmptyEntries);
				if (items.Length != 4 || items [0] != "int" || items [1] == "styleable")
					continue;
				var value = items [3].Trim ();
				if (!value.StartsWith ("0x", StringComparison.OrdinalIgnoreCase) ||
						!int.TryParse (value.Substring (2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int id))
					continue;
				var reference = $"@{items [1]}/{items [2]}";
				resourcesById [id] = reference;
				if (!resourcesByName.TryGetValue (items [2], out var list)) {
					resourcesByName [items [2]] = list = new List<string> ();
				}
				list.Add (reference);
			}
		}

		// Capture IDs returned by designer getters and stored in designer fields.
		void ReadDesigner (string path)
		{
			using var assembly = AssemblyDefinition.ReadAssembly (path);
			foreach (var type in assembly.MainModule.GetTypes ()) {
				if (type.DeclaringType?.Namespace != DesignerNamespace)
					continue;
				foreach (var field in type.Fields) {
					if (field.HasConstant && field.Constant is int id) {
						AddDesignerMember (type.Name, field.Name, [id]);
					}
				}
				foreach (var method in type.Methods) {
					if (!method.HasBody)
						continue;
					bool isStaticConstructor = method.IsConstructor && method.IsStatic;
					var ids = new List<int> ();
					foreach (var instruction in method.Body.Instructions) {
						if (instruction.OpCode.Code == Code.Ldc_I4 && instruction.Operand is int value && resourcesById.ContainsKey (value)) {
							ids.Add (value);
						} else if (isStaticConstructor && instruction.OpCode.Code == Code.Stsfld && instruction.Operand is FieldReference field) {
							// The static constructor sets the int[] fields one after the other.
							AddDesignerMember (type.Name, field.Name, ids);
							ids = new List<int> ();
						}
					}
					if (!isStaticConstructor) {
						var name = method.Name.StartsWith ("get_", StringComparison.Ordinal) ? method.Name.Substring (4) : method.Name;
						AddDesignerMember (type.Name, name, ids);
					}
				}
			}
		}

		void AddDesignerMember (string typeName, string memberName, List<int> ids)
		{
			if (ids.Count == 0)
				return;
			var key = $"{typeName}/{memberName}";
			if (designerMembers.TryGetValue (key, out var existing)) {
				existing.AddRange (ids);
			} else {
				designerMembers [key] = ids;
			}
		}

		void ScanAssembly (string path)
		{
			using var assembly = AssemblyDefinition.ReadAssembly (path);
			ScanCustomAttributes (assembly);
			foreach (var module in assembly.Modules) {
				ScanCustomAttributes (module);
				foreach (var type in module.GetTypes ()) {
					ScanCustomAttributes (type);
					foreach (var genericParameter in type.GenericParameters) {
						ScanCustomAttributes (genericParameter);
						foreach (var constraint in genericParameter.Constraints) {
							ScanCustomAttributes (constraint);
						}
					}
					foreach (var implementation in type.Interfaces) {
						ScanCustomAttributes (implementation);
					}
					foreach (var field in type.Fields) {
						ScanCustomAttributes (field);
						if (field.HasConstant) {
							ScanMetadataValue (field.Constant);
						}
						// Constant arrays can store resource IDs in field data.
						if (field.RVA == 0)
							continue;
						var data = field.InitialValue;
						for (int i = 0; i + 4 <= data.Length; i += 4) {
							KeepId (BitConverter.ToInt32 (data, i));
						}
					}
					foreach (var method in type.Methods) {
						ScanCustomAttributes (method);
						ScanCustomAttributes (method.MethodReturnType);
						foreach (var parameter in method.Parameters) {
							ScanCustomAttributes (parameter);
						}
						foreach (var genericParameter in method.GenericParameters) {
							ScanCustomAttributes (genericParameter);
							foreach (var constraint in genericParameter.Constraints) {
								ScanCustomAttributes (constraint);
							}
						}
						if (!method.HasBody)
							continue;
						foreach (var instruction in method.Body.Instructions) {
							ScanInstruction (instruction);
						}
					}
					foreach (var property in type.Properties) {
						ScanCustomAttributes (property);
						foreach (var parameter in property.Parameters) {
							ScanCustomAttributes (parameter);
						}
					}
					foreach (var @event in type.Events) {
						ScanCustomAttributes (@event);
					}
				}
			}
		}

		void ScanCustomAttributes (ICustomAttributeProvider provider)
		{
			if (!provider.HasCustomAttributes)
				return;
			foreach (var attribute in provider.CustomAttributes) {
				foreach (var argument in attribute.ConstructorArguments) {
					ScanMetadataValue (argument.Value);
				}
				foreach (var field in attribute.Fields) {
					ScanMetadataValue (field.Argument.Value);
				}
				foreach (var property in attribute.Properties) {
					ScanMetadataValue (property.Argument.Value);
				}
			}
		}

		void ScanMetadataValue (object? value)
		{
			switch (value) {
				case int id:
					KeepId (id);
					break;
				case string name:
					KeepName (name);
					break;
				case CustomAttributeArgument argument:
					ScanMetadataValue (argument.Value);
					break;
				case CustomAttributeArgument [] arguments:
					foreach (var argument in arguments) {
						ScanMetadataValue (argument.Value);
					}
					break;
			}
		}

		void ScanInstruction (Instruction instruction)
		{
			switch (instruction.Operand) {
				case int value when instruction.OpCode.Code == Code.Ldc_I4:
					KeepId (value);
					break;
				case string value:
					// Names for Resources.GetIdentifier(), or file names such as "dotnet_bot.png"
					KeepName (value);
					break;
				case MemberReference member when member is MethodReference or FieldReference:
					if (member.DeclaringType?.DeclaringType?.Namespace == DesignerNamespace) {
						var name = member.Name.StartsWith ("get_", StringComparison.Ordinal) ? member.Name.Substring (4) : member.Name;
						if (designerMembers.TryGetValue ($"{member.DeclaringType.Name}/{name}", out var ids)) {
							foreach (var id in ids) {
								KeepId (id);
							}
						}
					}
					break;
				case Instruction [] targets:
					// A switch on consecutive IDs is "ldc.i4 <first ID>; sub; switch", so only the first ID is a constant.
					if (instruction.Previous?.OpCode.Code == Code.Sub &&
							instruction.Previous.Previous is { OpCode.Code: Code.Ldc_I4, Operand: int first }) {
						for (int i = 0; i < targets.Length; i++) {
							KeepId (first + i);
						}
					}
					break;
			}
		}

		void KeepId (int id)
		{
			if (resourcesById.TryGetValue (id, out var reference)) {
				keep.Add (reference);
			}
		}

		void KeepName (string value)
		{
			int slash = value.LastIndexOf ('/');
			if (slash >= 0)
				value = value.Substring (slash + 1);
			int colon = value.LastIndexOf (':');
			if (colon >= 0)
				value = value.Substring (colon + 1);
			KeepNameMatch (value);
			int dot = value.IndexOf ('.');
			if (dot > 0) {
				// R.txt replaces dots in style names with underscores.
				KeepNameMatch (value.Replace ('.', '_'));
				KeepNameMatch (value.Substring (0, dot));
			}
		}

		void KeepNameMatch (string value)
		{
			if (resourcesByName.TryGetValue (value, out var references)) {
				foreach (var reference in references) {
					keep.Add (reference);
				}
			}
		}

		// Preserve entry compression because aapt2 stores some files uncompressed.
		void WriteArchive ()
		{
			var output = TaskEnvironment.GetAbsolutePath (OutputFile);
			Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (Path.GetDirectoryName (output.Value)));
			using var source = ZipFile.OpenRead (TaskEnvironment.GetAbsolutePath (ResourcesArchive));
			using var stream = File.Create (output);
			using var destination = new ZipArchive (stream, ZipArchiveMode.Create);
			foreach (var entry in source.Entries) {
				var compression = entry.CompressedLength < entry.Length ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
				var copy = destination.CreateEntry (entry.FullName, compression);
				copy.LastWriteTime = entry.LastWriteTime;
				using var from = entry.Open ();
				using var to = copy.Open ();
				from.CopyTo (to);
			}
			if (keep.Count == 0)
				return;
			var keepFileName = $"{KeepFileEntryPrefix}.xml";
			for (int i = 1; source.GetEntry (keepFileName) is not null; i++)
				keepFileName = $"{KeepFileEntryPrefix}_{i}.xml";
			var keepFile = destination.CreateEntry (keepFileName, CompressionLevel.Optimal);
			using var writer = new StreamWriter (keepFile.Open (), new UTF8Encoding (encoderShouldEmitUTF8Identifier: false));
			writer.Write ("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
			writer.Write ($"<resources xmlns:tools=\"http://schemas.android.com/tools\" tools:keep=\"{string.Join (",", keep)}\" />\n");
		}
	}
}
