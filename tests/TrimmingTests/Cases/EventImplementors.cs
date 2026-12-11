#:property TargetFramework=net12.0-android
#:property OutputType=Exe
#:property ApplicationId=net.dot.android.trimmingtests.eventimplementors
#:property SupportedOSPlatformVersion=24
#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj

// Regression test for https://github.com/dotnet/android/issues/10911 (fixed by https://github.com/dotnet/android/pull/11345):
// the type map kept every binding event Implementor (and its Java callable wrapper) unconditionally. A C# event keeps only
// the Implementor of the listener it uses.

using System;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Widget;
using Microsoft.Android.TrimmingTests.Expectations;

[assembly: KeptTypeInAssembly ("Microsoft.Android", "Android.Views.View/IOnClickListenerImplementor")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Views.View/IOnLongClickListenerImplementor")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Views.View/IOnFocusChangeListenerImplementor")]

var completion = new TaskCompletionSource (TaskCreationOptions.RunContinuationsAsynchronously);
var looper = Looper.MainLooper ?? throw new InvalidOperationException ("There is no main looper.");
using var handler = new Handler (looper);
if (!handler.Post (() => {
	try {
		var context = Application.Context ?? throw new InvalidOperationException ("No application.");
		bool clicked = false;
		var view = new TextView (context);
		view.Click += (sender, e) => clicked = true;
		if (!view.PerformClick () || !clicked) {
			throw new InvalidOperationException ("Java did not raise the Click event.");
		}
		completion.SetResult ();
	} catch (Exception e) {
		completion.SetException (e);
	}
})) {
	throw new InvalidOperationException ("Handler.Post () failed.");
}
await completion.Task.ConfigureAwait (false);
