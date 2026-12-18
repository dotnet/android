using System;
using System.IO;
using System.Linq;
using generator.SourceWriters;
using Mono.Cecil;
using MonoDroid.Generation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClassAttribute]
	class XAJavaInteropDefaultInterfaceMethodsTests : CodeGeneratorTestBase
	{
		protected override CodeGenerationOptions CreateOptions ()
		{
			var options = base.CreateOptions ();

			options.AssemblyName = "MyAssembly";
			options.SupportDefaultInterfaceMethods = true;

			return options;
		}

		[TestMethodAttribute]
		public void ReferencedInterfaceManagedNamesAreNotRenamed ()
		{
			Compiler.CompileSources (["""
				namespace Java.Util {
					[Android.Runtime.Register ("java/util/SequencedCollection")]
					public interface ISequencedCollection {
						[Android.Runtime.Register ("getFirst", "()I", "GetGetFirstHandler")]
						int GetFirst ();
					}

					[Android.Runtime.Register ("java/util/SortedSet")]
					public interface ISortedSet : ISequencedCollection {
						[Android.Runtime.Register ("first", "()I", "GetFirstHandler")]
						int First ();
					}
				}
				"""], out var hasErrors, out var output, out var reference);
			Assert.IsFalse (hasErrors, output);

			using var stream = new MemoryStream (reference);
			using var module = ModuleDefinition.ReadModule (stream);
			options.SymbolTable.AddType (CecilApiImporter.CreateInterface (module.GetType ("Java.Util.ISequencedCollection"), options));
			var sortedSet = CecilApiImporter.CreateInterface (module.GetType ("Java.Util.ISortedSet"), options);
			options.SymbolTable.AddType (sortedSet);

			var gens = ParseApiDefinition ("""
				<api>
				  <package name='com.example'>
				    <interface name='MySortedSet' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='java.util.SortedSet' name-generic-aware='java.util.SortedSet' />
				    </interface>
				  </package>
				</api>
				""");

			var source = GetGeneratedTypeOutput (gens.Single (gen => gen.Name == "IMySortedSet"));
			Assert.AreEqual ("First", sortedSet.Methods.Single (method => method.JavaName == "first").Name);
			Assert.Contains ("public int First ()", source);
		}

		[TestMethodAttribute]
		public void ReferencedAbstractInterfaceSlotRemainsTheDefaultImplementationTarget ()
		{
			var importedInterfaces = """
				namespace Com.Example {
					[Android.Runtime.Register ("com/example/Map")]
					public interface IMap {
						[System.Runtime.Versioning.SupportedOSPlatform ("android35.0")]
						[Android.Runtime.Register ("putIfAbsent", "(I)I", "GetPutIfAbsent_IHandler")]
						int PutIfAbsent (int value) => value;
					}

					[Android.Runtime.Register ("com/example/ConcurrentMap")]
					public interface IConcurrentMap : IMap {
						[Android.Runtime.Register ("putIfAbsent", "(I)I", "GetPutIfAbsent_IHandler")]
						new int PutIfAbsent (int value);
					}
				}
				""";
			Compiler.CompileSources ([importedInterfaces], out var hasErrors, out var output, out var reference);
			Assert.IsFalse (hasErrors, output);

			using var stream = new MemoryStream (reference);
			using var module = ModuleDefinition.ReadModule (stream);
			options.SymbolTable.AddType (CecilApiImporter.CreateInterface (module.GetType ("Com.Example.IMap"), options));
			var concurrentMap = CecilApiImporter.CreateInterface (module.GetType ("Com.Example.IConcurrentMap"), options);
			options.SymbolTable.AddType (concurrentMap);

			var gens = ParseApiDefinition ("""
				<api>
				  <package name='com.example'>
				    <interface name='MyMap' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.ConcurrentMap' name-generic-aware='com.example.ConcurrentMap' />
				      <method name='putIfAbsent' return='int' visibility='public' abstract='false' final='false' static='false'>
				        <parameter name='value' type='int' />
				      </method>
				    </interface>
				  </package>
				</api>
				""");

			var source = GetGeneratedTypeOutput (gens.Single (gen => gen.Name == "IMyMap"));
			Assert.IsNull (concurrentMap.Methods.Single ().OverriddenInterfaceMethod);
			Assert.Contains ("int Com.Example.IConcurrentMap.PutIfAbsent (int value)", source);
			Assert.Contains ("[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android35.0\")]", source);

			var methodDeclaration = source.ReplaceLineEndings ("\n").Split ('\n')
				.Single (line => line.TrimStart ().StartsWith ("int Com.Example.", StringComparison.Ordinal) &&
					line.Contains ("PutIfAbsent (int value)", StringComparison.Ordinal)).Trim ();
			var generatedInterface = $$"""
				namespace Com.Example {
					public interface IMyMap : IConcurrentMap {
						{{methodDeclaration}} => value;
					}

					public class ConcreteMap : IMyMap { }
				}
				""";
			Compiler.CompileSources ([
				importedInterfaces,
				generatedInterface
			], out var compileErrors, out var compileOutput, out _, allowWarnings: false);
			Assert.IsFalse (compileErrors, compileOutput + "\n" + generatedInterface);
		}

		[TestMethodAttribute]
		public void WriteInterfaceDefaultMethod ()
		{
			// Create an interface with a default method
			var iface = SupportTypeBuilder.CreateEmptyInterface ("java.code.IMyInterface");

			iface.Methods.Add (new TestMethod (iface, "DoSomething").SetDefaultInterfaceMethod ());

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (iface, string.Empty, new GenerationInfo (null, null, null));

			AssertTargetedExpected (nameof (WriteInterfaceDefaultMethod), writer.ToString ());
		}

		[TestMethodAttribute]
		public void DefaultInterfaceNullabilityPreservesNullableOverridesAcrossLevels ()
		{
			options.SupportNullableReferenceTypes = true;
			var gens = ParseApiDefinition ("""
				<api>
				  <package name='com.example'>
				    <interface name='Argument' visibility='public' abstract='true' deprecated='not deprecated' />
				    <interface name='Root' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='transform' return='java.lang.String' return-not-null='false' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated'>
				        <parameter name='value' type='com.example.Argument' not-null='true' />
				        <parameter name='required' type='java.lang.String' not-null='true' />
				      </method>
				    </interface>
				    <interface name='Middle' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.Root' name-generic-aware='com.example.Root' />
				      <method name='transform' return='java.lang.String' return-not-null='true' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated'>
				        <parameter name='value' type='com.example.Argument' not-null='false' />
				        <parameter name='required' type='java.lang.String' not-null='true' />
				      </method>
				    </interface>
				    <interface name='Leaf' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.Middle' name-generic-aware='com.example.Middle' />
				      <method name='transform' return='java.lang.String' return-not-null='false' visibility='public' abstract='false' static='false' final='false' deprecated='not deprecated'>
				        <parameter name='value' type='com.example.Argument' not-null='true' />
				        <parameter name='required' type='java.lang.String' not-null='true' />
				      </method>
				    </interface>
				  </package>
				</api>
				""");
			var middle = gens.Single (g => g.Name == "IMiddle").Methods.Single ();
			var leaf = gens.Single (g => g.Name == "ILeaf").Methods.Single ();

			Assert.IsFalse (middle.Parameters [0].NotNull);
			Assert.IsFalse (leaf.Parameters [0].NotNull);
			Assert.IsTrue (leaf.Parameters [1].NotNull);
			Assert.IsTrue (leaf.RetVal.NotNull);

			foreach (var gen in gens)
				GetGeneratedTypeOutput (gen);
			var source = writer.ToString ();
			Assert.Contains ("Com.Example.IArgument? value, string required", source);
			Assert.DoesNotContain ("value ?? throw", source);
			Assert.Contains ("required ?? throw new global::Java.Lang.NullPointerException ()", source);
			Assert.Contains ("TransferLocalRef) ?? throw new global::Java.Lang.NullPointerException ()", source);

			var support = $$"""
				using System;
				delegate IntPtr {{middle.GetDelegateType (options)}} (IntPtr env, IntPtr self, IntPtr value, IntPtr required);
				namespace Java.Lang {
					public class NullPointerException : Exception { }
				}
				""";
			Compiler.CompileSources ([
				"#nullable enable\nusing System; using Android.Runtime; using Java.Interop; namespace Com.Example {\n" + source + "\n}",
				support,
			], out var hasErrors, out var output, out _, allowWarnings: false);
			Assert.IsFalse (hasErrors, output + "\n" + source);
		}

		[TestMethodAttribute]
		public void DefaultInterfaceNullableValueClassesAvoidReferenceNullChecks ()
		{
			options.SupportNullableReferenceTypes = true;
			var gens = ParseApiDefinition ("""
				<api>
				  <package name='java.lang' jni-name='java/lang'>
				    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				  </package>
				  <package name='com.example' jni-name='com/example'>
				    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='true' name='UserId' static='false' visibility='public' jni-signature='Lcom/example/UserId;' kotlin-inline-class='true' kotlin-inline-class-underlying-jni-type='Ljava/lang/String;' />
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Root' static='false' visibility='public' jni-signature='Lcom/example/Root;'>
				      <method abstract='true' deprecated='not deprecated' final='false' name='value' jni-signature='(Ljava/lang/String;)Ljava/lang/String;' native='false' return='java.lang.String' jni-return='Ljava/lang/String;' return-not-null='false' static='false' synchronized='false' visibility='public' kotlin-inline-class-return-jni-type='Lcom/example/UserId;' kotlin-inline-class-return-nullable='true'>
				        <parameter name='value' type='java.lang.String' jni-type='Ljava/lang/String;' not-null='false' kotlin-inline-class-jni-type='Lcom/example/UserId;' kotlin-inline-class-nullable='true' />
				      </method>
				    </interface>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='Child' static='false' visibility='public' jni-signature='Lcom/example/Child;'>
				      <implements name='com.example.Root' name-generic-aware='com.example.Root' />
				      <method abstract='false' deprecated='not deprecated' final='false' name='value' jni-signature='(Ljava/lang/String;)Ljava/lang/String;' native='false' return='java.lang.String' jni-return='Ljava/lang/String;' return-not-null='false' static='false' synchronized='false' visibility='public' kotlin-inline-class-return-jni-type='Lcom/example/UserId;' kotlin-inline-class-return-nullable='true'>
				        <parameter name='value' type='java.lang.String' jni-type='Ljava/lang/String;' not-null='false' kotlin-inline-class-jni-type='Lcom/example/UserId;' kotlin-inline-class-nullable='true' />
				      </method>
				    </interface>
				  </package>
				</api>
				""");

			var child = gens.Single (g => g.Name == "IChild");
			var method = child.Methods.Single ();
			Assert.IsTrue (method.IsInterfaceDefaultMethod);
			Assert.IsNotNull (method.OverriddenInterfaceMethod);

			foreach (var gen in gens)
				GetGeneratedTypeOutput (gen);
			var source = writer.ToString ();
			Assert.DoesNotContain ("value ?? throw", source);
			Assert.DoesNotContain ("TransferLocalRef) ?? throw", source);
		}

		[TestMethodAttribute]
		public void ClassAndInterfaceNullabilityVarianceReconciliation ()
		{
			options.SupportNullableReferenceTypes = true;
			var gens = ParseApiDefinition ("""
				<api>
				  <package name="java.lang" jni-name="java/lang">
				    <class abstract="false" deprecated="not deprecated" final="false" name="Object" static="false" visibility="public" jni-signature="Ljava/lang/Object;" />
				  </package>
				  <package name="com.example" jni-name="com/example">
				    <interface abstract="true" deprecated="not deprecated" final="false" name="BaseContract" static="false" visibility="public" jni-signature="Lcom/example/BaseContract;">
				      <method abstract="true" deprecated="not deprecated" final="false" name="getRequired" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" return-not-null="true" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="true" deprecated="not deprecated" final="false" name="acceptNullable" jni-signature="(Ljava/lang/String;)V" bridge="false" native="false" return="void" jni-return="V" static="false" synchronized="false" synthetic="false" visibility="public">
				        <parameter name="arg" type="java.lang.String" jni-type="Ljava/lang/String;" />
				      </method>
				      <method abstract="true" deprecated="not deprecated" final="false" name="produce" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" return-not-null="true" static="false" synchronized="false" synthetic="false" visibility="public" />
				    </interface>
				    <interface abstract="true" deprecated="not deprecated" final="false" name="DerivedContract" static="false" visibility="public" jni-signature="Lcom/example/DerivedContract;">
				      <implements name="com.example.BaseContract" name-generic-aware="com.example.BaseContract" jni-type="Lcom/example/BaseContract;" />
				      <method abstract="true" deprecated="not deprecated" final="false" name="produce" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				    </interface>
				    <class abstract="false" deprecated="not deprecated" extends="java.lang.Object" extends-generic-aware="java.lang.Object" jni-extends="Ljava/lang/Object;" final="false" name="BaseImpl" static="false" visibility="public" jni-signature="Lcom/example/BaseImpl;">
				      <implements name="com.example.DerivedContract" name-generic-aware="com.example.DerivedContract" jni-type="Lcom/example/DerivedContract;" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="getRequired" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="acceptNullable" jni-signature="(Ljava/lang/String;)V" bridge="false" native="false" return="void" jni-return="V" static="false" synchronized="false" synthetic="false" visibility="public">
				        <parameter name="arg" type="java.lang.String" jni-type="Ljava/lang/String;" not-null="true" />
				      </method>
				      <method abstract="false" deprecated="not deprecated" final="false" name="produce" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="self" jni-signature="()Lcom/example/BaseImpl;" bridge="false" native="false" return="com.example.BaseImpl" jni-return="Lcom/example/BaseImpl;" return-not-null="true" static="false" synchronized="false" synthetic="false" visibility="public" />
				    </class>
				    <class abstract="false" deprecated="not deprecated" extends="com.example.BaseImpl" extends-generic-aware="com.example.BaseImpl" jni-extends="Lcom/example/BaseImpl;" final="false" name="SubImpl" static="false" visibility="public" jni-signature="Lcom/example/SubImpl;">
				      <method abstract="false" deprecated="not deprecated" final="false" name="getRequired" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="acceptNullable" jni-signature="(Ljava/lang/String;)V" bridge="false" native="false" return="void" jni-return="V" static="false" synchronized="false" synthetic="false" visibility="public">
				        <parameter name="arg" type="java.lang.String" jni-type="Ljava/lang/String;" not-null="true" />
				      </method>
				      <method abstract="false" deprecated="not deprecated" final="false" name="produce" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="self" jni-signature="()Lcom/example/SubImpl;" bridge="false" native="false" return="com.example.SubImpl" jni-return="Lcom/example/SubImpl;" static="false" synchronized="false" synthetic="false" visibility="public" managedOverride="override" />
				    </class>
				  </package>
				</api>
				""");

			var derivedIface = gens.Single (g => g.Name == "IDerivedContract");
			Assert.IsTrue (derivedIface.Methods.Single (m => m.Name == "Produce").RetVal.NotNull);

			var baseImpl = gens.Single (g => g.Name == "BaseImpl");
			Assert.IsTrue (baseImpl.Properties.Single (p => p.Name == "Required").Getter.RetVal.NotNull);
			Assert.IsTrue (baseImpl.Methods.Single (m => m.Name == "Produce").RetVal.NotNull);
			Assert.IsFalse (baseImpl.Methods.Single (m => m.Name == "AcceptNullable").Parameters [0].NotNull);

			var subImpl = gens.Single (g => g.Name == "SubImpl");
			Assert.IsTrue (subImpl.Properties.Single (p => p.Name == "Required").Getter.RetVal.NotNull);
			Assert.IsTrue (subImpl.Methods.Single (m => m.Name == "Produce").RetVal.NotNull);
			Assert.IsFalse (subImpl.Methods.Single (m => m.Name == "AcceptNullable").Parameters [0].NotNull);
			Assert.IsTrue (subImpl.Methods.Single (m => m.Name == "Self").RetVal.NotNull);
		}

		[TestMethodAttribute]
		public void InterfaceInvokerAndImplementorNullability ()
		{
			options.SupportNullableReferenceTypes = true;
			var gens = ParseApiDefinition ("""
				<api>
				  <package name="java.lang" jni-name="java/lang">
				    <class abstract="false" deprecated="not deprecated" final="false" name="Object" static="false" visibility="public" jni-signature="Ljava/lang/Object;">
				      <method abstract="false" deprecated="not deprecated" final="false" name="toString" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" return-not-null="true" static="false" synchronized="false" synthetic="false" visibility="public" />
				    </class>
				  </package>
				  <package name="com.example" jni-name="com/example">
				    <interface abstract="true" deprecated="not deprecated" final="false" name="OnStringListener" static="false" visibility="public" jni-signature="Lcom/example/OnStringListener;">
				      <method abstract="true" deprecated="not deprecated" final="false" name="toString" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="true" deprecated="not deprecated" final="false" name="onRequired" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" return-not-null="true" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="true" deprecated="not deprecated" final="false" name="onOptional" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="true" deprecated="not deprecated" final="false" name="onCount" jni-signature="()I" bridge="false" native="false" return="int" jni-return="I" return-not-null="true" static="false" synchronized="false" synthetic="false" visibility="public" />
				    </interface>
				  </package>
				</api>
				""");

			var iface = (InterfaceGen) gens.Single (g => g.Name == "IOnStringListener");
			generator.WriteType (iface, string.Empty, new GenerationInfo (null, null, null));
			var source = writer.ToString ();

			// Public interface retains nullable ToString(), internal invoker overrides Java.Lang.Object's non-null ToString()
			Assert.Contains ("string? ToString ();", source);
			Assert.Contains ("public override string ToString ()", source);
			Assert.Contains ("return JNIEnv.GetString (__rm.Handle, JniHandleOwnership.TransferLocalRef)!;", source);

			// Implementor emits null-forgiveness only for non-null reference return types
			Assert.Contains ("return __h != null ? __h () : default (string)!;", source);
			Assert.Contains ("return __h != null ? __h () : default (string?);", source);
			Assert.Contains ("return __h != null ? __h () : default (int);", source);
		}

		[TestMethodAttribute]
		public void PropertyNullabilityReconciliationWithAllowNullAndHiddenBase ()
		{
			options.SupportNullableReferenceTypes = true;
			var gens = ParseApiDefinition ("""
				<api>
				  <package name="java.lang" jni-name="java/lang">
				    <class abstract="false" deprecated="not deprecated" final="false" name="Object" static="false" visibility="public" jni-signature="Ljava/lang/Object;" />
				  </package>
				  <package name="com.example" jni-name="com/example">
				    <interface abstract="true" deprecated="not deprecated" final="false" name="RequiredValue" static="false" visibility="public" jni-signature="Lcom/example/RequiredValue;">
				      <method abstract="true" deprecated="not deprecated" final="false" name="getValue" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" return-not-null="true" static="false" synchronized="false" synthetic="false" visibility="public" />
				    </interface>
				    <class abstract="false" deprecated="not deprecated" extends="java.lang.Object" extends-generic-aware="java.lang.Object" jni-extends="Ljava/lang/Object;" final="false" name="NullableBase" static="false" visibility="public" jni-signature="Lcom/example/NullableBase;">
				      <method abstract="false" deprecated="not deprecated" final="false" name="getValue" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="setValue" jni-signature="(Ljava/lang/String;)V" bridge="false" native="false" return="void" jni-return="V" static="false" synchronized="false" synthetic="false" visibility="public">
				        <parameter name="value" type="java.lang.String" jni-type="Ljava/lang/String;" />
				      </method>
				    </class>
				    <class abstract="false" deprecated="not deprecated" extends="com.example.NullableBase" extends-generic-aware="com.example.NullableBase" jni-extends="Lcom/example/NullableBase;" final="false" name="OverrideWithInterface" static="false" visibility="public" jni-signature="Lcom/example/OverrideWithInterface;">
				      <implements name="com.example.RequiredValue" name-generic-aware="com.example.RequiredValue" jni-type="Lcom/example/RequiredValue;" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="getValue" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="setValue" jni-signature="(Ljava/lang/String;)V" bridge="false" native="false" return="void" jni-return="V" static="false" synchronized="false" synthetic="false" visibility="public">
				        <parameter name="value" type="java.lang.String" jni-type="Ljava/lang/String;" />
				      </method>
				    </class>
				    <class abstract="false" deprecated="not deprecated" extends="com.example.OverrideWithInterface" extends-generic-aware="com.example.OverrideWithInterface" jni-extends="Lcom/example/OverrideWithInterface;" final="false" name="SubOverride" static="false" visibility="public" jni-signature="Lcom/example/SubOverride;">
				      <method abstract="false" deprecated="not deprecated" final="false" name="getValue" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="setValue" jni-signature="(Ljava/lang/String;)V" bridge="false" native="false" return="void" jni-return="V" static="false" synchronized="false" synthetic="false" visibility="public">
				        <parameter name="value" type="java.lang.String" jni-type="Ljava/lang/String;" />
				      </method>
				    </class>
				    <class abstract="false" deprecated="not deprecated" extends="com.example.NullableBase" extends-generic-aware="com.example.NullableBase" jni-extends="Lcom/example/NullableBase;" final="false" name="HiddenBase" static="false" visibility="public" jni-signature="Lcom/example/HiddenBase;">
				      <implements name="com.example.RequiredValue" name-generic-aware="com.example.RequiredValue" jni-type="Lcom/example/RequiredValue;" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="getValue" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" return-not-null="true" static="false" synchronized="false" synthetic="false" visibility="public" managedOverride="new" />
				      <method abstract="false" deprecated="not deprecated" final="false" name="setValue" jni-signature="(Ljava/lang/String;)V" bridge="false" native="false" return="void" jni-return="V" static="false" synchronized="false" synthetic="false" visibility="public">
				        <parameter name="value" type="java.lang.String" jni-type="Ljava/lang/String;" not-null="true" />
				      </method>
				    </class>
				  </package>
				</api>
				""");

			var overrideWithInterface = gens.Single (g => g.Name == "OverrideWithInterface");
			var overrideProp = overrideWithInterface.Properties.Single (p => p.Name == "Value");
			Assert.IsTrue (overrideProp.Getter.RetVal.NotNull);
			Assert.IsFalse (overrideProp.Setter.Parameters [0].NotNull);

			var subOverride = gens.Single (g => g.Name == "SubOverride");
			var subProp = subOverride.Properties.Single (p => p.Name == "Value");
			Assert.IsTrue (subProp.Getter.RetVal.NotNull);
			Assert.IsFalse (subProp.Setter.Parameters [0].NotNull);

			var hiddenBase = gens.Single (g => g.Name == "HiddenBase");
			var hiddenProp = hiddenBase.Properties.Single (p => p.Name == "Value");
			Assert.IsTrue (hiddenProp.Getter.RetVal.NotNull);
			Assert.IsTrue (hiddenProp.Setter.Parameters [0].NotNull);

			foreach (var gen in gens.Where (g => g.Namespace == "Com.Example"))
				GetGeneratedTypeOutput (gen);
			var source = writer.ToString ();
			Assert.Contains ("[global::System.Diagnostics.CodeAnalysis.AllowNull]", source);
			Assert.Contains ("public new string Value", source);

			var support = $$"""
				using System;
				delegate IntPtr {{overrideProp.Getter.GetDelegateType (options)}} (IntPtr env, IntPtr self);
				delegate void {{overrideProp.Setter.GetDelegateType (options)}} (IntPtr env, IntPtr self, IntPtr value);
				""";
			Compiler.CompileSources ([
				"#nullable enable\nusing System; using Android.Runtime; using Java.Interop; namespace Com.Example {\n" + source + "\n}",
				support,
			], out var hasErrors, out var output, out _, allowWarnings: false);
			Assert.IsFalse (hasErrors, output + "\n" + source);
		}

		[TestMethodAttribute]
		public void ImportedPlatformSupportSurvivesInterfaceInheritance ()
		{
			Compiler.CompileSources (["""
				namespace Com.Example {
					[Android.Runtime.Register ("com/example/Parent")]
					public interface IParent {
						[System.Runtime.Versioning.SupportedOSPlatform ("android35.0")]
						[Android.Runtime.Register ("readCount", "()I", "GetReadCountHandler")]
						int ReadCount ();

						[System.Runtime.Versioning.SupportedOSPlatform ("android35.0")]
						int Count {
							[Android.Runtime.Register ("getCount", "()I", "GetGetCountHandler")]
							get => 0;
							[System.Runtime.Versioning.SupportedOSPlatform ("android36.0")]
							[Android.Runtime.Register ("setCount", "(I)V", "GetSetCount_IHandler")]
							set { }
						}
					}
				}
				"""], out var hasErrors, out var output, out var reference);
			Assert.IsFalse (hasErrors, output);

			using var stream = new MemoryStream (reference);
			using var module = ModuleDefinition.ReadModule (stream);
			options.SymbolTable.AddType (CecilApiImporter.CreateInterface (module.GetType ("Com.Example.IParent"), options));

			// The leaf precedes its base to verify fixups do not depend on XML order.
			var gens = ParseApiDefinition ("""
				<api>
				  <package name='com.example'>
				    <interface name='AChild' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.ZParent' name-generic-aware='com.example.ZParent' />
				      <method name='readCount' return='int' visibility='public' abstract='false' final='false' static='false' />
				      <method name='getCount' return='int' visibility='public' abstract='false' final='false' static='false' />
				      <method name='setCount' return='void' visibility='public' abstract='false' final='false' static='false'>
				        <parameter name='value' type='int' />
				      </method>
				    </interface>
				    <interface name='Child' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' />
				    </interface>
				    <interface name='ZParent' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' />
				      <method name='readCount' return='int' visibility='public' abstract='true' final='false' static='false' />
				      <method name='getCount' return='int' visibility='public' abstract='false' final='false' static='false' />
				      <method name='setCount' return='void' visibility='public' abstract='false' final='false' static='false'>
				        <parameter name='value' type='int' />
				      </method>
				    </interface>
				    <interface name='StandaloneChild' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.ZParent' name-generic-aware='com.example.ZParent' />
				      <method name='getCount' propertyName='' return='int' visibility='public' abstract='false' final='false' static='false' />
				    </interface>
				    <interface name='StandaloneGrandchild' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.StandaloneChild' name-generic-aware='com.example.StandaloneChild' />
				      <method name='getCount' propertyName='' return='int' visibility='public' abstract='false' final='false' static='false' />
				    </interface>
				    <interface name='CountContract' visibility='public' abstract='true' deprecated='not deprecated'>
				      <method name='getCount' propertyName='' return='int' visibility='public' abstract='true' final='false' static='false' />
				    </interface>
				    <interface name='MixedChild' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.ZParent' name-generic-aware='com.example.ZParent' />
				      <implements name='com.example.CountContract' name-generic-aware='com.example.CountContract' />
				      <method name='getCount' propertyName='' return='int' visibility='public' abstract='false' final='false' static='false' />
				    </interface>
				    <interface name='RenamedChild' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' />
				      <method name='readCount' managedName='ReadRenamedCount' return='int' visibility='public' abstract='false' final='false' static='false' />
				    </interface>
				  </package>
				</api>
				""");
			string GenerateType (string name)
			{
				var start = builder.Length;
				GetGeneratedTypeOutput (gens.Single (gen => gen.Name == name));
				return builder.ToString (start, builder.Length - start).ReplaceLineEndings ("\n");
			}

			var platform = "[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android35.0\")]";
			var inheritedSource = GenerateType ("IChild");
			Assert.Contains ("__this.ReadCount ()", inheritedSource);
			Assert.Contains ($"{platform}\n\tprivate static unsafe int __n_ReadCount", inheritedSource);
			Assert.Contains ($"{platform}\n\tpublic int ReadCount ()", inheritedSource);

			var leafSource = GenerateType ("IAChild");
			Assert.Contains ("__this.ReadCount ()", leafSource);
			Assert.Contains ($"{platform}\n\tprivate static unsafe int __n_ReadCount", leafSource);
			Assert.Contains ($"{platform}\n\t[Register (\"readCount\", \"()I\"", leafSource);
			Assert.Contains ("\tint Com.Example.IZParent.ReadCount ()", leafSource);

			var setterPlatform = "[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android36.0\")]";
			Assert.Contains ($"{platform}\n\tnew virtual int Count", leafSource);
			Assert.Contains ($"{platform}\n\tprivate static unsafe int __n_GetCount", leafSource);
			Assert.Contains ($"{setterPlatform}\n\t\t[Register (\"setCount\", \"(I)V\"", leafSource);
			Assert.Contains ($"{setterPlatform}\n\tprivate static unsafe void __n_SetCount", leafSource);

			var standaloneSource = GenerateType ("IStandaloneChild");
			Assert.Contains ($"{platform}\n\tprivate static unsafe int __n_GetCount", standaloneSource);
			Assert.Contains ($"{platform}\n\t[Register (\"getCount\", \"()I\"", standaloneSource);
			Assert.IsFalse (standaloneSource.Contains ("IParent.GetCount ()", StringComparison.Ordinal), standaloneSource);

			var grandchildSource = GenerateType ("IStandaloneGrandchild");
			Assert.Contains ($"{platform}\n\tprivate static unsafe int __n_GetCount", grandchildSource);
			Assert.Contains ($"{platform}\n\t[Register (\"getCount\", \"()I\"", grandchildSource);
			Assert.Contains ("IStandaloneChild.GetCount ()", grandchildSource);

			var mixedSource = GenerateType ("IMixedChild");
			Assert.Contains ($"{platform}\n\tprivate static unsafe int __n_GetCount", mixedSource);
			Assert.Contains ("ICountContract.GetCount ()", mixedSource);

			var renamedSource = GenerateType ("IRenamedChild");
			Assert.Contains ($"{platform}\n\tprivate static unsafe int __n_ReadRenamedCount", renamedSource);
			Assert.Contains ($"{platform}\n\t[Register (\"readCount\", \"()I\"", renamedSource);
		}

		[TestMethodAttribute]
		public void ImportedPlatformRangesSurviveOnInterfaceInvokers ()
		{
			options.UseShallowReferencedTypes = false;
			Compiler.CompileSources (["""
				namespace Com.Example {
					[Android.Runtime.Register ("com/example/Parent")]
					public interface IParent {
						[System.Runtime.Versioning.SupportedOSPlatform ("android35.0")]
						[System.Runtime.Versioning.UnsupportedOSPlatform ("android36.0")]
						[Android.Runtime.Register ("readCount", "(I)I", "GetReadCount_IHandler")]
						int ReadCount (int value);

						[System.Runtime.Versioning.SupportedOSPlatform ("android35.0")]
						int Count {
							[System.Runtime.Versioning.SupportedOSPlatform ("android35.0")]
							[System.Runtime.Versioning.UnsupportedOSPlatform ("android36.0")]
							[Android.Runtime.Register ("getCount", "()I", "GetGetCountHandler")]
							get;
							[System.Runtime.Versioning.SupportedOSPlatform ("android36.0")]
							[System.Runtime.Versioning.UnsupportedOSPlatform ("android38.0")]
							[Android.Runtime.Register ("setCount", "(I)V", "GetSetCount_IHandler")]
							set;
						}
					}
				}
				"""], out var hasErrors, out var output, out var reference);
			Assert.IsFalse (hasErrors, output);

			using var stream = new MemoryStream (reference);
			using var module = ModuleDefinition.ReadModule (stream);
			var parent = CecilApiImporter.CreateInterface (module.GetType ("Com.Example.IParent"), options);
			options.SymbolTable.AddType (parent);

			var readCount = parent.Methods.Single (method => method.JavaName == "readCount");
			Assert.AreEqual (35, readCount.ApiAvailableSince.ApiLevel);
			Assert.AreEqual (36, readCount.ApiRemovedSince.ApiLevel);

			var getter = parent.Methods.Single (method => method.JavaName == "getCount");
			Assert.AreEqual (35, getter.ApiAvailableSince.ApiLevel);
			Assert.AreEqual (36, getter.ApiRemovedSince.ApiLevel);

			var setter = parent.Methods.Single (method => method.JavaName == "setCount");
			Assert.AreEqual (36, setter.ApiAvailableSince.ApiLevel);
			Assert.AreEqual (38, setter.ApiRemovedSince.ApiLevel);

			var gens = ParseApiDefinition ("""
				<api>
				  <package name='com.example'>
				    <interface name='Child' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' />
				    </interface>
				  </package>
				</api>
				""");

			var source = GetGeneratedTypeOutput (gens.Single (gen => gen.Name == "IChild")).ReplaceLineEndings ("\n");
			var supported35 = "[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android35.0\")]";
			var unsupported36 = "[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android36.0\")]";
			var supported36 = "[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android36.0\")]";
			var unsupported38 = "[global::System.Runtime.Versioning.UnsupportedOSPlatformAttribute (\"android38.0\")]";
			Assert.Contains ($"\t{supported35}\n\t{unsupported36}\n\tstatic Delegate GetReadCount_IHandler", source);
			Assert.Contains ($"\t{supported35}\n\t{unsupported36}\n\tstatic unsafe int n_ReadCount_I", source);
			Assert.Contains ($"\t{supported35}\n\t{unsupported36}\n\tprivate static unsafe int __n_ReadCount_I", source);
			Assert.Contains ($"\t{supported35}\n\t{unsupported36}\n\tpublic int ReadCount", source);

			var invokerProperty = new InterfaceInvokerProperty (parent, new Property ("Count") {
				Getter = getter,
				Setter = setter
			}, options);
			using var propertyWriter = new StringWriter ();
			invokerProperty.Write (new Xamarin.SourceWriter.CodeWriter (propertyWriter));
			var propertySource = propertyWriter.ToString ().ReplaceLineEndings ("\n");
			Assert.Contains ($"\t{supported36}\n\t{unsupported38}\n\tset {{", propertySource);
		}

		[TestMethodAttribute]
		public void ImportedPlatformAvailabilityMatchesJavaSignature ()
		{
			options.UseShallowReferencedTypes = false;
			Compiler.CompileSources (["""
				namespace Com.Example {
					[Android.Runtime.Register ("com/example/Parent")]
					public interface IParent {
						[System.Runtime.Versioning.SupportedOSPlatform ("android35.0")]
						[Android.Runtime.Register ("readCount", "(I)I", "GetReadCount_IHandler")]
						int ReadCount (int value);
					}
				}
				"""], out var hasErrors, out var output, out var reference);
			Assert.IsFalse (hasErrors, output);

			using var stream = new MemoryStream (reference);
			using var module = ModuleDefinition.ReadModule (stream);
			options.SymbolTable.AddType (CecilApiImporter.CreateInterface (module.GetType ("Com.Example.IParent"), options));

			var gens = ParseApiDefinition ("""
				<api>
				  <package name='com.example'>
				    <interface name='Child' visibility='public' abstract='true' deprecated='not deprecated'>
				      <implements name='com.example.Parent' name-generic-aware='com.example.Parent' />
				      <method name='readCount' jni-signature='(I)I' managed-jni-signature='(J)I' return='int' visibility='public' abstract='false' final='false' static='false'>
				        <parameter name='value' type='long' jni-type='J' />
				      </method>
				    </interface>
				  </package>
				</api>
				""");
			var child = (InterfaceGen) gens.Single (gen => gen.Name == "IChild");

			GetGeneratedTypeOutput (child);

			var method = child.Methods.Single (method => method.JavaName == "readCount");
			Assert.AreEqual (35, method.ApiAvailableSince.ApiLevel);
			Assert.Contains ("[global::System.Runtime.Versioning.SupportedOSPlatformAttribute (\"android35.0\")]", writer.ToString ());
		}

		[TestMethodAttribute]
		public void ImportedDisjointPlatformRangesAreRejected ()
		{
			options.UseShallowReferencedTypes = false;
			Compiler.CompileSources (["""
				namespace Com.Example {
					[Android.Runtime.Register ("com/example/Api")]
					public interface IApi {
						[System.Runtime.Versioning.SupportedOSPlatform ("android35.0")]
						[System.Runtime.Versioning.UnsupportedOSPlatform ("android36.0")]
						[System.Runtime.Versioning.SupportedOSPlatform ("android37.0")]
						[Android.Runtime.Register ("readCount", "()I", "GetReadCountHandler")]
						int ReadCount ();
					}
				}
				"""], out var hasErrors, out var output, out var reference);
			Assert.IsFalse (hasErrors, output);

			using var stream = new MemoryStream (reference);
			using var module = ModuleDefinition.ReadModule (stream);
			Assert.Throws<NotSupportedException> (() =>
				CecilApiImporter.CreateInterface (module.GetType ("Com.Example.IApi"), options));
		}

		[TestMethodAttribute]
		public void InterfaceInvokerToStringUsesImportedUnvalidatedJavaObject ()
		{
			options.SupportNullableReferenceTypes = true;
			options.UseShallowReferencedTypes = true;

			Compiler.CompileSources (["""
				#nullable enable
				namespace Java.Lang {
					[Android.Runtime.Register ("java/lang/Object")]
					public partial class Object {
						[Android.Runtime.Register ("toString", "()Ljava/lang/String;", "GetToStringHandler")]
						public override string ToString () => "";
					}
				}
				"""], out var refHasErrors, out var refOutput, out var refImage, allowWarnings: true);
			Assert.IsFalse (refHasErrors, refOutput);

			using var ms = new MemoryStream (refImage);
			using var module = ModuleDefinition.ReadModule (ms);
			var jloType = module.GetType ("Java.Lang.Object");
			Assert.IsNotNull (jloType);
			var importedJlo = CecilApiImporter.CreateClass (jloType, options);
			options.SymbolTable.AddType (importedJlo);

			// Interface-only binding: nothing extends java.lang.Object, so importedJlo stays unvalidated until looked up.
			var gens = ParseApiDefinition ("""
				<api>
				  <package name="com.example" jni-name="com/example">
				    <interface abstract="true" deprecated="not deprecated" final="false" name="Describable" static="false" visibility="public" jni-signature="Lcom/example/Describable;">
				      <method abstract="true" deprecated="not deprecated" final="false" name="toString" jni-signature="()Ljava/lang/String;" bridge="false" native="false" return="java.lang.String" jni-return="Ljava/lang/String;" static="false" synchronized="false" synthetic="false" visibility="public" />
				    </interface>
				  </package>
				</api>
				""");

			var iface = (InterfaceGen) gens.Single (g => g.Name == "IDescribable");
			GetGeneratedTypeOutput (iface);
			var source = writer.ToString ();

			Assert.Contains ("string? ToString ();", source);
			Assert.Contains ("public override string ToString ()", source);
			Assert.Contains ("return JNIEnv.GetString (__rm.Handle, JniHandleOwnership.TransferLocalRef)!;", source);

			var toStringMethod = iface.Methods.Single (m => m.Name == "ToString");
			var support = $$"""
				using System;
				delegate IntPtr {{toStringMethod.GetDelegateType (options)}} (IntPtr env, IntPtr self);
				""";
			Compiler.CompileSources ([
				"#nullable enable\nusing System; using Android.Runtime; using Java.Interop; namespace Com.Example {\n" + source + "\n}",
				support,
			], out var hasErrors, out var output, out _, allowWarnings: false);
			Assert.IsFalse (hasErrors, output + "\n" + source);
		}

		[TestMethodAttribute]
		public void WriteInterfaceRedeclaredDefaultMethod ()
		{
			// Create an interface with a default method
			var iface = SupportTypeBuilder.CreateEmptyInterface ("java.code.IMyInterface");
			iface.Methods.Add (new TestMethod (iface, "DoSomething").SetDefaultInterfaceMethod ());
			options.SymbolTable.AddType (iface);

			// Create a second interface that inherits the first, declaring the method as not default
			var iface2 = SupportTypeBuilder.CreateEmptyInterface ("java.code.IMyInterface2");
			iface2.AddImplementedInterface ("java.code.IMyInterface");
			iface2.Methods.Add (new TestMethod (iface, "DoSomething"));

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());
			iface2.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (iface2, string.Empty, new GenerationInfo (null, null, null));

			// IMyInterface2 should generate the method as abstract, not a default method
			AssertTargetedExpected (nameof (WriteInterfaceRedeclaredDefaultMethod), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteInterfaceDefaultProperty ()
		{
			// Create an interface with a default method
			var iface = SupportTypeBuilder.CreateEmptyInterface ("java.code.IMyInterface");
			var prop = SupportTypeBuilder.CreateProperty (iface, "Value", "int", options);

			prop.Getter.IsInterfaceDefaultMethod = true;
			prop.Setter.IsInterfaceDefaultMethod = true;

			iface.Properties.Add (prop);

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (iface, string.Empty, new GenerationInfo (null, null, null));

			AssertTargetedExpected (nameof (WriteInterfaceDefaultProperty), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteInterfaceDefaultPropertyGetterOnly ()
		{
			// Create an interface with a default method
			var iface = SupportTypeBuilder.CreateEmptyInterface ("java.code.IMyInterface");
			var prop = SupportTypeBuilder.CreateProperty (iface, "Value", "int", options);

			prop.Getter.IsInterfaceDefaultMethod = true;
			prop.Setter = null;

			iface.Properties.Add (prop);

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (iface, string.Empty, new GenerationInfo (null, null, null));

			AssertTargetedExpected (nameof (WriteInterfaceDefaultPropertyGetterOnly), writer.ToString ());
		}


		[TestMethodAttribute]
		public void WriteDefaultInterfaceMethodInvoker ()
		{
			// Create an interface with a default method
			var iface = SupportTypeBuilder.CreateEmptyInterface ("java.code.IMyInterface");

			iface.Methods.Add (new TestMethod (iface, "DoDeclaration"));
			iface.Methods.Add (new TestMethod (iface, "DoDefault").SetDefaultInterfaceMethod ());

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.Context.ContextTypes.Push (iface);
			generator.WriteType (iface, string.Empty, new GenerationInfo (null, null, null));
			generator.Context.ContextTypes.Pop ();

			AssertTargetedExpected (nameof (WriteDefaultInterfaceMethodInvoker), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteSealedOverriddenDefaultMethod ()
		{
			// Create an interface with a default method
			var iface = SupportTypeBuilder.CreateEmptyInterface ("java.code.IMyInterface");
			iface.Methods.Add (new TestMethod (iface, "DoSomething").SetDefaultInterfaceMethod ());
			options.SymbolTable.AddType (iface);

			// Create a type that inherits the interface, overriding the method as final
			var klass = new TestClass ("java.code.IMyInterface", "java.code.MyClass");
			klass.AddImplementedInterface ("java.code.IMyInterface");
			klass.Methods.Add (new TestMethod (iface, "DoSomething").SetFinal ());

			iface.Validate (options, new GenericParameterDefinitionList (), generator.Context);
			klass.Validate (options, new GenericParameterDefinitionList (), generator.Context);

			klass.FixupMethodOverrides (options);

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			// The method should not be marked as 'virtual sealed'
			Assert.IsFalse (writer.ToString ().Contains ("virtual sealed"));
		}

		[TestMethodAttribute]
		public void WriteInterfaceRedeclaredChainDefaultMethod ()
		{
			// Fix a case where a property declared in this hierarchy was generated as "override" instead of "virtual"
			// public interface MyInterface { default int getValue () { return 0; } }
			// public class MyClass implements MyInterface { }
			// public class MySecondClass extends MyClass { @Override public int getValue () { return 1; } }
			var gens = ParseApiDefinition (@"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/EmptyOverrideClass;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='DefaultMethodsInterface' static='false' visibility='public' jni-signature='Lcom/xamarin/android/DefaultMethodsInterface;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='foo' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			      <method abstract='false' deprecated='not deprecated' final='false' name='getBar' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			      <method abstract='false' deprecated='not deprecated' final='false' name='setBar' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				<parameter name='p0' type='int' jni-type='I'></parameter>
			      </method>
			    </interface>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='EmptyOverrideClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/EmptyOverrideClass;'>
			      <implements name='com.xamarin.android.DefaultMethodsInterface' name-generic-aware='com.xamarin.android.DefaultMethodsInterface' jni-type='Lcom/xamarin/android/DefaultMethodsInterface;'></implements>
			      <constructor deprecated='not deprecated' final='false' name='EmptyOverrideClass' jni-signature='()V' bridge='false' static='false' type='com.xamarin.android.EmptyOverrideClass' synthetic='false' visibility='public'></constructor>
			    </class>
			    <class abstract='false' deprecated='not deprecated' extends='com.xamarin.android.EmptyOverrideClass' extends-generic-aware='com.xamarin.android.EmptyOverrideClass' jni-extends='Lcom/xamarin/android/EmptyOverrideClass;' final='false' name='ImplementedChainOverrideClass' static='false' visibility='public' jni-signature='Lcom/xamarin/android/ImplementedChainOverrideClass;'>
			      <constructor deprecated='not deprecated' final='false' name='ImplementedChainOverrideClass' jni-signature='()V' bridge='false' static='false' type='com.xamarin.android.ImplementedChainOverrideClass' synthetic='false' visibility='public'></constructor>
			      <method abstract='false' deprecated='not deprecated' final='false' name='getBar' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			      <method abstract='false' deprecated='not deprecated' final='false' name='setBar' jni-signature='(I)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
				<parameter name='p0' type='int' jni-type='I'></parameter>
			      </method>
			    </class>
			  </package>
			</api>");

			var klass = (ClassGen)gens.First (g => g.Name == "ImplementedChainOverrideClass");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			Assert.IsTrue (writer.ToString ().Contains ("public virtual int Bar"));
		}

		[TestMethodAttribute]
		public void WriteStaticInterfaceMethod ()
		{
			// Create an interface with a static method
			var iface = SupportTypeBuilder.CreateEmptyInterface ("java.code.IMyInterface");
			iface.Methods.Add (new TestMethod (iface, "DoSomething").SetStatic ());

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			AssertTargetedExpected (nameof (WriteStaticInterfaceMethod), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteStaticInterfaceProperty ()
		{
			// Create an interface with a static property
			var iface = SupportTypeBuilder.CreateEmptyInterface ("java.code.IMyInterface");
			var prop = SupportTypeBuilder.CreateProperty (iface, "Value", "int", options);

			prop.Getter.IsStatic = true;
			prop.Getter.IsVirtual = false;
			prop.Setter.IsStatic = true;
			prop.Setter.IsVirtual = false;

			iface.Properties.Add (prop);

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (iface, string.Empty, new GenerationInfo (null, null, null));

			AssertTargetedExpected (nameof (WriteStaticInterfaceProperty), writer.ToString ());
		}

		readonly string nested_interface_api = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/EmptyOverrideClass;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/xamarin/android/Parent;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='getBar' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </interface>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent.Child' static='false' visibility='public' jni-signature='Lcom/xamarin/android/Parent$Child;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='getBar' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </interface>
			  </package>
			</api>";

		readonly string nested_class_api = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/EmptyOverrideClass;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/xamarin/android/Parent;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='getBar' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public'></method>
			    </interface>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;'  final='false' name='Parent.Child' static='false' visibility='public' jni-signature='Lcom/xamarin/android/Parent$Child;' />
			  </package>
			</api>";

		[TestMethodAttribute]
		public void WriteUnnestedInterfaceTypes ()
		{
			// Ensure we don't break the original un-nested interface types
			var gens = ParseApiDefinition (nested_interface_api);

			var parent_iface = gens.OfType<InterfaceGen> ().Single ();

			parent_iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (parent_iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			AssertTargetedExpected (nameof (WriteUnnestedInterfaceTypes), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteNestedInterfaceTypes ()
		{
			// Traditionally this would have created namespace.IParent and namespace.IParentChild
			// With nested types this creates namespace.IParent and namespace.IParent.IChild
			options.SupportNestedInterfaceTypes = true;

			var gens = ParseApiDefinition (nested_interface_api);

			var parent_iface = gens.OfType<InterfaceGen> ().Single ();

			parent_iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (parent_iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			AssertTargetedExpected (nameof (WriteNestedInterfaceTypes), writer.ToString ());
		}

		[TestMethodAttribute]
		public void WriteNestedInterfaceClass ()
		{
			// Traditionally this would have created namespace.IParent and namespace.IParentChild
			// With nested types this creates namespace.IParent and namespace.IParent.IChild
			options.SupportNestedInterfaceTypes = true;

			var gens = ParseApiDefinition (nested_class_api);

			var parent_iface = gens.OfType<InterfaceGen> ().Single ();

			parent_iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (parent_iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			AssertTargetedExpected (nameof (WriteNestedInterfaceClass), writer.ToString ());
		}

		[TestMethodAttribute]
		public void DontWriteInterfaceConstsClass ()
		{
			// If SupportInterfaceConstants is true we no longer write the legacy
			// XXXXConsts class that has been [Obsolete (iseeror: true)] for a while.
			options.SupportInterfaceConstants = true;

			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/EmptyOverrideClass;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/xamarin/android/Parent;'>
			      <field deprecated='not deprecated' final='true' name='ACCEPT_HANDOVER' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.ACCEPT_HANDOVER&quot;' visibility='public' volatile='false'></field>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.OfType<InterfaceGen> ().Single ();

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			Assert.IsFalse (writer.ToString ().Contains ("class ParentConsts"));
		}

		[TestMethodAttribute]
		public void ObsoleteInterfaceAlternativeClass ()
		{
			// If SupportInterfaceConstants and SupportDefaultInterfaceMethods is true we want to
			// [Obsolete] the members of the "interface alternative" class so we can eventually remove it.
			options.SupportInterfaceConstants = true;

			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/EmptyOverrideClass;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/xamarin/android/Parent;'>
			      <field deprecated='not deprecated' final='true' name='ACCEPT_HANDOVER' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.ACCEPT_HANDOVER&quot;' visibility='public' volatile='false'></field>
			      <field deprecated='deprecated' final='true' name='ALREADY_OBSOLETE' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.ACCEPT_HANDOVER&quot;' visibility='public' volatile='false'></field>
			      <field deprecated='not deprecated' final='true' name='API_NAME' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' visibility='public' volatile='false'></field>
			      <method abstract='false' deprecated='not deprecated' final='false' name='comparing' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='true' synchronized='false' synthetic='false' visibility='public' />
			      <method abstract='false' deprecated='deprecated' final='false' name='comparingOld' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='true' synchronized='false' synthetic='false' visibility='public' />
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.OfType<InterfaceGen> ().Single ();

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			AssertTargetedExpected (nameof (ObsoleteInterfaceAlternativeClass), writer.ToString ());
		}

		[TestMethodAttribute]
		public void RespectNoAlternativesForInterfaces ()
		{
			// If an interface is marked with no-alternatives='true', do
			// not generate any legacy alternative classes for it
			options.SupportInterfaceConstants = true;

			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/EmptyOverrideClass;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface no-alternatives='true' abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/xamarin/android/Parent;'>
			      <field deprecated='not deprecated' final='true' name='ACCEPT_HANDOVER' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.ACCEPT_HANDOVER&quot;' visibility='public' volatile='false'></field>
			      <field deprecated='deprecated' final='true' name='ALREADY_OBSOLETE' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.ACCEPT_HANDOVER&quot;' visibility='public' volatile='false'></field>
			      <field deprecated='not deprecated' final='true' name='API_NAME' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' visibility='public' volatile='false'></field>
			      <method abstract='false' deprecated='not deprecated' final='false' name='comparing' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='true' synchronized='false' synthetic='false' visibility='public' />
			      <method abstract='false' deprecated='deprecated' final='false' name='comparingOld' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='true' synchronized='false' synthetic='false' visibility='public' />
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.OfType<InterfaceGen> ().Single ();

			iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			generator.WriteType (iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			Assert.IsFalse (writer.ToString ().Contains ("class ParentConsts"));
			Assert.IsFalse (writer.ToString ().Contains ("class Parent"));
		}

		[TestMethodAttribute]
		public void DontInvalidateInterfaceDueToStaticOrDefaultMethods ()
		{
			// This interface contains a static and a default interface method that cannot
			// be bound due to an unknown return type. However the user doesn't have to
			// provide an implementation for these methods, so it's ok to bind the interface.

			var xml = @"<api>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Parent' static='false' visibility='public' jni-signature='Lcom/xamarin/android/Parent;'>
			      <method abstract='true' deprecated='not deprecated' name='normalMethod' jni-signature='()I' return='int' static='false' transient='false' visibility='public' volatile='false'></method>
			      <method abstract='false' deprecated='not deprecated' name='staticMethod' jni-signature='()Lfoo/bar/baz;' return='Lfoo/bar/baz;' static='true' transient='false' visibility='public' volatile='false'></method>
			      <method abstract='false' deprecated='not deprecated' name='defaultMethod' jni-signature='()Lfoo/bar/baz;' return='Lfoo/bar/baz;' static='false' transient='false' visibility='public' volatile='false'></method>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.OfType<InterfaceGen> ().Single ();

			var result = iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());

			// Inteface should pass validation despite invalid static/default methods
			Assert.IsTrue (result);

			generator.WriteType (iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			var generated = writer.ToString ();

			Assert.IsTrue (generated.Contains ("interface IParent"));
			Assert.IsTrue (generated.Contains ("NormalMethod"));
			Assert.IsFalse (generated.Contains ("StaticMethod"));
			Assert.IsFalse (generated.Contains ("DefaultMethod"));
		}

		[TestMethodAttribute]
		public void GenerateProperNestedInterfaceSignatures ()
		{
			// https://github.com/dotnet/java-interop/issues/661
			// Ensure that when we write the invoker type for a nested default interface method
			// we use `/` to denote nested as needed by Type.GetType ()
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/EmptyOverrideClass;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <class extends='java.lang.Object' abstract='true' deprecated='not deprecated' final='false' name='Application' static='true' visibility='public' jni-signature='Landroid/app/Application$ActivityLifecycleCallbacks;' />
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Application.ActivityLifecycleInterface' static='true' visibility='public' jni-signature='Landroid/app/Application$ActivityLifecycleCallbacks;'>
			      <method abstract='false' deprecated='not deprecated' final='false' name='onActivityDestroyed' jni-signature='(Landroid/app/Activity;)V' bridge='false' native='false' return='void' jni-return='V' static='false' synchronized='false' synthetic='false' visibility='public'>
			        <parameter name='activity' type='int' jni-type='I' not-null='true'></parameter>
			      </method>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens[1].NestedTypes.OfType<InterfaceGen> ().Single ();

			generator.WriteType (iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			var generated = writer.ToString ();

			Assert.IsTrue (generated.Contains ("GetOnActivityDestroyed_IHandler:Com.Xamarin.Android.Application/IActivityLifecycleInterface, MyAssembly"));
			Assert.IsFalse (generated.Contains ("GetOnActivityDestroyed_IHandler:Com.Xamarin.Android.Application.IActivityLifecycleInterface, MyAssembly"));
		}

		[TestMethodAttribute]
		public void WriteInterfaceFieldAsDimProperty ()
		{
			// Ensure we write interface fields that are not constant, and thus must be written as properties
			var xml = @"<api>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='MyInterface' static='false' visibility='public' jni-signature='Lcom/xamarin/android/MyInterface;'>
			      <field deprecated='not deprecated' final='true' name='EGL_NATIVE_VISUAL_ID' jni-signature='I' static='true' transient='false' type='int' type-generic-aware='int' value='12334' visibility='public' volatile='false'></field>
			      <field deprecated='not deprecated' final='false' name='EGL_NO_SURFACE' jni-signature='I' static='true' transient='false' type='int' type-generic-aware='int' visibility='public' volatile='false'></field>
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var iface = gens.OfType<InterfaceGen> ().Single ();

			var result = iface.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ());
			Assert.IsTrue (result);

			generator.WriteType (iface, string.Empty, new GenerationInfo (string.Empty, string.Empty, "MyAssembly"));

			var generated = writer.ToString ();

			AssertTargetedExpected (nameof (WriteInterfaceFieldAsDimProperty), writer.ToString ());
		}

		[TestMethodAttribute]
		public void CompatVirtualMethod_Interface ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='com.xamarin.android' jni-name='com/xamarin/android'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Cursor' static='false' visibility='public' jni-signature='Landroid/database/Cursor;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='getNotificationUri' jni-signature='()Ljava/lang/Object;' bridge='false' native='false' return='java.lang.Object' jni-return='Ljava/lang/Object;' static='false' synchronized='false' synthetic='false' visibility='public' compatVirtualMethod='true' />
			    </interface>
			  </package>
			</api>";

			var gens = ParseApiDefinition (xml);
			var klass = gens.Single (g => g.Name == "ICursor");

			generator.Context.ContextTypes.Push (klass);
			generator.WriteType (klass, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
			generator.Context.ContextTypes.Pop ();

			var generated = writer.ToString ();
			Assert.IsTrue (generated.NormalizeLineEndings ().Contains ("catch (Java.Lang.NoSuchMethodError) { throw new Java.Lang.AbstractMethodError (__id); }".NormalizeLineEndings ()), $"was: `{writer}`");
			Assert.AreEqual (generated.Count (c => c == '{'), generated.Count (c => c == '}'), generated);
		}

		[TestMethodAttribute]
		public void FixDefaultInterfaceMethodStackOverflow ()
		{
			// The bug was that this causes a stack overflow, but this also tests
			// that the OverriddenInterfaceMethod is now correctly set in the interface method.
			var xml = """
			<api>
			  <package name='io.grpc' jni-name='io/grpc'>
			    <interface abstract="true" deprecated="not deprecated" final="false" name="InternalConfigurator" static="false" visibility="public" jni-signature="Lio/grpc/InternalConfigurator;">
			      <implements name="io.grpc.Configurator" name-generic-aware="io.grpc.Configurator" jni-type="Lio/grpc/Configurator;" />
			    </interface>
			    <interface abstract="true" deprecated="not deprecated" final="false" name="Configurator" static="false" visibility="" jni-signature="Lio/grpc/Configurator;">
			      <method abstract="false" deprecated="not deprecated" final="false" name="configureChannelBuilder" jni-signature="V" bridge="false" native="false" return="void" jni-return="V" static="false" synchronized="false" synthetic="false" visibility="public" />
			    </interface>
			  </package>
			</api>
			""";

			var gens = ParseApiDefinition (xml);

			foreach (var iface in gens.OfType<InterfaceGen> ()) {
				generator.Context.ContextTypes.Push (iface);
				generator.WriteType (iface, string.Empty, new GenerationInfo ("", "", "MyAssembly"));
				generator.Context.ContextTypes.Pop ();
			}

			var klass1 = gens.Single (g => g.Name == "IInternalConfigurator");
			var klass2 = gens.Single (g => g.Name == "IConfigurator");

			Assert.AreEqual (1, klass1.Methods.Count);
			Assert.AreEqual (1, klass2.Methods.Count);

			Assert.AreNotSame (klass1.Methods [0], klass2.Methods [0]);
			Assert.AreSame (klass1.Methods [0].OverriddenInterfaceMethod, klass2.Methods [0]);
		}
	}
}
