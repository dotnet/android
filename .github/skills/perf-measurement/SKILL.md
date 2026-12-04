---
name: perf-measurement
description: Plans and runs dotnet/android performance comparisons (startup, scrolling FPS and GC pauses, runtime, APK size, build time). Use before benchmarking a change, running a before/after matrix on a device, or claiming a performance win or regression.
---

# Performance measurement

Invalid comparisons can consume substantial measurement time. Verify the artifacts and setup before starting an expensive matrix.

## Choosing the measurement

Pick the measurement that matches the claim; often a change needs both.

- **Microbenchmark** (see [Microbenchmarks](#microbenchmarks)): to compare implementations of a specific algorithm or code path, or to measure per-operation time and allocations. It isolates the change and resolves small differences, but shows the cost of that operation only, not how much it matters in an app.
- **Startup** (see [Methods](#methods)): to show real-world impact on overall app behavior. Startup time is easy to obtain and matters to users, and it captures effects a microbenchmark misses (JIT/ReadyToRun, type loading, JNI registration, I/O, native and Java initialization). It is noisy, so small per-operation wins may be undetectable; report that rather than inferring a startup gain from a microbenchmark.
- **Scrolling** (see [Scrolling: frame rate and GC pauses](#scrolling-frame-rate-and-gc-pauses)): to show steady-state runtime impact on a list or UI workload, such as frame rate and GC pauses that cause jank.

Use a microbenchmark to show that the changed code is faster or allocates less, and startup (or another end-to-end metric) to claim user-visible impact. Don't extrapolate one from the other.

## Preflight (before the full run)

- [ ] **The change is in the measured artifact.** For a PR, use the latest `main` as the default baseline and compare it with the PR; a stock SDK says nothing about the PR. When the question is compatibility or performance against the last stable release, also run a separate comparison against that release (currently .NET 11), and identify the exact revisions and SDKs for each result. Inspect the built APK/AAB (`unzip -l`, assembly/native library contents, `_AndroidRuntime`, Release/`Optimize`). After installing, confirm the device has that APK; `dotnet test --no-build` and `-t:Install` can redeploy a different build.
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
- Add `[MemoryDiagnoser]` (as the existing benchmarks do) so results include allocated bytes per operation and GC counts, and export GitHub Markdown (`MarkdownExporter.GitHub`) for reporting.
- Filter to the affected benchmark, keep setup and cleanup outside the timed operation, and return or consume results to prevent dead-code elimination. Use `Job.Dry` only for a smoke check; measurements need warmup and repeated iterations.
- Check that the selected benchmarks produced successful reports without critical validation errors. Pull the reported on-device `BenchmarkDotNet.Artifacts` directory into the session `files/` directory, preserving raw measurements and configuration alongside the summary.

### Scrolling: frame rate and GC pauses

Drive the same scripted scroll for each variant (for example, a fixed sequence of `adb -s SERIAL shell input swipe ...` commands, or UI Automator) over the same data, after the same warmup, and measure only the scroll window.

- **Frame rate:** run `adb -s SERIAL shell dumpsys gfxinfo PACKAGE reset` before the scroll and `dumpsys gfxinfo PACKAGE` after it ([reference](https://developer.android.com/topic/performance/vitals/render#gfxinfo)). Report FPS as frames rendered divided by the scroll duration, together with frame-time percentiles (p50/p90/p99) and the janky-frame count, and record the display refresh rate; an average FPS alone hides stutters, and variable-refresh displays make FPS depend on the panel mode.
- **GC pauses:** for supported CoreCLR configurations, collect a `dotnet-trace` session with the `gc-collect` profile (lightweight GC events) over the scroll window. A pause is the interval from `GCSuspendEEBegin` to the matching `GCRestartEEEnd`. Report the number of pauses, median, p99, and longest pause, and the generation of the longest pauses. Keep the `.nettrace`. Measure FPS in a separate run without tracing, or confirm tracing does not change it. Connect `dotnet-trace` as described in [Allocations, retained heap, and RSS](#allocations-retained-heap-and-rss).

### Allocations, retained heap, and RSS

These are different metrics: allocated bytes measure managed allocation traffic, a GC heap snapshot describes surviving managed objects, and RSS measures resident pages for the whole process. Lower allocations do not necessarily mean lower RSS.

For supported CoreCLR configurations, use the [Android diagnostic-port/router setup](../../../Documentation/guides/tracing.md#configuration--setup) with `EnableDiagnostics=true`. For steady-state counters or heap snapshots, use `DiagnosticSuspend=false`; suspend startup only when deliberately capturing early events. Connect host tools through `dotnet-dsrouter` (or their supported `--dsrouter android` option), not a host PID that happens to match the device PID. Verify tool/runtime support rather than assuming these workflows work on NativeAOT.

- **`dotnet-counters`: trends and totals.** Use `monitor` for exploration and `collect` with CSV/JSON output for comparisons. Select the runtime's available allocation, GC heap, collection/pause, and process working-set metrics; record names, units, and sampling interval. For cumulative allocated bytes, compare end-minus-start over the same workload and normalize by completed operations; don't subtract rate samples as though they were totals. Managed heap size and committed GC memory are not RSS. See the [tool reference](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-counters).
- **`dotnet-trace`: allocation causes and GC behavior.** Use `gc-verbose` for GC events and sampled allocations to attribute allocation pressure to types/stacks where available; sampled events are not an exact object census. Keep the `.nettrace` for analysis rather than only a converted flame graph. Check for dropped events before drawing conclusions. See the [profile reference](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-trace#dotnet-trace-collect).
- **`dotnet-gcdump`: retained managed objects.** Capture at matched workload milestones to compare surviving types, counts, sizes, and roots. Collection triggers a full GC and perturbs pauses and memory state: collect separately from timing/RSS baselines. A `.gcdump` is neither total allocated bytes nor a native/Java heap dump or RSS measurement. See the [tool reference](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-gcdump).
- **RSS: measure the Android app process.** Capture Android's RSS data, for example via `adb -s SERIAL shell dumpsys meminfo DEVICE_PID` ([reference](https://developer.android.com/tools/dumpsys#meminfo)), at the same milestone or sampling cadence for each variant. Record the device PID/process, units, and whether reporting a snapshot or sampled peak. Select an explicitly labeled RSS field where available; PSS apportions shared pages and must not be relabeled RSS. If access or OS output prevents collecting RSS, report that limitation. Whole-process RSS includes managed, native, Java, and mapped/shared pages; a GC dump cannot explain all of it.

Keep workload duration, completed operations, and warmup/idle checkpoints comparable. Save raw counters, traces, heap snapshots, and Android memory output under the session `files/` directory. Measure unprofiled timing/RSS baselines separately and disclose diagnostic overhead; do not present a post-forced-GC snapshot as ordinary steady-state memory.

## Reporting

Give before/after with iteration count, median and spread (for example, p90), device, SDK commit, configuration, and method. If the difference is within noise, say so. Name configurations that weren't measured instead of generalizing to them.

- **Microbenchmarks:** present the BenchmarkDotNet results table (GitHub Markdown export) for baseline and change, including the `[MemoryDiagnoser]` columns (`Allocated`, `Gen0`, …), with the environment header BenchmarkDotNet prints. Don't hand-copy only the means.
- **Startup:** show the per-run distributions of each variant as side-by-side boxplots on the same axis, alongside a table of iteration count, median, and p90. Keep the raw per-run values with the report.
- **Scrolling:** per variant, a table of FPS, frame-time p50/p90/p99, janky frames, and GC pause count, median, p99, and longest pause, across repeated scroll runs.
