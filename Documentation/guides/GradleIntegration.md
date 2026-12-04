# Gradle integration

## Status and scope

This specification defines five dependent changes. **Layer 1** provides the
SDK Gradle Wrapper, version defaults, an isolated root for a single build file,
Android library defaults, and a multithread-safe process runner. It still
requires an explicit `AndroidGradleProject` item. Sections marked **planned**
describe later layers, not features available with Layer 1.

## Problem and goals

.NET for Android can consume Gradle project outputs, but each project currently
needs its own wrapper and Android configuration. Java source compilation also
uses separate paths for binding inputs and application inputs. Kotlin needs a
separate build.

Use Gradle for Java and Kotlin compilation and Maven dependency resolution.
Keep C# binding an explicit decision. Do not start Gradle for C#-only or
XAML-only changes. Keep Gradle caches and outputs outside the source directory.
Retain support for existing multi-module Gradle projects, local wrappers, and
explicit Android settings.

This does not move C#, Android resources owned by .NET, signing, packaging, D8,
or R8 into Gradle. NuGet remains the .NET package manager. Gradle dependencies
are not automatically converted to NuGet packages.

## Project files and discovery (planned, Layer 2 and Layer 5)

All Android templates (`android`, `androidlib`, `android-wear`, and
`android-bindinglib`) contain an optional `build.gradle.kts`:

```kotlin
plugins {
    id("com.android.library")
}
```

Deleting it removes Gradle dependency configuration. No `gradlew`, `gradlew.bat`,
`settings.gradle.kts`, or wrapper JAR is required in the user project.
Groovy `build.gradle` is also supported.

After project evaluation, include the root build file as `AndroidGradleProject`
when `EnableDefaultAndroidGradleItems` is `true` (the default). Prefer
`build.gradle.kts` if both forms exist. Do not add a second item when the user
has already included that file. Setting the property to `false` disables only
default discovery, not explicit items.

Exclude Gradle-owned `src/main/java`, `src/main/kotlin`, and generated output
from competing default `AndroidJavaSource`/`AndroidLibrary` globs in
`AutoImport.in.props`. Explicit legacy items remain supported.

Layer 1 can already build and bind source with:

```xml
<ItemGroup>
  <AndroidGradleProject Include="build.gradle.kts" />
</ItemGroup>
```

Place Java in `src/main/java` and Kotlin in `src/main/kotlin`. The build file
above uses AGP's built-in Kotlin support. Layer 1 binds the resulting AAR under
the existing `AndroidGradleProject` contract. It does not import external Maven
artifacts separately.

## Dependency resolution and binding (planned, Layer 3)

Use the standard Gradle dependency DSL:

```kotlin
dependencies {
    implementation("com.example:runtime:1.0")
    api("com.example:public-api:1.0")
}
```

Resolve `releaseRuntimeClasspath` once. Emit the selected runtime artifacts,
not independent walks of compile and runtime graphs.

* `implementation` dependencies are packaged with `Bind="false"`.
* Direct `api` dependencies have `Bind="true"`.
* Transitive dependencies are not bound by default, including dependencies of
  direct `api` entries.
* Use the selected component identity after conflict resolution. A Kotlin
  Multiplatform `available-at` redirect to an Android `-android` component must
  retain the direct declaration's binding decision.
* A BOM or platform contributes constraints, not a JAR/AAR. Filter such nodes.

Preserve `%(ResolveDependencies)` compatibility metadata on explicit
`AndroidGradleProject` items. Disabling dependency resolution keeps the existing
output-only contract. Binding of the project output is still controlled by
`%(Bind)`, separately from the binding decisions for external dependencies.

### NuGet overlap

Use `NuGetPackageVersionFinder` and Maven coordinates already supplied by NuGet
bindings. Do not copy a second runtime artifact when NuGet supplies it.

If Gradle selects a newer Maven version than the NuGet binding supports, fail
with `XAGRDL1003`: silently combining newer Java bytecode with older C# bindings
can fail at runtime. If the same artifact would be bound twice, retain the NuGet
binding and report `XAGRDL1004`. Compare selected versions and coordinates, not
filenames alone.

### Pack and transitive consumers

Set `Pack="false"` on external Maven artifacts. Do not embed third-party Maven
JARs/AARs in the produced NuGet package. Flow the selected dependency coordinates
and binding requirements through `buildTransitive` assets so consumers resolve
the same dependencies. Preserve the existing `Pack` behavior for the project's
own AAR. Validate direct and transitive consumers before shipping Layer 3.

## One Java and Kotlin compilation path (planned, Layer 2 and Layer 4)

`src/main/java` and `src/main/kotlin` are one Gradle source set.
`AndroidBindGradleSources` defaults to `true`. Setting it to `false` packages
these sources without generating C# bindings.

Compile all explicit `AndroidJavaSource` items with Gradle before `CoreCompile`,
including items with `Bind="false"`. If the user deletes the optional build
file but Java inputs remain, generate a minimal `build.gradle.kts` under `obj`.
Deleting the file must not disable explicit Java source compilation.

Supply NuGet/local JARs, `classes.jar` from AARs, and `mono.android.jar` as
`compileOnly`. These inputs provide types without being bundled a second time.
Keep bound and unbound outputs separate. `netAndroidCompileUnboundJava` emits
`net-android-unbound.jar`; bound output goes through `class-parse` and the
binding generator. Pass Java `-parameters` so binding parameter names survive.

Remove `_CompileBindingJava`. Narrow `_CompileJava` to generated Android
Callable Wrapper (ACW) stubs. Preserve R8 rules for generated bindings, JNI
entry points, and types referenced by managed code.

**Migration:** unbound Java that refers to C# ACW classes cannot be compiled
before those wrappers exist. Such code must stop depending on generated C#
implementations, for example by calling a stable Java interface implemented by
C#. Do not hide this ordering change by compiling the same source twice.

## Wrapper, versions, and isolation (Layer 1)

The SDK ships these files under `tools/gradle/`:

```text
gradlew
gradlew.bat
gradle/wrapper/gradle-wrapper.jar
gradle/wrapper/gradle-wrapper.properties
```

The Unix script has mode `755`; it is not a native binary signing input.
The wrapper JAR is covered by the Gradle Apache-2.0 notice. The distribution
ZIP is downloaded on first use into the user's Gradle cache, not shipped in
the workload. Its SHA-256 is pinned in the wrapper properties.

| Component | SDK default |
|---|---|
| Gradle | 9.6.0 |
| Android Gradle Plugin (AGP) | 9.5.1 |
| Kotlin | 2.4.21 |

`Configuration.props` owns these defaults. The SDK's generated bundled-version
targets expose them to consuming projects. An existing Gradle build retains
its own plugin and distribution choices.

For each project, select the wrapper in this order:

1. `$(_AndroidGradleWrapperDirectory)`, when explicitly set.
2. The wrapper beside the included Gradle build file.
3. The SDK wrapper.

An invalid explicit override is an error; do not silently select a different
version. Report `XAGRDL1000` when the selected wrapper does not exist.

### A single build file

If `ModuleName` is empty and no local `settings.gradle` or
`settings.gradle.kts` exists, create a synthetic root in
`%(OutputPath)root/` (normally below `$(IntermediateOutputPath)gradle/`).
The settings file includes `:module`, maps its project directory to the user's
directory, and sets its build filename to the included file. This prevents
Gradle 9 from finding an unrelated settings file in a parent directory.

The root build script declares AGP and `kotlin("jvm")` with `apply false`.
The latter pins the Kotlin classes used by AGP's built-in support; it does not
apply the standalone Kotlin JVM plugin to the Android module.

Plugin and dependency repositories use `AndroidGradleRepositoryUrl` when set.
Otherwise `RUNNINGONCI=true` selects the anonymous `dotnet-public-maven` feed,
as in `eng/gradle/plugin-repositories.gradle` and
`eng/gradle/dependency-repositories.gradle`. Local builds use Google Maven,
Maven Central, and (for plugins) the Gradle Plugin Portal. Do not add credentials
to generated scripts.

When local settings exist, or `ModuleName` is set, retain the existing project
root. Do not replace the user's settings, repositories, or module graph.
Pass `--project-cache-dir %(OutputPath).gradle`. The init script assigns separate
build directories for the root and modules. For synthetic builds the root
caches and Kotlin state stay under `obj`, not `.gradle`/`.kotlin` beside the
user's build file.

### Android defaults

Configure AGP's `LibraryExtension` when `com.android.library` is applied, before
the user's `android {}` block:

| AGP setting | Default |
|---|---|
| `namespace` | `$(ApplicationId).gradle`, or sanitized lowercase `$(RootNamespace).gradle` |
| `compileSdk` | Integer major of `$(_AndroidApiLevel)` |
| `defaultConfig.minSdk` | Integer major of `$(SupportedOSPlatformVersion)` |

MSBuild passes these as `netAndroidDefaultNamespace`, `netAndroidCompileSdk`,
and `netAndroidMinSdk` project properties. Explicit user assignments override
the defaults. `netAndroidBuildDirOverride` continues to select SDK-owned output.
Java keywords and namespace segments that do not start with a letter receive
a `net_` prefix. To compile against a minor Android API level, specify the matching
`compileSdk` and `compileSdkMinor` settings in the Gradle build file.

### Process lifetime

`PrepareAndroidGradleProjects` and `RunAndroidGradle` derive from
`MultithreadedAndroidTask` and each declares `[MSBuildMultiThreadableTask]`.
Use `TaskEnvironment` for paths, environment snapshots, and child processes.
Never change the process current directory or global environment.

`AndroidGradleDaemon` is `true` locally, and defaults to `false` when
`ContinuousIntegrationBuild` is `true`. Pass `--daemon` or `--no-daemon`
explicitly and use `--console=plain`. Close child standard input immediately.
Read standard output and error concurrently so neither pipe blocks the wrapper
or daemon startup on Windows. Release the MSBuild node while waiting and
reacquire it in `finally`. Cancellation terminates only this invocation.

MSBuild `Clean` deletes the redirected output directory and project cache
without running Gradle. It does not configure AGP or require a resolved JDK.
User-defined Gradle `clean` side effects are not run; invoke the wrapper
explicitly when those are required. A custom init script that writes outside
`OutputPath` is responsible for those additional outputs.

## Incremental and IDE contract (planned, Layer 2 and Layer 3)

Layer 1 retains the existing Gradle input scan and stamp-based skipping.
The stronger contract below belongs to Layer 2; Layer 1 does not claim a
measured sub-millisecond fast path.

Before any recursive file scan, use a cached, deterministic input list. The
untouched-file path must take less than 1 ms in a measured warm build, without
starting Java or Gradle. C# and XAML edits do not invalidate Gradle inputs.

`gradle.inputs.cache` records schema version, normalized input paths and their
membership, size and last-write time, build configuration, SDK/JDK paths,
wrapper identity, plugin versions, relevant MSBuild settings, and output
manifest identity. Its ordering and serialization must be deterministic.
Include Gradle scripts, settings, `gradle.properties`, version catalogs,
dependency locks, wrapper files, Java/Kotlin source, and Android manifests and
resources used by Gradle. Detect added and removed inputs, not only newer files.
Do not rewrite an unchanged cache.

The Gradle invocation emits `net-android-gradle.results.json` atomically:

```json
{
  "schemaVersion": 1,
  "project": "absolute/path/to/build.gradle.kts",
  "variant": "release",
  "inputsFingerprint": "sha256",
  "outputs": [
    { "path": "absolute/path/to/module-release.aar", "kind": "aar", "bind": true, "pack": true }
  ],
  "dependencies": [
    {
      "requested": "com.example:public-api:1.0",
      "selected": "com.example:public-api-android:1.0",
      "path": "absolute/path/in/gradle/cache/public-api-android-1.0.aar",
      "directApi": true,
      "bind": true,
      "pack": false
    }
  ]
}
```

Layer 2 defines and validates the output manifest; Layer 3 adds dependency
records. Readers reject unsupported schema versions and invalid records.
`ResolveAndroidGradleOutputs` reconstructs MSBuild items from this manifest
even when Gradle execution is skipped.

Check that every referenced artifact still exists. If `~/.gradle/caches` was
evicted, invalidate the result and resolve again; a surviving stamp is not
proof that a dependency still exists. Missing SDK-owned outputs also force
recovery. Never treat a failed or partial Gradle run as a valid cached result.

Do not start Gradle during `DesignTimeBuild`. Read the last valid result when
available; do not report a successful dependency restore if no valid result
exists. Add relevant Gradle inputs to `UpToDateCheckInput` so Visual Studio
requests a build after Gradle source/configuration changes.

## MSBuild reference

| Property | Default / contract | Layer |
|---|---|---|
| `AndroidGradleVersion` | SDK distribution version, 9.6.0 | 1 |
| `AndroidGradlePluginVersion` | Synthetic root AGP version, 9.5.1 | 1 |
| `AndroidGradleKotlinVersion` | Synthetic root Kotlin version, 2.4.21 | 1 |
| `AndroidGradleRepositoryUrl` | Optional repository for the synthetic root | 1 |
| `AndroidGradleDaemon` | `true`; `false` for CI builds | 1 |
| `EnableDefaultAndroidGradleItems` | `true`; post-project root build-file discovery | 2 |
| `AndroidBindGradleSources` | `true`; bind conventional source output | 2 |

`_AndroidGradleWrapperDirectory` and `_AGPInitScriptPath` remain private escape
hatches, not new public properties.

| Item / metadata | Contract | Layer |
|---|---|---|
| `AndroidGradleProject` | Explicit build file | Existing / 1 |
| `Bind`, `Pack` | Project output binding and packing; default `true` | Existing |
| `Configuration` | Gradle variant suffix; default `Release` | Existing |
| `ModuleName` | Optional existing Gradle module | Existing |
| `OutputPath` | Optional isolated Gradle output directory | Existing |
| `CreateAndroidLibrary`, `Visible` | Existing output item controls | Existing |
| `ResolveDependencies` | Compatibility control for external dependency resolution | 3 |
| `AndroidJavaSource` / `Bind` | Gradle-compiled explicit sources; preserve binding decision | 4 |
| `UpToDateCheckInput` | IDE build invalidation inputs | 2 |

| Target / task | Purpose | Layer |
|---|---|---|
| `_AndroidPrepareGradleProjects` / `PrepareAndroidGradleProjects` | Wrapper selection and synthetic files | 1 |
| `_BuildAndroidGradleProjects` / `RunAndroidGradle` | Build and consume Gradle outputs | Existing / 1 |
| `_CleanAndroidGradleProjects` | Clean explicit Gradle projects | Existing / 1 |
| `ResolveAndroidGradleOutputs` | Validate cached results and reconstruct items | 2 |
| `AndroidGradleRestore` | Explicit dependency restore without managed compilation | 3 |
| `netAndroidCompileUnboundJava` | Gradle task for unbound Java output | 4 |

| Diagnostic | Meaning | Layer |
|---|---|---|
| `XAGRDL1000` | Selected wrapper is missing | Existing / 1 |
| `XAGRDL1001` | Gradle command failed; includes task and exit code | 1 |
| `XAGRDL1003` | Selected Maven version is newer than the NuGet binding | 3 |
| `XAGRDL1004` | Duplicate bound artifact supplied by NuGet and Gradle | 3 |

## Delivery and acceptance

| PR | Scope | Required evidence |
|---|---|---|
| 1 | This spec, bundled wrapper, version pins, isolated root, AGP defaults, daemon-safe MT tasks | Explicit item builds Java + Kotlin and binds C# without local wrapper, settings, or Android boilerplate; existing multi-module builds still work; ordinary and strict MT builds |
| 2 | Default discovery, conventional sources, binding toggle, manifest/cache, IDE inputs | Added/deleted/older inputs, missing outputs, design-time behavior, C#/XAML-only skips, measured untouched-file fast path |
| 3 | Maven runtime graph, direct API binding, KMP redirects, NuGet overlap, restore target, transitive pack safety | BOM filtering, version conflicts, evicted cache recovery, direct and transitive package consumers |
| 4 | All `AndroidJavaSource` compilation via Gradle; ACW-only legacy javac | Bound/unbound Java, local/NuGet compile classpath, deleted build file, parameter names, shrinker behavior and migration diagnostics |
| 5 | Optional build file in all Android templates | Each template builds unchanged and after build-file deletion |

Each PR targets the preceding layer. Keep each layer useful on its own and
keep unimplemented contracts clearly marked until its acceptance checks pass.

## References

* [Gradle Wrapper](https://docs.gradle.org/current/userguide/gradle_wrapper.html)
* [Gradle daemon](https://docs.gradle.org/current/userguide/gradle_daemon.html)
* [Android library builds](https://developer.android.com/studio/projects/android-library)
* [AGP built-in Kotlin](https://developer.android.com/build/migrate-to-built-in-kotlin)
* [.NET for Android build items](https://learn.microsoft.com/dotnet/android/building-apps/build-items)
* [MSBuild multithreaded tasks](MSBuildBestPractices.md#multithreaded-tasks)
