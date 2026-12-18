# Android benchmarks

This instrumentation-only app runs BenchmarkDotNet in-process on an Android
device. It has no activity.

The project opts into caller-unsafe memory safety rules with
`MemorySafetyRulesVersion=2` and the preview C# compiler. Benchmark entry points
remain safe to invoke; JNI argument buffers are scoped to synchronous calls, and
setup/cleanup own the Java references used by those calls.

Run every benchmark:

```sh
./dotnet-local.sh run --project tests/Android.Benchmarks/Android.Benchmarks.csproj -c Release
```

Filter benchmarks by passing BenchmarkDotNet's `--filter` argument:

```sh
./dotnet-local.sh run --project tests/Android.Benchmarks/Android.Benchmarks.csproj -c Release -- --filter '*JniMethodInfoBenchmarks*'
```

The instrumentation result reports the on-device artifacts directory. Results
are also streamed through logcat by `dotnet run`.

## Writing benchmarks

Make each `[Benchmark]` method one call to the API under test. BenchmarkDotNet
already invokes it many times per iteration, so don't add loops or
`OperationsPerInvoke`: per-call costs such as a gref or a class lookup would be
divided across the loop and show up as fractions such as `0.01 Grefs created/op`.
Use fixed inputs and keep state constant across calls, for example by replacing
an existing entry rather than adding one: a collection that grows during an
iteration makes later calls measure a larger collection and its resizes. When a
call must consume an input, give every invocation an equivalent one: create one
input per invocation in an `[IterationSetup]` and release them in an
`[IterationCleanup]`, both wrapped in `AndroidMemoryDiagnoser.ExcludeFromCounts ()`,
with an explicit `[InvocationCount]`, as `PeerLookupBenchmarks` does.

## Memory diagnoser

Every benchmark also runs once more under `AndroidMemoryDiagnoser`. Its timings
are discarded, and it adds these per-operation columns. Columns that are zero
for every benchmark are hidden.

| Column | Source |
|---|---|
| `Java allocs/op`, `Java alloc/op` | ART allocation counting (`Debug.StartAllocCounting ()`) |
| `Grefs created/op`, `Grefs deleted/op`, `Weak grefs created/op`, `Weak grefs deleted/op` | `Microsoft.Android.Runtime` JNI reference events, excluding GC bridge conversions; a peer the GC collected counts as a deleted gref |
| `Native allocs/op`, `Native alloc/op`, `Native frees/op` | malloc-family calls on the benchmark thread, counted by bionic malloc hooks |
| `Java retained/op`, `Grefs retained/op`, `Weak grefs retained/op`, `Native retained/op` | Growth of the Java heap, live JNI references, and `mallinfo` bytes, each measured after full managed and Java collections |
| `Bridge peers retained/op` | Net change in registered managed Java peers (`ValueManager.GetSurfacedPeers ()`), measured after the same collections |

Allocation counts cover only the actual workload iterations. BenchmarkDotNet
runs `[IterationSetup]` and `[IterationCleanup]` inside those iterations, so
callbacks that allocate or create or release references must wrap their work in
`using var _ = AndroidMemoryDiagnoser.ExcludeFromCounts ();`. Otherwise the
diagnoser omits the allocation and reference counts for that benchmark. A nonzero
`Grefs retained/op` means that references outlive the benchmark and are not
released by the GC: either the benchmark keeps them on purpose or they leak.
The bridge peer column is a process-wide snapshot delta, not the number of
peers created or processed during a GC. A raw JNI global reference can outlive
the benchmark without registering a managed peer.
`AndroidMemoryDiagnoserControlBenchmarks` shows the expected values for known
amounts of work and the noise floor of each column.

The native allocation columns need malloc hooks (API 28+), which require a
rooted emulator or `userdebug` device. Enable them before running:

```sh
adb root
adb shell setprop wrap.net.dot.android.benchmarks '"LIBC_HOOKS_ENABLE=1"'
```

The hooks stay installed for the whole process, so every native allocation in
the timed runs also goes through them. Take timings from runs without hooks.

Building the app needs the Android NDK to compile `native/jni/malloc-hooks.c`.
The JNI reference columns need `EventSourceSupport=true`, which the project sets.

## Console projects

Generate a file-based benchmark app with the .NET 12 Android workload:

```sh
dotnet new android-benchmark -n Benchmarks
dotnet run --file Benchmarks.cs -c Release
```

The template selects CoreCLR and BenchmarkDotNet's in-process runner. Use
`android-console` instead for a plain file-based console app.

With CoreCLR, a normal C# console project can run BenchmarkDotNet on Android
without an activity, manifest, or custom instrumentation. Keep `OutputType=Exe`,
target `net12.0-android`, and reference BenchmarkDotNet:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net12.0-android</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="BenchmarkDotNet" Version="0.15.8" />
  </ItemGroup>
</Project>
```

Use the direct runner and opt into in-process execution:

```csharp
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

BenchmarkRunner.Run<SampleBenchmarks> ();

[InProcess]
public class SampleBenchmarks
{
	[Benchmark]
	public int Sum ()
	{
		int total = 0;
		for (int i = 0; i < 1000; i++)
			total += i;
		return total;
	}
}
```

Run with `dotnet run -c Release`. When using this repository's local SDK, run
`./dotnet-local.sh run --project <path-to-project> -c Release` instead.
Benchmark progress and the summary stream to the terminal, but the report files
are **not** copied to the host. The default CSV, Markdown, and HTML reports stay
in the app's private `files/BenchmarkDotNet.Artifacts/results` directory on the
device; retrieve them manually with `adb` (using `run-as` for the app's private
directory).
Unhandled exceptions return Android's Unix crash exit code, 134, including when
`dotnet run` is invoked from Windows.

For a file-based app, prepend these directives to the C# source. File-based apps
default to NativeAOT, so opt out to use the JIT-based in-process runner:

```csharp
#:property TargetFramework=net12.0-android
#:property RootNamespace=BenchmarksApp
#:property PublishAot=false
#:package BenchmarkDotNet@0.15.*
```

The explicit root namespace avoids collisions between the benchmark class and
Android's generated resource namespace when the file has the same name.

BenchmarkDotNet 0.15.x's `BenchmarkSwitcher` subscribes to
`Console.CancelKeyPress`, which throws `PlatformNotSupportedException` on
Android. Use `BenchmarkRunner.Run<T> ()` without its optional `args` argument;
passing `args` also creates a switcher. `[InProcess]` uses Reflection.Emit, so
this example is not suitable for NativeAOT.
