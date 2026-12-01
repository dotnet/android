#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection.Metadata;

using Microsoft.Build.Utilities;
using Microsoft.Android.Tasks;

using Xamarin.Android.Tasks;

namespace Microsoft.Android.Tasks.JniRemapping
{
	/// <summary>
	/// Reads linked managed metadata to identify JNI mappings that still have managed consumers.
	/// This scanner never modifies or reconstructs the input assembly.
	/// </summary>
	static class JniRemappingAssemblyScanner
	{
		const string RegisterAttributeFullName = "Android.Runtime.RegisterAttribute";
		const string JniTypeSignatureAttributeFullName = "Java.Interop.JniTypeSignatureAttribute";
		const string JniMethodSignatureAttributeFullName = "Java.Interop.JniMethodSignatureAttribute";
		const string JniConstructorSignatureAttributeFullName = "Java.Interop.JniConstructorSignatureAttribute";

		public static void Scan (MetadataReader reader, R8Mapping mapping, JniTypeHierarchy hierarchy, TaskLoggingHelper log)
		{
			var ownerJniNames = new Dictionary<TypeDefinitionHandle, string?> ();
			foreach (TypeDefinitionHandle typeHandle in reader.TypeDefinitions) {
				ScanType (reader, mapping, hierarchy, log, ownerJniNames, typeHandle);
			}
		}

		static void ScanType (MetadataReader reader, R8Mapping mapping, JniTypeHierarchy hierarchy, TaskLoggingHelper log,
			Dictionary<TypeDefinitionHandle, string?> ownerJniNames, TypeDefinitionHandle typeHandle)
		{
			TypeDefinition type = reader.GetTypeDefinition (typeHandle);
			hierarchy.Add (
				GetFullName (reader, typeHandle),
				GetTypeJniName (reader, log, type.GetCustomAttributes ()),
				GetFullName (reader, type.BaseType));
			string? ownerJniName = ResolveOwnerJniName (reader, log, ownerJniNames, typeHandle);
			if (ownerJniName != null) {
				mapping.TryGetRenamedClass (ownerJniName, out _);
			}

			foreach (MethodDefinitionHandle methodHandle in type.GetMethods ()) {
				ScanMethod (reader, mapping, log, ownerJniName, methodHandle);
			}

			foreach (FieldDefinitionHandle fieldHandle in type.GetFields ()) {
				ScanFieldLikeMember (reader, mapping, log, ownerJniName, reader.GetFieldDefinition (fieldHandle).GetCustomAttributes ());
			}
			foreach (PropertyDefinitionHandle propertyHandle in type.GetProperties ()) {
				ScanFieldLikeMember (reader, mapping, log, ownerJniName, reader.GetPropertyDefinition (propertyHandle).GetCustomAttributes ());
			}
			foreach (EventDefinitionHandle eventHandle in type.GetEvents ()) {
				ScanFieldLikeMember (reader, mapping, log, ownerJniName, reader.GetEventDefinition (eventHandle).GetCustomAttributes ());
			}
		}

		static string? ResolveOwnerJniName (MetadataReader reader, TaskLoggingHelper log,
			Dictionary<TypeDefinitionHandle, string?> ownerJniNames, TypeDefinitionHandle typeHandle)
		{
			if (ownerJniNames.TryGetValue (typeHandle, out string? cached)) {
				return cached;
			}

			ownerJniNames [typeHandle] = null;
			TypeDefinition type = reader.GetTypeDefinition (typeHandle);
			string? result = GetTypeJniName (reader, log, type.GetCustomAttributes ());
			if (result == null) {
				TypeDefinitionHandle declaringType = type.GetDeclaringType ();
				if (!declaringType.IsNil) {
					result = ResolveOwnerJniName (reader, log, ownerJniNames, declaringType);
				}
			}
			ownerJniNames [typeHandle] = result;
			return result;
		}

		static string? GetFullName (MetadataReader reader, EntityHandle handle)
		{
			if (handle.IsNil) {
				return null;
			}
			switch (handle.Kind) {
			case HandleKind.TypeDefinition: {
				TypeDefinition type = reader.GetTypeDefinition ((TypeDefinitionHandle) handle);
				TypeDefinitionHandle declaringType = type.GetDeclaringType ();
				string name = reader.GetString (type.Name);
				return declaringType.IsNil
					? GetFullName (reader.GetString (type.Namespace), name)
					: $"{GetFullName (reader, declaringType)}/{name}";
			}
			case HandleKind.TypeReference: {
				TypeReference type = reader.GetTypeReference ((TypeReferenceHandle) handle);
				string name = reader.GetString (type.Name);
				return type.ResolutionScope.Kind == HandleKind.TypeReference
					? $"{GetFullName (reader, type.ResolutionScope)}/{name}"
					: GetFullName (reader.GetString (type.Namespace), name);
			}
			default:
				return null;
			}
		}

		static string GetFullName (string ns, string name) => ns.Length == 0 ? name : $"{ns}.{name}";

		static string? GetTypeJniName (MetadataReader reader, TaskLoggingHelper log, CustomAttributeHandleCollection attributes)
		{
			foreach (CustomAttributeHandle attributeHandle in attributes) {
				CustomAttribute attribute = reader.GetCustomAttribute (attributeHandle);
				string? name = reader.GetCustomAttributeFullName (attribute, log);
				if (name != RegisterAttributeFullName && name != JniTypeSignatureAttributeFullName) {
					continue;
				}
				var arguments = attribute.GetCustomAttributeArguments ().FixedArguments;
				if (arguments.Length > 0 && arguments [0].Value is string jniName && jniName.Length > 0) {
					return jniName;
				}
			}
			return null;
		}

		static void ScanMethod (MetadataReader reader, R8Mapping mapping, TaskLoggingHelper log,
			string? ownerJniName, MethodDefinitionHandle methodHandle)
		{
			if (ownerJniName == null) {
				return;
			}

			MethodDefinition method = reader.GetMethodDefinition (methodHandle);
			foreach (CustomAttributeHandle attributeHandle in method.GetCustomAttributes ()) {
				CustomAttribute attribute = reader.GetCustomAttribute (attributeHandle);
				string? name = reader.GetCustomAttributeFullName (attribute, log);
				if (name != RegisterAttributeFullName && name != JniMethodSignatureAttributeFullName &&
						name != JniConstructorSignatureAttributeFullName) {
					continue;
				}
				var arguments = attribute.GetCustomAttributeArguments ().FixedArguments;
				string? methodName;
				string? descriptor;
				switch (name) {
				case RegisterAttributeFullName:
				case JniMethodSignatureAttributeFullName:
					methodName = arguments.Length > 0 ? arguments [0].Value as string : null;
					descriptor = arguments.Length > 1 ? arguments [1].Value as string : null;
					break;
				case JniConstructorSignatureAttributeFullName:
					methodName = "<init>";
					descriptor = arguments.Length > 0 ? arguments [0].Value as string : null;
					break;
				default:
					continue;
				}

				if (methodName.IsNullOrEmpty ()) {
					continue;
				}
				if (descriptor != null && JniDescriptorText.IsValidMethodDescriptor (descriptor)) {
					JniDescriptorText.MethodDescriptorToJavaTypes (descriptor, out var parameterTypes, out string returnType);
					mapping.TryGetRenamedMethod (ownerJniName, R8Mapping.JniMemberNameToMappingName (methodName), parameterTypes, returnType, out _);
				} else {
					mapping.TryGetRenamedMethodByNameOnly (ownerJniName, R8Mapping.JniMemberNameToMappingName (methodName), out _);
				}
			}
		}

		static void ScanFieldLikeMember (MetadataReader reader, R8Mapping mapping, TaskLoggingHelper log,
			string? ownerJniName, CustomAttributeHandleCollection attributes)
		{
			if (ownerJniName == null) {
				return;
			}

			foreach (CustomAttributeHandle attributeHandle in attributes) {
				CustomAttribute attribute = reader.GetCustomAttribute (attributeHandle);
				if (reader.GetCustomAttributeFullName (attribute, log) != RegisterAttributeFullName) {
					continue;
				}
				var arguments = attribute.GetCustomAttributeArguments ().FixedArguments;
				if (arguments.Length > 0 && arguments [0].Value is string fieldName && fieldName.Length > 0) {
					mapping.RecordFieldAccess (ownerJniName, fieldName);
				}
			}
		}
	}

	/// <summary>
	/// Java superclass chains of bound types, reconstructed from managed base types across all
	/// scanned assemblies.
	/// </summary>
	sealed class JniTypeHierarchy
	{
		readonly Dictionary<string, string> managedToJni = new Dictionary<string, string> (StringComparer.Ordinal);
		readonly Dictionary<string, string> jniToManaged = new Dictionary<string, string> (StringComparer.Ordinal);
		readonly Dictionary<string, string> managedToBase = new Dictionary<string, string> (StringComparer.Ordinal);

		public void Add (string? managedName, string? jniName, string? baseManagedName)
		{
			if (managedName.IsNullOrEmpty ()) {
				return;
			}
			if (!jniName.IsNullOrEmpty ()) {
				managedToJni [managedName] = jniName;
				if (!jniToManaged.ContainsKey (jniName)) {
					jniToManaged [jniName] = managedName;
				}
			}
			if (!baseManagedName.IsNullOrEmpty ()) {
				managedToBase [managedName] = baseManagedName;
			}
		}

		public IEnumerable<string> GetBaseTypes (string jniName)
		{
			if (!jniToManaged.TryGetValue (jniName, out string? managedName)) {
				yield break;
			}
			var seen = new HashSet<string> (StringComparer.Ordinal) { managedName };
			while (managedToBase.TryGetValue (managedName, out string? baseName) && seen.Add (baseName)) {
				managedName = baseName;
				if (managedToJni.TryGetValue (managedName, out string? baseJniName) &&
						!string.Equals (baseJniName, jniName, StringComparison.Ordinal)) {
					jniName = baseJniName;
					yield return baseJniName;
				}
			}
		}
	}
}
