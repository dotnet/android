using System;
using System.Collections.Generic;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Forwards scanner diagnostics and records them for the assembly currently being scanned,
/// so <see cref="JavaPeerScanCache"/> can replay them when that assembly's result is reused.
/// </summary>
sealed class ScanDiagnosticRecorder (ITrimmableTypeMapLogger? inner) : ITrimmableTypeMapLogger
{
	public List<Action<ITrimmableTypeMapLogger>>? Current { get; set; }

	void Log (Action<ITrimmableTypeMapLogger> log)
	{
		Current?.Add (log);
		if (inner is not null) {
			log (inner);
		}
	}

	public void LogNoJavaPeerTypesFound () => Log (l => l.LogNoJavaPeerTypesFound ());
	public void LogJavaPeerScanInfo (int assemblyCount, int peerCount) => Log (l => l.LogJavaPeerScanInfo (assemblyCount, peerCount));
	public void LogGeneratingJcwFilesInfo (int jcwPeerCount, int totalPeerCount) => Log (l => l.LogGeneratingJcwFilesInfo (jcwPeerCount, totalPeerCount));
	public void LogDeferredRegistrationTypesInfo (int typeCount) => Log (l => l.LogDeferredRegistrationTypesInfo (typeCount));
	public void LogGeneratedTypeMapAssemblyInfo (string assemblyName, int typeCount) => Log (l => l.LogGeneratedTypeMapAssemblyInfo (assemblyName, typeCount));
	public void LogGeneratedRootTypeMapInfo (int assemblyReferenceCount) => Log (l => l.LogGeneratedRootTypeMapInfo (assemblyReferenceCount));
	public void LogGeneratedTypeMapAssembliesInfo (int assemblyCount) => Log (l => l.LogGeneratedTypeMapAssembliesInfo (assemblyCount));
	public void LogGeneratedJcwFilesInfo (int sourceCount) => Log (l => l.LogGeneratedJcwFilesInfo (sourceCount));
	public void LogRootingManifestReferencedTypeInfo (string javaTypeName, string managedTypeName) => Log (l => l.LogRootingManifestReferencedTypeInfo (javaTypeName, managedTypeName));
	public void LogManifestReferencedTypeNotFoundWarning (string javaTypeName) => Log (l => l.LogManifestReferencedTypeNotFoundWarning (javaTypeName));
	public void LogActivityAliasTargetNotFoundWarning (string targetActivity) => Log (l => l.LogActivityAliasTargetNotFoundWarning (targetActivity));
	public void LogInvalidManifestPlaceholderWarning (string placeholders) => Log (l => l.LogInvalidManifestPlaceholderWarning (placeholders));
	public void LogUnresolvableJavaPeerSkippedWarning (string managedTypeName, string assemblyName, string unresolvedTypeName, string unresolvedAssemblyName, string unresolvedAssemblyPath) =>
		Log (l => l.LogUnresolvableJavaPeerSkippedWarning (managedTypeName, assemblyName, unresolvedTypeName, unresolvedAssemblyName, unresolvedAssemblyPath));
	public void LogInvalidJavaNameError (string javaName, string invalidIdentifier) => Log (l => l.LogInvalidJavaNameError (javaName, invalidIdentifier));
	public void LogDuplicateJavaTypeError (string javaName) => Log (l => l.LogDuplicateJavaTypeError (javaName));
	public void LogDuplicateJavaTypeDetailsError (string javaName, string managedTypeName) => Log (l => l.LogDuplicateJavaTypeDetailsError (javaName, managedTypeName));
	public void LogExportFieldWithParametersError () => Log (l => l.LogExportFieldWithParametersError ());
	public void LogExportOnGenericTypeError () => Log (l => l.LogExportOnGenericTypeError ());
	public void LogExportFieldOnGenericTypeError () => Log (l => l.LogExportFieldOnGenericTypeError ());
	public void LogExportFieldReturnsVoidError () => Log (l => l.LogExportFieldReturnsVoidError ());
	public void LogUnsupportedExportSignatureError (string memberName, string managedTypeName) => Log (l => l.LogUnsupportedExportSignatureError (memberName, managedTypeName));
	public void LogAmbiguousConstructorSignatureError (string managedTypeName, string jniSignature) => Log (l => l.LogAmbiguousConstructorSignatureError (managedTypeName, jniSignature));
	public void LogUnsupportedConstructorParameterTypeError (string managedTypeName, string parameterType) => Log (l => l.LogUnsupportedConstructorParameterTypeError (managedTypeName, parameterType));
	public void LogMissingBaseConstructorError (string managedTypeName, string jniSignature) => Log (l => l.LogMissingBaseConstructorError (managedTypeName, jniSignature));
	public void LogInvalidSuperArgumentsStringError (string managedTypeName, string superArgumentsString) => Log (l => l.LogInvalidSuperArgumentsStringError (managedTypeName, superArgumentsString));
	public void LogRidSpecificCallbackMetadataMismatchError (string assemblyName, string firstPath, string secondPath) => Log (l => l.LogRidSpecificCallbackMetadataMismatchError (assemblyName, firstPath, secondPath));
	public void LogCustomJavaObjectError (string managedTypeName) => Log (l => l.LogCustomJavaObjectError (managedTypeName));
	public void LogCustomJavaObjectWarning (string managedTypeName) => Log (l => l.LogCustomJavaObjectWarning (managedTypeName));
}
