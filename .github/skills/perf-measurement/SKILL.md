---
name: perf-measurement
description: Plans and runs dotnet/android performance comparisons (startup, runtime, APK size, build time). Use before benchmarking a change, running a before/after matrix on a device, or claiming a performance win or regression.
---

# Performance measurement

Invalid comparisons can consume substantial measurement time. Verify the artifacts and setup before starting an expensive matrix.

## Preflight (before the full run)

- [ ] **The change is in the measured artifact.** Inspect the built APK/AAB (`unzip -l`, assembly/native library contents, `_AndroidRuntime`, Release/`Optimize`). After installing, confirm the device has that APK; `dotnet test --no-build` and `-t:Install` can redeploy a different build.
- [ ] **The measured code runs.** Show the changed path executes in the variant (a log line, trace event, or counter), not only that the build succeeded.
- [ ] **Controlled comparison.** Keep unrelated inputs constant and state the intended differences (for example, runtime, SDK, app, or configuration). Don't mix managed, native, and Java outputs from different revisions.
- [ ] **Representative app.** Match the app, workload, and build settings to the claim. A trimmed Release result supports claims about that setup only; measure other configurations separately.
- [ ] **Pilot.** Run a few iterations of both variants to confirm the intended artifacts and code paths are active and the measurement pipeline works. Use the pilot to catch setup errors, not to require a performance difference.
- [ ] **Controlled device and durable output.** Use a device or emulator with non-competing access; coordinate access to shared hardware (see the `android-devices` skill). Write raw results under the session `files/` directory, not `/tmp`.

## Methods

- Startup: `Displayed` time from `logcat` ([profiling guide](../../../Documentation/guides/profiling.md#overall-startup)).
- Runtime/GC/JNI: EventPipe via `dotnet-trace` for supported CoreCLR configurations ([tracing guide](../../../Documentation/guides/tracing.md)); use a method supported by other runtimes.
- Build time: [MSBuild profiling](../../../Documentation/guides/profiling.md#msbuild-profiling).

## Reporting

Give before/after with iteration count, median and spread, device, SDK commit, configuration, and method. If the difference is within noise, say so. Name configurations that weren't measured instead of generalizing to them.
