---
name: update-tpn
description: >-
  Audit and update the THIRD-PARTY-NOTICES.TXT file. Use when the user asks to
  "update TPNs", "audit third-party notices", "check third-party licenses",
  or after adding/removing a dependency. Scans submodules, vendored code, NuGet
  packages, and native libraries to ensure the TPN file is complete and accurate.
---

# Update Third-Party Notices

Audit and regenerate the `THIRD-PARTY-NOTICES.TXT` file at the repo root.

This file is checked in and shipped as-is in the product NuGet packages.
There is no code generation step — this skill replaces the old xaprepare TPN infrastructure.

## File Format

The file uses the **MicrosoftOSS** header format:

```
.NET for Android

THIRD - PARTY SOFTWARE NOTICES AND INFORMATION
Do Not Translate or Localize

This project incorporates components from the projects listed below.
The original copyright notices and the licenses under which Microsoft
received such components are set forth below.
Microsoft reserves all rights not expressly granted herein, whether by
implication, estoppel or otherwise.

1.  name (url)
2.  name (url)
...

%% name NOTICES AND INFORMATION BEGIN HERE
==========================================
<license text>

==========================================
END OF name NOTICES AND INFORMATION
```

Entries are sorted case-insensitively by name. Each entry has a numbered TOC line and a license section.

## Audit Workflow

### Step 1 — Inventory all dependencies

Scan these sources to build a complete list of third-party dependencies:

#### Git Submodules
Read `.gitmodules` for all submodules. Current submodules and their license files:

| Submodule | URL | License File |
|-----------|-----|-------------|
| android-api-docs | https://github.com/dotnet/android-api-docs | (not a third-party dep) |

#### Integrated Java.Interop (`src/Java.Interop*/`)
Java.Interop is integrated source, not a submodule. Keep its `dotnet/java-interop`
notice; its license is in `Documentation/Java.Interop/LICENSE` and its additional
third-party notices are in `Documentation/Java.Interop/ThirdPartyNotices.txt`.

#### Vendored Source (`src-ThirdParty/`)
List contents of `src-ThirdParty/` directory. Current vendored code and license sources:

| Directory | Name | License Source |
|-----------|------|---------------|
| `android-platform-tools-base/` | android/platform/tools/base | https://android.googlesource.com/platform/tools/base/+/refs/heads/main/sdk-common/NOTICE (Apache 2.0) |

#### NuGet Packages
Search `.csproj` files for `<PackageReference>` elements. Current third-party NuGet packages needing TPNs:

| Package | Name in TPN | License URL |
|---------|------------|-------------|
| ELFSharp | KonradKuczynski/ELFSharp | https://elfsharp.it/ (MIT + LLVM) |
| Irony | IronyProject/Irony | https://github.com/IronyProject/Irony (MIT) |
| NuGet.Versioning | NuGet/NuGet.Client | https://github.com/NuGet/NuGet.Client (Apache 2.0) |
| Mono.Cecil | mono/cecil | https://github.com/mono/cecil/ (MIT) |

Do not exclude a package solely because its ID starts with `Microsoft.` or `System.`. Confirm
ownership, whether its code ships, and how the checked-in TPN currently treats it. In particular,
NuGet.Versioning is listed above; preserve that entry unless an audit establishes it is stale.

#### Vendored Linker Code
The `src/Xamarin.Android.Build.Tasks/Linker/External/` directory contains vendored code from the Mono linker:

| Source | Name in TPN | License URL |
|--------|------------|-------------|
| Linker/External/ | mono/linker | https://github.com/mono/linker/ (MIT) |

#### Native Libraries (from CMakeLists.txt)
Check `src/native/` CMakeLists.txt files and their source/header dependencies for
references to external native code. Do not assume that every submodule is
compiled into native libraries; confirm which dependencies are actually used.

#### Android and Java Tools
Inspect both downloaded tools and tools built or repackaged by Gradle. For Gradle-built tools,
review the runtime classpath and any shading/fat-jar configuration; then use the installer shipping
list to distinguish shipped code from build-only dependencies. Do not assume every build dependency
needs a TPN entry, or that every shipped tool was downloaded as a standalone package.

Check the Gradle runtime/shading and installer inclusion for at least:

| Tool | Build or package configuration |
|------|--------------------------------|
| manifest merger | `src/manifestmerger/build.gradle` |
| Java source utilities | `src/java-source-utils/build.gradle` |
| bundletool | `src/bundletool/build.gradle` |
| R8 | `src/r8/build.gradle` |

Also inspect `build-tools/installers/create-installers.targets` for the actual shipped artifacts.
For each shipped third-party component, verify its license from the upstream source or package
metadata and compare it with the TPN. Exclude dependencies used only during the build.

For downloaded Android tools such as aapt2, verify the package source, license and whether the
artifact is shipped before adding or retaining a TPN entry.

### Step 2 — Cross-reference

Compare the inventory against the current entries in `THIRD-PARTY-NOTICES.TXT`:
- **Missing entries**: Dependencies found in Step 1 but not in the TPN file
- **Stale entries**: TPN entries for dependencies no longer used
- **Incorrect info**: Wrong URLs, outdated license text

### Step 3 — Update the file

For each change:
1. Add/remove the TOC line (maintain sorted order and renumber)
2. Add/remove the license section (maintain sorted order)
3. For new entries, fetch the license text from the source URL or LICENSE file

### Step 4 — Verify

Run `grep -cE "^[0-9]+\." THIRD-PARTY-NOTICES.TXT` (or `Select-String "^[0-9]+\." THIRD-PARTY-NOTICES.TXT` on Windows) as a portable entry-count sanity check. Separately inspect the TOC and notice sections to confirm that entries are sorted and correspond one-to-one.
