#:property TargetFramework=net12.0-android
#:property OutputType=Exe
#:property ApplicationId=net.dot.android.trimmingtests.unusedboxingbindings
#:property SupportedOSPlatformVersion=24
#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj

// An app that never converts between Java boxed values and .NET primitives does not need JavaConvert or the
// Java.Lang boxing bindings. Today every app keeps them: https://github.com/dotnet/android/issues/13635

using Microsoft.Android.TrimmingTests.Expectations;

[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Interop.JavaConvert")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Lang.Boolean")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Lang.Byte")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Lang.Character")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Lang.Short")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Lang.Integer")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Lang.Long")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Lang.Float")]
[assembly: RemovedTypeInAssembly ("Microsoft.Android", "Java.Lang.Double")]

return;
