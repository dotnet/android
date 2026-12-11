#:property TargetFramework=net12.0-android
#:property OutputType=Exe
#:property ApplicationId=net.dot.android.trimmingtests.unusedbindings
#:property SupportedOSPlatformVersion=24
#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj

// A minimal console app: Microsoft.Android bindings it never uses must be trimmed away.
// It also guards these fixed bugs:
// - https://github.com/dotnet/android/pull/11144: ILLink failed with IL1034 because the app assembly was rooted as an entry
//   point; rooting the whole app assembly would also keep UnusedHelper.
// - https://github.com/dotnet/android/pull/11982: NativeAOT apps crashed at startup because the runtime-only assembly's Java
//   callable wrapper was missing.
// - https://github.com/dotnet/android/issues/10672: NativeAOT rooted every assembly ILLink kept, so nothing was removed.
// - https://github.com/dotnet/android/issues/10911: the type map kept every binding event Implementor.

using System;
using Microsoft.Android.TrimmingTests.Expectations;

// Used by the app.
[assembly: KeptTypeInAssembly ("Microsoft.Android", "Android.App.Instrumentation")]
[assembly: KeptMemberInAssembly ("Microsoft.Android", "Android.App.Instrumentation", "OnStart()")]

// Never used by the app.
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Webkit.WebView")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Bluetooth.BluetoothAdapter")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Media.MediaPlayer")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Widget.CalendarView")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Locations.LocationManager")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Util.Zip.ZipFile")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Views.View/IOnClickListenerInvoker")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Android.Views.View/IOnClickListenerImplementor")]

return;

[Kept]
partial class Program
{
	[Removed]
	static void Unused ()
	{
		Console.WriteLine ("never called");
	}
}

[Removed]
class UnusedHelper
{
	public static void Run () => Console.WriteLine ("never called");
}
