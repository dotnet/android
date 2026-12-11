---
name: perf-measurement
description: Plans and runs dotnet/android performance comparisons (startup, scrolling FPS and GC pauses, runtime, APK size, build time). Use before benchmarking a change, running a before/after matrix on a device, or claiming a performance win or regression.
---

# Performance measurement

Invalid comparisons waste substantial measurement time. Verify artifacts and setup before an expensive matrix.

## Choosing the measurement

Pick the measurement that matches the claim; a change often needs both.

- **Microbenchmark** ([Microbenchmarks](#microbenchmarks)): compares implementations of an algorithm or code path, or measures per-operation time and allocations. It resolves small differences but doesn't show how much they matter in an app.
- **Startup** ([Methods](#methods)): shows real-world impact. It is easy to obtain, matters to users, and captures what microbenchmarks miss (JIT/ReadyToRun, type loading, JNI registration, I/O, native and Java initialization). It is noisy, so small per-operation wins may be undetectable; report that rather than inferring a startup gain from a microbenchmark.
- **Scrolling** ([Scrolling](#scrolling-frame-rate-and-gc-pauses)): shows steady-state impact on a UI workload, such as frame rate and GC pauses that cause jank.

Use a microbenchmark to show the changed code is faster or allocates less, and an end-to-end metric to claim user-visible impact. Don't extrapolate one from the other.

**Estimate the expected effect first.** Count how often the changed code runs in the target app (for example, a temporary counter in a measurement-only build) and multiply by the per-operation saving. If the result is well below pilot noise, report that instead of running a large matrix.

## Preflight (before the full run)

- [ ] **The change is in the measured artifact.** Use latest `main` as the default PR baseline; a stock SDK says nothing about the PR. To compare against the last stable release (currently .NET 11), run a separate comparison and identify exact revisions and SDKs for each result. Record `_AndroidRuntime`, `PublishAot`, `PublishReadyToRun`, `RuntimeIdentifier`, `Configuration`, and `Optimize` from the build output or binlog, and inspect the APK/AAB contents separately (`unzip -l`). After installing, confirm the device has that package; `dotnet test --no-build` and `-t:Install` can redeploy a different build.
- [ ] **The measured code runs.** Show the changed path occurs in the variant (a log line, trace event, counter, or the generated code), not only that the build succeeded. Check the baseline too: building "base" with the head branch checked out, or from stale intermediate output, gives two copies of one variant.
- [ ] **Controlled comparison.** Keep unrelated inputs constant and state the intended differences. Don't mix managed, native, and Java outputs from different revisions. Compare CoreCLR's composite ReadyToRun (the Release default for trimmed apps) with NativeAOT (`$(PublishAot)`, for publish or optimized builds) only when that is the intended difference. `$(RunAOTCompilation)` is Mono-only (.NET 10 and earlier); don't use it as a runtime switch. Collect variant-specific inputs such as MIBC profiles per variant, or state why sharing is fair. Across SDK releases, identify runtime default changes (for example, `StartupNoGCRegion`) rather than attributing them to the change.
- [ ] **Representative app.** Match the app, workload, and build settings to the claim; a trimmed Release result supports only that setup. A bare template may barely exercise the change; for MAUI, also use `dotnet new maui --sample-content`.
- [ ] **Defined metric.** Name the milestone: initial display (`Displayed`, `am start -W` `TotalTime`) or full display (`Fully drawn` after `reportFullyDrawn()`), and cold (`am start -S`) or warm launch. Keep ART compilation and cache state equivalent between variants. For size, state compressed or uncompressed bytes.
- [ ] **Pilot.** Run a few iterations of both variants to confirm the intended artifacts and code paths are active and the pipeline works, not to require a difference.
- [ ] **Controlled device and durable output.** Prefer a physical device. Use an emulator for setup checks or emulator-specific questions, and label its results as such. Coordinate shared hardware (`android-devices` skill). Record thermal status, power saver, and animation scales. Write raw results under the session `files/` directory, not `/tmp`.

## Running

- Select the device in every layer: `adb -s <serial>` and `-p:Device=<serial>` (plain `dotnet build` ignores `ADB_TARGET`). Measure the population or window the user asked for; ask before substituting another.
- Alternate variants (A, B, A, B, or randomized within each round), not blocks. Give each variant its own package name and an explicit Java activity name (JCW naming can differ between SDKs) so all stay installed and launch identically.
- Make the runner resumable: USB phones can drop off. Wait for the device, retry failures, skip completed runs, and check thermal status before each run.
- Run full solution builds that provision shared toolchains serially across SDK checkouts; parallel runs can race on the shared Android SDK. `build-tools/scripts/Prepare.proj` alone does not provision the Android SDK or NDK.
- On a noisy host, rerun an unchanged control to detect drift. Run spread is not a cutoff: pair A/B results by round, compute each B−A delta, and use a paired bootstrap interval for the median delta (or a sign-flip test when order was randomized). Keep raw paired results; gather more runs or report inconclusive if the effect is within noise.
- Take timings from the final artifact; profiling builds (MIBC collection, tracing) explain causes. Don't sum nested profile regions.

## Methods

- **Startup:** `Displayed` from `logcat` for initial display, or `Fully drawn` after `Activity.ReportFullyDrawn ()` ([profiling guide](../../../Documentation/guides/profiling.md#overall-startup)). If OS launch time and an in-app first-draw time disagree, report both and don't claim a win from one.
- **Runtime/GC/JNI:** EventPipe via `dotnet-trace` on CoreCLR and NativeAOT ([tracing guide](../../../Documentation/guides/tracing.md)). `Microsoft.Android.Runtime` events need `EventSourceSupport=true`; out-of-process collection also needs `EnableDiagnostics=true`. Verify the events arrive for the selected runtime; NativeAOT reference traces have stack limitations. `dotnet-sampled-thread-time` estimates wall-clock thread time, not on-CPU time; use `simpleperf` ([guide](../../../Documentation/guides/profiling.md#native-code-profiling)) for on-CPU cost.
- **APK/AAB size:** Keep package format, ABIs, signing, compression, and build settings identical. Report total bytes and per-entry compressed/uncompressed sizes (`unzip -lv`), installed size when relevant, and the entries that account for the difference.
- **Build time:** Time restore, clean, and incremental/no-op builds separately, interleaving variants with equal worker count, JDK, NuGet cache, and build-server state. Don't collect binlogs in timing runs ([MSBuild profiling](../../../Documentation/guides/profiling.md#msbuild-profiling)).

### Microbenchmarks

Use BenchmarkDotNet for isolated managed or JNI operations, not startup or UI claims. For a focused experiment, put the benchmark and an `Instrumentation` subclass in one C# file in an instrumentation-only APK (no activity). Reuse the in-process host pattern in [`tests/Android.Benchmarks`](../../../tests/Android.Benchmarks/README.md) rather than a hand-written timing loop.

- Use `InProcessNoEmitToolchain.Instance`, not the desktop child-process toolchain. Build optimized with the intended SDK/runtime and run on a physical device. Verify NativeAOT compatibility separately before claiming it.
- Add `[MemoryDiagnoser]` for allocated bytes and GC counts, and export `MarkdownExporter.GitHub`.
- Filter to the affected benchmark, keep setup outside the timed operation, and consume results to prevent dead-code elimination. `Job.Dry` is only a smoke check.
- Check reports succeeded without critical validation errors. Pull the on-device `BenchmarkDotNet.Artifacts` directory into the session `files/` directory.

### Scrolling: frame rate and GC pauses

- **Workload.** Model the scroll on the issue or PR scenario, with a control doing the same work without the trigger; a generic heavy list can miss the targeted path. Also time the suspect operation (for example, row bind or peer lookup) so stalls can be attributed.
- **Reproducible scroll.** Scroll from inside the app at fixed speed (for example, a `Choreographer.FrameCallback` moving N dp per frame) over lazily generated, effectively infinite data, not `adb shell input swipe`. Use a fixed warmup (5–10 s) and window (30–45 s), and confirm views are recycled. Start the window after the startup no-GC region ends: call `Activity.ReportFullyDrawn ()` after setup, or start more than 10 s after launch.
- **Frame rate.** Record frames in-app with `Window.addOnFrameMetricsAvailableListener` to a CSV, deduplicating by `INTENDED_VSYNC_TIMESTAMP` (some devices report frames twice). Report FPS (unique frames ÷ window) with the panel refresh rate, p99 frame gap, gaps over 50/100 ms, and the worst gap. `dumpsys gfxinfo` (after `reset`) and Perfetto FrameTimeline are cross-checks on physical devices; emulator jank statistics are unreliable.
- **Managed GC pauses.** On CoreCLR, collect `dotnet-trace` with the `gc-collect` profile over the window (connect as in [Allocations](#allocations-retained-heap-and-rss)). A pause runs from `GCSuspendEEBegin` to `GCRestartEEEnd`. Report count, median, p99, longest, and the generation of the longest. Keep the `.nettrace`.
- **Separate diagnostic runs.** Take FPS from untraced runs; tracing and CPU sampling perturb the workload.
- **Stalls a GC trace doesn't show.** The UI can stall much longer than the managed pause (for example, waiting on the GC bridge or a lock). Correlate frame gaps with main-thread state in [Perfetto](#perfetto-attribution-not-headline-numbers). Java's concurrent GC time is not pause time; use the logged pauses. Don't blame a function or lock without a stack or event showing it.

### Perfetto: attribution, not headline numbers

Use Perfetto to explain where frame time goes, not for reported numbers: tracing changes the workload. The notes below come from an emulator Debug CoreCLR run; verify them on a physical device and Release build before relying on them.

- **Capture.** `adb shell perfetto --txt -c - -o /data/misc/perfetto-traces/NAME.pftrace < config.pbtxt` with `duration_ms` covering startup and the window; then launch and pull. Size the buffer for the window or record that it wrapped. Analyze with `trace_processor` (SQL) or the UI; save config, queries, and trace under `files/`.
- **Config.** `linux.ftrace` with `sched/sched_switch`, `sched/sched_waking`, `task/task_newtask`, and `task/task_rename`; atrace `gfx`, `view`, `dalvik` with `atrace_apps` set to the package; `android.surfaceflinger.frametimeline`; `linux.process_stats`; `android.log`. Without `task_rename`, a process started during the trace stays `<pre-initialized>` and name filters (including `target_cmdline`) miss it.
- **Window.** Log app markers at scroll start and end and restrict queries to them; join `android_logs.utid` through `thread` to the process.
- **Frames.** Use `actual_frame_timeline_slice` durations for the app's `upid` and layer, and main-thread `Choreographer#doFrame` slices. On the emulator, nearly every frame had a `jank_type`, so use durations.
- **.NET GC.** CoreCLR emits no Perfetto GC slices. With bridge work, the GC bridge thread (unnamed, `Thread-N`) calls `java.lang.Runtime.gc ()`, visible as ART `Explicit concurrent mark compact GC`; match these to the app's GC count and check the main thread around them. Take managed pause durations from EventPipe.
- **CPU sampling.** `linux.perf` callstacks work for debuggable apps; use 100–250 Hz to avoid lost samples, keep it out of timing runs, and expect CoreCLR and JIT frames to be unsymbolized.

### Allocations, retained heap, and RSS

Allocated bytes measure allocation traffic, a GC heap snapshot describes surviving managed objects, and RSS measures the whole process's resident pages. Lower allocations don't necessarily mean lower RSS.

Use the [diagnostic-port/router setup](../../../Documentation/guides/tracing.md#configuration--setup) with `EnableDiagnostics=true`, and `DiagnosticSuspend=false` unless capturing early startup events. Connect through `dotnet-dsrouter` (or `--dsrouter android`), not a host PID that happens to match, and wait for the new process to connect; a session can attach to the previous launch. Verify tool support on NativeAOT.

- **`dotnet-counters`: trends and totals.** Use `collect` with CSV/JSON for comparisons; record metric names, units, and interval. For allocated bytes, compare end-minus-start over the same workload, normalized by operations; don't subtract rate samples. Managed heap and committed GC memory are not RSS. [Reference](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-counters).
- **`dotnet-trace`: allocation causes.** `gc-verbose` gives GC events and sampled allocations by type/stack; samples are not an exact census. Keep the `.nettrace`, check for dropped events, and check type names resolve. [Reference](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-trace#dotnet-trace-collect).
- **`dotnet-gcdump`: retained objects.** Capture at matched milestones to compare surviving types, sizes, and roots. It forces a full GC, so collect separately from timing and RSS runs, and don't present it as steady-state memory. Check `report` totals add up before ranking types; otherwise read the graph directly. [Reference](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-gcdump).
- **RSS.** Use `adb -s SERIAL shell dumpsys meminfo DEVICE_PID` ([reference](https://developer.android.com/tools/dumpsys#meminfo)) at the same milestone or cadence per variant; record PID, units, and snapshot vs. peak. PSS apportions shared pages and is not RSS. RSS includes managed, native, Java, and mapped pages; a GC dump can't explain all of it.

Keep workload duration, operations, and checkpoints comparable, save raw output under `files/`, and disclose diagnostic overhead.

### Startup allocations and GC

- Record `GC.GetTotalAllocatedBytes (precise: true)` in-app at defined milestones (for example, first draw and after settling), not in a profiler session, across interleaved launches.
- By default the runtime starts a no-GC region at launch (`StartupNoGCRegion`, 24 MB on 64-bit), ending on `Activity.ReportFullyDrawn ()`, after 10 s, or when the budget is exhausted. Until then objects aren't collected regardless of lifetime, so startup GC counts, pauses, and generations mislead; check the trace and report how the app ends the region.

## Reporting

Give before/after with iteration count, median, spread (IQR or p10–p90), device, SDK commit, configuration, and method. For paired runs, include the median B−A delta and its interval. Say when a difference is within noise, and name configurations not measured instead of generalizing.

- **Microbenchmarks:** the BenchmarkDotNet GitHub Markdown table for baseline and change, including `[MemoryDiagnoser]` columns and the environment header; don't hand-copy only means.
- **Startup:** side-by-side boxplots of per-run values on one axis, plus a table of n, median, and p10–p90. Keep the raw values.
- **Scrolling:** per variant, medians across repeated runs of FPS (with refresh rate), p99 frame gap, gaps over 50/100 ms, worst gap, GC pause count, median, p99, and longest, and the suspect operation's stalls. Include the control workload.
