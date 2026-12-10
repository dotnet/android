using Android.Runtime;
using BenchmarkDotNet.Attributes;

namespace Xamarin.Android.Benchmarks;

[MemoryDiagnoser]
public class JniMethodInfoBenchmarks
{
	const string EncodedMember = "hashCode.()I";

	readonly Java.Lang.String peer;
	readonly Java.Interop.JniPeerMembers.JniInstanceMethods methods;
	readonly IntPtr hashCodeId, toStringId;

	public JniMethodInfoBenchmarks ()
	{
		peer = new Java.Lang.String ("benchmark");
		methods = peer.JniPeerMembers.InstanceMethods;
		hashCodeId = methods.GetMethodInfo (EncodedMember).ID;
		toStringId = methods.GetMethodInfo ("toString.()Ljava/lang/String;").ID;
	}

	[GlobalSetup]
	public void Setup ()
	{
		_ = InvokeWithStringCache ();
		_ = InvokeGeneratedBinding ();
		_ = InvokeJNIEnvForwarder ();
		InvokeJNIEnvObjectForwarder ();
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		peer.Dispose ();
	}

	[Benchmark (Baseline = true)]
	public int InvokeWithStringCache ()
	{
		// SAFETY: hashCode takes no JNI arguments, and peer remains live until Cleanup.
		return unsafe (methods.InvokeVirtualInt32Method (EncodedMember, peer, null));
	}

	[Benchmark]
	public int InvokeGeneratedBinding ()
	{
		return peer.GetHashCode ();
	}

	// Legacy bindings call JNIEnv.Call*Method with a raw method ID.
	[Benchmark]
	public int InvokeJNIEnvForwarder ()
	{
		int hashCode = JNIEnv.CallIntMethod (peer.Handle, hashCodeId);
		GC.KeepAlive (peer);
		return hashCode;
	}

	[Benchmark]
	public void InvokeJNIEnvObjectForwarder ()
	{
		IntPtr value = JNIEnv.CallObjectMethod (peer.Handle, toStringId);
		GC.KeepAlive (peer);
		JNIEnv.DeleteLocalRef (value);
	}
}
