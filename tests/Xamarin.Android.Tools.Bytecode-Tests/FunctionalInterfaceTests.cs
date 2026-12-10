#nullable enable

using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class FunctionalInterfaceTests : ClassFileFixture
	{
		[TestMethod]
		[DataRow ("SamAction.class", true, DisplayName = "Kotlin fun interface")]
		[DataRow ("OrdinarySam.class", false, DisplayName = "Kotlin interface")]
		[DataRow ("ObjectMethodsSam.class", true, DisplayName = "Java SAM with equals, default and static methods")]
		[DataRow ("TypeEvaluator.class", true, DisplayName = "Generic Java SAM")]
		[DataRow ("IParameterInterface.class", false, DisplayName = "Java interface with three methods")]
		[DataRow ("IJavaInterface.class", false, DisplayName = "Java interface that extends Runnable")]
		public void ExportsFunctionalInterfaceAttribute (string resource, bool expected)
		{
			var type = LoadClassFile (resource);
			KotlinFixups.Fixup (new List<ClassFile> { type });

			var value = new XmlClassDeclarationBuilder (type).ToXElement ().Attribute ("functional-interface")?.Value;
			Assert.AreEqual (expected ? "true" : null, value);
		}
	}
}
