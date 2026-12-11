# Building .NET for Android on Linux and macOS

Building .NET for Android on Linux and macOS uses the .NET SDK and MSBuild.
The existing SDK installer provisions the version from `eng/Versions.props`
into `bin/Debug/dotnet`. SDK binaries, Android packs, and manifests stay inside
each worktree.

# Building .NET for Android

 1. Install the [build dependencies](dependencies.md).

 2. Clone the dotnet/android repo:

        git clone https://github.com/dotnet/android.git

 3. Navigate to the `android` directory

 4. (Optional) [Configure the build](../configuration.md).

 5. Install the pinned SDK:

        bash eng/install-dotnet.sh
        export PATH="$PWD/bin/Debug/dotnet:$PATH"

    Keep the private SDK on `PATH` so nested build tools use the same SDK.

 6. Build the project:

        dotnet build Microsoft.Android.slnx

    The solution prepares build dependencies, initializes the
    `external/android-api-docs` submodule, builds the configured Android
    API levels and ABIs, and configures the local Android workload. No separate
    preparation command is needed. Workload setup runs for command-line
    solution builds, not IDE builds or individual project builds.
    The documentation submodule uses a shallow clone because the build only
    needs its checked-out files.

    For a Release build:

        CONFIGURATION=Release bash eng/install-dotnet.sh
        export PATH="$PWD/bin/Release/dotnet:$PATH"
        dotnet build Microsoft.Android.slnx -c Release

    Use `-bl` on `dotnet build` to capture a binary log.

    Building the solution does not create distribution packages or run tests.

To check the selected version, run `dotnet --version`.
Use `dotnet build --help` for SDK command help.

# Cleaning build outputs

Clean the selected build configuration with:

    dotnet clean Microsoft.Android.slnx -c Debug

Use `-c Release` to clean Release outputs. Native cleanup does not require
a configured CMake tree or Ninja. Avoid cleaning shared toolchain projects
while another build is using them.

# Creating a local .NET for Android Workload

`dotnet build Microsoft.Android.slnx` puts the local Android library packages in
`bin/$(Configuration)/dotnet/library-packs` and the workload manifest in
`bin/$(Configuration)/lib/sdk-manifests`.

Create a new project with `./dotnet-local.sh new android`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net12.0-android</TargetFramework>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
</Project>
```

Build the project with:

    $ ./dotnet-local.sh build foo.csproj

The `dotnet-local` script sets worktree-local workload overrides and forwards
commands to the private SDK. It prefers Release whenever `bin/Release/dotnet/dotnet`
exists, otherwise Debug. To target Debug explicitly when both exist, invoke
`bin/Debug/dotnet/dotnet` with `DOTNETSDK_WORKLOAD_MANIFEST_ROOTS` set to
`bin/Debug/lib/sdk-manifests` and `DOTNETSDK_WORKLOAD_PACK_ROOTS` to `bin/Debug/lib`
(use absolute paths). `-c` only controls the forwarded build/test command.

See the [One .NET Documentation](../../guides/OneDotNet.md) for further details.

# Creating installers

Build and create the .NET for Android workload packages with:

    dotnet pack Microsoft.Android.slnx

Packing defaults to Release. Use `--no-build -c Debug` to package an existing
Debug build without rebuilding it. Install and select the Release SDK as shown
above before packing a Release build.

Several `.nupkg` files will be output in `./bin/Build$(Configuration)/nuget-unsigned`.
Packing creates the distribution artifacts; it does not install workloads.
CI extracts these packages into the private SDK with the
`ExtractWorkloadPacks` target for testing. A local solution build uses the
source-build packages and manifest described above.

# Running Unit Tests


The `dotnet/android` repo contains several unit tests:

  * MSTest-based unit tests, for stand-alone assemblies and utilities.

  * `.apk`/instrumentation-based unit tests, which need to execute on an
    Android device.

Run the host-side build tests with:

    ./dotnet-local.sh test --test-modules bin/TestDebug/net11.0/Xamarin.Android.Build.Tests.dll

Standalone test projects can be run with `dotnet test --project <project>.csproj`.

All `.apk`-based (on-device) unit tests are run with `dotnet test`; see
[Running On-Device Tests](#running-on-device-tests) below.


## Listing Host Tests

    ./dotnet-local.sh test --test-modules bin/TestDebug/net11.0/Xamarin.Android.Build.Tests.dll --list-tests

This lists the tests in the specified assembly.

## Running Specific Host Tests

    ./dotnet-local.sh test --test-modules bin/TestDebug/net11.0/Xamarin.Android.Build.Tests.dll \
        --filter "FullyQualifiedName~Aapt2Tests.Aapt2Compile"

`generator-Tests` and `Xamarin.Android.Tools.Bytecode-Tests` share Kotlin class
files built by `build-tools/gradle-composite/kotlin/gradle-kotlin.csproj`. Their
project references build these files before embedding them in the test assemblies,
including when building either test project directly. The full solution compiles
the fixtures in the tools composite first, so the test projects do not start
another Gradle client. A solution filter that omits `gradle-kotlin` builds the
fixtures separately with isolated Gradle state. Standalone product builds do not
compile the fixtures.

## Running On-Device Tests

The on-device test apps are ordinary `dotnet test` projects that run their
MSTest tests inside an Android instrumentation. Install the app, then run the
tests against the attached device or emulator:

    $ export CONFIGURATION=Release
    $ ./dotnet-local.sh build -t:Install -c Release \
        tests/Mono.Android-Tests/Mono.Android-Tests/Mono.Android.NET-Tests.csproj
    $ (cd tests/Mono.Android-Tests/Mono.Android-Tests && \
        ../../../dotnet-local.sh test --project Mono.Android.NET-Tests.csproj --no-build -c Release \
            --report-trx --results-directory ../../../bin/TestRelease/TestResults)

The same pattern works for
`tests/CodeGen-Binding/Xamarin.Android.JcwGen-Tests/Xamarin.Android.JcwGen-Tests.csproj`.

Results are written as `.trx` files into the `--results-directory` directory.

Individual results stream as tests finish; use `--output Detailed` to display
them. If instrumentation is interrupted, the adapter also prints observed
outcomes, partial counts, and unfinished tests without needing a TRX file.
Unfinished tests are context, not proven crash causes, and partial counts do
not establish that every intended test ran. Normal TRX reporting is unchanged.

### Running Specific On-Device Tests

`dotnet test` filtering options apply, for example:

    $ ../../../dotnet-local.sh test --project Mono.Android.NET-Tests.csproj --no-build \
        --filter-class "Xamarin.Android.RuntimeTests.JnienvTest"

### Running On-Device Tests with Include/Exclude

If an on-device test uses the MSTest `[TestCategory]` attribute, then those
tests can be explicitly included or excluded from execution by setting the
`$(IncludeCategories)` or `$(ExcludeCategories)` MSBuild properties when
building the test app. These flow to the on-device instrumentation through
`runtimeconfig.json`.

For example, to exclude tests that use the internet (`InetAccess`) category:

    $ export CONFIGURATION=Release
    $ ./dotnet-local.sh build -t:Install -c Release \
        -p:ExcludeCategories=InetAccess \
        tests/Mono.Android-Tests/Mono.Android-Tests/Mono.Android.NET-Tests.csproj

To specify multiple categories, separate each category with a `:` character.


# How do I build `Mono.Android.dll` for a given API Level?

The solution builds every configured `AndroidBuildApiLevel`. To build one
binding assembly directly after building the solution, pass its API properties:

    dotnet build src/Mono.Android/Mono.Android.csproj \
        -p:AndroidApiLevel=37.1 -p:AndroidPlatformId=37.1 -p:AndroidFrameworkVersion=v17.1

Use the matching values from `AndroidBuildApiLevel` in `Configuration.props`.
Alternatively, use [`Configuration.Override.props`][override-props] to change
the default API configuration.

[override-props]: ../../README.md#build-configuration

# How do I rebuild native binaries?

`dotnet build Microsoft.Android.slnx` invokes the CMake-backed native projects
for the configured ABIs and tracks native source changes. The CoreCLR and
NativeAOT wrappers can also be built directly after preparation:

    dotnet build src/native/native-clr.csproj
    dotnet build src/native/native-nativeaot.csproj

Runtime and reference assemblies from `dotnet/runtime` are restored as NuGet
dependencies; the old `external/mono` rebuild shortcuts no longer apply.
