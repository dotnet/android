// https://github.com/dotnet/android/blob/34acbbae6795854cc4e9f8eb7167ab011e0266b4/src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/MonoAndroidHelperTests.cs
// https://github.com/dotnet/android/blob/799506a9dfb746b8bdc8a4ab77e19eee875f00e3/src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/FilesTests.cs

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.Android.Build.Tasks;

namespace Microsoft.Android.Build.BaseTasks.Tests
{
	[TestClass]
	public class FilesTests
	{
		bool IsWindows = RuntimeInformation.IsOSPlatform (OSPlatform.Windows);
		const int MaxFileName = 255;

		static readonly Encoding encoding = new UTF8Encoding (false);
		string tempDir;
		MemoryStream stream;

		[TestInitialize]
		public void SetUp ()
		{
			tempDir = Path.Combine (AppContext.BaseDirectory, "Microsoft.Android.Build.BaseTasks.Tests", Guid.NewGuid ().ToString ("N"));
			stream = new MemoryStream ();
		}

		[TestCleanup]
		public void TearDown ()
		{
			stream.Dispose ();

			var dir = Files.ToLongPath (tempDir);
			if (Directory.Exists (dir))
				Directory.Delete (dir, recursive: true);
		}

		[TestMethod]
		public void ToLongPathIsIdempotent ()
		{
			if (!IsWindows) {
				Assert.Inconclusive ("Long path prefixes only apply on Windows.");
				return;
			}

			var path = Path.GetFullPath (tempDir);
			var longPath = Files.ToLongPath (path);

			Assert.AreEqual (Files.LongPathPrefix + path, longPath, "Long path prefix should be added.");
			Assert.AreEqual (longPath, Files.ToLongPath (longPath), "Long path prefix should not be added twice.");
		}

		[TestMethod]
		public void SaveXmlUsesProjectPathAndRetrySettings ()
		{
			Directory.CreateDirectory (tempDir);
			var environment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (
				Path.GetFullPath (tempDir), new Dictionary<string, string> {
					["DOTNET_ANDROID_FILE_WRITE_RETRY_ATTEMPTS"] = "0",
					["DOTNET_ANDROID_FILE_WRITE_RETRY_DELAY_MS"] = "-2",
				});
			var doc = new XDocument (new XElement ("Devices"));
			Assert.IsTrue (doc.SaveIfChanged ("devices.cache", environment));
			var path = Path.Combine (tempDir, "devices.cache");
			var timestamp = File.GetLastWriteTimeUtc (path);
			Assert.IsFalse (doc.SaveIfChanged ("devices.cache", environment));
			Assert.AreEqual (timestamp, File.GetLastWriteTimeUtc (path));
			Assert.IsFalse (doc.SaveIfChanged (path), "The existing overload must produce the same XML.");
			Assert.IsFalse (doc.SaveIfChanged (path, null), "A null environment must use the fallback.");
			using var locked = new FileStream (path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
			Assert.ThrowsExactly<IOException> (() => doc.SaveIfChanged ("devices.cache", environment));
			if (IsWindows) {
				// An invalid delay makes a retry observable without sleeping.
				environment.SetEnvironmentVariable ("DOTNET_ANDROID_FILE_WRITE_RETRY_ATTEMPTS", "1");
				Assert.ThrowsExactly<ArgumentOutOfRangeException> (() => doc.SaveIfChanged ("devices.cache", environment));
			}
		}

		[TestMethod]
		public void CopyIfStringChanged ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.txt");

			var foo = "bar";
			Assert.IsTrue (Files.CopyIfStringChanged (foo, new AbsolutePath (tempFile)), "Should write on new file.");
			Assert.IsTrue (File.Exists (tempFile));
			Assert.IsFalse (Files.CopyIfStringChanged (foo, new AbsolutePath (tempFile)), "Should *not* write unless changed.");
			foo += "\n";
			Assert.IsTrue (Files.CopyIfStringChanged (foo, new AbsolutePath (tempFile)), "Should write when changed.");
		}

		[TestMethod]
		public void CopyIfBytesChanged ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.bin");

			var foo = new byte [32];
			Assert.IsTrue (Files.CopyIfBytesChanged (foo, new AbsolutePath (tempFile)), "Should write on new file.");
			Assert.IsTrue (File.Exists (tempFile));
			Assert.IsFalse (Files.CopyIfBytesChanged (foo, new AbsolutePath (tempFile)), "Should *not* write unless changed.");
			foo [0] = 0xFF;
			Assert.IsTrue (Files.CopyIfBytesChanged (foo, new AbsolutePath (tempFile)), "Should write when changed.");
		}

		[TestMethod]
		public void CopyIfStreamChanged ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.txt");

			using (var foo = new MemoryStream ())
			using (var writer = new StreamWriter (foo)) {
				writer.WriteLine ("bar");
				writer.Flush ();

				Assert.IsTrue (Files.CopyIfStreamChanged (foo, new AbsolutePath (tempFile), TaskEnvironment.Fallback), "Should write on new file.");
				Assert.IsTrue (File.Exists (tempFile));
				Assert.IsFalse (Files.CopyIfStreamChanged (foo, new AbsolutePath (tempFile), TaskEnvironment.Fallback), "Should *not* write unless changed.");
				writer.WriteLine ();
				writer.Flush ();
				Assert.IsTrue (Files.CopyIfStreamChanged (foo, new AbsolutePath (tempFile), TaskEnvironment.Fallback), "Should write when changed.");
			}
		}

		[TestMethod]
		public void CopyIfStreamChanged_TaskEnvironment ()
		{
			var environment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (tempDir, new System.Collections.Generic.Dictionary<string, string> ());
			var destination = environment.GetAbsolutePath ("nested/foo.txt");
			stream.WriteByte (42);
			Assert.IsTrue (Files.CopyIfStreamChanged (stream, destination, environment));
			Assert.AreSequenceEqual (new byte [] { 42 }, File.ReadAllBytes (destination));
			Assert.IsFalse (Files.CopyIfStreamChanged (stream, destination, environment));
			stream.SetLength (0);
			stream.WriteByte (43);
			Assert.IsTrue (Files.CopyIfStreamChanged (stream, destination, environment));
			Assert.AreSequenceEqual (new byte [] { 43 }, File.ReadAllBytes (destination));
		}

		[TestMethod]
		[DataRow (0)]
		[DataRow (2)]
		public void CopyIfStreamChanged_ProjectScopedRetries (int retries)
		{
			var environment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (tempDir, new System.Collections.Generic.Dictionary<string, string> {
				["DOTNET_ANDROID_FILE_WRITE_RETRY_ATTEMPTS"] = retries.ToString (CultureInfo.InvariantCulture),
				["DOTNET_ANDROID_FILE_WRITE_RETRY_DELAY_MS"] = "0",
			});
			using var source = new SharingViolationStream ();
			source.WriteByte (42);
			Assert.ThrowsExactly<IOException> (() => Files.CopyIfStreamChanged (source, environment.GetAbsolutePath ("foo.txt"), environment));
			Assert.AreEqual (retries + 1, source.Attempts);
		}

		sealed class SharingViolationStream : MemoryStream
		{
			readonly int failuresBeforeSuccess;

			public SharingViolationStream (int failuresBeforeSuccess = int.MaxValue)
			{
				this.failuresBeforeSuccess = failuresBeforeSuccess;
			}

			public int Attempts { get; private set; }

			public override void CopyTo (Stream destination, int bufferSize)
			{
				if (destination is FileStream) {
					Attempts++;
					if (Attempts <= failuresBeforeSuccess)
						throw new IOException ("Simulated sharing violation.", unchecked ((int) 0x80070020));
				}
				base.CopyTo (destination, bufferSize);
			}
		}

		[TestMethod]
		public void CopyIfStringChanged_NewDirectory ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.txt");

			var foo = "bar";
			Assert.IsTrue (Files.CopyIfStringChanged (foo, new AbsolutePath (tempFile)), "Should write on new file.");
			Assert.IsTrue (File.Exists (tempFile));
		}

		[TestMethod]
		public void CopyIfBytesChanged_NewDirectory ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.bin");

			var foo = new byte [32];
			Assert.IsTrue (Files.CopyIfBytesChanged (foo, new AbsolutePath (tempFile)), "Should write on new file.");
			Assert.IsTrue (File.Exists (tempFile));
		}

		[TestMethod]
		public void CopyIfStreamChanged_NewDirectory ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.txt");

			using (var foo = new MemoryStream ())
			using (var writer = new StreamWriter (foo)) {
				writer.WriteLine ("bar");
				writer.Flush ();

				Assert.IsTrue (Files.CopyIfStreamChanged (foo, new AbsolutePath (tempFile), TaskEnvironment.Fallback), "Should write on new file.");
				Assert.IsTrue (File.Exists (tempFile));
			}
		}

		[TestMethod]
		public void CopyIfBytesChanged_Readonly ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.bin");

			if (File.Exists (tempFile)) {
				File.SetAttributes (tempFile, FileAttributes.Normal);
			}
			File.WriteAllText (tempFile, "");
			File.SetAttributes (tempFile, FileAttributes.ReadOnly);

			var foo = new byte [32];
			Assert.IsTrue (Files.CopyIfBytesChanged (foo, new AbsolutePath (tempFile)), "Should write on new file.");
			Assert.IsTrue (File.Exists (tempFile));
		}

		[TestMethod]
		public void CleanBOM_Readonly ()
		{
			var encoding = Encoding.UTF8;
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.txt");
			if (File.Exists (tempFile)) {
				File.SetAttributes (tempFile, FileAttributes.Normal);
			}
			using (var stream = File.Create (tempFile))
			using (var writer = new StreamWriter (stream, encoding)) {
				writer.Write ("This will have a BOM");
			}
			File.SetAttributes (tempFile, FileAttributes.ReadOnly);
			var before = File.ReadAllBytes (tempFile);
			Files.CleanBOM (new AbsolutePath (tempFile));
			var after = File.ReadAllBytes (tempFile);
			var preamble = encoding.GetPreamble ();
			Assert.AreEqual (before.Length, after.Length + preamble.Length, "BOM should be removed!");
		}

		[TestMethod]
		public void CopyIfStreamChanged_MemoryStreamPool_StreamWriter ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.txt");

			var pool = new MemoryStreamPool ();
			var expected = pool.Rent ();
			pool.Return (expected);

			using (var writer = pool.CreateStreamWriter ()) {
				writer.WriteLine ("bar");
				writer.Flush ();

				Assert.IsTrue (Files.CopyIfStreamChanged (writer.BaseStream, new AbsolutePath (tempFile), TaskEnvironment.Fallback), "Should write on new file.");
				Assert.IsTrue (File.Exists (tempFile));
			}

			var actual = pool.Rent ();
			Assert.AreSame (expected, actual);
			Assert.AreEqual (0, actual.Length);
		}

		[TestMethod]
		public void CopyIfStreamChanged_MemoryStreamPool_BinaryWriter ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.bin");

			var pool = new MemoryStreamPool ();
			var expected = pool.Rent ();
			pool.Return (expected);

			using (var writer = pool.CreateBinaryWriter ()) {
				writer.Write (42);
				writer.Flush ();

				Assert.IsTrue (Files.CopyIfStreamChanged (writer.BaseStream, new AbsolutePath (tempFile), TaskEnvironment.Fallback), "Should write on new file.");
				Assert.IsTrue (File.Exists (tempFile));
			}

			var actual = pool.Rent ();
			Assert.AreSame (expected, actual);
			Assert.AreEqual (0, actual.Length);
		}

		[TestMethod]
		public void SetWriteable ()
		{
			Directory.CreateDirectory (tempDir);
			var tempFile = Path.Combine (tempDir, "foo.txt");

			File.WriteAllText (tempFile, contents: "foo");
			File.SetAttributes (tempFile, FileAttributes.ReadOnly);

			Files.SetWriteable (new AbsolutePath (tempFile));

			var attributes = File.GetAttributes (tempFile);
			Assert.AreEqual (FileAttributes.Normal, attributes);
			File.WriteAllText (tempFile, contents: "bar");
		}

		[TestMethod]
		public void SetDirectoryWriteable ()
		{
			Directory.CreateDirectory (tempDir);
			try {
				var directoryInfo = new DirectoryInfo (tempDir);
				directoryInfo.Attributes |= FileAttributes.ReadOnly;
				Files.SetDirectoryWriteable (new AbsolutePath (tempDir));

				directoryInfo = new DirectoryInfo (tempDir);
				Assert.AreEqual (FileAttributes.Directory, directoryInfo.Attributes);
			} finally {
				Directory.Delete (tempDir);
			}
		}

		void AssertFile (string path, string contents)
		{
			var fullPath = Path.Combine (tempDir, path);
			Assert.IsTrue (File.Exists (fullPath));
			Assert.AreEqual (contents, File.ReadAllText (fullPath), $"Contents did not match at path: {path}");
		}

		void AssertFileDoesNotExist (string path)
		{
			Assert.IsFalse (File.Exists (Path.Combine (tempDir, path)));
		}

		bool ExtractAll (MemoryStream stream)
		{
			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Read, leaveOpen: true)) {
				return Files.ExtractAll (zip, new AbsolutePath (tempDir), TaskEnvironment.Fallback);
			}
		}

		static void WriteEntry (ZipArchive zip, string name, string contents)
		{
			var entry = zip.CreateEntry (name);
			using var writer = new StreamWriter (entry.Open (), encoding);
			writer.Write (contents);
		}

		string NewFile (string contents = null, string fileName = "")
		{
			if (string.IsNullOrEmpty (fileName)) {
				fileName = Path.GetRandomFileName ();
			}
			var path = Path.Combine (tempDir, fileName);
			if (!string.IsNullOrEmpty (contents)) {
				Directory.CreateDirectory (Path.GetDirectoryName (path));
				if (IsWindows && path.Length >= Files.MaxPath) {
					File.WriteAllText (Files.ToLongPath (path), contents);
				} else {
					File.WriteAllText (path, contents);
				}
			}
			return path;
		}

		Stream NewStream (string contents) => new MemoryStream (Encoding.Default.GetBytes (contents));

		[TestMethod]
		public void CopyIfChanged_NoChanges ()
		{
			var src = NewFile ("foo");
			var dest = NewFile ("foo");
			Assert.IsFalse (Files.CopyIfChanged (new AbsolutePath (src), new AbsolutePath (dest), TaskEnvironment.Fallback), "No change should have occurred");
			Assert.AreSequenceEqual (File.ReadAllBytes (src), File.ReadAllBytes (dest));
		}

		[TestMethod]
		public void CopyIfChanged_NoExist ()
		{
			var src = NewFile ("foo");
			var dest = NewFile ();
			Assert.IsTrue (Files.CopyIfChanged (new AbsolutePath (src), new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
			Assert.AreSequenceEqual (File.ReadAllBytes (src), File.ReadAllBytes (dest));
		}

		[TestMethod]
		public void CopyIfChanged_LongPath ()
		{
			var src = NewFile (contents: "foo");
			var dest = NewFile (contents: "bar", fileName: "bar".PadRight (MaxFileName, 'N'));
			dest = Files.ToLongPath (dest);
			Assert.IsTrue (Files.CopyIfChanged (new AbsolutePath (src), new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
			Assert.AreSequenceEqual (File.ReadAllBytes (src), File.ReadAllBytes (dest));
		}

		[TestMethod]
		public void CopyIfChanged_Changes ()
		{
			var src = NewFile ("foo");
			var dest = NewFile ("bar");
			Assert.IsTrue (Files.CopyIfChanged (new AbsolutePath (src), new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
			Assert.AreSequenceEqual (File.ReadAllBytes (src), File.ReadAllBytes (dest));
		}

		[TestMethod]
		public void CopyIfChanged_Readonly ()
		{
			var src = NewFile ("foo");
			var dest = NewFile ("bar");
			File.SetAttributes (dest, FileAttributes.ReadOnly);
			Assert.IsTrue (Files.CopyIfChanged (new AbsolutePath (src), new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
			Assert.AreSequenceEqual (File.ReadAllBytes (src), File.ReadAllBytes (dest));
		}

		[TestMethod]
		public void CopyIfChanged_CasingChange ()
		{
			var src = NewFile (contents: "foo");
			var dest = NewFile (contents: "Foo", fileName: "foo");
			dest = dest.Replace ("foo", "Foo");
			Assert.IsTrue (Files.CopyIfChanged (new AbsolutePath (src), new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
			Assert.AreSequenceEqual (File.ReadAllBytes (src), File.ReadAllBytes (dest));

			var files = Directory.GetFiles (Path.GetDirectoryName (dest), "Foo");
			Assert.AreEqual ("Foo", Path.GetFileName (files [0]));
		}

		[TestMethod]
		public void CopyIfStringChanged_NoChanges ()
		{
			var dest = NewFile ("foo");
			Assert.IsFalse (Files.CopyIfStringChanged ("foo", new AbsolutePath (dest)), "No change should have occurred");
			Assert.IsTrue (File.Exists (dest));
		}

		[TestMethod]
		public void CopyIfStringChanged_NoExist ()
		{
			var dest = NewFile ();
			Assert.IsTrue (Files.CopyIfStringChanged ("foo", new AbsolutePath (dest)), "Changes should have occurred");
			Assert.IsTrue (File.Exists (dest));
		}

		[TestMethod]
		public void CopyIfStringChanged_LongPath ()
		{
			var dest = NewFile (fileName: "bar".PadRight (MaxFileName, 'N'));
			dest = Files.ToLongPath (dest);
			Assert.IsTrue (Files.CopyIfStringChanged ("foo", new AbsolutePath (dest)), "Changes should have occurred");
			Assert.IsTrue (File.Exists (dest));
		}

		[TestMethod]
		public void CopyIfStringChanged_Changes ()
		{
			var dest = NewFile ("bar");
			Assert.IsTrue (Files.CopyIfStringChanged ("foo", new AbsolutePath (dest)), "Changes should have occurred");
			Assert.IsTrue (File.Exists (dest));
		}

		[TestMethod]
		public void CopyIfStringChanged_Readonly ()
		{
			var dest = NewFile ("bar");
			File.SetAttributes (dest, FileAttributes.ReadOnly);
			Assert.IsTrue (Files.CopyIfStringChanged ("foo", new AbsolutePath (dest)), "Changes should have occurred");
			Assert.IsTrue (File.Exists (dest));
		}

		[TestMethod]
		public void CopyIfStringChanged_CasingChange ()
		{
			var dest = NewFile (contents: "foo", fileName: "foo");
			dest = dest.Replace ("foo", "Foo");
			Assert.IsTrue (Files.CopyIfStringChanged ("Foo", new AbsolutePath (dest)), "Changes should have occurred");
			Assert.IsTrue (File.Exists (dest));
			Assert.AreEqual ("Foo", File.ReadAllText (dest), "File contents should match");

			var files = Directory.GetFiles (Path.GetDirectoryName (dest), "Foo");
			Assert.AreEqual ("Foo", Path.GetFileName (files [0]), "File name should match");
		}

		[TestMethod]
		public void CopyIfStreamChanged_NoChanges ()
		{
			using (var src = NewStream ("foo")) {
				var dest = NewFile ("foo");
				Assert.IsFalse (Files.CopyIfStreamChanged (src, new AbsolutePath (dest), TaskEnvironment.Fallback), "No change should have occurred");
				Assert.IsTrue (File.Exists (dest));
			}
		}

		[TestMethod]
		public void CopyIfStreamChanged_LongPath ()
		{
			using (var src = NewStream ("foo")) {
				var dest = NewFile (fileName: "bar".PadRight (MaxFileName, 'N'));
				dest = Files.ToLongPath (dest);
				Assert.IsTrue (Files.CopyIfStreamChanged (src, new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
				Assert.IsTrue (File.Exists (dest));
			}
		}

		[TestMethod]
		public void CopyIfStreamChanged_NoExist ()
		{
			using (var src = NewStream ("foo")) {
				var dest = NewFile ();
				Assert.IsTrue (Files.CopyIfStreamChanged (src, new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
				Assert.IsTrue (File.Exists (dest));
			}
		}

		[TestMethod]
		public void CopyIfStreamChanged_Changes ()
		{
			using (var src = NewStream ("foo")) {
				var dest = NewFile ("bar");
				Assert.IsTrue (Files.CopyIfStreamChanged (src, new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
				Assert.IsTrue (File.Exists (dest));
			}
		}

		[TestMethod]
		public void CopyIfStreamChanged_Readonly ()
		{
			using (var src = NewStream ("foo")) {
				var dest = NewFile ("bar");
				File.SetAttributes (dest, FileAttributes.ReadOnly);
				Assert.IsTrue (Files.CopyIfStreamChanged (src, new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
				Assert.IsTrue (File.Exists (dest));
			}
		}

		[TestMethod]
		public void CopyIfStreamChanged_CasingChange ()
		{
			using (var src = NewStream ("Foo")) {
				var dest = NewFile (contents: "foo", fileName: "foo");
				dest = dest.Replace ("foo", "Foo");
				Assert.IsTrue (Files.CopyIfStreamChanged (src, new AbsolutePath (dest), TaskEnvironment.Fallback), "Changes should have occurred");
				Assert.IsTrue (File.Exists (dest));
				Assert.AreEqual ("Foo", File.ReadAllText (dest), "File contents should match");

				var files = Directory.GetFiles (Path.GetDirectoryName (dest), "Foo");
				Assert.AreEqual ("Foo", Path.GetFileName (files [0]), "File name should match");
			}
		}

		[TestMethod]
		public void CopyIfChanged_LockedFile ()
		{
			var dest = NewFile (contents: "foo", fileName: "foo_locked");
			var src = NewFile (contents: "foo0", fileName: "foo");
			using (var file = File.OpenWrite (dest)) {
				Assert.ThrowsExactly<IOException> (() => Files.CopyIfChanged (new AbsolutePath (src), new AbsolutePath (dest), TaskEnvironment.Fallback));
			}
			src = NewFile (contents: "foo1", fileName: "foo");
			Assert.IsTrue (Files.CopyIfChanged (new AbsolutePath (src), new AbsolutePath (dest), TaskEnvironment.Fallback));
			src = NewFile (contents: "foo2", fileName: "foo");
			dest = NewFile (contents: "foo", fileName: "foo_locked2");
			if (IsWindows)
				return;
			// Unix permits replacing an open file; Windows retry entry is covered separately.
			using var openFile = File.Open (dest, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
			Assert.IsTrue (Files.CopyIfChanged (new AbsolutePath (src), new AbsolutePath (dest), TaskEnvironment.Fallback));
			Assert.AreEqual ("foo2", File.ReadAllText (dest));
		}

		[TestMethod]
		public void CopyIfChanged_ProjectScopedRetries ()
		{
			var environment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (tempDir, new Dictionary<string, string> {
				["DOTNET_ANDROID_FILE_WRITE_RETRY_ATTEMPTS"] = "0",
				["DOTNET_ANDROID_FILE_WRITE_RETRY_DELAY_MS"] = "-2",
			});
			var dest = NewFile (contents: "foo", fileName: "foo_locked");
			var src = NewFile (contents: "foo0", fileName: "foo");
			using (var locked = new FileStream (dest, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
				Assert.ThrowsExactly<IOException> (() => Files.CopyIfChanged (environment.GetAbsolutePath (src), environment.GetAbsolutePath (dest), environment));
				if (IsWindows) {
					// An invalid delay makes a retry observable without sleeping.
					environment.SetEnvironmentVariable ("DOTNET_ANDROID_FILE_WRITE_RETRY_ATTEMPTS", "1");
					Assert.ThrowsExactly<ArgumentOutOfRangeException> (() => Files.CopyIfChanged (environment.GetAbsolutePath (src), environment.GetAbsolutePath (dest), environment));
				}
			}
			environment.SetEnvironmentVariable ("DOTNET_ANDROID_FILE_WRITE_RETRY_DELAY_MS", "0");
			Assert.IsTrue (Files.CopyIfChanged (environment.GetAbsolutePath (src), environment.GetAbsolutePath (dest), environment));
			Assert.AreEqual ("foo0", File.ReadAllText (dest));
		}

		[TestMethod]
		public void CopyIfStreamChanged_ProjectScopedRetries_SucceedsAfterRetry ()
		{
			var environment = TaskEnvironment.CreateWithProjectDirectoryAndEnvironment (tempDir, new Dictionary<string, string> {
				["DOTNET_ANDROID_FILE_WRITE_RETRY_ATTEMPTS"] = "1",
				["DOTNET_ANDROID_FILE_WRITE_RETRY_DELAY_MS"] = "0",
			});
			using var source = new SharingViolationStream (failuresBeforeSuccess: 1);
			source.WriteByte (42);
			var destination = environment.GetAbsolutePath ("foo.txt");
			Assert.IsTrue (Files.CopyIfStreamChanged (source, destination, environment));
			Assert.AreEqual (2, source.Attempts);
			Assert.AreSequenceEqual (new byte [] { 42 }, File.ReadAllBytes (destination));
		}

		[TestMethod]
		public void ExtractAll ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
				WriteEntry (zip, "b/b.txt", "b");
			}

			bool changes = ExtractAll (stream);

			Assert.IsTrue (changes, "ExtractAll should report changes.");
			AssertFile ("a.txt", "a");
			AssertFile (Path.Combine ("b", "b.txt"), "b");
		}

		[TestMethod]
		public void ExtractAll_NoChanges ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
				WriteEntry (zip, "b/b.txt", "b");
			}

			bool changes = ExtractAll (stream);
			Assert.IsTrue (changes, "ExtractAll should report changes.");

			stream.SetLength (0);
			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
				WriteEntry (zip, "b/b.txt", "b");
			}

			changes = ExtractAll (stream);

			Assert.IsFalse (changes, "ExtractAll should *not* report changes.");
			AssertFile ("a.txt", "a");
			AssertFile (Path.Combine ("b", "b.txt"), "b");
		}

		[TestMethod]
		public void ExtractAll_NewFile ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
				WriteEntry (zip, "b/b.txt", "b");
			}

			bool changes = ExtractAll (stream);
			Assert.IsTrue (changes, "ExtractAll should report changes.");

			stream.SetLength (0);
			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
				WriteEntry (zip, "b/b.txt", "b");
				WriteEntry (zip, "c/c.txt", "c");
			}

			changes = ExtractAll (stream);

			Assert.IsTrue (changes, "ExtractAll should report changes.");
			AssertFile ("a.txt", "a");
			AssertFile (Path.Combine ("b", "b.txt"), "b");
			AssertFile (Path.Combine ("c", "c.txt"), "c");
		}

		[TestMethod]
		public void ExtractAll_FileChanged ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "foo.txt", "foo");
			}

			bool changes = ExtractAll (stream);
			Assert.IsTrue (changes, "ExtractAll should report changes.");

			stream.SetLength (0);
			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "foo.txt", "bar");
			}

			changes = ExtractAll (stream);

			Assert.IsTrue (changes, "ExtractAll should report changes.");
			AssertFile ("foo.txt", "bar");
		}

		[TestMethod]
		public void ExtractAll_FileDeleted ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
				WriteEntry (zip, "b/b.txt", "b");
			}

			bool changes = ExtractAll (stream);
			Assert.IsTrue (changes, "ExtractAll should report changes.");

			stream.SetLength (0);
			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
			}

			changes = ExtractAll (stream);

			Assert.IsTrue (changes, "ExtractAll should report changes.");
			AssertFile ("a.txt", "a");
			Assert.IsFalse (File.Exists (Path.Combine (tempDir, "b", "b.txt")));
		}

		[TestMethod]
		public void ExtractAll_ModifyCallback ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "foo/a.txt", "a");
				WriteEntry (zip, "foo/b/b.txt", "b");
			}

			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Read, leaveOpen: true)) {
				bool changes = Files.ExtractAll (zip, new AbsolutePath (tempDir), TaskEnvironment.Fallback, modifyCallback: e => e.Replace ("foo/", ""));
				Assert.IsTrue (changes, "ExtractAll should report changes.");
			}

			AssertFile ("a.txt", "a");
			AssertFile (Path.Combine ("b", "b.txt"), "b");
		}

		[TestMethod]
		public void ExtractAll_SkipCallback ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
				WriteEntry (zip, "b/b.txt", "b");
			}

			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Read, leaveOpen: true)) {
				bool changes = Files.ExtractAll (zip, new AbsolutePath (tempDir), TaskEnvironment.Fallback, skipCallback: e => e == "a.txt");
				Assert.IsTrue (changes, "ExtractAll should report changes.");
			}

			AssertFileDoesNotExist ("a.txt");
			AssertFile (Path.Combine ("b", "b.txt"), "b");
		}

		[TestMethod]
		public void ExtractAll_MacOSFiles ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a/.DS_Store", "a");
				WriteEntry (zip, "b/__MACOSX/b.txt", "b");
				WriteEntry (zip, "c/__MACOSX", "c");
			}

			bool changes = ExtractAll (stream);
			Assert.IsFalse (changes, "ExtractAll should *not* report changes.");
			Assert.IsFalse (Directory.Exists (tempDir));
		}

		[TestMethod]
		public void ExtractAll_RejectsPathTraversal ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
			}

			var destinationDir = Path.Combine (tempDir, "dest");
			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Read, leaveOpen: true)) {
				// modifyCallback introduces a path traversal
				Assert.ThrowsExactly<InvalidDataException> (() => Files.ExtractAll (zip, new AbsolutePath (destinationDir), TaskEnvironment.Fallback, modifyCallback: e => "../" + e));
			}
			Assert.IsFalse (File.Exists (Path.Combine (tempDir, "a.txt")));
		}

		[TestMethod]
		public void ExtractAll_RejectsTraversalBeforeWritingValidEntries ()
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "good.txt", "good");
				WriteEntry (zip, "relative.txt", "relative");
			}

			var destinationDir = Path.Combine (tempDir, "dest");
			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Read, leaveOpen: true)) {
				// Only relative.txt gets a traversal prefix
				Assert.ThrowsExactly<InvalidDataException> (() => Files.ExtractAll (zip, new AbsolutePath (destinationDir), TaskEnvironment.Fallback, modifyCallback: e =>
					e == "relative.txt" ? "../" + e : e));
			}
			Assert.IsFalse (File.Exists (Path.Combine (destinationDir, "good.txt")));
			Assert.IsFalse (File.Exists (Path.Combine (tempDir, "relative.txt")));
		}

		[TestMethod]
		[DataRow ("../../")]
		[DataRow ("foo/../../../")]
		public void ExtractAll_RejectsPathTraversal_ForwardSlash (string prefix)
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
			}

			var destinationDir = Path.Combine (tempDir, "dest");
			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Read, leaveOpen: true)) {
				Assert.ThrowsExactly<InvalidDataException> (() => Files.ExtractAll (zip, new AbsolutePath (destinationDir), TaskEnvironment.Fallback, modifyCallback: e => prefix + e));
			}
		}

		[TestMethod]
		[DataRow ("..\\")]
		[DataRow ("..\\..\\")]
		public void ExtractAll_RejectsPathTraversal_BackSlash (string prefix)
		{
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
			}

			var destinationDir = Path.Combine (tempDir, "dest");
			stream.Position = 0;
			using (var zip = new ZipArchive (stream, ZipArchiveMode.Read, leaveOpen: true)) {
				Assert.ThrowsExactly<InvalidDataException> (() => Files.ExtractAll (zip, new AbsolutePath (destinationDir), TaskEnvironment.Fallback, modifyCallback: e => prefix + e));
			}
		}

		[TestMethod]
		public void ToHashString ()
		{
			var bytes = new byte [] { 0x12, 0x34, 0x56, 0x78, 0x90, 0xAB, 0xCD, 0xEF };
			var expected = BitConverter.ToString (bytes).Replace ("-", string.Empty);
			Assert.AreEqual (expected, Files.ToHexString (bytes));
		}

		[TestMethod]
		public void CopyIfZipChanged_Stream ()
		{
			Directory.CreateDirectory (tempDir);
			var destination = Path.Combine (tempDir, "dest.zip");

			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
			}
			stream.Position = 0;

			Assert.IsTrue (Files.CopyIfZipChanged (stream, new AbsolutePath (destination)), "Should copy on new file.");
			Assert.IsTrue (File.Exists (destination));
			stream.Position = 0;
			Assert.IsFalse (Files.CopyIfZipChanged (stream, new AbsolutePath (destination)), "Should *not* copy when unchanged.");
		}

		[TestMethod]
		public void CopyIfZipChanged_String ()
		{
			Directory.CreateDirectory (tempDir);
			var source = Path.Combine (tempDir, "source.zip");
			var destination = Path.Combine (tempDir, "dest.zip");

			using (var zip = new ZipArchive (stream, ZipArchiveMode.Create, leaveOpen: true)) {
				WriteEntry (zip, "a.txt", "a");
			}
			stream.Position = 0;
			using (var f = File.Create (source)) {
				stream.CopyTo (f);
			}

			Assert.IsTrue (Files.CopyIfZipChanged (new AbsolutePath (source), new AbsolutePath (destination)), "Should copy on new file.");
			Assert.IsTrue (File.Exists (destination));
			Assert.IsFalse (Files.CopyIfZipChanged (new AbsolutePath (source), new AbsolutePath (destination)), "Should *not* copy when unchanged.");
		}

		[TestMethod]
		public void DeleteFile_NullLog_DoesNotThrow ()
		{
			var path = Path.Combine (tempDir, "directory-instead-of-file");
			Directory.CreateDirectory (path);
			Files.DeleteFile (new AbsolutePath (path), null);
		}

		[TestMethod]
		public void DeleteFile_NonTaskLoggingHelperLog_DoesNotThrow ()
		{
			var path = Path.Combine (tempDir, "directory-instead-of-file-nontasklog");
			Directory.CreateDirectory (path);
			Files.DeleteFile (new AbsolutePath (path), "not a TaskLoggingHelper");
		}

		[TestMethod]
		public void TryDeleteFile_LogsFailure ()
		{
			var path = Path.Combine (tempDir, "directory-instead-of-file-try-delete");
			Directory.CreateDirectory (path);
			string message = "";

			Files.TryDeleteFile (new AbsolutePath (path), value => message = value);
			Assert.Contains (path, message);
		}

	}
}
