using BenchmarkDotNet.Running;
using Xamarin.Android.Tools.Benchmarks;

if (args is ["--typemap-snapshot", var directory]) {
	var benchmark = new TrimmableTypeMapBenchmarks ();
	try {
		benchmark.Setup ();
		benchmark.WriteSnapshot (directory);
	} finally {
		benchmark.Cleanup ();
	}
	return;
}

BenchmarkSwitcher.FromAssembly (typeof (Program).Assembly).Run (args);
