using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Microsoft.Android.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Build.Tests;

namespace Microsoft.Android.Build.Tasks.Tests.Tasks;

[TestClass]
public class CollectCoreClrDebugSymbolsTests
{
	[TestMethod]
	public void TruncatedElfReportsXA3009 ()
	{
		string directory = Path.Combine (Path.GetTempPath (), nameof (CollectCoreClrDebugSymbolsTests), Guid.NewGuid ().ToString ("N"));
		Directory.CreateDirectory (directory);
		try {
			string library = Path.Combine (directory, "libcoreclr.so");
			byte [] header = new byte [64];
			header [0] = 0x7f;
			header [1] = (byte)'E';
			header [2] = (byte)'L';
			header [3] = (byte)'F';
			header [4] = 2;
			header [5] = 1;
			header [6] = 1;
			BinaryPrimitives.WriteUInt64LittleEndian (header.AsSpan (40), 256);
			BinaryPrimitives.WriteUInt16LittleEndian (header.AsSpan (52), 64);
			BinaryPrimitives.WriteUInt16LittleEndian (header.AsSpan (58), 64);
			BinaryPrimitives.WriteUInt16LittleEndian (header.AsSpan (60), 1);
			File.WriteAllBytes (library, header);

			var errors = new List<BuildErrorEventArgs> ();
			var nativeFile = new TaskItem (library);
			nativeFile.SetMetadata ("ArchivePath", "lib/arm64-v8a/libcoreclr.so");
			var task = new CollectCoreClrDebugSymbols {
				BuildEngine = new MockBuildEngine (TextWriter.Null, errors),
				NativeFiles = [nativeFile],
				FrameworkNativeLibraries = [],
				IntermediateOutputPath = directory,
			};

			Assert.IsFalse (task.Execute ());
			Assert.AreEqual ("XA3009", errors [0].Code);
		} finally {
			Directory.Delete (directory, recursive: true);
		}
	}
}
