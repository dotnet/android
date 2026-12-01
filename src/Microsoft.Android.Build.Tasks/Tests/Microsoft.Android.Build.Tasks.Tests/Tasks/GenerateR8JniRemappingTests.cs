#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.Android.Tasks;
using NUnit.Framework;

namespace Xamarin.Android.Build.Tests.Tasks
{
	[TestFixture]
	public class GenerateR8JniRemappingTests : BaseTest
	{
		List<BuildErrorEventArgs>? errors;
		List<BuildWarningEventArgs>? warnings;
		MockBuildEngine? engine;
		string? directory;

		[SetUp]
		public void Setup ()
		{
			errors = new List<BuildErrorEventArgs> ();
			warnings = new List<BuildWarningEventArgs> ();
			engine = new MockBuildEngine (TestContext.Out, errors, warnings);
			directory = Path.Combine (Root, "temp", TestName);
			if (Directory.Exists (directory)) {
				Directory.Delete (directory, recursive: true);
			}
			Directory.CreateDirectory (directory);
		}

		string TestDirectory => directory ?? throw new AssertionException ("Test directory was not initialized.");
		List<BuildErrorEventArgs> Errors => errors ?? throw new AssertionException ("Error list was not initialized.");
		List<BuildWarningEventArgs> Warnings => warnings ?? throw new AssertionException ("Warning list was not initialized.");

		string Run (string mapping, string? linkedAssembly = null)
		{
			string mappingFile = Path.Combine (TestDirectory, "mapping.txt");
			string outputFile = Path.Combine (TestDirectory, "r8-remap.xml");
			File.WriteAllText (mappingFile, mapping);
			var task = new GenerateR8JniRemapping {
				BuildEngine = engine,
				MappingFile = mappingFile,
				OutputFile = outputFile,
				LinkedAssemblies = linkedAssembly == null ? null : [new TaskItem (linkedAssembly)],
			};

			Assert.IsTrue (task.Execute (), string.Join ("; ", Errors.Select (error => error.Message)));
			return File.ReadAllText (outputFile);
		}

		[Test]
		public void GeneratesRuntimeLookupEntries ()
		{
			string xml = Run ("""
				com.contoso.Peer -> a.b:
				    com.contoso.Peer run(com.contoso.Peer[]) -> c
				    com.contoso.Peer[] peers -> d

				""");

			StringAssert.Contains ("""<replace-type from="com/contoso/Peer" to="a/b" />""", xml);
			StringAssert.Contains ("""<reverse-type from="a/b" to="com/contoso/Peer" />""", xml);
			StringAssert.Contains ("source-method-signature=\"([Lcom/contoso/Peer;)Lcom/contoso/Peer;\"", xml);
			StringAssert.Contains ("target-method-signature=\"([La/b;)La/b;\"", xml);
			StringAssert.Contains ("source-field-signature=\"[Lcom/contoso/Peer;\"", xml);
			StringAssert.Contains ("target-field-signature=\"[La/b;\"", xml);
		}

		[Test]
		public void MapsInheritedMethodWhoseNameASubclassMemberReused ()
		{
			string xml = Run ("""
				com.contoso.Base -> a.a:
				    int b() -> a
				com.contoso.Derived -> a.b:
				    int c() -> b

				""", WriteBindingAssembly ());

			StringAssert.Contains ("""<replace-method source-type="a/b" source-method-name="b" source-method-signature="()I" target-type="a/b" target-method-name="a" """, xml);
		}

		string WriteBindingAssembly ()
		{
			var assembly = new PersistedAssemblyBuilder (new AssemblyName ("Bindings"), typeof (object).Assembly);
			var module = assembly.DefineDynamicModule ("Bindings");
			var register = module.DefineType ("Android.Runtime.RegisterAttribute", TypeAttributes.Public, typeof (Attribute));
			var registerType = DefineConstructor (register, typeof (string));
			var registerMethod = DefineConstructor (register, typeof (string), typeof (string), typeof (string));
			register.CreateType ();

			var baseType = DefineBoundType (module, registerType, "Contoso.Base", "com/contoso/Base", null);
			DefineBoundMethod (baseType, registerMethod, "B", "b");
			baseType.CreateType ();
			var derivedType = DefineBoundType (module, registerType, "Contoso.Derived", "com/contoso/Derived", baseType);
			DefineBoundMethod (derivedType, registerMethod, "C", "c");
			derivedType.CreateType ();

			string path = Path.Combine (TestDirectory, "Bindings.dll");
			assembly.Save (path);
			return path;
		}

		static ConstructorBuilder DefineConstructor (TypeBuilder type, params Type [] parameters)
		{
			var ctor = type.DefineConstructor (MethodAttributes.Public, CallingConventions.Standard, parameters);
			ctor.GetILGenerator ().Emit (OpCodes.Ret);
			return ctor;
		}

		static TypeBuilder DefineBoundType (ModuleBuilder module, ConstructorInfo register, string name, string jniName, Type? baseType)
		{
			var type = module.DefineType (name, TypeAttributes.Public, baseType);
			type.SetCustomAttribute (new CustomAttributeBuilder (register, [jniName]));
			return type;
		}

		static void DefineBoundMethod (TypeBuilder type, ConstructorInfo register, string name, string jniName)
		{
			var method = type.DefineMethod (name, MethodAttributes.Public, typeof (int), Type.EmptyTypes);
			var il = method.GetILGenerator ();
			il.Emit (OpCodes.Ldc_I4_0);
			il.Emit (OpCodes.Ret);
			method.SetCustomAttribute (new CustomAttributeBuilder (register, [jniName, "()I", ""]));
		}

		[Test]
		public void SkipsAmbiguousReverseTypeForMergedClasses ()
		{
			string xml = Run ("""
				com.contoso.First -> a.b:
				com.contoso.Second -> a.b:

				""");

			StringAssert.DoesNotContain ("reverse-type", xml);
		}

		[TestCase ("method")]
		[TestCase ("field")]
		public void ConflictingMergedMembersFailInsteadOfChoosingOne (string memberKind)
		{
			string memberMappings = memberKind == "method"
				? "    void run(int) -> c\ncom.contoso.Second -> a.b:\n    void run(int) -> d\n"
				: "    int value -> c\ncom.contoso.Second -> a.b:\n    int value -> d\n";
			string mappingFile = Path.Combine (TestDirectory, "mapping.txt");
			string outputFile = Path.Combine (TestDirectory, "output.xml");
			File.WriteAllText (mappingFile, "com.contoso.First -> a.b:\n" + memberMappings);
			var task = new GenerateR8JniRemapping {
				BuildEngine = engine,
				MappingFile = mappingFile,
				OutputFile = outputFile,
			};

			Assert.IsFalse (task.Execute ());
			Assert.That (Errors, Has.Some.Property ("Code").EqualTo ("XA4325"));
			FileAssert.DoesNotExist (outputFile);
		}
	}
}
