#:property TargetFramework=net12.0-android
#:property OutputType=Exe
#:property ApplicationId=net.dot.android.trimmingtests.javainterfaceinvokers
#:property SupportedOSPlatformVersion=24
#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj

// Java returns objects the app only knows by a bound interface, so the runtime activates the interface's invoker.
// The invokers and the members the app calls are kept; the interface's other members and unrelated invokers are removed.

using System;
using Android.App;
using Android.Content;
using Microsoft.Android.TrimmingTests.Expectations;

[assembly: KeptTypeInAssembly ("Microsoft.Android", "Android.Content.ISharedPreferencesInvoker")]
[assembly: KeptMemberInAssembly ("Microsoft.Android", "Android.Content.ISharedPreferencesInvoker",
	".ctor(System.IntPtr,Android.Runtime.JniHandleOwnership)", "Edit()", "GetString(System.String,System.String)")]
[assembly: KeptTypeInAssembly ("Microsoft.Android", "Android.Content.ISharedPreferencesEditorInvoker")]
[assembly: KeptMemberInAssembly ("Microsoft.Android", "Android.Content.ISharedPreferencesEditorInvoker",
	".ctor(System.IntPtr,Android.Runtime.JniHandleOwnership)", "PutString(System.String,System.String)", "Commit()")]

[assembly: RemovedMemberInAssembly ("Microsoft.Android", "Android.Content.ISharedPreferences",
	"GetInt(System.String,System.Int32)", "Contains(System.String)")]
[assembly: RemovedMemberInAssembly ("Microsoft.Android", "Android.Content.ISharedPreferencesInvoker",
	"GetInt(System.String,System.Int32)", "Contains(System.String)")]
[assembly: RemovedMemberInAssembly ("Microsoft.Android", "Android.Content.ISharedPreferencesEditorInvoker",
	"PutInt(System.String,System.Int32)", "Clear()")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Content.ISharedPreferencesOnSharedPreferenceChangeListenerInvoker")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Text.ITextWatcherInvoker")]

var context = Application.Context ?? throw new InvalidOperationException ("No application.");
var preferences = context.GetSharedPreferences ("trimming-tests", FileCreationMode.Private)
	?? throw new InvalidOperationException ("GetSharedPreferences returned null.");
var editor = preferences.Edit ()?.PutString ("key", "value") ?? throw new InvalidOperationException ("Edit returned null.");
if (!editor.Commit ()) {
	throw new InvalidOperationException ("Commit failed.");
}
var value = preferences.GetString ("key", null);
if (value != "value") {
	throw new InvalidOperationException ($"GetString returned '{value}'.");
}
