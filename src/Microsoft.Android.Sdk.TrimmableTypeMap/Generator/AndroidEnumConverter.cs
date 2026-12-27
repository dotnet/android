using System;
using System.Collections.Generic;

namespace Microsoft.Android.Sdk.TrimmableTypeMap;

/// <summary>
/// Converts Android enum integer values to their XML attribute string representations.
/// Ported from ManifestDocumentElement.cs.
/// </summary>
static class AndroidEnumConverter
{
	public static string? LaunchModeToString (int value) => value switch {
		0 => "standard",
		1 => "singleTop",
		2 => "singleTask",
		3 => "singleInstance",
		4 => "singleInstancePerTask",
		_ => null,
	};

	public static string? RotationAnimationToString (int value) => value switch {
		0 => "rotate",
		1 => "crossfade",
		2 => "jumpcut",
		3 => "seamless",
		_ => null,
	};

	public static string? ScreenOrientationToString (int value, int targetSdkVersion = 0) => value switch {
		-1 => "unspecified",
		0 => "landscape",
		1 => "portrait",
		2 => "user",
		3 => "behind",
		4 => "sensor",
		5 => "nosensor",
		6 => "sensorLandscape",
		7 => targetSdkVersion < 16 ? "sensorPortait" : "sensorPortrait",
		8 => "reverseLandscape",
		9 => "reversePortrait",
		10 => "fullSensor",
		11 => "userLandscape",
		12 => "userPortrait",
		13 => "fullUser",
		14 => "locked",
		_ => null,
	};

	public static string? ConfigChangesToString (int value)
	{
		var parts = new List<string> ();
		if ((value & 0x0001) != 0) parts.Add ("mcc");
		if ((value & 0x0002) != 0) parts.Add ("mnc");
		if ((value & 0x0004) != 0) parts.Add ("locale");
		if ((value & 0x0008) != 0) parts.Add ("touchscreen");
		if ((value & 0x0010) != 0) parts.Add ("keyboard");
		if ((value & 0x0020) != 0) parts.Add ("keyboardHidden");
		if ((value & 0x0040) != 0) parts.Add ("navigation");
		if ((value & 0x0080) != 0) parts.Add ("orientation");
		if ((value & 0x0100) != 0) parts.Add ("screenLayout");
		if ((value & 0x0200) != 0) parts.Add ("uiMode");
		if ((value & 0x0400) != 0) parts.Add ("screenSize");
		if ((value & 0x0800) != 0) parts.Add ("smallestScreenSize");
		if ((value & 0x1000) != 0) parts.Add ("density");
		if ((value & 0x2000) != 0) parts.Add ("layoutDirection");
		if ((value & 0x4000) != 0) parts.Add ("colorMode");
		if ((value & 0x8000) != 0) parts.Add ("grammaticalGender");
		if ((value & 0x08000000) != 0) parts.Add ("resourcesUnused");
		if ((value & 0x10000000) != 0) parts.Add ("fontWeightAdjustment");
		if ((value & 0x40000000) != 0) parts.Add ("fontScale");
		if ((value & unchecked ((int) 0x80000000)) != 0) parts.Add ("assetsPaths");
		return parts.Count > 0 ? string.Join ("|", parts) : null;
	}

	public static string? SoftInputToString (int value)
	{
		var parts = new List<string> ();
		int state = value & 0x0f;
		int adjust = value & 0xf0;
		if (state == 0) parts.Add ("stateUnspecified");
		else if (state == 1) parts.Add ("stateUnchanged");
		else if (state == 2) parts.Add ("stateHidden");
		else if (state == 3) parts.Add ("stateAlwaysHidden");
		else if (state == 4) parts.Add ("stateVisible");
		else if (state == 5) parts.Add ("stateAlwaysVisible");
		if (adjust == 0) parts.Add ("adjustUnspecified");
		else if (adjust == 0x10) parts.Add ("adjustResize");
		else if (adjust == 0x20) parts.Add ("adjustPan");
		else if (adjust == 0x30) parts.Add ("adjustNothing");
		return parts.Count > 0 ? string.Join ("|", parts) : null;
	}

	public static string? DocumentLaunchModeToString (int value) => value switch {
		0 => "none",
		1 => "intoExisting",
		2 => "always",
		3 => "never",
		_ => null,
	};

	public static string? UiOptionsToString (int value) => value switch {
		0 => "none",
		1 => "splitActionBarWhenNarrow",
		_ => throw new ArgumentException ($"Unsupported UiOptions value '{value}'."),
	};

	public static string? RequiredContentUriPermissionToString (int value) => value switch {
		0 => "none",
		1 => "read",
		2 => "write",
		3 => "readOrWrite",
		4 => "readAndWrite",
		_ => throw new ArgumentException ($"Unsupported RequiredContentUriPermission value '{value}'."),
	};

	public static string? ApplicationCategoriesToString (int value) => value switch {
		0 => "game",
		1 => "audio",
		2 => "video",
		3 => "image",
		4 => "social",
		5 => "news",
		6 => "maps",
		7 => "productivity",
		8 => "accessibility",
		-1 => throw new ArgumentException ("Unsupported ApplicationCategories value 'Undefined'."),
		_ => throw new ArgumentException ($"Unsupported ApplicationCategories value '{value}'."),
	};

	public static string? GwpAsanToString (int value) => value switch {
		-1 => "never",
		0 => "never",
		1 => "always",
		_ => throw new ArgumentException ($"Unsupported GwpAsan value '{value}'."),
	};

	public static string? ForegroundServiceTypeToString (int value)
	{
		var parts = new List<string> ();
		if ((value & 0x00000001) != 0) parts.Add ("dataSync");
		if ((value & 0x00000002) != 0) parts.Add ("mediaPlayback");
		if ((value & 0x00000004) != 0) parts.Add ("phoneCall");
		if ((value & 0x00000008) != 0) parts.Add ("location");
		if ((value & 0x00000010) != 0) parts.Add ("connectedDevice");
		if ((value & 0x00000020) != 0) parts.Add ("mediaProjection");
		if ((value & 0x00000040) != 0) parts.Add ("camera");
		if ((value & 0x00000080) != 0) parts.Add ("microphone");
		if ((value & 0x00000100) != 0) parts.Add ("health");
		if ((value & 0x00000200) != 0) parts.Add ("remoteMessaging");
		if ((value & 0x00000400) != 0) parts.Add ("systemExempted");
		if ((value & 0x00000800) != 0) parts.Add ("shortService");
		if ((value & 0x00002000) != 0) parts.Add ("mediaProcessing");
		if ((value & 0x40000000) != 0) parts.Add ("specialUse");
		return parts.Count > 0 ? string.Join ("|", parts) : null;
	}

	// Flag names and values from the framework's attrs_manifest.xml `protectionLevel` attribute
	// (`aapt2 dump resources android.jar`). 0x10 is both "privileged" and its deprecated alias "system".
	static readonly (int Flag, string Name) [] ProtectionFlags = [
		(0x00000010, "privileged"),
		(0x00000020, "development"),
		(0x00000040, "appop"),
		(0x00000080, "pre23"),
		(0x00000100, "installer"),
		(0x00000200, "verifier"),
		(0x00000400, "preinstalled"),
		(0x00000800, "setup"),
		(0x00001000, "instant"),
		(0x00002000, "runtime"),
		(0x00004000, "oem"),
		(0x00008000, "vendorPrivileged"),
		(0x00010000, "textClassifier"),
		(0x00080000, "configurator"),
		(0x00100000, "incidentReportApprover"),
		(0x00200000, "appPredictor"),
		(0x00400000, "module"),
		(0x00800000, "companion"),
		(0x01000000, "retailDemo"),
		(0x02000000, "recents"),
		(0x04000000, "role"),
		(0x08000000, "knownSigner"),
	];

	const int ProtectionMaskBase = 0x0f;

	public static string? ProtectionToString (int value)
	{
		string? baseName = (value & ProtectionMaskBase) switch {
			0 => "normal",
			1 => "dangerous",
			2 => "signature",
			3 => "signatureOrSystem",
			4 => "internal",
			_ => null,
		};
		if (baseName is null) {
			return null;
		}
		var parts = new List<string> { baseName };
		foreach (var (flag, name) in ProtectionFlags) {
			if ((value & flag) != 0) {
				parts.Add (name);
			}
		}
		return string.Join ("|", parts);
	}

	public static string? ActivityPersistableModeToString (int value) => value switch {
		0 => "persistRootOnly",
		1 => "persistNever",
		2 => "persistAcrossReboots",
		_ => null,
	};
}
