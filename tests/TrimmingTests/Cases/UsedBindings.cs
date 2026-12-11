#:property TargetFramework=net12.0-android
#:property OutputType=Exe
#:property ApplicationId=net.dot.android.trimmingtests.usedbindings
#:property SupportedOSPlatformVersion=24
#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj

// Using one binding keeps exactly what the app calls: the TextView constructor and the click-listener plumbing that Java
// calls back into, but not the binding's other members or sibling widgets. The app's own Java peer keeps only what Java
// can call (https://github.com/dotnet/android/issues/12270, fixed by https://github.com/dotnet/android/pull/12272:
// every member of every Java peer type used to be kept).

using System;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Views;
using Android.Widget;
using Microsoft.Android.TrimmingTests.Expectations;

[assembly: KeptTypeInAssembly ("Microsoft.Android", "Android.Widget.TextView")]
[assembly: KeptMemberInAssembly ("Microsoft.Android", "Android.Widget.TextView", ".ctor(Android.Content.Context)")]
[assembly: KeptMemberInAssembly ("Microsoft.Android", "Android.Views.View",
	"SetOnClickListener(Android.Views.View/IOnClickListener)", "PerformClick()")]
[assembly: KeptTypeInAssembly ("Microsoft.Android", "Android.Views.View/IOnClickListener")]

[assembly: RemovedMemberInAssembly ("Microsoft.Android", "Android.Widget.TextView",
	"SetLines(System.Int32)", "SetTextIsSelectable(System.Boolean)")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Widget.Button")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Widget.CalendarView")]

var completion = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
var looper = Looper.MainLooper ?? throw new InvalidOperationException ("There is no main looper.");
using var handler = new Handler (looper);
if (!handler.Post (() => {
	try {
		var context = Application.Context ?? throw new InvalidOperationException ("No application.");
		var listener = new ClickListener ();
		var view = new TextView (context);
		view.SetOnClickListener (listener);
		if (!view.PerformClick () || !listener.Clicked) {
			throw new InvalidOperationException ("Java did not call the managed click listener.");
		}
		completion.SetResult ();
	} catch (Exception e) {
		completion.SetException (e);
	}
})) {
	throw new InvalidOperationException ("Handler.Post () failed.");
}
await completion.Task.ConfigureAwait (false);

[Kept]
class ClickListener : Java.Lang.Object, View.IOnClickListener
{
	public bool Clicked { get; private set; }

	[Kept]
	public void OnClick (View? v) => Clicked = true;

	[Removed]
	public void UnusedHelper () => Clicked = false;

	[Removed]
	public virtual void UnusedVirtual () => Clicked = false;
}
