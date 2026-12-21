#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using Mono.Cecil;

namespace Xamarin.Android.Tasks
{
	public partial class MonoAndroidHelper
	{
		internal static IEnumerable<string> GetLengthPrefixedPaths (string paths, string lengths)
		{
			if (lengths.Length == 0) {
				if (paths.Length != 0)
					throw new FormatException ("Custom view assembly paths have no lengths.");
				yield break;
			}

			var offset = 0;
			var sizes = lengths.Split ('|');
			for (var i = 0; i < sizes.Length; i++) {
				if (i > 0 && (offset == paths.Length || paths [offset++] != '|'))
					throw new FormatException ("Invalid custom view assembly path separator.");
				if (!int.TryParse (sizes [i], NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
					length == 0 || length > paths.Length - offset)
					throw new FormatException ("Invalid custom view assembly path length.");
				yield return paths.Substring (offset, length);
				offset += length;
			}
			if (offset != paths.Length)
				throw new FormatException ("Custom view assembly paths and lengths do not match.");
		}

		static readonly HashSet<string> KnownAssemblyNames = new (StringComparer.OrdinalIgnoreCase) {
			"Mono.Android",
			"Mono.Android.Export",
			"Mono.Android.Runtime",
			"Java.Interop",
		};

		public static bool IsFrameworkAssembly (AssemblyDefinition assembly) =>
			KnownAssemblyNames.Contains (assembly.Name.Name);

		public static bool IsFrameworkAssembly (string assembly) =>
			KnownAssemblyNames.Contains (Path.GetFileNameWithoutExtension (assembly));

		// Is this assembly a .NET for Android assembly?
		public static bool IsDotNetAndroidAssembly (AssemblyDefinition assembly)
		{
			foreach (var attribute in assembly.CustomAttributes.Where (a => a.AttributeType.FullName == "System.Runtime.Versioning.TargetPlatformAttribute")) {
				foreach (var p in attribute.ConstructorArguments) {
					// Of the form "android30"
					var value = p.Value?.ToString ();

					if (value is not null && value.StartsWith ("android", StringComparison.OrdinalIgnoreCase))
						return true;
				}
			}

			return false;
		}

		static readonly char [] CustomViewMapSeparator = [';'];

		public static Dictionary<string, HashSet<string>> LoadCustomViewMapFile (string mapFile)
		{
			var map = new Dictionary<string, HashSet<string>> ();
			if (!File.Exists (mapFile))
				return map;
			foreach (var s in File.ReadLines (mapFile)) {
				var items = s.Split (CustomViewMapSeparator, count: 2);
				var key = items [0];
				var value = items [1];
				HashSet<string>? set;
				if (!map.TryGetValue (key, out set))
					map.Add (key, set = new HashSet<string> ());
				set.Add (value);
			}
			return map;
		}
	}
}
