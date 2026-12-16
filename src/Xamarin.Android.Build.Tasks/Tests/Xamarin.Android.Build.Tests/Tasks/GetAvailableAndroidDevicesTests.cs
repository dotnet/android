using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xamarin.Android.Tasks;
using Xamarin.Android.Tools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	public class GetAvailableAndroidDevicesTests : BaseTest
	{
		List<BuildErrorEventArgs> errors;
		List<BuildWarningEventArgs> warnings;
		List<BuildMessageEventArgs> messages;
		MockBuildEngine engine;

		[TestInitialize]
		public void Setup ()
		{
			engine = new MockBuildEngine (Console.Out, errors = [], warnings = [], messages = []);
		}

		/// <summary>
		/// Mock version of GetAvailableAndroidDevices that returns known AVD names
		/// </summary>
		class MockGetAvailableAndroidDevices : GetAvailableAndroidDevices
		{
			// Real AVD names from 'emulator -list-avds' can have mixed case, underscores, and dashes
			readonly Dictionary<string, string> AvdNames = new () {
				{ "emulator-5554", "pixel_7_-_api_35" },
				{ "emulator-5556", "Pixel_9_Pro_XL" }
			};

			public List<string> MockAvailableEmulators { get; set; } = [];

			protected override string? GetEmulatorAvdName (string serial)
			{
				if (AvdNames.TryGetValue (serial, out var name))
					return name;
				return null;
			}

			/// <summary>
			/// Public accessor for tests to call the protected GetEmulatorAvdName.
			/// </summary>
			public string? GetEmulatorAvdNameForTest (string serial) => GetEmulatorAvdName (serial);

			protected override List<string> GetAvailableEmulators ()
			{
				return MockAvailableEmulators;
			}
		}

		/// <summary>
		/// Helper method that parses adb output using AdbRunner, applies mock AVD name resolution,
		/// and converts to ITaskItem array via GetAvailableAndroidDevices.ConvertToTaskItems.
		/// </summary>
		ITaskItem [] ParseAdbDevicesOutput (MockGetAvailableAndroidDevices task, List<string> lines)
		{
			var devices = AdbRunner.ParseAdbDevicesOutput (lines);

			// Apply AVD name resolution for emulators (same logic as RunTask)
			foreach (var device in devices) {
				if (device.Type == AdbDeviceType.Emulator) {
					device.AvdName = task.GetEmulatorAvdNameForTest (device.Serial);
					device.Description = AdbRunner.BuildDeviceDescription (device);
				}
			}

			return GetAvailableAndroidDevices.ConvertToTaskItems (devices);
		}

		[TestMethod]
		public void ParseRealWorldData ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			// Real data from adb devices -l
			var lines = new List<string> {
				"List of devices attached",
				"0A041FDD400327         device product:redfin model:Pixel_5 device:redfin transport_id:2",
				"emulator-5554          device product:sdk_gphone64_x86_64 model:sdk_gphone64_x86_64 device:emu64xa transport_id:1"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (2, devices.Length, "Should return two devices");

			// First device: Pixel 5 (physical device)
			var device1 = devices [0];
			Assert.AreEqual ("0A041FDD400327", device1.ItemSpec, "Device serial should match");
			Assert.AreEqual ("Device", device1.GetMetadata ("Type"), "Type should be Device");
			Assert.AreEqual ("Online", device1.GetMetadata ("Status"), "Status should be Online");
			Assert.AreEqual ("Pixel 5", device1.GetMetadata ("Description"), "Description should be 'Pixel 5'");
			Assert.AreEqual ("Pixel_5", device1.GetMetadata ("Model"), "Model metadata should be 'Pixel_5'");
			Assert.AreEqual ("redfin", device1.GetMetadata ("Product"), "Product metadata should be 'redfin'");
			Assert.AreEqual ("redfin", device1.GetMetadata ("Device"), "Device metadata should be 'redfin'");
			Assert.AreEqual ("2", device1.GetMetadata ("TransportId"), "TransportId should be '2'");

			// Second device: Emulator - should have AVD name replacement applied
			var device2 = devices [1];
			Assert.AreEqual ("emulator-5554", device2.ItemSpec, "Emulator serial should match");
			Assert.AreEqual ("Emulator", device2.GetMetadata ("Type"), "Type should be Emulator");
			Assert.AreEqual ("Online", device2.GetMetadata ("Status"), "Status should be Online");
			Assert.AreEqual ("Pixel 7 - API 35", device2.GetMetadata ("Description"), "Description should be replaced with AVD name");
			Assert.AreEqual ("pixel_7_-_api_35", device2.GetMetadata ("AvdName"), "AvdName metadata should be raw AVD name");
			Assert.AreEqual ("sdk_gphone64_x86_64", device2.GetMetadata ("Model"), "Model metadata should be 'sdk_gphone64_x86_64'");
			Assert.AreEqual ("sdk_gphone64_x86_64", device2.GetMetadata ("Product"), "Product metadata should be 'sdk_gphone64_x86_64'");
			Assert.AreEqual ("emu64xa", device2.GetMetadata ("Device"), "Device metadata should be 'emu64xa'");
			Assert.AreEqual ("1", device2.GetMetadata ("TransportId"), "TransportId should be '1'");
		}

		[TestMethod]
		public void ParseEmptyOutput ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				""
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (0, devices.Length, "Should return no devices for empty list");
		}

		[TestMethod]
		public void ParseSingleEmulator ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"emulator-5554          device product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (1, devices.Length, "Should return one device");
			var device = devices [0];
			Assert.AreEqual ("emulator-5554", device.ItemSpec, "Device serial should match");
			Assert.AreEqual ("Emulator", device.GetMetadata ("Type"), "Type should be Emulator");
			Assert.AreEqual ("Online", device.GetMetadata ("Status"), "Status should be Online");
			Assert.AreEqual ("Pixel 7 - API 35", device.GetMetadata ("Description"), "Description should be replaced with AVD name");
			Assert.AreEqual ("pixel_7_-_api_35", device.GetMetadata ("AvdName"), "AvdName should be raw AVD name");
			Assert.AreEqual ("sdk_gphone64_arm64", device.GetMetadata ("Model"), "Model metadata should be present");
			Assert.AreEqual ("1", device.GetMetadata ("TransportId"), "TransportId should be present");
		}

		[TestMethod]
		public void ParseSinglePhysicalDevice ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"0A041FDD400327         device usb:1-1 product:raven model:Pixel_6_Pro device:raven transport_id:2"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (1, devices.Length, "Should return one device");
			var device = devices [0];
			Assert.AreEqual ("0A041FDD400327", device.ItemSpec, "Device serial should match");
			Assert.AreEqual ("Device", device.GetMetadata ("Type"), "Type should be Device");
			Assert.AreEqual ("Online", device.GetMetadata ("Status"), "Status should be Online");
			Assert.AreEqual ("Pixel 6 Pro", device.GetMetadata ("Description"), "Description should be cleaned up");
			Assert.AreEqual ("Pixel_6_Pro", device.GetMetadata ("Model"), "Model metadata should be present");
			Assert.AreEqual ("raven", device.GetMetadata ("Product"), "Product metadata should be present");
			Assert.AreEqual ("2", device.GetMetadata ("TransportId"), "TransportId should be present");
		}

		[TestMethod]
		public void ParseMultipleDevices ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"emulator-5554          device product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1",
				"emulator-5556          device product:sdk_gphone64_x86_64 model:sdk_gphone64_x86_64 device:emu64x transport_id:3",
				"0A041FDD400327         device usb:1-1 product:raven model:Pixel_6_Pro device:raven transport_id:2"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (3, devices.Length, "Should return three devices");

			Assert.AreEqual ("emulator-5554", devices [0].ItemSpec);
			Assert.AreEqual ("Emulator", devices [0].GetMetadata ("Type"));
			Assert.AreEqual ("Online", devices [0].GetMetadata ("Status"));
			Assert.AreEqual ("Pixel 7 - API 35", devices [0].GetMetadata ("Description"), "Emulator should have AVD name");

			Assert.AreEqual ("emulator-5556", devices [1].ItemSpec);
			Assert.AreEqual ("Emulator", devices [1].GetMetadata ("Type"));
			Assert.AreEqual ("Online", devices [1].GetMetadata ("Status"));
			Assert.AreEqual ("Pixel 9 Pro XL", devices [1].GetMetadata ("Description"), "Emulator should have AVD name");

			Assert.AreEqual ("0A041FDD400327", devices [2].ItemSpec);
			Assert.AreEqual ("Device", devices [2].GetMetadata ("Type"));
			Assert.AreEqual ("Online", devices [2].GetMetadata ("Status"));
			Assert.AreEqual ("Pixel 6 Pro", devices [2].GetMetadata ("Description"), "Physical device should use model name");
		}

		[TestMethod]
		public void ParseOfflineDevice ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"emulator-5554          offline product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (1, devices.Length, "Should return one device");
			var device = devices [0];
			Assert.AreEqual ("emulator-5554", device.ItemSpec);
			Assert.AreEqual ("Offline", device.GetMetadata ("Status"), "Status should be Offline");
			Assert.AreEqual ("Pixel 7 - API 35", device.GetMetadata ("Description"), "Offline emulator should still get AVD name");
		}

		[TestMethod]
		public void ParseUnauthorizedDevice ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"0A041FDD400327         unauthorized usb:1-1"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (1, devices.Length, "Should return one device");
			var device = devices [0];
			Assert.AreEqual ("0A041FDD400327", device.ItemSpec);
			Assert.AreEqual ("Unauthorized", device.GetMetadata ("Status"), "Status should be Unauthorized");
			Assert.AreEqual ("Device", device.GetMetadata ("Type"));
		}

		[TestMethod]
		public void ParseNoPermissionsDevice ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"????????????????       no permissions usb:1-1"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (1, devices.Length, "Should return one device");
			var device = devices [0];
			Assert.AreEqual ("????????????????", device.ItemSpec);
			Assert.AreEqual ("NoPermissions", device.GetMetadata ("Status"), "Status should be NoPermissions");
		}

		[TestMethod]
		public void ParseDeviceWithMinimalMetadata ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"ABC123                 device"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (1, devices.Length, "Should return one device");
			var device = devices [0];
			Assert.AreEqual ("ABC123", device.ItemSpec);
			Assert.AreEqual ("Device", device.GetMetadata ("Type"));
			Assert.AreEqual ("Online", device.GetMetadata ("Status"));
			Assert.AreEqual ("ABC123", device.GetMetadata ("Description"), "Description should fall back to serial");
		}

		[TestMethod]
		public void ParseDeviceWithProductOnly ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"emulator-5554          device product:aosp_x86_64"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (1, devices.Length, "Should return one device");
			var device = devices [0];
			Assert.AreEqual ("Pixel 7 - API 35", device.GetMetadata ("Description"), "Emulator should get AVD name replacement");
			Assert.AreEqual ("aosp_x86_64", device.GetMetadata ("Product"));
		}

		[TestMethod]
		public void ParseInvalidLines ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"",
				"   ",
				"Some random text",
				"* daemon not running; starting now at tcp:5037",
				"* daemon started successfully",
				"emulator-5554          device product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (1, devices.Length, "Should only return valid device lines");
			Assert.AreEqual ("emulator-5554", devices [0].ItemSpec);
			Assert.AreEqual ("Pixel 7 - API 35", devices [0].GetMetadata ("Description"), "Emulator should have AVD name");
		}

		[TestMethod]
		public void ParseMixedDeviceStates ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"emulator-5554          device product:sdk_gphone64_arm64 model:Pixel_7 device:emu64a",
				"emulator-5556          offline",
				"0A041FDD400327         device usb:1-1 product:raven model:Pixel_6_Pro",
				"0B123456789ABC         unauthorized usb:1-2"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (4, devices.Length, "Should return all devices regardless of state");

			Assert.AreEqual ("Online", devices [0].GetMetadata ("Status"));
			Assert.AreEqual ("Pixel 7 - API 35", devices [0].GetMetadata ("Description"), "Emulator should have AVD name");

			Assert.AreEqual ("Offline", devices [1].GetMetadata ("Status"));
			Assert.AreEqual ("Pixel 9 Pro XL", devices [1].GetMetadata ("Description"), "Offline emulator should still get AVD name");

			Assert.AreEqual ("Online", devices [2].GetMetadata ("Status"));
			Assert.AreEqual ("Pixel 6 Pro", devices [2].GetMetadata ("Description"));

			Assert.AreEqual ("Unauthorized", devices [3].GetMetadata ("Status"));
		}

		[TestMethod]
		public void ParseDeviceWithSpecialCharacters ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			var lines = new List<string> {
				"List of devices attached",
				"192.168.1.100:5555     device product:sdk_gphone64_arm64 model:Remote_Device"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (1, devices.Length, "Should handle IP:port format devices");
			var device = devices [0];
			Assert.AreEqual ("192.168.1.100:5555", device.ItemSpec);
			Assert.AreEqual ("Device", device.GetMetadata ("Type"), "IP devices should be classified as Device not Emulator");
			Assert.AreEqual ("Remote Device", device.GetMetadata ("Description"));
		}

		[TestMethod]
		public void DescriptionPriorityOrder ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			// Test that model takes priority over product
			var lines1 = new List<string> {
				"List of devices attached",
				"device1                device product:product_name model:model_name device:device_name"
			};
			var devices1 = ParseAdbDevicesOutput (task, lines1);
			Assert.AreEqual ("model name", devices1 [0].GetMetadata ("Description"), "Model should have highest priority");

			// Test that product takes priority over device name when model is missing
			var lines2 = new List<string> {
				"List of devices attached",
				"device2                device product:product_name device:device_name"
			};
			var devices2 = ParseAdbDevicesOutput (task, lines2);
			Assert.AreEqual ("product name", devices2 [0].GetMetadata ("Description"), "Product should have second priority");

			// Test that device name is used when model and product are missing
			var lines3 = new List<string> {
				"List of devices attached",
				"device3                device device:device_name"
			};
			var devices3 = ParseAdbDevicesOutput (task, lines3);
			Assert.AreEqual ("device name", devices3 [0].GetMetadata ("Description"), "Device should have third priority");
		}

		[TestMethod]
		public void ParseAdbDaemonStarting ()
		{
			var task = new MockGetAvailableAndroidDevices {
				BuildEngine = engine,
			};

			// Output when adb daemon is not running and starting up
			var lines = new List<string> {
				"* daemon not running; starting now at tcp:5037",
				"* daemon started successfully",
				"List of devices attached",
				"emulator-5554          device product:sdk_gphone64_arm64 model:sdk_gphone64_arm64 device:emu64a transport_id:1",
				"0A041FDD400327         device usb:1-1 product:raven model:Pixel_6_Pro device:raven transport_id:2"
			};

			var devices = ParseAdbDevicesOutput (task, lines);

			Assert.AreEqual (2, devices.Length, "Should parse devices even with daemon startup messages");

			// First device - emulator
			var emulator = devices [0];
			Assert.AreEqual ("emulator-5554", emulator.ItemSpec);
			Assert.AreEqual ("Pixel 7 - API 35", emulator.GetMetadata ("Description"), "Emulator should get AVD name");
			Assert.AreEqual ("Emulator", emulator.GetMetadata ("Type"));
			Assert.AreEqual ("Online", emulator.GetMetadata ("Status"));

			// Second device - physical device
			var physical = devices [1];
			Assert.AreEqual ("0A041FDD400327", physical.ItemSpec);
			Assert.AreEqual ("Pixel 6 Pro", physical.GetMetadata ("Description"));
			Assert.AreEqual ("Device", physical.GetMetadata ("Type"));
			Assert.AreEqual ("Online", physical.GetMetadata ("Status"));
		}

		[TestMethod]
		public void MergeDevicesAndEmulators_NoEmulators_ReturnsAdbDevicesOnly ()
		{
			var adbDevices = new List<AdbDeviceInfo> {
				CreateDeviceInfo ("0A041FDD400327", "Pixel 5", AdbDeviceType.Device, AdbDeviceStatus.Online),
			};
			var availableEmulators = new List<string> ();

			var merged = AdbRunner.MergeDevicesAndEmulators (adbDevices, availableEmulators);
			var result = GetAvailableAndroidDevices.ConvertToTaskItems (merged);

			Assert.AreEqual (1, result.Length, "Should return only adb devices");
			Assert.AreEqual ("0A041FDD400327", result [0].ItemSpec);
		}

		[TestMethod]
		public void MergeDevicesAndEmulators_NoRunningEmulators_AddsAllAvailableEmulators ()
		{
			var adbDevices = new List<AdbDeviceInfo> {
				CreateDeviceInfo ("0A041FDD400327", "Pixel 5", AdbDeviceType.Device, AdbDeviceStatus.Online),
			};
			var availableEmulators = new List<string> { "pixel_7_api_35", "pixel_9_api_36" };

			var merged = AdbRunner.MergeDevicesAndEmulators (adbDevices, availableEmulators);
			var result = GetAvailableAndroidDevices.ConvertToTaskItems (merged);

			Assert.AreEqual (3, result.Length, "Should return adb device + 2 available emulators");

			// First item: physical device (online, sorted first)
			Assert.AreEqual ("0A041FDD400327", result [0].ItemSpec);

			// Second item: non-running emulator (sorted alphabetically by description)
			Assert.AreEqual ("pixel_7_api_35", result [1].ItemSpec, "Non-running emulator ItemSpec should be AVD name");
			Assert.AreEqual ("Emulator", result [1].GetMetadata ("Type"));
			Assert.AreEqual ("NotRunning", result [1].GetMetadata ("Status"));
			Assert.AreEqual ("pixel_7_api_35", result [1].GetMetadata ("AvdName"));
			Assert.AreEqual ("Pixel 7 API 35 (Not Running)", result [1].GetMetadata ("Description"));

			// Third item: non-running emulator
			Assert.AreEqual ("pixel_9_api_36", result [2].ItemSpec);
			Assert.AreEqual ("NotRunning", result [2].GetMetadata ("Status"));
			Assert.AreEqual ("Pixel 9 API 36 (Not Running)", result [2].GetMetadata ("Description"));
		}

		[TestMethod]
		public void MergeDevicesAndEmulators_RunningEmulator_NoDuplicate ()
		{
			// Emulator is running (has adb entry with AvdName metadata)
			var runningEmulator = CreateDeviceInfo ("emulator-5554", "Pixel 7 API 35", AdbDeviceType.Emulator, AdbDeviceStatus.Online);
			runningEmulator.AvdName = "pixel_7_api_35";

			var adbDevices = new List<AdbDeviceInfo> { runningEmulator };
			var availableEmulators = new List<string> { "pixel_7_api_35" };

			var merged = AdbRunner.MergeDevicesAndEmulators (adbDevices, availableEmulators);
			var result = GetAvailableAndroidDevices.ConvertToTaskItems (merged);

			Assert.AreEqual (1, result.Length, "Should not duplicate running emulator");
			Assert.AreEqual ("emulator-5554", result [0].ItemSpec, "Should keep the running emulator entry");
			Assert.AreEqual ("Online", result [0].GetMetadata ("Status"));
		}

		[TestMethod]
		public void MergeDevicesAndEmulators_MixedRunningAndNotRunning ()
		{
			// One emulator is running
			var runningEmulator = CreateDeviceInfo ("emulator-5554", "Pixel 7 API 35", AdbDeviceType.Emulator, AdbDeviceStatus.Online);
			runningEmulator.AvdName = "pixel_7_api_35";

			var physicalDevice = CreateDeviceInfo ("0A041FDD400327", "Pixel 5", AdbDeviceType.Device, AdbDeviceStatus.Online);

			var adbDevices = new List<AdbDeviceInfo> { runningEmulator, physicalDevice };
			var availableEmulators = new List<string> { "pixel_7_api_35", "pixel_9_api_36", "nexus_5_api_30" };

			var merged = AdbRunner.MergeDevicesAndEmulators (adbDevices, availableEmulators);
			var result = GetAvailableAndroidDevices.ConvertToTaskItems (merged);

			Assert.AreEqual (4, result.Length, "Should have: 1 running emulator + 1 device + 2 non-running emulators");

			// Online devices come first, sorted alphabetically by description
			Assert.AreEqual ("0A041FDD400327", result [0].ItemSpec);
			Assert.AreEqual ("Online", result [0].GetMetadata ("Status"));

			Assert.AreEqual ("emulator-5554", result [1].ItemSpec);
			Assert.AreEqual ("Online", result [1].GetMetadata ("Status"));

			// Non-running emulators come second, sorted alphabetically by description
			Assert.AreEqual ("nexus_5_api_30", result [2].ItemSpec);
			Assert.AreEqual ("NotRunning", result [2].GetMetadata ("Status"));
			Assert.AreEqual ("Nexus 5 API 30 (Not Running)", result [2].GetMetadata ("Description"));

			Assert.AreEqual ("pixel_9_api_36", result [3].ItemSpec);
			Assert.AreEqual ("NotRunning", result [3].GetMetadata ("Status"));
			Assert.AreEqual ("Pixel 9 API 36 (Not Running)", result [3].GetMetadata ("Description"));
		}

		[TestMethod]
		public void MergeDevicesAndEmulators_CaseInsensitiveAvdNameMatching ()
		{
			// Running emulator with different case
			var runningEmulator = CreateDeviceInfo ("emulator-5554", "Pixel 7 API 35", AdbDeviceType.Emulator, AdbDeviceStatus.Online);
			runningEmulator.AvdName = "Pixel_7_API_35";

			var adbDevices = new List<AdbDeviceInfo> { runningEmulator };
			var availableEmulators = new List<string> { "pixel_7_api_35" }; // lowercase

			var merged = AdbRunner.MergeDevicesAndEmulators (adbDevices, availableEmulators);
			var result = GetAvailableAndroidDevices.ConvertToTaskItems (merged);

			Assert.AreEqual (1, result.Length, "Should match AVD names case-insensitively");
			Assert.AreEqual ("emulator-5554", result [0].ItemSpec);
		}

		[TestMethod]
		public void MergeDevicesAndEmulators_EmptyAdbDevices_ReturnsAllAvailableEmulators ()
		{
			var adbDevices = new List<AdbDeviceInfo> ();
			var availableEmulators = new List<string> { "pixel_7_api_35", "pixel_9_api_36" };

			var merged = AdbRunner.MergeDevicesAndEmulators (adbDevices, availableEmulators);
			var result = GetAvailableAndroidDevices.ConvertToTaskItems (merged);

			Assert.AreEqual (2, result.Length, "Should return all available emulators");
			Assert.AreEqual ("pixel_7_api_35", result [0].ItemSpec);
			Assert.AreEqual ("Pixel 7 API 35 (Not Running)", result [0].GetMetadata ("Description"));
			Assert.AreEqual ("pixel_9_api_36", result [1].ItemSpec);
			Assert.AreEqual ("Pixel 9 API 36 (Not Running)", result [1].GetMetadata ("Description"));
		}

		[TestMethod]
		public void MergeDevicesAndEmulators_AllEmulatorsRunning_NoDuplicates ()
		{
			var emulator1 = CreateDeviceInfo ("emulator-5554", "Pixel 7 API 35", AdbDeviceType.Emulator, AdbDeviceStatus.Online);
			emulator1.AvdName = "pixel_7_api_35";

			var emulator2 = CreateDeviceInfo ("emulator-5556", "Pixel 9 API 36", AdbDeviceType.Emulator, AdbDeviceStatus.Online);
			emulator2.AvdName = "pixel_9_api_36";

			var adbDevices = new List<AdbDeviceInfo> { emulator1, emulator2 };
			var availableEmulators = new List<string> { "pixel_7_api_35", "pixel_9_api_36" };

			var merged = AdbRunner.MergeDevicesAndEmulators (adbDevices, availableEmulators);
			var result = GetAvailableAndroidDevices.ConvertToTaskItems (merged);

			Assert.AreEqual (2, result.Length, "Should not add duplicates when all emulators are running");
			Assert.AreEqual ("Pixel 7 API 35", result [0].GetMetadata ("Description"), "First should be alphabetically first");
			Assert.AreEqual ("Pixel 9 API 36", result [1].GetMetadata ("Description"), "Second should be alphabetically second");
			Assert.IsTrue (result.All (d => d.GetMetadata ("Status") == "Online"), "All should be Online (running)");
		}

		[TestMethod]
		public void MergeDevicesAndEmulators_NonRunningEmulatorHasFormattedDescription ()
		{
			var adbDevices = new List<AdbDeviceInfo> ();
			var availableEmulators = new List<string> { "pixel_7_pro_api_35" };

			var merged = AdbRunner.MergeDevicesAndEmulators (adbDevices, availableEmulators);
			var result = GetAvailableAndroidDevices.ConvertToTaskItems (merged);

			Assert.AreEqual (1, result.Length);
			Assert.AreEqual ("Pixel 7 Pro API 35 (Not Running)", result [0].GetMetadata ("Description"), "Description should be formatted with (Not Running) suffix");
		}

		[TestMethod]
		public void FilterDevicesForSelection_SingleOnlineDevice_WithNonRunningEmulators_ReturnsOnlyOnline ()
		{
			var devices = new List<AdbDeviceInfo> {
				CreateDeviceInfo ("emulator-5554", "Pixel 8 API 36 X64", AdbDeviceType.Emulator, AdbDeviceStatus.Online),
				CreateDeviceInfo ("pixel_3_xl_api_22_arm", "Pixel 3 XL API 22 Arm (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
				CreateDeviceInfo ("pixel_3_xl_api_22_x86", "Pixel 3 XL API 22 X86 (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
				CreateDeviceInfo ("pixel_4_api_30_amd64", "Pixel 4 API 30 Amd64 (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
			};

			var filtered = GetAvailableAndroidDevices.FilterDevicesForSelection (devices);

			Assert.AreEqual (1, filtered.Count, "Should return only the single running device");
			Assert.AreEqual ("emulator-5554", filtered [0].Serial);
			Assert.AreEqual (AdbDeviceStatus.Online, filtered [0].Status);
		}

		[TestMethod]
		public void FilterDevicesForSelection_SinglePhysicalDevice_WithNonRunningEmulators_ReturnsOnlyOnline ()
		{
			var devices = new List<AdbDeviceInfo> {
				CreateDeviceInfo ("0A041FDD400327", "Pixel 5", AdbDeviceType.Device, AdbDeviceStatus.Online),
				CreateDeviceInfo ("pixel_7_api_35", "Pixel 7 API 35 (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
				CreateDeviceInfo ("pixel_9_api_36", "Pixel 9 API 36 (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
			};

			var filtered = GetAvailableAndroidDevices.FilterDevicesForSelection (devices);

			Assert.AreEqual (1, filtered.Count, "Should return only the single running physical device");
			Assert.AreEqual ("0A041FDD400327", filtered [0].Serial);
		}

		[TestMethod]
		public void FilterDevicesForSelection_MultipleOnlineDevices_ReturnsOnlyOnline ()
		{
			var devices = new List<AdbDeviceInfo> {
				CreateDeviceInfo ("0A041FDD400327", "Pixel 5", AdbDeviceType.Device, AdbDeviceStatus.Online),
				CreateDeviceInfo ("emulator-5554", "Pixel 8 API 36", AdbDeviceType.Emulator, AdbDeviceStatus.Online),
				CreateDeviceInfo ("pixel_7_api_35", "Pixel 7 API 35 (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
			};

			var filtered = GetAvailableAndroidDevices.FilterDevicesForSelection (devices);

			Assert.AreEqual (2, filtered.Count, "Should return only the 2 online devices");
			Assert.IsTrue (filtered.All (d => d.Status == AdbDeviceStatus.Online), "All returned devices should be online");
		}

		[TestMethod]
		public void FilterDevicesForSelection_NoOnlineDevices_ReturnsAll ()
		{
			var devices = new List<AdbDeviceInfo> {
				CreateDeviceInfo ("pixel_7_api_35", "Pixel 7 API 35 (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
				CreateDeviceInfo ("pixel_9_api_36", "Pixel 9 API 36 (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
			};

			var filtered = GetAvailableAndroidDevices.FilterDevicesForSelection (devices);

			Assert.AreEqual (2, filtered.Count, "Should return all devices when none are online");
		}

		[TestMethod]
		public void FilterDevicesForSelection_EmptyList_ReturnsEmpty ()
		{
			var devices = new List<AdbDeviceInfo> ();

			var filtered = GetAvailableAndroidDevices.FilterDevicesForSelection (devices);

			Assert.AreEqual (0, filtered.Count, "Should return empty list");
		}

		[TestMethod]
		public void FilterDevicesForSelection_OnlineDeviceWithOfflineDevice_ReturnsOnlyOnline ()
		{
			var devices = new List<AdbDeviceInfo> {
				CreateDeviceInfo ("0A041FDD400327", "Pixel 5", AdbDeviceType.Device, AdbDeviceStatus.Online),
				CreateDeviceInfo ("DEADBEEF123456", "Pixel 3", AdbDeviceType.Device, AdbDeviceStatus.Offline),
				CreateDeviceInfo ("pixel_7_api_35", "Pixel 7 API 35 (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
			};

			var filtered = GetAvailableAndroidDevices.FilterDevicesForSelection (devices);

			Assert.AreEqual (1, filtered.Count, "Should return only the online device, filtering offline and non-running");
			Assert.AreEqual ("0A041FDD400327", filtered [0].Serial);
		}

		[TestMethod]
		public void FilterDevicesForSelection_OnlineDeviceWithUnauthorizedDevice_ReturnsOnlyOnline ()
		{
			var devices = new List<AdbDeviceInfo> {
				CreateDeviceInfo ("0A041FDD400327", "Pixel 5", AdbDeviceType.Device, AdbDeviceStatus.Online),
				CreateDeviceInfo ("UNAUTHORIZED001", "Unknown", AdbDeviceType.Device, AdbDeviceStatus.Unauthorized),
				CreateDeviceInfo ("pixel_7_api_35", "Pixel 7 API 35 (Not Running)", AdbDeviceType.Emulator, AdbDeviceStatus.NotRunning),
			};

			var filtered = GetAvailableAndroidDevices.FilterDevicesForSelection (devices);

			Assert.AreEqual (1, filtered.Count, "Should return only the online device, filtering unauthorized and non-running");
			Assert.AreEqual ("0A041FDD400327", filtered [0].Serial);
		}

		class GetAvailableAndroidDevicesWithEmulators : GetAvailableAndroidDevices
		{
			public List<string> AvailableEmulators { get; set; } = [];

			protected override List<string> GetAvailableEmulators () => AvailableEmulators;
		}

		[TestMethod]
		[DataRow ("MAUI_Emulator_API_36", "MAUI Emulator API 36", true)]
		[DataRow ("OK", "OK", true)]
		[DataRow ("MAUI_Emulator_API_36", "MAUI Emulator API 36", false)]
		public void RunningEmulatorUsesAvdName (string avdName, string description, bool useGetprop)
		{
			var directory = Path.Combine (Path.GetTempPath (), "get-devices-" + Guid.NewGuid ().ToString ("N"));
			Directory.CreateDirectory (directory);
			try {
				string adb = OperatingSystem.IsWindows () ? "adb.cmd" : "adb";
				string windowsGetpropOutput = useGetprop ? $"echo {avdName}" : "echo.";
				string windowsEmuOutput = useGetprop ? "echo." : $"echo OK\r\necho {avdName}";
				string unixGetpropOutput = useGetprop ? $"echo {avdName}" : ":";
				string unixEmuOutput = useGetprop ? ":" : $"echo OK\necho {avdName}";
				File.WriteAllText (Path.Combine (directory, adb), OperatingSystem.IsWindows () ? $"""
					@echo off
					if "%1"=="devices" (
					    echo List of devices attached
					    echo emulator-5554          device product:sdk_gphone64_x86_64 model:sdk_gphone64_x86_64 device:emu64xa transport_id:1
					    exit /b 0
					)
					if "%3"=="shell" if "%4"=="getprop" if "%5"=="ro.boot.qemu.avd_name" (
					    {windowsGetpropOutput}
					    exit /b 0
					)
					if "%3"=="emu" if "%4"=="avd" if "%5"=="name" (
					    {windowsEmuOutput}
					    exit /b 0
					)
					exit /b 0
					""" : $"""
					#!/bin/sh
					if [ "$1" = devices ]; then
					    echo 'List of devices attached'
					    echo 'emulator-5554          device product:sdk_gphone64_x86_64 model:sdk_gphone64_x86_64 device:emu64xa transport_id:1'
					    exit 0
					fi
					if [ "$3" = shell ] && [ "$4" = getprop ] && [ "$5" = ro.boot.qemu.avd_name ]; then
					    {unixGetpropOutput}
					    exit 0
					fi
					if [ "$3" = emu ] && [ "$4" = avd ] && [ "$5" = name ]; then
					    {unixEmuOutput}
					    exit 0
					fi
					exit 0
					""");
				if (!OperatingSystem.IsWindows ())
					File.SetUnixFileMode (Path.Combine (directory, adb), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

				var task = new GetAvailableAndroidDevicesWithEmulators {
					BuildEngine = engine,
					ToolPath = directory,
					ToolExe = adb,
					AvailableEmulators = [avdName],
				};

				Assert.IsTrue (task.Execute (), "Task should succeed");
				Assert.AreEqual (1, task.Devices.Length, "Should return only the running emulator");
				var device = task.Devices [0];
				Assert.AreEqual ("emulator-5554", device.ItemSpec);
				Assert.AreEqual ("Online", device.GetMetadata ("Status"));
				Assert.AreEqual (avdName, device.GetMetadata ("AvdName"));
				Assert.AreEqual (description, device.GetMetadata ("Description"));
			} finally {
				Directory.Delete (directory, recursive: true);
			}
		}

		/// <summary>
		/// Helper method to create an AdbDeviceInfo for testing
		/// </summary>
		static AdbDeviceInfo CreateDeviceInfo (string serial, string description, AdbDeviceType type, AdbDeviceStatus status)
		{
			return new AdbDeviceInfo {
				Serial = serial,
				Description = description,
				Type = type,
				Status = status,
			};
		}
	}
}
