using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tools.Bytecode;

namespace Xamarin.Android.Tools.BytecodeTests
{
	[TestClass]
	public class KotlinSuspendTests : ClassFileFixture
	{
		[TestMethod]
		public void Fixup_SetsKotlinSuspendReturnType ()
		{
			var klass = LoadClassFile ("SuspendFunctions.class");
			KotlinFixups.Fixup (new List<ClassFile> { klass });

			string GetReturnType (string name) => klass.Methods.Single (m => m.Name == name).KotlinSuspendReturnType;

			Assert.AreEqual ("kotlin/Int", GetReturnType ("getInt"));
			Assert.AreEqual ("kotlin/String?", GetReturnType ("getNullableString"));
			Assert.AreEqual ("kotlin/Unit", GetReturnType ("doWork"));
			Assert.AreEqual ("kotlin/Any?", GetReturnType ("echo"));
			Assert.IsNull (GetReturnType ("notSuspend"));
		}

		[TestMethod]
		public void ExportsSealedInterfaceAttribute ()
		{
			var klass = LoadClassFile ("SuspendSource.class");
			AddClassAttribute (klass, "PermittedSubclasses");

			var value = new XmlClassDeclarationBuilder (klass).ToXElement ().Attribute ("sealed")?.Value;

			Assert.AreEqual ("true", value);
		}

		static void AddClassAttribute (ClassFile klass, string name)
		{
			var encoded = Encoding.UTF8.GetBytes (name);
			using var stream = new MemoryStream ();
			stream.WriteByte ((byte) (encoded.Length >> 8));
			stream.WriteByte ((byte) encoded.Length);
			stream.Write (encoded, 0, encoded.Length);
			stream.Position = 0;
			klass.ConstantPool.Add (new ConstantPoolUtf8Item (klass.ConstantPool, stream));
			klass.Attributes.Add (new NamedAttribute (klass.ConstantPool, (ushort) (klass.ConstantPool.Count - 1)));
		}

		sealed class NamedAttribute : AttributeInfo
		{
			public NamedAttribute (ConstantPool constantPool, ushort nameIndex)
				: base (constantPool, nameIndex, Stream.Null)
			{
			}
		}
	}
}
