#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using Java.Interop;

namespace Microsoft.Android.Runtime;

/// <summary>
/// Abstraction over a generated typemap universe.
/// Both Debug (per-assembly universes) and Release (single merged universe)
/// go through this interface, so <see cref="TrimmableTypeMap"/> doesn't need
/// to know about aliasing mechanics.
/// </summary>
interface ITypeMap
{
	/// <summary>
	/// Adds all proxy types mapped to a JNI name, resolving alias holders.
	/// </summary>
	void CollectProxyTypes (string jniName, ref JniProxyCacheBuilder builder);

	/// <summary>
	/// Resolves a managed type to its canonical <see cref="JavaPeerProxy"/> instance,
	/// resolving alias holders. Returns the same instance as <see cref="CollectProxyTypes"/>.
	/// </summary>
	bool TryGetProxy (Type managedType, [NotNullWhen (true)] out JavaPeerProxy? proxy);
}
