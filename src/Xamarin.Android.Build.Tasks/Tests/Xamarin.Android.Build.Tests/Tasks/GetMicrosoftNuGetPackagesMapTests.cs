#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Android.Tasks;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[DoNotParallelize]
	public class GetMicrosoftNuGetPackagesMapTests
	{
		static string GetFileName (DateTime date) =>
			FormattableString.Invariant ($"microsoft-packages-{date:yyyyMMdd}.json");

		[TestMethod]
		public async Task NoCachedFile ()
		{
			var engine = new MockBuildEngine (Console.Out, []);
			var temp_cache_dir = Path.Combine (Path.GetTempPath (), Guid.NewGuid ().ToString ());
			var today_file = Path.Combine (temp_cache_dir, GetFileName (DateTime.Today));

			// Date formatting must not depend on the current culture (fa-IR uses the Persian calendar).
			var culture = CultureInfo.CurrentCulture;
			CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo ("fa-IR");
			try {
				var task = new GetMicrosoftNuGetPackagesMap {
					BuildEngine = engine,
					MavenCacheDirectory = temp_cache_dir,
				};

				await task.RunTaskAsync ();

				Assert.AreEqual (0, engine.Errors.Count);
				Assert.AreEqual (today_file, task.ResolvedPackageMap);
				Assert.IsTrue (File.Exists (today_file));

			} finally {
				CultureInfo.CurrentCulture = culture;
				MavenDownloadTests.DeleteTempDirectory (temp_cache_dir);
			}
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public async Task CachedTodayFile (bool relativeCacheDirectory)
		{
			// If a file already exists for today, it should be used and nothing new should be downloaded
			var engine = new MockBuildEngine (Console.Out, []);
			var temp_cache_dir = Path.Combine (Path.GetTempPath (), Guid.NewGuid ().ToString ());
			if (relativeCacheDirectory) {
				var workingDirectory = Directory.GetCurrentDirectory ();
				var root = Path.GetPathRoot (workingDirectory) ?? throw new InvalidOperationException ("Missing working directory root.");
				// Keep the cache deeper than the working directory so combining its relative path twice cannot resolve to the same file.
				temp_cache_dir = Path.Combine (temp_cache_dir, Path.GetRelativePath (root, workingDirectory));
				temp_cache_dir = Path.GetRelativePath (workingDirectory, temp_cache_dir);
			}
			var today = DateTime.Today;
			var today_file = Path.Combine (temp_cache_dir, GetFileName (today));
			var yesterday_file = Path.Combine (temp_cache_dir, GetFileName (today.AddDays (-1)));
			var older_file = Path.Combine (temp_cache_dir, GetFileName (today.AddDays (-2)));

			// Date formatting must not depend on the current culture (fa-IR uses the Persian calendar).
			var culture = CultureInfo.CurrentCulture;
			CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo ("fa-IR");
			try {
				Directory.CreateDirectory (temp_cache_dir);
				File.WriteAllText (older_file, "older file");
				File.WriteAllText (yesterday_file, "yesterday file");
				File.WriteAllText (today_file, "dummy file");
				Assert.AreEqual (Path.GetFileName (today_file), PackagesFile.GetFileName (today));
				Assert.IsTrue (PackagesFile.TryParse (today_file, out var cachedFile));
				Assert.AreEqual (today, cachedFile?.DownloadDate);
				var cachedFiles = PackagesFile.FindAll (temp_cache_dir);
				Assert.AreEqual (today_file, cachedFiles [0].FileName);
				Assert.AreEqual (yesterday_file, cachedFiles [1].FileName);
				Assert.AreEqual (older_file, cachedFiles [2].FileName);

				var task = new GetMicrosoftNuGetPackagesMap {
					BuildEngine = engine,
					MavenCacheDirectory = temp_cache_dir,
				};

				await task.RunTaskAsync ();

				Assert.AreEqual (0, engine.Errors.Count);
				Assert.AreEqual (today_file, task.ResolvedPackageMap);
				Assert.IsTrue (File.Exists (today_file));
				Assert.IsFalse (File.Exists (yesterday_file));
				Assert.IsFalse (File.Exists (older_file));

				// Ensure file didn't change
				var text = File.ReadAllText (today_file);
				Assert.AreEqual ("dummy file", text);

			} finally {
				CultureInfo.CurrentCulture = culture;
				MavenDownloadTests.DeleteTempDirectory (temp_cache_dir);
			}
		}

		[TestMethod]
		public async Task CachedYesterdayFile ()
		{
			// If a file only exists for yesterday, a new one should be downloaded and the old one should be deleted
			var engine = new MockBuildEngine (Console.Out, []);
			var temp_cache_dir = Path.Combine (Path.GetTempPath (), Guid.NewGuid ().ToString ());
			var yesterday_file = Path.Combine (temp_cache_dir, GetFileName (DateTime.Today.AddDays (-1)));
			var today_file = Path.Combine (temp_cache_dir, GetFileName (DateTime.Today));

			try {
				Directory.CreateDirectory (temp_cache_dir);
				File.WriteAllText (yesterday_file, "dummy file");

				var task = new GetMicrosoftNuGetPackagesMap {
					BuildEngine = engine,
					MavenCacheDirectory = temp_cache_dir,
				};

				await task.RunTaskAsync ();

				Assert.AreEqual (0, engine.Errors.Count);
				Assert.AreEqual (today_file, task.ResolvedPackageMap);
				Assert.IsFalse (File.Exists (yesterday_file));

			} finally {
				MavenDownloadTests.DeleteTempDirectory (temp_cache_dir);
			}
		}

		[TestMethod]
		public async Task MalformedFileName ()
		{
			// Make sure a malformed file name doesn't cause an exception, a new file should be downloaded and returned
			var engine = new MockBuildEngine (Console.Out, []);
			var temp_cache_dir = Path.Combine (Path.GetTempPath (), Guid.NewGuid ().ToString ());
			var malformed_file = Path.Combine (temp_cache_dir, $"microsoft-packages-dummy.json");
			var today_file = Path.Combine (temp_cache_dir, GetFileName (DateTime.Today));

			try {
				Directory.CreateDirectory (temp_cache_dir);
				File.WriteAllText (malformed_file, "dummy file");

				var task = new GetMicrosoftNuGetPackagesMap {
					BuildEngine = engine,
					MavenCacheDirectory = temp_cache_dir,
				};

				await task.RunTaskAsync ();

				Assert.AreEqual (0, engine.Errors.Count);
				Assert.AreEqual (today_file, task.ResolvedPackageMap);
				Assert.IsTrue (File.Exists (today_file));

			} finally {
				MavenDownloadTests.DeleteTempDirectory (temp_cache_dir);
			}
		}

		// This test can only be run manually, since it requires changing the URL to a non-existent one.
		// But I wanted to ensure I had tested this scenario.
		//[Test]
		public async Task CachedYesterdayFile_NewFileFails ()
		{
			// If a file only exists for yesterday, but we fail to download a new file today, return
			// the old file and don't delete it
			var engine = new MockBuildEngine (Console.Out, []);
			var temp_cache_dir = Path.Combine (Path.GetTempPath (), Guid.NewGuid ().ToString ());
			var yesterday_file = Path.Combine (temp_cache_dir, GetFileName (DateTime.Today.AddDays (-1)));

			try {
				Directory.CreateDirectory (temp_cache_dir);
				File.WriteAllText (yesterday_file, "dummy file");

				var task = new GetMicrosoftNuGetPackagesMap {
					BuildEngine = engine,
					MavenCacheDirectory = temp_cache_dir,
				};

				await task.RunTaskAsync ();

				Assert.AreEqual (0, engine.Errors.Count);
				Assert.AreEqual (yesterday_file, task.ResolvedPackageMap);
				Assert.IsTrue (File.Exists (yesterday_file));

			} finally {
				MavenDownloadTests.DeleteTempDirectory (temp_cache_dir);
			}
		}
	}
}
