using Android.Runtime;
using Mono.Cecil;
using MonoDroid.Generation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Java.Lang
{
	[Register ("java/lang/Object")]
	public class Object { }

	[Register ("java/lang/String")]
	public sealed class String : Object { }
}

namespace Com.Mypackage
{
	[Register ("com/mypackage/foo")]
	public class Foo : Java.Lang.Object
	{
		[Register ("foo", "()V", "")]
		public Foo () { }

		[Register ("bar", "()V", "")]
		public void Bar () { }

		[Register ("barWithParams", "(ZID)Ljava/lang/String;", "")]
		public string BarWithParams (bool a, int b, double c) => string.Empty;

		[Register ("unknownTypes", "(Lmy/package/foo/Unknown;)V", "")]
		public void UnknownTypes (object unknown) { }

		[Register ("unknownTypes", "(Lmy/package/foo/Unknown;)Lmy/package/foo/Unknown;", "")]
		public object UnknownTypesReturn (object unknown) => null;

		[Register ("value")]
		public const int Value = 1234;
	}

	[Register ("com/mypackage/service")]
	public interface IService { }

	[Register ("com/mypackage/FieldClass")]
	public class FieldClass : Java.Lang.Object
	{
		public NestedFieldClass field;

		public class NestedFieldClass : Java.Lang.Object { }
	}

	// A Kotlin value class struct, as generated in another binding assembly.
	[Register ("com/mypackage/MyDp", DoNotGenerateAcw = true)]
	public readonly struct MyDp : System.IEquatable<MyDp>
	{
		public readonly float Value;

		public bool Equals (MyDp other) => Value.Equals (other.Value);
	}

	[Register ("com/mypackage/DpUser")]
	public class DpUser : Java.Lang.Object
	{
		[Register ("pad-abc", "(F)F", "")]
		public MyDp Pad (MyDp dp) => dp;

		[Register ("maybe", "(Lcom/mypackage/MyDp;)Lcom/mypackage/MyDp;", "")]
		public MyDp? Maybe (MyDp? dp) => dp;
	}

#nullable enable
	[Register ("com/mypackage/MyName", DoNotGenerateAcw = true)]
	public readonly struct MyName {
		public readonly string? Value;
	}

	[Register ("com/mypackage/NameUser")]
	public class NameUser : Java.Lang.Object {
		[Register ("echo-abc", "(Ljava/lang/String;)Ljava/lang/String;", "")]
		public MyName Echo (MyName value) => value;

		[Register ("maybe-abc", "(Ljava/lang/String;)Ljava/lang/String;", "")]
		public MyName? Maybe (MyName? value) => value;
	}

	[Register ("com/mypackage/MyStream", DoNotGenerateAcw = true)]
	public readonly struct MyStream {
		public readonly System.IO.Stream? Value;
		const string __KotlinInlineClassUnderlyingJniType = "Ljava/io/InputStream;";
	}

	[Register ("com/mypackage/StreamUser")]
	public class StreamUser : Java.Lang.Object {
		[Register ("echo-abc", "(Ljava/io/InputStream;)Ljava/io/InputStream;", "")]
		public MyStream Echo (MyStream value) => value;
	}

	// Kotlin `fun interface`s from another binding assembly. A value class parameter mangles the JVM name.
	[Register ("com/mypackage/DpAction", "", "")]
	public interface IDpAction {
		[Register ("accept-abc12345", "(F)V", "")]
		void Accept (MyDp dp);
	}

	[Register ("com/mypackage/IntAction", "", "")]
	public interface IIntAction {
		[Register ("accept", "(I)V", "")]
		void Accept (int value);
	}

	[Register ("com/mypackage/EnumerableActionWithoutDefaults", "", "")]
	public interface IExecutableActionWithoutDefaults : IEnumerable<int> {
		[Register ("accept", "(I)V", "")]
		void Accept (int value);
	}

	[Register ("com/mypackage/EnumerableActionWithDefaults", "", "")]
	public partial interface IExecutableActionWithDefaults {
		[Register ("accept", "(I)V", "")]
		void Accept (int value);
	}

	public partial interface IExecutableActionWithDefaults : IEnumerable<int> {
		IEnumerator<int> IEnumerable<int>.GetEnumerator () =>
			((IEnumerable<int>) System.Array.Empty<int> ()).GetEnumerator ();
		System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator () =>
			((IEnumerable<int>) this).GetEnumerator ();
	}

	[Register ("com/mypackage/EnumerableActionWithPartialDefaults", "", "")]
	public partial interface IExecutableActionWithPartialDefaults : IEnumerable<int>, IEnumerable<string> {
		[Register ("accept", "(I)V", "")]
		void Accept (int value);
	}

	public partial interface IExecutableActionWithPartialDefaults {
		IEnumerator<int> IEnumerable<int>.GetEnumerator () =>
			((IEnumerable<int>) System.Array.Empty<int> ()).GetEnumerator ();
		System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator () =>
			((IEnumerable<int>) this).GetEnumerator ();
	}

	[Register ("com/mypackage/ActionUser")]
	public class ActionUser : Java.Lang.Object {
		[Register ("runDp", "(Lcom/mypackage/DpAction;)V", "")]
		public void RunDp (IDpAction action) { }

		[Register ("runInt", "(Lcom/mypackage/IntAction;)V", "")]
		public void RunInt (IIntAction action) { }
	}
#nullable disable

}

namespace GenericTestClasses
{
	public class MyCollection<T> : List<T>
	{
		[Register ("mycollection", "()V", "")]
		public MyCollection (List<T> p0, List<string> p1)
		{
		}

		public List<T> field;

		public Dictionary<string, T> field2;

		[Register ("dostuff", "()V", "")]
		public Dictionary<T, List<string>> DoStuff (IEnumerable<KeyValuePair<T, List<List<T>>>> p)
		{
			return new Dictionary<T, List<string>> ();
		}
	}
}

namespace NullableTestTypes
{
#nullable enable
	public class NullableClass
	{
		[Register ("<init>", "(Ljava/lang/String;Ljava/lang/String;)", "")]
		public NullableClass (string notnull, string? nullable)
		{
		}

		public string? null_field;
		public string not_null_field = string.Empty;

		[Register ("nullable_return_method", "(Ljava/lang/String;Ljava/lang/String;)Ljava/lang/String;", "")]
		public string? NullableReturnMethod (string notnull, string? nullable) => null;

		[Register ("not_null_return_method", "(Ljava/lang/String;Ljava/lang/String;)Ljava/lang/String;", "")]
		public string NotNullReturnMethod (string notnull, string? nullable) => string.Empty;
	}
}
#nullable disable

namespace generatortests
{
	[TestClassAttribute]
	public class ManagedTests
	{
		string tempFile;
		ModuleDefinition module;
		CodeGenerationOptions options;

		[TestInitialize]
		public void SetUp ()
		{
			tempFile = Path.GetTempFileName ();
			File.Copy (GetType ().Assembly.Location, tempFile, true);
			module = ModuleDefinition.ReadModule (tempFile);
			options = new CodeGenerationOptions {
				UseShallowReferencedTypes = false,
			};

			foreach (var type in module.Types.Where(t => t.IsClass && t.Namespace == "Java.Lang")) {
				var @class = CecilApiImporter.CreateClass (type, options);
				Assert.IsTrue (@class.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext()), "@class.Validate failed!");
				options.SymbolTable.AddType (@class);
			}
		}

		[TestCleanup]
		public void TearDown ()
		{
			module.Dispose ();
			File.Delete (tempFile);
		}

		[TestMethodAttribute]
		public void KotlinValueClassStruct ()
		{
			var @class = CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.MyDp"), options);
			Assert.IsTrue (@class.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "@class.Validate failed!");

			Assert.AreEqual ("com.mypackage.MyDp", @class.JavaName);
			Assert.IsTrue (@class.IsKotlinInlineClass);
			Assert.AreEqual ("F", @class.KotlinInlineClassUnderlyingJniType);
			Assert.IsEmpty (@class.ImplementedInterfaces, "IEquatable<T> is not a Java interface.");
		}

		[TestMethodAttribute]
		public void KotlinValueClassStructMembers ()
		{
			// Like a real build, which imports referenced types lazily.
			options.UseShallowReferencedTypes = true;
			options.SymbolTable.AddType (CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.MyDp"), options));
			options.SymbolTable.AddType (CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.DpUser"), options));
			var @class = (ClassGen) options.SymbolTable.Lookup ("com.mypackage.DpUser");
			Assert.IsTrue (@class.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "@class.Validate failed!");

			// `MyDp` is passed as its underlying `float`.
			var pad = @class.Methods.Single (m => m.Name == "Pad");
			Assert.AreEqual ("Com.Mypackage.MyDp", pad.Parameters [0].Type);
			Assert.AreEqual ("F", pad.Parameters [0].JniType);
			Assert.AreEqual ("Com.Mypackage.MyDp", pad.RetVal.FullName);
			Assert.IsTrue (pad.RetVal.NotNull);

			// `MyDp?` is passed boxed.
			var maybe = @class.Methods.Single (m => m.Name == "Maybe");
			Assert.AreEqual ("Com.Mypackage.MyDp?", maybe.Parameters [0].Type);
			Assert.AreEqual ("Lcom/mypackage/MyDp;", maybe.Parameters [0].JniType);
			Assert.AreEqual ("Com.Mypackage.MyDp?", maybe.RetVal.FullName);

			options.SymbolTable.AddType (CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.MyName"), options));
			options.SymbolTable.AddType (CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.NameUser"), options));
			var names = (ClassGen) options.SymbolTable.Lookup ("com.mypackage.NameUser");
			Assert.IsTrue (names.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()));
			var echo = names.Methods.Single (m => m.Name == "Echo");
			Assert.AreEqual ("Com.Mypackage.MyName", echo.Parameters [0].Type);
			Assert.AreEqual ("Com.Mypackage.MyName", echo.RetVal.FullName);
			var nullable = names.Methods.Single (m => m.Name == "Maybe");
			Assert.AreEqual ("Com.Mypackage.MyName?", nullable.Parameters [0].Type);
			Assert.AreEqual ("Com.Mypackage.MyName?", nullable.RetVal.FullName);

			options.SymbolTable.AddType (CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.MyStream"), options));
			options.SymbolTable.AddType (CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.StreamUser"), options));
			var streams = (ClassGen) options.SymbolTable.Lookup ("com.mypackage.StreamUser");
			Assert.IsTrue (streams.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()));
			var streamEcho = streams.Methods.Single (m => m.Name == "Echo");
			Assert.AreEqual ("Com.Mypackage.MyStream", streamEcho.Parameters [0].Type);
			Assert.AreEqual ("Ljava/io/InputStream;", streamEcho.Parameters [0].JniType);
			Assert.AreEqual ("Com.Mypackage.MyStream", streamEcho.RetVal.FullName);
		}

		[TestMethodAttribute]
		public void ReferencedFunctionalInterfaceWithMangledNameGetsNoAdapter ()
		{
			options.SymbolTable.AddType (CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.MyDp"), options));
			options.SymbolTable.AddType (CecilApiImporter.CreateInterface (module.GetType ("Com.Mypackage.IDpAction"), options));
			options.SymbolTable.AddType (CecilApiImporter.CreateInterface (module.GetType ("Com.Mypackage.IIntAction"), options));
			var @class = CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.ActionUser"), options);
			Assert.IsTrue (@class.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "@class.Validate failed!");

			// `accept-abc12345` is not a Java identifier, so the adapter's Java peer could not declare it.
			var dp = @class.Methods.Single (m => m.Name == "RunDp").Parameters [0];
			Assert.IsTrue (dp.NotNull);
			Assert.IsNull (generator.SourceWriters.FunctionalInterfaceAdapter.Create (dp, options));

			var ok = @class.Methods.Single (m => m.Name == "RunInt").Parameters [0];
			Assert.IsNotNull (generator.SourceWriters.FunctionalInterfaceAdapter.Create (ok, options));
		}

		[TestMethodAttribute]
		public void ReferencedEnumerableInterfaceNeedsDefaultEnumeratorMethodsForAdapter ()
		{
			var withoutDefaults = CecilApiImporter.CreateInterface (module.GetType ("Com.Mypackage.IExecutableActionWithoutDefaults"), options);
			Assert.IsFalse (withoutDefaults.IsFunctionalInterface,
				"An interface that inherits abstract IEnumerable<T> methods cannot use the generated delegate adapter.");

			var withDefaults = CecilApiImporter.CreateInterface (module.GetType ("Com.Mypackage.IExecutableActionWithDefaults"), options);
			Assert.IsTrue (withDefaults.IsFunctionalInterface,
				"An interface that provides both default enumerator methods can use the generated delegate adapter.");

			var withPartialDefaults = CecilApiImporter.CreateInterface (module.GetType ("Com.Mypackage.IExecutableActionWithPartialDefaults"), options);
			Assert.IsFalse (withPartialDefaults.IsFunctionalInterface,
				"Defaults for one closed IEnumerable<T> cannot implement another closed IEnumerable<T>.");
		}

		[TestMethodAttribute]
		public void Class ()
		{
			var @class = CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.Foo"), options);
			Assert.IsTrue (@class.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "@class.Validate failed!");

			Assert.AreEqual ("public", @class.Visibility);
			Assert.AreEqual ("Foo", @class.Name);
			Assert.AreEqual ("com.mypackage.foo", @class.JavaName);
			Assert.AreEqual ("Lcom/mypackage/foo;", @class.JniName);
			Assert.IsFalse (@class.IsAbstract);
			Assert.IsFalse (@class.IsFinal);
			Assert.IsFalse (@class.IsDeprecated);
			Assert.IsNull (@class.DeprecatedComment);
		}

		[TestMethodAttribute]
		public void FieldWithNestedType ()
		{
			var @class = CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.FieldClass"), options);
			var @class2 = CecilApiImporter.CreateClass (module.GetType ("Com.Mypackage.FieldClass/NestedFieldClass"), options);

			options.SymbolTable.AddType (@class);
			options.SymbolTable.AddType (@class2);

			Assert.IsTrue (@class.Validate (options, new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "@class.Validate failed!");

			// Ensure the front slash is replaced with a period
			Assert.AreEqual ("Com.Mypackage.FieldClass.NestedFieldClass", @class.Fields [0].TypeName);
		}

		[TestMethodAttribute]
		public void Method ()
		{
			var type = module.GetType ("Com.Mypackage.Foo");
			var @class = CecilApiImporter.CreateClass (type, options);
			var method = CecilApiImporter.CreateMethod (@class, type.Methods.First (m => m.Name == "Bar"), options);
			Assert.IsTrue (method.Validate (new CodeGenerationOptions (), new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "method.Validate failed!");

			Assert.AreEqual ("public", method.Visibility);
			Assert.AreEqual ("void", method.Return);
			Assert.AreEqual ("void", method.ReturnType);
			Assert.AreEqual ("Bar", method.Name);
			Assert.AreEqual ("bar", method.JavaName);
			Assert.AreEqual ("()V", method.JniSignature);
			Assert.IsFalse (method.IsAbstract);
			Assert.IsFalse (method.IsFinal);
			Assert.IsFalse (method.IsStatic);
			Assert.IsNull (method.Deprecated);
		}

		[TestMethodAttribute]
		public void Method_Matches_True ()
		{
			var type = module.GetType ("Com.Mypackage.Foo");
			var @class = CecilApiImporter.CreateClass (type, options);
			var unknownTypes = type.Methods.First (m => m.Name == "UnknownTypes");
			var methodA = CecilApiImporter.CreateMethod (@class, unknownTypes, options);
			var methodB = CecilApiImporter.CreateMethod (@class, unknownTypes, options);
			Assert.IsTrue (methodA.Matches (methodB), "Methods should match!");
		}

		[TestMethodAttribute]
		public void Method_Matches_False ()
		{
			var type = module.GetType ("Com.Mypackage.Foo");
			var @class = CecilApiImporter.CreateClass (type, options);
			var unknownTypesA = type.Methods.First (m => m.Name == "UnknownTypes");
			var unknownTypesB = type.Methods.First (m => m.Name == "UnknownTypesReturn");
			unknownTypesB.Name = "UnknownTypes";
			var methodA = CecilApiImporter.CreateMethod (@class, unknownTypesA, options);
			var methodB = CecilApiImporter.CreateMethod (@class, unknownTypesB, options);
			//Everything the same besides return type
			Assert.IsFalse (methodA.Matches (methodB), "Methods should not match!");
		}

		[TestMethodAttribute]
		public void MethodWithParameters ()
		{
			var type = module.GetType ("Com.Mypackage.Foo");
			var @class = CecilApiImporter.CreateClass (type, options);
			var method = CecilApiImporter.CreateMethod (@class, type.Methods.First (m => m.Name == "BarWithParams"), options);
			Assert.IsTrue (method.Validate (new CodeGenerationOptions (), new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "method.Validate failed!");
			Assert.AreEqual ("(ZID)Ljava/lang/String;", method.JniSignature);
			Assert.AreEqual ("java.lang.String", method.Return);
			Assert.AreEqual ("string", method.ManagedReturn);

			var parameter = method.Parameters [0];
			Assert.AreEqual ("a", parameter.Name);
			Assert.AreEqual ("bool", parameter.Type);
			Assert.AreEqual ("boolean", parameter.JavaType);
			Assert.AreEqual ("Z", parameter.JniType);

			parameter = method.Parameters [1];
			Assert.AreEqual ("b", parameter.Name);
			Assert.AreEqual ("int", parameter.Type);
			Assert.AreEqual ("int", parameter.JavaType);
			Assert.AreEqual ("I", parameter.JniType);

			parameter = method.Parameters [2];
			Assert.AreEqual ("c", parameter.Name);
			Assert.AreEqual ("double", parameter.Type);
			Assert.AreEqual ("double", parameter.JavaType);
			Assert.AreEqual ("D", parameter.JniType);
		}

		[TestMethodAttribute]
		public void Ctor ()
		{
			var type = module.GetType ("Com.Mypackage.Foo");
			var @class = CecilApiImporter.CreateClass (type, options);
			var ctor = CecilApiImporter.CreateCtor (@class, type.Methods.First (m => m.IsConstructor && !m.IsStatic), options);
			Assert.IsTrue (ctor.Validate (new CodeGenerationOptions (), new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "ctor.Validate failed!");

			Assert.AreEqual ("public", ctor.Visibility);
			Assert.AreEqual (".ctor", ctor.Name);
			Assert.AreEqual ("()V", ctor.JniSignature);
			Assert.IsNull (ctor.Deprecated);
		}

		[TestMethodAttribute]
		public void Field ()
		{
			var type = module.GetType ("Com.Mypackage.Foo");
			var @class = CecilApiImporter.CreateClass (type, options);
			var field = CecilApiImporter.CreateField (type.Fields.First (f => f.Name == "Value"), options);
			Assert.IsTrue (field.Validate (new CodeGenerationOptions (), new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "field.Validate failed!");

			Assert.AreEqual ("Value", field.Name);
			Assert.AreEqual ("value", field.JavaName);
			Assert.AreEqual ("1234", field.Value);
			Assert.AreEqual ("System.Int32", field.TypeName);
			Assert.IsTrue (field.IsStatic);
			Assert.IsTrue (field.IsConst);
		}

		[TestMethodAttribute]
		public void Interface ()
		{
			var type = module.GetType ("Com.Mypackage.IService");
			var @interface = CecilApiImporter.CreateInterface (type, options);
			Assert.IsTrue (@interface.Validate (new CodeGenerationOptions (), new GenericParameterDefinitionList (), new CodeGeneratorContext ()), "interface.Validate failed!");

			Assert.AreEqual ("public", @interface.Visibility);
			Assert.AreEqual ("IService", @interface.Name);
			Assert.AreEqual ("com.mypackage.service", @interface.JavaName);
			Assert.AreEqual ("Lcom/mypackage/service;", @interface.JniName);
		}

		[TestMethodAttribute]
		public void StripArity ()
		{
			var @class = CecilApiImporter.CreateClass (module.GetType ("GenericTestClasses.MyCollection`1"), options);

			// Class (Leave Arity on types)
			Assert.AreEqual ("GenericTestClasses.MyCollection`1", @class.FullName);

			// Constructor
			Assert.AreEqual ("System.Collections.Generic.List<T>", @class.Ctors [0].Parameters [0].RawNativeType);
			Assert.AreEqual ("System.Collections.Generic.List<System.String>", @class.Ctors [0].Parameters [1].RawNativeType);

			// Field
			Assert.AreEqual ("System.Collections.Generic.List<T>", @class.Fields [0].TypeName);
			Assert.AreEqual ("System.Collections.Generic.Dictionary<System.String,T>", @class.Fields [1].TypeName);

			// Method
			Assert.AreEqual ("System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<T,System.Collections.Generic.List<System.Collections.Generic.List<T>>>>", @class.Methods [0].Parameters [0].RawNativeType);
			Assert.AreEqual ("System.Collections.Generic.Dictionary<T,System.Collections.Generic.List<System.String>>", @class.Methods [0].ReturnType);
			Assert.AreEqual ("System.Collections.Generic.Dictionary<T,System.Collections.Generic.List<System.String>>", @class.Methods [0].ManagedReturn);
		}

		[TestMethodAttribute]
		public void TypeNullability ()
		{
			var type = module.GetType ("NullableTestTypes.NullableClass");
			var gen = CecilApiImporter.CreateClass (module.GetType ("NullableTestTypes.NullableClass"), options);

			var not_null_field = CecilApiImporter.CreateField (type.Fields.First (f => f.Name == "not_null_field"), options);
			Assert.AreEqual (true, not_null_field.NotNull);

			var null_field = CecilApiImporter.CreateField (type.Fields.First (f => f.Name == "null_field"), options);
			Assert.AreEqual (false, null_field.NotNull);

			var null_method = CecilApiImporter.CreateMethod (gen, type.Methods.First (f => f.Name == "NullableReturnMethod"), options);
			Assert.AreEqual (false, null_method.ReturnNotNull);
			Assert.AreEqual (true, null_method.Parameters.First (f => f.Name == "notnull").NotNull);
			Assert.AreEqual (false, null_method.Parameters.First (f => f.Name == "nullable").NotNull);

			var not_null_method = CecilApiImporter.CreateMethod (gen, type.Methods.First (f => f.Name == "NotNullReturnMethod"), options);
			Assert.AreEqual (true, not_null_method.ReturnNotNull);
			Assert.AreEqual (true, not_null_method.Parameters.First (f => f.Name == "notnull").NotNull);
			Assert.AreEqual (false, not_null_method.Parameters.First (f => f.Name == "nullable").NotNull);

			var ctor = CecilApiImporter.CreateCtor (gen, type.Methods.First (f => f.Name == ".ctor"), options);
			Assert.AreEqual (true, ctor.Parameters.First (f => f.Name == "notnull").NotNull);
			Assert.AreEqual (false, ctor.Parameters.First (f => f.Name == "nullable").NotNull);
		}
	}
}
