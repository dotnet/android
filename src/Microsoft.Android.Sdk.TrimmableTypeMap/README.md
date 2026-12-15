# Trimmable typemap build pipeline

This document describes how the **trimmable** typemap implementation
is produced during an Android app
build, and how the MSBuild targets are kept incremental. It is aimed at
contributors working on the targets in
`src/Xamarin.Android.Build.Tasks/Microsoft.Android.Sdk/targets/Microsoft.Android.Sdk.TypeMap.Trimmable*.targets`
and the `GenerateTrimmableTypeMap` MSBuild task.

## Background

CoreCLR and NativeAOT applications use the **trimmable** typemap implementation.
The former `llvm-ir` and `managed` implementations are no longer selectable.
Instead of embedding the managed&nbsp;↔&nbsp;Java type mapping in generated
native code, the build generates small managed *TypeMap assemblies*
(one per input assembly, plus a `_Microsoft.Android.TypeMaps` root) and the Java
Callable Wrapper (JCW) `*.java` sources from the same scan. This keeps the
mapping trimmer-friendly: unused entries are removed by the IL linker.

The work happens in the `GenerateTrimmableTypeMap` task, invoked from the
`_GenerateTrimmableTypeMap` target. The runtime is selected by `_AndroidRuntime`
(`CoreCLR` or `NativeAOT`); the runtime-specific imports
(`*.Trimmable.CoreCLR.targets`, `*.Trimmable.NativeAOT.targets`) extend the
shared pipeline.

Generated JCWs are top-level Java classes, even when an explicit component or
registration name contains `$` (for example, `example.components.Outer$for`).
Name validation and source references preserve that identifier as a whole.
External Java nested types still use dotted source references and validate each
nested identifier separately.

## JNI callback boundary ownership

The scanner reads each resolved `n_*` callback's implementation body and managed
signature. Neither a package version nor the callback-format assembly attribute
proves that a managed-callable callback contains an exception boundary.

An exact trusted `Java.Interop.JniMarshal.SafeInvokeAction`/`SafeInvokeFunc` or
`Mono.Android` `JniMarshalTyped.Invoke_*` thunk owns its boundary. A recognized
inline boundary must have guarded `BeginMarshalMethod`, matching transition and
runtime locals, a `System.Exception` catch calling `OnUserUnhandledException`,
an enclosing `finally` calling `EndMarshalMethod`, and
`DebuggerDisableUserUnhandledExceptionsAttribute`. Unsupported or incomplete
shapes remain explicitly unrecognized. Reference assemblies never provide
implementation-body evidence, including references containing `ldnull; throw`
stubs.

Protected managed callbacks receive a direct-call forwarding UCO with no second
catch or transition. Raw, unrecognized, or unavailable callbacks receive a
compatibility `SafeInvokeAction`/`SafeInvokeFunc` call whose managed function
pointer exactly matches the captured callback signature. JNI boolean/character
ABI conversions remain at the forwarding boundary. Signatures outside the
helpers' finite generic overload set receive the equivalent full guarded
transition, catch, and finally instead. Existing `UnmanagedCallersOnly`
callbacks are registered directly and are never called as managed functions.
Connector factories are not invoked or rooted; normal trimming removes unused
connectors.

Exception policy runs through virtual `JniRuntime.OnUserUnhandledException`.
The Android runtime raises `UnhandledExceptionRaiser` and honors `Handled`
before base policy records the managed exception and debugger notification;
`EndMarshalMethod` subsequently publishes the JNI exception. Forwarders do not
call the legacy bridge-wait or immediate exception-reporting APIs. Equivalent
NativeAOT event policy requires the corresponding `JreRuntime` override.
Historical LLVM/Cecil wrappers did not universally give all legacy callback
bodies this modern transition/policy sequence.

Runtime implementations replace compile references for scanning, including
framework bindings. The per-RID implementation paths are generation inputs, so
body-only boundary changes rerun the scan. Ownership and managed signature
decisions participate in deterministic assembly fingerprints and wrapper reuse.
Different RID assets must agree on those decisions, including legacy callbacks;
different helper and inline bodies are equivalent when both own their boundary.
Debug-level build logging reports the classification and reason for each callback.

The optional implementation corpus test uses `JNI_CALLBACK_MONO_ANDROID` for the
in-tree API 37.2 implementation and `JNI_CALLBACK_CORPUS` for extracted pinned
package DLLs. Its framework counts are a snapshot of that API level; the test
does not download missing inputs.

## Target pipeline (CoreCLR, non-trimmed Debug build)

```
CoreCompile
   └─► _GenerateTrimmableTypeMap   (AfterTargets="CoreCompile")
          • scans @(ReferencePath) + framework/SDK assemblies + the app .dll
          • writes typemap/_*.TypeMap.dll + _Microsoft.Android.TypeMaps.dll
          • writes typemap/java/**/*.java (JCWs) and acw-map.txt
          • writes the merged AndroidManifest.xml
          • touches typemap/_GenerateTrimmableTypeMap.stamp
   ...
_ReadGeneratedTrimmableTypeMapAssemblies    (reads typemap-assemblies.txt)
_PrepareTrimmableNativeConfigAssemblies     (feeds _AndroidGenerateCoreClrBootstrapInputs)
_PrepareTrimmableTypeMapAssemblies          (feeds packaging / assembly store)
_GenerateJavaStubs                          (prepares manifest and runtime providers)
   └─► _CompileJava ─► _CompileToDalvik ─► packaging
_AndroidGenerateCoreClrBootstrap            (writes binary CoreCLR configuration)
   └─► _AndroidGenerateBinaryBlobs / _AndroidGenerateR8BinaryBlobs
```

`_GenerateJavaStubs` retains the build-order hook used by
`Microsoft.Android.Sdk.BuildOrder.targets`; the JCWs already exist and are
compiled in place from the generator output directory. This target wires up
the manifest and runtime providers.

CoreCLR bootstrap generation has its own inputs fingerprint and completion stamp,
independent of `_GeneratePackageManagerJava`, which writes only the entry assembly's
`MonoPackageManager_Resources.java`. The bootstrap fingerprint tracks environment,
runtime configuration, assembly and native library membership, and JNI preload
settings. Missing bootstrap data invalidates its stamp; unchanged payload bytes
retain their timestamps. NativeAOT continues to generate its linked data objects
and minimal Java providers independently.

For `CoreCLR` + `PublishTrimmed=true`, a second pass
(`_GeneratePostTrimTrimmableTypeMapJavaSources`, in the CoreCLR targets)
regenerates the JCWs from the **linked** assemblies into a `linked-java`
directory, which then becomes the source for `_GenerateJavaStubs`.

When retained-typemap R8 trimming is enabled, CoreCLR extracts keys from these
linked TypeMap assemblies. NativeAOT extracts retained external typemap records
from the final per-RID ILC objects, using the official Android NDK's
`llvm-readobj` and `llvm-objdump`; it does not require an ILC dependency graph.
NativeAOT always uses that NDK for the final application link, while CoreCLR
configuration and assembly-store generation need no native toolchain.
See the [R8 pipeline](../../Documentation/guides/D8andR8.md#retained-typemap-type-roots)
for the retained-key opt-in and ACW-retention fallback.

## Incrementality design

The pipeline follows the repository's
[MSBuild best practices](../../Documentation/guides/MSBuildBestPractices.md):
every expensive target declares `Inputs`/`Outputs`, re-emits its dynamic
`FileWrites`, and uses stamp files where a real output cannot serve as a
reliable timestamp sentinel.

### 1. A stamp file is the generator's incremental sentinel

`_GenerateTrimmableTypeMap` declares:

```xml
Inputs="@(ReferencePath);@(PrivateSdkAssemblies);@(FrameworkAssemblies);...;$(_AndroidManifestAbs);$(_AndroidBuildPropertiesCache)"
Outputs="$(_TrimmableTypeMapOutputStamp)"
```

The generated TypeMap DLLs are written with `Files.CopyIfStreamChanged`, so an
assembly whose **content** is unchanged keeps its old timestamp. If those DLLs
were the only `Outputs`, MSBuild would consider the target perpetually
out-of-date (its inputs are always newer than the untouched outputs) and re-run
it on every build. To avoid this, the target unconditionally `Touch`es a
dedicated stamp:

```xml
<Touch Files="$(_TrimmableTypeMapOutputStamp)" AlwaysCreate="true" />
```

so the stamp is always newer than the inputs after a run, and the target is
correctly **skipped** when none of the inputs changed.

> All assemblies that can contribute managed&nbsp;↔&nbsp;Java mappings must be
> inputs — including `@(PrivateSdkAssemblies)` and `@(FrameworkAssemblies)` —
> otherwise a change in one of them would not trigger regeneration.

### 2. `_GenerateJavaStubs` keys off both producer stamps

```xml
Inputs="$(_TrimmableTypeMapOutputStamp);$(_TrimmableJavaSourceStamp);@(_AndroidCoreClrEnvironmentInputs)"
Outputs="$(_AndroidStampDirectory)_GenerateJavaStubs.stamp"
```

The pre-trim stamp covers the generated manifest and other shared outputs. For
`CoreCLR` + `PublishTrimmed`, `_TrimmableJavaSourceStamp` is the post-trim stamp
and covers the linked JCW set. Both remain stable when their producer is
skipped, so a no-op build still skips `_GenerateJavaStubs` while a manifest-only
change is not lost just because the linked assemblies stayed unchanged.

The pre-trim CoreCLR pass deliberately does not write the final `acw-map.txt`
or `ApplicationRegistration.java` in trimmed builds. Those files are owned by
the post-trim pass; sharing their paths allowed a manifest-only pre-trim run to
overwrite the linked versions while the post-trim target remained up-to-date.

### 3. Stale generated Java sources are pruned (both passes)

When a managed type is removed — or trimmed away on the `PublishTrimmed` path —
its JCW must not linger in the generator directory, where it would otherwise
be compiled and packaged. Both generator passes report the JCWs they no longer
produce as `DeletedJavaFiles` (with `RelativePath` metadata). If anything was
deleted, the owning target deletes `$(_AndroidCompileJavaStampFile)` so
`_CompileJava` re-runs and drops the stale `.class` outputs:

```xml
<Delete Files="$(_AndroidCompileJavaStampFile)" Condition=" '@(_DeletedJavaFiles->Count())' != '0' " />
```

Both passes update their output directories in place:

- **Pre-trim** (`_GenerateTrimmableTypeMap`, writing `typemap/java`): the task
  scans the output directory and deletes any `*.java` the current pass did not
  produce.
- **Post-trim** (`_GeneratePostTrimTrimmableTypeMapJavaSources`, writing
  `typemap/linked-java`): the task updates files by content and prunes stale
  `*.java` files in place. Unchanged JCWs keep their timestamps, so a managed
  method-body change does not force `javac` and D8 to rebuild identical Java
  output.

The invariant is two-directional: the active generator directory contains
exactly the JCWs that should be compiled — no missing files and no stale files.
The post-trim pass persists its expected Java paths in
`typemap/linked-java-files.txt`. Before using the post-trim stamp, an always-run
validation target compares that list with the files on disk and invalidates the
stamp if a source is missing or unexpected, or if the ACW map or application
registration source is missing. If generation logs an error, stale pruning is
suppressed so a partial result cannot delete the last known-good output set.

### 4. Dynamic `FileWrites` are re-emitted on no-op builds

The set of generated assemblies and JCWs is data-dependent, so a build that
*skips* `_GenerateTrimmableTypeMap` cannot reconstruct the task's dynamic output
items from the target's `ItemGroup` alone. `_RecordTrimmableTypeMapFileWrites`
re-reads the
generated outputs from `typemap-assemblies.txt`, `java-files.txt`, and
`linked-java-files.txt`, then re-emits them — plus the stamps — into
`@(FileWrites)` *before* MSBuild's `IncrementalClean`. This avoids recursively
globbing both Java trees on every no-op build. When upgrading an existing
`obj` directory that predates either Java list, the record target temporarily
falls back to the corresponding directory glob so the old outputs survive
`IncrementalClean` long enough for generation to backfill the list.

### 5. CoreCLR skips unchanged shrunk-assembly copies

CoreCLR packages managed assemblies, so `_RemoveRegisterAttributeCoreClr`
copies the resolved assembly set into the shrunk/package locations. The target
uses the resolved assemblies, assembly-set hash, build properties, and project
imports as inputs and a stamp as its output. Missing destination assemblies
invalidate the stamp.

`*.dll.config` files are deliberately *not* copied alongside the shrunk
assemblies. .NET for Android does not support assembly configuration files (see
[OneDotNet.md](../../Documentation/guides/OneDotNet.md)): the `config_data`
field carried by the assembly store is never handed to the runtime — it only
appears in a `log_debug` message — so copying the files added an unavoidable
always-run step for no observable behavior.

NativeAOT keeps a separate always-run `_RemoveRegisterAttributeNativeAot`
target. Its project-local destination remap must execute on every build so a
skipped target cannot point `_ShrunkAssemblies` back into the shared runtime
pack and reintroduce cross-build races.

### 6. The generator does not run in design-time builds, and runs once

`_GenerateTrimmableTypeMap` is gated on `'$(DesignTimeBuild)' != 'true'`: in a
design-time build, project references may resolve to target paths that are not
produced when `SkipCompilerExecution=true`, and the generator output is not
needed to provide IDE information. Combined with the
`'$(_OuterIntermediateOutputPath)' == ''` guard (which skips inner per-RID
builds), the generator runs exactly once per outer build.

## Files

| File | Role |
| ---- | ---- |
| `Microsoft.Android.Sdk.TypeMap.Trimmable.targets` | Shared pipeline: generation, Java stubs, packaging hookup, incremental `FileWrites`. |
| `Microsoft.Android.Sdk.TypeMap.Trimmable.CoreCLR.targets` | CoreCLR specifics, incl. the post-trim `linked-java` regeneration. |
| `Microsoft.Android.Sdk.TypeMap.Trimmable.NativeAOT.targets` | NativeAOT specifics (ILC inputs, proguard). |
| `../Microsoft.Android.Build.Tasks/Tasks/GenerateTrimmableTypeMap.cs` | The net12.0 MSBuild task front-end for the generator. |
| `../Microsoft.Android.Build.Tasks/Tasks/GetAndroidPackageName.cs` | The net12.0 package-name task; shares Java identifier validation with the generator. |
| `Microsoft.Android.Sdk.TrimmableTypeMap/**` | The net12.0 generator/scanner library invoked by the task. |
