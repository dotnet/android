# Building .NET for Android on Windows

Building .NET for Android on Windows requires .NET and the `dotnet` command
be available within the Command-Line environment.
(The **Developer Command Prompt** that Visual Studio installs is sufficient.)

You need the .NET 9 SDK or later to start a build. On a clean Windows
`Prepare` run, the .NET SDK on `PATH` must be version 11 or later because the
bootstrap tasks target `net11.0`. If the SDK version pinned in
`eng/Versions.props` is already installed locally, `Prepare` uses it when
building those tasks.

## Building .NET for Android

 1. Install the [build dependencies](dependencies.md).

 2. Clone the dotnet/android repo:

        git clone https://github.com/dotnet/android.git

 3. Navigate to the `android` directory

 4. (Optional) [Configure the build](../configuration.md).

 5. In a [Developer Command Prompt][developer-prompt], prepare the project:

        dotnet msbuild Microsoft.Android.slnx -t:Prepare

    This will ensure that the build dependencies are installed, initialize
    the `external/android-api-docs` submodule, download NuGet dependencies,
    and perform other "preparatory" and pre-build tasks that need to be
    performed. The submodule uses a shallow clone because the build only needs
    its checked-out files. This checkout and the .NET SDK installation run
    at the same time.

 6. Build the project:

        dotnet-local.cmd build Microsoft.Android.slnx

 7. Build `Mono.Android.dll` for the additional API levels:

        dotnet-local.cmd build Microsoft.Android.slnx -t:BuildExtraApiLevels

 8. Configure local `android` workload:

        dotnet-local.cmd build build-tools/create-packs/Microsoft.Android.Sdk.proj -t:ConfigureLocalWorkload

`build.cmd` runs steps 5 to 8 in a Developer Command Prompt environment.
It is the Windows equivalent of [`make jenkins`](../unix/instructions.md).

After the solution has built successfully, you can use `dotnet-local.cmd` to create and build Android projects.

Once an initial build succeeds, for incremental builds, you can simply do:

    dotnet-local.cmd build Microsoft.Android.slnx

[developer-prompt]: https://docs.microsoft.com/dotnet/framework/tools/developer-command-prompt-for-vs

## Windows Build Notes

Opening `Microsoft.Android.slnx` in Visual Studio currently tends to hold file
locks on output assemblies containing MSBuild tasks.  If you are only making
changes to Xamarin.Android.Build.Tasks, one way to avoid this issue is to open
`Microsoft.Android.Build.Tasks.slnx` instead.  But if you are working on changes
outside of the build tasks, then you might prefer to work in an editor like
Visual Studio Code instead and build via the command-line.

@jonathanpeppers gave a talk at [Xamarin Developer Summit
2019][xamdevsummit] with a full walkthrough:

[![Build Xamarin.Android](https://img.youtube.com/vi/8qaQleb6Tbk/maxresdefault.jpg)][xamdevsummit]

[xamdevsummit]: https://youtu.be/8qaQleb6Tbk

## Creating a local .NET for Android Workload

`dotnet msbuild Microsoft.Android.slnx -t:Prepare` provisions a
specific build of .NET to `bin\$(Configuration)\dotnet`.

Once the prepare target is complete, you can set up a local
.NET for Android workload install with:

    dotnet-local.cmd build Microsoft.Android.slnx -t:BuildDotNet

Your local `bin\$(Configuration)\lib\packs` directory will be
populated with a local Android "workload" in
`Microsoft.Android.Sdk.$(HostOS)` matching your operating system.

Create a new project with `dotnet-local.cmd new android`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net6.0-android</TargetFramework>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
</Project>
```

Build the project in `cmd` with:

    > dotnet-local.cmd build foo.csproj

Or in powershell:

    > dotnet-local.cmd build foo.csproj

Using the `dotnet-local` script will execute the `dotnet` provisioned in
`bin\$(Configuration)\dotnet` and will use the locally built binaries.

See the [One .NET Documentation](../../guides/OneDotNet.md) for further details.

## Creating installers

Once `dotnet msbuild Microsoft.Android.slnx -t:Prepare` is complete,
.NET for Android workload packs can be built with:

    dotnet-local.cmd build Microsoft.Android.slnx -t:BuildDotNet,PackDotNet

Several `.nupkg` files will be output in `.\bin\Build$(Configuration)\nuget-unsigned`.
`build.cmd Pack` runs the `PackDotNet` target after a build.

## Building Unit Tests

Once `dotnet-local.cmd build Microsoft.Android.slnx` has completed, the unit tests may
be built with e.g.:

    dotnet-local.cmd build Microsoft.Android-Tests.slnx /restore /p:Configuration=Debug /bl:bin\TestDebug\msbuild-build-tests.binlog

Note that the `Debug` in `bin\Debug` must match the Configuration
which was built.  If dotnet/android was built with `-c Release`, then
this should be `bin\Release`, not `bin\Debug`.

*Troubleshooting*: Ensure you check your .NET version (`dotnet --version`)
and path for the proper version of `dotnet`.

## Running Unit Tests

Host test projects are MSTest apps on Microsoft.Testing.Platform; the
repository `global.json` selects it for `dotnet test`. Run a built test
assembly with `dotnet-local.cmd`:

    dotnet-local.cmd test --test-modules bin\TestRelease\net11.0\Xamarin.Android.Build.Tests.dll

List the tests with `--list-tests`, and select tests with `--filter`:

    dotnet-local.cmd test --test-modules bin\TestRelease\net11.0\Xamarin.Android.Build.Tests.dll --filter "FullyQualifiedName~Xamarin.Android.Build.Tests.Aapt2Tests.Aapt2Compile"

## Running On-Device Tests

The on-device test apps are ordinary `dotnet test` projects that run their
MSTest tests inside an Android instrumentation. Install the app, then run the
tests against the attached device or emulator:

    dotnet-local.cmd build -t:Install -c Release tests\Mono.Android-Tests\Mono.Android-Tests\Mono.Android.NET-Tests.csproj
    pushd tests\Mono.Android-Tests\Mono.Android-Tests
    ..\..\..\dotnet-local.cmd test Mono.Android.NET-Tests.csproj --no-build -c Release --report-trx --results-directory ..\..\..\bin\TestRelease\TestResults
    popd

The same pattern works for
`tests\CodeGen-Binding\Xamarin.Android.JcwGen-Tests\Xamarin.Android.JcwGen-Tests.csproj`.

Results are written as `.trx` files into the `--results-directory` directory.

Individual results stream as tests finish; use `--output Detailed` to display
them. If instrumentation is interrupted, the adapter also prints observed
outcomes, partial counts, and unfinished tests without needing a TRX file.
Unfinished tests are context, not proven crash causes, and partial counts do
not establish that every intended test ran. Normal TRX reporting is unchanged.

### Running Specific On-Device Tests

`dotnet test` filtering options apply, for example:

    ..\..\..\dotnet-local.cmd test Mono.Android.NET-Tests.csproj --no-build --filter-class "Xamarin.Android.RuntimeTests.JnienvTest"

### Running On-Device Tests with Include/Exclude

If an on-device test uses the MSTest `[TestCategory]` attribute, then those
tests can be explicitly included or excluded from execution by setting the
`$(IncludeCategories)` or `$(ExcludeCategories)` MSBuild properties when
building the test app. These flow to the on-device instrumentation through
`runtimeconfig.json`.

For example, to exclude tests that use the internet (`InetAccess`) category:

    dotnet-local.cmd build -t:Install -c Release /p:ExcludeCategories=InetAccess tests\Mono.Android-Tests\Mono.Android-Tests\Mono.Android.NET-Tests.csproj

To specify multiple categories, separate each category with a `:` character.
