#nullable enable

using System;
using System.Collections.Concurrent;

namespace Java.Interop
{
	partial class JniPeerMembers {
	public sealed partial class JniStaticFields
	{
		internal JniStaticFields (JniPeerMembers members)
		{
			Members = members;
		}

		readonly JniPeerMembers                             Members;

		ConcurrentDictionary<string, JniFieldInfo>? staticFields;
		static JniType? javaLangClass;
		static JniMethodInfo? classGetField;
		static JniType? javaLangReflectField;
		static JniMethodInfo? fieldGetDeclaringClass;
		static JniType? noSuchFieldException;
		static JniType? noSuchFieldError;

		ConcurrentDictionary<string, JniFieldInfo> StaticFields => GetOrCreate (ref staticFields, 3);

		public JniFieldInfo GetFieldInfo (string encodedMember)
		{
			return GetOrAdd (
				StaticFields,
				encodedMember,
				static (member, fields) => {
					ReadOnlySpan<char> field, signature;
					JniPeerMembers.GetNameAndSignature (member, out field, out signature);
					return fields.GetFieldInfo (field, signature);
				},
				this,
				static field => field.StaticRedirect?.Dispose ());
		}

		JniFieldInfo GetFieldInfo (ReadOnlySpan<char> field, ReadOnlySpan<char> signature)
		{
			var newField = JniPeerMembers.GetReplacementFieldInfo (Members.JniPeerTypeName, field, signature);
			if (newField.HasValue) {
				var typeName     = newField.Value.TargetJniType ?? Members.JniPeerTypeName;
				var fieldName    = newField.Value.TargetJniFieldName is string name ? name.AsSpan () : field;
				var fieldSig     = newField.Value.TargetJniFieldSignature is string sig ? sig.AsSpan () : signature;

				JniType? t = new JniType (typeName);
				try {
					if (t.TryGetStaticField (fieldName, fieldSig, out var f)) {
						f.StaticRedirect = t;
						t = null;
						return f;
					}
				} finally {
					t?.Dispose ();
				}
			}
			if (Members.JniPeerType.TryGetStaticField (field, signature, out var originalField)) {
				if (TryGetInheritedStaticField (Members.JniPeerType.PeerReference, field, signature, originalField.ID, out var inheritedField) && inheritedField is JniFieldInfo inheritedFieldInfo) {
					return inheritedFieldInfo;
				}
				return originalField;
			}

			newField = JniPeerMembers.GetBaseReplacementFieldInfo (Members.ManagedPeerType, field, signature);
			if (newField.HasValue) {
				var typeName     = newField.Value.TargetJniType ?? Members.JniPeerTypeName;
				var fieldName    = newField.Value.TargetJniFieldName is string name ? name.AsSpan () : field;
				var fieldSig     = newField.Value.TargetJniFieldSignature is string sig ? sig.AsSpan () : signature;

				JniType? t = new JniType (typeName);
				try {
					if (t.TryGetStaticField (fieldName, fieldSig, out var f)) {
						f.StaticRedirect = t;
						t = null;
						return f;
					}
				} finally {
					t?.Dispose ();
				}
			}
			if (TryGetInheritedStaticField (Members.JniPeerType.PeerReference, field, signature, expectedFieldId: IntPtr.Zero, out var interfaceField) && interfaceField is JniFieldInfo fieldInfo) {
				return fieldInfo;
			}
			return Members.JniPeerType.GetStaticField (field, signature);
		}

		static bool TryGetInheritedStaticField (JniObjectReference type, ReadOnlySpan<char> field, ReadOnlySpan<char> signature, IntPtr expectedFieldId, out JniFieldInfo? result)
		{
			var classType = JniType.GetCachedJniType (ref javaLangClass, "java/lang/Class");
			var getField = classType.GetCachedInstanceMethod (ref classGetField, "getField", "(Ljava/lang/String;)Ljava/lang/reflect/Field;");
			var fieldName = JniEnvironment.Strings.NewString (field.ToString ());
			JniObjectReference reflectedField = default;
			try {
				try {
					unsafe {
						// SAFETY: args matches Class.getField(String); fieldName stays live through the synchronous call.
						var args = stackalloc JniArgumentValue [1];
						args [0] = new JniArgumentValue (fieldName);
						reflectedField = JniEnvironment.InstanceMethods.CallObjectMethod (type, getField, args);
					}
				} catch (JavaException e) {
					var exceptionType = JniType.GetCachedJniType (ref noSuchFieldException, "java/lang/NoSuchFieldException");
					if (!exceptionType.IsInstanceOfType (e.PeerReference))
						throw;
					result = null;
					return false;
				}
			} finally {
				JniObjectReference.Dispose (ref fieldName);
			}

			try {
				var fieldType = JniType.GetCachedJniType (ref javaLangReflectField, "java/lang/reflect/Field");
				var getDeclaringClass = fieldType.GetCachedInstanceMethod (ref fieldGetDeclaringClass, "getDeclaringClass", "()Ljava/lang/Class;");
				var declaringReference = unsafe (JniEnvironment.InstanceMethods.CallObjectMethod (reflectedField, getDeclaringClass));
				JniType? declaringType = new JniType (ref declaringReference, JniObjectReferenceOptions.CopyAndDispose);
				try {
					if (JniEnvironment.Types.IsSameObject (declaringType.PeerReference, type)) {
						result = null;
						return false;
					}

					JniFieldInfo declaringField;
					try {
						declaringField = declaringType.GetStaticField (field, signature);
					} catch (JavaException e) {
						var exceptionType = JniType.GetCachedJniType (ref noSuchFieldError, "java/lang/NoSuchFieldError");
						if (!exceptionType.IsInstanceOfType (e.PeerReference))
							throw;
						result = null;
						return false;
					}
					if (expectedFieldId != IntPtr.Zero && declaringField.ID != expectedFieldId) {
						result = null;
						return false;
					}
					declaringField.StaticRedirect = declaringType;
					result = declaringField;
					declaringType = null;
					return true;
				} finally {
					declaringType?.Dispose ();
				}
			} finally {
				JniObjectReference.Dispose (ref reflectedField);
			}
		}

		JniType GetFieldDeclaringType (JniFieldInfo field)
		{
			return field.StaticRedirect ?? Members.JniPeerType;
		}

		internal void Dispose ()
		{
			Clear (ref staticFields, static field => field.StaticRedirect?.Dispose ());
		}
	}}
}
