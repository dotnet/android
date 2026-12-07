using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Tools.ApiXmlAdjuster.Tests
{
	[TestClass]
	public class OverrideMarkerTest
	{
		static JavaApi api;
		
		[ClassInitialize]
		public static void SetupFixture (TestContext context)
		{
			api = JavaApiTestHelper.GetLoadedApi ();
			api.Resolve ();
			api.CreateGenericInheritanceMapping ();
			api.MarkOverrides ();
		}
		
		[TestMethod]
		public void InstantiatedGenericArgumentName ()
		{
			var kls = api.FindNonGenericType ("android.database.ContentObservable") as JavaClass;
			var method = kls.Members.OfType<JavaMethod> ().First (m => m.Name == "registerObserver");
			Assert.IsNotNull (method, "registerObserver() not found.");
			var para = method.Parameters.FirstOrDefault ();
			Assert.IsNotNull (para, "Expected parameter, not found.");
			Assert.AreEqual (method.Parameters.First (), method.Parameters.Last (), "There should be only one parameter.");
			Assert.AreEqual ("T", para.InstantiatedGenericArgumentName, "InstantiatedGenericArgumentName mismatch");
		}

		[TestMethod]
		public void AncestralOverrides ()
		{
			string xml = @"<api>
  <package name='XXX'>
    <class abstract='true' deprecated='not deprecated' extends='android.app.ExpandableListActivity' extends-generic-aware='android.app.ExpandableListActivity' final='false' name='SherlockExpandableListActivity' static='false' visibility='public' jni-signature='Landroid/app/ExpandableListActivity;'>
      <method abstract='false' deprecated='not deprecated' final='false' name='addContentView' native='false' return='void' static='false' synchronized='false' visibility='public' jni-signature='(Landroid/view/View;Landroid/view/ViewGroup$LayoutParams;)V'>
        <parameter name = 'view' type='android.view.View' jni-type='Landroid/view/View;'>
        </parameter>
        <parameter name = 'params' type='android.view.ViewGroup.LayoutParams' jni-type='Landroid/view/ViewGroup$LayoutParams;'>
        </parameter>
      </method>
    </class>
  </package>
</api>";
			var xapi = JavaApiTestHelper.GetLoadedApi ();
			using (var xr = XmlReader.Create (new StringReader (xml)))
				xapi.Load (xr, false);
			xapi.Resolve ();
			xapi.CreateGenericInheritanceMapping ();
			xapi.MarkOverrides ();
			var t = xapi.AllPackages.First (_ => _.Name == "XXX").AllTypes.First (_ => _.Name == "SherlockExpandableListActivity");
			var m = t.Members.OfType<JavaMethod> ().First (_ => _.Name == "addContentView");
			Assert.IsNotNull (m.BaseMethod, "base method not found");
		}

		[TestMethod]
		public void GenericConstructors ()
		{
			string xml = @"<api>
  <package name='XXX'>
    <class abstract='true' deprecated='not deprecated' final='false' name='GenericConstructors' static='false' visibility='public' jni-signature='Landroid/app/GenericConstructors'>
      <constructor deprecated='not deprecated' final='false' name='GenericConstructors' static='false' visibility='public' jni-signature='(LTTE;)V'>
        <typeParameters>
          <typeParameter name='E' interfaceBounds='' jni-interfaceBounds='' />
        </typeParameters>
        <parameter name = 'e' type='E' jni-type='TE;'>
        </parameter>
      </constructor>
    </class>
  </package>
</api>";
			var xapi = new JavaApi ();
			using (var xr = XmlReader.Create (new StringReader (xml)))
				xapi.Load (xr, false);
			xapi.StripNonBindables ();
			xapi.Resolve ();
			xapi.CreateGenericInheritanceMapping ();
			xapi.MarkOverrides ();
			xapi.FindDefects ();
			var sw = new StringWriter ();
			using (var xw = XmlWriter.Create (sw))
				xapi.Save (xw);
			xapi = new JavaApi ();
			using (var xr = XmlReader.Create (new StringReader (sw.ToString ())))
				xapi.Load (xr, true);
			var t = xapi.AllPackages.First (_ => _.Name == "XXX").AllTypes.First (_ => _.Name == "GenericConstructors");
			var m = t.Members.OfType<JavaConstructor> ().FirstOrDefault ();
			Assert.IsNotNull (m.TypeParameters, "constructor not found");
		}

		[TestMethod]
		public void CovariantReturnOverrides ()
		{
			static string Method (string ret, bool synthetic = false) =>
				$"<method abstract='false' deprecated='not deprecated' final='false' name='copy' native='false' return='{ret}' static='false' synchronized='false' synthetic='{(synthetic ? "true" : "false")}' visibility='public' />";
			static string Class (string name, string extends, params string [] methods) =>
				$"<class abstract='false' deprecated='not deprecated' extends='{extends}' extends-generic-aware='{extends}' final='false' name='{name}' static='false' visibility='public'>{string.Join ("", methods)}</class>";

			string xml = $"""
				<api>
				  <package name='XXX'>
				    <interface abstract='true' deprecated='not deprecated' final='false' name='IBase' static='false' visibility='public' />
				    <interface abstract='true' deprecated='not deprecated' final='false' name='IDerived' static='false' visibility='public'>
				      <implements name='XXX.IBase' name-generic-aware='XXX.IBase' />
				    </interface>
				    {Class ("Base", "java.lang.Object", Method ("XXX.Base"))}
				    {Class ("Mid", "XXX.Base", Method ("XXX.Base", synthetic: true), Method ("XXX.Mid"))}
				    {Class ("Derived", "XXX.Mid", Method ("XXX.Derived"))}
				    {Class ("Same", "XXX.Derived", Method ("XXX.Derived"))}
				    {Class ("InterfaceMid", "java.lang.Object", Method ("XXX.IBase"), Method ("XXX.IDerived"))}
				    {Class ("InterfaceLeaf", "XXX.InterfaceMid", Method ("XXX.IDerived"))}
				  </package>
				</api>
				""";
			var xapi = JavaApiTestHelper.GetLoadedApi ();
			using (var xr = XmlReader.Create (new StringReader (xml)))
				xapi.Load (xr, false);
			xapi.Resolve ();
			xapi.CreateGenericInheritanceMapping ();
			xapi.MarkOverrides ();

			JavaClass Find (string name) => (JavaClass) xapi.AllPackages.First (_ => _.Name == "XXX").AllTypes.First (_ => _.Name == name);
			var derived = Find ("Derived").Members.OfType<JavaMethod> ().Single ();
			Assert.AreEqual ("XXX.Mid", derived.BaseMethod?.Method?.Return, "Base method must be the non-synthetic method with the most specific return type.");
			var interfaceLeaf = Find ("InterfaceLeaf").Members.OfType<JavaMethod> ().Single ();
			Assert.AreEqual ("XXX.IDerived", interfaceLeaf.BaseMethod?.Method?.Return);

			var sw = new StringWriter ();
			using (var xw = XmlWriter.Create (sw))
				xapi.Save (xw);
			var saved = XDocument.Parse (sw.ToString ());
			string [] Saved (string name) => saved.Descendants ("package").Single (p => p.Attribute ("name")?.Value == "XXX").Elements ("class").Single (c => c.Attribute ("name")?.Value == name)
				.Elements ("method").Select (m => m.Attribute ("return")?.Value ?? "").ToArray ();

			Assert.AreEqual ("XXX.Mid", string.Join (",", Saved ("Mid")));
			Assert.AreEqual ("XXX.Derived", string.Join (",", Saved ("Derived")));
			Assert.AreEqual (0, Saved ("Same").Length);
		}
	}
}

