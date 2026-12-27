#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Xamarin.Android.Tasks
{
	internal class AssemblyIdentityMap
	{
		List<string> map = new List<string> ();
		Dictionary<string, int> indexes = new Dictionary<string, int> (StringComparer.Ordinal);

		public void Load (string mapFile)
		{
			map.Clear ();
			indexes.Clear ();
			if (mapFile.IsNullOrWhiteSpace () || !File.Exists (mapFile))
				return;
			foreach (var s in File.ReadLines (mapFile))
				Add (s);
		}

		int Add (string assemblyIdentity)
		{
			if (!indexes.TryGetValue (assemblyIdentity, out int index)) {
				index = map.Count;
				indexes.Add (assemblyIdentity, index);
				map.Add (assemblyIdentity);
			}
			return index;
		}

		/// <summary>
		/// Returns the index of the file in $(_AndroidLibrayProjectAssemblyMapFile): map.cache
		/// Adds the file to the cache if it doesn't exist.
		/// </summary>
		/// <param name="assemblyIdentity">The assembly file name or the full path of an AAR.</param>
		public string GetLibraryImportDirectoryNameForAssembly (string assemblyIdentity)
		{
			return Add (assemblyIdentity).ToString (CultureInfo.InvariantCulture);
		}

		/// <summary>
		/// Returns the assembly name or AAR path for the provided `lp` directory.
		/// </summary>
		/// <param name="dir">The directory in the `lp` directory which we want to resolve.</param>
		public string GetAssemblyNameForImportDirectory (string dir)
		{
			if (!int.TryParse (dir, out int index))
				return string.Empty;
			if (index < 0 || index > map.Count)
				return string.Empty;
			return map [index];
		}

		public void Save (string mapFile)
		{
			if (map.Count == 0)
				return;
			var sb = new StringBuilder ();
			foreach (var item in map) {
				sb.AppendLine (item);
			}
			File.WriteAllText (mapFile, sb.ToString ());
		}
	}
}
