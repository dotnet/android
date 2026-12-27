#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.Android.Tasks;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xamarin.Android.Build.Tests.Tasks;

[TestClass]
[DoNotParallelize]
public class CreateAssemblyStoreTests : BaseTest
{
	[TestMethod]
	[DataRow ("Example.dll.zst")]
	[DataRow ("Example.ni.dll.zst")]
	public void CoreCLRStoreUsesVersionThreeHeader (string assemblyFileName)
	{
		string testDirectory = Path.Combine (Root, "temp", TestName);
		Directory.CreateDirectory (testDirectory);

		string assemblyPath = Path.Combine (testDirectory, assemblyFileName);
		File.WriteAllBytes (assemblyPath, [1, 3, 3, 7, 9, 11, 17, 23]);

		var metadata = new Dictionary<string, string> {
			["Abi"] = "arm64-v8a",
		};
		var task = new CreateAssemblyStore {
			BuildEngine = new MockBuildEngine (Console.Out),
			AppSharedLibrariesDir = Path.Combine (testDirectory, "stores"),
			ResolvedFrameworkAssemblies = [],
			ResolvedUserAssemblies = [new TaskItem (assemblyPath, metadata)],
			SupportedAbis = ["arm64-v8a"],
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
		Assert.Contains ($" {Path.GetFileNameWithoutExtension (assemblyFileName)}", manifest, "The real assembly name should be indexed.");
	}

	[TestMethod]
	public void AssemblyDataIsSixteenByteAligned ()
	{
		string testDirectory = Path.Combine (Root, "temp", TestName);
		Directory.CreateDirectory (testDirectory);

		// Odd sizes, so that unpadded images would follow each other at unaligned offsets.
		var assemblies = new Dictionary<string, byte []> {
			["First.dll"] = [1],
			["Second.dll"] = [2, 3, 5, 7, 11, 13, 17],
			["Third.dll"] = [19, 23, 29, 31, 37, 41, 43, 47, 53, 59, 61, 67, 71],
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
			BuildEngine = new MockBuildEngine (Console.Out),
			AppSharedLibrariesDir = Path.Combine (testDirectory, "stores"),
			ResolvedFrameworkAssemblies = [],
			ResolvedUserAssemblies = userAssemblies.ToArray (),
			SupportedAbis = ["arm64-v8a"],
		};

		Assert.IsTrue (task.Execute (), "CreateAssemblyStore should succeed.");

		byte [] store = File.ReadAllBytes (task.AssembliesToAddToArchive.Single ().ItemSpec);
		using var reader = new BinaryReader (new MemoryStream (store));
		reader.BaseStream.Seek (2 * sizeof (uint), SeekOrigin.Begin);
		uint assemblyCount = reader.ReadUInt32 ();
		reader.ReadUInt32 (); // index entry count
		uint indexSize = reader.ReadUInt32 ();
		reader.BaseStream.Seek (indexSize, SeekOrigin.Current);

		var images = new List<byte []> ();
		uint previousDataEnd = 0;
		for (uint i = 0; i < assemblyCount; i++) {
			reader.ReadUInt32 (); // mapping index
			uint dataOffset = reader.ReadUInt32 ();
			uint dataSize = reader.ReadUInt32 ();
			reader.BaseStream.Seek (4 * sizeof (uint), SeekOrigin.Current); // debug and config data

			Assert.AreEqual (0u, dataOffset % 16, $"Assembly data at offset {dataOffset} is not 16-byte aligned.");
			if (previousDataEnd != 0) {
				Assert.IsTrue (store.Skip ((int)previousDataEnd).Take ((int)(dataOffset - previousDataEnd)).All (b => b == 0), "Padding should be zero.");
			}
			images.Add (store.Skip ((int)dataOffset).Take ((int)dataSize).ToArray ());
			previousDataEnd = dataOffset + dataSize;
		}

		Assert.AreEqual (assemblies.Count, images.Count, "Unexpected assembly count.");
		foreach (byte [] expected in assemblies.Values) {
			Assert.IsTrue (images.Any (image => image.SequenceEqual (expected)), "Each assembly should be stored unchanged.");
		}
	}
}
