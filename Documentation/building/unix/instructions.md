# Building .NET for Android on Linux and macOS

Building .NET for Android on Linux and macOS relies on GNU make and
MSBuild via the `msbuild` command (within Mono). MSBuild via `xbuild`
can also be used by setting the `$(MSBUILD)` make variable to `xbuild`.

# Building .NET for Android

 1. Install the [build dependencies](dependencies.md).

 2. Clone the dotnet/android repo:

        git clone https://github.com/dotnet/android.git

 3. Navigate to the `android` directory

 4. (Optional) [Configure the build](../configuration.md).

 5. Prepare the project:

        make prepare
        # -or-
        make prepare MSBUILD=msbuild

    This will ensure that the build dependencies are installed, initialize
    the `external/android-api-docs` submodule, download NuGet dependencies,
    and perform other "preparatory" and pre-build tasks that need to be
    performed. The submodule uses a shallow clone because the build only needs
    its checked-out files.

 7. Build the project:

        make
        # -or-
        make MSBUILD=msbuild

    The default `make all` target builds a *subset* of everything, in
    the interests of build speed: it builds only one
    `$(TargetFrameworkVersion)`, and only supports the `armeabi-v7a`
    and `x86` ABIs (for hardware and emulator testing).

    If you want to build *everything* -- support for *all*
    `$(TargetFrameworkVersion)`s, all ABIs, Windows cross-compilers, etc. --
    then use the `make jenkins` target:

        make jenkins
        # -or-
        make jenkins MSBUILD=msbuild

@jonathanpeppers gave a talk at [Xamarin Developer Summit
2019][xamdevsummit] with a full walkthrough. Even though the demo was
on Windows, many of the concepts should still apply:

[![Build .NET for Android](https://img.youtube.com/vi/8qaQleb6Tbk/maxresdefault.jpg)][xamdevsummit]

[xamdevsummit]: https://youtu.be/8qaQleb6Tbk

# Creating a local .NET for Android Workload

`make prepare` provisions a specific build of .NET to
`bin/$(Configuration)/dotnet`.

Once `make all` or `make jenkins` have completed, your local
`bin/$(Configuration)/lib/packs` directory will be populated with a
local Android "workload" in `Microsoft.Android.Sdk.$(HostOS)` matching
your operating system.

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

Using the `dotnet-local` script will execute the `dotnet` provisioned in
`bin/$(Configuration)/dotnet` and will use the locally built binaries.

See the [One .NET Documentation](../../guides/OneDotNet.md) for further details.

# Creating installers

Once `make all` or `make jenkins` have completed, macOS (.pkg),
Windows (.vsix), and .NET for Android workload .nupkg files
can be built with:

    make create-installers

Alternatively, .NET for Android workload packs can be built with:

    make create-nupkgs
    # -or-
    make pack-dotnet

Several `.nupkg` files will be output in `./bin/Build$(Configuration)/nuget-unsigned`.


# Running Unit Tests


The `dotnet/android` repo contains several unit tests:

  * MSTest-based unit tests, for stand-alone assemblies and utilities.

  * `.apk`/instrumentation-based unit tests, which need to execute on an
    Android device.

All unit tests can be executed via the `make run-all-tests` target:

	$ make run-all-tests

All `.apk`-based (on-device) unit tests are run with `dotnet test`; see
[Running On-Device Tests](#running-on-device-tests) below.


## Running Host Tests

Host test projects are MSTest apps on Microsoft.Testing.Platform; the
repository `global.json` selects it for `dotnet test`. Run a built test
assembly with `dotnet-local.sh`:

	$ ./dotnet-local.sh test --test-modules bin/TestRelease/net11.0/Xamarin.Android.Build.Tests.dll

List the tests with `--list-tests`, and select tests with `--filter`:

	$ ./dotnet-local.sh test --test-modules bin/TestRelease/net11.0/Xamarin.Android.Build.Tests.dll \
	    --filter "FullyQualifiedName~Xamarin.Android.Build.Tests.Aapt2Tests.Aapt2Compile"

Standalone test projects can also be run with `dotnet test --project`:

	$ dotnet test --project tests/generator-Tests/generator-Tests.csproj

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

    $ ./dotnet-local.sh build -t:Install -c Release \
        tests/Mono.Android-Tests/Mono.Android-Tests/Mono.Android.NET-Tests.csproj
    $ (cd tests/Mono.Android-Tests/Mono.Android-Tests && \
        ../../../dotnet-local.sh test Mono.Android.NET-Tests.csproj --no-build -c Release \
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

    $ ../../../dotnet-local.sh test Mono.Android.NET-Tests.csproj --no-build \
        --filter-class "Xamarin.Android.RuntimeTests.JnienvTest"

### Running On-Device Tests with Include/Exclude

If an on-device test uses the MSTest `[TestCategory]` attribute, then those
tests can be explicitly included or excluded from execution by setting the
`$(IncludeCategories)` or `$(ExcludeCategories)` MSBuild properties when
building the test app. These flow to the on-device instrumentation through
`runtimeconfig.json`.

For example, to exclude tests that use the internet (`InetAccess`) category:

    $ ./dotnet-local.sh build -t:Install -c Release \
        -p:ExcludeCategories=InetAccess \
        tests/Mono.Android-Tests/Mono.Android-Tests/Mono.Android.NET-Tests.csproj

To specify multiple categories, separate each category with a `:` character.

### Isolated JNI reference leak checks

Run `JniReferenceLeak` separately from unrelated tests: reference counts are
process-wide. `JavaSideActivation` in `Xamarin.Android.JcwGen-Tests` is an explicit
test; the category filter selects it without adding it to ordinary full-suite runs.

    $ ./dotnet-local.sh build -t:Install -c Debug \
        -p:IncludeCategories=JniReferenceLeak -p:RuntimeIdentifier=android-arm64 \
        -p:AdbTarget="-s emulator-PORT" \
        tests/CodeGen-Binding/Xamarin.Android.JcwGen-Tests/Xamarin.Android.JcwGen-Tests.csproj
    $ (cd tests/CodeGen-Binding/Xamarin.Android.JcwGen-Tests && \
        ../../../dotnet-local.sh test Xamarin.Android.JcwGen-Tests.csproj --device emulator-PORT --no-build -c Debug \
            -p:IncludeCategories=JniReferenceLeak -p:RuntimeIdentifier=android-arm64 \
            -p:AdbTarget="-s emulator-PORT" \
            --report-trx --results-directory ../../../bin/TestDebug/JniReferenceLeakResults)

Replace `emulator-PORT` with a dedicated device's serial. Use the same pattern
with `Mono.Android.NET-Tests.csproj` from the examples above to run the string
and UTF-8 `TryFindClass` leak checks and the four direct `ReleasePeer` checks. These checks
remain category-tagged, not explicit; the runtime test instrumentation excludes
them unless `JniReferenceLeak` is the only included category.
To run only the deterministic completion-protocol regressions on Android, use
`IncludeCategories=JniReferenceLeakMeasurement` with `Mono.Android.NET-Tests.csproj`.
When changing categories on a NativeAOT build, use `-t:Rebuild;Install` to refresh
the embedded runtime configuration and APK. Verify the reported test count:
one in `Xamarin.Android.JcwGen-Tests` and six in `Mono.Android.NET-Tests`.
If rebuilding removes a referenced project's NuGet assets, run
`./dotnet-local.sh clean` first, then
`./dotnet-local.sh build '-t:Build;Install'` so restore follows cleaning.

Both baseline and measured samples wait for collection completion, not for the
count to fall below a desired value. Android uses an unreachable peer cycle as
a collection witness, a changed bridge-completion generation on CoreCLR/NativeAOT,
and a stable snapshot with no transient weak globals. Timeout diagnostics
include strong/weak counts and generation; a timeout must not be mistaken for
evidence of a leak. The retained-GREF positive controls have been removed because
their exact process-wide deltas were unstable. This loses positive-control
verification that the measurement helper detects deliberately retained references;
it does not fix a runtime leak or establish its root cause. The remaining checks,
measurement helper, and thresholds are unchanged.

The witness publishes a finalization flag rather than inspecting a peer weak
reference: CoreCLR/NativeAOT weak-reference reads can themselves wait for bridge
completion. Managed GC/finalizer waits run off the timeout thread; JNI peer
draining remains on the instrumentation thread.
Successful sampling also requires the collection worker to finish. Timeout
handling checks for a completed worker fault before reporting the timeout.
If another collection is needed to finalize the witness, the previous bridge
must complete first, and the next sample requires a generation newer than
that new request. An additional unreachable cycle ensures the retry requests
bridge work even if the original witness finalizes just before its GC.
A timeout does not cancel an uninterruptible runtime
GC/finalizer wait; it poisons the
measurement helper for the rest of that process, preventing further batches or
GC workers. Restart the test process instead of retrying in the same process.


# How do I build `Mono.Android.dll` for a given API Level?

There are a few ways to do it:

  * Use [`Configuration.Override.props`][override-props], and override
    `$(AndroidApiLevel)` and `$(AndroidFrameworkVersion)`.

  * Build all the platforms with:

        make framework-assemblies

  * Build several platforms other than the default

        make framework-assemblies API_LEVELS="LEVEL1 LEVEL2"

    where *LEVEL1* and *LEVEL2* are [API levels from the `$(API_LEVELS)` variable][api-levels].

  * Build just the platform you want, other than the default one with

        make API_LEVEL=LEVEL

    where *LEVEL* is one of the [API levels from the `$(API_LEVELS)` variable][api-levels].

[override-props]: ../../README.md#build-configuration
[api-levels]: ../../../build-tools/scripts/BuildEverything.mk#L31

# How do I rebuild the Mono Runtime and Native Binaries?

## The short way

From the top of the .NET for Android source tree you can run make for the following
targets, which implement the steps to rebuild the runtime and BCL described further
down in the document:

    # Show help on all the rebuild targets
    make rebuild-help

    # Rebuild Mono runtime for all configured architectures regardless
    # of whether a cached copy was used.
    rebuild-mono

    # Rebuild and install Mono runtime for the armeabi-v7a architecture only regardless
    # of whether a cached copy was used.
    rebuild-armeabi-v7a-mono

    # Rebuild and install Mono runtime for the arm64-v8a architecture only regardless
    # of whether a cached copy was used.
    rebuild-arm64-v8a-mono

    # Rebuild and install Mono runtime for the x86 architecture only regardless
    # of whether a cached copy was used.
    rebuild-x86-mono

    # Rebuild and install Mono runtime for the x86_64 architecture only regardless
    # of whether a cached copy was used.
    rebuild-x86_64-mono

    # Rebuild and install a specific BCL assembly. Assembly name must be passed in the ASSEMBLY Make variable
    rebuild-bcl-assembly ASSEMBLY=bcl_assembly_name

    # Rebuild and install all the BCL assemblies
    rebuild-all-bcl

Note that rebuilding Mono using the targets above will modify the commit at the git HEAD by resetting
its date to the current one (see below for more info) - do *NOT* commit the change to Mono as it rewrites
history.


## The long way
The various Mono runtimes -- over *20* of them (!) -- all store object code
within `src/mono-runtimes/obj/$(Configuration)/TARGET`.

If you change sources within `external/mono`, a top-level `make`/`msbuild`
invocation may not rebuild those mono native binaries. To explicitly rebuild
*all* Mono runtimes, you must do two things:

 1. Ensure that the timestamp of the HEAD commit in `external/mono` has changed.
 2. Use the `ForceBuild` target on `mono-runtimes.csproj`.

Changing the timestamp of the HEAD commit can be done with `git pull`,
`git commit` or `git commit --amend`. *How* the timestamp changes isn't
important; it needs to change in order for `ForceBuild` to do anything.
(This is admittedly annoying for those working directly on Mono; it requires
an "intermediate" commit in order to trigger a rebuild.)

The `ForceBuild` target can be executed as:

	# Build and install all runtimes
	$ msbuild /t:ForceBuild src/mono-runtimes/mono-runtimes.csproj

The `ForceBuild` target will build mono for *all* configured architectures,
then invoke the `_InstallRuntimes` target when all the mono's have finished
building; see the `$(AndroidSupportedTargetJitAbis)`
MSBuild properties within [README.md](../../README.md). This may not always be
desirable, for example if you're trying to fix a Mono runtime bug for a
specific ABI, and improving turnaround time is paramount.
(Building for all ABIs can be time consuming.)

To build Mono for a specific target, run `make` from the relevant directory,
where the "relevant directory" is the target of interest within
`src/mono-runtimes/obj/$(Configuration)`. When `make` has completed,
invoke the `_InstallRuntimes` target so that the updated native libraries
are copied into `bin/$(Configuration)/lib`, which will allow subsequent
top-level `make` invocations to use them.

For example, to rebuild Mono for armeabi-v7a:

	$ make -C src/mono-runtimes/obj/Debug/armeabi-v7a

	# This updates bin/$(Configuration)/lib/xamarin.android/xbuild/Xamarin/Android/lib/armeabi-v7a/libmonosgen-2.0.so
	$ msbuild /t:_InstallRuntimes src/mono-runtimes/mono-runtimes.csproj
