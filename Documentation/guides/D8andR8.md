# Recommended Release settings

For .NET for Android and the Android target of .NET MAUI, start with the
project template's `Release` settings. Leave optimization overrides unset
unless you have a specific size or startup goal, or need to meet a store
requirement. For Google Play, publish a signed Android App Bundle (`.aab`)
and check the [Google Play code optimization requirements][play-optimization].
Those requirements depend on the size of your app's DEX code, and enabling
R8 alone does not guarantee that your app meets them.

## D8 and R8 do different jobs

- **D8** compiles Java bytecode into Android DEX bytecode. It replaces `dx`
  and is the default when you leave [`AndroidDexTool`][dex-tool] unset.
- **R8** shrinks Java bytecode and produces DEX in the same step, so a separate
  D8 pass is not needed. R8 replaces standalone ProGuard for this purpose.
  `Release` alone does not turn on R8. Some configurations, such as trimmable
  NativeAOT, enable it automatically.

If you want to reduce Java code size, set [`AndroidLinkTool`][link-tool] to
`r8` for Android `Release` builds. R8 does not trim managed .NET assemblies.
It reads ProGuard-format rules: add any needed keep rules in a file with the
[`ProguardConfiguration`][proguard-configuration] build action. Test the
resulting `Release` build, especially code that accesses Java classes or
members by name through reflection or JNI.

If startup time is the goal, measure it separately. Compiling more managed
code ahead of time can improve startup but increase app size. The relevant
settings depend on the runtime; see [ReadyToRun][ready-to-run] for CoreCLR
or [Mono AOT][mono-aot] for apps using Mono.

[play-optimization]: https://learn.microsoft.com/dotnet/maui/android/deployment/publish-google-play#google-play-code-optimization-requirements
[dex-tool]: ../docs-mobile/building-apps/build-properties.md#androiddextool
[link-tool]: ../docs-mobile/building-apps/build-properties.md#androidlinktool
[proguard-configuration]: ../docs-mobile/building-apps/build-items.md#proguardconfiguration
[ready-to-run]: ../docs-mobile/building-apps/build-properties.md#publishreadytorun
[mono-aot]: ../docs-mobile/building-apps/build-properties.md#runaotcompilation

# Retained typemap type roots

When managed trimming and R8 are enabled, CoreCLR and trimmable NativeAOT
builds derive Java class and interface roots from the final typemap rather than retaining
every class in the ACW map:

| Runtime and typemap | Retained-key source |
| --- | --- |
| NativeAOT, trimmable | Retained external typemap records in each RID's final ILC object |
| CoreCLR, trimmable | Surviving `TypeMapAttribute<T>` records in linked typemap assemblies, including empty stubs |

Inner builds return their exact source paths to the outer build. Keys are
unioned across the requested RIDs/ABIs; stale files from other builds are not
discovered by globbing. NativeAOT locates external typemap blobs with
`llvm-readobj`, resolves Java group identities using bounded `llvm-objdump`
relocations, reads their object-file byte ranges, and decodes the retained
NativeFormat keys. It does not require an ACW map or generate dependency graphs.

Both adapters and both ProGuard generators are `Microsoft.Android.Tasks`
tasks in `Microsoft.Android.Build.Tasks.dll`.
The adapters write `typemap.keys.txt` in the outer intermediate directory.
The format is UTF-8 without a BOM, one canonical JNI type name per line,
ordinal-sorted and distinct, with LF endings and a final LF when nonempty.
For example:

```text
android/app/Activity
example/Outer$Inner
```

The assembly and NativeAOT object adapters collapse implementation-specific
numeric aliases before writing this format. Valid JNI array entries contribute
their reference element type; primitive arrays do not contribute a type.
A valid zero-byte file means no retained types;
missing, unreadable, or unsupported inputs fail the build.

`GenerateTypeMapProguardConfiguration` knows only this format. It accepts a
union of keys files and writes deterministic type-root rules to
`proguard/proguard_project_references.cfg`:

```text
-keep class android.app.Activity
-keep interface android.app.Activity
-keep class example.Outer$Inner
-keep interface example.Outer$Inner
```

Each retained key emits both alternatives because the key format does not
encode whether the Java type is a class or interface. Outside
runtime-remapping mode, the root generator emits only type roots and no global
R8 options. In runtime-remapping mode, it also keeps members of retained
classes and interfaces while allowing R8 to rename them, and keeps public
static interface fields needed by older bindings that look up inherited
fields.

On CoreCLR, the root generator also writes these rules for each key:

```text
-if interface example.Outer$Inner
-keep,allowshrinking,allowobfuscation class * implements example.Outer$Inner
```

Managed interface proxy selection calls `Class.getInterfaces ()`, which R8
cannot see, so implementers of bound interfaces keep their interface edges.
R8 also matches `implements` against superclasses; `-if interface` limits the
rule to keys that are interfaces. The rule matches indirect implementers too.
It only has an effect on interfaces in the app's Java code (AndroidX, Kotlin,
and so on), because R8 never removes library interfaces such as `android.*`.
Proxy selection compares interface names, so implementers can be renamed.
CoreCLR uses a separate `GenerateTypeMapMemberProguardConfiguration` task to
write `proguard/proguard_typemap_members.cfg` from the same retained keys:

```text
-keepclasseswithmembers,allowobfuscation interface * { public static <fields>; }
-keepclassmembers,includedescriptorclasses interface * { public static <fields>; }
-keepclassmembers,includedescriptorclasses class * implements mono.android.IGCUserPeer { private <methods>; }
-keepclassmembers,includedescriptorclasses class android.app.Activity { public protected *; native <methods>; }
-keepclassmembers,includedescriptorclasses interface android.app.Activity { public protected *; native <methods>; }
-keepclassmembers,includedescriptorclasses class example.Outer$Inner { public protected *; native <methods>; }
-keepclassmembers,includedescriptorclasses interface example.Outer$Inner { public protected *; native <methods>; }
```

This preserves JNI-facing methods, constructors, and fields without also
preserving every member of Java-only dependencies. Bindings use only public
and protected Java members, and Java callable wrappers call managed code
through `native` methods, so private and package-private members are not
kept by name. The first two rules preserve public static interface fields and
their descriptor types so older precompiled bindings can look up inherited
fields through a child interface. They keep each declaring interface and its
field available, but allow its name to change. The Java callable wrapper rule
keeps private `[Export]` methods. Fields generated for a non-public
`[ExportField]` are not kept. R8's member matching includes inherited
accessible methods and superclass fields. Runtime field lookup reads from the
declaring interface, including when several superinterfaces are inherited. The
global field rules also keep otherwise unused Java-only interfaces that declare
public static fields, which can reduce shrinking. The separate
`proguard_typemap_coreclr.cfg` configuration preserves runtime bootstrap
classes and their members, the Kotlin `Result$Failure` wrapper and exception
field used by generated suspend bindings, plus View constructors used by
layout inflation. View setters are not kept globally; `proguard-android-optimize.txt`
keeps `void set*(***)` on public View subclasses for property animations.
Dynamic JNI or reflection access to types or members not represented
by retained managed bindings still needs application/library ProGuard rules.

Outside runtime-remapping mode, NativeAOT uses `proguard_typemap.cfg`, which
retains members of all surviving classes and interfaces, including
third-party types, while allowing unused types to disappear. Runtime-remapping
instead uses generated rules for retained keys, keeping their classes and
members while allowing R8 to rename them. Both policies keep explicit runtime
bootstrap roots rather than whole wrapper packages. User Java source
retention and application/library ProGuard rules remain separate.

The temporary private override `_AndroidEnableTypemapR8Trimming` controls
retained-key R8 rules, not CoreCLR's post-trim Java wrapper pruning. It
replaces the old NativeAOT-specific trimming and ProGuard switches. Leave it
unset to use retained keys in eligible managed-trimmed CoreCLR and NativeAOT
R8 builds. Set it to `false` to use legacy ACW class roots. The switch does
not enable R8 or managed trimming in otherwise ineligible builds.

NativeAOT object inspection uses `llvm-readobj` and adjacent `llvm-objdump`
from the resolved Android NDK. NativeAOT already requires this NDK for its
normal application link; `GetAndroidDependencies` includes it independently
of this pipeline.

CoreCLR respects `AndroidR8ObfuscationMode`. With the default `private-members`,
R8 can rename Java types and members outside the retained JNI rules. The
`includedescriptorclasses` modifier also preserves names of types in kept
member signatures, including types that have no retained managed binding.
Synthetic `mono/internal/` keys for interface static-member companions
produce rules for the real Java interface.
`disabled` writes `-dontobfuscate`. CoreCLR uses
`proguard-android-optimize.txt` in both modes, so disabling obfuscation does
not disable optimization.

NativeAOT's retained-key pipeline disables obfuscation with `-dontobfuscate`
and `--no-minification`. Its type-only policy does not yet protect JNI
descriptor types. It retains its non-optimizing defaults. With
runtime-remapping, rules generated from retained keys keep their classes and
members while allowing R8 to rename them; NativeAOT uses optimizing defaults
in this mode.
CoreCLR D8 and runtime-remapping exclude wrappers whose managed constructors
and callbacks were trimmed, unless the wrappers have retained keys or are
needed as base classes. For runtime-remapping builds, user ProGuard rules also
disable pre-javac wrapper pruning so explicit keep rules can retain wrappers.
This applies to `ProguardConfiguration` items and `ProguardConfigFiles` known
before pruning. Rules added later by `AfterGenerateAndroidManifest` can reach
R8, but cannot restore a wrapper already pruned before Java compilation.
If the project includes `AndroidJavaSource` files or Java library dependencies,
the build conservatively keeps all wrappers because those sources may reference them.
Nonshrinking/multidex-only builds and the existing complete
`ProguardConfigFiles` override do not use this retained-key pipeline.

Key extraction uses a stamp as its incremental output. NativeAOT preserves
the key file's timestamp when its contents do not change. A content-sensitive input
manifest also tracks source-list and runtime/trim-policy changes, so removing
a RID or switching modes cannot reuse stale type roots. The outputs are
registered in `FileWrites` and regenerated if deleted.

When managed trimming is disabled (`PublishTrimmed=false`), R8 still needs
keep rules for Java classes and members accessed from managed bindings.
CoreCLR generates `proguard/proguard_project_references.cfg` from the
untrimmed publish assemblies in each inner RID build before R8 runs.
Disabling managed trimming does not disable Java shrinking or optimization.

When this pipeline is not used and `AndroidR8ObfuscationMode` is
`private-members` (the default), the `R8` task writes keep rules into
`proguard/proguard_xamarin.cfg` only for the Java peer types that the
typemap scanner found in the managed assemblies: the names in `acw-map.txt`,
with the interfaces listed in `java-interfaces.txt`:

```
-keep,allowshrinking,allowoptimization,includedescriptorclasses class example.Bound { public protected *; }
-keep,allowoptimization,includedescriptorclasses interface example.IBound { public protected *; }
-keep,allowshrinking,allowobfuscation class * implements example.IBound
```

Managed code finds these types and their members by name and JNI signature, so the types in the signatures of their members also keep their names. R8 can rename
all other Java types, for example library-internal AndroidX and Kotlin
classes. Classes that implement a registered interface are not optimized,
because managed interface proxy selection uses `Class.getInterfaces()`.
Their names can change, because proxy selection matches interface names
only.

# Runtime JNI remapping

[`AndroidR8ObfuscationMode=runtime-remapping`](../docs-mobile/building-apps/build-properties.md#androidr8obfuscationmode)
selects JNI runtime remapping. NativeAOT uses the retained-key policy above;
CoreCLR generates remapping member rules from linked assemblies.
R8 runs after managed trimming (CoreCLR) or ILC (NativeAOT), while managed
assemblies keep their original JNI names.

CoreCLR packages the final mappings as optional `remapping_data` alongside its
required `coreclr_bootstrap` in each ABI's `libbinary_blobs.so`. NativeAOT
instead links raw remapping and bootstrap data objects into the existing
application shared library after R8, without recompiling the ILC object.
Neither path uses application-generated LLVM or native source code.
See [application shared libraries](../project-docs/ApkSharedLibraries.md)
and [NativeAOT startup data](../workflow/SystemProperties.md#bundled-nativeaot-startup-data)
for the payload and initialization contracts.

# Historical D8/R8 integration proposal

The remaining sections preserve the original integration proposal and its
measurements. They are not current property defaults, supported tool choices,
or toolchain acquisition instructions. In particular, the `dx` and standalone
ProGuard paths described historically must not be inferred from these notes.
See the current
[build properties](../docs-mobile/building-apps/build-properties.md) for
supported application settings.

# What is D8? What is R8?

At a high level, here are the steps that occur during an Android
application's Java compilation:
- `javac` compiles Java code
- `desugar` remove's the "sugar" (from Java 8 features) that are not
  fully supported on Android
- ProGuard shrinks compiled Java code
- `dx` "dexes" compiled Java code into Android [dex][dex] format. This
  is an alternate Java bytecode format supported by the Android
  platform.

This process has a few issues, such as:
- [proguard](https://www.guardsquare.com/en/products/proguard/manual)
  is made by a third party, and aimed for Java in general (not Android
  specific)
- `dx` is slower than it _could_ be

So in 2017, Google announced a "next-generation" dex compiler named
[D8](https://android-developers.googleblog.com/2017/08/next-generation-dex-compiler-now-in.html).

- D8 is a direct replacement for `dx`
- R8 is a replacement for ProGuard, that also "dexes" at the same
  time. If using R8, a D8 call is not needed.

Both tools have support for various other Android-specifics:
- Both `desugar` by default unless the `--no-desugaring` switch is
  specified
- Both support [multidex][multidex], although `d8` does not have
  support for using the ProGuard rules format (the
  `--main-dex-rules` switch).
- R8 has full support for [multidex][multidex].

Additionally, R8 is geared to be backwards compatible to ProGuard.
It uses the same file format for configuration and command-line
parameters as ProGuard.  However, at the time of writing this, there
are still several flags/features not implemented in R8 yet.

For more information on how R8 compares to ProGuard, please see
[this comparison from the ProGuard team](https://www.guardsquare.com/en/blog/proguard-and-r8).

You can find the source for D8 and R8 at:
<https://r8.googlesource.com/r8/>

For reference, `d8 --help`:
```
Usage: d8 [options] <input-files>
 where <input-files> are any combination of dex, class, zip, jar, or apk files
 and options are:
  --debug                 # Compile with debugging information (default).
  --release               # Compile without debugging information.
  --output <file>         # Output result in <outfile>.
                          # <file> must be an existing directory or a zip file.
  --lib <file>            # Add <file> as a library resource.
  --classpath <file>      # Add <file> as a classpath resource.
  --min-api               # Minimum Android API level compatibility
  --intermediate          # Compile an intermediate result intended for later
                          # merging.
  --file-per-class        # Produce a separate dex file per input class
  --no-desugaring         # Force disable desugaring.
  --main-dex-list <file>  # List of classes to place in the primary dex file.
  --version               # Print the version of d8.
  --help                  # Print this message.
```

For reference, `r8 --help`:
```
Usage: r8 [options] <input-files>
 where <input-files> are any combination of dex, class, zip, jar, or apk files
 and options are:
  --release                # Compile without debugging information (default).
  --debug                  # Compile with debugging information.
  --output <file>          # Output result in <file>.
                           # <file> must be an existing directory or a zip file.
  --lib <file>             # Add <file> as a library resource.
  --min-api                # Minimum Android API level compatibility.
  --pg-conf <file>         # Proguard configuration <file>.
  --pg-map-output <file>   # Output the resulting name and line mapping to <file>.
  --no-tree-shaking        # Force disable tree shaking of unreachable classes.
  --no-minification        # Force disable minification of names.
  --no-desugaring          # Force disable desugaring.
  --main-dex-rules <file>  # Proguard keep rules for classes to place in the
                           # primary dex file.
  --main-dex-list <file>   # List of classes to place in the primary dex file.
  --main-dex-list-output <file>  # Output the full main-dex list in <file>.
  --version                # Print the version of r8.
  --help                   # Print this message.
```

# What did .NET for Android do *before* D8/R8?

In other words, what is currently happening *before* we introduce D8/R8 support?

1. The [Javac](https://github.com/dotnet/android/blob/221a2190ebb3aaec9ecd9b1cf8f7f6174c43153a/src/Xamarin.Android.Build.Tasks/Tasks/Javac.cs)
   MSBuild task compiles `*.java` files to a `classes.zip` file.
2. The [Desugar](https://github.com/dotnet/android/blob/221a2190ebb3aaec9ecd9b1cf8f7f6174c43153a/src/Xamarin.Android.Build.Tasks/Tasks/Desugar.cs)
   MSBuild task "desugars" using `desugar_deploy.jar` if
   `$(AndroidEnableDesugar)` is `True`.
3. The [Proguard](https://github.com/dotnet/android/blob/221a2190ebb3aaec9ecd9b1cf8f7f6174c43153a/src/Xamarin.Android.Build.Tasks/Tasks/Proguard.cs)
   MSBuild task shrinks the compiled Java code if
   `$(AndroidEnableProguard)` is `True`. Developers may also supply
   custom proguard configuration files via `ProguardConfiguration`
   build items.
4. The [CreateMultiDexMainDexClassList](https://github.com/dotnet/android/blob/221a2190ebb3aaec9ecd9b1cf8f7f6174c43153a/src/Xamarin.Android.Build.Tasks/Tasks/CreateMultiDexMainDexClassList.cs)
   MSBuild task runs `proguard` to generate a final, combined
   `multidex.keep` file if `$(AndroidEnableMultiDex)` is `True`.
   Developers can also supply custom `multidex.keep` files via
   `MultiDexMainDexList` build items.
5. The [CompileToDalvik](https://github.com/dotnet/android/blob/221a2190ebb3aaec9ecd9b1cf8f7f6174c43153a/src/Xamarin.Android.Build.Tasks/Tasks/CompileToDalvik.cs)
   MSBuild task runs `dx.jar` to generate a final `classes.dex` file
   in `$(IntermediateOutputPath)android\bin`. If `multidex` is
   enabled, a `classes2.dex` (and potentially more) are also generated
   in this location.

# What does this process look like with D8 / R8 enabled?

.NET for Android now has two new MSBuild tasks: `<R8/>` and `<D8/>`.

1. The [Javac](https://github.com/dotnet/android/blob/221a2190ebb3aaec9ecd9b1cf8f7f6174c43153a/src/Xamarin.Android.Build.Tasks/Tasks/Javac.cs)
   MSBuild task will remain unchanged.
2. `D8` will run if `$(AndroidEnableMultiDex)` is `False`,
   `$(AndroidLinkTool)` is not `r8`, and "desugar" by default.
3. Otherwise, `R8` will run if `$(AndroidEnableMultiDex)` is `True` or
   `$(AndroidLinkTool)` is `r8` and will also "desugar" by default.

So in addition to be being faster in general (if Google's claims are
true), we will be calling a *single* command line tool to produce dex
files!

# So how do developers use it? What are sensible MSBuild property defaults?

Currently, a `csproj` file might have the following properties:
```xml
<Project>
    <PropertyGroup>
        <AndroidEnableProguard>True</AndroidEnableProguard>
        <AndroidEnableMultiDex>True</AndroidEnableMultiDex>
        <AndroidEnableDesugar>True</AndroidEnableDesugar>
    </PropertyGroup>
</Project>
```

To enable the new behavior, we have introduced two new enum-style
properties:
- `$(AndroidDexTool)` - supports `dx` or `d8`
- `$(AndroidLinkTool)` - supports `proguard` or `r8`

But for an existing project, a developer could opt-in to the new
behavior with two properties:
```xml
<Project>
    <PropertyGroup>
        <AndroidEnableProguard>True</AndroidEnableProguard>
        <AndroidEnableMultiDex>True</AndroidEnableMultiDex>
        <AndroidEnableDesugar>True</AndroidEnableDesugar>
        <!--New properties-->
        <AndroidDexTool>d8</AndroidDexTool>
        <AndroidLinkTool>r8</AndroidLinkTool>
    </PropertyGroup>
</Project>
```

There should be two new MSBuild properties to configure here, because:
- You could use `D8` in combination with `proguard`, as `R8` is not
  "feature complete" in comparison to `proguard`.
- You may not want to use code shrinking at all, but still use `D8`
  instead of `dx`.
- You shouldn't be able to use `dx` in combination with `R8`, it
  doesn't make sense.
- Developers should be able to use the existing properties for
  enabling code shrinking, `multidex`, and `desugar`.

Our reasonable defaults would be:
- If `AndroidDexTool` is omitted, `dx` and `CompileToDalvik`
  should be used. Until D8/R8 integration is deemed stable and enabled
  by default.
- If `AndroidDexTool` is `d8` and `AndroidEnableDesugar` is
  omitted, `AndroidEnableDesugar` should be enabled.
- If `AndroidLinkTool` is omitted and `AndroidEnableProguard` is
  `true`, we should default `AndroidLinkTool` to `proguard`.

MSBuild properties default to:
```xml
<AndroidDexTool Condition=" '$(AndroidDexTool)' == '' ">dx</AndroidDexTool>
<!--NOTE: $(AndroidLinkTool) would be blank if code shrinking is not used at all-->
<AndroidLinkTool Condition=" '$(AndroidLinkTool)' == '' And '$(AndroidEnableProguard)' == 'True' ">proguard</AndroidLinkTool>
<AndroidEnableDesugar Condition=" '$(AndroidEnableDesugar)' == '' And ('$(AndroidDexTool)' == 'd8' Or '$(AndroidLinkTool)' == 'r8') ">True</AndroidEnableDesugar>
```

If a user specifies combinations of properties:
- `AndroidDexTool` = `d8` and `AndroidEnableProguard` = `True`
  - `AndroidLinkTool` will get set to `proguard`
- `AndroidDexTool` = `dx` and `AndroidLinkTool` = `r8`
  - This combination doesn't really *make sense*, but we don't need to
    do anything: only `R8` will be called because it dexes and shrinks
    at the same time.
- `AndroidEnableDesugar` is enabled when omitted, if either `d8` or
  `r8` are used

For new projects that want to use D8/R8, code shrinking, and
`multidex`, it would make sense to specify:
```xml
<Project>
    <PropertyGroup>
        <AndroidEnableMultiDex>True</AndroidEnableMultiDex>
        <AndroidDexTool>d8</AndroidDexTool>
        <AndroidLinkTool>r8</AndroidLinkTool>
    </PropertyGroup>
</Project>
```

# Additional D8 / R8 settings?

`--debug` or `--release` needs to be explicitly specified for both D8
and R8. We use the [AndroidIncludeDebugSymbols][debug_symbols]
property for this.

`$(AndroidD8ExtraArguments)` and `$(AndroidR8ExtraArguments)` can be
used to explicitly pass additional flags to D8 and R8.

# How are we compiling / shipping D8 and R8?

We have added a submodule to `xamarin-android` for
[r8](https://r8.googlesource.com/r8/). It will be pinned to a commit
with a reasonable release tag, such as `1.2.50` for now.

To build r8, we have to:
- Download and unzip a tool named [depot_tools][depot_tools] from the
  Chromium project
- Put the path to `depot_tools` in `$PATH`
- Run `gclient` so it will download/bootstrap gradle, python, and
  other tools
- Run `python tools\gradle.py d8 r8` to compile `d8.jar` and `r8.jar`
- We will need to ship `d8.jar` and `r8.jar` in our installers,
  similar to how we are shipping `desugar_deploy.jar`

# Performance Comparison

| MSBuild Target         | Options Enabled        | Time    | APK size (bytes) | dex size (bytes) |
| ---                    | ---                    | ---:    | ---:             | ---:             |
| _CompileToDalvikWithDx | n/a                    | 11074ms | 13378157         | 3894720          |
| _CompileToDalvikWithD8 | d8, (desugar enabled)  | 8543ms  | 13124205         | 3314064          |
| _CompileToDalvikWithD8 | d8, (desugar disabled) | 9550ms  | 13124205         | 3314064          |
| _CompileToDalvikWithDx | multi-dex              | 15632ms | 13390498         | 3916496          |
| _CompileToDalvikWithD8 | d8, multi-dex          | 25979ms | 13054626         | 3264096          |
| _CompileToDalvikWithDx | proguard               | 11903ms | 12804717         | 2446964          |
| _CompileToDalvikWithD8 | d8, r8                 | 13799ms | 12513901         | 1835588          |
| _CompileToDalvikWithDx | multi-dex, proguard    | 17279ms | 12804770         | 2449512          |
| _CompileToDalvikWithD8 | d8, multi-dex, r8      | 13792ms | 12513954         | 1837588          |

_NOTE: desugar is enabled by default with d8/r8_

I timed this builds with [this script][powershell_script], with a "Hello World" Xamarin.Forms app. Build logs here: [d8andr8.zip][d8andr8_zip]

One can draw their own conclusions on which options are faster, better, smaller.

Some of my thoughts:
- Default options for d8 and r8 seem to be faster?
- Disabling `desugar` is slower?
- Enabling `multi-dex` makes the dex file larger, because new classes are required. The app wasn't large enough to warrant a `classes2.dex`.
- `d8` does not support multi-dex, and so choosing `d8` + `multi-dex` actually runs `r8` with `--no-tree-shaking --no-minification`. These options are _slower_?

[dex]: https://source.android.com/devices/tech/dalvik/dalvik-bytecode
[multidex]: https://developer.android.com/studio/build/multidex
[debug_symbols]: https://github.com/dotnet/android/blob/221a2190ebb3aaec9ecd9b1cf8f7f6174c43153a/src/Xamarin.Android.Build.Tasks/Xamarin.Android.Common.targets#L315-L336
[depot_tools]: http://commondatastorage.googleapis.com/chrome-infra-docs/flat/depot_tools/docs/html/depot_tools_tutorial.html
[powershell_script]: https://github.com/jonathanpeppers/HelloWorld/blob/39e2854f6ca39c0941fb8bd6f2a16d8b7663003e/build.ps1
[d8andr8_zip]: https://github.com/dotnet/android/files/2470385/d8andr8.zip
