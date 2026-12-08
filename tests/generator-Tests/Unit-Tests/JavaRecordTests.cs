using System.IO;
using System.Linq;
using System.Xml;

using Java.Interop.Tools.JavaTypeSystem;
using Java.Interop.Tools.JavaTypeSystem.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MonoDroid.Generation;

namespace generatortests
{
	[TestClassAttribute]
	class JavaRecordTests : CodeGeneratorTestBase
	{
		// class-parse output for:
		//
		//   public interface Named { String name (); }
		//   public record Point (int x, String label, int[] values, String name) implements Named { }
		const string ApiXml = """
			<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			    <class abstract='true' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='Record' static='false' visibility='public' jni-signature='Ljava/lang/Record;' />
			  </package>
			  <package name='com.example' jni-name='com/example'>
			    <interface abstract='true' deprecated='not deprecated' final='false' name='Named' static='false' visibility='public' jni-signature='Lcom/example/Named;'>
			      <method abstract='true' deprecated='not deprecated' final='false' name='name' jni-signature='()Ljava/lang/String;' bridge='false' native='false' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
			    </interface>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Record' extends-generic-aware='java.lang.Record' jni-extends='Ljava/lang/Record;' final='true' name='Point' static='false' visibility='public' jni-signature='Lcom/example/Point;' record-components='x,label,values,name'>
			      <implements name='com.example.Named' name-generic-aware='com.example.Named' jni-type='Lcom/example/Named;' />
			      <constructor deprecated='not deprecated' final='false' name='Point' jni-signature='(ILjava/lang/String;[ILjava/lang/String;)V' bridge='false' static='false' synthetic='false' visibility='public'>
			        <parameter name='x' type='int' jni-type='I' />
			        <parameter name='label' type='java.lang.String' jni-type='Ljava/lang/String;' />
			        <parameter name='values' type='int[]' jni-type='[I' />
			        <parameter name='name' type='java.lang.String' jni-type='Ljava/lang/String;' />
			      </constructor>
			      <method abstract='false' deprecated='not deprecated' final='false' name='x' jni-signature='()I' bridge='false' native='false' return='int' jni-return='I' static='false' synchronized='false' synthetic='false' visibility='public' />
			      <method abstract='false' deprecated='not deprecated' final='false' name='label' jni-signature='()Ljava/lang/String;' bridge='false' native='false' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
			      <method abstract='false' deprecated='not deprecated' final='false' name='values' jni-signature='()[I' bridge='false' native='false' return='int[]' jni-return='[I' static='false' synchronized='false' synthetic='false' visibility='public' />
			      <method abstract='false' deprecated='not deprecated' final='false' name='name' jni-signature='()Ljava/lang/String;' bridge='false' native='false' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
			    </class>
			  </package>
			</api>
			""";

		[TestMethodAttribute]
		public void RecordComponents ()
		{
			var gens = ParseApiDefinition (Adjust (ApiXml));
			var output = GetGeneratedTypeOutput (gens.Single (g => g.Name == "Point"));

			Assert.Contains ("public int X {", output);
			Assert.Contains ("public string Label {", output);
			// Arrays and interface implementations stay methods.
			Assert.Contains ("public int[] Values ()", output);
			Assert.Contains ("public string Name ()", output);

			Assert.Contains ("public void Deconstruct (out int x, out string label, out int[] values, out string name)", output);
			Assert.Contains ("x = this.X;", output);
			Assert.Contains ("values = this.Values ();", output);
		}

		// Like CodeGenerator, run the api.xml through the JavaTypeSystem adjuster, which must keep `record-components`.
		static string Adjust (string apiXml)
		{
			var references = JavaXmlApiImporter.ParseString (
				"<api><package name='java.lang' jni-name='java/lang'>" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='String' static='false' visibility='public' jni-signature='Ljava/lang/String;' />" +
				"</package></api>");
			var types = new JavaTypeCollection ();
			foreach (var reference in references.TypesFlattened.Values)
				types.AddReferencedType (reference);
			JavaXmlApiImporter.ParseString (apiXml, types);
			types.ResolveCollection ();

			var adjusted = new StringWriter ();
			using (var xw = XmlWriter.Create (adjusted))
				JavaXmlApiExporter.Save (types, xw);
			return adjusted.ToString ();
		}
	}
}
