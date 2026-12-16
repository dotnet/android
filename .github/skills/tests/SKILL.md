---
name: tests
description: >-
  Runs, discovers, or recommends dotnet/android tests. Handles standalone tests
  (dotnetup dotnet test), full-build tests (local Android workload required), and on-device
  MTP tests. Maps source files to relevant test suites. Trigger on test
  execution requests, questions about available tests, or "which tests should I
  run for this change?"
---

# Tests

Consult `references/test-catalog.md` for the full mapping of test areas → assemblies, filters, and commands.

## Test categories

- **Standalone** — `dotnetup dotnet test --project <project>.csproj` (`global.json` selects MTP; the positional form fails). Only the pinned shared SDK is needed, not a local Android build.
- **Full-build** — requires worktree-local Android packs and manifests. Use `./dotnet-local.sh` (macOS/Linux) or `dotnet-local.cmd` (Windows) with the shared SDK.

Install the pinned SDK with `dotnetup sdk install` from the repository root.
For full-build tests, build `Microsoft.Android.slnx` with `dotnetup dotnet build`
first; rebuild after source changes. The wrappers report missing local workloads.
They default to Debug; export `CONFIGURATION=Release` for Release workloads and
also pass `-c Release` to build/test commands. The wrappers keep the repository
root's SDK pin while preserving the caller's `global.json` test-runner settings.
Forward SDK help with `dotnetup dotnet -- test --help`.

Validate locally before pushing: build missing prerequisites, run focused tests,
then expand coverage as needed. Do not skip required builds/device tests because
of presumed duration or use CI as a substitute. Report exact commands and outcomes,
including concrete blockers and remaining unvalidated coverage.

Validation and test-adding rules are in `.github/copilot-instructions.md` (Testing).

## Workflow

Classify the user's request:

**A) Run tests** — identify the test area/name, look up the command in `references/test-catalog.md`, build if needed, execute.

**B) Discover tests** — load `references/test-catalog.md` and summarize. Don't run anything.

**C) Recommend tests for a change** — identify changed files (from user description, `git diff`, or class name search), then map to tests using the source-to-test table below and `grep` for additional coverage.

### Source-to-test mapping

| Source path | Relevant tests |
|---|---|
| `src/Mono.Android/Xamarin.Android.Net/` | On-device: networking tests in `Mono.Android.NET-Tests.csproj`. Host: `CheckClientHandlerTypeTests`, `LinkerTests` |
| `src/Mono.Android/Android.*/**` | On-device: corresponding namespace tests in `Mono.Android.NET-Tests.csproj` |
| `src/Xamarin.Android.Build.Tasks/Tasks/` | Host: task tests in `Xamarin.Android.Build.Tests.dll` (filter by task name) |
| `src/Microsoft.Android.Build.Tasks/Tasks/` | Standalone: `Microsoft.Android.Build.Tasks.Tests.csproj` (except `BannedPInvokeTests`, which needs the built SDK) |
| `src/Xamarin.Android.Build.Tasks/Utilities/` | Host: `Xamarin.Android.Build.Tests.dll` — grep for test classes referencing the utility |
| `src/Xamarin.Android.Build.Tasks/**/*.targets` | Host: `Xamarin.Android.Build.Tests.dll`. Device: `MSBuildDeviceIntegration.dll` |
| `src/Microsoft.Android.Sdk.TrimmableTypeMap/` | On-device: `Mono.Android.NET-Tests.csproj`, `TrimmingTests.dll`. Host: `GenerateTrimmableTypeMapTests`, `TrimmableTypeMapIncrementalTests`, `TrimmableTypeMapManifestAliasTests`, `TrimmableTypeMapRidCallbackTests`, `ExtractTypeMapKeysFromNativeAotObjectTests`, `TrimmableTypeMapBuildTests` |
| `src/Java.Interop/` | On-device: core JNI tests in `tests/Mono.Android-Tests/Java.Interop-Tests/`, run with `Mono.Android.NET-Tests.csproj` |
| `src/Java.Interop.Tools.*/`, `src/generator/`, `src/class-parse/` | Standalone tooling tests under `tests/` |
| `src/native/` | On-device runtime tests in `Mono.Android.NET-Tests.csproj` |
| New or changed `DllImport`/`LibraryImport` in a shipped assembly | `BannedPInvokeTests` in `Microsoft.Android.Build.Tasks.Tests.csproj`; needs the built SDK |

Present results as: **Must run** → **Should run** → **Consider running**, with exact commands.

### Smallest sufficient validation

Escalate only when the change or focused results require it.

| Change touches | Minimum validation |
|---|---|
| Docs, comments, and Markdown instructions/skills under `.github/` (not workflows, local actions, or scripts) | None |
| `.github/workflows/` (workflows and local actions) or scripts | Run the affected workflow step or script command locally |
| Standalone libraries (`Microsoft.Android.Build.BaseTasks`, `Xamarin.Android.Tools.AndroidSdk`, `Microsoft.Android.Build.Tasks`, Java.Interop tooling, `generator`, `class-parse`) | `dotnet build` + standalone tests |
| `src/Xamarin.Android.Build.Tasks` | Focused `Xamarin.Android.Build.Tests.dll` filters on the local SDK; `MSBuildDeviceIntegration.dll` only if install/deploy/run changes |
| `src/Mono.Android`, core `src/Java.Interop`, `src/native`, typemaps, hosting | `Mono.Android.NET-Tests` on device for each affected runtime |
| Code reached by reflection or other trimming/AOT-sensitive paths | Add or run a `TrimmingTests.dll` case (CoreCLR full trimming and NativeAOT) |
| `Microsoft.Android.slnx`, `before.Microsoft.Android.sln.targets`, `after.Microsoft.Android.sln.targets`, `build-tools/`, `eng/`, CI YAML | Run the affected entry point or pipeline command locally |

## Running tests

The `${TFM}` placeholder = `DotNetStableTargetFramework` from `Directory.Build.props` (currently `net11.0`).

### Standalone
```bash
dotnetup dotnet test --project <project>.csproj -v minimal
dotnetup dotnet test --project <project>.csproj -v minimal --filter "Name~TestName"
```
In a worktree with no commits on its branch, SourceLink fails with `Repository has no commit`; add `-p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false` locally. Omit `--no-restore` from test commands in new worktrees and scratch projects (NETSDK1004).

### Host-side MSBuild tests (full-build)
```bash
./dotnet-local.sh test --test-modules bin/TestDebug/${TFM}/Xamarin.Android.Build.Tests.dll
./dotnet-local.sh test --test-modules bin/TestDebug/${TFM}/Xamarin.Android.Build.Tests.dll --filter "Name~BuildBasicApplication"
./dotnet-local.sh test --test-modules bin/TestDebug/${TFM}/Xamarin.Android.Build.Tests.dll --filter "FullyQualifiedName~NativeAotBuildTests"
```

### Device integration tests (full-build + device)
```bash
./dotnet-local.sh test --test-modules bin/TestDebug/MSBuildDeviceIntegration/${TFM}/MSBuildDeviceIntegration.dll
./dotnet-local.sh test --test-modules bin/TestDebug/MSBuildDeviceIntegration/${TFM}/MSBuildDeviceIntegration.dll --filter "Name~InstallAndRunTests"
# With more than one device attached:
ADB_TARGET='-s emulator-5554' ./dotnet-local.sh test --test-modules bin/TestDebug/MSBuildDeviceIntegration/${TFM}/MSBuildDeviceIntegration.dll --filter "Name~InstallAndRunTests"
```

CI runs these assemblies with Microsoft Testing Platform. `build-tools/automation/yaml-templates/run-mstest-tests.yaml` splits them across jobs: it lists the tests with `--list-tests json`, takes every N-th test UID for its slice, and runs them with `--filter-uid`. To run a single slice locally the same way:
```bash
./dotnet-local.sh bin/TestDebug/${TFM}/Xamarin.Android.Build.Tests.dll --list-tests json --filter "FullyQualifiedName~BuildTest2"
./dotnet-local.sh bin/TestDebug/${TFM}/Xamarin.Android.Build.Tests.dll --filter-uid <uid> [<uid> ...]
```

### On-device runtime tests (native MSTest/MTP, full-build + device)

Build and install the APK first, then run `dotnet-local test` from the test project directory so the project-local `global.json` enables Microsoft Testing Platform:
```bash
./dotnet-local.sh build -t:Install -c Debug tests/Mono.Android-Tests/Mono.Android-Tests/Mono.Android.NET-Tests.csproj
(
  cd tests/Mono.Android-Tests/Mono.Android-Tests
  ../../../dotnet-local.sh test --project Mono.Android.NET-Tests.csproj --no-build -c Debug --report-trx --results-directory ../../../bin/TestDebug/TestResults
)
```
Results are `.trx` files under `bin/TestDebug/TestResults/`. Repeat any `-c` and `-p:` arguments on both the build/install and `dotnet-local test --no-build` commands. With several devices attached, add `-p:Device=<serial>` to both.

### Java.Interop tests
Tooling tests are standalone (`dotnetup dotnet test --project <project>.csproj`). Core JNI interop tests
live in `tests/Mono.Android-Tests/Java.Interop-Tests/` and run on Android as part
of `Mono.Android.NET-Tests.csproj`, using the on-device commands above.

To build the generator tooling and its tests using the main solution's filter:
```bash
dotnetup dotnet build src/generator/generator.slnf -c Debug
```
