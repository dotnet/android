---
name: update-androidsdk-packages
description: >-
  Update stable Android SDK package pins (versions, revisions, URLs, SHA-256 hashes) in
  src/androidsdk/androidsdk.targets, src/androidsdk/AndroidPlatformPackages.props, and Configuration.props for androidsdk.csproj. Use for
  requests to update/refresh Android SDK packages, tools, or archive hashes. Never for the
  Android NDK (out of scope) or unrelated NuGet/MSBuild SDK versions.
---

# Update Android SDK packages

`src/androidsdk/androidsdk.csproj` installs the Android SDK by downloading a fixed catalog of
Google-published zips and verifying each one's SHA-256 against a hardcoded hash. Its pins
are declared in three files:

- **`Configuration.props`** — version numbers, `PkgRevision`s, and every `XA*Hash*`/`CommandLineTools*` property.
- **`src/androidsdk/androidsdk.targets`** — the `_AndroidSdkPackage` item list (one item per zip a host downloads).
- **`src/androidsdk/AndroidPlatformPackages.props`** — the `_PlatformPackage` catalog (one item per Android platform API already shipped).

Google republishes tool revisions on their own cadence; this skill brings the package pins back in
sync with Google's *current stable* releases with a minimal, reviewable diff — matching the shape of PR #12371, which did exactly this (build-tools/platform-tools/cmdline-tools/cmake/emulator/sources/platform revisions all bumped, hashes recomputed, and per-arch macOS cmdline-tools support added when Apple Silicon archives showed up).

## Eight hard rules — read these before touching anything

**1. Never touch the Android NDK.** `_XAAndroidNdkRelease`, `_XAAndroidNdkPkgRevision`, and every
`XAAndroidNdkHash*` property in `Configuration.props`, plus the `android-ndk-r$(_XAAndroidNdkRelease)-*`
package entry in `androidsdk.targets`, are intentionally out of scope for this skill. The NDK has
its own release cadence and compatibility constraints that this workflow doesn't manage — leave
every NDK-related line exactly as you found it, even if Google has published a newer NDK.

**2. Never add a new Android platform API level to `_PlatformPackage` — but ALWAYS report when one exists.**
This item group in `AndroidPlatformPackages.props` is the list of Android platform SDKs this repo ships
against; adding an entry is a deliberate, separate decision (usually tied to a new Android OS
release and API surface changes elsewhere in the repo), not something to do as a side effect of a
routine package refresh. If Google has published a newer *revision* of a platform API level that's
already in the catalog (e.g. `platform-37.0_r01` → `platform-37.0_r02`), update that existing
entry's `Include`, `Hash`, and any `IsLatestStable` in place. Only the base package for that API
level counts; never switch an entry to a `platforms;android-<N>-ext<M>` extension package (see
workflow step 4). But if Google has published an entirely new API level not yet in the catalog
(e.g. the catalog tops out at `37.0` but the manifest also lists a stable `37.1`), do not add it —
that decision is out of scope here (for a new preview level, see the `bind-android-api` skill). **Every time this happens, you must still surface it**: always
check the manifest for any stable platform level newer than the highest one already in
`_PlatformPackage` (not just when the user happens to ask), and call it out explicitly in your
final summary (step 6 below) — even if the user didn't ask about platform levels at all and even if
nothing else in the catalog needed updating this run. Silence here is a bug: the whole point of this
rule is that a human decides whether/when to onboard a new API level, and they can't decide on
something they were never told about.

**3. Preserve the sources package for every shipped stable platform.** Source archives are additive,
not a single "latest" package: `sources;android-37.0` and `sources;android-37.1` install into distinct
SDK directories and both are needed when both platform levels are marked `IsLatestStable`. Never
replace or remove an existing `source-NN.N_rMM.zip` entry when a new stable platform source appears.
Keep one `_AndroidSdkPackage` entry and one version-specific hash property per stable platform level,
and preserve the full API level in `Destination` (`sources\android-37.0` uses the historical
`sources\android-37` directory; `sources\android-37.1` uses `sources\android-37.1`).

**4. Stable means Google's stable channel.** Never select a package from a beta, dev, canary,
or preview channel merely because its revision sorts higher. In manifests that publish channel
metadata (`repository2-3.xml`, `addon2-3.xml`, `sys-img2-3.xml`), require `channel-0` (`stable`)
and skip individual non-qualifying entries — both non-zero channels (`channel-1` beta, `channel-2`
dev, `channel-3` canary) and `channel-0` entries with pre-release markers (`<revision><preview>`,
preview license, `<codename>`, or `alpha`/`beta`/`canary`/`dev`/`preview`/`rc` in the path,
version, or display name) — then select the newest clean `channel-0` release in that family.
Non-stable entries are normal upstream releases, not run blockers. Only if a family's newest
otherwise-qualifying `channel-0` candidate still has contradictory metadata, keep that family's
current pin, note it in your summary, and continue updating all other qualifying package families.

**5. Shipped SDK tools are coordinated product dependencies.** Do not update only the bootstrap
pins for `cmdline-tools`, `build-tools`, `platform-tools`, or `emulator`. Each bump must also:
- Update the matching shipped property in
  `src/Xamarin.Installer.Build.Tasks/Xamarin.Installer.Common.props`
  (`AndroidCommandLineToolsVersion`, `AndroidSdkBuildToolsVersion`,
  `AndroidSdkPlatformToolsVersion`; leave `AndroidSdkEmulatorVersion` blank).
- **Add** a new entry to `tools/workload-dependencies/AndroidManifestFeed_d18.0.xml` (`<cmdline-tools>`,
  `<build-tool>`, `<platform-tools>`, or `<emulator>`) including every published host/architecture
  archive, without removing older entries (for `cmdline-tools`, also update the previous latest
  entry's `filesystem-path`/`description` to its versioned form).

If the automated workflow is not authorized to change every required file, stop and report the
coordinated update instead of opening a partial PR.

**6. Never execute an unverified downloader to accept licenses.** License acceptance must not run
the `android` bootstrapper, `sdkmanager`, or any payload fetched at execution time. Preserve all
existing valid fingerprints, add the pinned expected fingerprint under a cross-process lock, write
atomically, validate every line as a 40-character SHA-1 fingerprint, and create the acceptance
marker only after validation succeeds.

**7. Extraction outputs identify the exact archive.** Packages for different hosts or architectures
may share a destination. Their incremental output stamp must include both archive identity and
expected SHA-256; `source.properties` alone is not a safe extraction sentinel.

**8. A new platform revision needs an API diff, not only a new hash.** A new revision can remove
public API (`platform-37.2_r01` → `r02` removed 88 types; see #13661). For each new revision of an
existing `_PlatformPackage` entry, run `scripts/diff_platform_api.cs` (step 4) and put its full
output in the PR description. If it reports **Binding follow-up required**, still open the PR, but
start the PR description with:

```markdown
> [!CAUTION]
> Do not merge: this platform revision removes or changes public API. Update `src/Mono.Android/Profiles/api-<level>.xml` first (see `Documentation/workflow/HowToAddNewApiLevel.md`).
```

If the script fails, stop and report the failure.

## Workflow

### 1. Read the current catalog

Read `Configuration.props` (the `XA*`/`CommandLineTools*`/`Emulator*` properties, roughly lines
100-190), `src/androidsdk/androidsdk.targets` (the `_AndroidSdkPackage` item list), and
`src/androidsdk/AndroidPlatformPackages.props` (the `_PlatformPackage` catalog) so you know exactly which package
families and API levels already exist. You are only ever refreshing what's already there.

### 2. Look up what Google currently publishes

Google's main SDK manifest is `https://dl.google.com/android/repository/repository2-3.xml`
(historically referenced via `dl-ssl.google.com` — same content, prefer `dl.google.com`).
It does not list every package in the catalog. Query Android Support Repository in
`https://dl.google.com/android/repository/addon2-3.xml`, documentation in the legacy
`https://dl.google.com/android/repository/repository-12.xml`, and system images in
`https://dl.google.com/android/repository/sys-img/android/sys-img2-3.xml`.
Use the bundled helper with the correct manifest for each family:

```bash
dotnetup dotnet run .github/skills/update-androidsdk-packages/scripts/fetch_repo_package.cs -- --path build-tools
dotnetup dotnet run .github/skills/update-androidsdk-packages/scripts/fetch_repo_package.cs -- --path "platforms;android-37" --archives
dotnetup dotnet run .github/skills/update-androidsdk-packages/scripts/fetch_repo_package.cs -- --path emulator --archives
dotnetup dotnet run .github/skills/update-androidsdk-packages/scripts/fetch_repo_package.cs -- --path "extras;android;m2repository" --archives --manifest https://dl.google.com/android/repository/addon2-3.xml
dotnetup dotnet run .github/skills/update-androidsdk-packages/scripts/fetch_repo_package.cs -- --path docs --archives --manifest https://dl.google.com/android/repository/repository-12.xml
dotnetup dotnet run .github/skills/update-androidsdk-packages/scripts/fetch_repo_package.cs -- --path "system-images;android-29;default;" --archives --manifest https://dl.google.com/android/repository/sys-img/android/sys-img2-3.xml
```

(These are C# file-based apps, matching the `ci_failures.cs` convention used by the `ci-status` skill — first run restores/builds, so allow a few extra seconds.)

Use dotnetup to select the shared SDK pinned in `global.json`; installing that SDK does not change which installation bare `dotnet` uses.

Run helper queries sequentially. Concurrent runs of the same file-based app can contend for
its build output.

The helper reads legacy `<doc>` entries as path `docs`, including their scalar revision and
archive metadata. That manifest has no channel metadata: compare the listed revision and
archive with the existing docs pin, and keep it unchanged when they match. Do not infer a
new stable release from an absent channel. A no-match result remains an error; check the
family's manifest mapping rather than skipping the package or treating the scan as complete.

The script sorts matches by revision (newest first) and prints each package's channel (with the
manifest's channel name, when present). For every package family in a manifest that publishes
channel metadata, require `channel-0` (`stable`), skip entries on non-zero channels (`channel-1`
beta, `channel-2` dev, `channel-3` canary) and any pre-release-labeled entries (`alpha`, `beta`,
`canary`, `dev`, `preview`, `rc`, `<codename>`, or preview license), and use the newest clean
`channel-0` revision instead. If a single package family's newest otherwise-qualifying `channel-0`
candidate has contradictory metadata, keep its current pin, note it in the summary, and continue
processing the remaining package families.

Reference `references/package-catalog.md` for the mapping between each package catalog entry,
its manifest `path`, and its `Configuration.props` properties — it documents the current package
families (build-tools, platform-tools, cmdline-tools, cmake, emulator, the API 29 system image,
m2repository, docs, sources, platforms) so you don't have to re-derive the mapping from scratch
each time.

### 3. Get authoritative SHA-256 hashes

Google's manifests only publish SHA-1 checksums, but `Configuration.props` pins SHA-256 (MSBuild's
`GetFileHash` task requires SHA-256+, see the comment atop `androidsdk.targets`). **Never invent or
guess a SHA-256** — either:

- Find it already published somewhere authoritative Google links to alongside the release (rare
  for these particular archives), or
- Compute it yourself by downloading the exact archive URL and hashing it:

```bash
dotnetup dotnet run .github/skills/update-androidsdk-packages/scripts/sha256_of_url.cs -- https://dl.google.com/android/repository/build-tools_r37.0.0_linux.zip --sha1 <manifest-sha1> --size <manifest-size>
```

This script downloads into a scratch temp file (not `$(AndroidToolchainCacheDirectory)`,
which defaults to `$HOME/android-archives` and is the repo's real download cache) and deletes the
file once hashed. It validates the downloaded bytes against the manifest's SHA-1 and size before
printing the SHA-256, so it never trusts a successful HTTP response for the wrong archive.
Do this for every host archive you're updating — Windows, Linux, macOS, and macOS arm64 when Google
publishes a separate Apple Silicon archive (as it started doing for command-line tools; check
whether the manifest/download page now lists a `mac_arm64` alongside `mac_x86_64` before assuming
one shared macOS zip still covers both).

### 4. Update per-host and per-arch hashes and versions

- Bump the shared version/revision property once (e.g. `XABuildToolsVersion`, `XAPlatformToolsVersion`,
  `CommandLineToolsFolder`/`CommandLineToolsVersion`, `AndroidCmakeVersion`, `EmulatorVersion` +
  `EmulatorPkgRevision`).
- Update every `*HashMacOS`/`*HashLinux`/`*HashWindows` (and `*HashMacOSArm64`/`*HashMacOSx64` where
  they exist) for that package family with the freshly computed SHA-256.
- If Google has started publishing an architecture-specific macOS archive for a package that
  previously had one shared macOS zip (as happened for command-line tools in PR #12371), add the
  arm64 variant the same way that PR did: a second `_AndroidSdkPackage` item gated on
  `'$(_IsArm64Apple)' == 'true'` alongside the existing x86_64 item gated on
  `'$(_IsArm64Apple)' != 'true'`, plus a new `*HashMacOSArm64` property. Follow the existing
  `emulator`/system-image entries in `androidsdk.targets` as the pattern for per-arch conditions —
  `_IsArm64Apple` is computed in `src/androidsdk/androidsdk.targets`.
- For platform packages already in `_PlatformPackage` in `AndroidPlatformPackages.props`, update the `Include` (new package/revision
  string, e.g. `platform-37.0_r01` → `platform-37.0_r02`) and `Hash` in place. Pin only the base
  package: the manifest entry whose path is exactly `platforms;android-<ApiLevel>`
  (`base-extension` is `true`). Its archive name can still have an extension suffix
  (`platforms;android-34` is `platform-34-ext7_r03.zip`). Never pin a
  `platforms;android-<ApiLevel>-ext<N>` package, even when its extension level is higher: we
  extract every platform into `platforms/android-<ApiLevel>`, where the SDK tools report an
  extension package as being in an inconsistent location (`avdmanager` warns on every emulator
  start). `fetch_repo_package.cs --path "platforms;android-36"` also lists the extension
  packages, highest first; skip them.
- For every platform revision bump (hard rule 8), diff the API. The script also prints the new
  SHA-256 for `Hash`. It needs `javap` (`JAVA_HOME` or `PATH`):

  ```bash
  dotnetup dotnet run .github/skills/update-androidsdk-packages/scripts/diff_platform_api.cs -- \
    <old-zip-url> <old Hash from AndroidPlatformPackages.props> <new-zip-url> <manifest-sha1> <manifest-size>
  ```

  It does not report parameter-name changes.
- Keep a `source-NN.N_r0M.zip` package for every API level marked `IsLatestStable` in
  `_PlatformPackage`. Treat a newly published stable source as an addition, not a replacement.
  Give each archive a version-specific hash property such as `XAAndroidSourcesHash37_0`, and use
  the platform's distinct SDK directory as `Destination` (`37.0` historically maps to
  `\sources\android-37`; `37.1` maps to `\sources\android-37.1`). Update an existing entry in place
  only when Google publishes a newer revision for that same API level.
- When `cmdline-tools`, `build-tools`, `platform-tools`, or `emulator` changes, update the shipped
  product version and add the new feed entry described in hard rule 5 in the same change without
  removing older feed entries. Do not leave bootstrap and product dependency versions split.
- Keep archive/hash-specific extraction stamps intact when adding host or architecture variants.

### 5. Validate before finishing

Run these in order — do not skip the BootstrapTasks build; `androidsdk.csproj` uses
`UnzipDirectoryChildren`, a task defined in that assembly, and fails at evaluation time without it:

```bash
dotnetup dotnet build build-tools/Xamarin.Android.Tools.BootstrapTasks/Xamarin.Android.Tools.BootstrapTasks.csproj -v:minimal
dotnetup dotnet restore src/androidsdk/androidsdk.csproj
dotnetup dotnet build src/androidsdk/androidsdk.csproj --no-restore -v:minimal
```

The second build downloads and extracts the whole SDK for the current host — expect it to take a
few minutes and use real disk space/network. If that's not acceptable in your environment, at
least confirm MSBuild evaluation succeeds without downloading anything:

```bash
dotnetup dotnet build src/androidsdk/androidsdk.csproj --no-restore -v:minimal -t:_AddPlatformPackagesToInstall
```

Also check:
- **XML validity** — all edited XML files still parse (`dotnetup dotnet build` will fail loudly on malformed XML, but a quick sanity check like `powershell -Command "[xml](Get-Content src/androidsdk/androidsdk.targets); [xml](Get-Content src/androidsdk/AndroidPlatformPackages.props)"` catches issues faster).
- **Diff cleanliness** — no unrelated files or stray temp downloads. Routine families remain scoped to `Configuration.props`, `src/androidsdk/androidsdk.targets`, and `src/androidsdk/AndroidPlatformPackages.props`; `cmdline-tools`, `build-tools`, `platform-tools`, and `emulator` updates additionally require the shipped-product files in hard rule 5. Never edit `package.xml.in` during a routine refresh.
- **The eight hard rules above** — diff the NDK properties and the `_PlatformPackage` item count/API-level set, verify every `IsLatestStable` platform has its own sources package, verify selected releases are stable, verify extraction outputs remain archive/hash-specific, and verify each platform revision bump has an API diff.
- **Command-line tools compatibility** — test with `licenses/android-sdk-license` and `.licenses-accepted` absent, with a pre-existing unrelated valid fingerprint, and with malformed content. Confirm the expected pinned fingerprint is created, the unrelated fingerprint is preserved, malformed content fails, writes are atomic/locked, and Gradle recognizes the Build Tools and platform licenses. No license-acceptance path may execute a network-capable Android CLI.
- **Formatting** — match the existing tab indentation and column alignment in the package catalog files (several `_PlatformPackage`/`_AndroidSdkPackage` lines are hand-aligned with extra spaces before `<ApiLevel>`/`<Hash>` — preserve that style rather than reformatting the whole block).

### 6. Summarize what changed

When done, report which package families were bumped (old → new version/revision), which hosts/
archs had hashes recomputed, whether a new macOS-arm64-specific archive was added, and confirm the
NDK was left untouched. **Always** include a line about the platform catalog check from rule 2
above — either "no newer stable platform level exists upstream" or, if one does, name it explicitly
(e.g. "note: platform 37.1 is published upstream but was intentionally not added — the catalog
still tops out at 37.0; add it in a separate change if desired"). Report this every time, regardless
of whether the user's request mentioned platform levels at all.

For each platform revision bump, include the full `diff_platform_api.cs` output (hard rule 8).

## Reference

- `references/package-catalog.md` — the current package families, their manifest paths, and their
  `Configuration.props`, `androidsdk.targets`, and `AndroidPlatformPackages.props` locations.
- `scripts/diff_platform_api.cs` — API diff between two platform revisions.
