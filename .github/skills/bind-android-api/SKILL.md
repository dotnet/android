---
name: bind-android-api
description: >-
  Binds a new preview Android API level (e.g. API-38.0 Beta 1) or updates a bound preview
  to a later beta. Not for SDK package refreshes (update-androidsdk-packages) or
  enumification.
---

# Bind a preview Android API level

Reference change: [#14107](https://github.com/dotnet/android/pull/14107)
(`d5dbfd260c`, "Bind API-38.0 Beta 1"). The full manual process is in
[`Documentation/workflow/HowToAddNewApiLevel.md`](../../../Documentation/workflow/HowToAddNewApiLevel.md).
This skill is the short, ordered checklist, plus the mistakes that review and CI found in #14107.

There are two cases:

- **New level** (for example, the first beta of API-39.0): do steps 0–4, 6, and 7.
- **Later beta of a level that is already bound** (for example, API-38.0 Beta 2): do steps 0 and 5.

Before you start, look for existing work:
`gh pr list --repo dotnet/android --state all --search "Bind API-<level>"`.

Past binding commits to compare with (`git show --stat <commit>`). Older commits pin
platforms in `xaprepare` or `src/androidsdk/androidsdk.targets`; today the pin is in
`src/androidsdk/AndroidPlatformPackages.props`.

| Kind | Commits |
|---|---|
| First beta of a new major level | `d5dbfd260c` API-38.0 Beta 1 (#14107), `8da55910af` CinnamonBun Beta 1 (#10824), `2dd4f7473f` Baklava DP1 (#9594) |
| First binding of a new minor level | `35d471e71c` CANARY (36.1) Beta 1 (#10438), `05889b032f` API-37.2 Beta 3 (#12421) |
| Later beta of a bound level | `7850a1b1df` CinnamonBun Beta 2 (#10866), `11623064bc` API-37.2 Beta 4 (#12605) |
| Stable minor level | `52096b5b2f` API-37.1 (#12388), with an ApiCompat acceptable-breakages file |
| Stabilization and enumification (out of scope) | `d5152b6aea` API-36 (#9814) |

## 0. Build the local SDK before you change files

Build the local SDK on the unchanged branch (`local-build` skill). Profile generation needs the
tools that this build makes. Do not build `Microsoft.Android.slnx` again before step 4
completes: the solution build also builds the registered preview level
(`BuildExtraApiLevels`), and that fails while `Profiles/api-<platform ID>.xml` does not exist.

## 1. Collect the values

Get each value from an official source. Do not guess. The examples are for API-38.0 Beta 1.

| Value | Example | Source |
|---|---|---|
| API level (`VersionCodeFull`, `AndroidApiLevel`) | `38.0` | The `platforms;android-<level>-beta<N>` path in Google's manifest (command below) |
| Platform ID (`Id`, `AndroidPlatformId`, `_PlatformPackage` `ApiLevel`) | `38.0` | Use the numeric `<major>.<minor>` API level. `androidsdk.targets` extracts the package to `platforms/android-<ID>`, and the packs use it in the target framework (`net12.0-android38.0`). Do not use a codename, also when Google's package path has one. Old levels such as 36.1 used the codename `CANARY`; that does not work on `main` |
| Integer `Level` | `38` | The major part of the API level |
| Package base file name | `platform-38.0-beta1_r01` | The archive URL in the manifest, without `.zip` |
| SHA-256 | `3CB6…08FF` | `sha256_of_url.cs` (the manifest has only SHA-1) |
| Framework version | `v17.99` | New major level: `v<previous major>.99`, so that it sorts before the stable `v18.0`. New minor level: its planned stable value (for example, `v17.2`) |
| Codename (`Name`) | `Daifuku` | Google's announcement, or `flash.android.com/preview/<codename>-beta1`. #14107 first used the wrong codename |
| Previous framework version | `v17.2` | The last `Stable=True` `AndroidApiInfo` in `Mono.Android.Apis.projitems` |
| Previous API level | `37.2` | The preceding API-level directory in `src/Mono.Android/PublicAPI/` |

Use the helper scripts of the `update-androidsdk-packages` skill from the repository root:

```bash
dotnet run .github/skills/update-androidsdk-packages/scripts/fetch_repo_package.cs -- --path "platforms;android-38.0" --all --archives
# platforms;android-38.0-beta1  rev=1 ... [PREVIEW-LOOKING]
#   [generic] https://dl.google.com/android/repository/platform-38.0-beta1_r01.zip  sha1=…  size=…
dotnet run .github/skills/update-androidsdk-packages/scripts/sha256_of_url.cs -- <url> --sha1 <sha1> --size <size>
```

`--all` is necessary, because the tool hides preview packages by default.

## 2. Register the new level

Each item names the file and shows the #14107 change.

1. **`src/Mono.Android/Mono.Android.Apis.projitems`**: add an `AndroidApiInfo` with `Stable=False`:
   ```xml
   <AndroidApiInfo Include="v17.99">
     <Name>Daifuku</Name>
     <Level>38</Level>
     <VersionCodeFull>38.0</VersionCodeFull>
     <Id>38.0</Id>
     <Stable>False</Stable>
   </AndroidApiInfo>
   ```
2. **`src/androidsdk/AndroidPlatformPackages.props`**: add the platform package with
   `IsLatestStable=false`. `ApiLevel` here is the platform ID:
   ```xml
   <_PlatformPackage Include="platform-38.0-beta1_r01">  <ApiLevel>38.0</ApiLevel> <IsLatestStable>false</IsLatestStable> <Hash>…</Hash></_PlatformPackage>
   ```
3. **`Configuration.props`**: set the three `AndroidLatestUnstable*` properties to the API
   level, the platform ID, and the framework version. The conditional `AndroidBuildApiLevel` item for the
   latest unstable level then schedules the binding with `Unstable=true`. Make sure that this
   item is still there. If an earlier preview level must stay supported, add an explicit
   `AndroidBuildApiLevel` item for it with `<Unstable>true</Unstable>`. With `Unstable=false`,
   the preview `Mono.Android.dll` is built without `ANDROID_UNSTABLE`, so it does not get
   `[RequiresPreviewFeatures]`.
4. **`build-tools/api-merge/merge-configuration.xml`**: add the input and move the output.
   File names use the platform ID; `Level` uses the API level:
   ```xml
   <File Path="api-38.0.xml.in"  Level="38.0" />
   …
   <File Path="api-38.0.xml"     LastLevel="38.0" />
   ```
5. **`build-tools/Xamarin.Android.Tools.BootstrapTasks/Xamarin.Android.Tools.BootstrapTasks/CheckApiCompatibility.cs`**:
   map the new framework version to the previous one: `{ "v17.99","v17.2" },`. Then build
   `build-tools/Xamarin.Android.Tools.BootstrapTasks/Xamarin.Android.Tools.BootstrapTasks.csproj`
   with `./dotnet-local.sh build` (or `dotnet-local.cmd build` on Windows). Other builds do
   not rebuild it when it exists, and the step 4 build then fails with
   `Please add ApiLevel:v17.99 to the list of supported apis`.
6. **`build-tools/automation/yaml-templates/variables.yaml`**: append the platform ID to
   `DefaultTestSdkPlatforms`. If you forget this, `DotNetPublish` and `MauiTargetFramework`
   fail on CI with `XA5207` (`platforms/android-38.0/android.jar` is missing). Do not remove
   older levels. For example, the `JcwGen` tests use `compileSdk 36`.
7. **`src/Mono.Android/PublicAPI/API-<level>/`**: copy the two files from the previous level.
   The directory name uses the API level, not the platform ID or the framework version. Do not change
   `PublicAPI.Shipped.txt`; it must stay identical to the previous level's file. Put all new
   entries in `PublicAPI.Unshipped.txt` (step 4).
8. **`src/Mono.Android/metadata`**: add the per-level lines after the previous level's lines.
   The file name is `api-<platform ID>.xml.in`; `api-since` is the API level:
   ```xml
   <attr api-since="38.0" path="/api/package/interface[contains(@merge.SourceFile,'api-38.0.xml.in')]" name="no-alternatives">true</attr>
   …
   <attr api-since="38.0" path="/api//*[contains(@merge.SourceFile,'api-38.0.xml.in')]" name="api-since">38.0</attr>
   ```
   - Change **both** the `api-since` value and the `api-NN.xml.in` file name. In #14107, a
     copied line still selected `api-37.2.xml.in`. This gave the 37.2 members the wrong
     availability.
   - There are two `no-alternatives` forms. The api-merge tool puts `merge.SourceFile` on a
     new package node, and on a new interface in an existing package. Add each form that
     matches the generated profile (step 3), and omit a form that matches nothing, because a
     rule that matches no nodes fails the build with `BG8A04`:
     - Package form, for interfaces in new packages:
       `/api/package[contains(@merge.SourceFile,'api-38.0.xml.in')]/interface`. API-38.0 Beta 1
       has no new packages, so #14107 has this form only in a comment.
     - Interface form, for new interfaces in existing packages (shown above).

     If you add this rule before step 3, check it again after step 3.
9. **`tests/MSBuildDeviceIntegration/Tests/InstallAndRunTests.cs`**: in
   `GetDotNetInstallAndRunLatestAPILevelData`, change the unstable row to the new version
   (`>= new Version (38, 0)` and `IsAndroidVersionAtLeast (38, 0)`). Use a member that is new
   in this level; get it from `PublicAPI.Unshipped.txt`. #14107 used
   `TelecomManager.ActionPhoneAccountChanged`. Keep `enablePreviewFeatures` set to `true` for
   the unstable row, because the preview assembly has `[RequiresPreviewFeatures]`.

## 3. Generate the profiles

`ParamApiLevel` is the platform ID:

```bash
./dotnet-local.sh build src/androidsdk/androidsdk.csproj -p:AndroidSdkPlatforms=all
./dotnet-local.sh build build-tools/create-android-api/create-android-api.csproj -t:GenerateParamsFile -p:ParamApiLevel=38.0
./dotnet-local.sh build build-tools/create-android-api/create-android-api.csproj -t:GenerateApiDescription
```

On Windows, use `dotnet-local.cmd` with the same arguments. Install the platform with
`androidsdk.csproj`, not with `sdkmanager`: profile generation checks the extraction stamp
that `androidsdk.csproj` writes. The commands write
`src/Mono.Android/Profiles/api-<platform ID>.params.txt` and the profile of the `<Outputs>`
level in `merge-configuration.xml`, `src/Mono.Android/Profiles/api-<platform ID>.xml`.

**Replace the local paths in `api-<platform ID>.xml`.** The generator writes absolute paths in
the `merge.SourceFile` values. The committed form is `..\..\bin\BuildDebug\api\`. These
commands keep the line endings and the UTF-8 BOM, and you can run them more than one time.

```bash
perl -pi -e 's{merge\.SourceFile="[^"]*?bin[\\/]Build\w+[\\/]api[\\/]}{merge.SourceFile="..\\..\\bin\\BuildDebug\\api\\}g' src/Mono.Android/Profiles/api-38.0.xml
# Must print 0:
perl -ne '$n++ if /merge\.SourceFile="(?!\.\.\\\.\.\\bin\\BuildDebug\\api\\)/; END { print $n+0, "\n" }' src/Mono.Android/Profiles/api-38.0.xml
```

```powershell
$f = 'src/Mono.Android/Profiles/api-38.0.xml'
$t = [IO.File]::ReadAllText($f)
$t = [regex]::Replace($t, 'merge\.SourceFile="[^"]*?bin[\\/]Build\w+[\\/]api[\\/]', 'merge.SourceFile="..\..\bin\BuildDebug\api\')
[IO.File]::WriteAllText($f, $t, [Text.UTF8Encoding]::new($true))
# Must print 0:
(Select-String -Path $f -Pattern 'merge\.SourceFile="(?!\.\.\\\.\.\\bin\\BuildDebug\\api\\)').Count
```

Keep the UTF-8 BOM that the generator writes. All other profiles have it. The Beta 1
`api-38.0.xml` did not have it, so the first line of the diff can change.

**Compare the availability with the previous profile.** Existing members must usually keep
their `merge.SourceFile` level. A new `removed-since` means that the member is not in the new
`android.jar`; confirm this in the new SDK and in Google's API diff before you accept it.
Generate the profile again after each change to `AndroidPlatformPackages.props`, also when
the change comes from a merge of `main`.

Do not assume `deprecated-since` is stale just because a later profile has
`deprecated="not deprecated"`. Check `map.csv` and the generated C# attributes:
for enumified fields with the `remove` action, dropping `deprecated-since` changes
`ObsoletedOSPlatform` into `[Obsolete(..., error: true)]`. API-38.0 Beta 2 retains
`deprecated-since="35"` on the two `ComponentCallbacks2` trim-memory constants to avoid
turning their platform warning into a compile error.

**Fix the API-28 fields after each generation.** The pinned `android-28` platform has six
fields that API 29 does not have, so the merged profile marks them `merge.SourceFile="…api-28.xml.in"`
`removed-since="29"`. A new generation does not correct them; #14107 (`9eeccc2a01`) and
API-38.0 Beta 2 fixed them by hand:

| Field | Fix |
|---|---|
| `Layout.Alignment.ALIGN_LEFT`, `Layout.Alignment.ALIGN_RIGHT`, `TextUtils.TruncateAt.END_SMALL`, `DateFormat.BooleanAttribute.PARSE_PARTIAL_MATCH` | Delete the `<field>` line |
| `RelativeDateTimeFormatter.AbsoluteUnit.QUARTER`, `RelativeDateTimeFormatter.RelativeUnit.QUARTERS` | Replace the line with the line from the previous profile (`api-31`, `api-37.0`, without `removed-since`) |

Remove only the API-28 entries. Other legitimate `removed-since="29"` entries can remain,
and another API level can contain a field with the same name. Check that the four removed
fields no longer have an entry sourced from `api-28.xml.in` and marked `removed-since="29"`;
check that `QUARTER` and `QUARTERS` retain their earlier source levels.

Keep removed package and type entries in the profile so their bindings remain available
for earlier Android versions. `api-merge` marks removed members, but does not mark removed
types. Compare Google's class diff with the profile and add `removed-since="<level>"` to
each removed class, interface, enum, or annotation. Mark nested type nodes individually;
removal metadata on an enclosing type does not apply to them. Do not mark package nodes or
types that remain in the new SDK.

For Beta 2, Google's class diff lists 150 removed types. Mark the types removed from the
eight removed `android.adservices.*` packages and the 13 removed types in
`android.adservices.common`. `AdServicesVersion`, `AdServicesPermissions`, and
`AdServicesOutcomeReceiver` remain and must not be marked. `api-merge` marks the five
removed `AdServicesPermissions` fields.

## 4. Build the binding and fix the errors

```bash
./dotnet-local.sh build -bl src/Mono.Android/Mono.Android.csproj -p:AndroidApiLevel=38.0 -p:AndroidPlatformId=38.0 -p:AndroidFrameworkVersion=v17.99 -p:IsUnstableVersion=true -p:RunAnalyzersDuringBuild=true
```

- Set **all four** level properties. `AndroidApiLevel` selects the `PublicAPI/API-<level>`
  files, and `AndroidPlatformId` selects `Profiles/api-<platform ID>.xml`. If
  `AndroidPlatformId` is missing, the generator uses the XML of the stable level.
- `-p:RunAnalyzersDuringBuild=true` is necessary. Local builds skip the PublicAPI analyzers by
  default, but CI runs them (`src/Mono.Android/Mono.Android.csproj`).
- The binding build prefers `platforms/android-<platform ID>/data/annotations.zip` and falls
  back to `platform-tools/api/annotations.zip` if the platform ZIP is absent
  (`Mono.Android.targets`). Step 3 installs the preview locally, but the CI solution build
  defaults to stable platforms. `DefaultTestSdkPlatforms` installs the preview in test jobs,
  which use prebuilt packs. If nullability differs, check which ZIP the binding build used
  and verify the API contract against Android's documentation.

Fix generator and compiler errors in `src/Mono.Android/metadata`. Use `partial` C# classes
only when metadata cannot do the fix. Put `api-since="<level>"` on new rules. #14107 needed
these fixes:

- `CS0549` (a new `protected` method in a `sealed` type): `remove-node` with
  `class[@final='true']/method[@visibility='protected']` in the affected package.
- Incorrect nullability in the Android annotations: set `return-not-null` to `false`. Compare
  with the Android reference documentation. For example, `Class.getEnumConstants()` can
  return null.
- New packages: make sure that the namespaces are PascalCase (see HowToAddNewApiLevel.md).

API-38.0 Beta 2 needed this fix:

- `CS0102` (`…Implementor already contains a definition for 'OnXxxHandler'`): a new default
  listener method can collide with an existing method's generated handler field. Setting
  `eventName` to empty suppresses only that method's event-handler plumbing; it does not
  remove the interface method overload. For `MemoryBudgetManager.OnOverBudgetListener`,
  keep `OnOverBudget(OverBudgetEvent)` bound and suppress its event handler. The registration
  methods take `Looper` before the listener, so the manager has no generated event to rename.
  If a listener connector does generate an event and the new callback should have one, give
  the callback a distinct `managedName` to avoid a handler-field collision, set `eventName`
  only if the generated event needs a specific name, and verify the generated C#.

Then update `src/Mono.Android/PublicAPI/API-<level>/PublicAPI.Unshipped.txt`:

- `RS0016` (the API is not in the baseline): the text in `Symbol '<text>' is not part of the
  declared public API` is the baseline line. Each error appears two times in the build
  output, so remove duplicates. Insert the lines after `#nullable enable`:
  ```bash
  ./dotnet-local.sh build src/Mono.Android/Mono.Android.csproj <level properties> -p:RunAnalyzersDuringBuild=true > build.log
  grep -o "error RS0016: Symbol '.*' is not part of the declared public API" build.log \
    | sed -E "s/^error RS0016: Symbol '(.*)' is not part of the declared public API$/\1/" | sort -u > new-api.txt
  ```
  Do not use the analyzer code fix (`dotnet format analyzers … --diagnostics RS0016`). For
  API-38.0 Beta 2, it added 44 of 535 lines and changed generated files in `obj/…/mcw`.
- `RS0017` (the baseline has an API that the build does not have): if the signature is in
  `PublicAPI.Shipped.txt`, add `*REMOVED*` followed by the exact text from the error. If the
  signature is only in `Unshipped` (for example, an API from an earlier beta that Google
  removed), delete the line.
  Before you add `*REMOVED*`, find out why the API changed. An unexpected removal can show a
  profile or metadata problem (see step 3).
- Build again until there are no errors. Make sure that `Csc` ran; touch the `Unshipped` file
  if the build was incremental.

If ApiCompat reports breaks, fix them with metadata, or record the accepted breaks as the
"ApiCompat" section of HowToAddNewApiLevel.md describes.

## 5. Later beta of an existing preview level

1. Change `Include` and `Hash` of the level's existing `_PlatformPackage` (step 1 gives the
   values). Copy the revision from the manifest; it can change (Beta 2 is
   `platform-38.0-beta2_r02`).
2. Do step 3 again: install, generate both profiles, replace the paths, fix the API-28
   fields, and compare the availability with the previous beta's profile. `GenerateApiDescription` writes only the `<Outputs>` levels of
   `merge-configuration.xml`, and copies every `bin/Build*/api/*.xml` file to `Profiles/`.
   If a newer preview level is the only output, add an `<Outputs>` entry for this level (in
   ascending `LastLevel` order), and replace the local paths in both profiles.
3. Check the `no-alternatives` rules of step 2.8 against the new profile. Then do step 4
   again: remove the baseline entries for APIs that Google removed, and add the new ones.
4. Make sure that the member in the test of step 2.9 is still in the new beta. The test
   compiles it into the app, so a removed member fails the build. Replace it if necessary.
5. Do step 7.

Usually, no other files change.

## 6. After a merge of `main`

CI builds the PR merged into `main`. When `main` adds public API, it changes only the
`PublicAPI.Unshipped.txt` files of the levels that `main` has. Find these additions and add
them to the new level's `Unshipped` file:

```bash
git diff <old-merge-base> origin/main -- src/Mono.Android/PublicAPI/API-<previous-level>/PublicAPI.Unshipped.txt
```

Then do the step 4 build again. If the merge changed `AndroidPlatformPackages.props`, also
do step 3 again.

## 7. Validate and open the PR

- The step 4 build completes with 0 errors.
- `git diff --check` passes, and the path check in step 3 prints 0.
- `git diff --no-index src/Mono.Android/PublicAPI/API-<previous-level>/PublicAPI.Shipped.txt src/Mono.Android/PublicAPI/API-<level>/PublicAPI.Shipped.txt`
  shows no difference.
- Build the full SDK (`local-build` skill) to build all registered levels and create the new
  reference pack. Then run `DotNetInstallAndRunLatestAPILevel` on a device (`tests` and
  `android-devices` skills).

Follow the `pull-request` skill. As #14107 did, link Google's release notes and the API diff
report (`https://developer.android.com/sdk/api_diff/<letter>-beta<N>`), and list each
metadata fix with the error that it fixes.
