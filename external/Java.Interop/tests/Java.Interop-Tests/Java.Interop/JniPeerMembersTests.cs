using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading.Tasks;

using Java.Interop;
using NUnit.Framework;

namespace Java.InteropTests
{
	[TestFixture]
	public class JniPeerMembersTests : JavaVMFixture
	{
		[Test]
		public void Ctor_CanReferenceNonexistentType ()
		{
			var members = new JniPeerMembers (JavaObjectWithMissingJavaPeer.JniTypeName, typeof(JavaObjectWithMissingJavaPeer));
			JniPeerMembers.Dispose (members);
		}

#if !ANDROID    // Android doesn't allow providing a custom TypeManager
		[Test]
		[NonParallelizable]
		public void HandledReplacementTypeMissDoesNotUseStringFallback ()
		{
			var typeManager = JavaVMFixture.TypeManager;
			Assert.IsNotNull (typeManager);
			typeManager.TrackReplacementTypeLookups ("java/lang/Double");
			try {
				var members = new JniPeerMembers ("java/lang/Double", typeof (MyString));
				JniPeerMembers.Dispose (members);

				var counts = typeManager.GetReplacementTypeLookupCounts ();
				Assert.AreEqual (1, counts.Utf8);
				Assert.AreEqual (0, counts.String);
			} finally {
				typeManager.TrackReplacementTypeLookups ("");
			}
		}
#endif  // !ANDROID

		[Test]
		[Category ("TrimmableTypeMapUnsupported")]
		public void VirtualInvokeOnBaseInvokesMostDerivedJavaMethod ()
		{
			Assert.IsNull (GetInstanceMethods (MyString._members.InstanceMethods));
			using (var s = new MyString ("hello!")) {
				var registered = GetInstanceMethods (MyString._members.InstanceMethods);
				Assert.AreEqual (1, registered.Count);  // for the constructor
				Assert.AreEqual ("hello!", s.ToString ());
				Assert.AreEqual (1, registered.Count);
			}
		}

		[Test]
		[Category ("TrimmableTypeMapUnsupported")]
		public void ConcurrentFirstUsePublishesSingleInstanceMethodCache ()
		{
			var members = new JniPeerMembers (MyString.JniTypeName, typeof (MyString));
			try {
				var methods = members.InstanceMethods;
				var constructors = new JniMethodInfo [16];

				Assert.IsNull (GetInstanceMethods (methods));
				Parallel.For (0, constructors.Length, i => constructors [i] = methods.GetConstructor ("()V"));

				var registered = GetInstanceMethods (methods);
				Assert.AreEqual (1, registered.Count);
				foreach (var constructor in constructors)
					Assert.AreSame (constructors [0], constructor);
				Assert.AreSame (registered ["()V"], constructors [0]);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		public void PeerMemberCachesAreInitiallyNull ()
		{
			var members = new JniPeerMembers (CallNonvirtualBase.JniTypeName, typeof (CallNonvirtualBase));
			try {
				Assert.IsNull (GetInstanceFields (members.InstanceFields));
				Assert.IsNull (GetInstanceMethods (members.InstanceMethods));
				Assert.IsNull (GetSubclassConstructors (members.InstanceMethods));
				Assert.IsNull (GetStaticFields (members.StaticFields));
				Assert.IsNull (GetStaticMethods (members.StaticMethods));
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		public void ConstructorTypeCacheIsAllocatedOnlyForManagedSubclasses ()
		{
			var members = new JniPeerMembers (CallNonvirtualBase.JniTypeName, typeof (CallNonvirtualBase));
			try {
				var methods = members.InstanceMethods;

				Assert.AreSame (methods, methods.GetConstructorsForType (typeof (CallNonvirtualBase)));
				Assert.IsNull (GetSubclassConstructors (methods));

				var derivedMethods = methods.GetConstructorsForType (typeof (CallNonvirtualDerived));
				var constructors = GetSubclassConstructors (methods);
				Assert.AreEqual (1, constructors.Count);
				Assert.AreSame (derivedMethods, constructors [typeof (CallNonvirtualDerived)]);

				methods.Dispose ();
				Assert.IsNull (GetSubclassConstructors (methods));
				Assert.Throws<InvalidOperationException> (() => {
					var type = derivedMethods.JniPeerType;
				});
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		public void ConcurrentFirstUsePublishesSingleFieldAndStaticMethodCaches ()
		{
			var instanceMembers = new JniPeerMembers (CallNonvirtualBase.JniTypeName, typeof (CallNonvirtualBase));
			try {
				var instanceFields = new JniFieldInfo [16];
				Assert.IsNull (GetInstanceFields (instanceMembers.InstanceFields));
				Parallel.For (0, instanceFields.Length, i => instanceFields [i] = instanceMembers.InstanceFields.GetFieldInfo ("methodInvoked.Z"));
				AssertSingleCachedValue (GetInstanceFields (instanceMembers.InstanceFields), "methodInvoked.Z", instanceFields);
			} finally {
				JniPeerMembers.Dispose (instanceMembers);
			}

			var staticMembers = new JniPeerMembers (JavaLangSystemTestObject.JniTypeName, typeof (JavaLangSystemTestObject));
			try {
				var staticFields = new JniFieldInfo [16];
				Assert.IsNull (GetStaticFields (staticMembers.StaticFields));
				Parallel.For (0, staticFields.Length, i => staticFields [i] = staticMembers.StaticFields.GetFieldInfo ("in.Ljava/io/InputStream;"));
				AssertSingleCachedValue (GetStaticFields (staticMembers.StaticFields), "in.Ljava/io/InputStream;", staticFields);

				var staticMethods = new JniMethodInfo [16];
				Assert.IsNull (GetStaticMethods (staticMembers.StaticMethods));
				Parallel.For (0, staticMethods.Length, i => staticMethods [i] = staticMembers.StaticMethods.GetMethodInfo ("currentTimeMillis.()J"));
				AssertSingleCachedValue (GetStaticMethods (staticMembers.StaticMethods), "currentTimeMillis.()J", staticMethods);
			} finally {
				JniPeerMembers.Dispose (staticMembers);
			}
		}

		static void AssertSingleCachedValue<T> (ConcurrentDictionary<string, T> cache, string key, T [] values)
			where T : class
		{
			Assert.AreEqual (1, cache.Count);
			foreach (var value in values)
				Assert.AreSame (values [0], value);
			Assert.AreSame (cache [key], values [0]);
		}

		static ConcurrentDictionary<string, JniFieldInfo> GetInstanceFields (JniPeerMembers.JniInstanceFields fields)
		{
			var field = typeof (JniPeerMembers.JniInstanceFields).GetField ("instanceFields", BindingFlags.NonPublic | BindingFlags.Instance);
			return GetCache<string, JniFieldInfo> (field, fields);
		}

		static ConcurrentDictionary<string, JniMethodInfo> GetInstanceMethods (JniPeerMembers.JniInstanceMethods methods)
		{
			var field = typeof (JniPeerMembers.JniInstanceMethods).GetField ("instanceMethods", BindingFlags.NonPublic | BindingFlags.Instance);
			return GetCache<string, JniMethodInfo> (field, methods);
		}

		static ConcurrentDictionary<Type, JniPeerMembers.JniInstanceMethods> GetSubclassConstructors (JniPeerMembers.JniInstanceMethods methods)
		{
			var field = typeof (JniPeerMembers.JniInstanceMethods).GetField ("subclassConstructors", BindingFlags.NonPublic | BindingFlags.Instance);
			return GetCache<Type, JniPeerMembers.JniInstanceMethods> (field, methods);
		}

		static ConcurrentDictionary<string, JniFieldInfo> GetStaticFields (JniPeerMembers.JniStaticFields fields)
		{
			var field = typeof (JniPeerMembers.JniStaticFields).GetField ("staticFields", BindingFlags.NonPublic | BindingFlags.Instance);
			return GetCache<string, JniFieldInfo> (field, fields);
		}

		static ConcurrentDictionary<string, JniMethodInfo> GetStaticMethods (JniPeerMembers.JniStaticMethods methods)
		{
			var field = typeof (JniPeerMembers.JniStaticMethods).GetField ("staticMethods", BindingFlags.NonPublic | BindingFlags.Instance);
			return GetCache<string, JniMethodInfo> (field, methods);
		}

		static JniType GetStaticRedirect (JniMethodInfo method)
		{
			var field = typeof (JniMethodInfo).GetField ("StaticRedirect", BindingFlags.NonPublic | BindingFlags.Instance);
			return (JniType) field.GetValue (method);
		}

		static ConcurrentDictionary<TKey, TValue> GetCache<TKey, TValue> (FieldInfo field, object owner)
		{
			return (ConcurrentDictionary<TKey, TValue>) field.GetValue (owner);
		}

		[Test]
		public void MethodLookupForNonexistentStaticMethodWillTryFallbacks ()
		{
			try {
				JavaLangRemappingTestRuntime.doesNotExist ();
				Assert.Fail ("java.lang.Runtime.doesNotExist() exists?!  Not expected to exist.");
			}
			catch (Exception e) {
				Console.WriteLine ($"# jonp: MethodLookupForNonexistentStaticMethodWillTryFallbacks: e={e}");
				// On Desktop, expect `e` to be:
				// ```
				// Java.Interop.JavaException: doesNotExist
				//    at Java.Interop.JniEnvironment.StaticMethods.GetMethodID(JniObjectReference type, String name, String signature)
				//    …
				//    at Java.InteropTests.JavaLangRuntime.doesNotExist()
				//    at Java.InteropTests.JniStaticMethodIDTest.MethodLookupForNonexistentMethodWillTryFallbacks()
				//   --- End of managed Java.Interop.JavaException stack trace ---
				// java.lang.NoSuchMethodError: doesNotExist
				// ```
				// On Android, expect `e` to be:
				// ```
				// Java.Lang.NoSuchMethodError: no static method "Ljava/lang/Runtime;.doesNotExist()V"
				//    at Java.Interop.JniEnvironment.StaticMethods.GetStaticMethodID(JniObjectReference type, String name, String signature)
				//    at Java.Interop.JniType.GetStaticMethod(String name, String signature)
				//    at Java.Interop.JniPeerMembers.JniStaticMethods.GetMethodInfo(String method, String signature)
				//    at Java.Interop.JniPeerMembers.JniStaticMethods.GetMethodInfo(String encodedMember)
				//    at Java.Interop.JniPeerMembers.JniStaticMethods.InvokeVoidMethod(String encodedMember, JniArgumentValue* parameters)
				//    at Java.InteropTests.JavaLangRemappingTestRuntime.doesNotExist()
				//    at Java.InteropTests.JniPeerMembersTests.MethodLookupForNonexistentStaticMethodWillTryFallbacks()
				//   --- End of managed Java.Lang.NoSuchMethodError stack trace ---
				// ```
				Assert.IsTrue (e.Message.Contains ("doesNotExist", StringComparison.Ordinal));
#if !ANDROID    // Android doesn't allow providing a custom TypeManager
				Assert.AreEqual ("java/lang/Runtime",
						JavaVMFixture.TypeManager.RequestedFallbackTypesForSimpleReference);
#endif  // !ANDROID
			}
		}

#if !__ANDROID__
		// These tests use JavaVMFixture's custom JniTypeManager, which Android does not support.
		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void ReplaceStaticFieldName ()
		{
			// Resolves `java.lang.Math.PI`, not the nonexistent `remappedToPi`.
			var info = JavaLangRemappingTestMath._members.StaticFields.GetFieldInfo ("remappedToPi.D");
			Assert.IsNotNull (info);
			Assert.IsTrue (info.IsStatic);
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void ReplacedStaticFieldRetainsTargetOwner ()
		{
			Assert.AreEqual (global::System.Math.PI, JavaLangRemappingTestObject.remappedStaticPi ());
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void ReplacedStaticMethodRetainsTargetOwner ()
		{
			Assert.AreEqual (5, JavaLangRemappingTestObject.remappedStaticAbs (-5));
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void DisposeReleasesInstanceMethodStaticRedirect ()
		{
			var members = new JniPeerMembers (JavaLangRemappingTestObject.JniTypeName, typeof (JavaLangRemappingTestObject));
			var method = members.InstanceMethods.GetMethodInfo ("remappedToStaticHashCode.()I");
			var redirect = GetStaticRedirect (method);
			Assert.IsTrue (redirect.PeerReference.IsValid);

			JniPeerMembers.Dispose (members);

			Assert.IsFalse (redirect.PeerReference.IsValid);
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void ConcurrentRemappedMethodLookupDoesNotLeakGlobalReferences ()
		{
			const int iterationCount = 20;
			const int concurrency = 16;

			RunIteration ();
			int grefsBefore = JniEnvironment.Runtime.GlobalReferenceCount;
			for (int i = 0; i < iterationCount; i++)
				RunIteration ();
			int grefsAfter = JniEnvironment.Runtime.GlobalReferenceCount;

			Assert.AreEqual (grefsBefore, grefsAfter);

			static void RunIteration ()
			{
				var members = new JniPeerMembers (JavaLangRemappingTestObject.JniTypeName, typeof (JavaLangRemappingTestObject));
				try {
					Parallel.For (
						0,
						concurrency,
						_ => members.InstanceMethods.GetMethodInfo ("remappedToStaticHashCode.()I"));
				} finally {
					JniPeerMembers.Dispose (members);
				}
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void ReplaceInstanceFieldName ()
		{
			// Resolves `java.io.ByteArrayInputStream.pos`, not the nonexistent `remappedToPos`.
			var info = JavaIoRemappingTestStream._members.InstanceFields.GetFieldInfo ("remappedToPos.I");
			Assert.IsNotNull (info);
			Assert.IsFalse (info.IsStatic);
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void DeclaredInstanceFieldHidesBaseFieldRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var type = new JniType (FieldRemapDerived.JniTypeName);
				var expected = type.GetInstanceField ("hiddenInstanceField", "Z");
				var remapped = type.GetInstanceField ("remappedInstanceField", "Z");
				var actual = members.InstanceFields.GetFieldInfo ("hiddenInstanceField.Z");

				Assert.AreEqual (expected.ID, actual.ID);
				Assert.AreNotEqual (remapped.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void DeclaredStaticFieldHidesBaseFieldRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var type = new JniType (FieldRemapDerived.JniTypeName);
				var expected = type.GetStaticField ("hiddenStaticField", "Ljava/lang/String;");
				var remapped = type.GetStaticField ("remappedStaticField", "Ljava/lang/String;");
				var actual = members.StaticFields.GetFieldInfo ("hiddenStaticField.Ljava/lang/String;");

				Assert.AreEqual (expected.ID, actual.ID);
				Assert.AreNotEqual (remapped.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void FailedCurrentInstanceFieldRemapFallsBackToBaseRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var type = new JniType (FieldRemapBase.RuntimeJniTypeName);
				var expected = type.GetInstanceField ("remappedInheritedInstanceField", "Z");
				var actual = members.InstanceFields.GetFieldInfo ("inheritedInstanceField.Z");

				Assert.AreEqual (expected.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void FailedCurrentStaticFieldRemapFallsBackToBaseRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var type = new JniType (FieldRemapBase.RuntimeJniTypeName);
				var expected = type.GetStaticField ("remappedInheritedStaticField", "Ljava/lang/String;");
				var actual = members.StaticFields.GetFieldInfo ("inheritedStaticField.Ljava/lang/String;");

				Assert.AreEqual (expected.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void DeclaredInstanceMethodHidesBaseMethodRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var type = new JniType (FieldRemapDerived.JniTypeName);
				var expected = type.GetInstanceMethod ("hiddenInstanceMethod", "()I");
				var remapped = type.GetInstanceMethod ("remappedInstanceMethod", "()I");
				var actual = members.InstanceMethods.GetMethodInfo ("hiddenInstanceMethod.()I");

				Assert.AreEqual (expected.ID, actual.ID);
				Assert.AreNotEqual (remapped.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void DeclaredStaticMethodHidesBaseMethodRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var type = new JniType (FieldRemapDerived.JniTypeName);
				var expected = type.GetStaticMethod ("hiddenStaticMethod", "()I");
				var remapped = type.GetStaticMethod ("remappedStaticMethod", "()I");
				var actual = members.StaticMethods.GetMethodInfo ("hiddenStaticMethod.()I");

				Assert.AreEqual (expected.ID, actual.ID);
				Assert.AreNotEqual (remapped.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void InheritedReusedInstanceFieldNameUsesBaseRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var inheritedType = new JniType (FieldRemapDerived.JniTypeName);
				var inherited = inheritedType.GetInstanceField ("reusedInstanceField", "Z");
				using var type = new JniType (FieldRemapBase.RuntimeJniTypeName);
				var expected = type.GetInstanceField ("remappedReusedInstanceField", "Z");
				Assert.AreNotEqual (inherited.ID, expected.ID, "Fixture members must have distinct IDs.");
				var actual = members.InstanceFields.GetFieldInfo ("reusedInstanceField.Z");

				Assert.AreEqual (expected.ID, actual.ID);
				Assert.AreNotEqual (inherited.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void InheritedReusedStaticFieldNameUsesBaseRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var inheritedType = new JniType (FieldRemapDerived.JniTypeName);
				var inherited = inheritedType.GetStaticField ("reusedStaticField", "Ljava/lang/String;");
				using var type = new JniType (FieldRemapBase.RuntimeJniTypeName);
				var expected = type.GetStaticField ("remappedReusedStaticField", "Ljava/lang/String;");
				Assert.AreNotEqual (inherited.ID, expected.ID, "Fixture members must have distinct IDs.");
				var actual = members.StaticFields.GetFieldInfo ("reusedStaticField.Ljava/lang/String;");

				Assert.AreEqual (expected.ID, actual.ID);
				Assert.AreNotEqual (inherited.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void InheritedReusedInstanceMethodNameUsesBaseRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var inheritedType = new JniType (FieldRemapDerived.JniTypeName);
				var inherited = inheritedType.GetInstanceMethod ("reusedInstanceMethod", "()I");
				using var type = new JniType (FieldRemapBase.RuntimeJniTypeName);
				var expected = type.GetInstanceMethod ("remappedReusedInstanceMethod", "()I");
				Assert.AreNotEqual (inherited.ID, expected.ID, "Fixture members must have distinct IDs.");
				var actual = members.InstanceMethods.GetMethodInfo ("reusedInstanceMethod.()I");

				Assert.AreEqual (expected.ID, actual.ID);
				Assert.AreNotEqual (inherited.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void InheritedReusedStaticMethodNameUsesBaseRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var inheritedType = new JniType (FieldRemapDerived.JniTypeName);
				var inherited = inheritedType.GetStaticMethod ("reusedStaticMethod", "()I");
				using var type = new JniType (FieldRemapBase.RuntimeJniTypeName);
				var expected = type.GetStaticMethod ("remappedReusedStaticMethod", "()I");
				Assert.AreNotEqual (inherited.ID, expected.ID, "Fixture members must have distinct IDs.");
				var actual = members.StaticMethods.GetMethodInfo ("reusedStaticMethod.()I");

				Assert.AreEqual (expected.ID, actual.ID);
				Assert.AreNotEqual (inherited.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void FailedCurrentInstanceMethodRemapFallsBackToRenamedBaseRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var type = new JniType (FieldRemapBase.RuntimeJniTypeName);
				var expected = type.GetInstanceMethod ("remappedInheritedInstanceMethod", "()I");
				var actual = members.InstanceMethods.GetMethodInfo ("inheritedInstanceMethod.()I");

				Assert.AreEqual (expected.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void FailedCurrentStaticMethodRemapFallsBackToRenamedBaseRemap ()
		{
			var members = new JniPeerMembers (FieldRemapDerived.JniTypeName, typeof (FieldRemapDerived));
			try {
				using var type = new JniType (FieldRemapBase.RuntimeJniTypeName);
				var expected = type.GetStaticMethod ("remappedInheritedStaticMethod", "()I");
				var actual = members.StaticMethods.GetMethodInfo ("inheritedStaticMethod.()I");

				Assert.AreEqual (expected.ID, actual.ID);
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public unsafe void MethodRemappingPrefersSpecificSignatures ()
		{
			var members = new JniPeerMembers (FieldRemapBase.JniTypeName, typeof (FieldRemapBase));
			try {
				var intArgument = new JniArgumentValue (1);
				Assert.AreEqual (101, members.StaticMethods.InvokeInt32Method ("remappedSpecificity.(I)I", &intArgument));

				intArgument = new JniArgumentValue (2);
				members.StaticMethods.InvokeVoidMethod ("remappedSpecificity.(I)V", &intArgument);
				using var type = new JniType (FieldRemapBase.RuntimeJniTypeName);
				var valueField = type.GetStaticField ("specificityValue", "I");
				Assert.AreEqual (202, JniEnvironment.StaticFields.GetStaticIntField (type.PeerReference, valueField));

				var longArgument = new JniArgumentValue (3L);
				Assert.AreEqual (303, members.StaticMethods.InvokeInt32Method ("remappedSpecificity.(J)I", &longArgument));
			} finally {
				JniPeerMembers.Dispose (members);
			}
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void ReplacementConstructorUsesTargetSignature ()
		{
			// The declared parameter type does not exist; the replacement pins `(I)V` instead.
			var ctor = JavaLangRemappingTestStringBuilder._members.InstanceMethods.GetConstructor ("(Lnet/dot/jni/test/RenamedInt;)V");
			Assert.IsNotNull (ctor);
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void ReplacementMethodUsesTargetSignature ()
		{
			// The declared parameter type does not exist; the replacement pins `(Ljava/lang/String;)I` instead.
			var method = JavaLangRemappingTestStringBuilder._members.InstanceMethods.GetMethodInfo ("indexOf.(Lnet/dot/jni/test/RenamedString;)I");
			Assert.IsNotNull (method);
		}
#endif  // !__ANDROID__

		[Test]
		[Category ("NativeAOTIgnore")]
		[Category ("TrimmableTypeMapUnsupported")]
		public void ReplacementTypeUsedForMethodLookup ()
		{
			using var o = new RenameClassDerived ();
			int r = o.hashCode();
			Assert.AreEqual (33, r);
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		public void ReplaceInstanceMethodName ()
		{
			using var o = new JavaLangRemappingTestObject ();
			// Shouldn't throw; should instead invoke Object.toString()
			var r = o.remappedToToString ();
			JniObjectReference.Dispose (ref r);
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		public void ReplaceInstanceMethodWithUtf8Signature ()
		{
			using var o = new JavaLangRemappingTestObject ();
			// Shouldn't throw; should instead invoke Object.toString()
			var r = o.remappedToStringWithUtf8Signature ();
			JniObjectReference.Dispose (ref r);
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		public void ReplaceStaticMethodName ()
		{
			var r = JavaLangRemappingTestRuntime.remappedToGetRuntime ();
			JniObjectReference.Dispose (ref r);
		}

		[Test]
		[Category ("NativeAOTIgnore")]
		public void ReplaceInstanceMethodWithStaticMethod ()
		{
			using var o = new JavaLangRemappingTestObject ();
			// Shouldn't throw; should instead invoke ObjectHelper.getHashCodeHelper(Object)
			o.remappedToStaticHashCode ();
		}

#if !__ANDROID__
		// Note: this test looks up a static method from one class, then
		// calls `JNIEnv::CallStaticObjectMethod()` passing in a jclass
		// for a *different* class.
		//
		// This appears to work on Desktop JVM.
		//
		// On Android, this will ABORT the app:
		//  JNI DETECTED ERROR IN APPLICATION: can't call static int com.xamarin.interop.DesugarAndroidInterface$_CC.getClassName() with class java.lang.Class<com.xamarin.interop.AndroidInterface>
		//      in call to CallStaticObjectMethodA
		//
		// This *also* aborts on JDK-17 + macOS + arm64:
		//  FATAL ERROR in native method: Wrong object class or methodID passed to JNI call
		//  Native frames: (J=compiled Java code, j=interpreted, Vv=VM code, C=native code)
		//  V  [libjvm.dylib+0x4f718c]  jniCheck::validate_call(JavaThread*, _jclass*, _jmethodID*, _jobject*)+0x98
		//  V  [libjvm.dylib+0x506474]  checked_jni_CallStaticObjectMethodA+0x150
		//  C  [native JNI wrapper]  java_interop_jnienv_call_static_object_method_a+0x48
		//  C  0x000000010798a8d8
		//  C  0x000000010798a540
		//  C  0x000000010798fa94
		//  C  [libcoreclr.dylib+0x2db774]  CallDescrWorkerInternal+0x84
		//  C  [libcoreclr.dylib+0x150db4]  CallDescrWorkerWithHandler(CallDescrData*, int)+0x74
		//  C  [libcoreclr.dylib+0x1f92d0]  RuntimeMethodHandle::InvokeMethod(Object*, void**, SignatureNative*, bool)+0x79c
		//  C  0x0000000104020ce4
		//  …
		//
		// *Fascinating* the differences that can appear between JVM implementations
		[Test]
		public unsafe void DoesTheJmethodNeedToMatchDeclaringType ()
		{
			if (Environment.GetEnvironmentVariable ("CPUTYPE") is string cpu && cpu == "arm64") {
				Assert.Ignore ("nope!");
			}
			if (VM.JdkInfo.Version is Version v && v >= new Version (17, 0)) {
				// JDK-17 now crashes on this test as well:
				// FATAL ERROR in native method: Wrong object class or methodID passed to JNI call
				Assert.Ignore ("nope!");
			}
			var iface   = new JniType ("net/dot/jni/test/AndroidInterface");
			var desugar = new JniType ("net/dot/jni/test/DesugarAndroidInterface$_CC");
			var m       = desugar.GetStaticMethod ("getClassName", "()Ljava/lang/String;");

			var r = JniEnvironment.StaticMethods.CallStaticObjectMethod (iface.PeerReference, m, null);
			var s = JniEnvironment.Strings.ToString (ref r, JniObjectReferenceOptions.CopyAndDispose);
			Assert.AreEqual ("DesugarAndroidInterface$-CC", s);
		}
#endif  // !__ANDROID__

		[Test]
		public void DesugarInterfaceStaticMethod ()
		{
			var s = IAndroidInterface.getClassName ();
			Assert.AreEqual ("DesugarAndroidInterface$-CC", s);
		}
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	abstract class JavaLangSystemTestObject : JavaObject {
		internal const string JniTypeName = "java/lang/System";
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	class MyString : JavaObject {
		internal    const   string      JniTypeName = "java/lang/String";

		internal    static  readonly    JniPeerMembers  _members    = new JniPeerMembers (JniTypeName, typeof (MyString));

		public override JniPeerMembers JniPeerMembers {
			get {return _members;}
		}

		public unsafe MyString (string value)
			: base (ref *InvalidJniObjectReference, JniObjectReferenceOptions.None)
		{
			const   string  id  = "(Ljava/lang/String;)V";
			var peer = _members.InstanceMethods.StartGenericCreateInstance (id, GetType (), value);
			Construct (ref peer, JniObjectReferenceOptions.CopyAndDispose);
			_members.InstanceMethods.FinishGenericCreateInstance (id, this, value);
		}
	}


	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	class JavaLangRemappingTestObject : JavaObject {
		internal    const    string         JniTypeName = "java/lang/Object";
		static      readonly JniPeerMembers _members    = new JniPeerMembers (JniTypeName, typeof (JavaLangRemappingTestObject));

		public JavaLangRemappingTestObject ()
		{
		}

		public unsafe void doesNotExist ()
		{
			const string id = "doesNotExist.()V";
			_members.InstanceMethods.InvokeNonvirtualVoidMethod (id, this, null);
		}

		public unsafe JniObjectReference remappedToToString ()
		{
			const string id = "remappedToToString.()Ljava/lang/String;";
			return _members.InstanceMethods.InvokeNonvirtualObjectMethod (id, this, null);
		}

		public unsafe JniObjectReference remappedToStringWithUtf8Signature ()
		{
			const string id = "remappedToStringWithUtf8Signature.()Ljava/lang/String;";
			return _members.InstanceMethods.InvokeNonvirtualObjectMethod (id, this, null);
		}

		public unsafe int remappedToStaticHashCode ()
		{
			const string id = "remappedToStaticHashCode.()I";
			return _members.InstanceMethods.InvokeVirtualInt32Method (id, this, null);
		}

		public static unsafe double remappedStaticPi ()
		{
			return _members.StaticFields.GetDoubleValue ("remappedStaticPi.D");
		}

		public static unsafe int remappedStaticAbs (int value)
		{
			var argument = new JniArgumentValue (value);
			return _members.StaticMethods.InvokeInt32Method ("remappedStaticAbs.(I)I", &argument);
		}
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	class JavaLangRemappingTestMath : JavaObject {
		internal    const    string         JniTypeName = "java/lang/Math";
		internal    static   readonly JniPeerMembers _members = new JniPeerMembers (JniTypeName, typeof (JavaLangRemappingTestMath));
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	class JavaIoRemappingTestStream : JavaObject {
		internal    const    string         JniTypeName = "java/io/ByteArrayInputStream";
		internal    static   readonly JniPeerMembers _members = new JniPeerMembers (JniTypeName, typeof (JavaIoRemappingTestStream));
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	class JavaLangRemappingTestStringBuilder : JavaObject {
		internal    const    string         JniTypeName = "java/lang/StringBuilder";
		internal    static   readonly JniPeerMembers _members = new JniPeerMembers (JniTypeName, typeof (JavaLangRemappingTestStringBuilder));
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	class FieldRemapBase : JavaObject {
		internal    const    string         JniTypeName = "net/dot/jni/test/FieldRemapBase";
		internal    const    string         RuntimeJniTypeName = "net/dot/jni/test/FieldRemapRenamedBase";
		internal    const    string         FinalJniTypeName = "net/dot/jni/test/FieldRemapFinalBase";
		static      readonly JniPeerMembers _members = new JniPeerMembers (JniTypeName, typeof (FieldRemapBase));

		public override JniPeerMembers JniPeerMembers => _members;
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	class FieldRemapDerived : FieldRemapBase {
		internal new const string JniTypeName = "net/dot/jni/test/FieldRemapDerived";
	}

	[JniTypeSignature (JavaLangRemappingTestRuntime.JniTypeName, GenerateJavaPeer=false)]
	internal class JavaLangRemappingTestRuntime : JavaObject {
		internal    const    string         JniTypeName = "java/lang/Runtime";
		static      readonly JniPeerMembers _members    = new JniPeerMembers (JniTypeName, typeof (JavaLangRemappingTestRuntime));

		public static unsafe JniObjectReference remappedToGetRuntime()
		{
			const string id = "remappedToGetRuntime.()Ljava/lang/Runtime;";
			return _members.StaticMethods.InvokeObjectMethod (id, null);
		}

		public static unsafe void doesNotExist ()
		{
			const string id = "doesNotExist.()V";
			_members.StaticMethods.InvokeVoidMethod (id, null);
		}
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	class RenameClassBase : JavaObject {
		internal    const       string          JniTypeName    = "net/dot/jni/test/RenameClassBase1";
		static      readonly    JniPeerMembers  _members        = new JniPeerMembers (JniTypeName, typeof (RenameClassBase));

		public      override    JniPeerMembers  JniPeerMembers  => _members;

		public RenameClassBase ()
		{
		}

		public virtual unsafe int hashCode ()
		{
			const string id = "hashCode.()I";
			return _members.InstanceMethods.InvokeVirtualInt32Method (id, this, null);
		}
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	class RenameClassDerived : RenameClassBase {
		internal    new     const       string          JniTypeName    = "net/dot/jni/test/RenameClassDerived";
		public RenameClassDerived ()
		{
		}

		public override unsafe int hashCode ()
		{
			return base.hashCode ();
		}
	}

	[JniTypeSignature (JniTypeName, GenerateJavaPeer=false)]
	interface IAndroidInterface : IJavaPeerable {
		internal            const       string          JniTypeName    = "net/dot/jni/test/AndroidInterface";

		internal static JniPeerMembers _members = new JniPeerMembers (JniTypeName, typeof (IAndroidInterface), isInterface: true);

		public static unsafe string getClassName ()
		{
			var s = _members.StaticMethods.InvokeObjectMethod ("getClassName.()Ljava/lang/String;", null);
			return JniEnvironment.Strings.ToString (ref s, JniObjectReferenceOptions.CopyAndDispose);
		}
	}

	[JniTypeSignature (IAndroidInterface.JniTypeName, GenerateJavaPeer=false)]
	internal class IAndroidInterfaceInvoker : JavaObject, IAndroidInterface {

		public override JniPeerMembers JniPeerMembers => IAndroidInterface._members;

		public IAndroidInterfaceInvoker (ref JniObjectReference reference, JniObjectReferenceOptions options)
			: base (ref reference, options)
		{
		}
	}
}
