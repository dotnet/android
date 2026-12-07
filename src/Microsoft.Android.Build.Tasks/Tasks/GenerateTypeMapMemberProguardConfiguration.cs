using System.IO;
using Microsoft.Build.Framework;

namespace Microsoft.Android.Tasks;

[MSBuildMultiThreadableTask]
public class GenerateTypeMapMemberProguardConfiguration : GenerateTypeMapProguardConfiguration
{
	public override string TaskPrefix => "GTMMPC";

	protected override void WriteHeader (TextWriter writer)
	{
		// Java callable wrappers declare private [Export] methods, which JNI can call by name.
		writer.WriteLine ("-keepclassmembers class * implements mono.android.IGCUserPeer { private <methods>; }");
	}

	// Managed bindings and Java callable wrappers reach only public, protected, and native members by name.
	protected override void WriteClassRule (TextWriter writer, string name)
	{
		writer.WriteLine ($"-keepclassmembers class {name} {{ public protected *; native <methods>; }}");
		writer.WriteLine ($"-keepclassmembers interface {name} {{ public protected *; native <methods>; }}");
	}
}
