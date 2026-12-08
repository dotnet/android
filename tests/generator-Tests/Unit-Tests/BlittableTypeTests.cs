using System;
using MonoDroid.Generation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests;

[TestClassAttribute]
class BlittableTypeTests : CodeGeneratorTestBase
{
	[TestMethodAttribute]
	public void MethodWithBoolReturnType ()
	{
		var klass = new TestClass ("Object", "java.code.MyClass");
		var method = SupportTypeBuilder.CreateMethod (klass, "IsEmpty", options, "boolean");

		klass.Methods.Add (method);

		var actual = GetGeneratedTypeOutput (klass);

		// Return type should be byte
		Assert.Contains ("static unsafe sbyte n_IsEmpty", actual);

		// Return statement should convert to 0 or 1
		Assert.Contains ("return __this.IsEmpty () ? (sbyte)1 : (sbyte)0", actual);

		// Ensure the marshal delegate is byte
		Assert.Contains ("new _JniMarshal_PP_B", actual);
		Assert.DoesNotContain ("new _JniMarshal_PP_Z", actual, StringComparison.Ordinal);
	}

	[TestMethodAttribute]
	public void MethodWithBoolParameter ()
	{
		var klass = new TestClass ("Object", "java.code.MyClass");
		var method = SupportTypeBuilder.CreateMethod (klass, "SetEmpty", options, "void", parameters: new Parameter ("value", "boolean", "bool", false));

		klass.Methods.Add (method);

		var actual = GetGeneratedTypeOutput (klass);

		// Method parameter should be byte
		Assert.Contains ("static unsafe void n_SetEmpty_Z (IntPtr jnienv, IntPtr native__this, sbyte native_value)", actual);

		// Method should convert from 0 or 1
		Assert.Contains ("var value = native_value != 0;", actual);

		// Ensure the marshal delegate is byte
		Assert.Contains ("new _JniMarshal_PPB_V", actual);
		Assert.DoesNotContain ("new _JniMarshal_PPZ_V", actual, StringComparison.Ordinal);
	}

	[TestMethodAttribute]
	public void BoolProperty ()
	{
		var klass = SupportTypeBuilder.CreateClassWithProperty ("MyClass", "com.example.myClass", "IsEmpty", "boolean", options);
		var actual = GetGeneratedTypeOutput (klass);

		// Getter return type should be byte
		Assert.Contains ("static unsafe sbyte n_get_IsEmpty", actual);

		// Getter return statement should convert to 0 or 1
		Assert.Contains ("return __this.IsEmpty ? (sbyte)1 : (sbyte)0", actual);

		// Setter parameter should be byte
		Assert.Contains ("static unsafe void n_set_IsEmpty_Z (IntPtr jnienv, IntPtr native__this, sbyte native_value)", actual);

		// Setter should convert from 0 or 1
		Assert.Contains ("var value = native_value != 0;", actual);

		// Ensure the marshal delegate is byte
		Assert.Contains ("new _JniMarshal_PP_B", actual);
		Assert.DoesNotContain ("new _JniMarshal_PP_Z", actual, StringComparison.Ordinal);
	}

	[TestMethodAttribute]
	public void MethodWithCharReturnType ()
	{
		var klass = new TestClass ("Object", "java.code.MyClass");
		var method = SupportTypeBuilder.CreateMethod (klass, "GetFirstLetter", options, "char");

		klass.Methods.Add (method);

		var actual = GetGeneratedTypeOutput (klass);

		// Return type should be ushort
		Assert.Contains ("static unsafe ushort n_GetFirstLetter", actual);

		// Return statement should convert to ushort
		Assert.Contains ("return (ushort)__this.GetFirstLetter ()", actual);

		// Ensure the marshal delegate is ushort
		Assert.Contains ("new _JniMarshal_PP_s", actual);
		Assert.DoesNotContain ("new _JniMarshal_PP_C", actual, StringComparison.Ordinal);
	}

	[TestMethodAttribute]
	public void MethodWithCharParameter ()
	{
		var klass = new TestClass ("Object", "java.code.MyClass");
		var method = SupportTypeBuilder.CreateMethod (klass, "SetFirstLetter", options, "void", parameters: new Parameter ("value", "char", "char", false));

		klass.Methods.Add (method);

		var actual = GetGeneratedTypeOutput (klass);

		// Method parameter should be ushort
		Assert.Contains ("static unsafe void n_SetFirstLetter_C (IntPtr jnienv, IntPtr native__this, ushort native_value)", actual);

		// Method should convert from ushort to char
		Assert.Contains ("var value = (char)native_value;", actual);

		// Ensure the marshal delegate is ushort
		Assert.Contains ("new _JniMarshal_PPs_V", actual);
		Assert.DoesNotContain ("new _JniMarshal_PPC_V", actual, StringComparison.Ordinal);
	}

	[TestMethodAttribute]
	public void CharProperty ()
	{
		var klass = SupportTypeBuilder.CreateClassWithProperty ("MyClass", "com.example.myClass", "FirstLetter", "char", options);
		var actual = GetGeneratedTypeOutput (klass);

		// Getter return type should be ushort
		Assert.Contains ("static unsafe ushort n_get_FirstLetter", actual);

		// Getter return statement should convert to ushort
		Assert.Contains ("return (ushort)__this.FirstLetter", actual);

		// Setter parameter should be ushort
		Assert.Contains ("static unsafe void n_set_FirstLetter_C (IntPtr jnienv, IntPtr native__this, ushort native_value)", actual);

		// Setter should convert from ushort to char
		Assert.Contains ("var value = (char)native_value;", actual);

		// Ensure the marshal delegate is ushort
		Assert.Contains ("new _JniMarshal_PP_s", actual);
		Assert.DoesNotContain ("new _JniMarshal_PP_C", actual, StringComparison.Ordinal);
	}
}
