using System;
using System.IO;
using System.Text;
using BenchmarkDotNet.Attributes;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;

namespace Xamarin.Android.Tools.Benchmarks;

/// <summary>
/// Models an incremental build in which a generator (e.g. GenerateTrimmableTypeMap) re-emits the
/// same set of Java sources whose outputs are already on disk and up to date.
/// </summary>
[MemoryDiagnoser]
[InProcess]
public class GeneratedFileCacheBenchmarks
{
	const int FileSizeChars = 4 * 1024;

	[Params (800)]
	public int FileCount { get; set; }

	string directory = "";
	string [] relativePaths = [];
	string [] contents = [];
	AbsolutePath [] outputPaths = [];
	AbsolutePath cachePath;

	[GlobalSetup]
	public void Setup ()
	{
		directory = Path.Combine (Path.GetTempPath (), "GeneratedFileCacheBenchmarks-" + Guid.NewGuid ().ToString ("N"));
		relativePaths = new string [FileCount];
		contents = new string [FileCount];
		outputPaths = new AbsolutePath [FileCount];
		var random = new Random (42);
		for (int i = 0; i < FileCount; i++) {
			relativePaths [i] = Path.Combine ($"pkg{i % 50}", $"Type{i}.java");
			contents [i] = CreateContent (random, i);
			outputPaths [i] = new AbsolutePath (Path.Combine (directory, relativePaths [i]));
		}
		cachePath = new AbsolutePath (Path.Combine (directory, "sources.cache"));

		var cache = new GeneratedFileCache ();
		WriteAll (cache);
		File.WriteAllText (cachePath, cache.ToText ());
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		if (Directory.Exists (directory)) {
			Directory.Delete (directory, recursive: true);
		}
	}

	[Benchmark (Baseline = true)]
	public int CopyIfStreamChanged ()
	{
		int written = 0;
		for (int i = 0; i < contents.Length; i++) {
			using var sw = MemoryStreamPool.Shared.CreateStreamWriter ();
			sw.Write (contents [i]);
			sw.Flush ();
			if (Files.CopyIfStreamChanged (sw.BaseStream, outputPaths [i], TaskEnvironment.Fallback)) {
				written++;
			}
		}
		return written;
	}

	[Benchmark]
	public int CachedCopyIfStreamChanged ()
	{
		var cache = GeneratedFileCache.Read (cachePath);
		int written = WriteAll (cache);
		return written + cache.ToText ().Length;
	}

	int WriteAll (GeneratedFileCache cache)
	{
		int written = 0;
		for (int i = 0; i < contents.Length; i++) {
			using var sw = MemoryStreamPool.Shared.CreateStreamWriter ();
			sw.Write (contents [i]);
			sw.Flush ();
			string sourceKey = Files.HashStream (sw.BaseStream);
			if (cache.IsUpToDate (relativePaths [i], sourceKey, outputPaths [i])) {
				continue;
			}
			if (Files.CopyIfStreamChanged (sw.BaseStream, outputPaths [i], TaskEnvironment.Fallback)) {
				written++;
			}
			cache.Record (relativePaths [i], sourceKey, outputPaths [i]);
		}
		return written;
	}

	static string CreateContent (Random random, int index)
	{
		var sb = new StringBuilder (FileSizeChars);
		sb.Append ("package pkg").Append (index % 50).Append (";\n\npublic class Type").Append (index).Append (" {\n");
		while (sb.Length < FileSizeChars) {
			sb.Append ("\tpublic native void n_method").Append (random.Next ()).Append (" ();\n");
		}
		return sb.Append ("}\n").ToString ();
	}
}
