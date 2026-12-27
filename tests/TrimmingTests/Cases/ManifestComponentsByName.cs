#:property TargetFramework=net12.0-android
#:property OutputType=Exe
#:property ApplicationId=net.dot.android.trimmingtests.manifestcomponentsbyname
#:property SupportedOSPlatformVersion=24
#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj

// Regression test for https://github.com/dotnet/android/issues/8940 (fixed by https://github.com/dotnet/android/pull/9099,
// and on the trimmable type map by https://github.com/dotnet/android/pull/12498): with TrimMode=full, a [Service] that only
// the generated AndroidManifest.xml references was trimmed, so Firebase push notifications silently stopped arriving.
// Here Android creates a receiver and a service that the app refers to only by their Java names.

using System;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.OS;
using Microsoft.Android.TrimmingTests.Expectations;

var context = Application.Context ?? throw new InvalidOperationException ("No application.");
// The receiver starts the service, and the service completes the test.
var packageName = context.PackageName ?? throw new InvalidOperationException ("The application has no package name.");
context.SendBroadcast (new Intent ().SetClassName (packageName, "net.dot.trimmingtests.ByNameReceiver"));
await TestState.Completion.Task.ConfigureAwait (false);

static class TestState
{
	public static readonly TaskCompletionSource Completion = new (TaskCreationOptions.RunContinuationsAsynchronously);
}

[BroadcastReceiver (Name = "net.dot.trimmingtests.ByNameReceiver", Exported = false)]
[Kept]
[KeptMember (".ctor()")]
class ByNameReceiver : BroadcastReceiver
{
	[Kept]
	public override void OnReceive (Context? context, Intent? intent)
	{
		if (context?.PackageName is not { } packageName) {
			TestState.Completion.TrySetException (new InvalidOperationException ("The receiver got no context package name."));
			return;
		}
		try {
			context.StartService (new Intent ().SetClassName (packageName, "net.dot.trimmingtests.ByNameService"));
		} catch (Exception e) {
			TestState.Completion.TrySetException (e);
		}
	}
}

[Service (Name = "net.dot.trimmingtests.ByNameService", Exported = false)]
[Kept]
[KeptMember (".ctor()")]
class ByNameService : Service
{
	public override IBinder? OnBind (Intent? intent) => null;

	[Kept]
	public override StartCommandResult OnStartCommand (Intent? intent, StartCommandFlags flags, int startId)
	{
		TestState.Completion.TrySetResult ();
		StopSelf ();
		return StartCommandResult.NotSticky;
	}
}
