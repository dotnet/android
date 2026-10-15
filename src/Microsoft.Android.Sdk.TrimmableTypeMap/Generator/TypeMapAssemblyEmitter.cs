using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

using TrackedInstructionEncoder = Microsoft.Android.Sdk.TrimmableTypeMap.PEAssemblyBuilder.TrackedInstructionEncoder;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Emits a per-assembly TypeMap PE assembly from a <see cref="TypeMapAssemblyData"/>.
/// This is a mechanical translation — all decision logic lives in <see cref="ModelBuilder"/>.
/// </summary>
/// <remarks>
/// <para>The generated assembly looks like this (pseudo-C#):</para>
/// <code>
/// // Assembly-level TypeMap attributes — one per Java peer type.
/// // The anchor type T is Java.Lang.Object in merged mode (Release) or
/// // a per-assembly __TypeMapAnchor in per-assembly mode (Debug):
/// [assembly: TypeMap&lt;T&gt;("android/app/Activity", typeof(Activity_Proxy))]                              // unconditional (ACW)
/// [assembly: TypeMap&lt;T&gt;("android/widget/TextView", typeof(TextView_Proxy), typeof(TextView))]          // trimmable (MCW)
/// [assembly: TypeMapAssociation&lt;T&gt;(typeof(MyTextView), typeof(Android_Widget_TextView_Proxy))]          // managed → proxy
///
/// // One proxy type per Java peer that needs activation or UCO wrappers:
/// public sealed class Activity_Proxy : JavaPeerProxy&lt;Activity&gt;, IAndroidCallableWrapper   // IAndroidCallableWrapper for ACWs only
/// {
///     public Activity_Proxy() : base("android/app/Activity", null) { }
///
///     // Creates the managed peer when Java calls into .NET
///     public override IJavaPeerable CreateInstance(IntPtr handle, JniHandleOwnership ownership)
///         =&gt; new Activity(handle, ownership);                        // leaf ctor
///         // or: (Activity)RuntimeHelpers.GetUninitializedObject(typeof(Activity));
///         //     obj.BaseCtor(handle, ownership);                     // inherited ctor
///         // or: new IOnClickListenerInvoker(handle, ownership);      // interface invoker
///         // or: null;                                                // no activation
///         // or: throw new NotSupportedException(...);                // open generic
///
///     // JniName / TargetType are supplied by the base JavaPeerProxy constructor.
///
///     // UCO wrappers — [UnmanagedCallersOnly] entry points for JNI native methods (ACWs only):
///     public static void n_OnCreate_uco_0(IntPtr jnienv, IntPtr self, IntPtr p0)
///     {
///         Activity.n_OnCreate(jnienv, self, p0); // callback already owns its boundary
///         // For an unrecognized legacy callback instead:
///         // JniMarshal.SafeInvokeAction(jnienv, self, p0, &amp;Activity.n_OnCreate);
///     }
///
///     [UnmanagedCallersOnly]
///     public static void nctor_0_uco(IntPtr jnienv, IntPtr self)
///         =&gt; new Activity(self, JniHandleOwnership.DoNotTransfer);
///         // or: var obj = (Activity)RuntimeHelpers.GetUninitializedObject(typeof(Activity));
///         //     obj.BaseCtor(self, JniHandleOwnership.DoNotTransfer);
///
///     // Registers JNI native methods (ACWs only):
///     public void RegisterNatives(JniType jniType)
///     {
///         JniNativeMethod* methods = stackalloc JniNativeMethod[2];
///         methods[0] = new JniNativeMethod(&amp;__utf8_0, &amp;__utf8_1, &amp;n_OnCreate_uco_0);
///         methods[1] = new JniNativeMethod(&amp;__utf8_2, &amp;__utf8_3, &amp;nctor_0_uco);
///         JniEnvironment.Types.RegisterNatives(jniType.PeerReference, new ReadOnlySpan&lt;JniNativeMethod&gt;(methods, 2));
///     }
/// }
///
/// // Emitted so the proxy assembly can access internal n_* callbacks in the target assembly:
/// [assembly: IgnoresAccessChecksTo("Mono.Android")]
/// </code>
/// </remarks>
sealed class TypeMapAssemblyEmitter
{
	readonly Version _systemRuntimeVersion;

	readonly PEAssemblyBuilder _pe;

	AssemblyReferenceHandle _javaInteropRef;

	TypeReferenceHandle _javaPeerProxyRef;
	TypeReferenceHandle _iJavaPeerableRef;
	TypeReferenceHandle _jniHandleOwnershipRef;
	TypeReferenceHandle _jniObjectReferenceRef;
	TypeReferenceHandle _jniObjectReferenceTypeRef;
	TypeReferenceHandle _jniObjectReferenceOptionsRef;
	TypeReferenceHandle _iAndroidCallableWrapperRef;
	TypeReferenceHandle _jniEnvRef;
	TypeReferenceHandle _javaLangObjectRef;
	TypeReferenceHandle _systemTypeRef;
	TypeReferenceHandle _systemArrayRef;
	TypeReferenceHandle _runtimeTypeHandleRef;
	TypeReferenceHandle _jniTypeRef;
	TypeReferenceHandle _notSupportedExceptionRef;
	TypeReferenceHandle _runtimeHelpersRef;
	TypeReferenceHandle _javaPeerAliasesAttrRef;
	MemberReferenceHandle _javaPeerAliasesAttrCtorRef;

	MemberReferenceHandle _getTypeFromHandleRef;
	MemberReferenceHandle _getUninitializedObjectRef;
	MemberReferenceHandle _notSupportedExceptionCtorRef;
	MemberReferenceHandle _jniObjectReferenceCtorRef;
	MemberReferenceHandle _jniEnvDeleteRefRef;
	MemberReferenceHandle _jniEnvToJniObjectReferenceOptionsRef;
	MemberReferenceHandle _jniEnvGetStringRef;
	MemberReferenceHandle _jniEnvGetArrayRef;
	MemberReferenceHandle _javaLangObjectGetObjectRef;
	MemberReferenceHandle _shouldSkipActivationRef;
	MemberReferenceHandle _getActivationPeerRef;
	MemberReferenceHandle _setActivationPeerReferenceRef;
	MemberReferenceHandle _markActivationPeerReplaceableRef;
	MemberReferenceHandle _ucoAttrCtorRef;
	BlobHandle _ucoAttrBlobHandle;
	MemberReferenceHandle _typeMapAttrCtorRef2Arg;
	MemberReferenceHandle _typeMapAttrCtorRef3Arg;
	MemberReferenceHandle _typeMapAssociationAttrCtorRef;
	TypeReferenceHandle _typeMapAssociationAttrOpenRef;

	// RegisterNatives with JniNativeMethod
	TypeReferenceHandle _jniNativeMethodRef;
	TypeReferenceHandle _jniEnvironmentRef;
	TypeReferenceHandle _jniEnvironmentTypesRef;
	TypeReferenceHandle _jniTransitionRef;
	TypeReferenceHandle _jniRuntimeRef;
	TypeReferenceHandle _exceptionRef;

	MemberReferenceHandle _beginMarshalMethodRef;
	MemberReferenceHandle _endMarshalMethodRef;
	MemberReferenceHandle _onUserUnhandledExceptionRef;
	TypeReferenceHandle _readOnlySpanOpenRef;
	TypeSpecificationHandle _readOnlySpanOfJniNativeMethodSpec;
	MemberReferenceHandle _jniNativeMethodCtorRef;
	MemberReferenceHandle _jniTypePeerReferenceRef;
	MemberReferenceHandle _jniEnvTypesRegisterNativesRef;
	MemberReferenceHandle _readOnlySpanOfJniNativeMethodCtorRef;

	// These handles belong to this emitter's readonly PE metadata builder and must not be shared
	// across emitter instances.
	BlobHandle _activationCtorSignature;
	BlobHandle _createInstanceSignature;
	MemberReferenceHandle _dynamicallyAccessedMembersAttrCtorRef;

	EntityHandle _anchorTypeHandle;

	ExportMethodDispatchEmitter? _exportMethodDispatchEmitter;

	// Cached open TypeMapAttribute`1 ref shared across closed TypeSpecs.
	TypeReferenceHandle _typeMapAttrOpenRef;

	readonly Dictionary<string, MemberReferenceHandle> _callbackMemberRefs = new (StringComparer.Ordinal);

	/// <summary>
	/// Creates a new emitter.
	/// </summary>
	/// <param name="systemRuntimeVersion">
	/// Version for System.Runtime assembly references.
	/// Will be derived from $(DotNetTargetVersion) MSBuild property in the build task.
	/// </param>
	public TypeMapAssemblyEmitter (Version systemRuntimeVersion)
	{
		_systemRuntimeVersion = systemRuntimeVersion ?? throw new ArgumentNullException (nameof (systemRuntimeVersion));
		_pe = new PEAssemblyBuilder (_systemRuntimeVersion);
	}

	/// <summary>
	/// Emits a PE assembly from the given model and writes it to <paramref name="stream"/>.
	/// </summary>
	/// <param name="useSharedTypemapUniverse">
	/// When true, uses <c>Java.Lang.Object</c> as the shared anchor type so all assemblies
	/// share a single typemap universe. When false, emits a per-assembly <c>__TypeMapAnchor</c>.
	/// </param>
	public void Emit (TypeMapAssemblyData model, Stream stream, bool useSharedTypemapUniverse = false)
		=> Emit (model, stream, useSharedTypemapUniverse, contentFingerprint: null);

	/// <param name="contentFingerprint">
	/// Pre-computed content fingerprint seeding the deterministic MVID. When <see langword="null"/>
	/// it is computed here; callers that already walked the model should pass it in to avoid a
	/// second walk.
	/// </param>
	internal void Emit (TypeMapAssemblyData model, Stream stream, bool useSharedTypemapUniverse, byte []? contentFingerprint)
	{
		ArgumentNullException.ThrowIfNull (model);
		ArgumentNullException.ThrowIfNull (stream);

		EmitCore (model, useSharedTypemapUniverse, contentFingerprint);
		_pe.WritePE (stream);
	}

	/// <summary>
	/// Emits a PE assembly from the given model and returns a read-only stream over the serialised
	/// image, avoiding the copy into a second buffer that <see cref="Emit(TypeMapAssemblyData, Stream, bool, byte[])"/>
	/// performs.
	/// </summary>
	internal Stream EmitToStream (TypeMapAssemblyData model, bool useSharedTypemapUniverse, byte []? contentFingerprint)
	{
		ArgumentNullException.ThrowIfNull (model);

		EmitCore (model, useSharedTypemapUniverse, contentFingerprint);
		return _pe.CreatePEStream ();
	}

	void EmitCore (TypeMapAssemblyData model, bool useSharedTypemapUniverse, byte []? contentFingerprint)
	{
		contentFingerprint ??= MetadataHelper
			.ComputeFingerprints (model, _systemRuntimeVersion, useSharedTypemapUniverse, includeIncremental: false)
			.Content;
		_pe.EmitPreamble (model.AssemblyName, model.ModuleName, contentFingerprint);

		_javaInteropRef = _pe.AddAssemblyRef ("Java.Interop", new Version (0, 0, 0, 0));

		EmitTypeReferences ();
		if (useSharedTypemapUniverse) {
			// Use Java.Lang.Object as the shared anchor so all assemblies share a single
			// typemap universe that can be merged at startup.
			_anchorTypeHandle = _pe.Metadata.AddTypeReference (_pe.MonoAndroidRef,
				_pe.Metadata.GetOrAddString ("Java.Lang"),
				_pe.Metadata.GetOrAddString ("Object"));
		} else {
			EmitAnchorType ();
		}
		EmitMemberReferences ();

		var validRegistrations = EnumerateValidNativeRegistrations (model.ProxyTypes);
		_pe.PrepareUtf8Fields (
			validRegistrations.Select (registration => registration.JniSignature),
			validRegistrations.Select (registration => registration.JniMethodName));

		// Track wrapper targets → handles for RegisterNatives.
		var wrapperHandles = new Dictionary<UcoWrapperTargetData, EntityHandle> ();

		foreach (var proxy in OrderProxiesForWrapperTargets (model.ProxyTypes)) {
			EmitProxyType (proxy, wrapperHandles);
		}

		foreach (var holder in model.AliasHolders) {
			EmitAliasHolderType (holder);
		}

		foreach (var entry in model.Entries) {
			EmitTypeMapAttribute (entry);
		}

		foreach (var assoc in model.Associations) {
			EmitTypeMapAssociationAttribute (assoc);
		}

		_pe.EmitIgnoresAccessChecksToAttribute (model.IgnoresAccessChecksTo);
	}

	static List<NativeRegistrationData> EnumerateValidNativeRegistrations (IReadOnlyList<JavaPeerProxyData> proxies)
	{
		var wrapperTargets = new HashSet<UcoWrapperTargetData> ();
		foreach (var proxy in proxies) {
			foreach (var method in proxy.UcoMethods) {
				wrapperTargets.Add (UcoWrapperTargetData.From (proxy, method.WrapperName));
			}
			foreach (var constructor in proxy.UcoConstructors) {
				wrapperTargets.Add (UcoWrapperTargetData.From (proxy, constructor.WrapperName));
			}
		}

		var registrations = new List<NativeRegistrationData> ();
		foreach (var proxy in proxies) {
			if (!proxy.IsAcw) {
				continue;
			}
			foreach (var registration in proxy.NativeRegistrations) {
				if (registration.DirectCallback is not null || wrapperTargets.Contains (registration.WrapperTarget)) {
					registrations.Add (registration);
				}
			}
		}
		return registrations;
	}

	static List<JavaPeerProxyData> OrderProxiesForWrapperTargets (IReadOnlyList<JavaPeerProxyData> proxies)
	{
		var proxyByType = new Dictionary<(string Namespace, string TypeName), JavaPeerProxyData> ();
		foreach (var proxy in proxies) {
			proxyByType [(proxy.Namespace, proxy.TypeName)] = proxy;
		}

		var ordered = new List<JavaPeerProxyData> (proxies.Count);
		var states = new Dictionary<JavaPeerProxyData, int> ();

		foreach (var proxy in proxies) {
			Visit (proxy);
		}

		return ordered;

		void Visit (JavaPeerProxyData proxy)
		{
			if (states.TryGetValue (proxy, out int state)) {
				if (state == 2) {
					return;
				}

				// A cycle would indicate invalid wrapper-target data. Avoid recursing
				// forever and keep the original relative order for the cyclic edge.
				return;
			}

			states [proxy] = 1;

			foreach (var registration in proxy.NativeRegistrations) {
				var target = registration.WrapperTarget;
				if (target.TypeNamespace == proxy.Namespace && target.TypeName == proxy.TypeName) {
					continue;
				}

				if (proxyByType.TryGetValue ((target.TypeNamespace, target.TypeName), out var targetProxy)) {
					Visit (targetProxy);
				}
			}

			states [proxy] = 2;
			ordered.Add (proxy);
		}
	}

	void EmitTypeReferences ()
	{
		var metadata = _pe.Metadata;
		_javaPeerProxyRef = metadata.AddTypeReference (_pe.MonoAndroidRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JavaPeerProxy"));
		_iJavaPeerableRef = metadata.AddTypeReference (_javaInteropRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("IJavaPeerable"));
		_jniHandleOwnershipRef = metadata.AddTypeReference (_pe.MonoAndroidRef,
			metadata.GetOrAddString ("Android.Runtime"), metadata.GetOrAddString ("JniHandleOwnership"));
		_jniEnvRef = metadata.AddTypeReference (_pe.MonoAndroidRef,
			metadata.GetOrAddString ("Android.Runtime"), metadata.GetOrAddString ("JNIEnv"));
		_javaLangObjectRef = metadata.AddTypeReference (_pe.MonoAndroidRef,
			metadata.GetOrAddString ("Java.Lang"), metadata.GetOrAddString ("Object"));
		_jniObjectReferenceRef = metadata.AddTypeReference (_javaInteropRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JniObjectReference"));
		_jniObjectReferenceTypeRef = metadata.AddTypeReference (_javaInteropRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JniObjectReferenceType"));
		_jniObjectReferenceOptionsRef = metadata.AddTypeReference (_javaInteropRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JniObjectReferenceOptions"));
		_iAndroidCallableWrapperRef = metadata.AddTypeReference (_pe.MonoAndroidRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("IAndroidCallableWrapper"));
		_systemTypeRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
			metadata.GetOrAddString ("System"), metadata.GetOrAddString ("Type"));
		_systemArrayRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
			metadata.GetOrAddString ("System"), metadata.GetOrAddString ("Array"));
		_runtimeTypeHandleRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
			metadata.GetOrAddString ("System"), metadata.GetOrAddString ("RuntimeTypeHandle"));
		_jniTypeRef = metadata.AddTypeReference (_javaInteropRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JniType"));
		_notSupportedExceptionRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
			metadata.GetOrAddString ("System"), metadata.GetOrAddString ("NotSupportedException"));
		_runtimeHelpersRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
			metadata.GetOrAddString ("System.Runtime.CompilerServices"), metadata.GetOrAddString ("RuntimeHelpers"));
		_javaPeerAliasesAttrRef = metadata.AddTypeReference (_pe.MonoAndroidRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JavaPeerAliasesAttribute"));

		_jniNativeMethodRef = metadata.AddTypeReference (_javaInteropRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JniNativeMethod"));
		_jniEnvironmentRef = metadata.AddTypeReference (_javaInteropRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JniEnvironment"));
		_jniEnvironmentTypesRef = metadata.AddTypeReference (_jniEnvironmentRef,
			default, metadata.GetOrAddString ("Types"));
		_jniTransitionRef = metadata.AddTypeReference (_javaInteropRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JniTransition"));
		_jniRuntimeRef = metadata.AddTypeReference (_javaInteropRef,
			metadata.GetOrAddString ("Java.Interop"), metadata.GetOrAddString ("JniRuntime"));
		_exceptionRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
			metadata.GetOrAddString ("System"), metadata.GetOrAddString ("Exception"));

		// ReadOnlySpan<JniNativeMethod> — TypeSpec for generic instantiation
		_readOnlySpanOpenRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
			metadata.GetOrAddString ("System"), metadata.GetOrAddString ("ReadOnlySpan`1"));
		_readOnlySpanOfJniNativeMethodSpec = MakeGenericTypeSpec_ValueType (_readOnlySpanOpenRef, _jniNativeMethodRef);
	}

	/// <summary>
	/// Emits an internal <c>__TypeMapAnchor</c> class used as the group type parameter
	/// for <c>TypeMap&lt;T&gt;</c> and <c>TypeMapAssociation&lt;T&gt;</c>. Each per-assembly
	/// typemap DLL gets its own anchor, creating an isolated typemap universe.
	/// </summary>
	void EmitAnchorType ()
	{
		var metadata = _pe.Metadata;
		var objectRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
			metadata.GetOrAddString ("System"), metadata.GetOrAddString ("Object"));

		_anchorTypeHandle = metadata.AddTypeDefinition (
			TypeAttributes.NotPublic | TypeAttributes.Sealed | TypeAttributes.Class,
			default,
			metadata.GetOrAddString ("__TypeMapAnchor"),
			objectRef,
			MetadataTokens.FieldDefinitionHandle (metadata.GetRowCount (TableIndex.Field) + 1),
			MetadataTokens.MethodDefinitionHandle (metadata.GetRowCount (TableIndex.MethodDef) + 1));
	}

	void EmitMemberReferences ()
	{
		_getTypeFromHandleRef = _pe.AddMemberRef (_systemTypeRef, "GetTypeFromHandle",
			sig => sig.MethodSignature ().Parameters (1,
				rt => rt.Type ().Type (_systemTypeRef, false),
				p => p.AddParameter ().Type ().Type (_runtimeTypeHandleRef, true)));

		_getUninitializedObjectRef = _pe.AddMemberRef (_runtimeHelpersRef, "GetUninitializedObject",
			sig => sig.MethodSignature ().Parameters (1,
				rt => rt.Type ().Object (),
				p => p.AddParameter ().Type ().Type (_systemTypeRef, false)));

		_notSupportedExceptionCtorRef = _pe.AddMemberRef (_notSupportedExceptionRef, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (1,
				rt => rt.Void (),
				p => p.AddParameter ().Type ().String ()));

		// JniObjectReference..ctor(IntPtr handle, JniObjectReferenceType type)
		// Note: The C# constructor has a default parameter (type = Invalid), but in IL there is only
		// the 2-parameter overload. We must emit both parameters explicitly.
		_jniObjectReferenceCtorRef = _pe.AddMemberRef (_jniObjectReferenceRef, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (2,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().IntPtr ();
					p.AddParameter ().Type ().Type (_jniObjectReferenceTypeRef, true);
				}));

		// JNIEnv.DeleteRef(IntPtr, JniHandleOwnership) — static, internal
		// Used by JI-style activation to clean up the original handle after constructing the peer.
		// Matches the legacy TypeManager.CreateProxy behavior.
		_jniEnvDeleteRefRef = _pe.AddMemberRef (_jniEnvRef, "DeleteRef",
			sig => sig.MethodSignature ().Parameters (2,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().IntPtr ();
					p.AddParameter ().Type ().Type (_jniHandleOwnershipRef, true);
				}));

		// JNIEnv.ToJniObjectReferenceOptions(JniHandleOwnership) — static, internal
		// Maps the activation ctor's ownership argument onto the JniObjectReferenceOptions
		// a Java.Interop-style ctor takes. Kept in Mono.Android so the mapping is plain C#.
		_jniEnvToJniObjectReferenceOptionsRef = _pe.AddMemberRef (_jniEnvRef, "ToJniObjectReferenceOptions",
			sig => sig.MethodSignature ().Parameters (1,
				rt => rt.Type ().Type (_jniObjectReferenceOptionsRef, true),
				p => {
					p.AddParameter ().Type ().Type (_jniHandleOwnershipRef, true);
				}));

		_jniEnvGetStringRef = _pe.AddMemberRef (_jniEnvRef, "GetString",
			sig => sig.MethodSignature ().Parameters (2,
				rt => rt.Type ().String (),
				p => {
					p.AddParameter ().Type ().IntPtr ();
					p.AddParameter ().Type ().Type (_jniHandleOwnershipRef, true);
				}));

		_jniEnvGetArrayRef = _pe.AddMemberRef (_jniEnvRef, "GetArray",
			sig => sig.MethodSignature ().Parameters (3,
				rt => rt.Type ().Type (_systemArrayRef, false),
				p => {
					p.AddParameter ().Type ().IntPtr ();
					p.AddParameter ().Type ().Type (_jniHandleOwnershipRef, true);
					p.AddParameter ().Type ().Type (_systemTypeRef, false);
				}));

		_javaLangObjectGetObjectRef = _pe.AddMemberRef (_javaLangObjectRef, "GetObject",
			sig => sig.MethodSignature ().Parameters (3,
				rt => rt.Type ().Type (_iJavaPeerableRef, false),
				p => {
					p.AddParameter ().Type ().IntPtr ();
					p.AddParameter ().Type ().Type (_jniHandleOwnershipRef, true);
					p.AddParameter ().Type ().Type (_systemTypeRef, false);
				}));

		// JavaPeerProxy.ShouldSkipActivation(IntPtr) -> bool (static method)
		_shouldSkipActivationRef = _pe.AddMemberRef (_javaPeerProxyRef, "ShouldSkipActivation",
			sig => sig.MethodSignature ().Parameters (1,
				rt => rt.Type ().Boolean (),
				p => { p.AddParameter ().Type ().IntPtr (); }));

		_getActivationPeerRef = _pe.AddMemberRef (_javaPeerProxyRef, "GetActivationPeer",
			sig => sig.MethodSignature ().Parameters (1,
				rt => rt.Type ().Type (_iJavaPeerableRef, false),
				p => { p.AddParameter ().Type ().IntPtr (); }));

		_setActivationPeerReferenceRef = _pe.AddMemberRef (_javaPeerProxyRef, "SetActivationPeerReference",
			sig => sig.MethodSignature ().Parameters (2,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().Type (_iJavaPeerableRef, false);
					p.AddParameter ().Type ().IntPtr ();
				}));

		_markActivationPeerReplaceableRef = _pe.AddMemberRef (_javaPeerProxyRef, "MarkActivationPeerReplaceable",
			sig => sig.MethodSignature ().Parameters (1,
				rt => rt.Void (),
				p => p.AddParameter ().Type ().IntPtr ()));

		// JniNativeMethod..ctor(byte*, byte*, IntPtr)
		_jniNativeMethodCtorRef = _pe.AddMemberRef (_jniNativeMethodRef, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (3,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().Pointer ().Byte ();
					p.AddParameter ().Type ().Pointer ().Byte ();
					p.AddParameter ().Type ().IntPtr ();
				}));

		// JniType.get_PeerReference() -> JniObjectReference
		_jniTypePeerReferenceRef = _pe.AddMemberRef (_jniTypeRef, "get_PeerReference",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (0,
				rt => rt.Type ().Type (_jniObjectReferenceRef, true),
				p => { }));

		// JniEnvironment.Types.RegisterNatives(JniObjectReference, ReadOnlySpan<JniNativeMethod>)
		_jniEnvTypesRegisterNativesRef = _pe.AddMemberRef (_jniEnvironmentTypesRef, "RegisterNatives",
			sig => sig.MethodSignature ().Parameters (2,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().Type (_jniObjectReferenceRef, true);
					// ReadOnlySpan<JniNativeMethod> — must encode as GENERICINST manually
					EncodeReadOnlySpanOfJniNativeMethod (p.AddParameter ().Type ());
				}));

		// ReadOnlySpan<JniNativeMethod>..ctor(void*, int)
		_readOnlySpanOfJniNativeMethodCtorRef = _pe.AddMemberRef (_readOnlySpanOfJniNativeMethodSpec, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (2,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().VoidPointer ();
					p.AddParameter ().Type ().Int32 ();
				}));

		var ucoAttrTypeRef = _pe.Metadata.AddTypeReference (_pe.SystemRuntimeInteropServicesRef,
			_pe.Metadata.GetOrAddString ("System.Runtime.InteropServices"),
			_pe.Metadata.GetOrAddString ("UnmanagedCallersOnlyAttribute"));
		_ucoAttrCtorRef = _pe.AddMemberRef (ucoAttrTypeRef, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (0, rt => rt.Void (), p => { }));

		// Legacy marshal-method UCO wrappers use the default unmanaged calling convention.
		_ucoAttrBlobHandle = _pe.BuildAttributeBlob (b => { });

		// JniEnvironment.BeginMarshalMethod(nint jnienv, out JniTransition, out JniRuntime?) -> bool
		_beginMarshalMethodRef = _pe.AddMemberRef (_jniEnvironmentRef, "BeginMarshalMethod",
			sig => sig.MethodSignature ().Parameters (3,
				rt => rt.Type ().Boolean (),
				p => {
					p.AddParameter ().Type ().IntPtr ();
					p.AddParameter ().Type (isByRef: true).Type (_jniTransitionRef, true);
					p.AddParameter ().Type (isByRef: true).Type (_jniRuntimeRef, false);
				}));

		// JniEnvironment.EndMarshalMethod(ref JniTransition) -> void
		_endMarshalMethodRef = _pe.AddMemberRef (_jniEnvironmentRef, "EndMarshalMethod",
			sig => sig.MethodSignature ().Parameters (1,
				rt => rt.Void (),
				p => p.AddParameter ().Type (isByRef: true).Type (_jniTransitionRef, true)));

		// JniRuntime.OnUserUnhandledException(ref JniTransition, Exception) -> void
		_onUserUnhandledExceptionRef = _pe.AddMemberRef (_jniRuntimeRef, "OnUserUnhandledException",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (2,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type (isByRef: true).Type (_jniTransitionRef, true);
					p.AddParameter ().Type ().Type (_exceptionRef, false);
				}));

		EmitTypeMapAttributeCtorRef ();
		EmitTypeMapAssociationAttributeCtorRef ();
		EmitJavaPeerAliasesAttributeCtorRef ();
	}

	void EmitTypeMapAttributeCtorRef ()
	{
		var metadata = _pe.Metadata;
		_typeMapAttrOpenRef = metadata.AddTypeReference (_pe.SystemRuntimeInteropServicesRef,
			metadata.GetOrAddString ("System.Runtime.InteropServices"),
			metadata.GetOrAddString ("TypeMapAttribute`1"));

		// 2-arg: TypeMap(string jniName, Type proxyType) — unconditional.
		_typeMapAttrCtorRef2Arg = AddTypeMapAttr2ArgCtorRef ();

		// 3-arg: TypeMap(string jniName, Type proxyType, Type targetType) — trimmable.
		_typeMapAttrCtorRef3Arg = AddTypeMapAttr3ArgCtorRef ();
	}

	MemberReferenceHandle AddTypeMapAttr2ArgCtorRef ()
	{
		var closedAttrTypeSpec = _pe.MakeGenericTypeSpec (_typeMapAttrOpenRef, _anchorTypeHandle);
		return _pe.AddMemberRef (closedAttrTypeSpec, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (2,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().String ();
					p.AddParameter ().Type ().Type (_systemTypeRef, false);
				}));
	}

	MemberReferenceHandle AddTypeMapAttr3ArgCtorRef ()
	{
		var closedAttrTypeSpec = _pe.MakeGenericTypeSpec (_typeMapAttrOpenRef, _anchorTypeHandle);
		return _pe.AddMemberRef (closedAttrTypeSpec, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (3,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().String ();
					p.AddParameter ().Type ().Type (_systemTypeRef, false);
					p.AddParameter ().Type ().Type (_systemTypeRef, false);
				}));
	}

	void EmitTypeMapAssociationAttributeCtorRef ()
	{
		var metadata = _pe.Metadata;
		_typeMapAssociationAttrOpenRef = metadata.AddTypeReference (_pe.SystemRuntimeInteropServicesRef,
			metadata.GetOrAddString ("System.Runtime.InteropServices"),
			metadata.GetOrAddString ("TypeMapAssociationAttribute`1"));
		var closedAttrTypeSpec = _pe.MakeGenericTypeSpec (_typeMapAssociationAttrOpenRef, _anchorTypeHandle);

		_typeMapAssociationAttrCtorRef = _pe.AddMemberRef (closedAttrTypeSpec, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (2,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().Type (_systemTypeRef, false);
					p.AddParameter ().Type ().Type (_systemTypeRef, false);
				}));
	}

	ExportMethodDispatchEmitterContext CreateExportMethodDispatchEmitterContext ()
	{
		return ExportMethodDispatchEmitterContext.Create (
			_pe,
			_iJavaPeerableRef,
			_jniHandleOwnershipRef,
			_jniEnvRef,
			_systemTypeRef,
			_getTypeFromHandleRef,
			_ucoAttrCtorRef,
			_ucoAttrBlobHandle,
			_jniTransitionRef,
			_jniRuntimeRef,
			_exceptionRef,
			_beginMarshalMethodRef,
			_endMarshalMethodRef,
			_onUserUnhandledExceptionRef
		);
	}

	ExportMethodDispatchEmitter GetExportMethodDispatchEmitter ()
	{
		// [Export] is a niche feature; create the emitter lazily so we only pay
		// for it in assemblies that actually contain export-attributed methods.
		_exportMethodDispatchEmitter ??= new ExportMethodDispatchEmitter (_pe, CreateExportMethodDispatchEmitterContext ());
		return _exportMethodDispatchEmitter;
	}

	void EmitProxyType (JavaPeerProxyData proxy, Dictionary<UcoWrapperTargetData, EntityHandle> wrapperHandles)
	{
		var metadata = _pe.Metadata;
		var targetTypeRef = _pe.ResolveTypeRef (proxy.TargetType);

		// Every proxy derives from the `JavaPeerProxy` abstract base, which takes `targetType`
		// as a ctor parameter. This keeps TargetType correct for every shape: concrete peers,
		// open generic definitions (whose T isn't available via the TypeMapLazyDictionary loader),
		// and interfaces (which have no constructors). Peers are activated from their generated
		// CreateInstance / InvokerType; only closed instantiations of open generic definitions are
		// activated by reflection (see EmitCodeForGenericType).
		var baseCtorRef = _pe.AddMemberRef (_javaPeerProxyRef, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (3,
				rt => rt.Void (),
				p => {
					p.AddParameter ().Type ().String ();
					p.AddParameter ().Type ().Type (_systemTypeRef, false);
					p.AddParameter ().Type ().Boolean ();
				}));

		var typeDefHandle = metadata.AddTypeDefinition (
			TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class,
			metadata.GetOrAddString (proxy.Namespace),
			metadata.GetOrAddString (proxy.TypeName),
			_javaPeerProxyRef,
			MetadataTokens.FieldDefinitionHandle (metadata.GetRowCount (TableIndex.Field) + 1),
			MetadataTokens.MethodDefinitionHandle (metadata.GetRowCount (TableIndex.MethodDef) + 1));

		if (proxy.IsAcw) {
			metadata.AddInterfaceImplementation (typeDefHandle, _iAndroidCallableWrapperRef);
		}

		// .ctor — pass the resolved JNI name and the target type to the base proxy constructor.
		var selfAttrCtorDef = _pe.EmitBody (".ctor",
			MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (0, rt => rt.Void (), p => { }),
			encoder => {
				encoder.OpCode (ILOpCode.Ldarg_0);
				encoder.LoadString (metadata.GetOrAddUserString (proxy.JniName));
				encoder.LoadToken (targetTypeRef);
				encoder.Call (_getTypeFromHandleRef, parameterCount: 1, returnsValue: true);
				encoder.LoadConstantI4 (proxy.CanResolveFromSealedTargetType ? 1 : 0);
				encoder.Call (baseCtorRef, parameterCount: 3, isInstance: true);
				encoder.Return ();
			});

		// Self-apply: the proxy type is its own [JavaPeerProxy] attribute.
		// This enables type.GetCustomAttribute<JavaPeerProxy>() to instantiate the proxy
		// at runtime for AOT-safe type resolution.
		var selfAttrBlob = _pe.BuildAttributeBlob (b => { });
		metadata.AddCustomAttribute (typeDefHandle, selfAttrCtorDef, selfAttrBlob);

		// CreateInstance
		EmitCreateInstance (proxy);

		// UCO wrappers
		foreach (var uco in proxy.UcoMethods) {
			var handle = uco.UsesExportMethodDispatch
				? GetExportMethodDispatchEmitter ().EmitUcoMethod (uco)
				: EmitUcoMethod (uco, proxy);
			wrapperHandles [UcoWrapperTargetData.From (proxy, uco.WrapperName)] = handle;
		}

		foreach (var uco in proxy.UcoConstructors) {
			var handle = EmitUcoConstructor (uco, proxy);
			wrapperHandles [UcoWrapperTargetData.From (proxy, uco.WrapperName)] = handle;
		}

		// Callbacks which are already [UnmanagedCallersOnly] in their own assembly have no wrapper:
		// RegisterNatives ldftn's them directly. Emitting a forwarder would be illegal, because a
		// UCO method cannot be called from managed code.
		foreach (var reg in proxy.NativeRegistrations) {
			if (reg.DirectCallback is not null) {
				wrapperHandles [reg.WrapperTarget] = CreateCallbackMemberRef (reg.DirectCallback);
			}
		}

		// RegisterNatives
		if (proxy.IsAcw) {
			EmitRegisterNatives (proxy, wrapperHandles);
		}
	}

	void EmitAliasHolderType (AliasHolderData holder)
	{
		var metadata = _pe.Metadata;

		// Alias holders are plain classes (NOT JavaPeerProxy subclasses).
		// GetCustomAttribute<JavaPeerProxy>() returns null for these — the fast path
		// stays clean. Aliases are discovered via [JavaPeerAliases] attribute only when needed.
		var objectRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
			metadata.GetOrAddString ("System"), metadata.GetOrAddString ("Object"));

		var typeDefHandle = metadata.AddTypeDefinition (
			TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class,
			metadata.GetOrAddString (holder.Namespace),
			metadata.GetOrAddString (holder.TypeName),
			objectRef,
			MetadataTokens.FieldDefinitionHandle (metadata.GetRowCount (TableIndex.Field) + 1),
			MetadataTokens.MethodDefinitionHandle (metadata.GetRowCount (TableIndex.MethodDef) + 1));

		// Apply [JavaPeerAliases("key[0]", "key[1]", ...)] to the type
		EmitJavaPeerAliasesAttribute (typeDefHandle, holder.AliasKeys);
	}

	void EmitJavaPeerAliasesAttributeCtorRef ()
	{
		// JavaPeerAliasesAttribute(params string[] aliases) — in Mono.Android, Java.Interop namespace
		_javaPeerAliasesAttrCtorRef = _pe.AddMemberRef (_javaPeerAliasesAttrRef, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (1,
				rt => rt.Void (),
				p => p.AddParameter ().Type ().SZArray ().String ()));
	}

	void EmitJavaPeerAliasesAttribute (TypeDefinitionHandle typeDefHandle, List<string> aliasKeys)
	{
		// Encode the attribute blob: prolog (0x0001), then packed string array, then NumNamed (0x0000).
		// The params string[] is encoded as: element count (uint32), then each string as SerializedString.
		var blobBuilder = new BlobBuilder ();
		blobBuilder.WriteUInt16 (1); // prolog
		blobBuilder.WriteInt32 (aliasKeys.Count); // array length
		foreach (var key in aliasKeys) {
			WriteSerializedString (blobBuilder, key);
		}
		blobBuilder.WriteUInt16 (0); // NumNamed

		_pe.Metadata.AddCustomAttribute (typeDefHandle, _javaPeerAliasesAttrCtorRef, _pe.Metadata.GetOrAddBlob (blobBuilder));
	}

	static void WriteSerializedString (BlobBuilder builder, string value)
	{
		var bytes = System.Text.Encoding.UTF8.GetBytes (value);
		builder.WriteCompressedInteger (bytes.Length);
		builder.WriteBytes (bytes);
	}

	void EmitCreateInstance (JavaPeerProxyData proxy)
	{
		if (!proxy.HasActivation) {
			EmitCreateInstanceNoActivation ();
			return;
		}

		if (proxy.IsGenericDefinition) {
			EmitCodeForGenericType (proxy);
			return;
		}

		if (proxy.InvokerType != null) {
			var invokerType = _pe.ResolveTypeRef (proxy.InvokerType);
			if (proxy.InvokerActivationCtorStyle == ActivationCtorStyle.JavaInterop) {
				EmitCreateInstanceViaJavaInteropNewobj (invokerType);
			} else {
				EmitCreateInstanceViaNewobj (invokerType);
			}
			return;
		}

		// JavaInterop-style activation ctors (ref JniObjectReference, JniObjectReferenceOptions)
		// require parameter conversion from (IntPtr, JniHandleOwnership).
		if (proxy.ActivationCtor?.Style == ActivationCtorStyle.JavaInterop) {
			var targetRef = _pe.ResolveTypeRef (proxy.TargetType);
			var jiCtor = proxy.ActivationCtor ?? throw new InvalidOperationException ("ActivationCtor should not be null");
			if (jiCtor.IsOnLeafType) {
				EmitCreateInstanceViaJavaInteropNewobj (targetRef);
			} else {
				// Legacy GetConstructor() doesn't find inherited ctors —
				// match that behavior by returning null.
				EmitCreateInstanceNoActivation ();
			}
			return;
		}

		// At this point, ActivationCtor is guaranteed non-null (HasActivation && InvokerType == null)
		var activationCtor = proxy.ActivationCtor ?? throw new InvalidOperationException ("ActivationCtor should not be null when HasActivation is true and InvokerType is null");
		var targetTypeRef = _pe.ResolveTypeRef (proxy.TargetType);

		if (activationCtor.IsOnLeafType) {
			EmitCreateInstanceViaNewobj (targetTypeRef);
		} else {
			// Legacy GetConstructor() doesn't find inherited ctors —
			// match that behavior by returning null.
			EmitCreateInstanceNoActivation ();
		}
	}

	void EmitCreateInstanceNoActivation ()
	{
		EmitCreateInstanceBody (encoder => {
			encoder.OpCode (ILOpCode.Ldnull);
			encoder.Return (returnsValue: true);
		});
	}

	void EmitCodeForGenericType (JavaPeerProxyData proxy)
	{
		EmitCreateInstanceBody (encoder => {
			encoder.LoadString (_pe.Metadata.GetOrAddUserString ("Cannot create instance of open generic type."));
			encoder.NewObject (_notSupportedExceptionCtorRef, parameterCount: 1);
			encoder.Throw ();
		});

		// JavaPeerProxy activates closed instantiations of an open generic peer through the leaf type's
		// (IntPtr, JniHandleOwnership) constructor. Returning the definition from an annotated override
		// lets ILLink and ILC keep that constructor for as long as this proxy is kept.
		if (proxy.ActivationCtor is { IsOnLeafType: true, Style: ActivationCtorStyle.XamarinAndroid }) {
			EmitGetGenericTargetTypeDefinition (_pe.ResolveTypeRef (proxy.TargetType));
		}
	}

	void EmitGetGenericTargetTypeDefinition (EntityHandle targetTypeRef)
	{
		_pe.EmitBody ("GetGenericTargetTypeDefinition",
			MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.HideBySig,
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (0,
				rt => rt.Type ().Type (_systemTypeRef, false),
				p => { }),
			encoder => {
				encoder.LoadToken (targetTypeRef);
				encoder.Call (_getTypeFromHandleRef, parameterCount: 1, returnsValue: true);
				encoder.Return (returnsValue: true);
			});

		// The override must match the base method's [return: DynamicallyAccessedMembers] annotation.
		// The return value's Param row (sequence 0) belongs to the method definition emitted just above.
		var returnParameter = _pe.Metadata.AddParameter (ParameterAttributes.None, default, sequenceNumber: 0);
		const int PublicAndNonPublicConstructors = 0x0003 | 0x0004;
		_pe.Metadata.AddCustomAttribute (returnParameter, GetDynamicallyAccessedMembersAttrCtorRef (),
			_pe.BuildAttributeBlob (b => b.WriteInt32 (PublicAndNonPublicConstructors)));
	}

	MemberReferenceHandle GetDynamicallyAccessedMembersAttrCtorRef ()
	{
		if (_dynamicallyAccessedMembersAttrCtorRef.IsNil) {
			var metadata = _pe.Metadata;
			var codeAnalysis = metadata.GetOrAddString ("System.Diagnostics.CodeAnalysis");
			var attrRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
				codeAnalysis, metadata.GetOrAddString ("DynamicallyAccessedMembersAttribute"));
			var memberTypesRef = metadata.AddTypeReference (_pe.SystemRuntimeRef,
				codeAnalysis, metadata.GetOrAddString ("DynamicallyAccessedMemberTypes"));
			_dynamicallyAccessedMembersAttrCtorRef = _pe.AddMemberRef (attrRef, ".ctor",
				sig => sig.MethodSignature (isInstanceMethod: true).Parameters (1,
					rt => rt.Void (),
					p => p.AddParameter ().Type ().Type (memberTypesRef, true)));
		}
		return _dynamicallyAccessedMembersAttrCtorRef;
	}

	void EmitCreateInstanceViaNewobj (EntityHandle typeRef)
	{
		var ctorRef = AddActivationCtorRef (typeRef);
		EmitCreateInstanceBody (encoder => {
			encoder.OpCode (ILOpCode.Ldarg_1);
			encoder.OpCode (ILOpCode.Ldarg_2);
			encoder.NewObject (ctorRef, parameterCount: 2);
			encoder.Return (returnsValue: true);
		});
	}

	/// <summary>
	/// Emits CreateInstance for JavaInterop-style activation (leaf type):
	///   var jniRef = new JniObjectReference(handle);
	///   var options = JNIEnv.ToJniObjectReferenceOptions(ownership);
	///   try { return new TargetType(ref jniRef, options); }
	///   finally { JNIEnv.DeleteRef(handle, ownership); }
	/// </summary>
	void EmitCreateInstanceViaJavaInteropNewobj (EntityHandle typeRef)
	{
		var ctorRef = AddJavaInteropActivationCtorRef (typeRef);
		EmitJavaInteropActivationWithCleanup (
			encoder => {
				// var jniRef = new JniObjectReference(handle, JniObjectReferenceType.Invalid);
				encoder.LoadLocalAddress (0);
				encoder.OpCode (ILOpCode.Ldarg_1); // handle
				encoder.LoadConstantI4 (0); // JniObjectReferenceType.Invalid
				encoder.Call (_jniObjectReferenceCtorRef, parameterCount: 2, isInstance: true);

				// var result = new TargetType(ref jniRef, JNIEnv.ToJniObjectReferenceOptions(ownership));
				encoder.LoadLocalAddress (0);
				EmitJniObjectReferenceOptions (encoder);
				encoder.NewObject (ctorRef, parameterCount: 2);
				encoder.StoreLocal (1); // save result
			});
	}

	void EmitJavaInteropActivationWithCleanup (Action<TrackedInstructionEncoder> activate)
	{
		_pe.EmitBody ("CreateInstance",
			MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig,
			GetCreateInstanceSignature (),
			(encoder, flow) => {
				var tryStart = encoder.DefineLabel ();
				var finallyStart = encoder.DefineLabel ();
				var returnStart = encoder.DefineLabel ();

				encoder.MarkLabel (tryStart);
				activate (encoder);
				encoder.Branch (ILOpCode.Leave, returnStart);
				encoder.MarkLabel (finallyStart);
				encoder.OpCode (ILOpCode.Ldarg_1);
				encoder.OpCode (ILOpCode.Ldarg_2);
				encoder.Call (_jniEnvDeleteRefRef, parameterCount: 2);
				encoder.OpCode (ILOpCode.Endfinally);
				encoder.MarkLabel (returnStart);
				encoder.LoadLocal (1);
				encoder.Return (returnsValue: true);
				flow.AddFinallyRegion (tryStart, finallyStart, finallyStart, returnStart);
			},
			EncodeJniObjectReferenceAndObjectLocals);
	}

	/// <summary>
	/// Emits the conversion of this method's <c>JniHandleOwnership</c> argument into the
	/// <c>JniObjectReferenceOptions</c> a Java.Interop-style activation constructor expects,
	/// by calling <c>JNIEnv.ToJniObjectReferenceOptions (ownership)</c>. The mapping itself
	/// lives in Mono.Android so it is expressed in readable C# rather than raw IL.
	/// </summary>
	void EmitJniObjectReferenceOptions (PEAssemblyBuilder.TrackedInstructionEncoder encoder)
	{
		encoder.OpCode (ILOpCode.Ldarg_2);
		encoder.Call (_jniEnvToJniObjectReferenceOptionsRef, parameterCount: 1, returnsValue: true);
	}

	void EncodeJniObjectReferenceAndObjectLocals (BlobBuilder blob)
	{
		// LOCAL_SIG header (0x07), count = 2:
		//   local 0: JniObjectReference (valuetype)
		//   local 1: object (for storing the newobj result across the DeleteRef call)
		blob.WriteByte ((byte) SignatureKind.LocalVariables);
		blob.WriteCompressedInteger (2); // 2 local variables
		blob.WriteByte ((byte) SignatureTypeKind.ValueType);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniObjectReferenceRef));
		blob.WriteByte ((byte) SignatureTypeCode.Object);
	}

	MemberReferenceHandle AddJavaInteropActivationCtorRef (EntityHandle declaringTypeRef)
	{
		return _pe.AddMemberRef (declaringTypeRef, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (2,
				rt => rt.Void (),
				p => {
					// ref JniObjectReference — encoded as byref valuetype
					p.AddParameter ().Type (isByRef: true).Type (_jniObjectReferenceRef, true);
					// JniObjectReferenceOptions — encoded as valuetype (enum)
					p.AddParameter ().Type ().Type (_jniObjectReferenceOptionsRef, true);
				}));
	}

	MethodDefinitionHandle EmitCreateInstanceBody (Action<TrackedInstructionEncoder> emitIL)
	{
		return _pe.EmitBody ("CreateInstance",
			MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig,
			GetCreateInstanceSignature (),
			emitIL);
	}

	MemberReferenceHandle AddActivationCtorRef (EntityHandle declaringTypeRef)
	{
		return _pe.AddMemberRef (declaringTypeRef, ".ctor", GetActivationCtorSignature ());
	}

	BlobHandle GetActivationCtorSignature ()
	{
		if (_activationCtorSignature.IsNil) {
			_activationCtorSignature = _pe.GetOrAddSignature (
				sig => sig.MethodSignature (isInstanceMethod: true).Parameters (2,
					rt => rt.Void (),
					p => {
						p.AddParameter ().Type ().IntPtr ();
						p.AddParameter ().Type ().Type (_jniHandleOwnershipRef, true);
					}));
		}
		return _activationCtorSignature;
	}

	BlobHandle GetCreateInstanceSignature ()
	{
		if (_createInstanceSignature.IsNil) {
			_createInstanceSignature = _pe.GetOrAddSignature (
				sig => sig.MethodSignature (isInstanceMethod: true).Parameters (2,
					rt => rt.Type ().Type (_iJavaPeerableRef, false),
					p => {
						p.AddParameter ().Type ().IntPtr ();
						p.AddParameter ().Type ().Type (_jniHandleOwnershipRef, true);
					}));
		}
		return _createInstanceSignature;
	}

	MemberReferenceHandle AddManagedCtorRef (EntityHandle declaringTypeRef, IReadOnlyList<TypeRefData> parameterTypes)
	{
		var blob = new BlobBuilder (32);
		blob.WriteByte ((byte) SignatureAttributes.Instance);
		blob.WriteCompressedInteger (parameterTypes.Count);
		blob.WriteByte ((byte) SignatureTypeCode.Void);
		foreach (var parameterType in parameterTypes) {
			_pe.WriteTypeSignature (blob, parameterType);
		}
		return _pe.Metadata.AddMemberReference (declaringTypeRef, _pe.Metadata.GetOrAddString (".ctor"), _pe.Metadata.GetOrAddBlob (blob));
	}

	/// <summary>
	/// Builds a MemberRef for the real MCW <c>n_*</c> callback, mirroring its signature. JNI boolean
	/// and char are ambiguous (bool/sbyte, char/ushort) across generator versions, so when we could
	/// read the real <c>n_*</c> method's signature (NuGet binding implementation assemblies, e.g.
	/// AndroidX) we use it exactly. When we couldn't — framework callbacks, because the generator
	/// scans the compile-time *reference* assemblies (Microsoft.Android.Ref) which strip the private
	/// static <c>n_*</c> methods — we fall back to the blittable encoding (sbyte/ushort). That is
	/// correct for those callbacks because framework bindings are always produced by the current
	/// (post-#1296) generator.
	/// </summary>
	MemberReferenceHandle CreateCallbackMemberRef (UcoMethodData uco)
	{
		var cacheKey = string.Join ("\u001f", new [] {
			GetTypeRefCacheKey (uco.CallbackType),
			uco.CallbackMethodName,
			uco.JniSignature,
			uco.CallbackReturnTypeName ?? "",
			uco.CallbackParameterTypeNames is null
				? "\u0000"
				: string.Join ("\u001e", uco.CallbackParameterTypeNames),
		});
		if (_callbackMemberRefs.TryGetValue (cacheKey, out var existing)) {
			return existing;
		}

		var jniParams = JniSignatureHelper.ParseParameterTypes (uco.JniSignature);
		var returnKind = JniSignatureHelper.ParseReturnType (uco.JniSignature);
		int paramCount = 2 + jniParams.Count;
		bool isVoid = returnKind == JniParamKind.Void;

		var capturedParameterTypeNames = uco.CallbackParameterTypeNames;
		var capturedReturnTypeName = uco.CallbackReturnTypeName;
		bool hasCapturedCallbackSignature = capturedParameterTypeNames is not null &&
			capturedReturnTypeName is not null && capturedParameterTypeNames.Count == jniParams.Count;

		Action<BlobEncoder> encodeCallbackSig = sig => sig.MethodSignature ().Parameters (paramCount,
			rt => {
				if (isVoid) {
					rt.Void ();
				} else if (hasCapturedCallbackSignature && capturedReturnTypeName is not null) {
					JniSignatureHelper.EncodeClrTypeName (rt.Type (), capturedReturnTypeName);
				} else {
					JniSignatureHelper.EncodeClrTypeForCallback (rt.Type (), returnKind);
				}
			},
			p => {
				p.AddParameter ().Type ().IntPtr ();
				p.AddParameter ().Type ().IntPtr ();
				for (int j = 0; j < jniParams.Count; j++) {
					if (hasCapturedCallbackSignature && capturedParameterTypeNames is not null) {
						JniSignatureHelper.EncodeClrTypeName (p.AddParameter ().Type (), capturedParameterTypeNames [j]);
					} else {
						JniSignatureHelper.EncodeClrTypeForCallback (p.AddParameter ().Type (), jniParams [j]);
					}
				}
			});

		var callbackTypeHandle = _pe.ResolveTypeRef (uco.CallbackType);
		var callbackRef = _pe.AddMemberRef (callbackTypeHandle, uco.CallbackMethodName, encodeCallbackSig);
		_callbackMemberRefs.Add (cacheKey, callbackRef);
		return callbackRef;
	}

	static string GetTypeRefCacheKey (TypeRefData typeRef)
	{
		var typeKind = typeRef.EncodeAsValueType ? "valuetype" : "class";
		if (typeRef.GenericArguments.Count == 0) {
			return $"{typeKind}:{typeRef.AssemblyName}:{typeRef.ManagedTypeName}";
		}
		return $"{typeKind}:{typeRef.AssemblyName}:{typeRef.ManagedTypeName}<{string.Join (",", typeRef.GenericArguments.Select (GetTypeRefCacheKey))}>";
	}

	MethodDefinitionHandle EmitUcoMethod (UcoMethodData uco, JavaPeerProxyData proxy)
	{
		var jniParams = JniSignatureHelper.ParseParameterTypes (uco.JniSignature);
		var returnKind = JniSignatureHelper.ParseReturnType (uco.JniSignature);
		int paramCount = 2 + jniParams.Count;
		bool isVoid = returnKind == JniParamKind.Void;

		// UCO wrapper signature: uses JNI ABI types (byte for boolean)
		Action<BlobEncoder> encodeSig = sig => sig.MethodSignature ().Parameters (paramCount,
			rt => { if (isVoid) rt.Void (); else JniSignatureHelper.EncodeClrType (rt.Type (), returnKind); },
			p => {
				p.AddParameter ().Type ().IntPtr ();
				p.AddParameter ().Type ().IntPtr ();
				for (int j = 0; j < jniParams.Count; j++)
					JniSignatureHelper.EncodeClrType (p.AddParameter ().Type (), jniParams [j]);
			});

		var callbackRef = CreateCallbackMemberRef (uco);

		var parameterTypes = GetCallbackParameterTypes (uco, jniParams);
		string returnType = uco.CallbackReturnTypeName ?? GetCallbackTypeName (returnKind);
		bool useHelper = !uco.CallbackOwnsBoundary && jniParams.Count <= 16 &&
			!parameterTypes.Any (t => t.EndsWith ("*", StringComparison.Ordinal)) && !returnType.EndsWith ("*", StringComparison.Ordinal);
		EntityHandle helper = useHelper ? CreateSafeInvokeRef (parameterTypes, returnType) : default;
		void EmitCall (TrackedInstructionEncoder encoder)
		{
			for (int p = 0; p < paramCount; p++) {
				encoder.LoadArgument (p);
				if (p >= 2)
					EmitAbiConversion (encoder, parameterTypes [p - 2]);
			}
			if (useHelper) {
				encoder.LoadFunction (callbackRef);
				encoder.Call (helper, paramCount + 1, returnsValue: !isVoid);
			} else {
				encoder.Call (callbackRef, paramCount, returnsValue: !isVoid);
			}
			if (!isVoid)
				EmitAbiConversion (encoder, GetAbiTypeName (returnKind));
		}
		MethodDefinitionHandle handle;
		if (uco.CallbackOwnsBoundary || useHelper) {
			handle = _pe.EmitBody (uco.WrapperName,
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
				encodeSig, encoder => {
					EmitCall (encoder);
					encoder.Return (returnsValue: !isVoid);
				});
		} else {
			// SafeInvoke's finite overload set cannot represent every valid JNI signature.
			handle = _pe.EmitBody (uco.WrapperName,
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
				encodeSig,
				(encoder, cfb) => EmitUcoForwarderBoundary (encoder, cfb, returnKind, EmitCall),
				blob => EncodeUcoForwarderLocals (blob, returnKind));
			AddForwarderDebuggerAttribute (handle);
		}

		AddUnmanagedCallersOnlyAttribute (handle);
		return handle;
	}

	static string GetCallbackTypeName (JniParamKind kind) => kind switch {
		JniParamKind.Void => "System.Void", JniParamKind.Boolean or JniParamKind.Byte => "System.SByte",
		JniParamKind.Char => "System.UInt16", JniParamKind.Short => "System.Int16", JniParamKind.Int => "System.Int32",
		JniParamKind.Long => "System.Int64", JniParamKind.Float => "System.Single", JniParamKind.Double => "System.Double",
		JniParamKind.Object => "System.IntPtr", _ => throw new ArgumentException ($"Unsupported JNI kind {kind}."),
	};

	static string GetAbiTypeName (JniParamKind kind) => kind == JniParamKind.Boolean ? "System.Byte" : GetCallbackTypeName (kind);

	static IReadOnlyList<string> GetCallbackParameterTypes (UcoMethodData uco, IReadOnlyList<JniParamKind> parameters)
		=> uco.CallbackParameterTypeNames ?? parameters.Select (GetCallbackTypeName).ToArray ();

	static void EmitAbiConversion (TrackedInstructionEncoder encoder, string type)
	{
		switch (type) {
		case "System.Boolean":
			encoder.LoadConstantI4 (0);
			encoder.OpCode (ILOpCode.Cgt_un);
			break;
		case "System.Byte": encoder.OpCode (ILOpCode.Conv_u1); break;
		case "System.SByte": encoder.OpCode (ILOpCode.Conv_i1); break;
		case "System.Char":
		case "System.UInt16": encoder.OpCode (ILOpCode.Conv_u2); break;
		}
	}

	EntityHandle CreateSafeInvokeRef (IReadOnlyList<string> parameterTypes, string returnType)
	{
		bool isVoid = returnType == "System.Void";
		int genericCount = parameterTypes.Count + (isVoid ? 0 : 1);
		var marshal = _pe.Metadata.AddTypeReference (_javaInteropRef,
			_pe.Metadata.GetOrAddString ("Java.Interop"), _pe.Metadata.GetOrAddString ("JniMarshal"));
		var signature = new BlobBuilder ();
		signature.WriteByte (genericCount == 0 ? (byte) 0 : (byte) SignatureAttributes.Generic);
		if (genericCount > 0)
			signature.WriteCompressedInteger (genericCount);
		signature.WriteCompressedInteger (parameterTypes.Count + 3);
		void WriteReturn ()
		{
			if (isVoid)
				signature.WriteByte ((byte) SignatureTypeCode.Void);
			else
				WriteGenericParameter (parameterTypes.Count);
		}
		void WriteGenericParameter (int index)
		{
			signature.WriteByte ((byte) SignatureTypeCode.GenericMethodParameter);
			signature.WriteCompressedInteger (index);
		}
		void WriteParameters ()
		{
			signature.WriteByte ((byte) SignatureTypeCode.IntPtr);
			signature.WriteByte ((byte) SignatureTypeCode.IntPtr);
			for (int i = 0; i < parameterTypes.Count; i++)
				WriteGenericParameter (i);
		}
		WriteReturn ();
		WriteParameters ();
		signature.WriteByte ((byte) SignatureTypeCode.FunctionPointer);
		signature.WriteByte (0); // managed static calling convention
		signature.WriteCompressedInteger (parameterTypes.Count + 2);
		WriteReturn ();
		WriteParameters ();
		var member = _pe.Metadata.AddMemberReference (marshal,
			_pe.Metadata.GetOrAddString (isVoid ? "SafeInvokeAction" : "SafeInvokeFunc"), _pe.Metadata.GetOrAddBlob (signature));
		if (genericCount == 0)
			return member;
		var instantiation = new BlobBuilder ();
		instantiation.WriteByte ((byte) SignatureKind.MethodSpecification);
		instantiation.WriteCompressedInteger (genericCount);
		foreach (var parameterType in parameterTypes)
			JniSignatureHelper.EncodeClrTypeName (new SignatureTypeEncoder (instantiation), parameterType);
		if (!isVoid)
			JniSignatureHelper.EncodeClrTypeName (new SignatureTypeEncoder (instantiation), returnType);
		return _pe.Metadata.AddMethodSpecification (member, _pe.Metadata.GetOrAddBlob (instantiation));
	}

	void AddForwarderDebuggerAttribute (MethodDefinitionHandle handle)
	{
		var attribute = _pe.Metadata.AddTypeReference (_pe.SystemRuntimeRef, _pe.Metadata.GetOrAddString ("System.Diagnostics"),
			_pe.Metadata.GetOrAddString ("DebuggerDisableUserUnhandledExceptionsAttribute"));
		var constructor = _pe.AddMemberRef (attribute, ".ctor",
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (0, rt => rt.Void (), _ => { }));
		_pe.Metadata.AddCustomAttribute (handle, constructor, _pe.BuildAttributeBlob (_ => { }));
	}

	void EmitUcoForwarderBoundary (TrackedInstructionEncoder encoder, ControlFlowBuilder cfb, JniParamKind returnKind, Action<TrackedInstructionEncoder> emitCallback)
	{
		bool isVoid = returnKind == JniParamKind.Void;
		var tryStart = encoder.DefineLabel ();
		var catchStart = encoder.DefineLabel ();
		var finallyStart = encoder.DefineLabel ();
		var afterAll = encoder.DefineLabel ();

		encoder.LoadArgument (0);
		encoder.LoadLocalAddress (0);
		encoder.LoadLocalAddress (1);
		encoder.Call (_beginMarshalMethodRef, parameterCount: 3, returnsValue: true);
		encoder.Branch (ILOpCode.Brfalse, afterAll);
		encoder.MarkLabel (tryStart);
		emitCallback (encoder);
		if (!isVoid) {
			encoder.StoreLocal (3);
		}
		encoder.Branch (ILOpCode.Leave, afterAll);

		encoder.MarkLabel (catchStart, stackDepth: 1);
		encoder.StoreLocal (2);
		encoder.LoadLocal (1);
		encoder.LoadLocalAddress (0);
		encoder.LoadLocal (2);
		encoder.Callvirt (_onUserUnhandledExceptionRef, parameterCount: 2);
		encoder.Branch (ILOpCode.Leave, afterAll);

		encoder.MarkLabel (finallyStart);
		encoder.LoadLocalAddress (0);
		encoder.Call (_endMarshalMethodRef, parameterCount: 1);
		encoder.OpCode (ILOpCode.Endfinally);
		encoder.MarkLabel (afterAll);
		if (!isVoid) {
			encoder.LoadLocal (3);
		}
		encoder.Return (returnsValue: !isVoid);

		cfb.AddCatchRegion (tryStart, catchStart, catchStart, finallyStart, _exceptionRef);
		cfb.AddFinallyRegion (tryStart, finallyStart, finallyStart, afterAll);
	}

	void EncodeUcoForwarderLocals (BlobBuilder blob, JniParamKind returnKind)
	{
		bool isVoid = returnKind == JniParamKind.Void;
		blob.WriteByte ((byte) SignatureKind.LocalVariables);
		blob.WriteCompressedInteger (isVoid ? 3 : 4);
		var locals = new SignatureTypeEncoder (blob);
		locals.Type (_jniTransitionRef, true);
		locals.Type (_jniRuntimeRef, false);
		locals.Type (_exceptionRef, false);
		if (!isVoid)
			JniSignatureHelper.EncodeClrType (locals, returnKind);
	}

	MethodDefinitionHandle EmitUcoConstructor (UcoConstructorData uco, JavaPeerProxyData proxy)
	{
		var targetTypeRef = _pe.ResolveTypeRef (uco.TargetType);
		var activationCtor = proxy.ActivationCtor ?? throw new InvalidOperationException (
			$"UCO constructor wrapper requires an activation ctor for '{uco.TargetType.ManagedTypeName}'");

		// UCO constructor wrappers must match the JNI native method signature exactly.
		// jnienv and self are followed by the Java constructor parameters, which are
		// forwarded when scanner metadata can identify the matching managed constructor.
		var jniParams = JniSignatureHelper.ParseParameterTypes (uco.JniSignature);
		int paramCount = 2 + jniParams.Count;

		Action<BlobEncoder> encodeSig = sig => sig.MethodSignature ().Parameters (paramCount,
			rt => rt.Void (),
			p => {
				p.AddParameter ().Type ().IntPtr (); // jnienv
				p.AddParameter ().Type ().IntPtr (); // self
				for (int j = 0; j < jniParams.Count; j++)
					JniSignatureHelper.EncodeClrType (p.AddParameter ().Type (), jniParams [j]);
			});

		// Open generic types can't be activated because Java construction cannot provide the type arguments.
		if (proxy.IsGenericDefinition) {
			var openGenericHandle = EmitUcoConstructorBody (uco.WrapperName, encodeSig,
				enc => {
					enc.LoadString (_pe.Metadata.GetOrAddUserString ("Constructing instances of generic types from Java is not supported, as the type parameters cannot be determined."));
					enc.NewObject (_notSupportedExceptionCtorRef, parameterCount: 1);
					enc.Throw ();
				},
				EncodeUcoConstructorLocals_Standard);
			AddUnmanagedCallersOnlyAttribute (openGenericHandle);
			return openGenericHandle;
		}

		if (proxy.InvokerType != null) {
			var invokerTypeRef = _pe.ResolveTypeRef (proxy.InvokerType);
			MethodDefinitionHandle invokerHandle;
			if (proxy.InvokerActivationCtorStyle == ActivationCtorStyle.JavaInterop) {
				var ctorRef = AddJavaInteropActivationCtorRef (invokerTypeRef);
				invokerHandle = EmitUcoConstructorBody (uco.WrapperName, encodeSig,
					enc => {
						enc.LoadLocalAddress (3); // jniRef
						enc.LoadArgument (1);     // self
						enc.LoadConstantI4 (0);   // JniObjectReferenceType.Invalid
						enc.Call (_jniObjectReferenceCtorRef, parameterCount: 2, isInstance: true);

						enc.LoadLocalAddress (3); // ref jniRef
						enc.LoadConstantI4 (1);   // JniObjectReferenceOptions.Copy
						enc.NewObject (ctorRef, parameterCount: 2);
						enc.PopValue ();

						enc.LoadArgument (1); // self
						enc.Call (_markActivationPeerReplaceableRef, parameterCount: 1);
					},
					EncodeUcoConstructorLocals_JavaInterop);
			} else {
				var ctorRef = AddActivationCtorRef (invokerTypeRef);
				invokerHandle = EmitUcoConstructorBody (uco.WrapperName, encodeSig,
					enc => {
						enc.LoadArgument (1);    // self
						enc.LoadConstantI4 (0);  // JniHandleOwnership.DoNotTransfer
						enc.NewObject (ctorRef, parameterCount: 2);
						enc.PopValue ();

						enc.LoadArgument (1); // self
						enc.Call (_markActivationPeerReplaceableRef, parameterCount: 1);
					},
					EncodeUcoConstructorLocals_Standard);
			}
			AddUnmanagedCallersOnlyAttribute (invokerHandle);
			return invokerHandle;
		}

		if (uco.HasMatchingManagedCtor) {
			var ctorRef = AddManagedCtorRef (targetTypeRef, uco.ManagedParameterTypes);
			var managedCtorHandle = EmitUcoConstructorBody (uco.WrapperName, encodeSig,
				enc => EmitManagedConstructorActivation (enc, targetTypeRef, ctorRef, uco.ManagedParameterTypes, uco.ParameterKinds, jniParams),
				blob => EncodeUcoConstructorLocals_DefaultConstructor (blob, targetTypeRef));
			AddUnmanagedCallersOnlyAttribute (managedCtorHandle);
			return managedCtorHandle;
		}

		MethodDefinitionHandle handle;
		if (activationCtor.Style == ActivationCtorStyle.JavaInterop) {
			var ctorRef = AddJavaInteropActivationCtorRef (
				activationCtor.IsOnLeafType ? targetTypeRef : _pe.ResolveTypeRef (activationCtor.DeclaringType));

			// Locals:
			//   0: JniTransition  (envp)    — out-parameter for BeginMarshalMethod
			//   1: JniRuntime?    (runtime) — out-parameter for BeginMarshalMethod
			//   2: Exception      (e)       — catch variable
			//   3: JniObjectReference (jniRef) — needed for JavaInterop-style activation
			handle = EmitUcoConstructorBody (uco.WrapperName, encodeSig,
				enc => {
					if (!activationCtor.IsOnLeafType) {
						enc.LoadToken (targetTypeRef);
						enc.Call (_getTypeFromHandleRef, parameterCount: 1, returnsValue: true);
						enc.Call (_getUninitializedObjectRef, parameterCount: 1, returnsValue: true);
						enc.CastClass (targetTypeRef);
					}

					enc.LoadLocalAddress (3); // jniRef
					enc.LoadArgument (1);     // self
					enc.LoadConstantI4 (0);   // JniObjectReferenceType.Invalid
					enc.Call (_jniObjectReferenceCtorRef, parameterCount: 2, isInstance: true);

					if (activationCtor.IsOnLeafType) {
						enc.LoadLocalAddress (3); // ref jniRef
						enc.LoadConstantI4 (1);   // JniObjectReferenceOptions.Copy
						enc.NewObject (ctorRef, parameterCount: 2);
						enc.PopValue ();
					} else {
						enc.LoadLocalAddress (3); // ref jniRef
						enc.LoadConstantI4 (1);   // JniObjectReferenceOptions.Copy
						enc.Call (ctorRef, parameterCount: 2, isInstance: true);
					}
					enc.LoadArgument (1); // self
					enc.Call (_markActivationPeerReplaceableRef, parameterCount: 1);
				},
				EncodeUcoConstructorLocals_JavaInterop);
		} else {
			var ctorRef = AddActivationCtorRef (
				activationCtor.IsOnLeafType ? targetTypeRef : _pe.ResolveTypeRef (activationCtor.DeclaringType));

			// Locals:
			//   0: JniTransition  (envp)    — out-parameter for BeginMarshalMethod
			//   1: JniRuntime?    (runtime) — out-parameter for BeginMarshalMethod
			//   2: Exception      (e)       — catch variable
			handle = EmitUcoConstructorBody (uco.WrapperName, encodeSig,
				enc => {
					if (activationCtor.IsOnLeafType) {
						enc.LoadArgument (1);    // self
						enc.LoadConstantI4 (0);  // JniHandleOwnership.DoNotTransfer
						enc.NewObject (ctorRef, parameterCount: 2);
						enc.PopValue ();
					} else {
						enc.LoadToken (targetTypeRef);
						enc.Call (_getTypeFromHandleRef, parameterCount: 1, returnsValue: true);
						enc.Call (_getUninitializedObjectRef, parameterCount: 1, returnsValue: true);
						enc.CastClass (targetTypeRef);

						enc.LoadArgument (1);    // self
						enc.LoadConstantI4 (0);  // JniHandleOwnership.DoNotTransfer
						enc.Call (ctorRef, parameterCount: 2, isInstance: true);
					}
					enc.LoadArgument (1); // self
					enc.Call (_markActivationPeerReplaceableRef, parameterCount: 1);
				},
				EncodeUcoConstructorLocals_Standard);
		}
		AddUnmanagedCallersOnlyAttribute (handle);
		return handle;
	}

	MethodDefinitionHandle EmitUcoConstructorBody (
		string wrapperName,
		Action<BlobEncoder> encodeSig,
		Action<TrackedInstructionEncoder> emitActivation,
		Action<BlobBuilder> encodeLocals)
	{
		var handle = _pe.EmitBody (wrapperName,
			MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			encodeSig,
			(encoder, cfb) => EmitUcoConstructorBodyWithMarshal (encoder, cfb, emitActivation),
			encodeLocals);
		_pe.AddDebuggerDisableUserUnhandledExceptionsAttribute (handle);
		return handle;
	}

	void EmitManagedConstructorActivation (
		TrackedInstructionEncoder enc,
		EntityHandle targetTypeRef,
		MemberReferenceHandle ctorRef,
		IReadOnlyList<TypeRefData> managedParameterTypes,
		IReadOnlyList<ExportParameterKindInfo> parameterKinds,
		IReadOnlyList<JniParamKind> jniParams)
	{
		var havePeer = enc.DefineLabel ();

		enc.LoadArgument (1);
		enc.Call (_getActivationPeerRef, parameterCount: 1, returnsValue: true);
		enc.CastClass (targetTypeRef);
		enc.StoreLocal (4);

		enc.LoadLocal (4);
		enc.Branch (ILOpCode.Brtrue, havePeer);

		enc.LoadToken (targetTypeRef);
		enc.Call (_getTypeFromHandleRef, parameterCount: 1, returnsValue: true);
		enc.Call (_getUninitializedObjectRef, parameterCount: 1, returnsValue: true);
		enc.CastClass (targetTypeRef);
		enc.StoreLocal (4);

		enc.LoadLocal (4);
		enc.LoadArgument (1); // self
		enc.Call (_setActivationPeerReferenceRef, parameterCount: 2);

		enc.MarkLabel (havePeer);
		enc.LoadLocal (4);
		for (int i = 0; i < managedParameterTypes.Count; i++) {
			var parameterKind = i < parameterKinds.Count ? parameterKinds [i] : ExportParameterKindInfo.Unspecified;
			EmitManagedConstructorArgument (enc, managedParameterTypes [i], parameterKind, jniParams [i], i + 2);
		}
		enc.Call (ctorRef, managedParameterTypes.Count, isInstance: true);

		enc.LoadArgument (1); // self
		enc.Call (_markActivationPeerReplaceableRef, parameterCount: 1);
	}

	/// <summary>
	/// Emits the common try/catch/finally marshal-method wrapper pattern used by all
	/// non-generic UCO constructor bodies:
	/// <code>
	/// if (!JniEnvironment.BeginMarshalMethod(jnienv, out envp, out runtime)) return;
	/// try {
	///     if (!JavaPeerProxy.ShouldSkipActivation(self)) { [emitActivation] }
	/// } catch (Exception e) {
	///     runtime?.OnUserUnhandledException(ref envp, e);
	/// } finally {
	///     JniEnvironment.EndMarshalMethod(ref envp);
	/// }
	/// </code>
	/// Locals 0 (JniTransition envp) and 1 (JniRuntime? runtime) must be declared by the caller.
	/// Local 2 (Exception e) must also be declared. Any activation-specific locals start at index 3.
	/// </summary>
	void EmitUcoConstructorBodyWithMarshal (TrackedInstructionEncoder encoder, ControlFlowBuilder cfb, Action<TrackedInstructionEncoder> emitActivation)
	{
		var skipLabel = encoder.DefineLabel ();
		var tryStart = encoder.DefineLabel ();
		var catchStart = encoder.DefineLabel ();
		var finallyStart = encoder.DefineLabel ();
		var afterAll = encoder.DefineLabel ();
		var endCatch = encoder.DefineLabel ();

		// Preamble: call BeginMarshalMethod; skip everything if it returns false.
		encoder.LoadArgument (0);      // jnienv
		encoder.LoadLocalAddress (0);  // out JniTransition (local 0)
		encoder.LoadLocalAddress (1);  // out JniRuntime? (local 1)
		encoder.Call (_beginMarshalMethodRef, parameterCount: 3, returnsValue: true);
		encoder.Branch (ILOpCode.Brfalse, afterAll);

		// TRY — check ShouldSkipActivation, then run activation code.
		encoder.MarkLabel (tryStart);
		encoder.LoadArgument (1);      // self (IntPtr)
		encoder.Call (_shouldSkipActivationRef, parameterCount: 1, returnsValue: true);
		encoder.Branch (ILOpCode.Brtrue, skipLabel);

		emitActivation (encoder);

		encoder.MarkLabel (skipLabel);
		encoder.Branch (ILOpCode.Leave, afterAll);

		// CATCH (System.Exception e)
		encoder.MarkLabel (catchStart, stackDepth: 1);
		encoder.StoreLocal (2);              // e = exception (local 2)
		encoder.LoadLocal (1);               // load runtime (__r)
		encoder.Branch (ILOpCode.Brfalse, endCatch);
		encoder.LoadLocal (1);               // __r for callvirt
		encoder.LoadLocalAddress (0);        // ref envp
		encoder.LoadLocal (2);               // e
		encoder.Callvirt (_onUserUnhandledExceptionRef, parameterCount: 2);
		encoder.MarkLabel (endCatch);
		encoder.Branch (ILOpCode.Leave, afterAll);

		// FINALLY
		encoder.MarkLabel (finallyStart);
		encoder.LoadLocalAddress (0);        // ref envp
		encoder.Call (_endMarshalMethodRef, parameterCount: 1);
		encoder.OpCode (ILOpCode.Endfinally);

		// AFTER (both finallyEnd and the early-return target)
		encoder.MarkLabel (afterAll);
		encoder.Return ();

		// Register exception regions:
		// Catch region:   try [tryStart, catchStart),  handler [catchStart, finallyStart)
		// Finally region: try [tryStart, finallyStart), handler [finallyStart, afterAll)
		cfb.AddCatchRegion (tryStart, catchStart, catchStart, finallyStart, _exceptionRef);
		cfb.AddFinallyRegion (tryStart, finallyStart, finallyStart, afterAll);
	}

	void EmitManagedConstructorArgument (
		TrackedInstructionEncoder encoder,
		TypeRefData managedType,
		ExportParameterKindInfo exportKind,
		JniParamKind jniKind,
		int argumentIndex)
	{
		GetExportMethodDispatchEmitter ().LoadManagedArgument (encoder, managedType, exportKind, jniKind, argumentIndex);
	}

	EntityHandle ResolveManagedTypeHandle (string managedType, string defaultAssemblyName)
	{
		if (TryGetSzArrayElementType (managedType, out var elementType)) {
			var blob = new BlobBuilder (32);
			blob.WriteByte ((byte) SignatureTypeCode.SZArray);
			WriteManagedTypeSignature (blob, elementType, defaultAssemblyName);
			return _pe.Metadata.AddTypeSpecification (_pe.Metadata.GetOrAddBlob (blob));
		}

		return _pe.ResolveTypeRef (new TypeRefData {
			ManagedTypeName = managedType,
			AssemblyName = GetAssemblyNameForManagedType (managedType, defaultAssemblyName),
		});
	}

	static bool TryGetSzArrayElementType (string managedType, out string elementType)
	{
		if (managedType.EndsWith ("[]", StringComparison.Ordinal)) {
			elementType = managedType.Substring (0, managedType.Length - 2);
			return true;
		}

		elementType = "";
		return false;
	}

	void WriteManagedTypeSignature (BlobBuilder blob, string managedType, string defaultAssemblyName)
	{
		if (TryGetSzArrayElementType (managedType, out var elementType)) {
			blob.WriteByte ((byte) SignatureTypeCode.SZArray);
			WriteManagedTypeSignature (blob, elementType, defaultAssemblyName);
			return;
		}

		switch (managedType) {
		case "System.Boolean": blob.WriteByte ((byte) SignatureTypeCode.Boolean); return;
		case "System.Char":    blob.WriteByte ((byte) SignatureTypeCode.Char); return;
		case "System.SByte":   blob.WriteByte ((byte) SignatureTypeCode.SByte); return;
		case "System.Byte":    blob.WriteByte ((byte) SignatureTypeCode.Byte); return;
		case "System.Int16":   blob.WriteByte ((byte) SignatureTypeCode.Int16); return;
		case "System.UInt16":  blob.WriteByte ((byte) SignatureTypeCode.UInt16); return;
		case "System.Int32":   blob.WriteByte ((byte) SignatureTypeCode.Int32); return;
		case "System.UInt32":  blob.WriteByte ((byte) SignatureTypeCode.UInt32); return;
		case "System.Int64":   blob.WriteByte ((byte) SignatureTypeCode.Int64); return;
		case "System.UInt64":  blob.WriteByte ((byte) SignatureTypeCode.UInt64); return;
		case "System.Single":  blob.WriteByte ((byte) SignatureTypeCode.Single); return;
		case "System.Double":  blob.WriteByte ((byte) SignatureTypeCode.Double); return;
		case "System.String":  blob.WriteByte ((byte) SignatureTypeCode.String); return;
		case "System.Object":  blob.WriteByte ((byte) SignatureTypeCode.Object); return;
		}

		var typeHandle = ResolveManagedTypeHandle (managedType, defaultAssemblyName);
		blob.WriteByte ((byte) SignatureTypeKind.Class);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (typeHandle));
	}

	static string GetAssemblyNameForManagedType (string managedType, string defaultAssemblyName)
	{
		if (managedType.StartsWith ("System.", StringComparison.Ordinal)) {
			return "System.Runtime";
		}
		if (managedType.StartsWith ("Android.", StringComparison.Ordinal) ||
		    managedType.StartsWith ("Java.", StringComparison.Ordinal) ||
		    managedType.StartsWith ("Javax.", StringComparison.Ordinal)) {
			return "Mono.Android";
		}
		return defaultAssemblyName;
	}

	/// <summary>
	/// LOCAL_SIG for UCO constructors without JavaInterop-style activation.
	/// Locals: 0=JniTransition, 1=JniRuntime, 2=Exception.
	/// </summary>
	void EncodeUcoConstructorLocals_Standard (BlobBuilder blob)
	{
		blob.WriteByte ((byte) SignatureKind.LocalVariables);
		blob.WriteCompressedInteger (3);
		// local 0: JniTransition (valuetype)
		blob.WriteByte ((byte) SignatureTypeKind.ValueType);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniTransitionRef));
		// local 1: JniRuntime (class)
		blob.WriteByte ((byte) SignatureTypeKind.Class);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniRuntimeRef));
		// local 2: Exception (class)
		blob.WriteByte ((byte) SignatureTypeKind.Class);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_exceptionRef));
	}

	/// <summary>
	/// LOCAL_SIG for UCO constructors with JavaInterop-style activation.
	/// Locals: 0=JniTransition, 1=JniRuntime, 2=Exception, 3=JniObjectReference.
	/// </summary>
	void EncodeUcoConstructorLocals_JavaInterop (BlobBuilder blob)
	{
		blob.WriteByte ((byte) SignatureKind.LocalVariables);
		blob.WriteCompressedInteger (4);
		// local 0: JniTransition (valuetype)
		blob.WriteByte ((byte) SignatureTypeKind.ValueType);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniTransitionRef));
		// local 1: JniRuntime (class)
		blob.WriteByte ((byte) SignatureTypeKind.Class);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniRuntimeRef));
		// local 2: Exception (class)
		blob.WriteByte ((byte) SignatureTypeKind.Class);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_exceptionRef));
		// local 3: JniObjectReference (valuetype)
		blob.WriteByte ((byte) SignatureTypeKind.ValueType);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniObjectReferenceRef));
	}

	/// <summary>
	/// LOCAL_SIG for UCO constructors that invoke a no-arg managed constructor.
	/// Locals: 0=JniTransition, 1=JniRuntime, 2=Exception, 3=JniObjectReference, 4=target type.
	/// </summary>
	void EncodeUcoConstructorLocals_DefaultConstructor (BlobBuilder blob, EntityHandle targetTypeRef)
	{
		blob.WriteByte ((byte) SignatureKind.LocalVariables);
		blob.WriteCompressedInteger (5);
		// local 0: JniTransition (valuetype)
		blob.WriteByte ((byte) SignatureTypeKind.ValueType);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniTransitionRef));
		// local 1: JniRuntime (class)
		blob.WriteByte ((byte) SignatureTypeKind.Class);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniRuntimeRef));
		// local 2: Exception (class)
		blob.WriteByte ((byte) SignatureTypeKind.Class);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_exceptionRef));
		// local 3: JniObjectReference (valuetype)
		blob.WriteByte ((byte) SignatureTypeKind.ValueType);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniObjectReferenceRef));
		// local 4: target type (class)
		blob.WriteByte ((byte) SignatureTypeKind.Class);
		blob.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (targetTypeRef));
	}

	void EmitRegisterNatives (JavaPeerProxyData proxy,
		Dictionary<UcoWrapperTargetData, EntityHandle> wrapperHandles)
	{
		// Filter to only registrations that have corresponding wrapper methods
		var registrations = proxy.NativeRegistrations;
		var validRegs = new List<(NativeRegistrationData Reg, EntityHandle Wrapper)> (registrations.Count);
		foreach (var reg in registrations) {
			if (wrapperHandles.TryGetValue (reg.WrapperTarget, out var wrapperHandle)) {
				validRegs.Add ((reg, wrapperHandle));
			}
		}

		if (validRegs.Count == 0) {
			_pe.EmitBody ("RegisterNatives",
				MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig |
				MethodAttributes.NewSlot | MethodAttributes.Final,
				sig => sig.MethodSignature (isInstanceMethod: true).Parameters (1,
					rt => rt.Void (),
					p => p.AddParameter ().Type ().Type (_jniTypeRef, false)),
				encoder => encoder.Return ());
			return;
		}

		// Method names are unique per registration because R8 member mappings are owner-specific.
		// Signatures remain safely deduplicated because descriptor class mappings are owner-independent.
		var nameFields = new FieldDefinitionHandle [validRegs.Count];
		var sigFields = new FieldDefinitionHandle [validRegs.Count];
		for (int i = 0; i < validRegs.Count; i++) {
			nameFields [i] = _pe.GetUniqueUtf8Field (validRegs [i].Reg.JniMethodName);
			sigFields [i] = _pe.GetUtf8Field (validRegs [i].Reg.JniSignature);
		}

		int methodCount = validRegs.Count;

		_pe.EmitBody ("RegisterNatives",
			MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig |
			MethodAttributes.NewSlot | MethodAttributes.Final,
			sig => sig.MethodSignature (isInstanceMethod: true).Parameters (1,
				rt => rt.Void (),
				p => p.AddParameter ().Type ().Type (_jniTypeRef, false)),
			encoder => {
				// stackalloc JniNativeMethod[N]
				encoder.LoadConstantI4 (methodCount);
				encoder.SizeOf (_jniNativeMethodRef);
				encoder.OpCode (ILOpCode.Mul);
				encoder.OpCode (ILOpCode.Localloc);
				encoder.StoreLocal (0);

				for (int i = 0; i < methodCount; i++) {
					// &methods[i] — destination address for stobj
					encoder.LoadLocal (0);
					if (i > 0) {
						encoder.LoadConstantI4 (i);
						encoder.SizeOf (_jniNativeMethodRef);
						encoder.OpCode (ILOpCode.Mul);
						encoder.OpCode (ILOpCode.Add);
					}

					// byte* name — ldsflda of deduplicated field
					encoder.LoadStaticFieldAddress (nameFields [i]);

					// byte* signature
					encoder.LoadStaticFieldAddress (sigFields [i]);

					// IntPtr functionPointer
					encoder.LoadFunction (validRegs [i].Wrapper);

					// Construct the struct on the evaluation stack and store it
					// at the destination address. This matches the Roslyn pattern:
					//   newobj JniNativeMethod::.ctor(byte*, byte*, IntPtr)
					//   stobj  JniNativeMethod
					encoder.NewObject (_jniNativeMethodCtorRef, parameterCount: 3);
					encoder.StoreObject (_jniNativeMethodRef);
				}

				// JniObjectReference peerRef = jniType.PeerReference
				// JniType is a sealed reference type, so use ldarg + callvirt
				encoder.LoadArgument (1);
				encoder.Callvirt (_jniTypePeerReferenceRef, parameterCount: 0, returnsValue: true);
				encoder.StoreLocal (1);

				// new ReadOnlySpan<JniNativeMethod>(methods, count)
				encoder.LoadLocalAddress (2);
				encoder.LoadLocal (0);
				encoder.LoadConstantI4 (methodCount);
				encoder.Call (_readOnlySpanOfJniNativeMethodCtorRef, parameterCount: 2, isInstance: true);

				// JniEnvironment.Types.RegisterNatives(peerRef, span)
				encoder.LoadLocal (1);
				encoder.LoadLocal (2);
				encoder.Call (_jniEnvTypesRegisterNativesRef, parameterCount: 2);

				encoder.Return ();
			},
			encodeLocals: localSig => {
				localSig.WriteByte ((byte) SignatureKind.LocalVariables);
				localSig.WriteCompressedInteger (3);

				// local 0: native int (stackalloc pointer)
				localSig.WriteByte ((byte) SignatureTypeCode.IntPtr);

				// local 1: JniObjectReference
				localSig.WriteByte ((byte) SignatureTypeKind.ValueType);
				localSig.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (_jniObjectReferenceRef));

				// local 2: ReadOnlySpan<JniNativeMethod>
				EncodeGenericValueTypeInst (localSig, _readOnlySpanOpenRef, _jniNativeMethodRef);
			});
	}

	void AddUnmanagedCallersOnlyAttribute (MethodDefinitionHandle handle)
	{
		_pe.Metadata.AddCustomAttribute (handle, _ucoAttrCtorRef, _ucoAttrBlobHandle);
	}

	void EmitTypeMapAttribute (TypeMapAttributeData entry)
	{
		var ctorRef = entry.IsUnconditional ? _typeMapAttrCtorRef2Arg : _typeMapAttrCtorRef3Arg;

		BlobHandle blob;
		if (entry.IsUnconditional) {
			blob = _pe.BuildAttributeBlob (entry.MapKey, entry.ProxyTypeReference);
		} else {
			if (entry.TargetTypeReference is null) {
				throw new InvalidOperationException ($"TargetTypeReference must not be null for conditional entry '{entry.MapKey}'");
			}
			blob = _pe.BuildAttributeBlob (entry.MapKey, entry.ProxyTypeReference, entry.TargetTypeReference);
		}
		_pe.Metadata.AddCustomAttribute (EntityHandle.AssemblyDefinition, ctorRef, blob);
	}

	void EmitTypeMapAssociationAttribute (TypeMapAssociationData assoc)
	{
		var ctorRef = _typeMapAssociationAttrCtorRef;

		var blob = _pe.BuildAttributeBlob (assoc.SourceTypeReference, assoc.AliasProxyTypeReference);
		_pe.Metadata.AddCustomAttribute (EntityHandle.AssemblyDefinition, ctorRef, blob);
	}

	/// <summary>
	/// Writes the ECMA-335 blob for a closed generic value type with a single value-type argument.
	/// E.g., <c>ReadOnlySpan&lt;JniNativeMethod&gt;</c>.
	/// </summary>
	static void EncodeGenericValueTypeInst (BlobBuilder builder, EntityHandle openType, EntityHandle valueTypeArg)
	{
		builder.WriteByte ((byte) SignatureTypeCode.GenericTypeInstance);
		builder.WriteByte ((byte) SignatureTypeKind.ValueType);
		builder.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (openType));
		builder.WriteCompressedInteger (1); // generic arity = 1
		builder.WriteByte ((byte) SignatureTypeKind.ValueType);
		builder.WriteCompressedInteger (CodedIndex.TypeDefOrRefOrSpec (valueTypeArg));
	}

	/// <summary>
	/// Builds a <c>TypeSpec</c> for a closed generic type with a single value-type argument.
	/// E.g., <c>ReadOnlySpan&lt;JniNativeMethod&gt;</c>.
	/// </summary>
	TypeSpecificationHandle MakeGenericTypeSpec_ValueType (EntityHandle openType, EntityHandle valueTypeArg)
	{
		var sigBlob = new BlobBuilder (32);
		EncodeGenericValueTypeInst (sigBlob, openType, valueTypeArg);
		return _pe.Metadata.AddTypeSpecification (_pe.Metadata.GetOrAddBlob (sigBlob));
	}

	/// <summary>
	/// Encodes <c>ReadOnlySpan&lt;JniNativeMethod&gt;</c> directly into a signature type encoder.
	/// Required because <see cref="SignatureTypeEncoder.Type"/> doesn't accept TypeSpec handles.
	/// </summary>
	void EncodeReadOnlySpanOfJniNativeMethod (SignatureTypeEncoder encoder)
	{
		EncodeGenericValueTypeInst (encoder.Builder, _readOnlySpanOpenRef, _jniNativeMethodRef);
	}
}
