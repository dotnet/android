---
name: perf-measurement
description: Plans and runs dotnet/android performance comparisons (startup, runtime, APK size, build time). Use before benchmarking a change, running a before/after matrix on a device, or claiming a performance win or regression.
---

# Performance measurement

Invalid comparisons can consume substantial measurement time. Verify the artifacts and setup before starting an expensive matrix.

## Preflight (before the full run)

- [ ] **The change is in the measured artifact.** For a PR, build both variants from the PR and its base; a stock SDK says nothing about the PR. Inspect the built APK/AAB (`unzip -l`, assembly/native library contents, `_AndroidRuntime`, Release/`Optimize`). After installing, confirm the device has that APK; `dotnet test --no-build` and `-t:Install` can redeploy a different build.
- [ ] **The measured code runs.** Show the changed path or condition occurs in the variant (a log line, trace event, or counter), not only that the build succeeded.
- [ ] **Controlled comparison.** Keep unrelated inputs constant and state the intended differences (for example, runtime, SDK, app, or configuration). Don't mix managed, native, and Java outputs from different revisions. For current targets, compare CoreCLR's composite ReadyToRun (enabled by default in Release for trimmed apps) with NativeAOT only when that is the intended difference; NativeAOT is selected with `$(PublishAot)` for supported publish or optimized builds. `$(RunAOTCompilation)` is Mono-only for supported .NET 10-and-earlier targets; setting it to `true` is rejected for CoreCLR/NativeAOT, and setting it to `false` is rejected for CoreCLR. Don't use it as a current runtime comparison switch. Don't silently reuse a variant-specific input such as an MIBC profile; collect one per variant, or state why sharing it is fair.
- [ ] **Representative app.** Match the app, workload, and build settings to the claim. A trimmed Release result supports claims about that setup only; measure other configurations separately.
- [ ] **Defined metric.** Name the milestone: time to initial display (`Displayed`, `am start -W` `TotalTime`) or time to full display (`Fully drawn` after `reportFullyDrawn()`), and cold (`am start -S`) or warm launch. For size, state compressed or uncompressed bytes.
- [ ] **Pilot.** Run a few iterations of both variants to confirm the intended artifacts and code paths are active and the measurement pipeline works. Use the pilot to catch setup errors, not to require a performance difference.
- [ ] **Controlled device and durable output.** Prefer a physical Android device for performance measurements. Use an emulator for setup checks or emulator-specific questions; identify emulator results as such and don't generalize them to physical hardware. Ensure non-competing access and coordinate shared hardware (see the `android-devices` skill). Give each variant the same install and ART compilation state, and record thermal status, power saver, and animation scales. Write raw results under the session `files/` directory, not `/tmp`.

## Running

- Alternate variants (A, B, A, B) instead of running them in blocks, so device drift affects both.
- On a shared or noisy host, rerun an unchanged control to detect drift and inform uncertainty analysis. Individual-run spread alone is not a cutoff: assess uncertainty in the interleaved before/after differences, and gather more runs or report inconclusive if the effect cannot be distinguished from noise.
- Profiling builds (for example, MIBC collection or trace-enabled builds) explain causes; take timings from the final artifact. Don't add nested profile regions together.

## Methods

- Startup: `Displayed` time from `logcat` ([profiling guide](../../../Documentation/guides/profiling.md#overall-startup)).
- Runtime/GC/JNI: EventPipe via `dotnet-trace` for supported CoreCLR configurations ([tracing guide](../../../Documentation/guides/tracing.md)); flame graphs can use thread-stack sampling such as `dotnet-sampled-thread-time`, which estimates wall-clock thread time, not on-CPU time. Use a CPU-sampling profile to investigate on-CPU cost. Use a method supported by other runtimes.
- Build time: [MSBuild profiling](../../../Documentation/guides/profiling.md#msbuild-profiling).

### Microbenchmarks

Use BenchmarkDotNet for isolated managed or JNI operations, not app startup or end-to-end UI claims. For a focused experiment, use a minimal instrumentation-only APK with the benchmark and `Instrumentation` subclass in one C# source file; no activity is needed. Reuse the in-process host pattern in [`tests/Android.Benchmarks`](../../../tests/Android.Benchmarks/README.md) rather than inventing a timing loop.

- Use `InProcessNoEmitToolchain.Instance` on Android, not BenchmarkDotNet's desktop child-process toolchain. Build an optimized APK with the intended SDK/runtime and run it on the selected physical device. This host pattern is not proof of NativeAOT compatibility; verify the chosen runtime/toolchain combination before claiming coverage.
- Filter to the affected benchmark, keep setup and cleanup outside the timed operation, and return or consume results to prevent dead-code elimination. Use `Job.Dry` only for a smoke check; measurements need warmup and repeated iterations.
- Check that the selected benchmarks produced successful reports without critical validation errors. Pull the reported on-device `BenchmarkDotNet.Artifacts` directory into the session `files/` directory, preserving raw measurements and configuration alongside the summary.

## Reporting

Give before/after with iteration count, median and spread (for example, p90), device, SDK commit, configuration, and method. If the difference is within noise, say so. Name configurations that weren't measured instead of generalizing to them.
