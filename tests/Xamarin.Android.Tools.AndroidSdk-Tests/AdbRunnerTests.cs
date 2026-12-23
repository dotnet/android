// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Tools.Tests;

/// <summary>
/// Tests for AdbRunner parsing, formatting, and merging logic.
/// Ported from dotnet/android GetAvailableAndroidDevicesTests.
///
/// API consumer reference:
///   - ParseAdbDevicesOutput: used by dotnet/android GetAvailableAndroidDevices task
///   - BuildDeviceDescription: used by dotnet/android GetAvailableAndroidDevices task
///   - FormatDisplayName: used by dotnet/android GetAvailableAndroidDevices tests
///   - MergeDevicesAndEmulators: used by dotnet/android GetAvailableAndroidDevices task
///   - MapAdbStateToStatus: used internally by ParseAdbDevicesOutput, public for extensibility
///   - ListDevicesAsync: used by MAUI DevTools Adb provider (Providers/Android/Adb.cs)
///   - WaitForDeviceAsync: used by MAUI DevTools Adb provider
///   - WaitForPackageManagerAsync: used by dotnet/android FastDeploy install recovery
///   - StopEmulatorAsync: used by MAUI DevTools Adb provider
///   - GetEmulatorAvdNameAsync: internal, used by ListDevicesAsync only
/// </summary>
[TestClass]
public class AdbRunnerTests
{
	// Consumer: dotnet/android GetAvailableAndroidDevices.cs, MAUI DevTools (via ListDevicesAsync)

	[TestMethod]
	public void ParseAdbDevicesOutput_RealWorldData ()
	{
		var output =
			"List of devices attached\n" +
			"0A041FDD400327         device product:redfin model:Pixel_5 device:redfin transport_id:2\n" +
			"emulator-5554          device product:sdk_gphone64_x86_64 model:sdk_gphone64_x86_64 device:emu64xa transport_id:1\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (2, devices.Count);

		// Physical device
		Assert.AreEqual ("0A041FDD400327", devices [0].Serial);
		Assert.AreEqual (AdbDeviceType.Device, devices [0].Type);
		Assert.AreEqual (AdbDeviceStatus.Online, devices [0].Status);
		Assert.AreEqual ("Pixel 5", devices [0].Description);
		Assert.AreEqual ("Pixel_5", devices [0].Model);
		Assert.AreEqual ("redfin", devices [0].Product);
		Assert.AreEqual ("redfin", devices [0].Device);
		Assert.AreEqual ("2", devices [0].TransportId);
		Assert.AreEqual ("product:redfin;model:Pixel_5;device:redfin;transport_id:2", devices [0].LongOutput);
		Assert.IsFalse (devices [0].IsEmulator);

		// Emulator
		Assert.AreEqual ("emulator-5554", devices [1].Serial);
		Assert.AreEqual (AdbDeviceType.Emulator, devices [1].Type);
		Assert.AreEqual (AdbDeviceStatus.Online, devices [1].Status);
		Assert.AreEqual ("sdk gphone64 x86 64", devices [1].Description); // model with underscores replaced
		Assert.AreEqual ("sdk_gphone64_x86_64", devices [1].Model);
		Assert.AreEqual ("1", devices [1].TransportId);
		Assert.IsTrue (devices [1].IsEmulator);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_EmptyOutput ()
	{
		var output = "List of devices attached\n\n";
		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));
		Assert.AreEqual (0, devices.Count);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_SingleEmulator ()
	{
		var output =
			"List of devices attached\n" +
			"emulator-5554          device product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("emulator-5554", devices [0].Serial);
		Assert.AreEqual (AdbDeviceType.Emulator, devices [0].Type);
		Assert.AreEqual (AdbDeviceStatus.Online, devices [0].Status);
		Assert.AreEqual ("sdk_gphone64_arm64", devices [0].Model);
		Assert.AreEqual ("1", devices [0].TransportId);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_SinglePhysicalDevice ()
	{
		var output =
			"List of devices attached\n" +
			"0A041FDD400327         device usb:1-1 product:raven model:Pixel_6_Pro device:raven transport_id:2\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("0A041FDD400327", devices [0].Serial);
		Assert.AreEqual (AdbDeviceType.Device, devices [0].Type);
		Assert.AreEqual (AdbDeviceStatus.Online, devices [0].Status);
		Assert.AreEqual ("Pixel 6 Pro", devices [0].Description);
		Assert.AreEqual ("Pixel_6_Pro", devices [0].Model);
		Assert.AreEqual ("raven", devices [0].Product);
		Assert.AreEqual ("2", devices [0].TransportId);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_OfflineDevice ()
	{
		var output =
			"List of devices attached\n" +
			"emulator-5554          offline product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual (AdbDeviceStatus.Offline, devices [0].Status);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_UnauthorizedDevice ()
	{
		var output =
			"List of devices attached\n" +
			"0A041FDD400327         unauthorized usb:1-1\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("0A041FDD400327", devices [0].Serial);
		Assert.AreEqual (AdbDeviceStatus.Unauthorized, devices [0].Status);
		Assert.AreEqual (AdbDeviceType.Device, devices [0].Type);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_NoPermissionsDevice ()
	{
		var output =
			"List of devices attached\n" +
			"????????????????       no permissions usb:1-1\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("????????????????", devices [0].Serial);
		Assert.AreEqual (AdbDeviceStatus.NoPermissions, devices [0].Status);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_DeviceWithMinimalMetadata ()
	{
		var output =
			"List of devices attached\n" +
			"ABC123                 device\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("ABC123", devices [0].Serial);
		Assert.AreEqual (AdbDeviceType.Device, devices [0].Type);
		Assert.AreEqual (AdbDeviceStatus.Online, devices [0].Status);
		Assert.AreEqual ("ABC123", devices [0].Description, "Should fall back to serial");
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_InvalidLines ()
	{
		var output =
			"List of devices attached\n" +
			"\n" +
			"   \n" +
			"Some random text\n" +
			"* daemon not running; starting now at tcp:5037\n" +
			"* daemon started successfully\n" +
			"emulator-5554          device product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count, "Should only return valid device lines");
		Assert.AreEqual ("emulator-5554", devices [0].Serial);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_MixedDeviceStates ()
	{
		var output =
			"List of devices attached\n" +
			"emulator-5554          device product:sdk_gphone64_arm64 model:Pixel_7 device:emu64a\n" +
			"emulator-5556          offline\n" +
			"0A041FDD400327         device usb:1-1 product:raven model:Pixel_6_Pro\n" +
			"0B123456789ABC         unauthorized usb:1-2\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (4, devices.Count);
		Assert.AreEqual (AdbDeviceStatus.Online, devices [0].Status);
		Assert.AreEqual (AdbDeviceStatus.Offline, devices [1].Status);
		Assert.AreEqual (AdbDeviceStatus.Online, devices [2].Status);
		Assert.AreEqual (AdbDeviceStatus.Unauthorized, devices [3].Status);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_WindowsNewlines ()
	{
		var output =
			"List of devices attached\r\n" +
			"emulator-5554          device transport_id:1\r\n" +
			"\r\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("emulator-5554", devices [0].Serial);
		Assert.IsTrue (devices [0].IsEmulator);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_TabSeparator ()
	{
		var output =
			"List of devices attached\n" +
			"emulator-5554\tdevice\n" +
			"R5CR10YZQPJ\tdevice\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (2, devices.Count);
		Assert.AreEqual ("emulator-5554", devices [0].Serial);
		Assert.AreEqual ("R5CR10YZQPJ", devices [1].Serial);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_IpPortDevice ()
	{
		var output =
			"List of devices attached\n" +
			"192.168.1.100:5555     device product:sdk_gphone64_arm64 model:Remote_Device\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("192.168.1.100:5555", devices [0].Serial);
		Assert.AreEqual (AdbDeviceType.Device, devices [0].Type, "IP devices should be Device");
		Assert.AreEqual ("Remote Device", devices [0].Description);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_AdbDaemonStarting ()
	{
		var output =
			"* daemon not running; starting now at tcp:5037\n" +
			"* daemon started successfully\n" +
			"List of devices attached\n" +
			"emulator-5554          device product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1\n" +
			"0A041FDD400327         device usb:1-1 product:raven model:Pixel_6_Pro device:raven transport_id:2\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (2, devices.Count, "Should parse devices even with daemon startup messages");
	}

	// Consumer: dotnet/android GetAvailableAndroidDevices.cs

	[TestMethod]
	public void DescriptionPriorityOrder ()
	{
		// Model has highest priority
		var output1 = "List of devices attached\ndevice1                device product:product_name model:model_name device:device_name\n";
		var devices1 = AdbRunner.ParseAdbDevicesOutput (output1.Split ('\n'));
		Assert.AreEqual ("model name", devices1 [0].Description, "Model should have highest priority");

		// Product has second priority
		var output2 = "List of devices attached\ndevice2                device product:product_name device:device_name\n";
		var devices2 = AdbRunner.ParseAdbDevicesOutput (output2.Split ('\n'));
		Assert.AreEqual ("product name", devices2 [0].Description, "Product should have second priority");

		// Device code name has third priority
		var output3 = "List of devices attached\ndevice3                device device:device_name\n";
		var devices3 = AdbRunner.ParseAdbDevicesOutput (output3.Split ('\n'));
		Assert.AreEqual ("device name", devices3 [0].Description, "Device should have third priority");
	}

	[TestMethod]
	public void BuildDeviceDescription_EmulatorWithUppercaseAvdName ()
	{
		// Mirrors dotnet/android ParseMixedDeviceStates: offline emulator gets AVD name "Pixel_9_Pro_XL"
		// BuildDeviceDescription should format it preserving "XL" uppercase
		var device = new AdbDeviceInfo {
			Serial = "emulator-5556",
			Type = AdbDeviceType.Emulator,
			Status = AdbDeviceStatus.Offline,
			AvdName = "Pixel_9_Pro_XL",
		};

		var description = AdbRunner.BuildDeviceDescription (device);
		Assert.AreEqual ("Pixel 9 Pro XL", description, "Offline emulator should still get AVD name with uppercase preserved");
	}

	// Consumer: dotnet/android GetAvailableAndroidDevicesTests, BuildDeviceDescription (via AVD name formatting)

	[TestMethod]
	public void FormatDisplayName_ReplacesUnderscoresWithSpaces ()
	{
		Assert.AreEqual ("Pixel 7 Pro", AdbRunner.FormatDisplayName ("pixel_7_pro"));
	}

	[TestMethod]
	public void FormatDisplayName_AppliesTitleCase ()
	{
		Assert.AreEqual ("Pixel 7 Pro", AdbRunner.FormatDisplayName ("pixel 7 pro"));
	}

	[TestMethod]
	public void FormatDisplayName_ReplacesApiWithAPIUppercase ()
	{
		Assert.AreEqual ("Pixel 5 API 34", AdbRunner.FormatDisplayName ("pixel_5_api_34"));
	}

	[TestMethod]
	public void FormatDisplayName_HandlesMultipleApiOccurrences ()
	{
		Assert.AreEqual ("Test API Device API 35", AdbRunner.FormatDisplayName ("test_api_device_api_35"));
	}

	[TestMethod]
	public void FormatDisplayName_HandlesMixedCaseInput ()
	{
		Assert.AreEqual ("Pixel 7 API 35", AdbRunner.FormatDisplayName ("PiXeL_7_API_35"));
	}

	[TestMethod]
	public void FormatDisplayName_HandlesComplexNames ()
	{
		// Lowercase input: "xl" gets title-cased to "Xl"
		Assert.AreEqual ("Pixel 9 Pro Xl API 36", AdbRunner.FormatDisplayName ("pixel_9_pro_xl_api_36"));
	}

	[TestMethod]
	public void FormatDisplayName_PreservesUppercaseSegments ()
	{
		// Fully-uppercase segments like "XL", "SE", "FE" are preserved
		Assert.AreEqual ("Pixel 9 Pro XL", AdbRunner.FormatDisplayName ("Pixel_9_Pro_XL"));
		Assert.AreEqual ("Galaxy S24 FE", AdbRunner.FormatDisplayName ("Galaxy_S24_FE"));
	}

	[TestMethod]
	public void FormatDisplayName_PreservesNumbersAndSpecialChars ()
	{
		Assert.AreEqual ("Pixel 7-Pro API 35", AdbRunner.FormatDisplayName ("pixel_7-pro_api_35"));
	}

	[TestMethod]
	public void FormatDisplayName_HandlesEmptyString ()
	{
		Assert.AreEqual ("", AdbRunner.FormatDisplayName (""));
	}

	[TestMethod]
	public void FormatDisplayName_HandlesSingleWord ()
	{
		Assert.AreEqual ("Pixel", AdbRunner.FormatDisplayName ("pixel"));
	}

	[TestMethod]
	public void FormatDisplayName_DoesNotReplaceApiInsideWords ()
	{
		Assert.AreEqual ("Erapidevice", AdbRunner.FormatDisplayName ("erapidevice"));
	}

	// Consumer: ParseAdbDevicesOutput (internal mapping), public for custom consumers

	[TestMethod]
	public void MapAdbStateToStatus_AllStates ()
	{
		Assert.AreEqual (AdbDeviceStatus.Online, AdbRunner.MapAdbStateToStatus ("device"));
		Assert.AreEqual (AdbDeviceStatus.Offline, AdbRunner.MapAdbStateToStatus ("offline"));
		Assert.AreEqual (AdbDeviceStatus.Unauthorized, AdbRunner.MapAdbStateToStatus ("unauthorized"));
		Assert.AreEqual (AdbDeviceStatus.NoPermissions, AdbRunner.MapAdbStateToStatus ("no permissions"));
		Assert.AreEqual (AdbDeviceStatus.Unknown, AdbRunner.MapAdbStateToStatus ("something-else"));
	}

	// Consumer: dotnet/android GetAvailableAndroidDevices.cs

	[TestMethod]
	public void MergeDevicesAndEmulators_NoEmulators_ReturnsAdbDevicesOnly ()
	{
		var adbDevices = new List<AdbDeviceInfo> {
			new AdbDeviceInfo { Serial = "0A041FDD400327", Description = "Pixel 5", Type = AdbDeviceType.Device, Status = AdbDeviceStatus.Online },
		};

		var result = AdbRunner.MergeDevicesAndEmulators (adbDevices, new List<string> ());

		Assert.AreEqual (1, result.Count);
		Assert.AreEqual ("0A041FDD400327", result [0].Serial);
	}

	[TestMethod]
	public void MergeDevicesAndEmulators_NoRunningEmulators_AddsAllAvailable ()
	{
		var adbDevices = new List<AdbDeviceInfo> {
			new AdbDeviceInfo { Serial = "0A041FDD400327", Description = "Pixel 5", Type = AdbDeviceType.Device, Status = AdbDeviceStatus.Online },
		};
		var available = new List<string> { "pixel_7_api_35", "pixel_9_api_36" };

		var result = AdbRunner.MergeDevicesAndEmulators (adbDevices, available);

		Assert.AreEqual (3, result.Count);

		// Online first
		Assert.AreEqual ("0A041FDD400327", result [0].Serial);

		// Non-running sorted alphabetically
		Assert.AreEqual ("pixel_7_api_35", result [1].Serial);
		Assert.AreEqual (AdbDeviceStatus.NotRunning, result [1].Status);
		Assert.AreEqual ("pixel_7_api_35", result [1].AvdName);
		Assert.AreEqual ("Pixel 7 API 35 (Not Running)", result [1].Description);

		Assert.AreEqual ("pixel_9_api_36", result [2].Serial);
		Assert.AreEqual (AdbDeviceStatus.NotRunning, result [2].Status);
		Assert.AreEqual ("Pixel 9 API 36 (Not Running)", result [2].Description);
	}

	[TestMethod]
	public void MergeDevicesAndEmulators_RunningEmulator_NoDuplicate ()
	{
		var adbDevices = new List<AdbDeviceInfo> {
			new AdbDeviceInfo {
				Serial = "emulator-5554", Description = "Pixel 7 API 35",
				Type = AdbDeviceType.Emulator, Status = AdbDeviceStatus.Online,
				AvdName = "pixel_7_api_35"
			},
		};
		var available = new List<string> { "pixel_7_api_35" };

		var result = AdbRunner.MergeDevicesAndEmulators (adbDevices, available);

		Assert.AreEqual (1, result.Count, "Should not duplicate running emulator");
		Assert.AreEqual ("emulator-5554", result [0].Serial);
		Assert.AreEqual (AdbDeviceStatus.Online, result [0].Status);
	}

	[TestMethod]
	public void MergeDevicesAndEmulators_MixedRunningAndNotRunning ()
	{
		var adbDevices = new List<AdbDeviceInfo> {
			new AdbDeviceInfo {
				Serial = "emulator-5554", Description = "Pixel 7 API 35",
				Type = AdbDeviceType.Emulator, Status = AdbDeviceStatus.Online,
				AvdName = "pixel_7_api_35"
			},
			new AdbDeviceInfo {
				Serial = "0A041FDD400327", Description = "Pixel 5",
				Type = AdbDeviceType.Device, Status = AdbDeviceStatus.Online,
			},
		};
		var available = new List<string> { "pixel_7_api_35", "pixel_9_api_36", "nexus_5_api_30" };

		var result = AdbRunner.MergeDevicesAndEmulators (adbDevices, available);

		Assert.AreEqual (4, result.Count);

		// Online devices first, sorted alphabetically
		Assert.AreEqual ("0A041FDD400327", result [0].Serial);
		Assert.AreEqual (AdbDeviceStatus.Online, result [0].Status);

		Assert.AreEqual ("emulator-5554", result [1].Serial);
		Assert.AreEqual (AdbDeviceStatus.Online, result [1].Status);

		// Non-running emulators second, sorted alphabetically
		Assert.AreEqual ("nexus_5_api_30", result [2].Serial);
		Assert.AreEqual (AdbDeviceStatus.NotRunning, result [2].Status);
		Assert.AreEqual ("Nexus 5 API 30 (Not Running)", result [2].Description);

		Assert.AreEqual ("pixel_9_api_36", result [3].Serial);
		Assert.AreEqual (AdbDeviceStatus.NotRunning, result [3].Status);
	}

	[TestMethod]
	public void MergeDevicesAndEmulators_CaseInsensitiveAvdNameMatching ()
	{
		var adbDevices = new List<AdbDeviceInfo> {
			new AdbDeviceInfo {
				Serial = "emulator-5554", Description = "Pixel 7 API 35",
				Type = AdbDeviceType.Emulator, Status = AdbDeviceStatus.Online,
				AvdName = "Pixel_7_API_35"
			},
		};
		var available = new List<string> { "pixel_7_api_35" }; // lowercase

		var result = AdbRunner.MergeDevicesAndEmulators (adbDevices, available);

		Assert.AreEqual (1, result.Count, "Should match AVD names case-insensitively");
	}

	[TestMethod]
	public void MergeDevicesAndEmulators_EmptyAdbDevices_ReturnsAllAvailable ()
	{
		var result = AdbRunner.MergeDevicesAndEmulators (new List<AdbDeviceInfo> (), new List<string> { "pixel_7_api_35", "pixel_9_api_36" });

		Assert.AreEqual (2, result.Count);
		Assert.AreEqual ("Pixel 7 API 35 (Not Running)", result [0].Description);
		Assert.AreEqual ("Pixel 9 API 36 (Not Running)", result [1].Description);
	}

	// Consumer: MAUI DevTools Adb provider (AdbPath, IsAvailable properties)

	[TestMethod]
	[DataRow (null)]
	[DataRow ("")]
	[DataRow ("   ")]
	public void Constructor_InvalidPath_ThrowsArgumentException (string path)
	{
		Assert.ThrowsExactly<ArgumentException> (() => new AdbRunner (path));
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_DeviceWithProductOnly ()
	{
		var output =
			"List of devices attached\n" +
			"emulator-5554          device product:aosp_x86_64\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("aosp_x86_64", devices [0].Product);
		Assert.AreEqual (AdbDeviceType.Emulator, devices [0].Type);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_MultipleDevices ()
	{
		var output =
			"List of devices attached\n" +
			"emulator-5554          device product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1\n" +
			"emulator-5556          device product:sdk_gphone64_x86_64 model:sdk_gphone64_x86_64 device:emu64x transport_id:3\n" +
			"0A041FDD400327         device usb:1-1 product:raven model:Pixel_6_Pro device:raven transport_id:2\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (3, devices.Count);
		Assert.AreEqual ("emulator-5554", devices [0].Serial);
		Assert.AreEqual (AdbDeviceType.Emulator, devices [0].Type);
		Assert.AreEqual ("emulator-5556", devices [1].Serial);
		Assert.AreEqual (AdbDeviceType.Emulator, devices [1].Type);
		Assert.AreEqual ("0A041FDD400327", devices [2].Serial);
		Assert.AreEqual (AdbDeviceType.Device, devices [2].Type);
		Assert.AreEqual ("Pixel_6_Pro", devices [2].Model);
	}

	[TestMethod]
	public void MergeDevicesAndEmulators_AllEmulatorsRunning_NoDuplicate ()
	{
		var emulator1 = new AdbDeviceInfo {
			Serial = "emulator-5554", Description = "Pixel 7 API 35",
			Type = AdbDeviceType.Emulator, Status = AdbDeviceStatus.Online,
			AvdName = "pixel_7_api_35",
		};
		var emulator2 = new AdbDeviceInfo {
			Serial = "emulator-5556", Description = "Pixel 9 API 36",
			Type = AdbDeviceType.Emulator, Status = AdbDeviceStatus.Online,
			AvdName = "pixel_9_api_36",
		};

		var result = AdbRunner.MergeDevicesAndEmulators (
			new List<AdbDeviceInfo> { emulator1, emulator2 },
			new List<string> { "pixel_7_api_35", "pixel_9_api_36" });

		Assert.AreEqual (2, result.Count, "Should not add duplicates when all emulators are running");
		Assert.IsTrue (result.All (d => d.Status == AdbDeviceStatus.Online));
	}

	[TestMethod]
	public void MergeDevicesAndEmulators_NonRunningEmulatorHasFormattedDescription ()
	{
		var result = AdbRunner.MergeDevicesAndEmulators (
			new List<AdbDeviceInfo> (),
			new List<string> { "pixel_7_pro_api_35" });

		Assert.AreEqual (1, result.Count);
		Assert.AreEqual ("Pixel 7 Pro API 35 (Not Running)", result [0].Description);
		Assert.AreEqual (AdbDeviceStatus.NotRunning, result [0].Status);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_RecoveryState ()
	{
		var output = "List of devices attached\n" +
			"0A041FDD400327         recovery product:redfin model:Pixel_5 device:redfin transport_id:2\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("0A041FDD400327", devices [0].Serial);
		Assert.AreEqual (AdbDeviceStatus.Unknown, devices [0].Status);
	}

	[TestMethod]
	public void ParseAdbDevicesOutput_SideloadState ()
	{
		var output = "List of devices attached\n" +
			"0A041FDD400327         sideload\n";

		var devices = AdbRunner.ParseAdbDevicesOutput (output.Split ('\n'));

		Assert.AreEqual (1, devices.Count);
		Assert.AreEqual ("0A041FDD400327", devices [0].Serial);
		Assert.AreEqual (AdbDeviceStatus.Unknown, devices [0].Status);
	}

	// Consumer: MAUI DevTools Adb provider (WaitForDeviceAsync)

	[TestMethod]
	public async Task WaitForDeviceAsync_NegativeTimeout_ThrowsArgumentOutOfRange ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentOutOfRangeException> (
			async () => await runner.WaitForDeviceAsync (timeout: System.TimeSpan.FromSeconds (-1)));
	}

	[TestMethod]
	public async Task WaitForDeviceAsync_ZeroTimeout_ThrowsArgumentOutOfRange ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentOutOfRangeException> (
			async () => await runner.WaitForDeviceAsync (timeout: System.TimeSpan.Zero));
	}

	[TestMethod]
	public void FirstNonEmptyLine_ReturnsFirstLine ()
	{
		Assert.AreEqual ("hello", AdbRunner.FirstNonEmptyLine ("hello\nworld\n"));
	}

	[TestMethod]
	public void FirstNonEmptyLine_SkipsBlankLines ()
	{
		Assert.AreEqual ("hello", AdbRunner.FirstNonEmptyLine ("\n\nhello\nworld\n"));
	}

	[TestMethod]
	public void FirstNonEmptyLine_TrimsWhitespace ()
	{
		Assert.AreEqual ("hello", AdbRunner.FirstNonEmptyLine ("  hello  \n"));
	}

	[TestMethod]
	public void FirstNonEmptyLine_HandlesWindowsNewlines ()
	{
		Assert.AreEqual ("hello", AdbRunner.FirstNonEmptyLine ("\r\nhello\r\nworld\r\n"));
	}

	[TestMethod]
	public void FirstNonEmptyLine_EmptyString_ReturnsNull ()
	{
		Assert.IsNull (AdbRunner.FirstNonEmptyLine (""));
	}

	[TestMethod]
	public void FirstNonEmptyLine_OnlyNewlines_ReturnsNull ()
	{
		Assert.IsNull (AdbRunner.FirstNonEmptyLine ("\n\n\n"));
	}

	[TestMethod]
	public void FirstNonEmptyLine_SingleValue_ReturnsIt ()
	{
		Assert.AreEqual ("1", AdbRunner.FirstNonEmptyLine ("1\n"));
	}

	[TestMethod]
	public void FirstNonEmptyLine_TypicalGetpropOutput ()
	{
		// adb shell getprop sys.boot_completed returns "1\n" or "1\r\n"
		Assert.AreEqual ("1", AdbRunner.FirstNonEmptyLine ("1\r\n"));
	}

	[TestMethod]
	public void FirstNonEmptyLine_PmPathOutput ()
	{
		// adb shell pm path android returns "package:/system/framework/framework-res.apk\n"
		var output = "package:/system/framework/framework-res.apk\n";
		Assert.AreEqual ("package:/system/framework/framework-res.apk", AdbRunner.FirstNonEmptyLine (output));
	}

	// Consumer: MAUI DevTools (via ListReversePortsAsync), vscode-maui ServiceHub replacement

	[TestMethod]
	public void ParseReverseListOutput_SingleRule ()
	{
		var output = new [] {
			"(reverse) tcp:5000 tcp:5000",
		};

		var rules = AdbRunner.ParseReverseListOutput (output);

		Assert.AreEqual (1, rules.Count);
		Assert.AreEqual (AdbProtocol.Tcp, rules [0].Remote.Protocol);
		Assert.AreEqual (5000, rules [0].Remote.Port);
		Assert.AreEqual (AdbProtocol.Tcp, rules [0].Local.Protocol);
		Assert.AreEqual (5000, rules [0].Local.Port);
	}

	[TestMethod]
	public void ParseReverseListOutput_MultipleRules ()
	{
		var output = new [] {
			"(reverse) tcp:5000 tcp:5000",
			"(reverse) tcp:8081 tcp:8081",
			"(reverse) tcp:19000 tcp:19001",
		};

		var rules = AdbRunner.ParseReverseListOutput (output);

		Assert.AreEqual (3, rules.Count);
		Assert.AreEqual (AdbProtocol.Tcp, rules [0].Remote.Protocol);
		Assert.AreEqual (5000, rules [0].Remote.Port);
		Assert.AreEqual (5000, rules [0].Local.Port);
		Assert.AreEqual (8081, rules [1].Remote.Port);
		Assert.AreEqual (8081, rules [1].Local.Port);
		Assert.AreEqual (19000, rules [2].Remote.Port);
		Assert.AreEqual (19001, rules [2].Local.Port);
	}

	[TestMethod]
	public void ParseReverseListOutput_EmptyOutput ()
	{
		var output = new [] { "", "  " };
		var rules = AdbRunner.ParseReverseListOutput (output);
		Assert.AreEqual (0, rules.Count);
	}

	[TestMethod]
	public void ParseReverseListOutput_NoLines ()
	{
		var rules = AdbRunner.ParseReverseListOutput (Array.Empty<string> ());
		Assert.AreEqual (0, rules.Count);
	}

	[TestMethod]
	public void ParseReverseListOutput_IgnoresNonReverseLines ()
	{
		var output = new [] {
			"some random header",
			"(reverse) tcp:5000 tcp:5000",
			"* daemon started successfully",
			"(reverse) tcp:8081 tcp:8081",
			"",
		};

		var rules = AdbRunner.ParseReverseListOutput (output);

		Assert.AreEqual (2, rules.Count);
		Assert.AreEqual (5000, rules [0].Remote.Port);
		Assert.AreEqual (8081, rules [1].Remote.Port);
	}

	[TestMethod]
	public void ParseReverseListOutput_MalformedLine_InsufficientParts ()
	{
		var output = new [] {
			"(reverse) tcp:5000",  // missing local spec
		};

		var rules = AdbRunner.ParseReverseListOutput (output);
		Assert.AreEqual (0, rules.Count);
	}

	[TestMethod]
	public void ParseReverseListOutput_DifferentRemoteAndLocalPorts ()
	{
		var output = new [] {
			"(reverse) tcp:8080 tcp:3000",
		};

		var rules = AdbRunner.ParseReverseListOutput (output);

		Assert.AreEqual (1, rules.Count);
		Assert.AreEqual (AdbProtocol.Tcp, rules [0].Remote.Protocol);
		Assert.AreEqual (8080, rules [0].Remote.Port);
		Assert.AreEqual (AdbProtocol.Tcp, rules [0].Local.Protocol);
		Assert.AreEqual (3000, rules [0].Local.Port);
	}

	[TestMethod]
	public void ParseReverseListOutput_NonTcpSpecs_SkipsUnparseable ()
	{
		var output = new [] {
			"(reverse) localabstract:chrome_devtools_remote tcp:9222",
			"(reverse) tcp:5000 tcp:5000",
		};

		var rules = AdbRunner.ParseReverseListOutput (output);

		// localabstract:chrome_devtools_remote has a non-numeric port, so it is skipped
		Assert.AreEqual (1, rules.Count);
		Assert.AreEqual (AdbProtocol.Tcp, rules [0].Remote.Protocol);
		Assert.AreEqual (5000, rules [0].Remote.Port);
	}

	[TestMethod]
	public void ParseReverseListOutput_WindowsLineEndings ()
	{
		// Simulate \r\n line endings (split on \n leaves trailing \r)
		var output = new [] {
			"(reverse) tcp:5000 tcp:5000\r",
			"(reverse) tcp:8081 tcp:8081\r",
		};

		var rules = AdbRunner.ParseReverseListOutput (output);

		Assert.AreEqual (2, rules.Count);
		Assert.AreEqual (5000, rules [0].Remote.Port);
		Assert.AreEqual (8081, rules [1].Remote.Port);
	}

	[TestMethod]
	public void ParseReverseListOutput_TabSeparated ()
	{
		var output = new [] {
			"(reverse)\ttcp:5000\ttcp:5000",
			"(reverse)\ttcp:8081\ttcp:8081",
		};

		var rules = AdbRunner.ParseReverseListOutput (output);

		Assert.AreEqual (2, rules.Count);
		Assert.AreEqual (5000, rules [0].Remote.Port);
		Assert.AreEqual (8081, rules [1].Remote.Port);
	}

	// Consumer: MAUI DevTools (via ListForwardPortsAsync — host→device tunnel for JDWP debugger
	// attach, perf endpoints, host-side DevFlow agent connect), vscode-maui ServiceHub replacement.
	// Output format differs from reverse: "(reverse) <remote> <local>" → "<serial> <local> <remote>".

	[TestMethod]
	public void ParseForwardListOutput_SingleRule ()
	{
		var output = new [] {
			"emulator-5554 tcp:5000 tcp:6000",
		};

		var rules = AdbRunner.ParseForwardListOutput (output, "emulator-5554");

		Assert.AreEqual (1, rules.Count);
		Assert.AreEqual (AdbProtocol.Tcp, rules [0].Local.Protocol);
		Assert.AreEqual (5000, rules [0].Local.Port);
		Assert.AreEqual (AdbProtocol.Tcp, rules [0].Remote.Protocol);
		Assert.AreEqual (6000, rules [0].Remote.Port);
	}

	[TestMethod]
	public void ParseForwardListOutput_MultipleRulesSameDevice ()
	{
		var output = new [] {
			"emulator-5554 tcp:5000 tcp:6000",
			"emulator-5554 tcp:8081 tcp:8081",
			"emulator-5554 tcp:9222 tcp:9223",
		};

		var rules = AdbRunner.ParseForwardListOutput (output, "emulator-5554");

		Assert.AreEqual (3, rules.Count);
		Assert.AreEqual (5000, rules [0].Local.Port);
		Assert.AreEqual (6000, rules [0].Remote.Port);
		Assert.AreEqual (8081, rules [1].Local.Port);
		Assert.AreEqual (8081, rules [1].Remote.Port);
		Assert.AreEqual (9222, rules [2].Local.Port);
		Assert.AreEqual (9223, rules [2].Remote.Port);
	}

	[TestMethod]
	public void ParseForwardListOutput_FiltersByDeviceSerial ()
	{
		// adb forward --list returns rules across ALL devices; we must filter.
		var output = new [] {
			"emulator-5554 tcp:5000 tcp:5000",
			"emulator-5556 tcp:5001 tcp:5001",
			"emulator-5554 tcp:8081 tcp:8081",
			"abcd1234device tcp:9000 tcp:9000",
		};

		var rules = AdbRunner.ParseForwardListOutput (output, "emulator-5554");

		Assert.AreEqual (2, rules.Count);
		Assert.AreEqual (5000, rules [0].Local.Port);
		Assert.AreEqual (8081, rules [1].Local.Port);
	}

	[TestMethod]
	public void ParseForwardListOutput_EmptyOutput ()
	{
		var output = new [] { "", "  " };
		var rules = AdbRunner.ParseForwardListOutput (output, "emulator-5554");
		Assert.AreEqual (0, rules.Count);
	}

	[TestMethod]
	public void ParseForwardListOutput_NoLines ()
	{
		var rules = AdbRunner.ParseForwardListOutput (Array.Empty<string> (), "emulator-5554");
		Assert.AreEqual (0, rules.Count);
	}

	[TestMethod]
	public void ParseForwardListOutput_EmptySerial_ReturnsEmpty ()
	{
		var output = new [] { "emulator-5554 tcp:5000 tcp:5000" };
		var rules = AdbRunner.ParseForwardListOutput (output, "");
		Assert.AreEqual (0, rules.Count);
	}

	[TestMethod]
	public void ParseForwardListOutput_NoMatchingDevice ()
	{
		var output = new [] {
			"emulator-5554 tcp:5000 tcp:5000",
			"emulator-5556 tcp:5001 tcp:5001",
		};
		var rules = AdbRunner.ParseForwardListOutput (output, "missing-device");
		Assert.AreEqual (0, rules.Count);
	}

	[TestMethod]
	public void ParseForwardListOutput_MalformedLine_InsufficientParts ()
	{
		var output = new [] {
			"emulator-5554 tcp:5000",  // missing remote spec
		};

		var rules = AdbRunner.ParseForwardListOutput (output, "emulator-5554");
		Assert.AreEqual (0, rules.Count);
	}

	[TestMethod]
	public void ParseForwardListOutput_NonTcpSpecs_SkipsUnparseable ()
	{
		var output = new [] {
			"emulator-5554 tcp:9222 localabstract:chrome_devtools_remote",
			"emulator-5554 tcp:5000 tcp:5000",
		};

		var rules = AdbRunner.ParseForwardListOutput (output, "emulator-5554");

		// localabstract:chrome_devtools_remote has a non-numeric port, so it is skipped
		Assert.AreEqual (1, rules.Count);
		Assert.AreEqual (5000, rules [0].Local.Port);
		Assert.AreEqual (5000, rules [0].Remote.Port);
	}

	[TestMethod]
	public void ParseForwardListOutput_WindowsLineEndings ()
	{
		var output = new [] {
			"emulator-5554 tcp:5000 tcp:6000\r",
			"emulator-5554 tcp:8081 tcp:8081\r",
		};

		var rules = AdbRunner.ParseForwardListOutput (output, "emulator-5554");

		Assert.AreEqual (2, rules.Count);
		Assert.AreEqual (5000, rules [0].Local.Port);
		Assert.AreEqual (6000, rules [0].Remote.Port);
		Assert.AreEqual (8081, rules [1].Local.Port);
	}

	[TestMethod]
	public void ParseForwardListOutput_TabSeparated ()
	{
		var output = new [] {
			"emulator-5554\ttcp:5000\ttcp:6000",
		};

		var rules = AdbRunner.ParseForwardListOutput (output, "emulator-5554");

		Assert.AreEqual (1, rules.Count);
		Assert.AreEqual (5000, rules [0].Local.Port);
		Assert.AreEqual (6000, rules [0].Remote.Port);
	}

	[TestMethod]
	public void ParseForwardListOutput_SerialMatch_IsCaseSensitive ()
	{
		// adb device serials are case-sensitive.
		var output = new [] {
			"emulator-5554 tcp:5000 tcp:5000",
		};

		var rules = AdbRunner.ParseForwardListOutput (output, "EMULATOR-5554");
		Assert.AreEqual (0, rules.Count);
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_ValidTcp ()
	{
		var spec = AdbPortSpec.TryParse ("tcp:5000");
		if (spec is null) {
			Assert.Fail ("Expected non-null AdbPortSpec");
			return;
		}
		Assert.AreEqual (AdbProtocol.Tcp, spec.Protocol);
		Assert.AreEqual (5000, spec.Port);
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_NonTcpProtocol_ReturnsNull ()
	{
		Assert.IsNull (AdbPortSpec.TryParse ("localabstract:9222"));
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_Null_ReturnsNull ()
	{
		Assert.IsNull (AdbPortSpec.TryParse (default));
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_Empty_ReturnsNull ()
	{
		Assert.IsNull (AdbPortSpec.TryParse (""));
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_NoColon_ReturnsNull ()
	{
		Assert.IsNull (AdbPortSpec.TryParse ("tcp5000"));
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_NonNumericPort_ReturnsNull ()
	{
		Assert.IsNull (AdbPortSpec.TryParse ("localabstract:chrome_devtools_remote"));
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_ZeroPort_ReturnsNull ()
	{
		Assert.IsNull (AdbPortSpec.TryParse ("tcp:0"));
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_PortAbove65535_ReturnsNull ()
	{
		Assert.IsNull (AdbPortSpec.TryParse ("tcp:70000"));
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_UnknownProtocol_ReturnsNull ()
	{
		Assert.IsNull (AdbPortSpec.TryParse ("udp:5000"));
	}

	[TestMethod]
	public void AdbPortSpec_ToSocketSpec_Tcp ()
	{
		var spec = new AdbPortSpec (AdbProtocol.Tcp, 5000);
		Assert.AreEqual ("tcp:5000", spec.ToSocketSpec ());
	}

	[TestMethod]
	public void AdbPortSpec_ToSocketSpec_HighPort ()
	{
		var spec = new AdbPortSpec (AdbProtocol.Tcp, 65535);
		Assert.AreEqual ("tcp:65535", spec.ToSocketSpec ());
	}

	[TestMethod]
	public void AdbPortSpec_ToSocketSpec_LowPort ()
	{
		var spec = new AdbPortSpec (AdbProtocol.Tcp, 1);
		Assert.AreEqual ("tcp:1", spec.ToSocketSpec ());
	}

	[TestMethod]
	public void AdbPortSpec_ToSocketSpec_InvalidProtocol_Throws ()
	{
		var spec = new AdbPortSpec ((AdbProtocol) 99, 5000);
		Assert.ThrowsExactly<System.ArgumentOutOfRangeException> (() => spec.ToSocketSpec ());
	}

	[TestMethod]
	public void AdbPortSpec_ToString_MatchesSocketSpec ()
	{
		var spec = new AdbPortSpec (AdbProtocol.Tcp, 8080);
		Assert.AreEqual ("tcp:8080", spec.ToString ());
	}

	[TestMethod]
	public void AdbPortSpec_TryParse_Roundtrip ()
	{
		var original = new AdbPortSpec (AdbProtocol.Tcp, 3000);
		var parsed = AdbPortSpec.TryParse (original.ToSocketSpec ());
		Assert.AreEqual (original, parsed);
	}

	[TestMethod]
	public void AdbPortSpec_Jdwp_UsesProcessId ()
	{
		var spec = new AdbPortSpec (AdbProtocol.Jdwp, 70000);

		Assert.AreEqual ("jdwp:70000", spec.ToSocketSpec ());
		Assert.AreEqual (spec, AdbPortSpec.TryParse ("jdwp:70000"));
		Assert.IsNull (AdbPortSpec.TryParse ("jdwp:0"));
	}

	[TestMethod]
	public void ParseForwardListOutput_JdwpRemote_IsParsed ()
	{
		var rules = AdbRunner.ParseForwardListOutput (new [] { "emulator-5554 tcp:8700 jdwp:12345" }, "emulator-5554");

		Assert.AreEqual (1, rules.Count);
		Assert.AreEqual (new AdbPortSpec (AdbProtocol.Jdwp, 12345), rules [0].Remote);
	}

	[TestMethod]
	public async Task ReversePortAsync_EmptySerial_ThrowsArgumentException ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentException> (
			async () => await runner.ReversePortAsync ("", new AdbPortSpec (AdbProtocol.Tcp, 5000), new AdbPortSpec (AdbProtocol.Tcp, 5000)));
	}

	[TestMethod]
	public async Task ReversePortAsync_NullRemote_ThrowsArgumentNull ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentNullException> (
			async () => await runner.ReversePortAsync ("emulator-5554", (AdbPortSpec) null, new AdbPortSpec (AdbProtocol.Tcp, 5000)));
	}

	[TestMethod]
	public async Task ReversePortAsync_NullLocal_ThrowsArgumentNull ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentNullException> (
			async () => await runner.ReversePortAsync ("emulator-5554", new AdbPortSpec (AdbProtocol.Tcp, 5000), (AdbPortSpec) null));
	}

	[TestMethod]
	public async Task RemoveReversePortAsync_EmptySerial_ThrowsArgumentException ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentException> (
			async () => await runner.RemoveReversePortAsync ("", new AdbPortSpec (AdbProtocol.Tcp, 5000)));
	}

	[TestMethod]
	public async Task RemoveReversePortAsync_NullRemote_ThrowsArgumentNull ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentNullException> (
			async () => await runner.RemoveReversePortAsync ("emulator-5554", (AdbPortSpec) null));
	}

	[TestMethod]
	public async Task RemoveAllReversePortsAsync_EmptySerial_ThrowsArgumentException ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentException> (
			async () => await runner.RemoveAllReversePortsAsync (""));
	}

	[TestMethod]
	public async Task ListReversePortsAsync_EmptySerial_ThrowsArgumentException ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentException> (
			async () => await runner.ListReversePortsAsync (""));
	}

	[TestMethod]
	public async Task ForwardPortAsync_EmptySerial_ThrowsArgumentException ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentException> (
			async () => await runner.ForwardPortAsync ("", new AdbPortSpec (AdbProtocol.Tcp, 5000), new AdbPortSpec (AdbProtocol.Tcp, 5000)));
	}

	[TestMethod]
	public async Task ForwardPortAsync_NullLocal_ThrowsArgumentNull ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentNullException> (
			async () => await runner.ForwardPortAsync ("emulator-5554", (AdbPortSpec) null, new AdbPortSpec (AdbProtocol.Tcp, 5000)));
	}

	[TestMethod]
	public async Task ForwardPortAsync_NullRemote_ThrowsArgumentNull ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentNullException> (
			async () => await runner.ForwardPortAsync ("emulator-5554", new AdbPortSpec (AdbProtocol.Tcp, 5000), (AdbPortSpec) null));
	}

	[TestMethod]
	public async Task RemoveForwardPortAsync_EmptySerial_ThrowsArgumentException ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentException> (
			async () => await runner.RemoveForwardPortAsync ("", new AdbPortSpec (AdbProtocol.Tcp, 5000)));
	}

	[TestMethod]
	public async Task RemoveForwardPortAsync_NullLocal_ThrowsArgumentNull ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentNullException> (
			async () => await runner.RemoveForwardPortAsync ("emulator-5554", (AdbPortSpec) null));
	}

	[TestMethod]
	public async Task RemoveAllForwardPortsAsync_EmptySerial_ThrowsArgumentException ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentException> (
			async () => await runner.RemoveAllForwardPortsAsync (""));
	}

	[TestMethod]
	public async Task RemoveAllForwardPortsAsync_RemovesOnlyPortsForGivenSerial ()
	{
		var listedSerials = new List<string> ();
		var removed = new List<(string Serial, AdbPortSpec Local)> ();
		var runner = new RecordingAdbRunner (
			listForwards: (serial, _) => {
				listedSerials.Add (serial);
				return Task.FromResult<IReadOnlyList<AdbPortRule>> (new [] {
					new AdbPortRule (new AdbPortSpec (AdbProtocol.Tcp, 6000), new AdbPortSpec (AdbProtocol.Tcp, 5000)),
					new AdbPortRule (new AdbPortSpec (AdbProtocol.Tcp, 6001), new AdbPortSpec (AdbProtocol.Tcp, 5001)),
				});
			},
			removeForward: (serial, local, _) => {
				removed.Add ((serial, local));
				return Task.CompletedTask;
			});

		await runner.RemoveAllForwardPortsAsync ("emulator-5554");

		Assert.AreSequenceEqual (new [] { "emulator-5554" }, listedSerials, "ListForwardPortsAsync should be called exactly once with the target serial.");
		Assert.AreEqual (2, removed.Count, "Both listed rules should be removed.");
		Assert.IsTrue (removed.Select (r => r.Serial).All (value => value == "emulator-5554"), "Removes must target only the requested serial.");
		Assert.AreEqual (5000, removed [0].Local.Port);
		Assert.AreEqual (5001, removed [1].Local.Port);
	}

	[TestMethod]
	public async Task RemoveAllForwardPortsAsync_EmptyList_IsNoOp ()
	{
		var removed = new List<(string Serial, AdbPortSpec Local)> ();
		var runner = new RecordingAdbRunner (
			listForwards: (_, __) => Task.FromResult<IReadOnlyList<AdbPortRule>> (Array.Empty<AdbPortRule> ()),
			removeForward: (serial, local, _) => {
				removed.Add ((serial, local));
				return Task.CompletedTask;
			});

		await runner.RemoveAllForwardPortsAsync ("emulator-5554");

		Assert.IsEmpty (removed, "No removes should be issued when the listing is empty.");
	}

	sealed class RecordingAdbRunner : AdbRunner
	{
		readonly Func<string, System.Threading.CancellationToken, Task<IReadOnlyList<AdbPortRule>>> listForwards;
		readonly Func<string, AdbPortSpec, System.Threading.CancellationToken, Task> removeForward;

		public RecordingAdbRunner (
			Func<string, System.Threading.CancellationToken, Task<IReadOnlyList<AdbPortRule>>> listForwards,
			Func<string, AdbPortSpec, System.Threading.CancellationToken, Task> removeForward)
			: base ("/fake/sdk/platform-tools/adb")
		{
			this.listForwards = listForwards;
			this.removeForward = removeForward;
		}

		public override Task<IReadOnlyList<AdbPortRule>> ListForwardPortsAsync (string serial, System.Threading.CancellationToken cancellationToken = default)
			=> listForwards (serial, cancellationToken);

		public override Task RemoveForwardPortAsync (string serial, AdbPortSpec local, System.Threading.CancellationToken cancellationToken = default)
			=> removeForward (serial, local, cancellationToken);
	}

	[TestMethod]
	public async Task ListForwardPortsAsync_EmptySerial_ThrowsArgumentException ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<System.ArgumentException> (
			async () => await runner.ListForwardPortsAsync (""));
	}

	// These tests use a fake 'adb' script to control process output.

	[TestMethod]
	public void ParseLogcatLine_ReadsThreadtimeEntries ()
	{
		var now = new DateTime (2026, 12, 23, 16, 0, 0);
		AdbLogEntry Parse (string line) => AdbRunner.ParseLogcatLine (line, now);

		var entry = Parse ("12-23 15:09:17.428  5517  5518 W MyTag   : hello: world");

		Assert.IsNotNull (entry);
		Assert.AreEqual (new DateTime (2026, 12, 23, 15, 9, 17, 428), entry.Date);
		Assert.AreEqual (5517, entry.Pid);
		Assert.AreEqual (5518, entry.Tid);
		Assert.AreEqual (AdbLogPriority.Warning, entry.Priority);
		Assert.AreEqual ("MyTag", entry.Tag);
		Assert.AreEqual ("hello: world", entry.Message);
		Assert.AreEqual ("12-23 15:09:17.428  5517  5518 W MyTag   : hello: world", entry.Raw);

		var colonInTag = Parse ("12-23 15:09:16.293   712   855 D WifiClientModeImpl[49173:wlan0]:  screen=on");
		Assert.AreEqual ("WifiClientModeImpl[49173:wlan0]", colonInTag.Tag);
		Assert.AreEqual (" screen=on", colonInTag.Message);

		Assert.AreEqual ("", Parse ("12-23 15:09:17.428  5517  5517 I Empty   : ").Message);
		Assert.AreEqual ("", Parse ("12-23 15:09:17.428  5517  5517 I Empty   :").Message);

		Assert.AreSequenceEqual (
			new [] { AdbLogPriority.Verbose, AdbLogPriority.Debug, AdbLogPriority.Info, AdbLogPriority.Warning, AdbLogPriority.Error, AdbLogPriority.Fatal },
			"VDIWEF".Select (priority => Parse ($"01-02 03:04:05.006  1  2 {priority} T: m").Priority).ToArray ());

		Assert.IsNull (Parse ("--------- beginning of main"));
		Assert.IsNull (Parse ("12-23 15:09:17.428  5517  5517 X MyTag   : unknown priority"));
		Assert.IsNull (Parse (""));

		var invalidDate = Parse ("99-99 99:99:99.999  1  2 I T: m");
		Assert.IsNotNull (invalidDate);
		Assert.IsNull (invalidDate.Date);

		// The log has no year: an entry from before New Year belongs to the last one, a device in a time zone ahead of the host
		// can already be in the next one, and 02-29 only exists in a leap year.
		Assert.AreEqual (new DateTime (2026, 12, 31, 23, 50, 0), AdbRunner.ParseLogcatLine ("12-31 23:50:00.000  1  2 I T: m", new DateTime (2027, 1, 1, 0, 30, 0)).Date);
		Assert.AreEqual (new DateTime (2027, 1, 1, 0, 10, 0), AdbRunner.ParseLogcatLine ("01-01 00:10:00.000  1  2 I T: m", new DateTime (2026, 12, 31, 23, 0, 0)).Date);
		Assert.AreEqual (new DateTime (2028, 2, 29, 23, 0, 0), AdbRunner.ParseLogcatLine ("02-29 23:00:00.000  1  2 I T: m", new DateTime (2028, 3, 1, 12, 0, 0)).Date);
	}

	static string CreateFakeAdb (string scriptBody, string windowsScriptBody = null)
	{
		if (OS.IsWindows && windowsScriptBody == null)
			Assert.Inconclusive ("Fake adb tests use bash scripts and are not supported on Windows.");

		var dir = Path.Combine (Path.GetTempPath (), $"fake-adb-{Guid.NewGuid ():N}");
		Directory.CreateDirectory (dir);
		var path = Path.Combine (dir, OS.IsWindows ? "adb.cmd" : "adb");
		File.WriteAllText (path, OS.IsWindows ? "@echo off\r\n" + windowsScriptBody : "#!/bin/bash\n" + scriptBody);
		if (!OS.IsWindows)
			FileUtil.Chmod (path, 0x1ED); // 0755

		return path;
	}

	static void CleanupFakeAdb (string adbPath)
	{
		var dir = Path.GetDirectoryName (adbPath);
		if (dir is { Length: > 0 }) {
			File.Delete (adbPath);
			Directory.Delete (dir);
		}
	}

	[TestMethod]
	public async Task LogcatAsync_PassesOptionsAndReportsEntries ()
	{
		var adbPath = CreateFakeAdb ("""
			echo "$@" >> "$0.args"
			echo "--------- beginning of main"
			echo "12-23 15:09:17.428  5517  5517 I MyTag   : first"
			echo "not a log entry"
			echo "12-23 15:09:18.000  5517  5517 E MyTag   : second"
			""", """
			echo %* >> "%~f0.args"
			echo --------- beginning of main
			echo 12-23 15:09:17.428  5517  5517 I MyTag   : first
			echo not a log entry
			echo 12-23 15:09:18.000  5517  5517 E MyTag   : second
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var streamed = new List<AdbLogEntry> ();

			await runner.StreamLogcatAsync ("emulator-5554", new AdbLogcatOptions { TailLines = 5, FilterSpecs = ["MyTag:I", "*:S"] }, streamed.Add);
			var dumped = await runner.GetLogcatAsync ("emulator-5554");

			Assert.AreSequenceEqual (new [] { "first", "second" }, streamed.Select (entry => entry.Message).ToArray ());
			Assert.AreSequenceEqual (streamed.ToArray (), dumped.ToArray ());
			Assert.AreSequenceEqual (
				new [] { "-s emulator-5554 shell logcat -v threadtime -T 5 -- 'MyTag:I' '*:S'", "-s emulator-5554 shell logcat -v threadtime -d" },
				File.ReadAllLines (adbPath + ".args").Select (line => line.Replace ("\"", "").Trim ()).ToArray ());
		} finally {
			File.Delete (adbPath + ".args");
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task StreamLogcatAsync_CallbackFailureStopsTheStream ()
	{
		var adbPath = CreateFakeAdb ("""
			echo "12-23 15:09:17.428  5517  5517 I MyTag   : first"
			echo "12-23 15:09:18.000  5517  5517 I MyTag   : second"
			""", """
			echo 12-23 15:09:17.428  5517  5517 I MyTag   : first
			echo 12-23 15:09:18.000  5517  5517 I MyTag   : second
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var entries = 0;

			var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException> (
				async () => await runner.StreamLogcatAsync ("emulator-5554", null, entry => {
					entries++;
					throw new InvalidOperationException ("stop");
				}));

			Assert.AreEqual ("stop", failure.Message);
			Assert.AreEqual (1, entries);
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task WaitForPackageManagerAsync_RetriesUntilResponsive ()
	{
		var adbPath = CreateFakeAdb ("""
			if [[ "$3" == "wait-for-device" ]]; then
			    exit 0
			fi
			if [[ "$3" == "shell" && "$4" == "pm" && "$5" == "path" && "$6" == "android" ]]; then
			    count_file="$0.count"
			    count=0
			    if [[ -f "$count_file" ]]; then
			        count=$(cat "$count_file")
			    fi
			    count=$((count + 1))
			    echo "$count" > "$count_file"
			    if [[ "$count" -eq 1 ]]; then
			        echo "cmd: Failure calling service package: Broken pipe (32)" >&2
			        exit 1
			    fi
			    echo "package:/system/framework/framework-res.apk"
			    exit 0
			fi
			exit 1
			""");

		try {
			var runner = new AdbRunner (adbPath);
			await runner.WaitForPackageManagerAsync (
				"emulator-5554",
				TimeSpan.FromSeconds (2),
				TimeSpan.FromMilliseconds (10));

			Assert.AreEqual ("2", File.ReadAllText (adbPath + ".count").Trim ());
		} finally {
			File.Delete (adbPath + ".count");
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task WaitForPackageManagerAsync_TimeoutIncludesLastDiagnostic ()
	{
		var adbPath = CreateFakeAdb ("""
			if [[ "$3" == "wait-for-device" ]]; then
			    exit 0
			fi
			if [[ "$3" == "shell" && "$4" == "pm" && "$5" == "path" && "$6" == "android" ]]; then
			    echo "cmd: Failure calling service package: Broken pipe (32)" >&2
			    exit 1
			fi
			exit 1
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var exception = await Assert.ThrowsExactlyAsync<TimeoutException> (
				async () => await runner.WaitForPackageManagerAsync (
					"emulator-5554",
					TimeSpan.FromSeconds (5),
					TimeSpan.FromMilliseconds (10)));

			Assert.IsNotNull (exception);
			Assert.Contains ("Failure calling service package: Broken pipe (32)", exception.Message);
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task WaitForPackageManagerAsync_CancellationIsNotReportedAsTimeout ()
	{
		var adbPath = CreateFakeAdb ("exit 0");

		try {
			var runner = new AdbRunner (adbPath);
			using var cts = new CancellationTokenSource ();
			cts.Cancel ();

			await Assert.ThrowsExactlyAsync<OperationCanceledException> (
				async () => await runner.WaitForPackageManagerAsync (
					"emulator-5554",
					TimeSpan.FromSeconds (1),
					TimeSpan.FromMilliseconds (10),
					cts.Token));
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task GetEmulatorAvdNameAsync_PrefersGetprop ()
	{
		// getprop returns a value — should be used, emu avd name should NOT be needed
		var adbPath = CreateFakeAdb ("""
			if [[ "$3" == "shell" && "$4" == "getprop" ]]; then
			    echo "My_AVD_Name"
			    exit 0
			fi
			if [[ "$3" == "emu" ]]; then
			    echo "WRONG_NAME"
			    echo "OK"
			    exit 0
			fi
			exit 1
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var name = await runner.GetEmulatorAvdNameAsync ("emulator-5554");
			Assert.AreEqual ("My_AVD_Name", name, "Should return getprop result");
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task GetEmulatorAvdNameAsync_FallsBackToEmuAvdName ()
	{
		// getprop returns empty — should fall back to emu avd name
		var adbPath = CreateFakeAdb ("""
			if [[ "$3" == "shell" && "$4" == "getprop" ]]; then
			    echo ""
			    exit 0
			fi
			if [[ "$3" == "emu" ]]; then
			    echo "Fallback_AVD"
			    echo "OK"
			    exit 0
			fi
			exit 1
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var name = await runner.GetEmulatorAvdNameAsync ("emulator-5554");
			Assert.AreEqual ("Fallback_AVD", name, "Should fall back to emu avd name");
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task GetEmulatorAvdNameAsync_BothFail_ReturnsNull ()
	{
		// Both getprop and emu avd name return empty
		var adbPath = CreateFakeAdb ("""
			echo ""
			exit 0
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var name = await runner.GetEmulatorAvdNameAsync ("emulator-5554");
			Assert.IsNull (name, "Should return null when both methods fail");
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task ListDevicesAsync_SkipsAvdQueryForOfflineEmulators ()
	{
		// adb devices returns one online emulator and one offline emulator.
		// Only the online one should get an AVD name query.
		var adbPath = CreateFakeAdb ("""
			if [[ "$1" == "devices" ]]; then
			    echo "List of devices attached"
			    echo "emulator-5554          device product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1"
			    echo "emulator-5556          offline"
			    exit 0
			fi
			if [[ "$1" == "-s" && "$2" == "emulator-5554" && "$3" == "shell" && "$4" == "getprop" ]]; then
			    echo "Online_AVD"
			    exit 0
			fi
			if [[ "$1" == "-s" && "$2" == "emulator-5556" ]]; then
			    # This should NOT be called for offline emulators.
			    # Return a name anyway so we can detect if it was incorrectly queried.
			    echo "OFFLINE_SHOULD_NOT_APPEAR"
			    exit 0
			fi
			exit 1
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var devices = await runner.ListDevicesAsync ();

			Assert.AreEqual (2, devices.Count, "Should return both emulators");

			var online = devices.First (d => d.Serial == "emulator-5554");
			var offline = devices.First (d => d.Serial == "emulator-5556");

			Assert.AreEqual (AdbDeviceStatus.Online, online.Status);
			Assert.AreEqual ("Online_AVD", online.AvdName, "Online emulator should have AVD name");

			Assert.AreEqual (AdbDeviceStatus.Offline, offline.Status);
			Assert.IsNull (offline.AvdName, "Offline emulator should NOT have AVD name queried");
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task ListDevicesWithoutAvdNamesAsync_SkipsOnlineEmulatorQueries ()
	{
		var adbPath = CreateFakeAdb ("""
			if [[ "$1" == "devices" && "$2" == "-l" ]]; then
			    echo "List of devices attached"
			    echo "emulator-5554          device model:Pixel_7 transport_id:1"
			    exit 0
			fi
			echo queried > "$0.queried"
			exit 1
			""", """
			if "%1"=="devices" if "%2"=="-l" (
			    echo List of devices attached
			    echo emulator-5554          device model:Pixel_7 transport_id:1
			    exit /b 0
			)
			echo queried > "%~f0.queried"
			exit /b 1
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var devices = await runner.ListDevicesWithoutAvdNamesAsync ();

			Assert.AreEqual (1, devices.Count);
			Assert.AreEqual ("emulator-5554", devices [0].Serial);
			Assert.IsNull (devices [0].AvdName);
			Assert.IsFalse (File.Exists (adbPath + ".queried"), "Device listing must not query AVD names");
		} finally {
			File.Delete (adbPath + ".queried");
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task ExecuteShellCommandAsync_ReturnsPackageOutput ()
	{
		var adbPath = CreateFakeAdb ("""
			if [[ "$1" == "-s" && "$2" == "emulator-5554" && "$3" == "shell" && "$4" == "pm" && "$5" == "list" && "$6" == "packages" ]]; then
			    echo "package:com.example.app"
			    echo "package:com.example.other"
			    exit 0
			fi
			exit 1
			""", """
			if "%1"=="-s" if "%2"=="emulator-5554" if "%3"=="shell" if "%4"=="pm" if "%5"=="list" if "%6"=="packages" (
			    echo package:com.example.app
			    echo package:com.example.other
			    exit /b 0
			)
			exit /b 1
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var output = await runner.ExecuteShellCommandAsync ("emulator-5554", "pm", new [] { "list", "packages" });

			Assert.AreEqual ($"package:com.example.app{Environment.NewLine}package:com.example.other", output);
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task ExecuteShellCommandAsync_ThrowsOnFailedPackageQuery ()
	{
		var adbPath = CreateFakeAdb ("""
			if [[ "$1" == "-s" && "$2" == "emulator-5554" && "$3" == "shell" && "$4" == "pm" && "$5" == "list" && "$6" == "packages" ]]; then
			    echo "partial output"
			    echo "Package manager unavailable" >&2
			    exit 42
			fi
			exit 1
			""", """
			if "%1"=="-s" if "%2"=="emulator-5554" if "%3"=="shell" if "%4"=="pm" if "%5"=="list" if "%6"=="packages" (
			    echo partial output
			    echo Package manager unavailable 1>&2
			    exit /b 42
			)
			exit /b 1
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var error = await Assert.ThrowsExactlyAsync<AdbCommandException> (
				async () => await runner.ExecuteShellCommandAsync ("emulator-5554", "pm", new [] { "list", "packages" }));

			Assert.AreEqual ("adb -s emulator-5554 shell pm", error.Command);
			Assert.AreEqual (42, error.ExitCode);
			Assert.AreEqual ("partial output", error.StdOut.Trim ());
			Assert.AreEqual ("Package manager unavailable", error.StdErr.Trim ());
			Assert.AreEqual (
				$"'adb -s emulator-5554 shell pm' failed with exit code 42. stderr:{Environment.NewLine}Package manager unavailable stdout:{Environment.NewLine}partial output",
				error.Message);
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task AdbCommandsCopySuppliedProcessEnvironment ()
	{
		var adbPath = CreateFakeAdb ("""
			if [[ -n "$HOME" ]]; then exit 43; fi
			echo "$ADB_TEST_VALUE" > environment.txt
			if [[ "$1" == "devices" ]]; then
			    echo "List of devices attached"
			    echo "emulator-5554 offline"
			else
			    echo "package:$ADB_TEST_VALUE"
			fi
			""", """
			if defined USERNAME exit /b 43
			echo %ADB_TEST_VALUE% > environment.txt
			if "%1"=="devices" (
			    echo List of devices attached
			    echo emulator-5554 offline
			) else (
			    echo package:%ADB_TEST_VALUE%
			)
			""");
		var directory = Path.GetDirectoryName (adbPath) ?? throw new InvalidOperationException ("The fake adb directory is missing.");
		var marker = Path.Combine (directory, "environment.txt");
		try {
			var startInfo = new ProcessStartInfo { WorkingDirectory = directory };
			startInfo.EnvironmentVariables.Clear ();
			if (Environment.GetEnvironmentVariable ("SystemRoot") is string systemRoot)
				startInfo.EnvironmentVariables ["SystemRoot"] = systemRoot;
			startInfo.EnvironmentVariables ["ADB_TEST_VALUE"] = "com.example.app";
			var messages = new List<string> ();
			var runner = AdbRunner.CreateWithProcessEnvironment (adbPath, startInfo);
			var loggingRunner = AdbRunner.CreateWithProcessEnvironment (adbPath, startInfo, (_, message) => messages.Add (message));
			startInfo.WorkingDirectory = Path.GetTempPath ();
			startInfo.EnvironmentVariables ["ADB_TEST_VALUE"] = "changed";
			await runner.ListDevicesWithoutAvdNamesAsync ();
			Assert.AreEqual ("com.example.app", File.ReadAllText (marker).Trim ());
			await loggingRunner.ListDevicesAsync ();
			Assert.AreEqual ("com.example.app", File.ReadAllText (marker).Trim ());
			Assert.Contains ("Skipping AVD name query", messages.Single ());
			File.Delete (marker);
			Assert.AreEqual ("package:com.example.app",
				await runner.ExecuteShellCommandAsync ("device", "pm", new [] { "list", "packages" }));
			Assert.AreEqual ("com.example.app", File.ReadAllText (marker).Trim ());
		} finally {
			File.Delete (marker);
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task AdbCommandsUseStableWorkingDirectory ()
	{
		var markerName = $"adb-cwd-{Guid.NewGuid ():N}.marker";
		var markerPath = Path.Combine (Path.GetTempPath (), markerName);
		var adbPath = CreateFakeAdb ($"""
			echo launched > "{markerName}"
			if [[ "$1" == "devices" ]]; then
			    echo "List of devices attached"
			else
			    echo "package:com.example.app"
			fi
			""", $"""
			echo launched > "{markerName}"
			if "%1"=="devices" (
			    echo List of devices attached
			) else (
			    echo package:com.example.app
			)
			""");

		try {
			var runner = new AdbRunner (adbPath);
			await runner.ListDevicesWithoutAvdNamesAsync ();
			Assert.IsTrue (File.Exists (markerPath), "Device listing should run in the system temp directory.");

			File.Delete (markerPath);
			await runner.ExecuteShellCommandAsync ("emulator-5554", "pm", new [] { "list", "packages" });
			Assert.IsTrue (File.Exists (markerPath), "Shell commands should run in the system temp directory.");
		} finally {
			File.Delete (markerPath);
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task RunShellAsync_NonZeroExit_ReturnsResultAndStreamsStdout ()
	{
		var adbPath = CreateFakeAdb ("""
			if [[ "$#" -eq 4 && "$1" == "-s" && "$2" == "emulator-5554" && "$3" == "shell" && "$4" == "echo hello world" ]]; then
			    echo "first"
			    echo "second"
			    echo "oops" >&2
			    exit 7
			fi
			exit 1
			""", """
			if "%~1"=="-s" if "%~2"=="emulator-5554" if "%~3"=="shell" if "%~4"=="echo hello world" if "%~5"=="" (
			    echo first
			    echo second
			    echo oops>&2
			    exit /b 7
			)
			exit /b 1
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var lines = new List<string> ();

			var result = await runner.RunShellAsync ("emulator-5554", "echo hello world", lines.Add);

			Assert.AreEqual (7, result.ExitCode);
			Assert.AreEqual ($"first{Environment.NewLine}second{Environment.NewLine}", result.StdOut);
			Assert.AreEqual ("oops", result.StdErr.Trim ());
			Assert.AreSequenceEqual (new [] { "first", "second" }, lines);
		} finally {
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task RunShellAsync_EmptyCommand_ThrowsArgumentException ()
	{
		var runner = new AdbRunner ("/fake/sdk/platform-tools/adb");
		await Assert.ThrowsExactlyAsync<ArgumentException> (
			async () => await runner.RunShellAsync ("emulator-5554", ""));
	}

	[TestMethod]
	public async Task ReversePortAsync_NoRebind_AddsFlagAndReportsConflict ()
	{
		var adbPath = CreateFakeAdb ("""
			echo "$@" >> "$0.args"
			if [[ "$4" == "--no-rebind" ]]; then
			    echo "adb: error: cannot rebind existing socket" >&2
			    exit 1
			fi
			exit 0
			""", """
			echo %* >> "%~f0.args"
			if "%~4"=="--no-rebind" (
			    echo adb: error: cannot rebind existing socket 1>&2
			    exit /b 1
			)
			exit /b 0
			""");

		try {
			var runner = new AdbRunner (adbPath);
			var remote = new AdbPortSpec (AdbProtocol.Tcp, 5000);
			var local = new AdbPortSpec (AdbProtocol.Tcp, 5001);

			await runner.ReversePortAsync ("emulator-5554", remote, local);
			var error = await Assert.ThrowsExactlyAsync<AdbCommandException> (
				async () => await runner.ReversePortAsync ("emulator-5554", remote, local, noRebind: true));

			Assert.AreEqual ("adb -s emulator-5554 reverse --no-rebind tcp:5000 tcp:5001", error.Command);
			Assert.AreEqual (1, error.ExitCode);
			Assert.Contains ("cannot rebind existing socket", error.StdErr);
			Assert.AreSequenceEqual (
				new [] { "-s emulator-5554 reverse tcp:5000 tcp:5001", "-s emulator-5554 reverse --no-rebind tcp:5000 tcp:5001" },
				File.ReadAllLines (adbPath + ".args").Select (line => line.Trim ()).ToArray ());
		} finally {
			File.Delete (adbPath + ".args");
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task ReversePortAsync_Cancellation_KillsAdbAndThrowsOperationCanceled ()
	{
		// No .cmd variant: a batch file can only wait in a child process, which keeps adb's output pipes open after the kill.
		var adbPath = CreateFakeAdb ("""
			echo started > "$0.started"
			exec sleep 60
			""");
		var started = adbPath + ".started";

		try {
			var runner = new AdbRunner (adbPath);
			using var cts = new CancellationTokenSource ();
			var reverse = runner.ReversePortAsync (
				"emulator-5554", new AdbPortSpec (AdbProtocol.Tcp, 5000), new AdbPortSpec (AdbProtocol.Tcp, 5001), noRebind: true, cts.Token);

			var wait = Stopwatch.StartNew ();
			while (!File.Exists (started) && wait.Elapsed < TimeSpan.FromSeconds (30))
				await Task.Delay (20);
			Assert.IsTrue (File.Exists (started), "The fake adb should have started.");

			var cancel = Stopwatch.StartNew ();
			cts.Cancel ();
			await Assert.ThrowsExactlyAsync<OperationCanceledException> (async () => await reverse);
			Assert.IsTrue (cancel.Elapsed < TimeSpan.FromSeconds (30), "Cancelling should kill adb instead of waiting for it to exit.");
		} finally {
			File.Delete (started);
			CleanupFakeAdb (adbPath);
		}
	}

	[TestMethod]
	public async Task ForwardPortAsync_JdwpRemote_AllowsProcessIdAbove65535 ()
	{
		var adbPath = CreateFakeAdb ("""
			echo "$@" > "$0.args"
			exit 0
			""", """
			echo %* > "%~f0.args"
			exit /b 0
			""");

		try {
			var runner = new AdbRunner (adbPath);

			await runner.ForwardPortAsync ("emulator-5554", new AdbPortSpec (AdbProtocol.Tcp, 8700), new AdbPortSpec (AdbProtocol.Jdwp, 70000));

			Assert.AreEqual ("-s emulator-5554 forward tcp:8700 jdwp:70000", File.ReadAllText (adbPath + ".args").Trim ());
		} finally {
			File.Delete (adbPath + ".args");
			CleanupFakeAdb (adbPath);
		}
	}
}
