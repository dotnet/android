## Trimmable typemap algorithms

Build with `dotnet build tests/Xamarin.Android.Tools.Benchmarks -c Release`.
Set `TYPEMAP_BENCHMARK_INPUTS` to a directory of input assemblies, or a text file
containing one `path|framework` entry per line (`1` denotes a framework assembly).
Paths in a list are relative to that list. Use the same ordered inputs for both
revisions. A repository-built `Mono.Android.dll`, `Java.Interop.dll`, their
framework references, and an Android test assembly provide both binding and ACW
coverage; a captured app's resolved assembly list is also supported.

```sh
export TYPEMAP_BENCHMARK_INPUTS=/absolute/path/to/inputs.txt
dotnet bin/TestRelease/Xamarin.Android.Tools.Benchmarks.dll \
  --filter '*TrimmableTypeMapBenchmarks*' --exporters json
```

Assembly bytes and PE readers are preloaded outside the measured operation.
`AssemblyIndexing` measures metadata indexing/attribute reading; `Scan` includes
indexing and cross-assembly analysis; `TypeResolution` replays the input metadata's
type references against an already populated scanner. Model building, assembly
emission, JCWs, acw-map, interfaces, and ApplicationRegistration are timed separately
with precomputed peers/models. `Pipeline` includes scanning and full generation;
`IncrementalPipeline` fingerprints assemblies but skips their emission. Neither
pipeline benchmark measures disk I/O or MSBuild task overhead.

For equivalence, run the following against each revision into **new, separate**
directories, then compare them with `diff -qr before after`. This checks typemap
DLLs (including deterministic metadata), JCWs, maps, manifest and registration
source. Benchmark setup fails on generator errors rather than timing incomplete
output. Keep framework classification, runtime version and manifest configuration
constant; the harness uses a minimal Debug API 37 manifest and .NET 12 references.

```sh
dotnet bin/TestRelease/Xamarin.Android.Tools.Benchmarks.dll --typemap-snapshot before
```

## File hashing reference results

```

BenchmarkDotNet v0.14.0, Windows 11 (10.0.26200.8246)
Intel Core i9-14900KF, 1 CPU, 32 logical and 24 physical cores
.NET SDK 10.0.202
  [Host]     : .NET 10.0.6 (10.0.626.17701), X64 RyuJIT AVX2
  DefaultJob : .NET 10.0.6 (10.0.626.17701), X64 RyuJIT AVX2


```
| Method         | Mean      | Error    | StdDev   | Allocated |
|--------------- |----------:|---------:|---------:|----------:|
| HashBytes      |  23.34 μs | 0.123 μs | 0.115 μs |      56 B |
| HashStream     |  23.07 μs | 0.075 μs | 0.070 μs |     120 B |
| HashFile       |  52.98 μs | 0.766 μs | 0.716 μs |     360 B |
| HasFileChanged | 118.44 μs | 2.285 μs | 2.138 μs |     720 B |
