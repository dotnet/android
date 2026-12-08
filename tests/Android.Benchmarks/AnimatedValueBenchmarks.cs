using Android.Animation;
using BenchmarkDotNet.Attributes;
using Java.Interop;

namespace Xamarin.Android.Benchmarks;

[MemoryDiagnoser]
[InvocationCount (OperationsPerIteration)]
[WarmupCount (40)]
[IterationCount (20)]
public class AnimatedValueBenchmarks
{
	const int OperationsPerIteration = 4096;
	const float Fraction = 0.375f;

	readonly ValueAnimator [] animators = new ValueAnimator [OperationsPerIteration];
	readonly Java.Lang.Object? [] peers = new Java.Lang.Object? [OperationsPerIteration];
	int index;

	[GlobalSetup]
	public void Setup ()
	{
		for (int i = 0; i < animators.Length; i++) {
			animators [i] = ValueAnimator.OfFloat (0f, 1f)
				?? throw new InvalidOperationException ("Could not create the animator.");
		}

		var animator = animators [0];
		animator.SetCurrentFraction (Fraction);
		using var value = animator.AnimatedValue
			?? throw new InvalidOperationException ("The animated value is null.");
		if ((double) value != animator.GetAnimatedFloatValue () ||
				(double) value != animator.AnimatedFraction) {
			throw new InvalidOperationException ("The benchmark paths must return the same value.");
		}
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		ReleasePeers ();
		foreach (var animator in animators)
			animator?.Dispose ();
	}

	[IterationSetup]
	public void ResetValues ()
	{
		index = 0;
		// Each read gets a fresh Java Float, as it would on a new animation frame.
		foreach (var animator in animators) {
			animator.SetCurrentFraction (Fraction);
			AssertNoPeer (animator);
		}
	}

	[IterationCleanup]
	public void ReleasePeers ()
	{
		bool duplicate = false;
		if (peers [0] != null) {
			var distinctPeers = new HashSet<Java.Lang.Object> (ReferenceEqualityComparer.Instance);
			for (int i = 0; i < index; i++) {
				var peer = peers [i];
				if (peer == null || !distinctPeers.Add (peer))
					duplicate = true;
			}
		}
		for (int i = 0; i < peers.Length; i++) {
			peers [i]?.Dispose ();
			peers [i] = null;
		}
		if (duplicate)
			throw new InvalidOperationException ("Each animated value must create a distinct managed peer.");
	}

	[Benchmark (Baseline = true)]
	public double AnimatedValue ()
	{
		var value = animators [index].AnimatedValue
			?? throw new InvalidOperationException ("The animated value is null.");
		peers [index++] = value;
		return (double) value;
	}

	[Benchmark]
	public double PeerlessValue ()
	{
		return animators [index++].GetAnimatedFloatValue ();
	}

	[Benchmark]
	public double AnimatedFraction ()
	{
		return animators [index++].AnimatedFraction;
	}

	static void AssertNoPeer (ValueAnimator animator)
	{
		unsafe {
			// SAFETY: the peer-members wrapper retains animator, and the local result is disposed below.
			var reference = animator.JniPeerMembers.InstanceMethods.InvokeVirtualObjectMethod (
				"getAnimatedValue.()Ljava/lang/Object;", animator, null);
			try {
				if (!reference.IsValid || JniEnvironment.Runtime.ValueManager.PeekPeer (reference) != null)
					throw new InvalidOperationException ("A fresh animated value must not already have a managed peer.");
			} finally {
				JniObjectReference.Dispose (ref reference);
			}
		}
	}
}
