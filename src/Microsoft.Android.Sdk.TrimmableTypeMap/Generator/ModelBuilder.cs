using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Builds a <see cref="TypeMapAssemblyData"/> from scanned <see cref="JavaPeerInfo"/> records.
/// All decision logic (deduplication, alias detection, ACW filtering, 2-arg vs 3-arg attribute
/// selection, callback resolution, proxy naming) lives here.
/// The output model is a plain data structure that the emitter writes directly into a PE assembly.
/// </summary>
static class ModelBuilder
{
	const string ProxyTypeSuffix = "_Proxy";
	const string AliasHolderTypeSuffix = "_Aliases";

	static readonly SearchValues<char> ManagedTypeNameSeparators = SearchValues.Create (".+`");
	static readonly SearchValues<char> JniNameSeparators = SearchValues.Create ("/$");

	static readonly HashSet<string> EssentialRuntimeTypes = new (StringComparer.Ordinal) {
		"java/lang/Object",
		"java/lang/Class",
		"java/lang/String",
		"java/lang/Throwable",
		"java/lang/Exception",
		"java/lang/RuntimeException",
		"java/lang/Error",
		"java/lang/Thread",
		// Queried during NativeAOT JavaInteropRuntime.init before user code can
		// reference the managed interface, so the managed→JNI mapping must survive.
		"java/lang/Thread$UncaughtExceptionHandler",
	};

	/// <summary>
	/// Builds a TypeMap assembly model for the given peers.
	/// </summary>
	/// <param name="peers">Scanned Java peer types (typically from a single input assembly).</param>
	/// <param name="outputPath">Output .dll path — used to derive assembly/module names if not specified.</param>
	/// <param name="assemblyName">Explicit assembly name. If null, derived from <paramref name="outputPath"/>.</param>
	public static TypeMapAssemblyData Build (IReadOnlyList<JavaPeerInfo> peers, string outputPath, string? assemblyName = null)
	{
		ArgumentNullException.ThrowIfNull (peers);
		ArgumentNullException.ThrowIfNull (outputPath);
		assemblyName ??= Path.GetFileNameWithoutExtension (outputPath);

		var model = new TypeMapAssemblyData {
			AssemblyName = assemblyName,
			ModuleName = Path.GetFileName (outputPath),
		};

		// Invoker types are NOT emitted as separate proxies or TypeMap entries.
		// They are associated with their interface/abstract proxy so JniPeerMembers
		// can resolve the invoker type's registered JNI name.
		var invokerTypeNames = new HashSet<string> (
			peers.Select (p => p.InvokerTypeName).OfType<string> (),
			StringComparer.Ordinal);

		// Group non-invoker peers by JNI name to detect aliases (multiple .NET types → same Java class).
		// Use an ordered dictionary to ensure deterministic output across runs.
		var groups = new SortedDictionary<string, List<JavaPeerInfo>> (StringComparer.Ordinal);
		foreach (var peer in peers) {
			if (invokerTypeNames.Contains (peer.ManagedTypeName)) {
				continue;
			}
			if (!groups.TryGetValue (peer.JavaName, out var list)) {
				list = new List<JavaPeerInfo> ();
				groups [peer.JavaName] = list;
			}
			list.Add (peer);
		}

		var usedProxyNames = new HashSet<string> (StringComparer.Ordinal);

		foreach (var kvp in groups) {
			string jniName = kvp.Key;
			var peersForName = kvp.Value;

			if (peersForName.Count > 1) {
				peersForName.Sort (CompareAliasesForRuntimeResolution);
			}

			EmitPeers (model, jniName, peersForName, assemblyName, usedProxyNames);
		}

		BuildNativeRegistrations (model);

		// Compute IgnoresAccessChecksTo from cross-assembly references
		var referencedAssemblies = new SortedSet<string> (StringComparer.Ordinal);
		foreach (var proxy in model.ProxyTypes) {
			AddIfCrossAssembly (referencedAssemblies, proxy.TargetType?.AssemblyName, assemblyName);
			foreach (var uco in proxy.UcoMethods) {
				AddIfCrossAssembly (referencedAssemblies, uco.CallbackType.AssemblyName, assemblyName);
			}
			// Directly-registered [UnmanagedCallersOnly] callbacks have no wrapper in UcoMethods,
			// but ldftn still needs access to the (usually private) n_* method.
			foreach (var registration in proxy.NativeRegistrations) {
				if (registration.DirectCallback is not null) {
					AddIfCrossAssembly (referencedAssemblies, registration.DirectCallback.CallbackType.AssemblyName, assemblyName);
				}
			}
			if (proxy.ActivationCtor != null && !proxy.ActivationCtor.IsOnLeafType) {
				AddIfCrossAssembly (referencedAssemblies, proxy.ActivationCtor.DeclaringType.AssemblyName, assemblyName);
			}
		}

		// Always include Mono.Android — the emitter calls internal JNIEnv.DeleteRef
		// for JI-style activation cleanup (matching legacy TypeManager.CreateProxy behavior).
		referencedAssemblies.Add ("Mono.Android");

		model.IgnoresAccessChecksTo.AddRange (referencedAssemblies);

		return model;
	}

	static int CompareAliasesForRuntimeResolution (JavaPeerInfo a, JavaPeerInfo b)
	{
		// Java cannot supply type arguments for untyped peer activation.
		if (a.IsGenericDefinition != b.IsGenericDefinition) {
			return a.IsGenericDefinition ? 1 : -1;
		}

		// Prefer Mono.Android among equally activatable aliases.
		bool aMonoAndroid = string.Equals (a.AssemblyName, "Mono.Android", StringComparison.Ordinal);
		bool bMonoAndroid = string.Equals (b.AssemblyName, "Mono.Android", StringComparison.Ordinal);
		if (aMonoAndroid != bMonoAndroid) {
			return aMonoAndroid ? -1 : 1;
		}

		int result = StringComparer.Ordinal.Compare (a.ManagedTypeName, b.ManagedTypeName);
		return result != 0 ? result : StringComparer.Ordinal.Compare (a.AssemblyName, b.AssemblyName);
	}

	static void EmitPeers (TypeMapAssemblyData model, string jniName,
		List<JavaPeerInfo> peersForName, string assemblyName, HashSet<string> usedProxyNames)
	{
		bool isAliasGroup = peersForName.Count > 1;

		if (!isAliasGroup) {
			// Single peer — no aliases needed, emit directly with the base JNI name
			var peer = peersForName [0];
			if (peer.IsKotlinValueClass) {
				model.Entries.Add (BuildEntry (peer, proxy: null, assemblyName, jniName));
				return;
			}
			// A concrete type that supplies its own Java peer ([JniTypeSignature(GenerateJavaPeer=false)]
			// or an MCW binding without an activation ctor) is constructed managed-side via `new`, so its
			// managed→Java JNI name must still be resolvable in order to instantiate the correct Java class.
			// Such types have neither an activation ctor nor an invoker; without a proxy + association they
			// fall back to the generic mono.android.runtime.JavaObject peer and throw ArrayStoreException
			// when stored into a typed Java array (e.g. CrossReferenceBridge[]).
			bool needsManagedToJavaName = peer.DoNotGenerateAcw && !peer.IsInterface && !peer.IsAbstract;
			bool hasProxy = peer.ActivationCtor != null || peer.InvokerTypeName != null || needsManagedToJavaName;
			bool isAcw = !peer.DoNotGenerateAcw && !peer.IsInterface && peer.MarshalMethods.Count > 0;

			JavaPeerProxyData? proxy = null;
			if (hasProxy) {
				proxy = BuildProxyType (peer, jniName, usedProxyNames, isAcw);
				model.ProxyTypes.Add (proxy);
			}

			var entry = BuildEntry (peer, proxy, assemblyName, jniName);
			model.Entries.Add (entry);

			// Emit a TypeMapAssociation for every entry that has a proxy.
			// The runtime's _proxyTypeMap (GetOrCreateProxyTypeMapping) is populated from
			// TypeMapAssociationAttribute — NOT from TypeMapAttribute's 3rd arg.
			// Without this, the proxy type map is empty and CreatePeer fails for
			// interface types like IIterator where targetType-based lookup is needed.
			if (proxy != null) {
				AddProxyAssociation (model, peer, proxy, assemblyName);
			}
			return;
		}

		// Alias group: generate an alias holder and indexed entries for each peer.
		// The base JNI name maps to the alias holder; each peer gets "[0]", "[1]", etc.
		var aliasKeys = new List<string> ();
		string holderTypeName = JniNameToAliasHolderTypeName (jniName);
		var holderNamespace = "_TypeMap.Aliases";
		string holderRef = AssemblyQualify ($"{holderNamespace}.{holderTypeName}", assemblyName);

		for (int i = 0; i < peersForName.Count; i++) {
			var peer = peersForName [i];
			string entryJniName = $"{jniName}[{i}]";
			aliasKeys.Add (entryJniName);

			bool hasProxy = peer.ActivationCtor != null || peer.InvokerTypeName != null;
			bool isAcw = !peer.DoNotGenerateAcw && !peer.IsInterface && peer.MarshalMethods.Count > 0;

			JavaPeerProxyData? proxy = null;
			if (hasProxy) {
				proxy = BuildProxyType (peer, jniName, usedProxyNames, isAcw);
				model.ProxyTypes.Add (proxy);
			}

			model.Entries.Add (BuildEntry (peer, proxy, assemblyName, entryJniName));

			// Link each alias type to the alias holder for trimming
			model.Associations.Add (new TypeMapAssociationData {
				SourceTypeReference = AssemblyQualify (peer.ManagedTypeName, peer.AssemblyName),
				AliasProxyTypeReference = holderRef,
			});
			if (proxy != null && peer.InvokerTypeName != null) {
				AddProxyAssociation (model, peer.InvokerTypeName, peer.AssemblyName, proxy, assemblyName);
			}
		}

		// Base JNI name entry → alias holder (self-referencing trim target, kept alive by associations)
		bool aliasBaseUnconditional = EssentialRuntimeTypes.Contains (jniName)
			|| peersForName.Any (IsUnconditionalEntry);
		model.Entries.Add (new TypeMapAttributeData {
			MapKey = jniName,
			ProxyTypeReference = holderRef,
			TargetTypeReference = aliasBaseUnconditional ? null : holderRef,
		});

		model.AliasHolders.Add (new AliasHolderData {
			TypeName = holderTypeName,
			Namespace = holderNamespace,
			AliasKeys = aliasKeys,
		});
	}

	static void AddProxyAssociation (TypeMapAssemblyData model, JavaPeerInfo peer, JavaPeerProxyData proxy, string assemblyName)
	{
		AddProxyAssociation (model, peer.ManagedTypeName, peer.AssemblyName, proxy, assemblyName);
		if (peer.InvokerTypeName != null) {
			AddProxyAssociation (model, peer.InvokerTypeName, peer.AssemblyName, proxy, assemblyName);
		}
	}

	static void AddProxyAssociation (TypeMapAssemblyData model, string managedTypeName, string sourceAssemblyName, JavaPeerProxyData proxy, string outputAssemblyName)
	{
		model.Associations.Add (new TypeMapAssociationData {
			SourceTypeReference = AssemblyQualify (managedTypeName, sourceAssemblyName),
			AliasProxyTypeReference = AssemblyQualify ($"{proxy.Namespace}.{proxy.TypeName}", outputAssemblyName),
		});
	}

	/// <summary>
	/// Determines whether a type should use the unconditional (2-arg) TypeMap attribute.
	/// Unconditional types are always preserved by the trimmer.
	/// </summary>
	static bool IsUnconditionalEntry (JavaPeerInfo peer)
	{
		// Essential runtime types needed by the Java interop runtime
		if (EssentialRuntimeTypes.Contains (peer.JavaName)) {
			return true;
		}

		// Types marked unconditional by the scanner (component attributes: Activity, Service, etc.)
		if (peer.IsUnconditional) {
			return true;
		}

		// Explicit exports are Java entry points even without a managed caller.
		// Root the proxy, whose callback and constructor references preserve only
		// the Java-facing surface, rather than all members of the declaring type.
		return !peer.DoNotGenerateAcw && !peer.IsInterface && peer.MarshalMethods.Any (method => method.IsExport);
	}

	static void AddIfCrossAssembly (SortedSet<string> set, string? asmName, string outputAssemblyName)
	{
		if (asmName != null && !string.Equals (asmName, outputAssemblyName, StringComparison.Ordinal)) {
			set.Add (asmName);
		}
	}

	static string ManagedTypeNameToProxyTypeName (string managedTypeName)
	{
		return string.Create (managedTypeName.Length + ProxyTypeSuffix.Length, managedTypeName, static (destination, name) => {
			name.AsSpan ().ReplaceAny (destination, ManagedTypeNameSeparators, '_');
			ProxyTypeSuffix.AsSpan ().CopyTo (destination [name.Length..]);
		});
	}

	static string JniNameToAliasHolderTypeName (string jniName)
	{
		return string.Create (jniName.Length + AliasHolderTypeSuffix.Length, jniName, static (destination, name) => {
			name.AsSpan ().ReplaceAny (destination, JniNameSeparators, '_');
			AliasHolderTypeSuffix.AsSpan ().CopyTo (destination [name.Length..]);
		});
	}

	static JavaPeerProxyData BuildProxyType (JavaPeerInfo peer, string jniName, HashSet<string> usedProxyNames, bool isAcw)
	{
		// Use managed type name for proxy naming to guarantee uniqueness across aliases
		// (two types with the same JNI name will have different managed names).
		// Replace generic arity markers too, because backticks would make the emitted
		// proxy type itself look generic even though we don't emit generic parameters.
		var proxyTypeName = ManagedTypeNameToProxyTypeName (peer.ManagedTypeName);

		// Guard against name collisions (e.g., "My.Type" and "My_Type" both map to "My_Type_Proxy")
		if (!usedProxyNames.Add (proxyTypeName)) {
			int suffix = 2;
			string candidate;
			do {
				candidate = $"{proxyTypeName}_{suffix}";
				suffix++;
			} while (!usedProxyNames.Add (candidate));
			proxyTypeName = candidate;
		}

		var proxy = new JavaPeerProxyData {
			TypeName = proxyTypeName,
			JniName = jniName,
			TargetType = new TypeRefData {
				ManagedTypeName = peer.ManagedTypeName,
				AssemblyName = peer.AssemblyName,
			},
			IsAcw = isAcw,
			IsGenericDefinition = peer.IsGenericDefinition,
			CanResolveFromSealedTargetType = peer.IsSealed && string.Equals (peer.AssemblyName, "Mono.Android", StringComparison.Ordinal),
			CannotRegisterInStaticConstructor = peer.CannotRegisterInStaticConstructor,
		};

		if (peer.InvokerTypeName != null) {
			proxy.InvokerType = new TypeRefData {
				ManagedTypeName = peer.InvokerTypeName,
				AssemblyName = peer.AssemblyName,
			};
			proxy.InvokerActivationCtorStyle = peer.InvokerActivationCtorStyle ?? ActivationCtorStyle.XamarinAndroid;
		}

		if (peer.ActivationCtor != null) {
			bool isOnLeaf = string.Equals (peer.ActivationCtor.DeclaringTypeName, peer.ManagedTypeName, StringComparison.Ordinal);
			proxy.ActivationCtor = new ActivationCtorData {
				DeclaringType = peer.ActivationCtor.DeclaringType,
				IsOnLeafType = isOnLeaf,
				Style = peer.ActivationCtor.Style,
			};
		}

		if (isAcw) {
			BuildUcoMethods (peer, proxy);
			BuildUcoConstructors (peer, proxy);
		}

		return proxy;
	}

	static void BuildUcoMethods (JavaPeerInfo peer, JavaPeerProxyData proxy)
	{
		int ucoIndex = 0;
		for (int i = 0; i < peer.MarshalMethods.Count; i++) {
			var mm = peer.MarshalMethods [i];
			if (mm.IsConstructor) {
				continue;
			}

			proxy.UcoMethods.Add (new UcoMethodData {
				WrapperName = $"n_{mm.JniName}_uco_{ucoIndex}",
				CallbackMethodName = mm.NativeCallbackName,
				CallbackType = mm.DeclaringType ?? new TypeRefData {
					ManagedTypeName = !mm.DeclaringTypeName.IsNullOrEmpty () ? mm.DeclaringTypeName : peer.ManagedTypeName,
					AssemblyName = !mm.DeclaringAssemblyName.IsNullOrEmpty () ? mm.DeclaringAssemblyName : peer.AssemblyName,
				},
				JniSignature = mm.JniSignature,
				CallbackParameterTypeNames = mm.NativeCallbackParameterTypeNames,
				CallbackReturnTypeName = mm.NativeCallbackReturnTypeName,
				CallbackOwnsBoundary = mm.NativeCallbackBoundary.IsProtected,
				// A callback which is already [UnmanagedCallersOnly] is registered directly; a
				// generated wrapper would have to managed-call it, which is illegal.
				IsDirectUnmanagedCallersOnlyCallback = mm.IsUnmanagedCallersOnlyCallback && !mm.IsExport && !mm.CallManagedMethodDirectly,
				ExportMethodDispatch = (mm.IsExport || mm.CallManagedMethodDirectly) ? new ExportMethodDispatchData {
					ManagedMethodName = mm.ManagedMethodName,
					ParameterTypes = mm.ManagedParameterTypes,
					ParameterKinds = mm.ManagedParameterExportKinds,
					ReturnType = mm.ManagedReturnType,
					ReturnKind = mm.ManagedReturnExportKind,
					IsStatic = mm.IsStatic,
				} : null,
			});
			ucoIndex++;
		}
	}

	static void BuildUcoConstructors (JavaPeerInfo peer, JavaPeerProxyData proxy)
	{
		if (peer.ActivationCtor == null || peer.JavaConstructors.Count == 0) {
			return;
		}

		// Abstract and deferred JCWs do not call native constructor callbacks.
		if (peer.IsAbstract || peer.CannotRegisterInStaticConstructor) {
			return;
		}

		foreach (var ctor in peer.JavaConstructors) {
			proxy.UcoConstructors.Add (new UcoConstructorData {
				WrapperName = $"nctor_{ctor.ConstructorIndex}_uco",
				JniSignature = ctor.JniSignature,
				TargetType = new TypeRefData {
					ManagedTypeName = peer.ManagedTypeName,
					AssemblyName = peer.AssemblyName,
				},
				ManagedParameterTypes = ctor.ManagedParameterTypes,
				ParameterKinds = ctor.ManagedParameterExportKinds,
				HasMatchingManagedCtor = ctor.HasMatchingManagedCtor,
			});
		}
	}

	static void BuildNativeRegistrations (TypeMapAssemblyData model)
	{
		var sharedWrapperTargets = new Dictionary<UcoWrapperReuseKey, UcoWrapperTargetData> ();
		foreach (var proxy in model.ProxyTypes) {
			foreach (var uco in proxy.UcoMethods) {
				if (uco.IsDirectUnmanagedCallersOnlyCallback || !CanShareUcoWrapper (proxy, uco)) {
					continue;
				}

				ref var target = ref CollectionsMarshal.GetValueRefOrAddDefault (sharedWrapperTargets, CreateUcoWrapperReuseKey (uco), out bool exists);
				if (!exists) {
					target = UcoWrapperTargetData.From (proxy, uco.WrapperName);
				}
			}
		}

		foreach (var proxy in model.ProxyTypes) {
			HashSet<UcoMethodData>? reusedUcoMethods = null;

			HashSet<UcoMethodData>? directUcoMethods = null;

			foreach (var uco in proxy.UcoMethods) {
				var wrapperTarget = UcoWrapperTargetData.From (proxy, uco.WrapperName);

				if (uco.IsDirectUnmanagedCallersOnlyCallback) {
					(directUcoMethods ??= new ()).Add (uco);
					proxy.NativeRegistrations.Add (new NativeRegistrationData {
						JniMethodName = uco.CallbackMethodName,
						JniSignature = uco.JniSignature,
						WrapperMethodName = wrapperTarget.MethodName,
						WrapperTarget = wrapperTarget,
						DirectCallback = uco,
					});
					continue;
				}

				if (CanReuseUcoWrapper (proxy, uco) &&
				    sharedWrapperTargets.TryGetValue (CreateUcoWrapperReuseKey (uco), out var sharedWrapperTarget)) {
					wrapperTarget = sharedWrapperTarget;
					(reusedUcoMethods ??= new ()).Add (uco);
				}
				proxy.NativeRegistrations.Add (new NativeRegistrationData {
					JniMethodName = uco.CallbackMethodName,
					JniSignature = uco.JniSignature,
					WrapperMethodName = wrapperTarget.MethodName,
					WrapperTarget = wrapperTarget,
				});
			}

			if (directUcoMethods is not null) {
				proxy.UcoMethods.RemoveAll (uco => directUcoMethods.Contains (uco));
			}

			if (reusedUcoMethods is not null) {
				proxy.UcoMethods.RemoveAll (uco => reusedUcoMethods.Contains (uco));
			}

			foreach (var uco in proxy.UcoConstructors) {
				string jniName = uco.WrapperName;
				int ucoSuffix = jniName.LastIndexOf ("_uco", StringComparison.Ordinal);
				if (ucoSuffix >= 0) {
					jniName = jniName.Substring (0, ucoSuffix);
				}

				var wrapperTarget = UcoWrapperTargetData.From (proxy, uco.WrapperName);
				proxy.NativeRegistrations.Add (new NativeRegistrationData {
					JniMethodName = jniName,
					JniSignature = uco.JniSignature,
					WrapperMethodName = wrapperTarget.MethodName,
					WrapperTarget = wrapperTarget,
				});
			}
		}
	}

	static bool CanShareUcoWrapper (JavaPeerProxyData proxy, UcoMethodData uco)
	{
		return IsUcoWrapperReuseCandidate (proxy, uco) && IsCallbackOwnedByProxy (proxy, uco);
	}

	static bool CanReuseUcoWrapper (JavaPeerProxyData proxy, UcoMethodData uco)
	{
		return IsUcoWrapperReuseCandidate (proxy, uco) && !IsCallbackOwnedByProxy (proxy, uco);
	}

	static bool IsUcoWrapperReuseCandidate (JavaPeerProxyData proxy, UcoMethodData uco)
	{
		return !uco.UsesExportMethodDispatch &&
			!proxy.IsGenericDefinition &&
			!uco.CallbackType.ManagedTypeName.Contains ('`');
	}

	static bool IsCallbackOwnedByProxy (JavaPeerProxyData proxy, UcoMethodData uco)
	{
		return string.Equals (uco.CallbackType.ManagedTypeName, proxy.TargetType.ManagedTypeName, StringComparison.Ordinal) &&
			string.Equals (uco.CallbackType.AssemblyName, proxy.TargetType.AssemblyName, StringComparison.Ordinal);
	}

	static UcoWrapperReuseKey CreateUcoWrapperReuseKey (UcoMethodData uco)
	{
		return new UcoWrapperReuseKey (
			uco.CallbackType.ManagedTypeName,
			uco.CallbackType.AssemblyName,
			uco.CallbackMethodName,
			uco.JniSignature,
			uco.CallbackOwnsBoundary,
			uco.CallbackReturnTypeName,
			uco.CallbackParameterTypeNames is null ? null : string.Join (",", uco.CallbackParameterTypeNames));
	}

	readonly record struct UcoWrapperReuseKey (
		string CallbackTypeName,
		string CallbackAssemblyName,
		string CallbackMethodName,
		string JniSignature,
		bool CallbackOwnsBoundary,
		string? CallbackReturnTypeName,
		string? CallbackParameterTypes);

	static TypeMapAttributeData BuildEntry (JavaPeerInfo peer, JavaPeerProxyData? proxy,
		string outputAssemblyName, string jniName)
	{
		string proxyRef;
		if (proxy != null) {
			proxyRef = AssemblyQualify ($"{proxy.Namespace}.{proxy.TypeName}", outputAssemblyName);
		} else {
			proxyRef = AssemblyQualify (peer.ManagedTypeName, peer.AssemblyName);
		}

		bool isUnconditional = IsUnconditionalEntry (peer);
		string? targetRef = null;
		if (!isUnconditional) {
			targetRef = AssemblyQualify (peer.ManagedTypeName, peer.AssemblyName);
		}

		return new TypeMapAttributeData {
			MapKey = jniName,
			ProxyTypeReference = proxyRef,
			TargetTypeReference = targetRef,
		};
	}

	static string AssemblyQualify (string typeName, string assemblyName)
		=> $"{typeName}, {assemblyName}";

}
