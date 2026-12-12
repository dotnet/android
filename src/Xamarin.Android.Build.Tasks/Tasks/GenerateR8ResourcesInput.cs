#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Xml;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;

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

		public ITaskItem []? Assemblies { get; set; }

		readonly Dictionary<int, string> resourcesById = new ();
		readonly Dictionary<string, List<string>> resourcesByName = new (StringComparer.OrdinalIgnoreCase);
		readonly SortedSet<string> keep = new (StringComparer.Ordinal);
		readonly Dictionary<string, PrimitiveTypeCode> enumTypes = new (StringComparer.Ordinal);

		public override bool RunTask ()
		{
			ReadRTxt ();
			var assemblies = new List<(AbsolutePath Path, PEReader PE)> ();
			try {
				foreach (var item in Assemblies ?? []) {
					// Designer members are named after resources, so references to them are matched by name.
					if (string.Equals (Path.GetFileNameWithoutExtension (item.ItemSpec), DesignerNamespace, StringComparison.OrdinalIgnoreCase))
						continue;
					var path = TaskEnvironment.GetAbsolutePath (item.ItemSpec);
					assemblies.Add ((path, new PEReader (File.OpenRead (path))));
				}
				// Attribute arguments can use enums from other assemblies, so read all enum types first.
				foreach (var assembly in assemblies)
					ReadEnumTypes (assembly.PE.GetMetadataReader ());
				foreach (var assembly in assemblies)
					ScanAssembly (assembly.Path, assembly.PE);
			} finally {
				foreach (var assembly in assemblies)
					assembly.PE.Dispose ();
			}
			Log.LogDebugMessage ($"Keeping {keep.Count} resources used by managed code: {string.Join (",", keep)}");
			WriteArchive ();
			return !Log.HasLoggedErrors;
		}

		// Lines are "int <type> <name> 0x7f010000" or "int[] styleable <name> { 0x7f010000, ... }".
		// "int styleable" values are array indexes, not resource IDs.
		void ReadRTxt ()
		{
			var styleables = new List<string []> ();
			foreach (var line in File.ReadLines (TaskEnvironment.GetAbsolutePath (RTxtFile))) {
				var items = line.Split ([' '], 4, StringSplitOptions.RemoveEmptyEntries);
				if (items.Length != 4)
					continue;
				if (items [0] == "int[]")
					styleables.Add (items);
				else if (items [0] == "int" && items [1] != "styleable" && TryParseId (items [3], out int id))
					AddName (items [2], resourcesById [id] = $"@{items [1]}/{items [2]}");
			}
			// A Styleable array keeps the attributes it lists.
			foreach (var items in styleables) {
				foreach (var value in items [3].Trim ('{', '}', ' ').Split (',')) {
					if (TryParseId (value, out int id) && resourcesById.TryGetValue (id, out var reference))
						AddName (items [2], reference);
				}
			}
		}

		static bool TryParseId (string value, out int id)
		{
			value = value.Trim ();
			id = 0;
			return value.StartsWith ("0x", StringComparison.OrdinalIgnoreCase) &&
				int.TryParse (value.Substring (2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id);
		}

		void AddName (string name, string reference)
		{
			if (!resourcesByName.TryGetValue (name, out var list))
				resourcesByName [name] = list = new List<string> ();
			list.Add (reference);
		}

		// An enum stores its value in the "value__" instance field.
		void ReadEnumTypes (MetadataReader reader)
		{
			foreach (var handle in reader.TypeDefinitions) {
				foreach (var fieldHandle in reader.GetTypeDefinition (handle).GetFields ()) {
					var field = reader.GetFieldDefinition (fieldHandle);
					if ((field.Attributes & FieldAttributes.Static) != 0 || !reader.StringComparer.Equals (field.Name, "value__"))
						continue;
					var signature = reader.GetBlobReader (field.Signature);
					signature.ReadSignatureHeader ();
					enumTypes [GetFullName (reader, handle)] = (PrimitiveTypeCode) signature.ReadSignatureTypeCode ();
					break;
				}
			}
		}

		static string GetFullName (MetadataReader reader, TypeDefinitionHandle handle)
		{
			var type = reader.GetTypeDefinition (handle);
			var declaringType = type.GetDeclaringType ();
			if (!declaringType.IsNil)
				return $"{GetFullName (reader, declaringType)}+{reader.GetString (type.Name)}";
			return GetFullName (reader.GetString (type.Namespace), reader.GetString (type.Name));
		}

		static string GetFullName (MetadataReader reader, TypeReferenceHandle handle)
		{
			var type = reader.GetTypeReference (handle);
			if (type.ResolutionScope.Kind == HandleKind.TypeReference)
				return $"{GetFullName (reader, (TypeReferenceHandle) type.ResolutionScope)}+{reader.GetString (type.Name)}";
			return GetFullName (reader.GetString (type.Namespace), reader.GetString (type.Name));
		}

		static string GetFullName (string ns, string name) => ns.Length == 0 ? name : $"{ns}.{name}";

		void ScanAssembly (AbsolutePath path, PEReader pe)
		{
			var reader = pe.GetMetadataReader ();
			var attributeTypes = new AttributeTypeProvider (enumTypes);

			foreach (var handle in reader.MethodDefinitions) {
				int rva = reader.GetMethodDefinition (handle).RelativeVirtualAddress;
				if (rva != 0)
					ScanMethodBody (reader, pe.GetMethodBody (rva).GetILReader ());
			}

			// Field, parameter, and property default values.
			for (int i = 1; i <= reader.GetTableRowCount (TableIndex.Constant); i++) {
				var constant = reader.GetConstant (MetadataTokens.ConstantHandle (i));
				var blob = reader.GetBlobReader (constant.Value);
				if (constant.TypeCode == ConstantTypeCode.Int32)
					KeepId (blob.ReadInt32 ());
				else if (constant.TypeCode == ConstantTypeCode.String)
					KeepName (blob.ReadUTF16 (blob.Length));
			}

			// Array initializers such as "new [] { Resource.Drawable.a, Resource.Drawable.b }" store IDs in field data.
			foreach (var handle in reader.FieldDefinitions) {
				var field = reader.GetFieldDefinition (handle);
				int rva = field.GetRelativeVirtualAddress ();
				if (rva == 0)
					continue;
				var signature = reader.GetBlobReader (field.Signature);
				signature.ReadSignatureHeader ();
				int size = signature.ReadSignatureTypeCode () switch {
					SignatureTypeCode.Int32 => 4,
					SignatureTypeCode.Int64 => 8,
					SignatureTypeCode.TypeHandle when signature.ReadTypeHandle () is { Kind: HandleKind.TypeDefinition } type =>
						reader.GetTypeDefinition ((TypeDefinitionHandle) type).GetLayout ().Size,
					_ => 0,
				};
				var data = pe.GetSectionData (rva).GetReader (0, size);
				while (data.RemainingBytes >= 4)
					KeepId (data.ReadInt32 ());
			}

			foreach (var handle in reader.CustomAttributes) {
				CustomAttributeValue<string?> value;
				try {
					value = reader.GetCustomAttribute (handle).DecodeValue (attributeTypes);
				} catch (BadImageFormatException e) {
					Log.LogDebugMessage ($"Skipping a custom attribute in {path}: {e.Message}");
					continue;
				}
				foreach (var argument in value.FixedArguments)
					ScanAttributeValue (argument.Value);
				foreach (var argument in value.NamedArguments)
					ScanAttributeValue (argument.Value);
			}
		}

		void ScanAttributeValue (object? value)
		{
			switch (value) {
				case int id:
					KeepId (id);
					break;
				case string name:
					KeepName (name);
					break;
				case ImmutableArray<CustomAttributeTypedArgument<string?>> array:
					foreach (var item in array)
						ScanAttributeValue (item.Value);
					break;
			}
		}

		static readonly Dictionary<short, OperandType> operandTypes = typeof (OpCodes)
			.GetFields (BindingFlags.Public | BindingFlags.Static)
			.Select (f => (OpCode) f.GetValue (null))
			.ToDictionary (o => o.Value, o => o.OperandType);

		void ScanMethodBody (MetadataReader reader, BlobReader il)
		{
			int? previousConstant = null, normalizedStart = null, rangeStart = null;
			while (il.RemainingBytes > 0) {
				byte b = il.ReadByte ();
				short opCode = b == 0xFE ? (short) (0xFE00 | il.ReadByte ()) : b;
				int? constant = null;
				// Roslyn can lower adjacent cases with the same body to
				// "ldc.i4 <first ID>; sub; ldc.i4 <last - first>; ble.un" (or bgt.un).
				if (rangeStart is int first && previousConstant is int width && width >= 0 &&
						(opCode == OpCodes.Ble_Un.Value || opCode == OpCodes.Ble_Un_S.Value ||
						 opCode == OpCodes.Bgt_Un.Value || opCode == OpCodes.Bgt_Un_S.Value) &&
						resourcesById.ContainsKey (first)) {
					foreach (var resource in resourcesById) {
						if (unchecked ((uint) (resource.Key - first)) <= (uint) width)
							keep.Add (resource.Value);
					}
				}
				switch (operandTypes [opCode]) {
					case OperandType.InlineI:
						constant = il.ReadInt32 ();
						KeepId (constant.Value);
						break;
					case OperandType.InlineString:
						// Names for Resources.GetIdentifier(), or file names such as "dotnet_bot.png"
						KeepName (reader.GetUserString (MetadataTokens.UserStringHandle (il.ReadInt32 ())));
						break;
					case OperandType.InlineMethod:
					case OperandType.InlineField:
					case OperandType.InlineTok:
						KeepDesignerMember (reader, MetadataTokens.EntityHandle (il.ReadInt32 ()));
						break;
					case OperandType.InlineSwitch:
						int count = il.ReadInt32 ();
						// A switch on consecutive IDs is "ldc.i4 <first ID>; sub; switch", so only the first ID is a constant.
						if (normalizedStart is int start) {
							for (int i = 0; i < count; i++)
								KeepId (start + i);
						}
						il.Offset += count * 4;
						break;
					case OperandType.InlineNone:
						if (opCode >= OpCodes.Ldc_I4_M1.Value && opCode <= OpCodes.Ldc_I4_8.Value)
							constant = opCode - OpCodes.Ldc_I4_0.Value;
						break;
					case OperandType.ShortInlineI:
						if (opCode == OpCodes.Ldc_I4_S.Value)
							constant = il.ReadSByte ();
						else
							il.Offset += 1;
						break;
					case OperandType.ShortInlineBrTarget:
					case OperandType.ShortInlineVar:
						il.Offset += 1;
						break;
					case OperandType.InlineVar:
						il.Offset += 2;
						break;
					case OperandType.InlineI8:
					case OperandType.InlineR:
						il.Offset += 8;
						break;
					default:
						il.Offset += 4;
						break;
				}
				rangeStart = constant.HasValue ? normalizedStart : null;
				normalizedStart = opCode == OpCodes.Sub.Value ? previousConstant : null;
				previousConstant = constant;
			}
		}

		// Keep "foo" for _Microsoft.Android.Resource.Designer.Resource.Drawable.get_foo () and similar fields.
		void KeepDesignerMember (MetadataReader reader, EntityHandle handle)
		{
			if (handle.Kind == HandleKind.TypeReference) {
				var type = reader.GetTypeReference ((TypeReferenceHandle) handle);
				if (type.ResolutionScope.Kind != HandleKind.TypeReference ||
						!reader.StringComparer.Equals (reader.GetTypeReference ((TypeReferenceHandle) type.ResolutionScope).Namespace, DesignerNamespace))
					return;
				var group = reader.GetString (type.Name);
				foreach (var reference in resourcesById.Values) {
					var resourceType = reference.Substring (1, reference.IndexOf ('/') - 1);
					if (ResourceParser.GetNestedTypeName (resourceType) == group || (group == "Styleable" && resourceType == "attr"))
						keep.Add (reference);
				}
				return;
			}
			if (handle.Kind != HandleKind.MemberReference)
				return;
			var member = reader.GetMemberReference ((MemberReferenceHandle) handle);
			if (member.Parent.Kind != HandleKind.TypeReference)
				return;
			var scope = reader.GetTypeReference ((TypeReferenceHandle) member.Parent).ResolutionScope;
			if (scope.Kind != HandleKind.TypeReference ||
					!reader.StringComparer.Equals (reader.GetTypeReference ((TypeReferenceHandle) scope).Namespace, DesignerNamespace))
				return;
			var name = reader.GetString (member.Name);
			KeepNameMatch (name);
			if (name.StartsWith ("get_", StringComparison.Ordinal))
				KeepNameMatch (name.Substring (4));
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

		void WriteArchive ()
		{
			var output = TaskEnvironment.GetAbsolutePath (OutputFile);
			Directory.CreateDirectory (TaskEnvironment.GetAbsolutePath (Path.GetDirectoryName (output.Value)));
			var temporary = TaskEnvironment.GetAbsolutePath (OutputFile + ".tmp");
			try {
				WriteArchive (temporary);
				Files.CopyIfChanged (temporary, output, TaskEnvironment);
			} finally {
				File.Delete (temporary);
			}
		}

		// Preserve entry compression because aapt2 stores some files uncompressed.
		void WriteArchive (AbsolutePath output)
		{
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
			keepFile.LastWriteTime = new DateTimeOffset (1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
			using var writer = XmlWriter.Create (keepFile.Open (), new XmlWriterSettings {
				Encoding = new UTF8Encoding (encoderShouldEmitUTF8Identifier: false),
				Indent = false,
				NewLineChars = "\n",
			});
			writer.WriteStartDocument ();
			writer.WriteStartElement ("resources");
			writer.WriteAttributeString ("xmlns", "tools", null, "http://schemas.android.com/tools");
			writer.WriteAttributeString ("tools", "keep", "http://schemas.android.com/tools", string.Join (",", keep));
			writer.WriteEndElement ();
			writer.WriteEndDocument ();
		}

		// Types are full names, which are needed to tell System.Type from enums and to find the size of an enum.
		// Enums that are not in the scanned assemblies are assumed to be int.
		sealed class AttributeTypeProvider (Dictionary<string, PrimitiveTypeCode> enumTypes) : ICustomAttributeTypeProvider<string?>
		{
			public string? GetPrimitiveType (PrimitiveTypeCode typeCode) => null;
			public string? GetSystemType () => "System.Type";
			public string? GetSZArrayType (string? elementType) => null;
			public string? GetTypeFromDefinition (MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => GetFullName (reader, handle);
			public string? GetTypeFromReference (MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => GetFullName (reader, handle);
			// Serialized names can be assembly-qualified: "Namespace.Type, Assembly, Version=...".
			public string? GetTypeFromSerializedName (string name) => name.Split (',') [0].Trim ();
			public PrimitiveTypeCode GetUnderlyingEnumType (string? type) =>
				type is not null && enumTypes.TryGetValue (type, out var typeCode) ? typeCode : PrimitiveTypeCode.Int32;
			public bool IsSystemType (string? type) => type == "System.Type";
		}
	}
}