#nullable enable

using System.Linq;
using Java.Interop.Tools.Cecil;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Cecil;

namespace Java.Interop.Tools.JavaCallableWrappersTests
{
	[TestClass]
	public class MethodDefinitionRocksTests
	{
		[TestMethod]
		[DataRow (true, "Derived,Middle,Base")]
		[DataRow (false, "Derived")]
		public void GetOverriddenMethods (bool inherit, string expected)
		{
			using var module = ModuleDefinition.CreateModule ("Overrides", ModuleKind.Dll);
			TypeDefinition? parent = null;
			foreach (var name in new [] { "Base", "Middle", "Derived" }) {
				var type = new TypeDefinition ("Test", name, TypeAttributes.Public | TypeAttributes.Abstract, parent);
				module.Types.Add (type);
				var attributes = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Abstract;
				if (parent is null)
					attributes |= MethodAttributes.NewSlot;
				type.Methods.Add (new MethodDefinition ("Override", attributes, module.TypeSystem.Void));
				parent = type;
			}
			Assert.IsNotNull (parent);

			var methods = MethodDefinitionRocks.GetOverriddenMethods (parent.Methods.Single (), inherit, new TypeDefinitionCache ());

			Assert.AreEqual (expected, string.Join (",", methods.Select (method => method.DeclaringType.Name)));
		}
	}
}
