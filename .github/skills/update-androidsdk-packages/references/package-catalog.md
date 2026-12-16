# Android SDK package catalog reference

Snapshot of the package families this skill manages, as of the update performed in PR #12371.
Use this as a map, not gospel — always re-check `Configuration.props`,
`src/androidsdk/androidsdk.targets`, and `src/androidsdk/AndroidPlatformPackages.props` for the current values before editing, since this file will
drift as the skill is used.

| Family | Manifest `path` prefix | Version/revision property | Hash properties | Catalog location |
|---|---|---|---|---|
| build-tools | `build-tools` | `XABuildToolsVersion`, `XABuildToolsFolder`; shipped `AndroidSdkBuildToolsVersion` in `src/Xamarin.Installer.Build.Tasks/Xamarin.Installer.Common.props` | `XABuildToolsHashMacOS/Linux/Windows` | `build-tools_r$(XABuildToolsVersion)_{macosx,linux,windows}.zip`; also add a `<build-tool>` entry in `tools/android-manifest-feed/AndroidManifestFeed_d18.0.xml` without removing older entries |
| platform-tools | `platform-tools` | `XAPlatformToolsVersion`; shipped `AndroidSdkPlatformToolsVersion` in `src/Xamarin.Installer.Build.Tasks/Xamarin.Installer.Common.props` | `XAPlatformToolsHashMacOS/Linux/Windows` | `platform-tools_r$(XAPlatformToolsVersion)-{darwin,linux,win}.zip`; also add a `<platform-tools>` entry in `tools/android-manifest-feed/AndroidManifestFeed_d18.0.xml` without removing older entries |
| cmdline-tools | `cmdline-tools` | `CommandLineToolsFolder`, `CommandLineToolsVersion`; shipped `AndroidCommandLineToolsVersion` in `src/Xamarin.Installer.Build.Tasks/Xamarin.Installer.Common.props` | `XACmdlineToolsHashMacOS`, `XACmdlineToolsHashMacOSArm64`, `XACmdlineToolsHashLinux/Windows` | `commandlinetools-{mac_x86_64,mac_arm64,linux,win}-$(CommandLineToolsVersion).zip`; also add the new latest entry in `tools/android-manifest-feed/AndroidManifestFeed_d18.0.xml` without removing older entries |
| cmake | `cmake;` | `AndroidCmakeVersion` | `XACmakeHashMacOS/Linux/Windows` | `cmake-$(AndroidCmakeVersion)-{darwin,linux,windows}.zip` |
| emulator | `emulator` | `EmulatorVersion`, `EmulatorPkgRevision` | `XAEmulatorHashMacOSx64`, `XAEmulatorHashMacOSArm64`, `XAEmulatorHashLinux/Windows` | `emulator-{darwin_x64,darwin_aarch64,linux_x64,windows_x64}-$(EmulatorVersion).zip`; also drives a synthesized `package.xml` via `package.xml.in` and adds an `<emulator>` entry in `tools/android-manifest-feed/AndroidManifestFeed_d18.0.xml` without removing older entries |
| API 29 system image | `sys-img/android` manifest, `path="system-images;android-29;default;{x86_64,arm64-v8a}"` | (fixed `x86_64-29_r08*`/`arm64-v8a-29_r08` filenames — check manifest for a newer `rNN` if refreshing) | `XASystemImageHashMacOSx64/MacOSArm64/Linux/Windows` | `{x86_64,arm64-v8a}-29_r08{-darwin,-linux,-windows,}.zip` under `sys-img/android/` |
| m2repository | `extras;android;m2repository` in `addon2-3.xml` | (embedded in filename, e.g. `_r47`) | `XAAndroidM2RepositoryHash` | `android_m2repository_r47.zip`, host-agnostic |
| docs | `docs` (legacy `<doc>` entry) in `repository-12.xml` | (embedded in filename, e.g. `-24_r01`) | `XAAndroidDocsHash` | `docs-24_r01.zip`, host-agnostic |
| sources | `sources;android-NN.N` (one per stable shipped platform) | (embedded in filename) | Version-specific, e.g. `XAAndroidSourcesHash37_0` | One `source-NN.N_r0M.zip` entry per `IsLatestStable` platform; preserve each distinct `Destination` (`37.0` historically uses `sources\android-37`, while `37.1` uses `sources\android-37.1`) |
| platform APIs | `platforms;android-NN` | n/a — `_PlatformPackage` item's `Include` *is* the version string | `Hash` metadata per `_PlatformPackage` item | `src/androidsdk/AndroidPlatformPackages.props`; every `IsLatestStable="true"` entry drives default install and requires a corresponding sources package; every revision bump needs `scripts/diff_platform_api.cs` (hard rule 8) |
| **Android NDK — OUT OF SCOPE** | `ndk` | `_XAAndroidNdkRelease`, `_XAAndroidNdkPkgRevision` | `XAAndroidNdkHashMacOS/Linux/Windows` | `android-ndk-r$(_XAAndroidNdkRelease)-$(_NdkHostTag).zip` — **never edit as part of this skill** |

Manifest filenames above are relative to `https://dl.google.com/android/repository/`.
Use the helper's `--manifest` option for extras, docs, and system images; they are not
listed in the default `repository2-3.xml`. The legacy docs manifest has no channel metadata.
Keep the existing docs pin when its revision and archive match; do not treat a missing
channel as proof of a new stable release.

## Notes on Apple Silicon archives

`_IsArm64Apple` (computed in `src/androidsdk/androidsdk.targets` from the Darwin host and host
architecture) is the existing gate used to pick an arm64-specific archive when one exists
(emulator, system image, and — as of PR #12371 — cmdline-tools). When Google adds an arm64-specific
archive for a package family that didn't have one before, mirror that same conditional pattern:
an `'$(_IsArm64Apple)' != 'true'` item for the existing x86_64/generic macOS archive, and a new
`'$(_IsArm64Apple)' == 'true'` item pointing at the arm64 archive and a new `*HashMacOSArm64`
property. Don't add an arm64-specific branch speculatively for families where Google still ships
one universal/x86_64-only macOS archive.

Every extraction output stamp must include the selected archive identity and SHA-256. Multiple
architectures can intentionally share a destination, so `source.properties` alone must never be
used as the incremental output.

## Notes on stable channels and licenses

Updates from manifests with channel metadata must come from `channel-0` (`stable`); higher
revisions on non-zero channels (`channel-1` beta, `channel-2` dev, `channel-3` canary) are
non-stable and should be skipped without blocking other package updates.
Command-line-tools updates are incomplete unless bootstrap pins, shipped product versions, and feed
archives all move together. License acceptance must remain deterministic and offline: preserve
valid existing fingerprints and atomically add the pinned expected SHA-1 under a cross-process
lock. Never invoke the command-line tools' `android` bootstrapper or another mutable downloader.

## Notes on platform extension levels

For many API levels Google publishes a base platform package (`platforms;android-<ApiLevel>`) and
extension packages (`platforms;android-<ApiLevel>-ext<N>`). Extension packages add APIs from
Google's SDK Extensions program and belong in `platforms/android-<ApiLevel>-ext<N>`. Pin only the
base package: we extract every platform into `platforms/android-<ApiLevel>`, so an extension
package there makes the SDK tools report an inconsistent location. A base package's archive name
can still carry an extension suffix (`platforms;android-34` is `platform-34-ext7_r03.zip`), so
check the manifest path and `base-extension` rather than the file name
(`dotnetup dotnet run .github/skills/update-androidsdk-packages/scripts/fetch_repo_package.cs -- --path "platforms;android-34" --archives`
lists the base package along with the extension packages).
