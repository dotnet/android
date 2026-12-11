#:property TargetFramework=net12.0-android
#:property OutputType=Exe
#:property ApplicationId=net.dot.android.trimmingtests.androidmessagehandlerauthmodules
#:property SupportedOSPlatformVersion=24
#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj

// Regression test for https://github.com/dotnet/android/pull/12791: AndroidMessageHandler created its Basic and Digest
// authentication modules eagerly, so every app using it kept them. They are only needed once PreAuthenticationData is set.

using System;
using System.Net.Http;
using Xamarin.Android.Net;
using Microsoft.Android.TrimmingTests.Expectations;

[assembly: KeptTypeInAssembly ("Microsoft.Android", "Xamarin.Android.Net.AndroidMessageHandler")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Xamarin.Android.Net.AuthModuleBasic")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Xamarin.Android.Net.AuthModuleDigest")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Xamarin.Android.Net.AuthDigestSession")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Xamarin.Android.Net.AuthDigestHeaderParser")]

#pragma warning disable CS0618 // AndroidMessageHandler is obsolete, but apps still use it.
using var client = new HttpClient (new AndroidMessageHandler ());
#pragma warning restore CS0618
if (client.Timeout <= TimeSpan.Zero) {
	throw new InvalidOperationException ($"Unexpected timeout {client.Timeout}.");
}
