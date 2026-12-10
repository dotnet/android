# FastDeploy

`FastDeploy` is the fast-deployment strategy used by `Install` builds. Fast
deployment keeps the installed `.apk` small and avoids a full re-install on every `F5`: the
application assemblies (and, optionally, environment files) are pushed to the
device separately and surfaced to the app through an *override directory*, so an
inner-loop change only re-transfers the files that actually changed.

This document describes how the [`FastDeploy`][task] MSBuild task works: the
stages it runs, the `adb` commands it issues, and the properties that control it.

[task]: ../../src/Microsoft.Android.Build.Tasks/Tasks/FastDeploy.cs

## MSBuild properties

The task is invoked from `Xamarin.Android.Common.Debugging.targets`. The
properties intended for end users are:

| Property | Default | Description |
| --- | --- | --- |
| `$(_AndroidFastDeployAppFileTransferMode)` | `Symlink` | How staged files are surfaced in the override directory: `Symlink` or `Copy`. |
| `$(AndroidFastDeploymentAdbCompressionAlgorithm)` | `any` | The `adb push -z` compression algorithm. `FastDeploy` relies on a modern Android SDK Platform-Tools `adb` for multi-file `push -z` support. |

The following internal/unsupported properties tune or disable implementation
details:

| Property | Default | Description |
| --- | --- | --- |
| `$(_FastDeploymentDiagnosticLogging)` | `False` | Set to `true` to enable extra fast-deployment diagnostics, including `NotifySync SkipCopyFile` messages for unchanged files. Changed-file `NotifySync CopyFile` messages are logged regardless of this setting. |
| `$(_AndroidFastDeployStaleFileRemovalBatchSize)` | `100` | Number of stale override files deleted per `rm` invocation. |
| `$(_AndroidFastDeployCopyBatchSize)` | `25` | Number of files copied per batch when staging fast-deployment files. |
| `$(_AndroidFastDeployMaxShellCommandLength)` | `900` | Maximum length of a single `adb shell` command line before it is split. |
| `$(_AndroidFastDeployMaxAdbCommandLength)` | `4096` | Maximum length of a single `adb` command line before it is split. |
| `$(_AndroidFastDeploySkipCleanup)` | blank | Set to `true` to skip orphan staging cleanup. |

## On-device layout

* **Staging directory:** `/data/local/tmp/fastdeploy/<package-name>/<user-id>`.
  Files are pushed here first (this location is writable by `adb` without
  `run-as`).
* **Override directory:** `files/.__override__` inside the application's private
  data directory (resolved with `run-as`). The runtime loads assemblies from here
  in preference to the ones embedded in the `.apk`.
* **Manifest markers:** a `.fastdeploy-manifest-hash` file is written to both the
  staging and override directories. It records the hash of the last successfully
  deployed manifest so the next build can detect whether the device is already up
  to date and skip redundant work.

After installing or reinstalling an APK, FastDeploy checks for orphaned staging
directories. In one `adb shell` command it enumerates staged
`<package-name>/<user-id>` directories, compares them with
`pm list packages --user <user-id>`, and removes directories for packages that
are no longer installed. Incremental deployments that do not install the APK
skip cleanup entirely.

Changing `$(_AndroidFastDeployAppFileTransferMode)` invalidates the deployment
configuration so the override tree is rebuilt using the selected transfer mode.
The installed package and unrelated application data are preserved.

## Stages

### 1. Resolve the device

The target device is resolved from `$(AdbTarget)` via `AndroidHelper.ParseTarget`
(which lists devices with `adb devices`). Only the resolved device id is kept; it
is passed to every subsequent command as `adb -s <id> …`.

### 2. Validate warm device state

When the APK and local FastDeploy manifest are current, one tagged
`adb shell` probe performs the warm-path validation. It reads both compatibility
properties, the staging marker, the app-private path and override marker through
`run-as`, and the current process id. If the app is running, the same shell
invocation force-stops it after `run-as` succeeds.

The deployment is aborted with a coded error if either compatibility property
makes fast deployment unsafe:

```
adb shell getprop log.redirect-stdio   # XA0128 if "true"
adb shell getprop ro.boot.disable_runas # XA0131 if "true"
```

If the compound probe is incomplete or cannot prove that `run-as` works, the
task falls back to the individual property and package checks below. This keeps
the detailed `XA0128` and `XA0131`–`XA0137` diagnostics while avoiding their
separate `adb` startup cost on a healthy incremental deployment.

### 3. Inspect the installed app

`CheckAppInstalledAndDebuggable` discovers the application's private data
directory and current process id, and detects whether the package is installed,
debuggable, or a system application. It runs (via `run-as`, falling back to `su`
for system apps):

```
adb shell run-as <package> sh -c 'pwd && (pidof <package> 2>/dev/null || true)'
```

Depending on the output it may force a re-install (package not debuggable) or
treat the package as not installed.

### 4. (Re)install the `.apk` when needed

The `.apk` is (re)installed when it is out of date, when `ReInstall` is set, or
when the app is not yet installed. Installation uses `adb install`:

```
adb install -r -d [-t] [--user <id>] <path-to-apk>
```

* `-r` is added when reinstalling, `-d` always allows a version downgrade
  (matching the legacy behavior on API 19+), and `-t` allows test packages.
* On an `INSTALL_FAILED_ALREADY_EXISTS` failure the package is uninstalled
  preserving data (`pm uninstall -k`) and the install is retried.
* On an "incompatible/requires uninstall" failure
  (`INSTALL_FAILED_UPDATE_INCOMPATIBLE`, `INSTALL_PARSE_FAILED_INCONSISTENT_CERTIFICATES`,
  `INSTALL_FAILED_VERSION_DOWNGRADE`, …) the package is fully uninstalled and the
  install is retried.
* Other failures are reported with an `ADB####` error code (for example,
  `ADB0020` for an incompatible ABI or `ADB0060` for insufficient storage).

If `$(EmbedAssembliesIntoApk)` is `true`, the override directory is removed and
deployment stops here — there are no separate files to push.
Cleanup is skipped for uninstalled or non-debuggable packages; other cleanup
failures abort deployment.

### 5. Terminate the running app

Before swapping files, the app is stopped so it reloads them on next launch:

```
adb shell pidof <package>        # only for system apps; otherwise the pid from stage 3 is used
adb shell am force-stop <package>
```

On the warm path this work is included in the compound probe from stage 2, so
there is no separate process-id or force-stop `adb` invocation.

### 6. Deploy the fast-deployment files

This is the incremental core (`DeployFastDevFilesWithAdbPush`):

1. **Build the current manifest.** Each file to deploy is recorded with its
   size and last-write time; the set of
   `{ relative-path → (size, mtime) }` forms the manifest. A single SHA256 hash
   over the whole manifest is used as the device readiness marker (see below).
2. **Compare against the device.** The previous manifest is read from `obj`, and
   the on-device `.fastdeploy-manifest-hash` markers are read to confirm the
   device still matches it. If the staging directory is not in the expected
   state it is reset:
   ```
   adb shell rm -rf <staging-dir>
   ```
3. **Create staging directories** for the files being deployed. After the
   initial deployment, this step runs only when a file introduces a new
   relative directory:
   ```
   adb shell mkdir -p <dir> [<dir> …]   # batched up to MaxShellCommandLength
   ```
4. **Remove stale files** that are no longer part of the app:
   ```
   adb shell rm -f <file> [<file> …]    # batched up to StaleFileRemovalBatchSize / MaxAdbCommandLength
   ```
5. **Upload changed files** (only files whose size or last-write time changed),
   grouped by
   directory and batched up to `MaxAdbCommandLength`:
   ```
   adb push -z <algorithm> <local-file> [<local-file> …] <remote-dir>
   ```
6. **Update the override directory** so it points at the freshly staged files,
   using one of two modes:
   * **`Symlink` (default):** for each directory, symlink the staged files into
     the override directory, leaving subdirectories untouched. Roughly:
     ```
     adb shell run-as <package> sh -c \
       'd=<override-dir>;s=<staging-dir>;mkdir -p "$d"&&cd "$d"&& \
        for e in ./*;do [ -d "$e" ]||rm -f "$e"||exit 1;done&& \
        for f in "$s"/*;do [ -d "$f" ]||ln -sf "$f" .||exit 1;done'
     ```
     If the device does not support symlinking into the override directory, the
     task automatically falls back to `Copy`.

     Nonzero `run-as` exits fail deployment, or trigger copy fallback for symlink
     updates, even without recognizable error text. Missing listing roots remain empty.
   * **`Copy`:** the staged files are copied into the override directory instead
     of symlinked. Both directory listings are validated before cleanup, including
     when falling back from `Symlink`. Only a missing root counts as empty.
     Partial `find`/`stat` failures stop deployment with `XA0129` without updating
     the manifests.
7. **Mark success.** When the override directory is up to date, one
   `adb shell` invocation writes the current manifest hash to the staging and
   override markers, and the manifest is saved to `obj` for the next incremental
   build.

The marker match is intentionally the fast-path filesystem contract; the task
does not probe every expected directory before each upload. If a push reports
that an expected remote path is missing or has the wrong file type, FastDeploy
discards the incremental state, clears the staging and override trees, and
retries once as a full deployment. A successful retry rewrites both remote
markers and the local manifest.

## Recovery after clearing app data

Before skipping an up-to-date upload, the build checks whether the package is
still installed and, for apps that use `run-as`, whether the override directory
still contains files. If the files are gone, the build uploads them again.
This check does not cover system apps that FastDeploy accesses as root or through
`su`. For those apps, rebuild to force a new upload after clearing app data.

## Error codes

Install failures are reported with `ADB####` codes; fast-deployment shell
failures (`mkdir`/`rm`/`push`/`ln`) are reported with `XA0129`. `run-as`
diagnostics map to `XA0131`–`XA0137`. See the
[build/deploy message docs](../docs-mobile/messages/index.md) for details.

## Command Compatibility

.NET for Android supports Android 7.0 (API level 24) and later. FastDeploy's
device-side commands are available by Android 6.0 (API level 23), before the
supported device floor. The API levels below are approximate because shell
utilities are not Android SDK APIs.

Host-side `adb` commands depend on the installed Android SDK Platform-Tools
version rather than the device API level:

| Command | FastDeploy use | Compatibility |
| --- | --- | --- |
| `adb devices`, `adb -s <device> shell ...` | Device selection and all device-side operations | Standard Platform-Tools commands |
| `adb install -r -d [-t] [--user <id>]` | APK installation and replacement | Standard Platform-Tools command; `--user` corresponds to Android multi-user support introduced in API 17 |
| `adb push -z <algorithm>` | Batched compressed staging-file upload | Modern Platform-Tools capability; not controlled by the device application API level |

FastDeploy uses these device-side commands and shell features:

| Command or shell feature | FastDeploy use | Approximate availability |
| --- | --- | --- |
| `sh`/mksh syntax, `[ ... ]`, `test`, `command -v`, `cd`, `pwd`, `echo`, globbing, command/parameter/arithmetic expansion, and redirection | Combined checks, override updates, and cleanup control flow | API 14; Android has used mksh since Android 4.0 |
| `getprop` | Validate `run-as` compatibility properties | API 1 |
| `run-as <package>` | Access the private data directory of a debuggable app | Early Android; availability alone is insufficient because the package must be debuggable and the device must permit `run-as` |
| `su <user>` | Access files for a system application when adbd is not root | Not guaranteed on production devices; used only for the system-app fallback |
| `cat`, `true`, `rm -f`, `rm -rf`, `mkdir -p`, `rmdir`, `cp -p`, and `ln -sf` | Read markers and manage staging/override files, copies, and symlinks | API 21 or earlier; supplied by toolbox/BSD utilities before toybox |
| `readlink -f`, `whoami` | Resolve system-app paths and determine whether adbd is root | Reliably available by API 23 |
| `pidof` | Find the running application process | Reliably available by API 23 |
| `find -type f -exec stat ... {} +` and `stat -c` | Enumerate and compare staged and override files | API 23; supplied by toybox starting in Android 6.0 |
| `printf %s` | Write manifest hash markers without a trailing newline | API 23; supplied by toybox starting in Android 6.0 |
| `grep -Fqx` | Exact installed-package lookup during orphan cleanup | API 21 or earlier |
| `pm list packages --user <id>` | Find installed packages during orphan cleanup | API 17 |
| `pm uninstall [-k] [--user <id>]` | Remove an incompatible package before retrying installation | Base command predates the supported floor; `--user` requires API 17 multi-user support |
| `am force-stop <package>` | Stop the app before replacing fast-deployment files | API 8 or earlier |
| `am start-user -w <id>` | Ensure a secondary Android user is running before `run-as` | API 17 multi-user support |

The orphan cleanup command additionally checks that each external utility is
present before cleanup. Missing utilities, failed, empty, or malformed `pm`
output, symlinked staging paths, and `grep` errors all skip deletion. Only
`grep` exit status `1`, meaning a definite non-match, permits a staging
directory to be removed.

These estimates are based on the
[AOSP shell and utility inventories][aosp-shell-utilities], the
[Android 6.0 toybox build][aosp-marshmallow-toybox], the
[Android 4.2 `pm --user` implementation][aosp-pm-user], and the
[Android Debug Bridge documentation][adb-docs].

[aosp-shell-utilities]: https://android.googlesource.com/platform/system/core/+/refs/heads/main/shell_and_utilities/README.md
[aosp-marshmallow-toybox]: https://android.googlesource.com/platform/external/toybox/+/android-6.0.1_r81/Android.mk
[aosp-pm-user]: https://android.googlesource.com/platform/frameworks/base/+/android-4.2_r1/cmds/pm/src/com/android/commands/pm/Pm.java
[adb-docs]: https://developer.android.com/tools/adb
