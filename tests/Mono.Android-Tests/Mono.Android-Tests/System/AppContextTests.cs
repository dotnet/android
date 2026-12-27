using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace SystemTests
{
	[TestClass]
	[TestCategory ("RuntimeConfig")]
	public class AppContextTests
	{
		public static readonly object [][] GetDataSource = {
			new object [] {
				/* name */     "test_bool",
				/* expected */ "true",
			},
			new object [] {
				/* name */     "test_integer",
				/* expected */ "42",
			},
			new object [] {
				/* name */     "test_string",
				/* expected */ "foo",
			},
		};

		[TestMethod]
		[DynamicData (nameof (GetDataSource))]
		public void GetData (string name, string expected)
		{
			Assert.AreEqual (expected, AppContext.GetData (name));
		}

		public static readonly object [][] TestPrivateSwitchesSource = {
			new object [] {
				/* className */    "System.LocalAppContextSwitches, System.Private.CoreLib",
				/* propertyName */ "ForceInterpretedInvoke",
				/* expected */     true,
			},
			new object [] {
				/* className */    "System.Diagnostics.Metrics.Meter, System.Diagnostics.DiagnosticSource",
				/* propertyName */ "<IsSupported>k__BackingField",
#if DEBUG
				/* expected */     true,
#else   // !DEBUG
				/* expected */     false,
#endif  // !DEBUG
			},
		};

		[TestMethod]
		[TestCategory ("NativeAOTIgnore")] // These switches only exist in Mono & CoreCLR BCL assemblies
		[DynamicDependency (DynamicallyAccessedMemberTypes.All, "System.LocalAppContextSwitches", "System.Private.CoreLib")]
		[DynamicDependency (DynamicallyAccessedMemberTypes.All, "System.Diagnostics.Metrics.Meter", "System.Diagnostics.DiagnosticSource")]
		[DynamicData (nameof (TestPrivateSwitchesSource))]
		public void TestPrivateSwitches (
				string className,
				string propertyName,
				object expected)
		{
			const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
			var type = PrivateSwitchHelpers.GetSwitchType (className);
			if (type.GetProperty (propertyName, flags) is PropertyInfo property) {
				Assert.AreEqual (expected, property.GetValue (null));
			} else if (type.GetField (propertyName, flags) is FieldInfo field) {
				Assert.AreEqual (expected, field.GetValue (null));
			} else {
				Assert.Fail ($"Unknown member: {className}.{propertyName}");
			}
		}

		// `AppContext.BaseDirectory` is backed by the `APP_CONTEXT_BASE_DIRECTORY` host property,
		// which every runtime must set to `Context.getFilesDir()`. When it is left unset, the
		// `AppContext.GetBaseDirectoryCore()` fallback returns something useless on Android:
		// the empty string on CoreCLR (assemblies are embedded, so `Assembly.Location` is empty)
		// and `/system/bin/` on NativeAOT (that is where `app_process64` lives).
		[TestMethod]
		public void BaseDirectoryIsFilesDir ()
		{
			var filesDir = Android.App.Application.Context.FilesDir;
			if (filesDir == null) {
				Assert.Fail ("`Context.FilesDir` was null.");
				return;
			}

			// .NET always terminates `AppContext.BaseDirectory` with a directory separator. Android
			// does not return one today, but normalize instead of assuming it never will.
			string expected = filesDir.AbsolutePath.TrimEnd ('/') + "/";
			Assert.AreEqual (expected, AppContext.BaseDirectory);
		}
	}

	file static class PrivateSwitchHelpers
	{
		[return: DynamicallyAccessedMembers (
			DynamicallyAccessedMemberTypes.PublicProperties |
			DynamicallyAccessedMemberTypes.NonPublicProperties |
			DynamicallyAccessedMemberTypes.PublicFields |
			DynamicallyAccessedMemberTypes.NonPublicFields)]
		internal static Type GetSwitchType (string className) => className switch {
			"System.LocalAppContextSwitches, System.Private.CoreLib" =>
				Type.GetType ("System.LocalAppContextSwitches, System.Private.CoreLib", throwOnError: true),
			"System.Diagnostics.Metrics.Meter, System.Diagnostics.DiagnosticSource" =>
				Type.GetType ("System.Diagnostics.Metrics.Meter, System.Diagnostics.DiagnosticSource", throwOnError: true),
			_ => throw new ArgumentOutOfRangeException (nameof (className), className, "Unexpected private switch type."),
		};
	}
}
