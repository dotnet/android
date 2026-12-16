using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.ApiMerge.Tests;

[TestClass]
public class ApiDescriptionTests
{
	[TestMethod]
	public void MergeUpdatesFieldAttributes ()
	{
		var merged = XDocument.Parse ("""
			<api platform="1">
			  <package name="com.example">
			    <class name="Fields" abstract="false" final="false" deprecated="not deprecated">
			      <field name="count" type="int" type-generic-aware="int" jni-signature="I" visibility="protected" static="true" final="false" volatile="false" deprecated="not deprecated" value="1" />
			      <field name="name" type="java.lang.String" visibility="public" static="false" final="false" volatile="false" deprecated="not deprecated" />
			    </class>
			  </package>
			</api>
			""");
		var newer = XDocument.Parse ("""
			<api platform="2">
			  <package name="com.example">
			    <class name="Fields" abstract="false" final="false" deprecated="not deprecated">
			      <field name="count" type="long" type-generic-aware="long" jni-signature="J" visibility="public" static="false" final="true" volatile="true" deprecated="deprecated" value="2" not-null="true" />
			      <field name="name" type="java.lang.String" visibility="protected" static="false" final="true" volatile="false" deprecated="not deprecated" />
			      <field name="added" type="int" visibility="public" static="false" final="false" volatile="false" deprecated="not deprecated" />
			    </class>
			  </package>
			</api>
			""");
		var latest = XDocument.Parse ("""
			<api platform="3">
			  <package name="com.example">
			    <class name="Fields" abstract="false" final="false" deprecated="not deprecated">
			      <field name="count" type="long" type-generic-aware="long" jni-signature="J" visibility="public" static="false" final="true" volatile="true" deprecated="deprecated" value="3" />
			      <field name="name" type="java.lang.String" visibility="protected" static="false" final="true" volatile="false" deprecated="not deprecated" />
			      <field name="added" type="int" visibility="public" static="false" final="false" volatile="false" deprecated="not deprecated" />
			    </class>
			  </package>
			</api>
			""");

		var api = new ApiDescription (merged, "api-1.xml");
		api.Merge (newer, "api-2.xml");
		Assert.AreEqual ("true", (string?) GetField (merged, "count").Attribute ("not-null"), "not-null should be added from newer input");
		api.Merge (latest, "api-3.xml");

		var count = GetField (merged, "count");
		Assert.AreEqual ("public", (string?) count.Attribute ("visibility"), "visibility should be widened");
		Assert.AreEqual ("int", (string?) count.Attribute ("type"));
		Assert.AreEqual ("int", (string?) count.Attribute ("type-generic-aware"));
		Assert.AreEqual ("I", (string?) count.Attribute ("jni-signature"));
		Assert.AreEqual ("true", (string?) count.Attribute ("static"));
		Assert.AreEqual ("true", (string?) count.Attribute ("volatile"));
		Assert.IsNull (count.Attribute ("not-null"), "not-null should be removed when absent in newer input");
		Assert.AreEqual ("3", (string?) count.Attribute ("value"));
		Assert.AreEqual ("deprecated", (string?) count.Attribute ("deprecated"));
		Assert.AreEqual ("2", (string?) count.Attribute ("deprecated-since"));
		Assert.AreEqual ("false", (string?) count.Attribute ("final"), "final should keep the earliest binding shape");

		var name = GetField (merged, "name");
		Assert.AreEqual ("public", (string?) name.Attribute ("visibility"), "visibility should not be narrowed");
		Assert.AreEqual ("false", (string?) name.Attribute ("final"), "final should keep the earliest binding shape");

		var added = GetField (merged, "added");
		Assert.AreEqual ("api-2.xml", (string?) added.Attribute ("merge.SourceFile"), "field source should keep its introduction API");
	}

	static XElement GetField (XDocument api, string name)
	{
		var field = api.Descendants ("field").SingleOrDefault (f => (string?) f.Attribute ("name") == name);
		Assert.IsNotNull (field, $"field '{name}' not found");
		return field;
	}
}
