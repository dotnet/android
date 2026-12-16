using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Generates per-assembly acw-map.txt content from <see cref="JavaPeerInfo"/> records.
/// The acw-map.txt file maps managed type names to Java/ACW type names, consumed by
/// <c>_ConvertCustomView</c> to fix up custom view names in layout XMLs.
///
/// Format per type (3 lines):
///   Line 1: PartialAssemblyQualifiedName;JavaKey  (always written)
///   Line 2: ManagedKey;JavaKey
///   Line 3: CompatJniName;JavaKey
///
/// Java keys use dots for packages and preserve '$' for nested classes:
/// e.g., "android.app.Activity" and "android.view.View$OnClickListener".
/// </summary>
public static class AcwMapWriter
{
	/// <summary>
	/// Writes acw-map lines for the given <paramref name="peers"/> to the <paramref name="writer"/>.
	/// Per-assembly maps write all 3 line variants unconditionally. No conflict detection
	/// is performed — the merged acw-map.txt is a simple concatenation consumed by
	/// LoadMapFile which uses first-entry-wins semantics for duplicate keys.
	/// </summary>
	public static void Write (TextWriter writer, IEnumerable<JavaPeerInfo> peers)
	{
		foreach (var peer in peers.OrderBy (p => p.ManagedTypeName, StringComparer.Ordinal)) {
			string javaKey = JniSignatureHelper.JniNameToJavaBinaryName (peer.JavaName);
			string managedKey = peer.ManagedTypeName;
			string compatJniName = peer.CompatJniName == peer.JavaName
				? javaKey
				: JniSignatureHelper.JniNameToJavaBinaryName (peer.CompatJniName);

			// Line 1: PartialAssemblyQualifiedName;JavaKey
			writer.Write (managedKey);
			writer.Write (", ");
			writer.Write (peer.AssemblyName);
			writer.Write (';');
			writer.WriteLine (javaKey);

			// Line 2: ManagedKey;JavaKey
			writer.Write (managedKey);
			writer.Write (';');
			writer.WriteLine (javaKey);

			// Line 3: CompatJniName;JavaKey
			writer.Write (compatJniName);
			writer.Write (';');
			writer.WriteLine (javaKey);
		}
	}

	/// <summary>
	/// Writes the Java names of the interface <paramref name="peers"/>, one per line, in the same
	/// format as the acw-map Java keys. R8 uses them to keep 'implements' for these interfaces.
	/// </summary>
	public static void WriteInterfaces (TextWriter writer, IEnumerable<JavaPeerInfo> peers)
	{
		var names = peers
			.Where (p => p.IsInterface)
			.Select (p => JniSignatureHelper.JniNameToJavaBinaryName (p.JavaName))
			.Distinct (StringComparer.Ordinal)
			.OrderBy (n => n, StringComparer.Ordinal);
		foreach (var name in names) {
			writer.WriteLine (name);
		}
	}
}
