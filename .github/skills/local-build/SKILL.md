---
name: local-build
description: >-
  Builds the local dotnet/android SDK and fixes local build problems. Use
  before full-build or device tests, when `bin/<Configuration>/workload` is
  missing or stale, when `dotnetup dotnet` or `dotnet-local.sh` builds fail, stall, or run
  out of disk, and when several sessions build on one host.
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
| `src/Xamarin.Android.Build.Tasks/` (tasks, `.targets`) | `./dotnet-local.sh build src/Xamarin.Android.Build.Tasks/Xamarin.Android.Build.Tasks.csproj -c <cfg>`, where `<cfg>` matches the SDK and tests (it defaults to Debug and outputs into that configuration's local SDK) |
| Standalone libraries (`Microsoft.Android.Build.BaseTasks`, `Xamarin.Android.Tools.AndroidSdk`, `Microsoft.Android.Build.Tasks`, Java.Interop tooling, `generator`) | `dotnetup dotnet build` / `dotnetup dotnet test` the project; no local Android build needed |
| `src/Mono.Android/` | `./dotnet-local.sh build src/Mono.Android/Mono.Android.csproj -c <cfg>`; local builds skip analyzers. Use `-p:RunAnalyzersDuringBuild=true` before pushing changes to run the analyzers, including PublicAPI, trimming/AOT, and .NET code quality checks. CI runs analyzers. |
| Bindings, native runtime, packaging, or unsure | `dotnetup dotnet build Microsoft.Android.slnx -c <cfg>` (incremental; configuration defaults to Debug) |

## Known issues

| Symptom | Fix |
|---|---|
| No output for 10+ minutes, idle MSBuild nodes | Stop only your build, then run `DOTNET_CLI_USE_MSBUILD_SERVER=0 MSBUILDDISABLENODEREUSE=1 dotnetup dotnet build Microsoft.Android.slnx -c <cfg> -nr:false -m:1 -p:UseSharedCompilation=false` |
| SourceLink `Repository has no commit` in a fresh worktree | Commit on the branch, or for local-only checks pass `-p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false`. Don't change this in source. |
| Suspected stale outputs | Inspect binlogs and resolved SDK paths first; clean only affected, owned outputs when stale state is established. |
| `No space left on device` | Inspect disk usage and clean only regenerable outputs you own; don't delete other worktrees or shared toolchains/caches. |

## Parallel sessions on one host

- Prefer per-project rebuilds or an existing SDK; build the full SDK only when the change requires it (see `tests`). Run at most two at once, capping others with `-m:4`.
- Start a build once and wait on its process or log; don't poll `df`/`ps` in sleep loops or broadcast disk/admission rules to other sessions.
- Never kill processes you didn't start. Before parallel provisioning or `Clean`/`Rebuild`, verify resolved SDK/JDK/NDK, archive-cache, and `XAPackagesDir` paths; a private `HOME` alone doesn't isolate them. Use owned paths or coordinate one provisioner. `java-runtime` Clean can delete a shared JDK.
- Before fanning out, check that no existing PR, branch, or session already covers the work.
