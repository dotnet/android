<!--toc:start-->
- [Build Configuration](#build-configuration)
  - [Options suitable to use in builds for public use](#options-suitable-to-use-in-builds-for-public-use)
  - [Options suitable for local development](#options-suitable-for-local-development)
    - [Manifest merger (`src/manifestmerger`)](#manifest-merger-srcmanifestmerger)
    - [Bundletool (`src/bundletool`)](#bundletool-srcbundletool)
    - [Native runtime (`src/native`)](#native-runtime-srcnative)
      - [Disable function inlining](#disable-function-inlining)
      - [Don't strip the runtime shared libraries](#dont-strip-the-runtime-shared-libraries)
<!--toc:end-->

# Build Configuration

The .NET for Android build is heavily dependent on MSBuild, with the *intention*
that it should (eventually?) be possible to build the project simply by
checking out the repo, loading `Microsoft.Android.slnx` into an IDE, and Building
the solution. (This isn't currently possible, and may never be, but it's
the *vision*.)

However, some properties may need to be altered in order to suit your
requirements, such as the location of a cache directory to store
the Android SDK and NDK.

## Options suitable to use in builds for public use

To modify the build process, copy
[`Configuration.Override.props.in`](../../Configuration.Override.props.in)
to `Configuration.Override.props`, and edit the file as appropriate.
`Configuration.Override.props` is `<Import/>`ed by `Configuration.props`
and will override any default values specified in `Configuration.props`.

Overridable MSBuild properties include:

  * `$(AndroidApiLevel)`: The Android API level to bind in `src/Mono.Android`.
    This can include a minor version, e.g. `37.2`, or be an integer, e.g. `15`
    for [API-15 (Android 4.0.3)](http://developer.android.com/about/versions/android-4.0.3.html).

  * `$(AndroidFrameworkVersion)`: The Xamarin.Android `$(TargetFrameworkVersion)`
    version which corresponds to `$(AndroidApiLevel)`. This is *usually* the
    Android version number with a leading `v`, e.g. `v4.0.3` for API-15.

  * `$(AndroidLatestStableApiLevel)`: The highest/latest Android API level that
    has a stable API. The `src/Xamarin.Android.Build.Tasks` build uses this
    value to reference files built within `src/Mono.Android`. Omit `.0` for a
    major API level, for example `37`.

    This should be consistent with `$(AndroidLatestStableFrameworkVersion)` and
    `$(AndroidLatestStablePlatformId)`.

    This should only be updated when a new API level is declared stable.

  * `$(AndroidLatestStableFrameworkVersion)`: The highest/latest Xamarin.Android
    `$(TargetFrameworkVersion)` value which has a stable API.
    The `src/Xamarin.Android.Build.Tasks` build uses this value to reference
    files built within `src/Mono.Android`.

    This should be consistent with `$(AndroidLatestStableApiLevel)` and
    `$(AndroidLatestStablePlatformId)`.

    This should only be updated when a new API level is declared stable.

  * `$(AndroidLatestStablePlatformId)`: The highest/latest Android platform ID
    which has a stable API.
    The `src/Xamarin.Android.Build.Tasks` build uses this value to reference
    files built within `src/Mono.Android`.

    This should be consistent with `$(AndroidLatestStableApiLevel)` and
    `$(AndroidLatestStableFrameworkVersion)`.

    This should only be updated when a new API level is declared stable.

  * `$(AndroidPlatformId)`: The "Platform ID" for the `android.jar` to use when
    building `src/Mono.Android`. This is usually the same value as
    `$(AndroidApiLevel)`, but may differ with Android Preview releases.

  * `$(AndroidSupportedTargetJitAbis)`: The Android ABIs for which to build the
    the Mono JIT for inclusion within apps. This is a `:`-separated list of
    ABIs to build. Supported values are:

      * `armeabi-v7a`
      * `arm64-v8a`
      * `x86`
      * `x86_64`

  * `$(AndroidToolchainCacheDirectory)`: The directory to cache the downloaded
    Android NDK and SDK files. This value defaults to
    `$(HOME)\android-archives`.

  * `$(AndroidSdkInstallBuildDependencies)`: Install the Android SDK packages
    that only the product build uses: the `docs`, `extras/android/m2repository`,
    and `sources` directories. Defaults to `true`. CI test agents set it to
    `false`, because they use a pre-built SDK.

  * `$(AndroidSdkInstallEmulator)`: Install the Android `emulator` and the
    system images that the emulator tests use. Defaults to `true`. CI build
    agents and CI test agents that do not boot an emulator set it to `false`.

  * `$(AndroidToolchainDirectory)`: The directory to install the downloaded
    Android NDK and SDK files. This value defaults to
    `$(HOME)\android-toolchain`.

  * `$(DisableApiCompatibilityCheck)`: disable running the API compatibility
    check when building Mono.Android if set to `True`. The check is performed
    by default.

  * `$(RunAnalyzersDuringBuild)`: Roslyn analyzers do not run in local
    command-line builds of Mono.Android, which makes rebuilds faster. CI
    runs them, including when `DisableApiCompatibilityCheck` is set.
    Set to `true` to run them locally, for example before you push changes
    to Mono.Android.

  * `$(JavaSdkDirectory)`: The JDK directory.  `$(JavaSdkDirectory)\bin\java`,
    `$(JavaSdkDirectory)\bin\javac`, and `$(JavaSdkDirectory)\bin\jar` must
    exist.

    If not specified, we'll attempt to use a default based on e.g. the
    `JAVA_HOME` environment variable and other "known" directories.

  * `$(MonoSgenBridgeVersion)`: The Mono SGEN Bridge version to support.
    Valid values include:

      * `4`: Mono 4.6 support.
      * `5`: Mono 4.8 and above support. This is the default.

  * `$(AndroidEnableAssemblyCompression)`: Defaults to `True`. When enabled, all the
     assemblies placed in the APK will be compressed in `Release` builds. `Debug`
     builds are not affected.

## Options suitable for local development

### Manifest merger (`src/manifestmerger`)

The Gradle `build` task uses ProGuard to shrink and optimize the bundled Java dependencies
without obfuscation. It produces `build/libs/manifestmerger.jar`,
which is copied into the SDK, and `build/libs/manifestmerger-unshrunk.jar` for
comparison. Keep rules are in `src/manifestmerger/proguard.pro`.

From the repository root, run
`build-tools/gradle/gradlew -p src/manifestmerger build -PjavaSourceVer=17 -PjavaTargetVer=17`
(use `gradlew.bat` on Windows). Manifest merging is covered by the existing
Android project integration tests in `Xamarin.Android.Build.Tests`.
Compare the two JAR sizes to measure the savings for the current dependencies.
Set `JAVA_HOME` to the JDK used for the SDK build.

### Bundletool (`src/bundletool`)

MSBuild downloads the GitHub release JAR specified by `XABundleToolVersion` and
verifies `XABundleToolHash` before processing it with Gradle and ProGuard.
Bundletool is not built from source. The Gradle `build` task removes the bundled
aapt2 executables and JNA content, then shrinks and optimizes without obfuscation
using `src/bundletool/proguard.pro`. It preserves the executable manifest,
service providers, and reflection-based protobuf and APK signing APIs.

The already-obfuscated embedded R8 classes are supplied to ProGuard as a library
and copied into the final JAR byte-for-byte unchanged. Processing those classes
with ProGuard 7.10.0 produces invalid JVM stack-map frames. Archive processing
does not extract classes to disk, preserving case-distinct R8 class names on
Windows.

After preparing the repository, run
`dotnet-local.cmd build src\bundletool\bundletool.csproj` on Windows, or
`./dotnet-local.sh build src/bundletool/bundletool.csproj` on macOS/Linux.
`src/bundletool/build/libs/bundletool.jar` is copied into the SDK;
`bundletool-unshrunk.jar` in the same directory is the stripped, unprocessed
comparison artifact. The original downloaded JAR remains in the toolchain cache.
Compare these sizes to distinguish ProGuard savings from removal of native tools.

Existing `CheckAppBundle`, `UniversalApkFromBundleIsIncremental`, and
`AssetPackTests` in `Xamarin.Android.Build.Tests`, plus `BundleToolTests` and
`BundleToolNoAbiSplitTests` in `MSBuildDeviceIntegration`, cover bundle creation,
configuration, signing, APK generation, and installation. Run them against the
locally built SDK after `dotnetup dotnet build Microsoft.Android.slnx`; use `JAVA_TOOL_OPTIONS=-Xverify:all` to also
check JVM verification during these integration tests.
When several devices are connected, set both `ADB_TARGET` (the test harness)
and `AdbTarget` (MSBuild) to `-s <device-serial>`.

### Native runtime (`src/native`)

Note that in order for the native build settings to have full effect, one needs to make sure that
the entire native runtime is rebuilt **and** that all `cmake` files are regenerated.  This is true
on the very first build, but rebuilds may require forcing the entire runtime to be rebuilt.

The simplest way to do it is to remove `src/native/obj` and run the usual build from the
repository's root directory.

#### Disable function inlining

The native runtime by default builds with function inlining enabled, making heavy use of
the feature in order to generate faster code.  However, when debugging a native crash inlining
causes stack traces to point to unlikely locations, reporting the outer function as the crash
location instead of the inlined function where crash actually happened.  There are two ways to
enable this mode of operation:

  1. Export the `XA_NO_INLINE` environment variable before building either the entire repository
     or just `src/native/`
  2. Set the MSBuild property `DoNotInlineMonodroid` to `true`, when building `src/native/native-*.csproj`

Doing either will force all normally inlined functions to be strictly preserved and kept
separate.  The generated code will be slower, but crash stack traces should be much more precise.

#### Don't strip the runtime shared libraries

Similar to the previous section, this option makes crash stack traces more informative.  In normal
builds, all the debugging information is stripped from the runtime shared libraries, thus making
stack traces rarely point to anything more than the surrounding function name (which may sometimes
be misleading, too).  Just as for inlining, the no-strip mode can be enabled with one of two ways:

  1. Export the `XA_NO_STRIP` environment variable before building either the entire repository
     or just `src/native/`
  2. Set the MSBuild property `DoNotStripMonodroid` to `true`, when building `src/native/native-*.csproj`
