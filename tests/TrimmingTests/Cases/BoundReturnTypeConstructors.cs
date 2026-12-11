#:property TargetFramework=net12.0-android
#:property OutputType=Exe
#:property ApplicationId=net.dot.android.trimmingtests.boundreturntypeconstructors
#:property SupportedOSPlatformVersion=24
#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj

// Regression test for https://github.com/dotnet/android/pull/10448 (MAUI .NET 10 size regression,
// https://github.com/dotnet/android/issues/10550): bindings return objects through Java.Lang.Object.GetObject<T> (), and
// [DynamicallyAccessedMembers (Constructors)] on its T kept every constructor of every bound return type. Reading
// Context.CacheDir needs only the activation constructor of Java.IO.File. #11801 re-added the annotation:
// https://github.com/dotnet/android/issues/13649

using System;
using Android.App;
using Microsoft.Android.TrimmingTests.Expectations;

[assembly: KeptMemberInAssembly ("Microsoft.Android", "Java.IO.File",
	".ctor(System.IntPtr,Android.Runtime.JniHandleOwnership)", "get_AbsolutePath()")]
[assembly: RemovedMemberInAssembly ("Microsoft.Android", "Java.IO.File",
	".ctor(Java.IO.File,System.String)", ".ctor(System.String,System.String)", ".ctor(Java.Net.URI)", ".ctor(System.String)")]

if (string.IsNullOrEmpty (Application.Context.CacheDir?.AbsolutePath)) {
	throw new InvalidOperationException ("CacheDir has no path.");
}
