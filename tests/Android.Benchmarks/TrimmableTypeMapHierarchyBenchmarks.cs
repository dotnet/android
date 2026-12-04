using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;
using Java.Interop;
using Microsoft.Android.Runtime;

namespace Xamarin.Android.Benchmarks;

// Measures the warm Java class hierarchy walk used when creating peers for Java objects.
[MemoryDiagnoser]
public class TrimmableTypeMapHierarchyBenchmarks
{
	readonly TrimmableTypeMap typeMap = GetInstance (null);
	readonly global::Android.Runtime.JavaList mappedObject = new ();
	readonly Java.Lang.Object unmappedObject;

	public TrimmableTypeMapHierarchyBenchmarks ()
	{
		// java.util.Collections$UnmodifiableRandomAccessList has three unbound classes above java.lang.Object.
		var list = Java.Util.Collections.UnmodifiableList (mappedObject) as Java.Lang.Object;
		unmappedObject = list ?? throw new InvalidOperationException ("Could not create the unmodifiable list.");
	}

	[GlobalSetup]
	public void Setup ()
	{
		if (MappedClass () is null)
			throw new InvalidOperationException ("The mapped class did not resolve.");
		if (UnmappedHierarchy ()?.TargetType != typeof (Java.Lang.Object))
			throw new InvalidOperationException ("The unmapped hierarchy did not resolve to Object.");
		if (UnmappedHierarchyInterfaceTarget () is null)
			throw new InvalidOperationException ("The interface target did not resolve.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		unmappedObject.Dispose ();
		mappedObject.Dispose ();
	}

	[Benchmark]
	public JavaPeerProxy? MappedClass ()
	{
		var proxy = GetProxyForJavaObject (typeMap, mappedObject.Handle, typeof (Java.Lang.Object));
		GC.KeepAlive (mappedObject);
		return proxy;
	}

	[Benchmark]
	public JavaPeerProxy? UnmappedHierarchy ()
	{
		var proxy = GetProxyForJavaObject (typeMap, unmappedObject.Handle, typeof (Java.Lang.Object));
		GC.KeepAlive (unmappedObject);
		return proxy;
	}

	[Benchmark]
	public JavaPeerProxy? UnmappedHierarchyInterfaceTarget ()
	{
		var proxy = GetProxyForJavaObject (typeMap, unmappedObject.Handle, typeof (Java.Util.IList));
		GC.KeepAlive (unmappedObject);
		return proxy;
	}

	[UnsafeAccessor (UnsafeAccessorKind.StaticMethod, Name = "get_Instance")]
	static safe extern TrimmableTypeMap GetInstance (TrimmableTypeMap? _);

	[UnsafeAccessor (UnsafeAccessorKind.Method, Name = "GetProxyForJavaObject")]
	static safe extern JavaPeerProxy? GetProxyForJavaObject (TrimmableTypeMap typeMap, IntPtr handle, Type? targetType);
}
