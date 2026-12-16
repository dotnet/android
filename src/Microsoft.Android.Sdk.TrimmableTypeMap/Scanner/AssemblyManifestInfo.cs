using System;
using System.Collections.Generic;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

internal sealed class AssemblyManifestInfo
{
	public List<PermissionInfo> Permissions { get; } = [];
	public List<PermissionGroupInfo> PermissionGroups { get; } = [];
	public List<PermissionTreeInfo> PermissionTrees { get; } = [];
	public List<UsesPermissionInfo> UsesPermissions { get; } = [];
	public List<UsesFeatureInfo> UsesFeatures { get; } = [];
	public List<UsesLibraryInfo> UsesLibraries { get; } = [];
	public List<UsesConfigurationInfo> UsesConfigurations { get; } = [];
	public List<MetaDataInfo> MetaData { get; } = [];
	public List<PropertyInfo> Properties { get; } = [];
	public List<InstrumentationInfo> Instrumentations { get; } = [];
	public List<SupportsGLTextureInfo> SupportsGLTextures { get; } = [];

	public int ApplicationAttributeCount { get; set; }
	public Dictionary<string, object?>? ApplicationProperties { get; set; }

	/// <summary>
	/// Appends another assembly's attributes, as if they had been scanned into this instance.
	/// </summary>
	public void Append (AssemblyManifestInfo other)
	{
		Permissions.AddRange (other.Permissions);
		PermissionGroups.AddRange (other.PermissionGroups);
		PermissionTrees.AddRange (other.PermissionTrees);
		UsesPermissions.AddRange (other.UsesPermissions);
		UsesFeatures.AddRange (other.UsesFeatures);
		UsesLibraries.AddRange (other.UsesLibraries);
		UsesConfigurations.AddRange (other.UsesConfigurations);
		MetaData.AddRange (other.MetaData);
		Properties.AddRange (other.Properties);
		Instrumentations.AddRange (other.Instrumentations);
		SupportsGLTextures.AddRange (other.SupportsGLTextures);
		ApplicationAttributeCount += other.ApplicationAttributeCount;
		if (other.ApplicationProperties is not null) {
			ApplicationProperties ??= new Dictionary<string, object?> (StringComparer.Ordinal);
			foreach (var kvp in other.ApplicationProperties) {
				ApplicationProperties [kvp.Key] = kvp.Value;
			}
		}
	}
}
