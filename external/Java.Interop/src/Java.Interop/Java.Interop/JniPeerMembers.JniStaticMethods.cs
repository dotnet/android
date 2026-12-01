#nullable enable

using System;
using System.Collections.Concurrent;

namespace Java.Interop
{
	partial class JniPeerMembers {
	public sealed partial class JniStaticMethods {

		internal JniStaticMethods (JniPeerMembers members)
		{
			Members = members;
		}

		internal    readonly    JniPeerMembers              Members;

		ConcurrentDictionary<string, JniMethodInfo>? staticMethods;

		ConcurrentDictionary<string, JniMethodInfo> StaticMethods => GetOrCreate (ref staticMethods, 3);

		internal void Dispose ()
		{
			Clear (ref staticMethods, static method => method.StaticRedirect?.Dispose ());
		}

		public JniMethodInfo GetMethodInfo (string encodedMember)
		{
			return GetOrAdd (
				StaticMethods,
				encodedMember,
				static (member, methods) => {
					ReadOnlySpan<char> method, signature;
					JniPeerMembers.GetNameAndSignature (member, out method, out signature);
					return methods.GetMethodInfo (method, signature);
				},
				this,
				static method => method.StaticRedirect?.Dispose ());
		}

		JniMethodInfo GetMethodInfo (ReadOnlySpan<char> method, ReadOnlySpan<char> signature)
		{
			var m              = (JniMethodInfo?) null;
			var newMethod      = Members.GetReplacementMethodInfo (method, signature);
			if (newMethod.HasValue) {
				var info = newMethod.Value;
				JniType? t = CreateTargetType (info, Members);
				try {
					if (TryGetStaticMethod (t, info, method, signature, out m)) {
						m.StaticRedirect = t;
						t = null;
						return m;
					}
				} finally {
					t?.Dispose ();
				}
			}
			newMethod = JniPeerMembers.GetBaseReplacementMethodInfo (Members.ManagedPeerType, method, signature);
			if (Members.JniPeerType.TryGetStaticMethod (method, signature, out var directMethod) &&
					(!newMethod.HasValue || JniPeerMembers.IsStaticMethodDeclaredBy (Members.JniPeerType, directMethod, method, signature))) {
				return directMethod;
			}
			if (newMethod.HasValue) {
				var info = newMethod.Value;
				JniType? t = CreateTargetType (info, Members);
				try {
					if (TryGetStaticMethod (t, info, method, signature, out m)) {
						m.StaticRedirect = t;
						t = null;
						return m;
					}
				} finally {
					t?.Dispose ();
				}
			}
			if (directMethod != null) {
				return directMethod;
			}
			m   = FindInFallbackTypes (method, signature);
			if (m != null) {
				return m;
			}
			return Members.JniPeerType.GetStaticMethod (method, signature);
		}

#pragma warning disable CA1801
		JniType GetMethodDeclaringType (JniMethodInfo method)
		{
			if (method.StaticRedirect != null) {
				return method.StaticRedirect;
			}
			return Members.JniPeerType;
		}
#pragma warning restore CA1801

		JniMethodInfo? FindInFallbackTypes (ReadOnlySpan<char> method, ReadOnlySpan<char> signature)
		{
			var fallbackTypes  = JniEnvironment.Runtime.TypeManager.GetStaticMethodFallbackTypes (Members.JniPeerTypeName);
			if (fallbackTypes == null) {
				return null;
			}
			foreach (var ft in fallbackTypes) {
				JniType? t = null;
				try {
					if (!JniType.TryParse (ft, out t)) {
						continue;
					}
					if (t.TryGetStaticMethod (method, signature, out var m)) {
						m.StaticRedirect    = t;
						t                   = null;
						return m;
					}
				}
				finally {
					t?.Dispose ();
				}
			}
			return null;
		}

		public unsafe void InvokeVoidMethod (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			JniEnvironment.StaticMethods.CallStaticVoidMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}

		public unsafe bool InvokeBooleanMethod (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			return JniEnvironment.StaticMethods.CallStaticBooleanMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}

		public unsafe sbyte InvokeSByteMethod (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			return JniEnvironment.StaticMethods.CallStaticByteMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}

		public unsafe char InvokeCharMethod (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			return JniEnvironment.StaticMethods.CallStaticCharMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}

		public unsafe short InvokeInt16Method (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			return JniEnvironment.StaticMethods.CallStaticShortMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}

		public unsafe int InvokeInt32Method (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			return JniEnvironment.StaticMethods.CallStaticIntMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}

		public unsafe long InvokeInt64Method (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			return JniEnvironment.StaticMethods.CallStaticLongMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}

		public unsafe float InvokeSingleMethod (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			return JniEnvironment.StaticMethods.CallStaticFloatMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}

		public unsafe double InvokeDoubleMethod (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			return JniEnvironment.StaticMethods.CallStaticDoubleMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}

		public unsafe JniObjectReference InvokeObjectMethod (string encodedMember, JniArgumentValue* parameters)
		{
			var m = GetMethodInfo (encodedMember);
			return JniEnvironment.StaticMethods.CallStaticObjectMethod (GetMethodDeclaringType (m).PeerReference, m, parameters);
		}
	}}
}
