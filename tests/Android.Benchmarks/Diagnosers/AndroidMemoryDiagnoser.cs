using Android.OS;
using BenchmarkDotNet.Analysers;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Validators;
using Java.Interop;

namespace Xamarin.Android.Benchmarks.Diagnosers;

/// <summary>
/// Reports Java and native heap allocations, JNI global reference churn, and
/// retention of heap bytes, references, and bridge-tracked peers per operation.
/// </summary>
/// <remarks>
/// The counters are process-wide (native allocation counts are limited to the
/// benchmark thread) and instrument the runtime, so this diagnoser runs in a
/// separate diagnostic run whose timings BenchmarkDotNet discards. Values are
/// normalized by the operations of the actual workload iterations, which are
/// the only iterations between the BeforeActualRun and AfterActualRun signals.
/// Retained values compare the heaps after full managed and Java collections
/// before and after those iterations.
///
/// BenchmarkDotNet runs [IterationSetup] and [IterationCleanup] inside each
/// actual iteration, so callbacks that allocate or create references must wrap
/// their work in <see cref="ExcludeFromCounts"/>. Allocation and reference
/// counts are not reported for benchmarks with iteration callbacks that never
/// do so.
/// </remarks>
public sealed class AndroidMemoryDiagnoser : IDiagnoser
{
	public static readonly AndroidMemoryDiagnoser Default = new ();

	const string DiagnoserId = nameof (AndroidMemoryDiagnoser);
	const int CollectionRounds = 3;

	readonly JniReferenceListener jniReferences = new ();
	Snapshot before;
	NativeAllocationHooks.Stats nativeStart;
	long artBytesAllocatedStart;
	bool counting;
	bool excluding;
	int exclusions;
	uint exclusionJavaAllocCount;
	uint exclusionJavaAllocBytes;
	long exclusionArtBytesAllocated;
	long excludedJavaAllocCount;
	long excludedJavaAllocBytes;
	Results? results;
	readonly List<string> uncountedBenchmarks = [];

	AndroidMemoryDiagnoser ()
	{
	}

	public IEnumerable<string> Ids => [DiagnoserId];

	public IEnumerable<IExporter> Exporters => [];

	public IEnumerable<IAnalyser> Analysers => [];

	public RunMode GetRunMode (BenchmarkCase benchmarkCase) => RunMode.ExtraRun;

	/// <summary>
	/// Excludes the current thread's work until the returned scope is disposed
	/// from allocation and reference counts. Call from iteration callbacks.
	/// </summary>
	public static ExclusionScope ExcludeFromCounts () => Default.BeginExclusion ();

	public readonly struct ExclusionScope : IDisposable
	{
		readonly AndroidMemoryDiagnoser? diagnoser;

		internal ExclusionScope (AndroidMemoryDiagnoser diagnoser) => this.diagnoser = diagnoser;

		public void Dispose () => diagnoser?.EndExclusion ();
	}

	public void Handle (HostSignal signal, DiagnoserActionParameters parameters)
	{
		switch (signal) {
			case HostSignal.BeforeActualRun:
				results = null;
				CollectAll ();
				before = TakeLiveSnapshot ();
				StartCounting ();
				break;
			case HostSignal.AfterActualRun:
				var counted = StopCounting ();
				var descriptor = parameters.BenchmarkCase.Descriptor;
				bool hasIterationCallbacks = descriptor.IterationSetupMethod != null || descriptor.IterationCleanupMethod != null;
				results = new Results (counted, TakeLiveSnapshot (), before, CountsExcludeCallbacks: !hasIterationCallbacks || exclusions > 0);
				if (!results.CountsExcludeCallbacks)
					uncountedBenchmarks.Add (parameters.BenchmarkCase.DisplayInfo);
				break;
			case HostSignal.AfterAll:
				// AfterActualRun isn't sent when the workload throws; don't leave
				// the instrumentation enabled for the following in-process runs.
				if (counting) {
					excluding = false;
					jniReferences.Paused = false;
					StopCounting ();
				}
				break;
		}
	}

	public IEnumerable<Metric> ProcessResults (DiagnoserResults diagnoserResults)
	{
		if (results is not { } r)
			yield break;

		long operations = diagnoserResults.Measurements
			.Where (m => m.IterationMode == IterationMode.Workload && m.IterationStage == IterationStage.Actual)
			.Sum (m => m.Operations);
		if (operations <= 0)
			yield break;

		double PerOperation (double value) => value / operations;

		if (r.CountsExcludeCallbacks) {
			yield return new Metric (Descriptors.JavaAllocations, PerOperation (r.Counted.JavaAllocCount));
			yield return new Metric (Descriptors.JavaAllocatedBytes, PerOperation (r.Counted.JavaAllocBytes));
		}
		yield return new Metric (Descriptors.JavaRetainedBytes, PerOperation (r.After.JavaUsedBytes - r.Before.JavaUsedBytes));

		if (r.CountsExcludeCallbacks && jniReferences.IsAvailable) {
			yield return new Metric (Descriptors.GlobalReferencesCreated, PerOperation (r.Counted.GlobalCreated));
			yield return new Metric (Descriptors.GlobalReferencesDeleted, PerOperation (r.Counted.GlobalDeleted));
			yield return new Metric (Descriptors.WeakGlobalReferencesCreated, PerOperation (r.Counted.WeakCreated));
			yield return new Metric (Descriptors.WeakGlobalReferencesDeleted, PerOperation (r.Counted.WeakDeleted));
		}
		yield return new Metric (Descriptors.GlobalReferencesRetained, PerOperation (r.After.GlobalReferences - r.Before.GlobalReferences));
		yield return new Metric (Descriptors.WeakGlobalReferencesRetained, PerOperation (r.After.WeakGlobalReferences - r.Before.WeakGlobalReferences));
		yield return new Metric (Descriptors.BridgePeersRetained, PerOperation (r.After.BridgePeers - r.Before.BridgePeers));

		if (r.CountsExcludeCallbacks && NativeAllocationHooks.IsEnabled) {
			yield return new Metric (Descriptors.NativeAllocations, PerOperation (r.Counted.NativeAllocCount));
			yield return new Metric (Descriptors.NativeAllocatedBytes, PerOperation (r.Counted.NativeAllocBytes));
			yield return new Metric (Descriptors.NativeFrees, PerOperation (r.Counted.NativeFreeCount));
		}
		yield return new Metric (Descriptors.NativeRetainedBytes, PerOperation (r.After.NativeLiveBytes - r.Before.NativeLiveBytes));
	}

	public void DisplayResults (ILogger logger)
	{
		if (!jniReferences.IsAvailable)
			logger.WriteLineInfo ($"// {DiagnoserId}: JNI reference events are unavailable; set EventSourceSupport=true to report created and deleted references.");
		if (!NativeAllocationHooks.IsEnabled)
			logger.WriteLineInfo ($"// {DiagnoserId}: native allocation columns need malloc hooks: adb shell setprop wrap.<package> '\"LIBC_HOOKS_ENABLE=1\"'");
		else
			logger.WriteLineInfo ($"// {DiagnoserId}: malloc hooks dispatch every native allocation, including in timed runs; compare timings from runs without hooks.");
		foreach (var benchmark in uncountedBenchmarks)
			logger.WriteLineInfo ($"// {DiagnoserId}: allocation and reference counts omitted for {benchmark}: its iteration callbacks don't use ExcludeFromCounts ().");
	}

	public IEnumerable<ValidationError> Validate (ValidationParameters validationParameters) => [];

	void StartCounting ()
	{
#pragma warning disable CS0618 // Debug alloc counting is deprecated but still the only exact per-object ART counter.
		Debug.ResetAllCounts ();
		artBytesAllocatedStart = GetArtBytesAllocated ();
		Debug.StartAllocCounting ();
#pragma warning restore CS0618
		jniReferences.Start ();
		if (NativeAllocationHooks.IsEnabled)
			NativeAllocationHooks.TrackCurrentThread ();
		nativeStart = NativeAllocationHooks.IsEnabled ? NativeAllocationHooks.Read () : default;
		excluding = false;
		exclusions = 0;
		excludedJavaAllocCount = 0;
		excludedJavaAllocBytes = 0;
		counting = true;
	}

	ExclusionScope BeginExclusion ()
	{
		if (!counting || excluding)
			return default;
		excluding = true;
		exclusions++;
		jniReferences.Paused = true;
		if (NativeAllocationHooks.IsEnabled)
			NativeAllocationHooks.StopTrackingThread ();
#pragma warning disable CS0618 // See StartCounting.
		exclusionJavaAllocCount = unchecked ((uint) Debug.GlobalAllocCount);
		exclusionJavaAllocBytes = unchecked ((uint) Debug.GlobalAllocSize);
#pragma warning restore CS0618
		exclusionArtBytesAllocated = GetArtBytesAllocated ();
		return new ExclusionScope (this);
	}

	void EndExclusion ()
	{
		if (!excluding)
			return;
		// Reading the counters doesn't reset them, unlike restarting ART's
		// allocation counting, so subtract the excluded span at the end.
		// Read the runtime stat first: it allocates Java strings.
		long approximateJavaAllocBytes = GetArtBytesAllocated () - exclusionArtBytesAllocated;
#pragma warning disable CS0618 // See StartCounting.
		excludedJavaAllocCount += unchecked ((uint) Debug.GlobalAllocCount - exclusionJavaAllocCount);
		uint javaAllocBytes = unchecked ((uint) Debug.GlobalAllocSize - exclusionJavaAllocBytes);
#pragma warning restore CS0618
		excludedJavaAllocBytes += UnwrapCounter (javaAllocBytes, approximateJavaAllocBytes);
		if (NativeAllocationHooks.IsEnabled)
			NativeAllocationHooks.TrackCurrentThread ();
		jniReferences.Paused = false;
		excluding = false;
	}

	Counted StopCounting ()
	{
		counting = false;
		var native = NativeAllocationHooks.IsEnabled ? NativeAllocationHooks.Read () : default;
		if (NativeAllocationHooks.IsEnabled)
			NativeAllocationHooks.StopTrackingThread ();
#pragma warning disable CS0618 // See StartCounting.
		Debug.StopAllocCounting ();
		uint javaAllocCount = unchecked ((uint) Debug.GlobalAllocCount);
		uint javaAllocBytes = unchecked ((uint) Debug.GlobalAllocSize);
#pragma warning restore CS0618
		long approximateJavaAllocBytes = GetArtBytesAllocated () - artBytesAllocatedStart;
		// Peers the workload abandoned are deleted when collected, which for the
		// last iterations only happens now.
		jniReferences.CollectionsOnly = true;
		CollectAll ();
		jniReferences.Stop ();

		return new Counted (
			JavaAllocCount: javaAllocCount - excludedJavaAllocCount,
			JavaAllocBytes: UnwrapCounter (javaAllocBytes, approximateJavaAllocBytes) - excludedJavaAllocBytes,
			GlobalCreated: jniReferences.GlobalCreated,
			GlobalDeleted: jniReferences.GlobalDeleted,
			WeakCreated: jniReferences.WeakCreated,
			WeakDeleted: jniReferences.WeakDeleted,
			NativeAllocCount: (long) (native.ThreadAllocCount - nativeStart.ThreadAllocCount),
			NativeAllocBytes: (long) (native.ThreadAllocBytes - nativeStart.ThreadAllocBytes),
			NativeFreeCount: (long) (native.ThreadFreeCount - nativeStart.ThreadFreeCount));
	}

	static long GetArtBytesAllocated () =>
		long.TryParse (Debug.GetRuntimeStat ("art.gc.bytes-allocated"), out long value) ? value : 0;

	// ART's exact allocation counters are 32-bit and wrap within long benchmark
	// runs. The 64-bit art.gc.bytes-allocated stat is approximate (it counts
	// thread-local allocation buffers), but its error is far below 2^31 bytes,
	// so it selects the exact value with the counter's low 32 bits.
	static long UnwrapCounter (uint low32Bits, long approximate)
	{
		if (approximate <= 0)
			return low32Bits;
		return approximate + unchecked ((int) (low32Bits - (uint) approximate));
	}

	static Snapshot TakeLiveSnapshot ()
	{
		var runtime = Java.Lang.Runtime.GetRuntime ();
		long javaUsed = runtime is null ? 0 : runtime.TotalMemory () - runtime.FreeMemory ();
		runtime?.Dispose ();
		int bridgePeers = JniEnvironment.Runtime.ValueManager.GetSurfacedPeers ().Count;
		return new Snapshot (
			JavaUsedBytes: javaUsed,
			GlobalReferences: JniEnvironment.Runtime.GlobalReferenceCount,
			WeakGlobalReferences: JniEnvironment.Runtime.WeakGlobalReferenceCount,
			BridgePeers: bridgePeers,
			NativeLiveBytes: Debug.NativeHeapAllocatedSize);
	}

	static void CollectAll ()
	{
		for (int i = 0; i < CollectionRounds; i++) {
			GC.Collect ();
			GC.WaitForPendingFinalizers ();
			JniEnvironment.Runtime.ValueManager.WaitForGCBridgeProcessing ();
			Java.Lang.JavaSystem.Gc ();
			Java.Lang.JavaSystem.RunFinalization ();
		}
	}

	readonly record struct Snapshot (long JavaUsedBytes, int GlobalReferences, int WeakGlobalReferences, int BridgePeers, long NativeLiveBytes);

	readonly record struct Counted (
		long JavaAllocCount,
		long JavaAllocBytes,
		long GlobalCreated,
		long GlobalDeleted,
		long WeakCreated,
		long WeakDeleted,
		long NativeAllocCount,
		long NativeAllocBytes,
		long NativeFreeCount);

	sealed record Results (Counted Counted, Snapshot After, Snapshot Before, bool CountsExcludeCallbacks);

	static class Descriptors
	{
		public static readonly IMetricDescriptor JavaAllocations = Count ("JavaAllocations", "Java allocs/op", "Java objects allocated per operation (Debug.StartAllocCounting)", 0);
		public static readonly IMetricDescriptor JavaAllocatedBytes = Size ("JavaAllocatedBytes", "Java alloc/op", "Java heap bytes allocated per operation (Debug.StartAllocCounting)", 1);
		public static readonly IMetricDescriptor JavaRetainedBytes = Size ("JavaRetainedBytes", "Java retained/op", "Java heap growth per operation after full managed and Java collections", 2);
		public static readonly IMetricDescriptor GlobalReferencesCreated = Count ("GrefsCreated", "Grefs created/op", "JNI global references created per operation, excluding GC bridge conversions", 3);
		public static readonly IMetricDescriptor GlobalReferencesDeleted = Count ("GrefsDeleted", "Grefs deleted/op", "JNI global references deleted per operation, including peers the GC collected and excluding other GC bridge conversions", 4);
		public static readonly IMetricDescriptor GlobalReferencesRetained = Count ("GrefsRetained", "Grefs retained/op", "Growth in live JNI global references per operation after full managed and Java collections", 5);
		public static readonly IMetricDescriptor WeakGlobalReferencesCreated = Count ("WeakGrefsCreated", "Weak grefs created/op", "JNI weak global references created per operation, excluding GC bridge conversions", 6);
		public static readonly IMetricDescriptor WeakGlobalReferencesDeleted = Count ("WeakGrefsDeleted", "Weak grefs deleted/op", "JNI weak global references deleted per operation, excluding GC bridge conversions", 7);
		public static readonly IMetricDescriptor WeakGlobalReferencesRetained = Count ("WeakGrefsRetained", "Weak grefs retained/op", "Growth in live JNI weak global references per operation after full managed and Java collections", 8);
		public static readonly IMetricDescriptor BridgePeersRetained = Count ("BridgePeersRetained", "Bridge peers retained/op", "Net change in registered managed Java peers per operation after full managed and Java collections", 9);
		public static readonly IMetricDescriptor NativeAllocations = Count ("NativeAllocations", "Native allocs/op", "malloc-family allocations on the benchmark thread per operation", 10);
		public static readonly IMetricDescriptor NativeAllocatedBytes = Size ("NativeAllocatedBytes", "Native alloc/op", "malloc-family bytes requested on the benchmark thread per operation", 11);
		public static readonly IMetricDescriptor NativeFrees = Count ("NativeFrees", "Native frees/op", "Native heap blocks freed on the benchmark thread per operation", 12);
		public static readonly IMetricDescriptor NativeRetainedBytes = Size ("NativeRetainedBytes", "Native retained/op", "Growth in allocated native heap bytes (mallinfo) per operation after full managed and Java collections", 13);

		static IMetricDescriptor Count (string id, string displayName, string legend, int priority) =>
			new Descriptor (id, displayName, legend, "0.##", UnitType.Dimensionless, "", priority);

		static IMetricDescriptor Size (string id, string displayName, string legend, int priority) =>
			new Descriptor (id, displayName, legend, "0.##", UnitType.Size, "B", priority);
	}

	sealed record Descriptor (
		string Id,
		string DisplayName,
		string Legend,
		string NumberFormat,
		UnitType UnitType,
		string Unit,
		int PriorityInCategory) : IMetricDescriptor
	{
		public bool TheGreaterTheBetter => false;

		public bool GetIsAvailable (Metric metric) => metric.Value != 0;
	}
}
