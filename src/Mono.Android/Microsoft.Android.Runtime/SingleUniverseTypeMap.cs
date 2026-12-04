#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Java.Interop;

namespace Microsoft.Android.Runtime;

/// <summary>
/// Wraps a single <see cref="IReadOnlyDictionary{String, Type}"/> universe
/// and its proxy type map. Handles <see cref="JavaPeerAliasesAttribute"/>
/// alias resolution within that universe.
/// Used in both Debug (one per assembly) and Release (single merged).
/// </summary>
sealed class SingleUniverseTypeMap : ITypeMap
{
	static readonly object s_noEntry = new ();
	static readonly Func<Type, object> s_createEntry = CreateEntry;

	readonly IReadOnlyDictionary<string, Type> _typeMap;
	readonly IReadOnlyDictionary<Type, Type> _proxyTypeMap;

	// Typemap entry type -> its canonical JavaPeerProxy, its JavaPeerAliasesAttribute, or s_noEntry.
	// Every lookup path shares one attribute instance per entry type.
	readonly ConcurrentDictionary<Type, object> _entries = new ();

	public SingleUniverseTypeMap (IReadOnlyDictionary<string, Type> typeMap, IReadOnlyDictionary<Type, Type> proxyTypeMap)
	{
		ArgumentNullException.ThrowIfNull (typeMap);
		ArgumentNullException.ThrowIfNull (proxyTypeMap);
		_typeMap = typeMap;
		_proxyTypeMap = proxyTypeMap;
	}

	object GetEntry (Type entryType) => _entries.GetOrAdd (entryType, s_createEntry);

	static object CreateEntry (Type entryType)
	{
		return (object?) entryType.GetCustomAttribute<JavaPeerProxy> (inherit: false)
			?? (object?) entryType.GetCustomAttribute<JavaPeerAliasesAttribute> (inherit: false)
			?? s_noEntry;
	}

	public void CollectProxyTypes (string jniName, ref JniProxyCacheBuilder builder)
	{
		if (!_typeMap.TryGetValue (jniName, out var mappedType)) {
			return;
		}

		switch (GetEntry (mappedType)) {
		case JavaPeerProxy proxy:
			builder.Add (proxy);
			break;
		case JavaPeerAliasesAttribute aliases:
			foreach (var key in aliases.Aliases) {
				if (_typeMap.TryGetValue (key, out var aliasEntryType) && GetEntry (aliasEntryType) is JavaPeerProxy aliasProxy) {
					builder.Add (aliasProxy);
				}
			}
			break;
		}
	}

	public bool TryGetProxy (Type managedType, [NotNullWhen (true)] out JavaPeerProxy? proxy)
	{
		if (!_proxyTypeMap.TryGetValue (managedType, out var mappedProxyType)) {
			proxy = null;
			return false;
		}

		switch (GetEntry (mappedProxyType)) {
		case JavaPeerProxy directProxy:
			proxy = directProxy;
			return true;
		case JavaPeerAliasesAttribute aliases:
			// A generic definition can match a base alias; prefer its own proxy.
			JavaPeerProxy? compatibleProxy = null;
			foreach (var key in aliases.Aliases) {
				if (_typeMap.TryGetValue (key, out var aliasEntryType) &&
						GetEntry (aliasEntryType) is JavaPeerProxy aliasProxy &&
						TrimmableTypeMap.TargetTypeMatches (managedType, aliasProxy.TargetType)) {
					if (!managedType.IsGenericTypeDefinition || aliasProxy.TargetType == managedType) {
						proxy = aliasProxy;
						return true;
					}
					compatibleProxy ??= aliasProxy;
				}
			}
			proxy = compatibleProxy;
			return proxy is not null;
		}

		proxy = null;
		return false;
	}
}
