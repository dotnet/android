using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Java.Interop.Tools.Generator;
using Java.Interop.Tools.Generator.Enumification;
using MonoDroid.Generation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClassAttribute]
	class EnumGeneratorTests : CodeGeneratorTestBase
	{
		protected new EnumGenerator generator;

		[TestInitialize]
		public void SetUpEnumGenerator ()
		{
			builder = new StringBuilder ();
			writer = new StringWriter (builder);

			generator = new EnumGenerator (writer);
		}

		[TestMethodAttribute]
		public void WriteBasicEnum ()
		{
			var enu = CreateEnum ();
			enu.Value.FieldsRemoved = true;

			generator.WriteEnumeration (new CodeGenerationOptions (), enu, null);

			Assert.AreEqual (GetExpectedEnum (nameof (WriteBasicEnum)), writer.ToString ().NormalizeLineEndings ());
		}

		[TestMethodAttribute]
		public void WriteFlagsEnum ()
		{
			var enu = CreateEnum ();
			enu.Value.BitField = true;
			enu.Value.FieldsRemoved = true;

			generator.WriteEnumeration (new CodeGenerationOptions (), enu, null);

			Assert.AreEqual (GetExpectedEnum (nameof (WriteFlagsEnum)), writer.ToString ().NormalizeLineEndings ());
		}

		[TestMethodAttribute]
		public void WriteEnumWithGens ()
		{
			var enu = CreateEnum ();
			var gens = CreateGens ();

			generator.WriteEnumeration (new CodeGenerationOptions (), enu, gens);
			
			Assert.AreEqual (GetExpectedEnum (nameof (WriteEnumWithGens)), writer.ToString ().NormalizeLineEndings ());
		}

		[TestMethodAttribute]
		public void ObsoletedOSPlatformAttributeSupport ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='android.app' jni-name='android/app'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='ActivityManager' static='false' visibility='public' jni-signature='Landroid/app/ActivityManager;'>
			      <field deprecated='deprecated' final='true' name='RECENT_IGNORE_UNAVAILABLE' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.BIND_CHOOSER_TARGET_SERVICE&quot;' visibility='public' volatile='false' deprecated-since='31' api-since='30' />
			    </class>
			  </package>
			</api>";

			options.UseObsoletedOSPlatformAttributes = true;

			var enu = CreateEnum ();
			var gens = ParseApiDefinition (xml);

			generator.WriteEnumeration (options, enu, gens.ToArray ());

			// Ensure [ObsoletedOSPlatform] and [SupportedOSPlatform] are written
			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Runtime.Versioning.SupportedOSPlatformAttribute(\"android30.0\")][global::System.Runtime.Versioning.ObsoletedOSPlatform(\"android31.0\")]WithExcluded=1"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoleteAttributeSupport ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='android.app' jni-name='android/app'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='ActivityManager' static='false' visibility='public' jni-signature='Landroid/app/ActivityManager;'>
			      <field deprecated='deprecated' final='true' name='RECENT_IGNORE_UNAVAILABLE' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.BIND_CHOOSER_TARGET_SERVICE&quot;' visibility='public' volatile='false' deprecated-since='31' api-since='30' />
			    </class>
			  </package>
			</api>";

			var enu = CreateEnum ();
			var gens = ParseApiDefinition (xml);

			generator.WriteEnumeration (options, enu, gens.ToArray ());

			// Ensure [Obsolete] is written
			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"deprecated\")]WithExcluded=1"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ExperimentalAttributeSupport ()
		{
			// The opt-in markers are on the Java field and on its type (for example, from the package).
			var api = XDocument.Parse (@"<api>
			  <package name='android.app' jni-name='android/app'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='ActivityManager' static='false' visibility='public' jni-signature='Landroid/app/ActivityManager;' kotlin-opt-in='android.app.ExperimentalPackageApi'>
			      <field deprecated='not deprecated' kotlin-opt-in='android.app.ExperimentalFieldApi' final='true' name='RECENT_IGNORE_UNAVAILABLE' jni-signature='I' static='true' type='int' value='1' visibility='public' />
			    </class>
			  </package>
			</api>");

			// A `keep` row: the enum metadata removes the field from api.xml before the generator reads it.
			var mappings = new EnumMappings (string.Empty, string.Empty, "30", false);
			var enums = mappings.ParseFieldMappings (new StringReader ("E,10,android/app/ActivityManager.RECENT_IGNORE_UNAVAILABLE,1,Android.App.RecentTaskFlags,WithExcluded,keep"), [], new AndroidSdkVersion (30), new List<KeyValuePair<string, string>> ());
			mappings.ReadExperimental (enums, api);

			generator.WriteEnumeration (options, enums.Single (), gens: null);

			Assert.Contains ("[global::System.Diagnostics.CodeAnalysis.Experimental(\"ExperimentalFieldApi_AND_ExperimentalPackageApi\")]WithExcluded=1", writer.ToString ().NormalizeLineEndings ());
		}

		[TestMethodAttribute]
		public void ObsoleteFieldButNotEnumAttributeSupport ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='android.app' jni-name='android/app'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='ActivityManager' static='false' visibility='public' jni-signature='Landroid/app/ActivityManager;'>
			      <field deprecated='This constant will be removed in the future version. Use Android.App.RecentTaskFlags enum directly instead of this field.' final='true' name='RECENT_IGNORE_UNAVAILABLE' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.BIND_CHOOSER_TARGET_SERVICE&quot;' visibility='public' volatile='false' deprecated-since='31' api-since='30' />
			    </class>
			  </package>
			</api>";

			var enu = CreateEnum ();
			var gens = ParseApiDefinition (xml);

			generator.WriteEnumeration (options, enu, gens.ToArray ());

			// [Obsolete] should not be written because the value isn't deprecated, just the _field_ is deprecated because we want people to use the enum instead
			Assert.IsFalse (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"deprecated\")]WithExcluded=1"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoletedOSPlatformAttributeOverrideSupport ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='android.app' jni-name='android/app'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='ActivityManager' static='false' visibility='public' jni-signature='Landroid/app/ActivityManager;'>
			      <field deprecated='not deprecated' final='true' name='RECENT_IGNORE_UNAVAILABLE' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.BIND_CHOOSER_TARGET_SERVICE&quot;' visibility='public' volatile='false' api-since='30' />
			    </class>
			  </package>
			</api>";

			options.UseObsoletedOSPlatformAttributes = true;

			var enu = CreateEnum ();
			enu.Value.Members.Single (m => m.EnumMember == "WithExcluded").DeprecatedSince = new AndroidSdkVersion (33);

			var gens = ParseApiDefinition (xml);

			generator.WriteEnumeration (options, enu, gens.ToArray ());

			// The field itself is not deprecated, but [ObsoletedOSPlatform] should be written because we set `DeprecatedSince` on the enum map
			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Runtime.Versioning.ObsoletedOSPlatform(\"android33.0\")]WithExcluded=1"), writer.ToString ());
		}

		[TestMethodAttribute]
		public void ObsoleteAccidentalAddition ()
		{
			var xml = @"<api>
			  <package name='java.lang' jni-name='java/lang'>
			    <class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			  </package>
			  <package name='android.app' jni-name='android/app'>
			    <class abstract='false' deprecated='not deprecated' extends='java.lang.Object' extends-generic-aware='java.lang.Object' jni-extends='Ljava/lang/Object;' final='false' name='ActivityManager' static='false' visibility='public' jni-signature='Landroid/app/ActivityManager;'>
			      <field deprecated='not deprecated' final='true' name='RECENT_IGNORE_UNAVAILABLE' jni-signature='Ljava/lang/String;' static='true' transient='false' type='java.lang.String' type-generic-aware='java.lang.String' value='&quot;android.permission.BIND_CHOOSER_TARGET_SERVICE&quot;' visibility='public' volatile='false' api-since='30' />
			    </class>
			  </package>
			</api>";

			options.UseObsoletedOSPlatformAttributes = true;

			var enu = CreateEnum ();
			enu.Value.Members.Single (m => m.EnumMember == "WithExcluded").DeprecatedSince = new AndroidSdkVersion (-1);

			var gens = ParseApiDefinition (xml);

			generator.WriteEnumeration (options, enu, gens.ToArray ());

			// "-1" is a "magic" API level which adds a message indicating the enum value shouldn't even exist
			Assert.IsTrue (writer.ToString ().NormalizeLineEndings ().Contains ("[global::System.Obsolete(@\"Thisvaluewasincorrectlyaddedtotheenumerationandisnotavalidvalue\")]WithExcluded=1"), writer.ToString ());
		}

		string GetExpectedEnum (string testName)
		{
			var root = Path.GetDirectoryName (Assembly.GetExecutingAssembly ().Location);

			return File.ReadAllText (Path.Combine (root, "Unit-Tests", "EnumGeneratorExpectedResults", $"{testName}.txt")).NormalizeLineEndings ();
		}

		KeyValuePair<string, EnumMappings.EnumDescription> CreateEnum ()
		{
			var enu = new EnumMappings.EnumDescription {
				Members = new List<ConstantEntry> {
					new ConstantEntry { EnumMember = "WithExcluded", Value = "1", JavaSignature = "android/app/ActivityManager.RECENT_IGNORE_UNAVAILABLE", ApiLevel = new AndroidSdkVersion (30) },
					new ConstantEntry { EnumMember = "IgnoreUnavailable", Value = "2", JavaSignature = "android/app/ActivityManager.RECENT_WITH_EXCLUDED" }
				},
				BitField = false,
				FieldsRemoved = false
			};

			return new KeyValuePair<string, EnumMappings.EnumDescription> ("Android.App.RecentTaskFlags", enu);
		}

		GenBase[] CreateGens ()
		{
			var klass = new TestClass (string.Empty, "android.app.ActivityManager");

			klass.Fields.Add (new TestField ("int", "RECENT_IGNORE_UNAVAILABLE"));

			return new [] { klass };
		}
	}
}
