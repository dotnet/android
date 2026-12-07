# Test Catalog

Mapping of test area keywords to assemblies, filters, and build prerequisites.

**Legend:**
- **Assembly**: The test DLL to pass to `dotnet test` (relative to repo root). `${TFM}` = current `DotNetStableTargetFramework` from `Directory.Build.props`.
- **Filter**: The `--filter` argument for host-side `dotnet test`, or on-device MTP category/property notes.
- **Build**: What must be built before running:
  - **Standalone** — Can run with `dotnetup dotnet test --project <project>.csproj`. No local SDK needed.
  - **Full-build** — Requires the local SDK (`dotnet-local.sh`). Build with `bash eng/install-dotnet.sh`, select `bin/Debug/dotnet` on `PATH`, then `dotnet build Microsoft.Android.slnx -c Debug`.
- **Device**: Whether an Android device/emulator is required.

---

## Standalone Tests — No Local SDK Required

These tests can be run immediately with `dotnet test` on the `.csproj`, even if the repo has not been fully built.

**Note:** Git submodules must be initialized. Run `git submodule update --init --recursive` if needed.

| Test Area | Project | Command |
|-----------|---------|---------|
| **modern Android build tasks** | `src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/` | `dotnetup dotnet test --project src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/Microsoft.Android.Build.Tasks.Tests.csproj -v minimal` ⚠️ Without a filter this also runs `BannedPInvokeTests`, which needs the built SDK; on an unbuilt tree add `--filter "FullyQualifiedName!~BannedPInvokeTests"` |
| **compression metadata and MT configuration isolation** | `src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/` | `dotnetup dotnet test --project src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/Microsoft.Android.Build.Tasks.Tests.csproj -v minimal --filter FullyQualifiedName~CompressionMetadataTests` — includes production compression targets with ordinary and strict `-m -mt -nr:false -warnaserror:MSB4286,MSB4287,MSB4288` builds |
| **temporary-directory target execution/inference** | `src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/` | `dotnetup dotnet test --project src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/Microsoft.Android.Build.Tasks.Tests.csproj -v minimal --filter FullyQualifiedName~TemporaryDirectoryTargetsTests` |
| **package manager Java generation** | `src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/` | `dotnetup dotnet test --project src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/Microsoft.Android.Build.Tasks.Tests.csproj -v minimal --filter FullyQualifiedName~GeneratePackageManagerJavaTests` |
| **Gradle targets command quoting/environment** | `src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/` | `dotnetup dotnet test --project src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/Microsoft.Android.Build.Tasks.Tests.csproj -v minimal --filter FullyQualifiedName~AndroidGradleTargetsTests` |
| **aidl** | `tests/Xamarin.Android.Tools.Aidl-Tests/` | `dotnetup dotnet test --project tests/Xamarin.Android.Tools.Aidl-Tests/Xamarin.Android.Tools.Aidl-Tests.csproj -v minimal` |
| **source writer** | `tests/Xamarin.SourceWriter-Tests/` | `dotnetup dotnet test --project tests/Xamarin.SourceWriter-Tests/Xamarin.SourceWriter-Tests.csproj -c Debug --report-trx` |
| **java source** | `tests/Java.Interop.Tools.JavaSource-Tests/` | `dotnetup dotnet test --project tests/Java.Interop.Tools.JavaSource-Tests/Java.Interop.Tools.JavaSource-Tests.csproj -v minimal` |
| **maven** | `tests/Java.Interop.Tools.Maven-Tests/` | `dotnetup dotnet test --project tests/Java.Interop.Tools.Maven-Tests/Java.Interop.Tools.Maven-Tests.csproj -v minimal` |
| **api xml adjuster** | `tests/Xamarin.Android.Tools.ApiXmlAdjuster-Tests/` | `dotnetup dotnet test --project tests/Xamarin.Android.Tools.ApiXmlAdjuster-Tests/Xamarin.Android.Tools.ApiXmlAdjuster-Tests.csproj -v minimal` |
| **Java peer naming** | `tests/Java.Interop.Tools.JavaCallableWrappers-Tests/` | `dotnetup dotnet test --project tests/Java.Interop.Tools.JavaCallableWrappers-Tests/Java.Interop.Tools.JavaCallableWrappers-Tests.csproj -v minimal` |
| **java type system** | `tests/Java.Interop.Tools.JavaTypeSystem-Tests/` | `dotnetup dotnet test --project tests/Java.Interop.Tools.JavaTypeSystem-Tests/Java.Interop.Tools.JavaTypeSystem-Tests.csproj -v minimal` |
| **expressions** | `tests/Java.Interop.Tools.Expressions-Tests/` | `dotnetup dotnet test --project tests/Java.Interop.Tools.Expressions-Tests/Java.Interop.Tools.Expressions-Tests.csproj -v minimal` ⚠️ Requires `javac` |
| **generator tools** | `tests/Java.Interop.Tools.Generator-Tests/` | `dotnetup dotnet test --project tests/Java.Interop.Tools.Generator-Tests/Java.Interop.Tools.Generator-Tests.csproj -v minimal` |
| **generator** | `tests/generator-Tests/` | `dotnetup dotnet test --project tests/generator-Tests/generator-Tests.csproj -v minimal` |
| **bytecode** | `tests/Xamarin.Android.Tools.Bytecode-Tests/` | `dotnetup dotnet test --project tests/Xamarin.Android.Tools.Bytecode-Tests/Xamarin.Android.Tools.Bytecode-Tests.csproj -v minimal` ⚠️ Requires `javac` |
| **base tasks** | `tests/Microsoft.Android.Build.BaseTasks-Tests/` | `dotnetup dotnet test --project tests/Microsoft.Android.Build.BaseTasks-Tests/Microsoft.Android.Build.BaseTasks-Tests.csproj -v minimal` |
| **Android test adapter streaming/TRX** | `tests/Xamarin.Android.Tools.AndroidSdk-Tests/` | `dotnetup dotnet test --project tests/Xamarin.Android.Tools.AndroidSdk-Tests/Xamarin.Android.Tools.AndroidSdk-Tests.csproj -v minimal -p:AndroidToolsDisableMultiTargeting=false -p:DotNetTargetFrameworkVersion=10.0 --filter "FullyQualifiedName~StreamingTests"` |
| **android sdk tools** | `tests/Xamarin.Android.Tools.AndroidSdk-Tests/` | `dotnetup dotnet test --project tests/Xamarin.Android.Tools.AndroidSdk-Tests/Xamarin.Android.Tools.AndroidSdk-Tests.csproj -v minimal -p:AndroidToolsDisableMultiTargeting=false -p:DotNetTargetFrameworkVersion=10.0` |

The modern build-task `NativeAotSystemPropertiesTests` additionally compiles the production
NativeAOT offset-based property reader. Its native probe memory-maps the generated
ELF `.o` and reads the raw bootstrap body without Java/JNI transport or payload copies.
It uses the production raw-only envelope reader and checks compressed/truncated rejection.
On macOS/Linux, these tests require a C++23 compiler (`clang++`, or `CXX`); they do not
require an Android device or a locally built Android SDK.

`GetAndroidDefineConstantsTests` executes both registered task names through `dotnet msbuild`.
On Windows it also runs them through the full-framework `MSBuild.exe` from the pinned
`Microsoft.Build.Runtime` test dependency. `Runtime="NET"` hosting requires MSBuild 18 or
newer; Visual Studio 2022's MSBuild 17 cannot host these tasks. The generated test project
supplies the build SDK's `NetCoreSdkRoot` and `DOTNET_HOST_PATH`, which normally come from
the .NET SDK imports, so the Full host can launch its .NET task worker. Missing tools or
failed task-host execution fail the tests. Other platforms skip only the Full MSBuild cases.
Run the focused standalone suite with:
`dotnetup dotnet test --project src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/Microsoft.Android.Build.Tasks.Tests.csproj -v minimal --filter FullyQualifiedName~GetAndroidDefineConstantsTests`.

---

The `TypeMapProguardTargetsTests` NativeAOT cases in the modern build-task suite
also require the NDK `llvm-readobj` and adjacent `llvm-objdump` and `clang`
executables. Pass
`-p:_NativeAotLlvmReadObjPath=/path/to/ndk/toolchains/llvm/prebuilt/<host>/bin/llvm-readobj`
(with `.exe` on Windows) to execute them; without it, those cases are reported as
skipped. Other target regression cases do not require native tools.

## Banned C Function P/Invokes (full-build — requires local SDK)

Build the SDK in the same configuration, then run:
`dotnetup dotnet test --project src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/Microsoft.Android.Build.Tasks.Tests.csproj -v minimal --filter FullyQualifiedName~BannedPInvokeTests`

## Host-Side MSBuild Tests (full-build — requires local SDK)

Assembly: `bin/TestDebug/${TFM}/Xamarin.Android.Build.Tests.dll`
Build: Full-build — `bash eng/install-dotnet.sh`, select `bin/Debug/dotnet` on `PATH`, then `dotnet build Microsoft.Android.slnx -c Debug`
Device: No

| Test Area | Filter | Test Classes / Notes |
|-----------|--------|---------------------|
| **build** (general) | `--filter "FullyQualifiedName~BuildTest"` | `BuildTest`, `BuildTest2`, `BuildTest3` — core build pipeline tests |
| **smoke** | `--filter "TestCategory=SmokeTests"` | Quick subset of build, packaging, and asset pack tests |
| **native aot** | `--filter "FullyQualifiedName~NativeAotBuildTests"` | NativeAOT build and packaging tests |
| **bindings** | `--filter "FullyQualifiedName~BindingBuildTest"` | Java binding generation and build tests |
| **packaging** | `--filter "FullyQualifiedName~PackagingTest"` | APK/AAB packaging, signing, zipalign |
| **incremental build** | `--filter "FullyQualifiedName~IncrementalBuildTest"` | Incremental build correctness tests |
| **resources** | `--filter "FullyQualifiedName~AndroidUpdateResourcesTest"` | Android resource processing (aapt2) |
| **aapt2** | `--filter "FullyQualifiedName~Aapt2"` | aapt2 task-level tests (in `Tasks/`) |
| **manifest** | `--filter "FullyQualifiedName~ManifestTest"` | AndroidManifest.xml generation and merging |
| **sdk** | `--filter "FullyQualifiedName~XASdkTests"` | .NET SDK-style project tests |
| **single project** | `--filter "FullyQualifiedName~SingleProjectTest"` | Android single-project build and packaging tests |
| **fsharp** | `--filter "TestCategory=FSharp"` | F# project build tests |
| **wear** | `--filter "FullyQualifiedName~WearTests"` | Wear OS build tests |
| **code behind** | `--filter "FullyQualifiedName~CodeBehindTests"` | Layout code-behind generation |
| **asset packs** | `--filter "FullyQualifiedName~AssetPackTests"` | Play Asset Delivery tests |
| **gradle** | `--filter "FullyQualifiedName~AndroidGradleProjectTests"` | Gradle project integration |
| **deferred build** | `--filter "FullyQualifiedName~DeferredBuildTest"` | Deferred build tests |
| **linker** | `--filter "FullyQualifiedName~LinkerTests"` | IL Linker / trimmer tests |
| **library** | `--filter "FullyQualifiedName~BuildWithLibraryTests"` | Building with library references |
| **environment** | `--filter "FullyQualifiedName~EnvironmentContentTests"` | Environment variable injection tests |
| **dependencies** | `--filter "FullyQualifiedName~AndroidDependenciesTests"` | Android SDK/NDK dependency resolution |
| **trimmable type map (build)** | `--filter "FullyQualifiedName~TrimmableTypeMapBuildTests"` | Trimmable type map build integration |

### Task-level unit tests

Same assembly as above. These test individual MSBuild tasks in isolation with `MockBuildEngine`.

| Test Area | Filter | Notes |
|-----------|--------|-------|
| **tasks** (all) | `--filter "FullyQualifiedName~Xamarin.Android.Build.Tests.Tasks"` | All task-level tests |
| **d8/dex** | `--filter "FullyQualifiedName~D8Tests"` | D8 dexing task |
| **filter assemblies** | `--filter "FullyQualifiedName~FilterAssembliesTests"` | Assembly filtering |
| **resource generation** | `--filter "FullyQualifiedName~GenerateResourceCaseMapTests"` | Resource case map generation |
| **debug key** | `--filter "FullyQualifiedName~AndroidCreateDebugKeyTests"` | Debug keystore creation task |
| **bundletool commands** | `--filter "FullyQualifiedName~BundleToolTaskTests"` | Command-line generation only; no project builds or device |
| **ndk** | `--filter "FullyQualifiedName~AndroidNdkToolsTests"` | Canonical NDK tools and Clang runtime discovery |

---

## Trimming and AOT Tests (full-build — requires local SDK + device)

Assembly: `bin/TestDebug/TrimmingTests/${TFM}/TrimmingTests.dll`
Build: Full-build + device/emulator connected
Device: **Yes** (`[TestCategory("UsesDevice")]`)

Each case is a purpose-built single-file Android console app in `tests/TrimmingTests/Cases/` with a `#:property` directive for its
own `ApplicationId`; `Cases/Directory.Build.props` sets `AndroidConsoleApplication=true` for the case apps. Cases declaring
trimming expectations also reference
`#:project TrimmingTests.Expectations/TrimmingTests.Expectations.csproj`.
Prefer top-level statements for the entry point, which succeeds by returning normally or fails with an exception or nonzero exit
code. Cases that need an activity window are normal apps run without instrumentation: they set
`#:property AndroidConsoleApplication=false`, have a `MainLauncher` activity, and log one `TRIMMING_TEST_RESULT: PASS` or
`TRIMMING_TEST_RESULT: FAIL ...` line; their tests are `[DoNotParallelize]`. A case that needs more files lives in `Cases/<Case>/<Case>.cs` next to its `Resources/`, `AndroidManifest.xml`, or a
`Case.targets` with MSBuild items. Cases for reported bugs start with a comment linking the issue or PR; known failures are
`[Ignore]`d (or `Assert.Inconclusive` for one configuration) with the link to the open issue.
A test takes `[TrimmingConfigurations] TrimmingConfiguration configuration`, which runs it with CoreCLR full trimming, NativeAOT, and
CoreCLR partial trimming (the CoreCLR Release default, which trims only trimmable assemblies and suppresses trimming warnings), or
only in the configurations it lists, and calls `var app = BuildAndRun ("Cases/<Case>.cs", configuration, expectedWarnings: [...])`, which copies the case into its own
directory shielded from the repository's `Directory.Build.*` files, builds it in that configuration, fails on any build
warning whose code is not in `expectedWarnings` (with `TrimmerSingleWarn=false`) or on an expected one that is missing, and then installs
and runs it through the SDK's console instrumentation.

The test then calls `AssertTrimmingExpectations (app)`, which checks `[Kept]`, `[Removed]`, `[KeptMember]` and
`[Kept|Removed][Type|Member]InAssembly` (optionally `By = Tool.FullTrimming|Tool.PartialTrimming|Tool.NativeAot`, or `Tool.Trimmer` for both ILLink modes) against ILLink's `linked/` assemblies (CoreCLR)
or ILC's mstat file (NativeAOT). In partial mode, expectations on assemblies ILLink doesn't trim (the app's own, unless marked
`IsTrimmable`) are replaced by a check that the whole assembly was kept. On NativeAOT, `*TypeInAssembly` also checks generic instantiations such as
``JavaDictionary`2<System.Int32,System.Int64>``. `Cases/Directory.Build.targets` disables JIT inlining for NativeAOT cases, because the mstat omits
inlined methods.

Two tests run at a time (`[assembly: Parallelize (Workers = 2)]`), also on the device: each configuration installs its
own package (`<ApplicationId>` plus its configuration) and receives the console instrumentation's output and exit code. Activity cases
launch the app's launcher activity from the entry point, wait for its result, and remain `[DoNotParallelize]`. Checks requiring the main thread
post to the main looper and await completion. Expectation attributes take strings only, never `typeof`, so they cannot keep anything
themselves. Never root anything in a case unless rooting is the behavior under test.

| Test Area | Filter | Notes |
|-----------|--------|-------|
| **trimming** (all) | (no filter) | Every case on CoreCLR full trimming and NativeAOT |
| **Java peer activation** | `--filter "FullyQualifiedName~JavaPeerActivationTests"` | Reflection-based activation of closed generic Java peers |

```bash
ADB_TARGET='-s emulator-5554' ./dotnet-local.sh test --test-modules bin/TestDebug/TrimmingTests/${TFM}/TrimmingTests.dll
```

---

## Device Integration Tests (full-build — requires local SDK + device)

Assembly: `bin/TestDebug/MSBuildDeviceIntegration/${TFM}/MSBuildDeviceIntegration.dll`
Build: Full-build + device/emulator connected
Device: **Yes** (most tests have `[TestCategory("UsesDevice")]`)

| Test Area | Filter | Notes |
|-----------|--------|-------|
| **device** (all) | (no filter) | All device integration tests |
| **install and run** | `--filter "FullyQualifiedName~InstallAndRunTests"` | App installation and launch |
| **install** | `--filter "FullyQualifiedName~InstallTests"` | Installation-only tests |
| **debugging** | `--filter "FullyQualifiedName~DebuggingTest"` | Debugger attach and breakpoint tests |
| **performance** | `--filter "TestCategory=Performance"` | Startup time, build time measurements |
| **localization** | `--filter "TestCategory=Localization"` | Locale/culture device tests |
| **timezone** | `--filter "TestCategory=TimeZoneInfo"` | Time zone handling on device |
| **wear** | `--filter "TestCategory=WearOS"` | Wear OS device tests |
| **export** | `--filter "FullyQualifiedName~ExportAttributeBuildTest"` | `[Export]` attribute tests |
| **bundletool** | `--filter "FullyQualifiedName~BundleToolTests"` | One combined archive/signing/APK-set check per runtime, sharing a single project build per case |
| **uncaught exceptions** | `--filter "FullyQualifiedName~UncaughtExceptionTests"` | Java exception handling and fatal managed main-thread process termination on CoreCLR and NativeAOT |
| **system app** | `--filter "FullyQualifiedName~SystemApplicationTests"` | System application tests |
| **fast dev** | `--filter "FullyQualifiedName~FastDevTest"` | Fast Deployment install/upload flow |

`DotNetInstallAndRunPreviousSdk` covers CoreCLR Debug/Release and NativeAOT Release.
Set `JAVA_HOME_21_ARM64` or `JAVA_HOME_21_X64` to JDK 21, matching the test host's
architecture. Local workload setup installs the previous Android SDK.

---

## On-Device Runtime Tests (full-build — requires local SDK + device)

`Mono.Android.NET-Tests` (including the Java.Interop fixtures) and `Xamarin.Android.JcwGen-Tests` use MSTest with `MSTest.SourceGeneration` through Microsoft Testing Platform (MTP), like every other test project; the repository `global.json` selects the MTP runner.

Build/install with `-t:Install`, then run `dotnetup dotnet test --no-build --report-trx` from the test project's directory.

Build: Full-build + the test project itself
Device: **Yes**

| Test Area | Project | Notes |
|-----------|---------|-------|
| **runtime** (all) | `tests/Mono.Android-Tests/Mono.Android-Tests/Mono.Android.NET-Tests.csproj` | Core runtime tests |
| **trimmable type map** | Same project | Java-driven activation, direct UCO callbacks, exports, manifest-only rooting, and typemap lookups (`TrimmableTypeMapRuntimeCoverageTests`, `TrimmableTypeMapDirectCallbackTests`, `TrimmableTypeMapExportTests`, `TrimmableTypeMapManifestTests`, `ExportTests`, `ConstructorActivationTests`, `JavaConvertTest`) |
| **networking** | Same project — tests in `Xamarin.Android.Net/` and `System.Net/` | `AndroidMessageHandlerTests`, `AndroidMessageHandlerIntegrationTests` |
| **java interop (on-device)** | Same project — tests in `Java.Interop/` | `JnienvTest`, `JavaListTest` |
| **android app** | Same project — tests in `Android.App/` | `Application`, `Activity` tests |
| **android views** | Same project — tests in `Android.Views/` | Layout inflater, view tests |
| **system.io** | Same project — tests in `System.IO/` | File I/O tests |
| **system.text.json** | Same project — tests in `System.Text.Json/` | JSON serialization tests |
| **system.xml** | Same project — tests in `System.Xml/` | XML processing tests |
| **threading** | Same project — tests in `System.Threading/` | Threading and async tests |
| **drawing** | Same project — tests in `System.Drawing/` | System.Drawing tests |
| **jcwgen (on-device)** | `tests/CodeGen-Binding/Xamarin.Android.JcwGen-Tests/Xamarin.Android.JcwGen-Tests.csproj` | Java callable wrapper generation tests; same MTP command shape |

### On-device test categories

The `Mono.Android.NET-Tests.csproj` dynamically excludes categories based on runtime:
- **CoreCLR runtime**: Excludes `CoreCLRIgnore`, `NTLM`
- **NativeAOT runtime**: Also excludes `NativeAOTIgnore`, `SSL`
- **Both runtimes**: Excludes `JniReferenceLeak` unless it is the only explicitly included category

Other categories: `SSL`, `InetAccess`, `JavaList`, `RuntimeConfig`, `Intune`, `NTLM`

To run a subset, pass `-p:IncludeCategories=<Category>` to **both** install and test; `--filter` is not supported.

Command:
```bash
./dotnet-local.sh build -t:Install -c Debug tests/Mono.Android-Tests/Mono.Android-Tests/Mono.Android.NET-Tests.csproj
(
  cd tests/Mono.Android-Tests/Mono.Android-Tests
  ../../../dotnet-local.sh test Mono.Android.NET-Tests.csproj --no-build -c Debug --report-trx --results-directory ../../../bin/TestDebug/TestResults
)
```

Results are `.trx` files under `bin/TestDebug/TestResults/` and are published as VSTest results in CI. Always pass the same configuration and MSBuild properties to the install and `dotnetup dotnet test --no-build` commands (for example, `-c Release -p:PublishAot=true`).

The Android CI `apk-instrumentation.yaml` template uses this project-local MTP
entry point and the existing Android streaming protocol. Host test assemblies
use `run-mstest-tests.yaml` instead. Native TRX,
`NativeTestNodes.xml`, and arbitrary attachments remain in the app's external
`TestResults` directory; pull that directory separately when validating
attachment contents, since the host does not automatically copy every file.

For `Xamarin.Android.JcwGen-Tests`, use the same pattern from `tests/CodeGen-Binding/Xamarin.Android.JcwGen-Tests/`:
```bash
./dotnet-local.sh build -t:Install -c Debug tests/CodeGen-Binding/Xamarin.Android.JcwGen-Tests/Xamarin.Android.JcwGen-Tests.csproj
(
  cd tests/CodeGen-Binding/Xamarin.Android.JcwGen-Tests
  ../../../dotnet-local.sh test Xamarin.Android.JcwGen-Tests.csproj --no-build -c Debug --report-trx --results-directory ../../../bin/TestDebug/TestResults
)
```

For Release full-trim validation on API 35 arm64, the accepted exact matrices
are Mono CoreCLR 1,043 rows (1,035 passed/eight skipped), Mono actual NativeAOT
980 rows (972 passed/eight skipped), and JCW CoreCLR 47 rows (46 passed/one
skipped). Check identities, category sets, duplicate multiplicity, native
UID/TRX agreement, and installed APK runtime contents, not totals or flags
alone. Generated descriptors retain bounded reflection fallback.
JCW retains its whole-app root: NativeAOT aborts in `JavaAbstractMethodTest` at `ic.NewMethod()` (`RhFailFast`);
do not exclude/weaken that test or claim completed JCW NativeAOT coverage.
These results do not certify other ABIs or the Mono runtime, whose import is
absent from the selected SDK. See [runtime migration details](../../../../Documentation/workflow/UnitTests.md#native-metadata-and-trimming)
for root boundaries and retained historical failures.

## Java.Interop Tests — Mixed Tiers

Tooling tests are standalone (listed in the Standalone Tests table above).
Core JNI interop tests live in `tests/Mono.Android-Tests/Java.Interop-Tests/`
and are compiled by its `Java.Interop-Tests.NET.csproj` default source glob
and run with the on-device `Mono.Android.NET-Tests.csproj` suite. They require
the locally built Android SDK and an Android device/emulator; use the on-device
build/install and test commands above.

Handwritten Android Java peers use `mono.android.IGCUserPeer`; their fixture JAR
compiles against the Android platform and runtime JARs.
`JavaMarshalGCBridgeTests.HandwrittenPeersUseAndroidGCReferenceContract` checks
peer recognition and reference addition/clearing for those fixtures.

CoreCLR and NativeAOT share the `Android.Runtime.JavaProxyThrowable` exception path.
`ExceptionTest` covers original managed exception identity, Java causes, direct JNI
throws, stack traces, and typed throwable/proxy array lookups; `ExportTests` covers
exceptions through generated callbacks. `TransferredReferenceTests` checks that
runtime exception lookup consumes transferred references exactly once when message,
cause, or stack-trace extraction fails, while borrowed references remain valid.

| Test Area | Assembly / Project | Notes |
|-----------|--------------------|-------|
| **generator** | `tests/generator-Tests/` | Binding generator tests |
| **Java peer naming** | `tests/Java.Interop.Tools.JavaCallableWrappers-Tests/` | CRC64 hashing, identifier validation, native type naming, and assembly resolution; current scanning and JCW generation are covered by the trimmable type map suites |
| **java type system** | `tests/Java.Interop.Tools.JavaTypeSystem-Tests/` | Java type system tooling |
| **java source** | `tests/Java.Interop.Tools.JavaSource-Tests/` | Java source generation |
| **maven** | `tests/Java.Interop.Tools.Maven-Tests/` | Maven integration |
| **bytecode** | `tests/Xamarin.Android.Tools.Bytecode-Tests/` | Bytecode analysis |
| **api xml adjuster** | `tests/Xamarin.Android.Tools.ApiXmlAdjuster-Tests/` | API XML adjustment |
| **source writer** | `tests/Xamarin.SourceWriter-Tests/` | Source code generation |

Run these tests with `dotnet test` from each test project directory listed above.

---

## Trimmable Type Map Coverage

The trimmable typemap is exercised by the on-device runtime tests above,
`TrimmableTypeMapBuildTests` (host-side build integration), and
`GenerateTrimmableTypeMapTests`, `GeneratedJniDebuggerBoundaryTests`, `TrimmableTypeMapIncrementalTests`,
`TrimmableTypeMapManifestAliasTests`, `TrimmableTypeMapRidCallbackTests`, and
`ExtractTypeMapKeysFromNativeAotObjectTests` (standalone build-task tests).
The host tests cover incremental typemap invalidation, activity-alias rewriting,
cross-RID callback metadata mismatches, and NativeAOT object extraction failures
that cannot be exercised by a successful device run.
The object-extraction tests use synthetic metadata, so they need no NDK tools.
The direct callback fixture has its own assembly (`TrimmableTypeMapCallbacks`)
because the UCO format marker is assembly-wide. The manifest-only Activity
lives in the library assembly, which is not rooted wholesale by the test app.

`GeneratedJniDebuggerBoundaryTests` checks the emitted debugger attribute and
inline exception regions for constructor and export/direct-dispatch UCOs.
On device, `-p:IncludeCategories=GeneratedJniDebuggerBoundary` selects constructor
activation and export coverage, including throwing calls, subsequent successful
calls, and handled-exception ABI defaults with exactly-once application-event
delivery on both CoreCLR and NativeAOT.
Ordinary device runs are no-debugger transport tests, not proof of an attached
debugger's user-unhandled stop, Continue, or Java evaluation behavior.
For attached CoreCLR acceptance, build with `Optimize=false` and use
`JavaSideThrowingConstructorPropagatesException` and
`Export_Method_Throws_PrimitiveReturn_SurfacesAsManagedException`: their catches
remain in user code so JNI's managed rethrow does not add another user-unhandled
stop inside an external assertion helper such as `Assert.Throws`. Each should stop once at the original
throw, then pass after Continue. The handled-policy tests above should not stop.
Java evaluation while stopped must be checked separately.

To run the on-device typemap tests:

```bash
./dotnet-local.sh build -t:Install -c Release tests/Mono.Android-Tests/Mono.Android-Tests/Mono.Android.NET-Tests.csproj
(
  cd tests/Mono.Android-Tests/Mono.Android-Tests
  ../../../dotnet-local.sh test Mono.Android.NET-Tests.csproj --no-build -c Release --report-trx --results-directory ../../../bin/TestRelease/TestResults
)
```

---

## Other Tests

| Test Area | Tier | Assembly / Project | Notes |
|-----------|------|--------------------|-------|
| **aidl** | **Standalone** | `tests/Xamarin.Android.Tools.Aidl-Tests/` | AIDL compiler tests — `dotnet test` on `.csproj` |
| **api compatibility** | N/A | `tests/api-compatibility/` | Not a test runner — reference data for API surface checks |
| **android sdk tools** | **Standalone** | `tests/Xamarin.Android.Tools.AndroidSdk-Tests/` | Android SDK helper tooling tests — `dotnet test` on `.csproj` |
