using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Tools.ApiXmlAdjuster.Tests
{
	[TestClass]
	public class TypeResolverTest
	{
		static JavaApi api;
		
		[ClassInitialize]
		public static void SetupFixture (TestContext context)
		{
			api = JavaApiTestHelper.GetLoadedApi ();
			api.Resolve ();
		}
		
		[TestMethod]
		public void TypeReferenceEquals ()
		{
			var intRef = JavaTypeReference.Int;
			Assert.AreEqual (JavaTypeReference.Int, intRef, "primitive types 2");

			var dummyType = new JavaClass (new JavaPackage (api) { Name = string.Empty }) { Name = "Dummy" };
			var tps = new JavaTypeParameters (dummyType);
			var gt = new JavaTypeParameter (tps) { Name = "T" };
			Assert.AreEqual (new JavaTypeReference (gt, null), new JavaTypeReference (new JavaTypeParameter (tps) { Name = "T"}, null), "type parameters");
			Assert.AreNotEqual (new JavaTypeReference (gt, null), new JavaTypeReference (new JavaTypeParameter (tps) { Name = "U"}, null), "type parameters 2");
			Assert.AreNotEqual (new JavaTypeReference (gt, null), new JavaTypeReference (gt, "[]"), "type parameters: array vs. non-array");
			Assert.AreEqual (new JavaTypeReference (gt, "[]"), new JavaTypeReference (gt, "[]"), "type parameters: array vs. array");
			
			var type = new JavaClass (new JavaPackage (api) { Name = string.Empty }) { Name = "T" };
			Assert.AreEqual (new JavaTypeReference (type, null, null), new JavaTypeReference (type, null, null), "type vs. type");
			Assert.AreNotEqual (new JavaTypeReference (type, null, "[]"), new JavaTypeReference (type, null, null), "type: array vs. non array");
			Assert.AreNotEqual (new JavaTypeReference (type, null, "[]"), new JavaTypeReference (type, null, "[][]"), "type: array vs. array of array");
			Assert.AreNotEqual (new JavaTypeReference (type, null, null), new JavaTypeReference (new JavaTypeParameter (tps) { Name = "T"}, null), "type vs. type parameters");

			Assert.AreNotEqual (new JavaTypeReference (gt, "[]"), new JavaTypeReference (type, null, null), "type: array vs. non array");
			Assert.AreNotEqual (new JavaTypeReference (type, null, "[]"), new JavaTypeReference (type, null, "[][]"), "type: array vs. array of array");
		}
		
		[TestMethod]
		public void TestResolvedTypes ()
		{
			var type = api.FindNonGenericType ("android.database.ContentObservable");
			Assert.IsNotNull (type, "type not found");
			var kls = type as JavaClass;
			Assert.IsNotNull (kls, "type was not class");
			Assert.IsNotNull (kls.ResolvedExtends, "extends not resolved.");
			Assert.IsNotNull (kls.ResolvedExtends.ReferencedType, "referenced type is not correctly resolved");
		}

		[TestMethod]
		public void ResolveGenericArguments ()
		{
			var type = api.FindNonGenericType ("java.util.concurrent.ConcurrentHashMap");
			Assert.IsNotNull (type, "type not found");
			var kls = type as JavaClass;
			Assert.IsNotNull (kls, "type was not class");
			var method = kls.Members.OfType<JavaMethod> ().First (m => m.Name == "searchEntries");
			Assert.IsNotNull (method, "method not found.");
			var para = method.Parameters [1];
			Assert.AreEqual ("java.util.function.Function<java.util.Map.Entry<K, V>, ? extends U>",
			                 para.ResolvedType.ToString (),
			                 "referenced type is not correctly resolved");
		}

		[TestMethod]
		public void IntentServiceHack ()
		{
			// https://github.com/xamarin/java.interop/issues/717
			var api = JavaApiTestHelper.GetLoadedApi ();

			// Create "net.dot.android.app" package
			var net_dot_android_app = new JavaPackage (api) { Name = "net.dot.android.app", JniName = "net/dot/android/app" };
			api.Packages.Add (net_dot_android_app.Name, net_dot_android_app);

			// Remove "android.app.IntentService" type
			var android_app = api.AllPackages.Single (p => p.Name == "android.app");
			var intent_service = android_app.AllTypes.Single (t => t.Name == "IntentService");
			android_app.RemoveType (intent_service);

			// Create new "net.dot.android.app.IntentService" type
			var new_intent_service = new JavaClass (net_dot_android_app) {
				Name = intent_service.Name,
			};

			net_dot_android_app.AddType (new_intent_service);

			api.Resolve ();

			// Ensure we can resolve the type by either name
			Assert.AreSame (new_intent_service, api.FindNonGenericType ("android.app.IntentService"));
			Assert.AreSame (new_intent_service, api.FindNonGenericType ("net.dot.android.app.IntentService"));
		}
	}
}

