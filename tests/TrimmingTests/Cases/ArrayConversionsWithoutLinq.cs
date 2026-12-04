#:property TargetFramework=net12.0-android
#:property OutputType=Exe
#:property ApplicationId=net.dot.android.trimmingtests.arrayconversionswithoutlinq
#:property SupportedOSPlatformVersion=24
#:property Nullable=enable
#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj

using System;
using System.Collections.Generic;
using Android.App;
using Android.Runtime;
using Java.Interop;
using Microsoft.Android.TrimmingTests.Expectations;

[assembly: RemovedTypeInAssembly ("System.Linq", "System.Linq.Enumerable")]

[Instrumentation (Name = "net.dot.trimmingtests.CaseInstrumentation")]
public class CaseInstrumentation : Instrumentation
{
	public CaseInstrumentation (IntPtr handle, JniHandleOwnership transfer)
		: base (handle, transfer)
	{
	}

	public override void CallApplicationOnCreate (Application? app)
	{
		base.CallApplicationOnCreate (app);
		try {
			Check (new [] { 1, 2 }, 2);
			Check (new List<int> { 1, 2 }, 2);
			Check (Values (empty: false), 2);
			Check (new List<int> (), 0);
			Check (Values (empty: true), 0);
			using var objects = new JavaObjectArray<string> (Strings ());
			if (objects.Length != 2 || objects [0] != "one" || objects [1] != "two")
				throw new InvalidOperationException ("Object array conversion changed the sequence.");
			Android.Util.Log.Info ("TrimmingTests", "TRIMMING_TEST_RESULT: PASS");
		} catch (Exception e) {
			Android.Util.Log.Error ("TrimmingTests", "TRIMMING_TEST_RESULT: FAIL " + e.ToString ());
		}
	}

	static void Check (IEnumerable<int> values, int expectedLength)
	{
		using var array = new JavaInt32Array (values);
		var copy = array.ToArray ();
		if (copy.Length != expectedLength || (expectedLength != 0 && (copy [0] != 1 || copy [1] != 2)))
			throw new InvalidOperationException ("Primitive array conversion changed the sequence.");
	}

	static IEnumerable<int> Values (bool empty)
	{
		if (!empty) {
			yield return 1;
			yield return 2;
		}
	}

	static IEnumerable<string> Strings ()
	{
		yield return "one";
		yield return "two";
	}
}
