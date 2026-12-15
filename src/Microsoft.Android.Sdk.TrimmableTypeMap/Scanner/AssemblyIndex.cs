using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Phase 1 index for a single assembly. Built in one pass over TypeDefinitions,
/// all subsequent lookups are O(1) dictionary lookups.
/// </summary>
sealed class AssemblyIndex : IDisposable
{
	const byte ElementTypeValueType = 0x11;

	readonly PEReader peReader;
	readonly CustomAttributeTypeProvider customAttributeTypeProvider;
	readonly string? [] typeFullNames;
	readonly string? [] typeReferenceFullNames;
	readonly string? [] typeReferenceAssemblyNames;
	readonly string? [] assemblyReferenceNames;
	readonly TypeRefData? [] classTypeDefinitions;
	readonly TypeRefData? [] valueTypeDefinitions;
	readonly TypeRefData? [] classTypeReferences;
	readonly TypeRefData? [] valueTypeReferences;
	readonly Dictionary<EntityHandle, string?> customAttributeNames = new ();
	readonly Dictionary<EntityHandle, int> constructorParameterCounts = new ();
	IReadOnlyList<string>? callbackMetadata;
	CallbackBoundaryClassifier? boundaryClassifier;
	internal CallbackBoundary ClassifyCallback (MethodDefinitionHandle handle)
		=> (boundaryClassifier ??= new CallbackBoundaryClassifier (peReader, IsReferenceAssembly)).Classify (handle);

	public MetadataReader Reader { get; }
	public string AssemblyName { get; }
	public string MetadataAssemblyName { get; }
	public string AssemblyPath { get; }
	public bool IsReferenceAssembly { get; private set; }
	internal bool HasJavaInteropMetadata {
		get {
			if (RegisterInfoByType.Count > 0 || AttributesByType.Count > 0)
				return true;
			foreach (var handle in Reader.AssemblyReferences) {
				var reference = Reader.GetAssemblyReference (handle);
				if (Reader.StringComparer.Equals (reference.Name, "Mono.Android") || Reader.StringComparer.Equals (reference.Name, "Java.Interop"))
					return true;
			}
			return false;
		}
	}
	internal TypeRefSignatureTypeProvider TypeRefSignatureProvider { get; }

	/// <summary>
	/// Maps full managed type name (e.g., "Android.App.Activity") to its TypeDefinitionHandle.
	/// </summary>
	public Dictionary<string, TypeDefinitionHandle> TypesByFullName { get; } = new (StringComparer.Ordinal);

	/// <summary>
	/// Cached [Register] attribute data per type.
	/// </summary>
	public Dictionary<TypeDefinitionHandle, RegisterInfo> RegisterInfoByType { get; } = new ();

	/// <summary>
	/// All custom attribute data per type, pre-parsed for the attributes we care about.
	/// </summary>
	public Dictionary<TypeDefinitionHandle, TypeAttributeInfo> AttributesByType { get; } = new ();

	/// <summary>
	/// Type-forwarded or otherwise exported types declared by this assembly.
	/// </summary>
	public HashSet<string> ExportedTypeNames { get; } = new (StringComparer.Ordinal);

	/// <summary>
	/// The version declared by the assembly's <c>[assembly: Java.Interop.JavaPeerCallbackFormat]</c>
	/// attribute, or <see cref="JavaPeerCallbackFormat.ConnectorDelegates" /> when the attribute is
	/// absent — an unmarked assembly uses the legacy <c>cb_*</c>/<c>Get*Handler ()</c> shape.
	/// </summary>
	public int CallbackFormatVersion { get; private set; } = JavaPeerCallbackFormat.ConnectorDelegates;

	/// <summary>
	/// True when the assembly's <c>n_*</c> binding callbacks are <c>[UnmanagedCallersOnly]</c> and
	/// therefore have no <c>Get*Handler ()</c> connector method to bind through. RegisterNatives
	/// must point at those callbacks directly rather than at a generated managed-calling wrapper.
	/// </summary>
	public bool UsesUnmanagedCallersOnlyCallbacks =>
		CallbackFormatVersion == JavaPeerCallbackFormat.UnmanagedCallersOnlyCallbacks;

	/// <summary>
	/// Maps forwarded managed type names to the target assembly simple name.
	/// </summary>
	public Dictionary<string, string> ForwardedTypeAssemblies { get; } = new (StringComparer.Ordinal);

	AssemblyIndex (PEReader peReader, MetadataReader reader, string assemblyName, string assemblyPath)
	{
		this.peReader = peReader;
		this.customAttributeTypeProvider = new CustomAttributeTypeProvider (reader);
		typeFullNames = new string? [reader.TypeDefinitions.Count + 1];
		typeReferenceFullNames = new string? [reader.TypeReferences.Count + 1];
		typeReferenceAssemblyNames = new string? [reader.TypeReferences.Count + 1];
		assemblyReferenceNames = new string? [reader.AssemblyReferences.Count + 1];
		classTypeDefinitions = new TypeRefData? [reader.TypeDefinitions.Count + 1];
		valueTypeDefinitions = new TypeRefData? [reader.TypeDefinitions.Count + 1];
		classTypeReferences = new TypeRefData? [reader.TypeReferences.Count + 1];
		valueTypeReferences = new TypeRefData? [reader.TypeReferences.Count + 1];
		Reader = reader;
		AssemblyName = assemblyName;
		MetadataAssemblyName = reader.GetString (reader.GetAssemblyDefinition ().Name);
		AssemblyPath = assemblyPath;
		TypeRefSignatureProvider = new TypeRefSignatureTypeProvider (this);
	}

	public static AssemblyIndex Create (PEReader peReader, string assemblyName, string assemblyPath = "")
	{
		var reader = peReader.GetMetadataReader ();
		var index = new AssemblyIndex (peReader, reader, assemblyName, assemblyPath);
		index.Build ();
		return index;
	}

	void Build ()
	{
		foreach (var exportedTypeHandle in Reader.ExportedTypes) {
			var exportedType = Reader.GetExportedType (exportedTypeHandle);
			var fullName = GetExportedTypeFullName (exportedType);
			ExportedTypeNames.Add (fullName);
			var forwardedAssemblyName = GetForwardedAssemblyName (exportedType);
			if (forwardedAssemblyName is not null) {
				ForwardedTypeAssemblies [fullName] = forwardedAssemblyName;
			}
		}

		ReadAssemblyMetadata ();

		foreach (var typeHandle in Reader.TypeDefinitions) {
			var typeDef = Reader.GetTypeDefinition (typeHandle);

			var fullName = GetTypeFullName (typeHandle);
			if (fullName.Length == 0) {
				continue;
			}

			TypesByFullName [fullName] = typeHandle;

			var (registerInfo, attrInfo) = ParseAttributes (typeDef);

			if (attrInfo is not null) {
				AttributesByType [typeHandle] = attrInfo;
			}

			if (registerInfo is not null) {
				RegisterInfoByType [typeHandle] = registerInfo;
			}
		}

		string GetExportedTypeFullName (ExportedType exportedType)
		{
			var name = Reader.GetString (exportedType.Name);
			if (exportedType.Implementation.Kind == HandleKind.ExportedType) {
				var declaringType = Reader.GetExportedType ((ExportedTypeHandle) exportedType.Implementation);
				return MetadataTypeNameResolver.JoinNestedTypeName (GetExportedTypeFullName (declaringType), name);
			}
			var ns = Reader.GetString (exportedType.Namespace);
			return MetadataTypeNameResolver.JoinNamespaceAndName (ns, name);
		}

		string? GetForwardedAssemblyName (ExportedType exportedType)
		{
			if (exportedType.Implementation.Kind == HandleKind.AssemblyReference) {
				var assemblyReference = Reader.GetAssemblyReference ((AssemblyReferenceHandle) exportedType.Implementation);
				return Reader.GetString (assemblyReference.Name);
			}
			if (exportedType.Implementation.Kind == HandleKind.ExportedType) {
				return GetForwardedAssemblyName (Reader.GetExportedType ((ExportedTypeHandle) exportedType.Implementation));
			}
			return null;
		}
	}

	(RegisterInfo? register, TypeAttributeInfo? attrs) ParseAttributes (TypeDefinition typeDef)
	{
		RegisterInfo? registerInfo = null;
		TypeAttributeInfo? attrInfo = null;

		// Collect intent filters and metadata separately to avoid ordering issues:
		// if [IntentFilter] appears before [Activity], we must not create attrInfo
		// with the wrong AttributeName.
		List<IntentFilterInfo>? intentFilters = null;
		List<MetaDataInfo>? metaData = null;
		List<PropertyInfo>? properties = null;
		List<UsesLibraryInfo>? usesLibraries = null;
		List<GrantUriPermissionInfo>? grantUriPermissions = null;
		Dictionary<string, object?>? layoutProperties = null;

		foreach (var caHandle in typeDef.GetCustomAttributes ()) {
			var ca = Reader.GetCustomAttribute (caHandle);
			var attrName = GetCustomAttributeName (ca);

			if (attrName is null) {
				continue;
			}

			if (IsCustomAttributeMatch (ca, Reader, "Android.Runtime", "RegisterAttribute")) {
				registerInfo = ParseRegisterAttribute (ca);
				registerInfo = registerInfo with { JniName = registerInfo.JniName.Replace ('.', '/') };
			} else if (IsCustomAttributeMatch (ca, Reader, "Java.Interop", "JniTypeSignatureAttribute")) {
				registerInfo = ParseJniTypeSignatureAttribute (ca);
			} else if (IsKnownComponentAttribute (attrName) &&
			           IsCustomAttributeMatch (ca, Reader,
			               attrName is "BroadcastReceiverAttribute" or "ContentProviderAttribute" ? "Android.Content" : "Android.App",
			               attrName)) {
				if (attrInfo is null || !attrInfo.IsComponentAttribute) {
					var jniName = attrInfo?.JniName;
					attrInfo = CreateTypeAttributeInfo (attrName);
					attrInfo.JniName = jniName;
				}
				var value = DecodeAttribute (ca);

				if (attrName == "ContentProviderAttribute") {
					AddContentProviderAuthorities (value, attrInfo.Properties);
				}

				// Capture all named properties
				foreach (var named in value.NamedArguments) {
					if (named.Name is not null) {
						attrInfo.Properties [named.Name] = GetComponentPropertyValue (named.Name, named.Value);
					}
				}

				var name = TryGetNameFromDecodedAttribute (value);
				if (name is not null) {
					attrInfo.JniName = name.Replace ('.', '/');
				}
				if (attrInfo is ApplicationAttributeInfo applicationAttributeInfo) {
					if (TryGetNamedArgument<string> (value, "BackupAgent", out var backupAgent)) {
						applicationAttributeInfo.BackupAgent = backupAgent;
					}
					if (TryGetNamedArgument<string> (value, "ManageSpaceActivity", out var manageSpace)) {
						applicationAttributeInfo.ManageSpaceActivity = manageSpace;
					}
				}
			} else if (IsCustomAttributeMatch (ca, Reader, "Android.App", "IntentFilterAttribute")) {
				intentFilters ??= new List<IntentFilterInfo> ();
				intentFilters.Add (ParseIntentFilterAttribute (ca));
			} else if (IsCustomAttributeMatch (ca, Reader, "Android.App", "MetaDataAttribute")) {
				metaData ??= new List<MetaDataInfo> ();
				var (mdName, mdProps) = ParseNameAndProperties (ca);
				metaData.Add (CreateMetaDataInfo (mdName, mdProps));
			} else if (IsCustomAttributeMatch (ca, Reader, "Android.App", "PropertyAttribute")) {
				properties ??= new List<PropertyInfo> ();
				var (propertyName, propertyProps) = ParseNameAndProperties (ca);
				properties.Add (CreatePropertyInfo (propertyName, propertyProps));
			} else if (IsCustomAttributeMatch (ca, Reader, "Android.App", "UsesLibraryAttribute")) {
				usesLibraries ??= new List<UsesLibraryInfo> ();
				var (libraryName, libraryProps) = ParseNameAndProperties (ca);
				usesLibraries.Add (CreateUsesLibraryInfo (libraryName, libraryProps));
			} else if (IsCustomAttributeMatch (ca, Reader, "Android.Content", "GrantUriPermissionAttribute")) {
				grantUriPermissions ??= new List<GrantUriPermissionInfo> ();
				var (_, grantProps) = ParseNameAndProperties (ca);
				grantUriPermissions.Add (new GrantUriPermissionInfo {
					Path = grantProps.TryGetValue ("Path", out var path) && path is string pathValue ? pathValue : null,
					PathPattern = grantProps.TryGetValue ("PathPattern", out var pattern) && pattern is string patternValue ? patternValue : null,
					PathPrefix = grantProps.TryGetValue ("PathPrefix", out var prefix) && prefix is string prefixValue ? prefixValue : null,
				});
			} else if (IsCustomAttributeMatch (ca, Reader, "Android.App", "LayoutAttribute")) {
				layoutProperties = ParseLayoutAttribute (ca);
			} else if (attrInfo is null && ImplementsJniNameProviderAttribute (ca)) {
				// Custom attribute implementing IJniNameProviderAttribute (e.g., user-defined [CustomJniName])
				var name = TryGetNameProperty (ca);
				if (name is not null) {
					attrInfo = new TypeAttributeInfo (attrName) {
						IsComponentAttribute = false,
						JniName = name.Replace ('.', '/'),
					};
				}
			}
		}

		// Attach collected intent filters and metadata to the component attribute
		if (attrInfo is not null) {
			if (intentFilters is not null) {
				attrInfo.IntentFilters.AddRange (intentFilters);
			}
			if (metaData is not null) {
				attrInfo.MetaData.AddRange (metaData);
			}
			if (properties is not null) {
				attrInfo.ManifestProperties.AddRange (properties);
			}
			if (usesLibraries is not null) {
				attrInfo.UsesLibraries.AddRange (usesLibraries);
			}
			if (grantUriPermissions is not null) {
				attrInfo.GrantUriPermissions.AddRange (grantUriPermissions);
			}
			if (layoutProperties is not null) {
				attrInfo.LayoutProperties = layoutProperties;
			}
		}

		return (registerInfo, attrInfo);
	}

	internal string GetTypeFullName (TypeDefinitionHandle handle)
	{
		int row = MetadataTokens.GetRowNumber (handle);
		var fullName = typeFullNames [row];
		if (fullName is not null) {
			return fullName;
		}

		var typeDef = Reader.GetTypeDefinition (handle);
		var name = Reader.GetString (typeDef.Name);
		if (typeDef.IsNested) {
			fullName = MetadataTypeNameResolver.JoinNestedTypeName (GetTypeFullName (typeDef.GetDeclaringType ()), name);
		} else {
			fullName = MetadataTypeNameResolver.JoinNamespaceAndName (Reader.GetString (typeDef.Namespace), name);
		}
		typeFullNames [row] = fullName;
		return fullName;
	}

	internal TypeRefData GetTypeRef (TypeDefinitionHandle handle, byte rawTypeKind)
	{
		var cache = rawTypeKind == ElementTypeValueType ? valueTypeDefinitions : classTypeDefinitions;
		int row = MetadataTokens.GetRowNumber (handle);
		var type = cache [row];
		if (type is not null) {
			return type;
		}

		type = new TypeRefData {
			ManagedTypeName = GetTypeFullName (handle),
			AssemblyName = AssemblyName,
			IsValueType = rawTypeKind == ElementTypeValueType,
		};
		cache [row] = type;
		return type;
	}

	internal TypeRefData GetTypeRef (TypeReferenceHandle handle, byte rawTypeKind)
	{
		var cache = rawTypeKind == ElementTypeValueType ? valueTypeReferences : classTypeReferences;
		int row = MetadataTokens.GetRowNumber (handle);
		var type = cache [row];
		if (type is not null) {
			return type;
		}

		type = new TypeRefData {
			ManagedTypeName = GetTypeReferenceFullName (handle),
			AssemblyName = GetTypeReferenceAssemblyName (handle),
			IsValueType = rawTypeKind == ElementTypeValueType,
		};
		cache [row] = type;
		return type;
	}

	string GetTypeReferenceFullName (TypeReferenceHandle handle)
	{
		int row = MetadataTokens.GetRowNumber (handle);
		var fullName = typeReferenceFullNames [row];
		if (fullName is not null) {
			return fullName;
		}

		var typeRef = Reader.GetTypeReference (handle);
		var name = Reader.GetString (typeRef.Name);
		fullName = typeRef.ResolutionScope.Kind == HandleKind.TypeReference
			? MetadataTypeNameResolver.JoinNestedTypeName (GetTypeReferenceFullName ((TypeReferenceHandle) typeRef.ResolutionScope), name)
			: MetadataTypeNameResolver.JoinNamespaceAndName (Reader.GetString (typeRef.Namespace), name);
		typeReferenceFullNames [row] = fullName;
		return fullName;
	}

	string GetTypeReferenceAssemblyName (TypeReferenceHandle handle)
	{
		int row = MetadataTokens.GetRowNumber (handle);
		var assemblyName = typeReferenceAssemblyNames [row];
		if (assemblyName is not null) {
			return assemblyName;
		}

		var typeRef = Reader.GetTypeReference (handle);
		if (typeRef.ResolutionScope.Kind == HandleKind.TypeReference) {
			assemblyName = GetTypeReferenceAssemblyName ((TypeReferenceHandle) typeRef.ResolutionScope);
		} else if (typeRef.ResolutionScope.Kind == HandleKind.AssemblyReference) {
			var assemblyHandle = (AssemblyReferenceHandle) typeRef.ResolutionScope;
			int assemblyRow = MetadataTokens.GetRowNumber (assemblyHandle);
			assemblyName = assemblyReferenceNames [assemblyRow];
			if (assemblyName is null) {
				assemblyName = Reader.GetString (Reader.GetAssemblyReference (assemblyHandle).Name);
				assemblyReferenceNames [assemblyRow] = assemblyName;
			}
		} else {
			assemblyName = AssemblyName;
		}

		typeReferenceAssemblyNames [row] = assemblyName;
		return assemblyName;
	}

	internal string? GetCustomAttributeName (CustomAttribute ca)
	{
		if (customAttributeNames.TryGetValue (ca.Constructor, out var name)) {
			return name;
		}

		name = GetCustomAttributeName (ca, Reader);
		customAttributeNames.Add (ca.Constructor, name);
		return name;
	}

	static readonly HashSet<string> KnownComponentAttributes = new (StringComparer.Ordinal) {
		"ActivityAttribute",
		"ServiceAttribute",
		"BroadcastReceiverAttribute",
		"ContentProviderAttribute",
		"ApplicationAttribute",
		"InstrumentationAttribute",
	};

	static TypeAttributeInfo CreateTypeAttributeInfo (string attrName) => attrName switch {
		"ApplicationAttribute" => new ApplicationAttributeInfo (),
		"InstrumentationAttribute" => new InstrumentationAttributeInfo (),
		_ => new TypeAttributeInfo (attrName),
	};

	static bool IsKnownComponentAttribute (string attrName) => KnownComponentAttributes.Contains (attrName);

	/// <summary>
	/// Checks whether a custom attribute's type implements <c>Java.Interop.IJniNameProviderAttribute</c>.
	/// Only works for attributes defined in the assembly being scanned (MethodDefinition constructors).
	/// </summary>
	bool ImplementsJniNameProviderAttribute (CustomAttribute ca)
	{
		if (ca.Constructor.Kind != HandleKind.MethodDefinition) {
			return false;
		}
		var methodDef = Reader.GetMethodDefinition ((MethodDefinitionHandle)ca.Constructor);
		var typeDef = Reader.GetTypeDefinition (methodDef.GetDeclaringType ());
		foreach (var implHandle in typeDef.GetInterfaceImplementations ()) {
			var impl = Reader.GetInterfaceImplementation (implHandle);
			if (impl.Interface.Kind == HandleKind.TypeReference) {
				var typeRef = Reader.GetTypeReference ((TypeReferenceHandle)impl.Interface);
				if (Reader.StringComparer.Equals (typeRef.Name, "IJniNameProviderAttribute") &&
				    Reader.StringComparer.Equals (typeRef.Namespace, "Java.Interop")) {
					return true;
				}
			} else if (impl.Interface.Kind == HandleKind.TypeDefinition) {
				var ifaceDef = Reader.GetTypeDefinition ((TypeDefinitionHandle)impl.Interface);
				if (Reader.StringComparer.Equals (ifaceDef.Name, "IJniNameProviderAttribute") &&
				    Reader.StringComparer.Equals (ifaceDef.Namespace, "Java.Interop")) {
					return true;
				}
			}
		}
		return false;
	}

	/// <summary>
	/// Reads assembly-level metadata that affects duplicate assembly handling.
	/// </summary>
	void ReadAssemblyMetadata ()
	{
		if (!Reader.IsAssembly) {
			return;
		}

		bool callbackFormatRead = false;
		foreach (var caHandle in Reader.GetAssemblyDefinition ().GetCustomAttributes ()) {
			var ca = Reader.GetCustomAttribute (caHandle);
			if (IsCustomAttributeMatch (ca, Reader, "System.Runtime.CompilerServices", "ReferenceAssemblyAttribute")) {
				IsReferenceAssembly = true;
				continue;
			}
			if (!IsCustomAttributeMatch (ca, Reader, "Java.Interop", "JavaPeerCallbackFormatAttribute")) {
				continue;
			}
			if (callbackFormatRead) {
				continue;
			}

			var value = ca.DecodeValue (customAttributeTypeProvider);
			if (value.FixedArguments.Length != 1 || value.FixedArguments [0].Value is not int version) {
				throw new NotSupportedException (
					$"Assembly '{AssemblyName}' declares a Java peer callback format attribute without a supported integer version.");
			}
			if (version != JavaPeerCallbackFormat.ConnectorDelegates &&
			    version != JavaPeerCallbackFormat.UnmanagedCallersOnlyCallbacks) {
				throw new NotSupportedException (
					$"Assembly '{AssemblyName}' declares unsupported Java peer callback format version '{version}'. " +
					$"Supported versions are '{JavaPeerCallbackFormat.ConnectorDelegates}' and '{JavaPeerCallbackFormat.UnmanagedCallersOnlyCallbacks}'.");
			}
			CallbackFormatVersion = version;
			callbackFormatRead = true;
		}
	}

	IReadOnlyList<string> BuildCallbackMetadata (IReadOnlySet<(string Assembly, string Type)> callbackTypes)
	{
		var entries = new List<string> ();
		foreach (var typeHandle in Reader.TypeDefinitions) {
			var typeDef = Reader.GetTypeDefinition (typeHandle);
			var typeName = GetTypeFullName (typeHandle);
			if (!callbackTypes.Contains ((MetadataAssemblyName, typeName)))
				continue;

			if (RegisterInfoByType.TryGetValue (typeHandle, out var typeRegister)) {
				entries.Add (CreateCallbackMetadataEntry ("type", typeName, null, null, typeRegister));
			}

			foreach (var methodHandle in typeDef.GetMethods ()) {
				var methodDef = Reader.GetMethodDefinition (methodHandle);
				var methodName = Reader.GetString (methodDef.Name);
				var signature = methodDef.DecodeSignature (SignatureTypeProvider.Instance, genericContext: null);
				bool isJniCallback = methodName.StartsWith ("n_", StringComparison.Ordinal) &&
					(methodDef.Attributes & System.Reflection.MethodAttributes.Static) != 0 &&
					signature.ParameterTypes.Length >= 2 &&
					signature.ParameterTypes [0] == "System.IntPtr" && signature.ParameterTypes [1] == "System.IntPtr";
				RegisterInfo? register = null;
				bool isUnmanagedCallersOnly = false;
				List<string>? registrationAttributes = null;
				foreach (var attributeHandle in methodDef.GetCustomAttributes ()) {
					var attribute = Reader.GetCustomAttribute (attributeHandle);
					var attributeName = GetCustomAttributeName (attribute);
					if (attributeName == "RegisterAttribute" && register is null) {
						register = ParseRegisterAttribute (attribute);
					}
					if (attributeName == "RegisterAttribute" ||
					    attributeName == "JniConstructorSignatureAttribute" ||
					    IsCustomAttributeMatch (attribute, Reader, "Java.Interop", "ExportAttribute") ||
					    IsCustomAttributeMatch (attribute, Reader, "Java.Interop", "ExportFieldAttribute")) {
						registrationAttributes ??= new List<string> ();
						registrationAttributes.Add ($"{attributeName}:{Convert.ToHexString (Reader.GetBlobBytes (attribute.Value))}");
					}
					if (IsCustomAttributeMatch (attribute, Reader, "System.Runtime.InteropServices", "UnmanagedCallersOnlyAttribute")) {
						isUnmanagedCallersOnly = true;
					}
				}

				if (register is null && registrationAttributes is null && !isJniCallback) {
					continue;
				}

				registrationAttributes?.Sort (StringComparer.Ordinal);
				var parameterAttributes = new List<string> ();
				foreach (var parameterHandle in methodDef.GetParameters ()) {
					var parameter = Reader.GetParameter (parameterHandle);
					foreach (var attributeHandle in parameter.GetCustomAttributes ()) {
						var attribute = Reader.GetCustomAttribute (attributeHandle);
						if (!IsCustomAttributeMatch (attribute, Reader, "Java.Interop", "ExportParameterAttribute")) {
							continue;
						}
						parameterAttributes.Add (
							$"{parameter.SequenceNumber.ToString (CultureInfo.InvariantCulture)}:{Convert.ToHexString (Reader.GetBlobBytes (attribute.Value))}");
					}
				}
				parameterAttributes.Sort (StringComparer.Ordinal);
				var signatureText = string.Join (":",
					signature.Header.RawValue.ToString (CultureInfo.InvariantCulture),
					signature.GenericParameterCount.ToString (CultureInfo.InvariantCulture),
					signature.ReturnType,
					string.Join (",", signature.ParameterTypes));
				entries.Add (CreateCallbackMetadataEntry (
					"method",
					typeName,
					methodName,
					signatureText,
					register,
					((int) methodDef.Attributes).ToString (CultureInfo.InvariantCulture),
					$"{isUnmanagedCallersOnly}:{(isJniCallback ? ClassifyCallback (methodHandle).IsProtected : false)}",
					registrationAttributes is null ? null : string.Join (",", registrationAttributes),
					parameterAttributes.Count == 0 ? null : string.Join (",", parameterAttributes)));
			}

			foreach (var propertyHandle in typeDef.GetProperties ()) {
				var property = Reader.GetPropertyDefinition (propertyHandle);
				foreach (var attributeHandle in property.GetCustomAttributes ()) {
					var attribute = Reader.GetCustomAttribute (attributeHandle);
					if (GetCustomAttributeName (attribute) != "RegisterAttribute") {
						continue;
					}
					entries.Add (CreateCallbackMetadataEntry (
						"property",
						typeName,
						Reader.GetString (property.Name),
						null,
						ParseRegisterAttribute (attribute)));
					break;
				}
			}
		}
		entries.Sort (StringComparer.Ordinal);
		return entries;
	}

	internal IReadOnlyList<string> GetCallbackMetadata (IReadOnlySet<(string Assembly, string Type)> callbackTypes)
		=> callbackMetadata ??= BuildCallbackMetadata (callbackTypes);

	static string CreateCallbackMetadataEntry (
		string kind,
		string typeName,
		string? memberName,
		string? signature,
		RegisterInfo? register,
		string? methodAttributes = null,
		string? isUnmanagedCallersOnly = null,
		string? registrationAttributes = null,
		string? parameterAttributes = null)
	{
		var builder = new StringBuilder ();
		AppendField (builder, kind);
		AppendField (builder, typeName);
		AppendField (builder, memberName);
		AppendField (builder, signature);
		AppendField (builder, register?.JniName);
		AppendField (builder, register?.Signature);
		AppendField (builder, register?.Connector);
		AppendField (builder, register?.DoNotGenerateAcw.ToString ());
		AppendField (builder, register?.IsFromJniTypeSignature.ToString ());
		AppendField (builder, register?.IsArrayType.ToString ());
		AppendField (builder, register?.InvokerTypeName);
		AppendField (builder, methodAttributes);
		AppendField (builder, isUnmanagedCallersOnly);
		AppendField (builder, registrationAttributes);
		AppendField (builder, parameterAttributes);
		return builder.ToString ();
	}

	static void AppendField (StringBuilder builder, string? value)
	{
		builder.Append (value?.Length ?? -1);
		builder.Append (':');
		builder.Append (value);
	}

	internal static string? GetCustomAttributeName (CustomAttribute ca, MetadataReader reader)
	{
		if (ca.Constructor.Kind == HandleKind.MemberReference) {
			var memberRef = reader.GetMemberReference ((MemberReferenceHandle)ca.Constructor);
			if (memberRef.Parent.Kind == HandleKind.TypeReference) {
				var typeRef = reader.GetTypeReference ((TypeReferenceHandle)memberRef.Parent);
				return reader.GetString (typeRef.Name);
			}
		} else if (ca.Constructor.Kind == HandleKind.MethodDefinition) {
			var methodDef = reader.GetMethodDefinition ((MethodDefinitionHandle)ca.Constructor);
			var declaringType = reader.GetTypeDefinition (methodDef.GetDeclaringType ());
			return reader.GetString (declaringType.Name);
		}
		return null;
	}

	internal static bool IsCustomAttributeMatch (CustomAttribute ca, MetadataReader reader, string attributeNamespace, string attributeName)
	{
		if (ca.Constructor.Kind == HandleKind.MemberReference) {
			var memberRef = reader.GetMemberReference ((MemberReferenceHandle)ca.Constructor);
			if (memberRef.Parent.Kind == HandleKind.TypeReference) {
				return IsTypeReferenceMatch (reader.GetTypeReference ((TypeReferenceHandle)memberRef.Parent), reader, attributeNamespace, attributeName);
			}
			if (memberRef.Parent.Kind == HandleKind.TypeDefinition) {
				return IsTypeDefinitionMatch (reader.GetTypeDefinition ((TypeDefinitionHandle)memberRef.Parent), reader, attributeNamespace, attributeName);
			}
		} else if (ca.Constructor.Kind == HandleKind.MethodDefinition) {
			var methodDef = reader.GetMethodDefinition ((MethodDefinitionHandle)ca.Constructor);
			var declaringType = reader.GetTypeDefinition (methodDef.GetDeclaringType ());
			return IsTypeDefinitionMatch (declaringType, reader, attributeNamespace, attributeName);
		}
		return false;
	}

	static bool IsTypeReferenceMatch (TypeReference typeRef, MetadataReader reader, string typeNamespace, string typeName) =>
		reader.StringComparer.Equals (typeRef.Name, typeName) &&
		reader.StringComparer.Equals (typeRef.Namespace, typeNamespace);

	static bool IsTypeDefinitionMatch (TypeDefinition typeDef, MetadataReader reader, string typeNamespace, string typeName) =>
		reader.StringComparer.Equals (typeDef.Name, typeName) &&
		reader.StringComparer.Equals (typeDef.Namespace, typeNamespace);

	internal RegisterInfo ParseRegisterAttribute (CustomAttribute ca)
	{
		// RegisterAttribute has only string constructor arguments and bool/int/string
		// named properties. Reading that stable shape directly avoids the generic
		// custom-attribute decoder's arrays and boxed values for every Java method.
		var reader = Reader.GetBlobReader (ca.Value);
		if (reader.ReadUInt16 () != 1) {
			throw new BadImageFormatException ("Invalid custom attribute prolog.");
		}

		int parameterCount = GetConstructorParameterCount (ca.Constructor);
		if (parameterCount > 3) {
			return ParseRegisterInfo (DecodeAttribute (ca));
		}
		string jniName = parameterCount > 0 ? reader.ReadSerializedString () ?? "" : "";
		string? signature = parameterCount > 1 ? reader.ReadSerializedString () : null;
		string? connector = parameterCount > 2 ? reader.ReadSerializedString () : null;

		bool doNotGenerateAcw = false;
		int namedArgumentCount = reader.ReadUInt16 ();
		for (int i = 0; i < namedArgumentCount; i++) {
			reader.ReadByte ();
			var typeCode = (SerializationTypeCode) reader.ReadByte ();
			var name = reader.ReadSerializedString ();
			switch (typeCode) {
			case SerializationTypeCode.Boolean:
				bool value = reader.ReadByte () != 0;
				if (name == "DoNotGenerateAcw") {
					doNotGenerateAcw = value;
				}
				break;
			case SerializationTypeCode.Int32:
				reader.ReadInt32 ();
				break;
			case SerializationTypeCode.String:
				reader.ReadSerializedString ();
				break;
			default:
				return ParseRegisterInfo (DecodeAttribute (ca));
			}
		}

		return new RegisterInfo {
			JniName = jniName,
			Signature = signature,
			Connector = connector,
			DoNotGenerateAcw = doNotGenerateAcw,
		};
	}

	int GetConstructorParameterCount (EntityHandle constructor)
	{
		if (constructorParameterCounts.TryGetValue (constructor, out int count)) {
			return count;
		}

		BlobHandle signature = constructor.Kind switch {
			HandleKind.MemberReference => Reader.GetMemberReference ((MemberReferenceHandle) constructor).Signature,
			HandleKind.MethodDefinition => Reader.GetMethodDefinition ((MethodDefinitionHandle) constructor).Signature,
			_ => default,
		};
		if (signature.IsNil) {
			return 0;
		}

		var reader = Reader.GetBlobReader (signature);
		var header = reader.ReadSignatureHeader ();
		if (header.IsGeneric) {
			reader.ReadCompressedInteger ();
		}
		count = reader.ReadCompressedInteger ();
		constructorParameterCounts.Add (constructor, count);
		return count;
	}

	internal RegisterInfo ParseJniTypeSignatureAttribute (CustomAttribute ca)
	{
		var value = DecodeAttribute (ca);

		string jniName = "";
		bool doNotGenerateAcw = false;

		if (value.FixedArguments.Length > 0) {
			jniName = (string?)value.FixedArguments [0].Value ?? "";
		}

		if (TryGetNamedArgument<bool> (value, "GenerateJavaPeer", out var generateJavaPeer)) {
			doNotGenerateAcw = !generateJavaPeer;
		}

		var isArrayType = TryGetNamedArgument<int> (value, "ArrayRank", out var rank) && rank > 0;
		TryGetNamedArgument<string> (value, "InvokerType", out var invokerTypeName);

		return new RegisterInfo {
			JniName = jniName.Replace ('.', '/'),
			DoNotGenerateAcw = doNotGenerateAcw,
			IsFromJniTypeSignature = true,
			IsArrayType = isArrayType,
			InvokerTypeName = invokerTypeName,
		};
	}

	internal CustomAttributeValue<string> DecodeAttribute (CustomAttribute ca)
	{
		return ca.DecodeValue (customAttributeTypeProvider);
	}

	RegisterInfo ParseRegisterInfo (CustomAttributeValue<string> value)
	{

		string jniName = "";
		string? signature = null;
		string? connector = null;
		bool doNotGenerateAcw = false;

		if (value.FixedArguments.Length > 0) {
			jniName = (string?)value.FixedArguments [0].Value ?? "";
		}
		if (value.FixedArguments.Length > 1) {
			signature = (string?)value.FixedArguments [1].Value;
		}
		if (value.FixedArguments.Length > 2) {
			connector = (string?)value.FixedArguments [2].Value;
		}

		if (TryGetNamedArgument<bool> (value, "DoNotGenerateAcw", out var doNotGenerateAcwValue)) {
			doNotGenerateAcw = doNotGenerateAcwValue;
		}

		return new RegisterInfo {
			JniName = jniName,
			Signature = signature,
			Connector = connector,
			DoNotGenerateAcw = doNotGenerateAcw,
		};
	}

	string? TryGetTypeProperty (CustomAttribute ca, string propertyName)
	{
		var value = DecodeAttribute (ca);
		if (TryGetNamedArgument<string> (value, propertyName, out var typeName) && !string.IsNullOrEmpty (typeName)) {
			return typeName;
		}
		return null;
	}

	string? TryGetNameProperty (CustomAttribute ca)
	{
		var name = TryGetTypeProperty (ca, "Name");
		if (!string.IsNullOrEmpty (name)) {
			return name;
		}

		var value = DecodeAttribute (ca);
		return TryGetNameFromDecodedAttribute (value);
	}

	static string? TryGetNameFromDecodedAttribute (CustomAttributeValue<string> value)
	{
		if (TryGetNamedArgument<string> (value, "Name", out var name) && !string.IsNullOrEmpty (name)) {
			return name;
		}

		// Fall back to first constructor argument (e.g., [CustomJniName("...")])
		if (value.FixedArguments.Length > 0 && value.FixedArguments [0].Value is string ctorName && !string.IsNullOrEmpty (ctorName)) {
			return ctorName;
		}

		return null;
	}

	Dictionary<string, object?> ParseLayoutAttribute (CustomAttribute ca)
	{
		var value = DecodeAttribute (ca);
		var properties = new Dictionary<string, object?> (StringComparer.Ordinal);
		foreach (var named in value.NamedArguments) {
			if (named.Name is not null) {
				properties [named.Name] = named.Value;
			}
		}
		return properties;
	}

	IntentFilterInfo ParseIntentFilterAttribute (CustomAttribute ca)
	{
		var value = DecodeAttribute (ca);

		// First ctor argument is string[] actions
		var actions = new List<string> ();
		if (value.FixedArguments.Length > 0 && value.FixedArguments [0].Value is IReadOnlyCollection<CustomAttributeTypedArgument<string>> actionArgs) {
			foreach (var arg in actionArgs) {
				if (arg.Value is string action) {
					actions.Add (action);
				}
			}
		}

		var categories = new List<string> ();
		// Categories is a string[] property — the SRM decoder sees it as
		// IReadOnlyCollection<CustomAttributeTypedArgument<string>>, not string.
		foreach (var named in value.NamedArguments) {
			if (named.Name == "Categories" && named.Value is IReadOnlyCollection<CustomAttributeTypedArgument<string>> catArgs) {
				foreach (var arg in catArgs) {
					if (arg.Value is string cat) {
						categories.Add (cat);
					}
				}
			}
		}

		var properties = new Dictionary<string, object?> (StringComparer.Ordinal);
		foreach (var named in value.NamedArguments) {
			if (named.Name is not null && named.Name != "Categories") {
				properties [named.Name] = TryGetStringArray (named.Value, out var strings) ? strings : named.Value;
			}
		}

		return new IntentFilterInfo {
			Actions = actions,
			Categories = categories,
			Properties = properties,
		};
	}

	static void AddContentProviderAuthorities (CustomAttributeValue<string> value, Dictionary<string, object?> properties)
	{
		if (value.FixedArguments.Length == 0) {
			return;
		}

		if (TryGetStringArray (value.FixedArguments [0].Value, out var authorities)) {
			properties ["Authorities"] = string.Join (";", authorities);
		}
	}

	static object? GetComponentPropertyValue (string name, object? value)
	{
		if (name == "Authorities" && TryGetStringArray (value, out var authorities)) {
			return string.Join (";", authorities);
		}

		return value;
	}

	static bool TryGetStringArray (object? value, [NotNullWhen (true)] out List<string>? strings)
	{
		if (value is IReadOnlyCollection<CustomAttributeTypedArgument<string>> args) {
			strings = new List<string> (args.Count);
			foreach (var arg in args) {
				if (arg.Value is string s) {
					strings.Add (s);
				}
			}
			return true;
		}

		strings = null;
		return false;
	}

	static bool TryGetNamedArgument<T> (CustomAttributeValue<string> value, string argumentName, [MaybeNullWhen (false)] out T argumentValue) where T : notnull
	{
		foreach (var named in value.NamedArguments) {
			if (named.Name == argumentName && named.Value is T typedValue) {
				argumentValue = typedValue;
				return true;
			}
		}
		argumentValue = default;
		return false;
	}

	/// <summary>
	/// Scans assembly-level custom attributes for manifest-related data.
	/// </summary>
	static readonly HashSet<string> KnownAssemblyAttributes = new (StringComparer.Ordinal) {
		"PermissionAttribute",
		"PermissionGroupAttribute",
		"PermissionTreeAttribute",
		"UsesPermissionAttribute",
		"UsesFeatureAttribute",
		"UsesLibraryAttribute",
		"UsesConfigurationAttribute",
		"MetaDataAttribute",
		"PropertyAttribute",
		"InstrumentationAttribute",
		"SupportsGLTextureAttribute",
		"ApplicationAttribute",
	};

	internal void ScanAssemblyAttributes (AssemblyManifestInfo info)
	{
		var asmDef = Reader.GetAssemblyDefinition ();
		foreach (var caHandle in asmDef.GetCustomAttributes ()) {
			var ca = Reader.GetCustomAttribute (caHandle);
			var attrName = GetCustomAttributeName (ca);
			if (attrName is null ||
			    !KnownAssemblyAttributes.Contains (attrName) ||
			    !IsCustomAttributeMatch (ca, Reader, "Android.App", attrName)) {
				continue;
			}

			var (name, props) = ParseNameAndProperties (ca);

			switch (attrName) {
			case "PermissionAttribute":
				info.Permissions.Add (new PermissionInfo { Name = name, Properties = props });
				break;
			case "PermissionGroupAttribute":
				info.PermissionGroups.Add (new PermissionGroupInfo { Name = name, Properties = props });
				break;
			case "PermissionTreeAttribute":
				info.PermissionTrees.Add (new PermissionTreeInfo { Name = name, Properties = props });
				break;
			case "UsesPermissionAttribute":
				info.UsesPermissions.Add (CreateUsesPermissionInfo (name, props));
				break;
			case "UsesFeatureAttribute":
				info.UsesFeatures.Add (CreateUsesFeatureInfo (name, props));
				break;
			case "UsesLibraryAttribute":
				info.UsesLibraries.Add (CreateUsesLibraryInfo (name, props));
				break;
			case "UsesConfigurationAttribute":
				info.UsesConfigurations.Add (CreateUsesConfigurationInfo (props));
				break;
			case "MetaDataAttribute":
				info.MetaData.Add (CreateMetaDataInfo (name, props));
				break;
			case "PropertyAttribute":
				info.Properties.Add (CreatePropertyInfo (name, props));
				break;
			case "InstrumentationAttribute":
				info.Instrumentations.Add (new InstrumentationInfo { Name = name, Properties = props });
				break;
			case "SupportsGLTextureAttribute":
				if (name.Length > 0) {
					info.SupportsGLTextures.Add (new SupportsGLTextureInfo { Name = name });
				}
				break;
			case "ApplicationAttribute":
				info.ApplicationAttributeCount++;
				info.ApplicationProperties ??= new Dictionary<string, object?> (StringComparer.Ordinal);
				foreach (var kvp in props) {
					info.ApplicationProperties [kvp.Key] = kvp.Value;
				}
				break;
			}
		}
	}

	(string name, Dictionary<string, object?> props) ParseNameAndProperties (CustomAttribute ca)
	{
		var value = DecodeAttribute (ca);
		string name = "";
		var props = new Dictionary<string, object?> (StringComparer.Ordinal);
		if (value.FixedArguments.Length > 0 && value.FixedArguments [0].Value is string ctorName) {
			name = ctorName;
		}
		// Handle 2-arg ctors like UsesLibrary(string, bool) — store extra ctor args in props
		for (int i = 1; i < value.FixedArguments.Length; i++) {
			if (value.FixedArguments [i].Value is bool boolVal) {
				props ["Required"] = boolVal;
			}
		}
		foreach (var named in value.NamedArguments) {
			if (named.Name == "Name" && named.Value is string n) {
				name = n;
			}
			if (named.Name is not null) {
				props [named.Name] = named.Value;
			}
		}
		return (name, props);
	}

	static UsesPermissionInfo CreateUsesPermissionInfo (string name, Dictionary<string, object?> props)
	{
		int? maxSdk = props.TryGetValue ("MaxSdkVersion", out var v) && v is int max ? max : null;
		string? flags = props.TryGetValue ("UsesPermissionFlags", out var f) && f is string s ? s : null;
		return new UsesPermissionInfo { Name = name, MaxSdkVersion = maxSdk, UsesPermissionFlags = flags };
	}

	static UsesFeatureInfo CreateUsesFeatureInfo (string name, Dictionary<string, object?> props)
	{
		var required = !props.TryGetValue ("Required", out var r) || r is not bool req || req;
		var glesVersion = props.TryGetValue ("GLESVersion", out var g) && g is int gles ? gles : 0;
		return new UsesFeatureInfo {
			Name = name.Length > 0 ? name : null,
			GLESVersion = glesVersion,
			Required = required,
			Version = props.TryGetValue ("Version", out var v) && v is int version ? version : null,
		};
	}

	static UsesLibraryInfo CreateUsesLibraryInfo (string name, Dictionary<string, object?> props)
	{
		var required = !props.TryGetValue ("Required", out var r) || r is not bool req || req;
		return new UsesLibraryInfo { Name = name, Required = required };
	}

	static UsesConfigurationInfo CreateUsesConfigurationInfo (Dictionary<string, object?> props)
	{
		return new UsesConfigurationInfo {
			ReqFiveWayNav = props.TryGetValue ("ReqFiveWayNav", out var v1) && v1 is bool b1 && b1,
			ReqHardKeyboard = props.TryGetValue ("ReqHardKeyboard", out var v2) && v2 is bool b2 && b2,
			ReqKeyboardType = props.TryGetValue ("ReqKeyboardType", out var v3) && v3 is string s3 ? s3 : null,
			ReqNavigation = props.TryGetValue ("ReqNavigation", out var v4) && v4 is string s4 ? s4 : null,
			ReqTouchScreen = props.TryGetValue ("ReqTouchScreen", out var v5) && v5 is string s5 ? s5 : null,
		};
	}

	static MetaDataInfo CreateMetaDataInfo (string name, Dictionary<string, object?> props)
	{
		return new MetaDataInfo {
			Name = name,
			Value = props.TryGetValue ("Value", out var v) && v is string val ? val : null,
			Resource = props.TryGetValue ("Resource", out var r) && r is string res ? res : null,
		};
	}

	static PropertyInfo CreatePropertyInfo (string name, Dictionary<string, object?> props)
	{
		return new PropertyInfo {
			Name = name,
			Value = props.TryGetValue ("Value", out var v) && v is string val ? val : null,
			Resource = props.TryGetValue ("Resource", out var r) && r is string res ? res : null,
		};
	}

	public void Dispose ()
	{
	}
}

/// <summary>
/// Parsed [Register] attribute data for a type or method.
/// </summary>
sealed record RegisterInfo
{
	public required string JniName { get; init; }
	public string? Signature { get; init; }
	public string? Connector { get; init; }
	public bool DoNotGenerateAcw { get; init; }
	public bool IsFromJniTypeSignature { get; init; }
	public bool IsArrayType { get; init; }
	public string? InvokerTypeName { get; init; }
}

/// <summary>
/// Parsed [Export] attribute data for a method.
/// </summary>
sealed record ExportInfo
{
	public IReadOnlyList<string>? ThrownNames { get; init; }
	public string? SuperArgumentsString { get; init; }
	public bool IsField { get; init; }
	public IReadOnlyList<ExportParameterKindInfo> ParameterKinds { get; init; } = [];
	public ExportParameterKindInfo ReturnKind { get; init; }
}

class TypeAttributeInfo (string attributeName)
{
	public string AttributeName { get; } = attributeName;
	public bool IsComponentAttribute { get; init; } = true;
	public string? JniName { get; set; }

	/// <summary>
	/// All named property values from the component attribute.
	/// </summary>
	public Dictionary<string, object?> Properties { get; } = new (StringComparer.Ordinal);

	/// <summary>
	/// Intent filters declared on this type via [IntentFilter] attributes.
	/// </summary>
	public List<IntentFilterInfo> IntentFilters { get; } = [];

	/// <summary>
	/// Metadata entries declared on this type via [MetaData] attributes.
	/// </summary>
	public List<MetaDataInfo> MetaData { get; } = [];
	public List<PropertyInfo> ManifestProperties { get; } = [];
	public List<UsesLibraryInfo> UsesLibraries { get; } = [];
	public List<GrantUriPermissionInfo> GrantUriPermissions { get; } = [];

	/// <summary>
	/// Named property values from a [Layout] attribute on this type, or null if none.
	/// Maps to the &lt;layout&gt; child element of the component in the manifest.
	/// </summary>
	public Dictionary<string, object?>? LayoutProperties { get; set; }
}

sealed class ApplicationAttributeInfo () : TypeAttributeInfo ("ApplicationAttribute")
{
	public string? BackupAgent { get; set; }
	public string? ManageSpaceActivity { get; set; }
}

sealed class InstrumentationAttributeInfo () : TypeAttributeInfo ("InstrumentationAttribute") { }
