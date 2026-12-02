using System;
using System.Diagnostics.CodeAnalysis;

namespace Java.Interop
{
	static class RuntimeFeature
	{
		const bool ManagedPeerNativeRegistrationEnabledByDefault = true;
		const bool JniRemappingEnabledByDefault = false;
		const string FeatureSwitchPrefix = "Java.Interop.RuntimeFeature.";

		[FeatureSwitchDefinition ($"{FeatureSwitchPrefix}{nameof (ManagedPeerNativeRegistration)}")]
		[FeatureGuard (typeof (RequiresUnreferencedCodeAttribute))]
		internal static bool ManagedPeerNativeRegistration { get; } =
			AppContext.TryGetSwitch ($"{FeatureSwitchPrefix}{nameof (ManagedPeerNativeRegistration)}", out bool isEnabled)
				? isEnabled
				: ManagedPeerNativeRegistrationEnabledByDefault;

		[FeatureSwitchDefinition ($"{FeatureSwitchPrefix}{nameof (JniRemapping)}")]
		internal static bool JniRemapping { get; } =
			AppContext.TryGetSwitch ($"{FeatureSwitchPrefix}{nameof (JniRemapping)}", out bool isEnabled)
				? isEnabled
				: JniRemappingEnabledByDefault;
	}
}
