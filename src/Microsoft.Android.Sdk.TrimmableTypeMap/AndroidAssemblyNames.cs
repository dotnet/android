namespace Microsoft.Android.Sdk.TrimmableTypeMap;

public static class AndroidAssemblyNames
{
	/// <summary>The assembly that contains the Android bindings and runtime.</summary>
	public const string Bindings = "Microsoft.Android";

	/// <summary>The facade that forwards <see cref="Bindings"/> types to assemblies built against it.</summary>
	public const string BindingsFacade = "Mono.Android";

	public static bool IsBindings (string? assemblyName) =>
		assemblyName == Bindings || assemblyName == BindingsFacade;
}
