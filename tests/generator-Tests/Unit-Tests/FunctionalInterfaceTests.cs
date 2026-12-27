#nullable enable

using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClass]
	public class FunctionalInterfaceTests
	{
		[TestMethod]
		public void GeneratesDelegateOverloadsForJavaFunctionalInterfaces ()
		{
			const string api = """
				<api>
				  <package name="java.lang" jni-name="java/lang">
				    <class abstract="false" deprecated="not deprecated" final="false" name="Object" static="false" visibility="public" jni-signature="Ljava/lang/Object;" />
				    <interface abstract="true" deprecated="not deprecated" final="false" name="Runnable" static="false" visibility="public" jni-signature="Ljava/lang/Runnable;" functional-interface="true">
				      <method abstract="true" deprecated="not deprecated" final="false" name="run" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="public" jni-signature="()V" />
				    </interface>
				  </package>
				  <package name="com.example" jni-name="com/example">
				    <interface abstract="true" deprecated="not deprecated" final="false" name="Callback" static="false" visibility="public" jni-signature="Lcom/example/Callback;" functional-interface="true">
				      <typeParameters>
				        <typeParameter name="T" classBound="java.lang.Object" jni-classBound="Ljava/lang/Object;" />
				      </typeParameters>
				      <method abstract="true" deprecated="not deprecated" final="false" name="onResult" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="public" jni-signature="(Ljava/lang/Object;)V">
				        <parameter name="value" type="T" jni-type="TT;" />
				      </method>
				    </interface>
				    <interface abstract="true" deprecated="not deprecated" final="false" name="Comparer" static="false" visibility="public" jni-signature="Lcom/example/Comparer;" functional-interface="true">
				      <method abstract="true" deprecated="not deprecated" final="false" name="compare" native="false" return="int" jni-return="I" static="false" synchronized="false" visibility="public" jni-signature="(II)I">
				        <parameter name="a" type="int" jni-type="I" />
				        <parameter name="b" type="int" jni-type="I" />
				      </method>
				      <method abstract="true" deprecated="not deprecated" final="false" name="equals" native="false" return="boolean" jni-return="Z" static="false" synchronized="false" visibility="public" jni-signature="(Ljava/lang/Object;)Z">
				        <parameter name="obj" type="java.lang.Object" jni-type="Ljava/lang/Object;" />
				      </method>
				    </interface>
				    <interface abstract="true" deprecated="not deprecated" final="false" name="OnDoneListener" static="false" visibility="public" jni-signature="Lcom/example/OnDoneListener;" functional-interface="true">
				      <method abstract="true" deprecated="not deprecated" final="false" name="onDone" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="public" jni-signature="()V" />
				    </interface>
				    <class abstract="false" deprecated="not deprecated" extends="java.lang.Object" extends-generic-aware="java.lang.Object" jni-extends="Ljava/lang/Object;" final="false" name="Outer" static="false" visibility="public" jni-signature="Lcom/example/Outer;">
				      <method abstract="false" deprecated="not deprecated" final="false" name="schedule" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="protected" jni-signature="(Lcom/example/Outer$Task;)V">
				        <parameter name="task" type="com.example.Outer.Task" jni-type="Lcom/example/Outer$Task;" not-null="true" />
				      </method>
				    </class>
				    <interface abstract="true" deprecated="not deprecated" final="false" name="Outer.Task" static="true" visibility="protected" jni-signature="Lcom/example/Outer$Task;" functional-interface="true">
				      <method abstract="true" deprecated="not deprecated" final="false" name="run" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="public" jni-signature="()V" />
				    </interface>
				    <class abstract="false" deprecated="not deprecated" extends="java.lang.Object" extends-generic-aware="java.lang.Object" jni-extends="Ljava/lang/Object;" final="false" name="Worker" static="false" visibility="public" jni-signature="Lcom/example/Worker;">
				      <method abstract="false" deprecated="not deprecated" final="false" name="fetch" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="public" jni-signature="(Lcom/example/Callback;)V">
				        <parameter name="callback" type="com.example.Callback&lt;java.lang.String&gt;" jni-type="Lcom/example/Callback;" not-null="true" />
				      </method>
				      <method abstract="false" deprecated="not deprecated" final="false" name="sort" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="public" jni-signature="(Lcom/example/Comparer;)V">
				        <parameter name="comparer" type="com.example.Comparer" jni-type="Lcom/example/Comparer;" not-null="true" />
				      </method>
				      <method abstract="false" deprecated="not deprecated" final="false" name="optional" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="public" jni-signature="(Lcom/example/Comparer;)V">
				        <parameter name="comparer" type="com.example.Comparer" jni-type="Lcom/example/Comparer;" />
				      </method>
				      <method abstract="false" deprecated="not deprecated" final="false" name="setOnDoneListener" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="public" jni-signature="(Lcom/example/OnDoneListener;)V">
				        <parameter name="listener" type="com.example.OnDoneListener" jni-type="Lcom/example/OnDoneListener;" not-null="true" />
				      </method>
				      <method abstract="false" deprecated="not deprecated" final="false" name="post" native="false" return="void" jni-return="V" static="false" synchronized="false" visibility="public" jni-signature="(Ljava/lang/Runnable;)V">
				        <parameter name="action" type="java.lang.Runnable" jni-type="Ljava/lang/Runnable;" not-null="true" />
				      </method>
				    </class>
				  </package>
				</api>
				""";
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api, includeFunctionalInterfaceAdapters: true).Output;

			Assert.Contains ("public void Fetch (global::System.Action<Java.Lang.Object> @callback)", output);
			Assert.Contains ("void Com.Example.ICallback.OnResult (Java.Lang.Object value)", output);
			Assert.Contains ("public void Sort (global::System.Func<int, int, int> comparer)", output);
			Assert.Contains ("int Com.Example.IComparer.Compare (int a, int b)", output);
			Assert.DoesNotContain ("Optional (global::System.", output);
			Assert.DoesNotContain ("SetOnDoneListener (global::System.", output);
			Assert.DoesNotContain ("Post (global::System.", output);
			// A protected nested interface: the adapter's Java peer in another package could not implement it.
			Assert.Contains ("void Schedule (Com.Example.Outer.ITask task)", output);
			Assert.DoesNotContain ("Schedule (global::System.", output);
		}

		[TestMethod]
		public void GeneratesDelegateOverloadsForNonNullableFunInterfaces ()
		{
			var api = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"SamAction.class", "SamTransform.class", "OtherSamAction.class", "SamVarargs.class", "AnySamAction.class", "OrdinarySam.class", "FunInterfaces.class", "SamCaller.class");
			var document = XDocument.Parse (api);
			var root = document.Root ?? throw new InvalidOperationException ("The fixture API must have a root element.");
			root.Add (
				new XElement ("package",
					new XAttribute ("name", "kotlin"),
					new XAttribute ("jni-name", "kotlin"),
					new XElement ("class",
						new XAttribute ("abstract", "false"),
						new XAttribute ("deprecated", "not deprecated"),
						new XAttribute ("final", "true"),
						new XAttribute ("name", "Unit"),
						new XAttribute ("static", "false"),
						new XAttribute ("visibility", "public"),
						new XAttribute ("jni-signature", "Lkotlin/Unit;"))),
				new XElement ("package",
					new XAttribute ("name", "kotlin.jvm.functions"),
					new XAttribute ("jni-name", "kotlin/jvm/functions"),
					new XElement ("interface",
						new XAttribute ("abstract", "true"),
						new XAttribute ("deprecated", "not deprecated"),
						new XAttribute ("final", "false"),
						new XAttribute ("name", "Function1"),
						new XAttribute ("static", "false"),
						new XAttribute ("visibility", "public"),
						new XAttribute ("jni-signature", "Lkotlin/jvm/functions/Function1;"))));
			var type = document.Descendants ("class").Single (c => c.Attribute ("name")?.Value == "FunInterfaces");
			type.Add (new XElement ("method",
				new XAttribute ("abstract", "false"),
				new XAttribute ("deprecated", "not deprecated"),
				new XAttribute ("final", "true"),
				new XAttribute ("jni-signature", "(Lkotlin/jvm/functions/Function1;)V"),
				new XAttribute ("name", "runAny"),
				new XAttribute ("native", "false"),
				new XAttribute ("return", "void"),
				new XAttribute ("jni-return", "V"),
				new XAttribute ("static", "false"),
				new XAttribute ("synchronized", "false"),
				new XAttribute ("visibility", "public"),
				new XElement ("parameter",
					new XAttribute ("name", "action"),
					new XAttribute ("type", "kotlin.jvm.functions.Function1"),
					new XAttribute ("jni-type", "Lkotlin/jvm/functions/Function1;"),
					new XAttribute ("kotlin-function-type", "(kotlin/Any) -> kotlin/Unit"))));
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (document.ToString (), includeFunctionalInterfaceAdapters: true).Output;

			Assert.Contains ("public void Run (global::System.Action<int> action)", output);
			Assert.Contains ("public string Map (global::System.Func<int, string, string> transform)", output);
			Assert.Contains ("global::__FunctionalInterfaces.Interface1.From (action)", output);
			Assert.Contains ("public static void Run (this Xat.Bytecode.Tests.ISamCaller self, global::System.Action<int> action)", output);
			Assert.Contains ("public void RunVarargs (global::System.Action<int[]> action)", output);
			Assert.Contains ("void Xat.Bytecode.Tests.ISamVarargs.Accept (params int[] values)", output);
			Assert.Contains ("public void RunAny (Xat.Bytecode.Tests.IAnySamAction action)", output);
			Assert.DoesNotContain ("RunAny (global::System.Action<Java.Lang.Object>", output);
			Assert.DoesNotContain ("RunAny (global::System.Action<global::Java.Lang.Object>", output);
			Assert.DoesNotContain ("Optional (global::System.Action", output);
			Assert.DoesNotContain ("Ordinary (global::System.Action", output);
			Assert.DoesNotContain ("Collide (global::System.Action", output);
		}

		[TestMethod]
		public void GeneratesFunInterfaceAdaptersWithNullableAnnotationsEnabled ()
		{
			var api = KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"SamAction.class", "SamTransform.class", "OtherSamAction.class", "SamVarargs.class", "AnySamAction.class", "OrdinarySam.class", "FunInterfaces.class");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (
				api, nullableReferenceTypes: true, includeFunctionalInterfaceAdapters: true).Output;

			Assert.Contains ("#nullable enable", output);
			Assert.Contains ("global::System.Func<int, string?, string>", output);
			Assert.Contains ("Transform (int value, string? text)", output);
		}
	}
}
