using System.IO;
using Microsoft.Build.Framework;

namespace Microsoft.Android.Tasks;

[MSBuildMultiThreadableTask]
public class GenerateTypeMapMemberProguardConfiguration : GenerateTypeMapProguardConfiguration
{
	public override string TaskPrefix => "GTMMPC";

	protected override void WriteHeader (TextWriter writer)
	{
		// Older bindings look up inherited interface fields through the child interface's class.
		writer.WriteLine ("-keepclasseswithmembers,allowobfuscation interface * { public static <fields>; }");
		writer.WriteLine ("-keepclassmembers,includedescriptorclasses interface * { public static <fields>; }");
		// Java callable wrappers declare private [Export] methods, which JNI can call by name.
		writer.WriteLine ("-keepclassmembers,includedescriptorclasses class * implements net.dot.android.IGCUserPeer { private <methods>; }");
	}

	// Managed bindings and Java callable wrappers reach only public, protected, and native members by name.
	protected override void WriteClassRule (TextWriter writer, string name)
	{
		writer.WriteLine ($"-keepclassmembers,includedescriptorclasses class {name} {{ public protected *; native <methods>; }}");
		writer.WriteLine ($"-keepclassmembers,includedescriptorclasses interface {name} {{ public protected *; native <methods>; }}");
	}
}
