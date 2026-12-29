#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ELFSharp.ELF;
using ELFSharp.ELF.Sections;
using ELFSharp.ELF.Segments;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Utilities;

namespace Xamarin.Android.Tasks;

static partial class ELFHelper
{
	const string BinaryBlobLibraryName = "libbinary_blobs.so";
	const int DynamicNullTag = 0;
	const int DynamicNeededTag = 1;
	const int DynamicStringTableTag = 5;
	const int DynamicStringTableSizeTag = 10;
	const int DynamicSonameTag = 14;

	public static bool StreamHasBinaryBlobSoname (TaskLoggingHelper log, Stream stream, string source)
	{
		try {
			using IELF elf = ELFReader.Load (stream, shouldOwnStream: false);
			return HasSoname (elf, BinaryBlobLibraryName);
		} catch (Exception ex) {
			log.LogDebugMessage ($"Attempt to read the SONAME from '{source}' failed with exception.");
			log.LogDebugMessage (ex.ToString ());
			return false;
		}
	}

	static bool HasSoname (IELF elf, string soname) =>
		ReadDynamicLibraryNames (elf, elf.GetSections<IDynamicSection> (), includeDependencies: false)
			.Any (entry => entry.Name == soname);

	public static (string? Soname, string [] Dependencies) ReadNativeLibraryDependencies (Stream stream)
	{
		using IELF elf = ELFReader.Load (stream, shouldOwnStream: false);
		var dynamicSection = elf.GetSections<IDynamicSection> ().SingleOrDefault ()
			?? throw new InvalidDataException ("No ELF dynamic section was found.");
		string? soname = null;
		var dependencies = new List<string> ();
		foreach (var (tag, name) in ReadDynamicLibraryNames (elf, [dynamicSection], includeDependencies: true)) {
			if (tag == DynamicSonameTag)
				soname = name;
			else
				dependencies.Add (name);
		}
		return (soname, dependencies.ToArray ());
	}

	static IEnumerable<(int Tag, string Name)> ReadDynamicLibraryNames (IELF elf, IEnumerable<IDynamicSection> sections, bool includeDependencies)
	{
		foreach (IDynamicSection dynamicSection in sections) {
			ulong? stringTableAddress = null;
			ulong? stringTableSize = null;
			var offsets = new List<(int Tag, ulong Offset)> ();
			foreach (IDynamicEntry entry in dynamicSection.Entries) {
				if ((int)entry.Tag == DynamicNullTag)
					break;
				var (hasValue, value) = GetDynamicValue (entry);
				if (!hasValue) {
					if (includeDependencies && ((int)entry.Tag == DynamicNeededTag ||
							(int)entry.Tag == DynamicStringTableTag || (int)entry.Tag == DynamicStringTableSizeTag ||
							(int)entry.Tag == DynamicSonameTag))
						throw new InvalidDataException ("An ELF dynamic library entry has an unsupported value type.");
					continue;
				}
				switch ((int)entry.Tag) {
					case DynamicStringTableTag:
						stringTableAddress = value;
						break;
					case DynamicStringTableSizeTag:
						stringTableSize = value;
						break;
					case DynamicNeededTag when includeDependencies:
					case DynamicSonameTag:
						offsets.Add (((int)entry.Tag, value));
						break;
				}
			}
			if (offsets.Count == 0)
				continue;
			if (!stringTableAddress.HasValue || !stringTableSize.HasValue) {
				if (includeDependencies)
					throw new InvalidDataException ("The ELF dynamic string table is missing.");
				continue;
			}

			bool foundTable = false;
			foreach (IStringTable strings in elf.GetSections<IStringTable> ()) {
				if (!TryGetSectionAddress (strings, out ulong sectionAddress, out ulong sectionSize) ||
						stringTableAddress.Value < sectionAddress)
					continue;
				ulong tableOffset = stringTableAddress.Value - sectionAddress;
				if (tableOffset > sectionSize || stringTableSize.Value > sectionSize - tableOffset)
					continue;
				foundTable = true;
				foreach (var (tag, offset) in offsets) {
					if (offset >= stringTableSize.Value || tableOffset > long.MaxValue ||
							offset > (ulong)long.MaxValue - tableOffset) {
						if (includeDependencies)
							throw new InvalidDataException ("An ELF dynamic string offset is out of range.");
						continue;
					}
					string name = strings [(long)(tableOffset + offset)];
					if (includeDependencies && name.Length == 0)
						throw new InvalidDataException ("An ELF dynamic library name is empty.");
					yield return (tag, name);
				}
				if (includeDependencies)
					break;
			}
			if (includeDependencies && !foundTable)
				throw new InvalidDataException ("The ELF dynamic string table could not be located.");
		}
	}

	static (bool Success, ulong Value) GetDynamicValue (IDynamicEntry entry) => entry switch {
		DynamicEntry<ulong> { Value: var value } => (true, value),
		DynamicEntry<uint> { Value: var value } => (true, value),
		_ => (false, 0),
	};

	static bool TryGetSectionAddress (IStringTable section, out ulong address, out ulong size)
	{
		switch (section) {
			case Section<ulong> section64:
				address = section64.LoadAddress;
				size = section64.Size;
				return true;
			case Section<uint> section32:
				address = section32.LoadAddress;
				size = section32.Size;
				return true;
			default:
				address = 0;
				size = 0;
				return false;
		}
	}
}
