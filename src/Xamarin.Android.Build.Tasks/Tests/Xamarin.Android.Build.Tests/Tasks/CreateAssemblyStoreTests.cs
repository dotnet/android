#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using Microsoft.Build.Utilities;
using NUnit.Framework;
using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests.Tasks;

[TestFixture]
public class CreateAssemblyStoreTests : BaseTest
{
	[Test]
	[TestCase ("Example.dll.zst")]
	[TestCase ("Example.ni.dll.zst")]
	public void CoreCLRStoreUsesVersionThreeHeader (string assemblyFileName)
	{
		string testDirectory = Path.Combine (Root, "temp", $"{nameof (CoreCLRStoreUsesVersionThreeHeader)}-{assemblyFileName}");
		Directory.CreateDirectory (testDirectory);

		string assemblyPath = Path.Combine (testDirectory, assemblyFileName);
		File.WriteAllBytes (assemblyPath, [1, 3, 3, 7, 9, 11, 17, 23]);

		var metadata = new Dictionary<string, string> {
			["Abi"] = "arm64-v8a",
		};
		var task = new CreateAssemblyStore {
			BuildEngine = new MockBuildEngine (TestContext.Out),
			AppSharedLibrariesDir = Path.Combine (testDirectory, "stores"),
			ResolvedFrameworkAssemblies = [],
			ResolvedUserAssemblies = [new TaskItem (assemblyPath, metadata)],
			SupportedAbis = ["arm64-v8a"],
			TargetRuntime = "CoreCLR",
			UseAssemblyStore = true,
		};

		Assert.IsTrue (task.Execute (), "CreateAssemblyStore should succeed.");

		string storePath = task.AssembliesToAddToArchive.Single ().ItemSpec;
		using var reader = new BinaryReader (File.OpenRead (storePath));
		Assert.AreEqual (0x41424158u, reader.ReadUInt32 (), "Unexpected assembly store magic.");
		Assert.AreEqual (0x80010003u, reader.ReadUInt32 (), "Unexpected arm64 assembly store version.");
		uint assemblyCount = reader.ReadUInt32 ();
		uint indexEntryCount = reader.ReadUInt32 ();
		Assert.AreEqual (1u, assemblyCount, "The store should contain only the real assembly.");
		Assert.AreEqual (assemblyCount * 2, indexEntryCount, "Unexpected index entry count.");
		uint indexSize = reader.ReadUInt32 ();
		Assert.AreEqual (5 * sizeof (uint), reader.BaseStream.Position, "Unexpected assembly store header size.");

		reader.BaseStream.Seek (indexSize, SeekOrigin.Current);
		Assert.AreEqual (0u, reader.ReadUInt32 (), "The first descriptor should immediately follow the index.");

		string manifest = File.ReadAllText ($"{storePath}.manifest");
		StringAssert.Contains ($" {Path.GetFileNameWithoutExtension (assemblyFileName)}", manifest, "The real assembly name should be indexed.");
	}

	[Test]
	public void AssemblyDataIsSixteenByteAligned ()
	{
		string testDirectory = Path.Combine (Root, "temp", nameof (AssemblyDataIsSixteenByteAligned));
		Directory.CreateDirectory (testDirectory);

		// Odd payload sizes require padding between assemblies.
		var assemblies = new Dictionary<string, byte []> {
			["A.dll"] = [1],
			["Second.dll"] = [2, 3, 5, 7, 11, 13, 17],
			["ThirdAssembly.dll"] = [19, 23, 29, 31, 37, 41, 43, 47, 53, 59, 61, 67, 71],
		};
		var metadata = new Dictionary<string, string> {
			["Abi"] = "arm64-v8a",
		};
		var userAssemblies = new List<TaskItem> ();
		foreach (var kvp in assemblies) {
			string assemblyPath = Path.Combine (testDirectory, kvp.Key);
			File.WriteAllBytes (assemblyPath, kvp.Value);
			userAssemblies.Add (new TaskItem (assemblyPath, metadata));
		}

		var task = new CreateAssemblyStore {
			BuildEngine = new MockBuildEngine (TestContext.Out),
			AppSharedLibrariesDir = Path.Combine (testDirectory, "stores"),
			ResolvedFrameworkAssemblies = [],
			ResolvedUserAssemblies = userAssemblies.ToArray (),
			SupportedAbis = ["arm64-v8a"],
			TargetRuntime = "CoreCLR",
			UseAssemblyStore = true,
		};

		Assert.IsTrue (task.Execute (), "CreateAssemblyStore should succeed.");

		using var reader = new BinaryReader (File.OpenRead (task.AssembliesToAddToArchive.Single ().ItemSpec));
		reader.BaseStream.Seek (2 * sizeof (uint), SeekOrigin.Begin);
		Assert.AreEqual ((uint)assemblies.Count, reader.ReadUInt32 (), "Unexpected assembly count.");
		reader.ReadUInt32 (); // index entry count
		uint indexSize = reader.ReadUInt32 ();
		reader.BaseStream.Seek (indexSize, SeekOrigin.Current);

		var descriptors = new (uint Offset, uint Size) [assemblies.Count];
		for (int i = 0; i < descriptors.Length; i++) {
			reader.ReadUInt32 (); // mapping index
			descriptors [i] = (reader.ReadUInt32 (), reader.ReadUInt32 ());
			reader.BaseStream.Seek (4 * sizeof (uint), SeekOrigin.Current); // debug and config data
		}

		var names = new string [descriptors.Length];
		for (int i = 0; i < names.Length; i++) {
			names [i] = Encoding.UTF8.GetString (reader.ReadBytes (reader.ReadInt32 ()));
		}
		CollectionAssert.AreEquivalent (assemblies.Keys, names);

		for (int i = 0; i < descriptors.Length; i++) {
			(uint offset, uint size) = descriptors [i];
			string name = names [i];
			byte [] expected = assemblies [name];
			Assert.AreEqual (0u, offset % 16, $"{name} at offset {offset} is not 16-byte aligned.");
			long padding = offset - reader.BaseStream.Position;
			Assert.That (padding, Is.InRange (0L, 15L), $"Unexpected padding before {name}.");
			Assert.IsTrue (reader.ReadBytes ((int)padding).All (b => b == 0), $"Padding before {name} should be zero.");
			Assert.AreEqual ((uint)expected.Length, size, $"Unexpected size for {name}.");
			CollectionAssert.AreEqual (expected, reader.ReadBytes (expected.Length), $"Unexpected payload for {name}.");
		}
	}
}
