---
name: local-build
description: >-
  Builds the local dotnet/android SDK and fixes local build problems. Use
  before full-build or device tests, when `bin/<Configuration>/workload` is
  missing or stale, when `dotnetup dotnet` or `dotnet-local.sh` builds fail, stall, or run
  out of disk, when tests may use stale tasks or `Mono.Android.dll`, and when
  several sessions build on one host.
---

# Local SDK build

## Build

```bash
dotnetup sdk install
dotnetup dotnet build Microsoft.Android.slnx -c Debug -bl:bin/BuildDebug/local-build.binlog
```

Use the same commands on Windows.

- The solution build prepares prerequisites, initializes `external/android-api-docs`, builds extra API levels, and configures the local workload.
- `.gitmodules` makes new API documentation clones shallow, including in CI. Prepare also sets the depth when fetching a pinned commit that is not the remote branch tip.
- Pass extra MSBuild flags directly to `dotnetup dotnet build`.
- On failure, read the captured `bin/Build<cfg>/local-build.binlog` (see "Analysis commands" in `.github/skills/ci-status/references/binlog-analysis.md`) rather than re-running verbosely.
- `dotnet-local.sh` defaults to Debug workloads; set `CONFIGURATION=Release` for Release workloads and also pass `-c Release` to build/test commands. On Windows, set the environment variable and use `dotnet-local.cmd`.
- An installed shared SDK does not mean the repository's Android packs or test assemblies have been built.
- If preparation stops because `adb` from the shared platform-tools is in use, ask the user before you stop ADB; other sessions use it.

## Rebuild only what changed

| Change in | Command |
|---|---|
| `src/Xamarin.Android.Build.Tasks/` (tasks, `.targets`) | `./dotnet-local.sh build src/Xamarin.Android.Build.Tasks/Xamarin.Android.Build.Tasks.csproj -c <cfg>`, where `<cfg>` matches the SDK and tests (it defaults to Debug and outputs into that configuration's local SDK), then repack (see "Refresh the packages that tests use") |
| Standalone libraries (`Microsoft.Android.Build.BaseTasks`, `Xamarin.Android.Tools.AndroidSdk`, `Microsoft.Android.Build.Tasks`, Java.Interop tooling, `generator`) | `dotnetup dotnet build` / `dotnetup dotnet test` the project. For `Microsoft.Android.Build.Tasks` changes used by full-build tests, also repack (see "Refresh the packages that tests use"). |
| `src/Mono.Android/` | `./dotnet-local.sh build src/Mono.Android/Mono.Android.csproj -c <cfg>`; local builds skip analyzers. Use `-p:RunAnalyzersDuringBuild=true` before pushing changes to run the analyzers, including PublicAPI, trimming/AOT, and .NET code quality checks. CI runs analyzers. Then repack (see "Refresh the packages that tests use"). |
| Bindings, native runtime, packaging, or unsure | `dotnetup dotnet build Microsoft.Android.slnx -c <cfg>` (incremental; configuration defaults to Debug) |

## Refresh the packages that tests use

Projects that target the current .NET version (`net12.0-android` on `main`) and the full-build tests get the MSBuild tasks, `.targets`, and `Mono.Android.dll` from the `Microsoft.Android*` packages. A source build writes these packages to `bin/<cfg>/lib/library-packs/`; after `ExtractWorkloadPacks`, they are under `bin/<cfg>/workload/library-packs/`. The `dotnet-local` wrappers select `workload` when its `sdk-manifests` directory exists, and otherwise select `lib`. They use `bin/<cfg>/nuget-packages/` for extracted packages. Local packages always have the same version, so NuGet can reuse an extracted copy from an old build.

The solution build repacks them when a packaged file, or a file used to pack them, changed. After a per-project rebuild, repack with the command that CI uses:

```bash
dotnetup dotnet build build-tools/create-packs/Microsoft.Android.Sdk.proj -t:ConfigureLocalWorkload -c <cfg>
```

When it repacks, it also clears the extracted local workload packs from `bin/<cfg>/nuget-packages/`. To force a repack, delete the packages in `bin/<cfg>/lib/library-packs/`.

Before you trust test results, check each changed output against its package and its extracted copy:

| Build output | Package in `lib/library-packs/` (or `workload/library-packs/` after `ExtractWorkloadPacks`) | Extracted copy in `bin/<cfg>/nuget-packages/` |
|---|---|---|
| `bin/<cfg>/lib/packs/Microsoft.Android.Sdk.<OS>/<ver>/tools/Xamarin.Android.Build.Tasks.dll` | `microsoft.android.<tfm>.<ver>.nupkg` | `microsoft.android.<tfm>/<ver>/tools/Xamarin.Android.Build.Tasks.dll` |
| `bin/<cfg>/lib/packs/Microsoft.Android.Sdk.<OS>/<ver>/tools/net/Microsoft.Android.Build.Tasks.dll` | `microsoft.android.<tfm>.<ver>.nupkg` | `microsoft.android.<tfm>/<ver>/tools/net/Microsoft.Android.Build.Tasks.dll` |
| `bin/<cfg>/lib/xamarin.android/xbuild-frameworks/Microsoft.Android/<api>/Mono.Android.dll` | `microsoft.android.<tfm>.ref.<api>.<ver>.nupkg` | `microsoft.android.<tfm>.ref.<api>/<ver>/runtimes/android/lib/<tfm>-android<api>/Mono.Android.dll` |

- The `.nupkg` must be newer than each changed build output. If it is older, repack.
- After restore recreates the extracted package, its copy must be byte-identical to the build output (`cmp`, or `Get-FileHash` on Windows). Its timestamp shows only when NuGet extracted it. If it is different, repack with the NuGet cache that the tests use.
- For `.targets`, `.props`, or other packaged-file changes, compare the changed source file with its copy in the `.nupkg` and, after restore extracts it again, in the NuGet cache. The package can include files under `tools/`, `Sdk/`, `targets/`, and `buildTransitive/`.
- If source files are compiled into both task projects, rebuild both before repacking.

## Known issues

| Symptom | Fix |
|---|---|
| No output for 10+ minutes, idle MSBuild nodes | Stop only your build, then run `DOTNET_CLI_USE_MSBUILD_SERVER=0 MSBUILDDISABLENODEREUSE=1 dotnetup dotnet build Microsoft.Android.slnx -c <cfg> -nr:false -m:1 -p:UseSharedCompilation=false` |
| SourceLink `Repository has no commit` in a fresh worktree | Commit on the branch, or for local-only checks pass `-p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false`. Don't change this in source. |
| `NETSDK1139: The target platform identifier android was not recognized` right after an SDK build | Use `dotnet-local` (which disables the MSBuild server) so a cached pre-workload state doesn't affect the build. Don't route the build through a test instead. |
| Suspected stale outputs | Inspect binlogs and resolved SDK paths first; clean only affected, owned outputs when stale state is established. |
| `No space left on device` | Inspect disk usage and clean only regenerable outputs you own; don't delete other worktrees or shared toolchains/caches. |

## Parallel sessions on one host

- Prefer per-project rebuilds or an existing SDK; build the full SDK only when the change requires it (see `tests`). Run at most two at once, capping others with `-m:4`. To count full SDK builds on the host, run `ps -eo pid,args | grep '[M]icrosoft.Android.slnx'` (Windows: `Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" | ? CommandLine -match 'Microsoft\.Android\.slnx'`).
- Start a build once and wait on its process or log; don't poll `df`/`ps` in sleep loops or broadcast disk/admission rules to other sessions.
- Use the `dotnet-local` wrappers for local workload tests: they isolate extracted workload packages by worktree and configuration. Do not repack while another process is restoring or testing against the same worktree and configuration.
- If restore fails because a file in the shared NuGet cache is locked, or a package folder has no `.nupkg.metadata` file, another process is extracting or using it. Don't delete it or stop that process; use a worktree-local `NUGET_PACKAGES`.
- Never kill processes you didn't start. Do not provision one toolchain path from two builds at the same time, even when pins match: when an extraction stamp is missing, `_ExtractAndroidSdkPackage` (`src/androidsdk/androidsdk.targets`) deletes the package's destination and `.staging` directories, so an ordinary Build can delete another build's in-progress extraction. Before provisioning, verify the resolved SDK/JDK/NDK, archive-cache, and `XAPackagesDir` paths; a private `HOME` alone doesn't isolate them. Then use separate owned paths, or let one session provision at a time. Share `~/android-toolchain` only after provisioning finishes and only when pins match. Never `Clean`/`Rebuild` shared toolchain paths (`java-runtime` Clean can delete a shared JDK).
- Before fanning out, check that no existing PR, branch, or session already covers the work.
