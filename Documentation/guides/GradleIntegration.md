# Gradle integration

Use Gradle in a .NET for Android project to compile Java and Kotlin source and
resolve Maven dependencies. You can package a dependency without C# bindings,
or generate bindings so C# code can call its APIs.

Gradle does not replace NuGet for .NET packages. The .NET build continues to
handle C#, Android resources, signing, packaging, D8, and R8.

## Add a Gradle build file

The .NET for Android project templates include an optional `build.gradle.kts`
file:

```kotlin
plugins {
    id("com.android.library")
}
```

You can delete this file if you don't need it. You don't need to add
`gradlew`, `gradlew.bat`, a wrapper JAR, or `settings.gradle.kts` to use it:
the Android SDK supplies the Gradle wrapper and Android library defaults.

The build automatically includes a `build.gradle.kts` or `build.gradle` file
in the project root. If both exist, `build.gradle.kts` takes precedence. Set
`EnableDefaultAndroidGradleItems` to `false` to disable this automatic
inclusion:

```xml
<PropertyGroup>
  <EnableDefaultAndroidGradleItems>false</EnableDefaultAndroidGradleItems>
</PropertyGroup>
```

This setting doesn't disable explicitly included `AndroidGradleProject` items.
An explicitly included root build file isn't added a second time.

## Add Maven dependencies

Declare dependencies in `build.gradle.kts` using the Gradle dependency DSL.
Replace the example coordinates with the libraries and versions you need:

```kotlin
plugins {
    id("com.android.library")
}

dependencies {
    implementation("com.example:runtime:1.0")
    api("com.example:public-api:1.0")
}
```

The build resolves `releaseRuntimeClasspath` and includes its selected
artifacts in the Android package:

| Declaration | C# bindings |
|---|---|
| `implementation(...)` | No bindings are generated. |
| Direct `api(...)` | Bindings are generated. |

Transitive dependencies aren't bound by default, including dependencies of
an `api` library. Declare a dependency directly with `api(...)` when C# code
needs its bindings.

For Kotlin Multiplatform dependencies, Gradle can select an Android variant
instead of the declared component. The direct declaration still controls
whether that variant is bound. A BOM or platform supplies version constraints;
it isn't packaged as a library.

To resolve Gradle dependencies without compiling the managed project, run:

```shell
dotnet build -t:AndroidGradleRestore
```

### Dependencies also provided by NuGet

An existing `AndroidLibrary` with matching `JavaArtifact` metadata supplies
the Java payload instead of a duplicate Gradle artifact. A NuGet package's
runtime DLL alone does not establish Java payload ownership, so a matching
NuGet binding does not suppress the Gradle JAR or AAR. If Gradle selects a
newer Maven version than an existing Java payload or binding supports, or
selects a payload older than its managed binding, the build reports
`XAGRDL1003`. Align the Java payload and binding versions.

If both NuGet and Gradle would generate bindings for the same artifact, the
build retains the NuGet binding and reports `XAGRDL1004`.

The build checks NuGet packages selected for the current target framework and
runtime identifier. A package used only by another target doesn't replace the
Gradle artifact. Maven variants with different classifiers are separate artifacts.

Dependency resolution is currently opt-in through
`_AndroidGradleResolveDependencies=true` for applications and binding projects.
It is not supported in Android library projects. The build cannot yet identify Java
classes inside a NuGet binding's embedded JARs or adjacent AARs as the same
Maven artifact. When a NuGet binding already includes those classes, declaring
the same artifact in Gradle may produce duplicate-class errors. Until
[payload ownership is tracked](https://github.com/dotnet/android/issues/14265),
avoid combining those inputs for the same artifact.

### Dependencies from project references

A `ProjectReference` brings in external Maven dependencies that its Android
library does not package. The build selects one Java payload for each Maven
artifact and classifier and reuses bindings from the referenced project.
If the selected Java version is newer than those bindings, the build reports
`XAGRDL1003`. Update the referenced project's dependency or select a
compatible Java version.

With `dotnet build --no-dependencies` or `NoBuild=true`, the build reads the
referenced project's previous outputs without running Gradle or restoring its
Maven dependencies. Build the referenced project first. A project reference
with `ReferenceOutputAssembly="false"` does not bring in Java dependencies.

### Pack a library

External Maven artifacts aren't embedded in the NuGet package produced by
`dotnet pack`. Dependency information flows through `buildTransitive` assets,
so consuming projects resolve the required artifacts. The `Pack` metadata on
an `AndroidGradleProject` controls whether its own output is included.

## Add Java and Kotlin source

Put source files in the conventional Gradle directories:

```text
src/main/java/
src/main/kotlin/
```

Gradle compiles both directories as part of the Android library and generates
C# bindings by default. For example, add
`src/main/java/example/JavaGreeting.java`:

```java
package example;

public class JavaGreeting {
    public static String greet() { return "Hello from Java"; }
}
```

Add `src/main/kotlin/example/KotlinGreeting.kt`:

```kotlin
package example

object KotlinGreeting {
    @JvmStatic fun greet(): String = "Hello from Kotlin"
}
```

After you build the project, C# code can call both methods:

```csharp
string message = Example.JavaGreeting.Greet () + Example.KotlinGreeting.Greet ();
```

To include the compiled code without generating bindings, set:

```xml
<PropertyGroup>
  <AndroidBindGradleSources>false</AndroidBindGradleSources>
</PropertyGroup>
```

When the SDK automatically includes a root Gradle build file, it removes
default `AndroidJavaSource` items under `src/`. Gradle compiles files in its
source sets, such as `src/main/java`. Setting `Bind="false"` with
`AndroidJavaSource Update` does not move a file from Gradle to the .NET build.
Gradle compiles its Java source before the build generates Java callable
wrappers for C# types. To call C# from Gradle-compiled Java code, use a Java
interface implemented by C# instead.

By default, .NET for Android still compiles `AndroidJavaSource` files outside
`src/`, such as `Helpers\Unbound.java`. In an Android application project,
set `Bind="false"` on such a file to compile it after the build generates
the wrappers, without generating a C# binding:

```xml
<ItemGroup>
  <AndroidJavaSource Update="Helpers\Unbound.java" Bind="false" />
</ItemGroup>
```

See [AndroidJavaSource](../docs-mobile/building-apps/build-items.md#androidjavasource)
for how to preserve the C# types and members that Java calls in a trimmed app.

## Use an existing Gradle project

To build a Gradle project outside the .NET project root, add an
`AndroidGradleProject` item. For a multi-module project, set `ModuleName` to
the module to build:

```xml
<ItemGroup>
  <AndroidGradleProject Include="path/to/project/build.gradle.kts"
                        ModuleName="mylibrary" />
</ItemGroup>
```

The project output is bound and included by default. Set `Bind="false"` to
include it without generating bindings, or `CreateAndroidLibrary="false"` to
avoid adding its AAR output as an `AndroidLibrary`. Set
`ResolveDependencies="false"` to consume only the project output without
resolving external dependencies.

The `Configuration` metadata selects the Gradle variant and defaults to
`Release`. `OutputPath` overrides the Gradle output directory. See
[AndroidGradleProject](../docs-mobile/building-apps/build-items.md#androidgradleproject)
for the item metadata.

## Gradle wrapper and versions

The Android SDK includes a Gradle wrapper. It downloads the pinned Gradle
distribution into the user's Gradle cache on first use and verifies its
SHA-256 checksum. A wrapper beside the Gradle build file takes precedence over
the SDK wrapper, so you can use a project-local wrapper to select another
Gradle version.

| Component | SDK default |
|---|---|
| Gradle | 9.6.0 |
| Android Gradle Plugin (AGP) | 9.5.1 |
| Kotlin | 2.4.21 |

`AndroidGradleVersion` identifies the SDK wrapper's distribution; changing
the property doesn't rewrite `gradle-wrapper.properties`. The
`AndroidGradlePluginVersion` and `AndroidGradleKotlinVersion` properties
select the plugin versions used for a single build file without its own
settings. Existing Gradle settings and plugin declarations keep their own
versions.

For a single build file without local settings, the SDK creates an isolated
Gradle root under the intermediate output directory. This prevents Gradle from
using an unrelated parent settings file and keeps its project cache out of the
source directory.

The SDK uses Google Maven and Maven Central for dependencies, and also the
Gradle Plugin Portal for plugins. When `RUNNINGONCI=true`, it uses the
`dotnet-public-maven` feed instead. Set `AndroidGradleRepositoryUrl` to use
another repository for a build without its own settings. This property doesn't
replace repositories in user-owned settings.

## Android library defaults

For the `com.android.library` plugin, the SDK supplies these defaults:

| Setting | Default |
|---|---|
| `namespace` | `$(ApplicationId).gradle`, or a sanitized lowercase `$(RootNamespace).gradle` |
| `compileSdk` | Major version of the project's Android API level |
| `defaultConfig.minSdk` | Major version of `$(SupportedOSPlatformVersion)` |

Java keywords and namespace segments that don't start with a letter receive a
`net_` prefix. You can override the defaults in the build file:

```kotlin
android {
    namespace = "com.example.library"
}
```

To compile against a minor Android API level, specify the matching `compileSdk`
and `compileSdkMinor` settings in the Gradle build file.

## Build behavior

Gradle runs in daemon mode by default. Set `AndroidGradleDaemon` to `false` to
disable the daemon. The default is `false` when
[`ContinuousIntegrationBuild`](https://learn.microsoft.com/dotnet/core/project-sdk/msbuild-props#continuousintegrationbuild)
is `true`.

The build tracks Gradle scripts and settings, wrapper files, dependency locks,
Java and Kotlin source, Gradle resources, and relevant build settings. It
reruns Gradle when these inputs change or required outputs are missing. C#-only
and XAML-only changes don't run Gradle when its inputs and outputs are
unchanged. If cached dependencies are removed, the build resolves them again.

Gradle doesn't run during a design-time build. The IDE uses the last valid
results when available and requests a build when Gradle inputs change.

MSBuild `Clean` deletes SDK-owned Gradle output and project caches without
running Gradle. To run a custom Gradle `clean` action, invoke the wrapper
explicitly. A custom init script that writes outside `OutputPath` must clean
those additional outputs.

## Settings and diagnostics

| Property | Purpose |
|---|---|
| `EnableDefaultAndroidGradleItems` | Automatically include the root build file. Default: `true`. |
| `AndroidBindGradleSources` | Generate bindings for source in the conventional Gradle directories. Default: `true`. |
| `AndroidGradleDaemon` | Use the Gradle daemon. Default: `true`, or `false` for CI builds. |
| `AndroidGradleVersion` | SDK wrapper distribution version. |
| `AndroidGradlePluginVersion` | AGP version for a single build file without settings. |
| `AndroidGradleKotlinVersion` | Kotlin version for a single build file without settings. |
| `AndroidGradleRepositoryUrl` | Repository for a single build file without settings. |

| Diagnostic | Meaning |
|---|---|
| `XAGRDL1000` | The selected Gradle wrapper is missing. |
| `XAGRDL1001` | A Gradle command failed. Check the Gradle output for details. |
| `XAGRDL1002` | Gradle did not produce valid dependency results. |
| `XAGRDL1003` | The selected Maven version is incompatible with an existing Java payload or binding. |
| `XAGRDL1004` | NuGet and Gradle both supply bindings for the same artifact. |
| `XAGRDL1005` | Gradle dependency resolution is enabled in a library project. Only applications support it. |
| `XAGRDL1007` | One `AndroidLibrary` provides an artifact that is already bound and a Gradle API dependency that still needs a binding. |

## References

* [Gradle Wrapper](https://docs.gradle.org/current/userguide/gradle_wrapper.html)
* [Gradle daemon](https://docs.gradle.org/current/userguide/gradle_daemon.html)
* [Android library builds](https://developer.android.com/studio/projects/android-library)
* [AGP built-in Kotlin](https://developer.android.com/build/migrate-to-built-in-kotlin)
* [.NET for Android build items](https://learn.microsoft.com/dotnet/android/building-apps/build-items)
