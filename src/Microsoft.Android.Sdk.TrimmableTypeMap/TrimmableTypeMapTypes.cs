using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

public record TrimmableTypeMapResult (
	IReadOnlyList<GeneratedAssembly> GeneratedAssemblies,
	IReadOnlyList<GeneratedJavaSource> GeneratedJavaSources,
	IReadOnlyList<JavaPeerInfo> AllPeers,
	GeneratedManifest? Manifest = null,
	IReadOnlyList<string>? ApplicationRegistrationTypes = null)
{
	/// <summary>
	/// Java class names (dot-separated) of Application/Instrumentation types
	/// that need deferred <c>Runtime.registerNatives()</c> calls in
	/// <c>ApplicationRegistration.registerApplications()</c>.
	/// </summary>
	public IReadOnlyList<string> ApplicationRegistrationTypes { get; init; } =
		ApplicationRegistrationTypes ?? [];
}

/// <summary>
/// A generated typemap assembly. <paramref name="Content"/> is a read-only, seekable stream
/// positioned at the start of the serialised PE image; callers own it and should dispose it.
/// </summary>
/// <remarks>
/// <paramref name="Content"/> is deliberately typed as <see cref="Stream"/> rather than
/// <see cref="MemoryStream"/>: the emitter hands back a view over the buffers the PE serialiser
/// already produced, so the image is never copied into a second contiguous buffer. Consumers
/// should treat it as a forward-reading stream — hash it, rewind, and copy it — rather than
/// reaching for <see cref="MemoryStream"/> members such as <c>ToArray</c> or <c>GetBuffer</c>.
/// This assembly is build-time SDK infrastructure rather than a library third parties compile
/// against, and the in-tree consumer (<c>GenerateTrimmableTypeMap</c>) only ever streams the
/// content to disk, so the narrowed member surface is an intentional trade for the removed copy.
/// </remarks>
public record GeneratedAssembly (string Name, Stream Content);

public record GeneratedJavaSource (string RelativePath, string Content);

/// <summary>
/// The in-memory result of manifest generation: the application document and
/// any additional runtime provider class names to generate.
/// </summary>
/// <param name="DelegateAppComponentFactoryJavaName">
/// The factory that our <c>AppComponentFactory</c> replaced in the manifest and delegates to, if any.
/// </param>
public record GeneratedManifest (XDocument Document, string[] AdditionalProviderSources, string? DelegateAppComponentFactoryJavaName = null);

/// <summary>
/// Configuration values for manifest generation. Passed from MSBuild properties.
/// </summary>
public record ManifestConfig (
	string PackageName,
	string? ApplicationLabel = null,
	string? VersionCode = null,
	string? VersionName = null,
	string? AndroidApiLevel = null,
	string? SupportedOSPlatformVersion = null,
	string? RuntimeProviderJavaName = null,
	string? AppComponentFactoryJavaName = null,
	bool Debug = false,
	bool NeedsInternet = false,
	bool EmbedAssemblies = false,
	IReadOnlyList<string>? ManifestPlaceholders = null,
	string? ApplicationJavaClass = null,
	IReadOnlyList<string>? LibraryManifestPaths = null,
	IReadOnlyList<string>? ManifestOverlayPaths = null);
