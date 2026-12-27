using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Build.Framework;

namespace Microsoft.Android.Build.Tasks
{
	/// <summary>
	/// Records, per generated file, a key identifying the content it was produced from and the size
	/// and last-write time of the output file afterwards. While both still match, the output is known
	/// to be up to date without opening it. Opening files (particularly under on-access anti-malware
	/// scanning) otherwise dominates incremental runs that rewrite hundreds of small files.
	/// </summary>
	[MSBuildMultiThreadableTaskAnalyzed]
	public sealed class GeneratedFileCache
	{
		const int FieldCount = 4;

		readonly struct Entry
		{
			public readonly string SourceKey;
			public readonly long Length;
			public readonly long LastWriteTimeUtcTicks;

			public Entry (string sourceKey, long length, long lastWriteTimeUtcTicks)
			{
				SourceKey = sourceKey;
				Length = length;
				LastWriteTimeUtcTicks = lastWriteTimeUtcTicks;
			}
		}

		readonly Dictionary<string, Entry> prior;
		readonly SortedDictionary<string, Entry> current = new SortedDictionary<string, Entry> (StringComparer.Ordinal);

		public GeneratedFileCache ()
			: this (new Dictionary<string, Entry> (StringComparer.Ordinal))
		{
		}

		GeneratedFileCache (Dictionary<string, Entry> prior)
		{
			this.prior = prior;
		}

		/// <summary>
		/// Reads a cache written by <see cref="ToText"/>. A missing or malformed file yields an empty cache.
		/// </summary>
		public static GeneratedFileCache Read (AbsolutePath path)
		{
			var entries = new Dictionary<string, Entry> (StringComparer.Ordinal);
			if (!File.Exists (path)) {
				return new GeneratedFileCache (entries);
			}
			foreach (var line in File.ReadLines (path)) {
				var fields = line.Split ('\t');
				if (fields.Length != FieldCount ||
						!long.TryParse (fields [2], NumberStyles.None, CultureInfo.InvariantCulture, out long length) ||
						!long.TryParse (fields [3], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)) {
					return new GeneratedFileCache ();
				}
				entries [fields [0]] = new Entry (fields [1], length, ticks);
			}
			return new GeneratedFileCache (entries);
		}

		/// <summary>
		/// Returns a key identifying a source file by its size and last-write time.
		/// </summary>
		public static string GetFileKey (AbsolutePath path)
		{
			var file = new FileInfo (path);
			return file.Length.ToString (CultureInfo.InvariantCulture) + ":" +
				file.LastWriteTimeUtc.Ticks.ToString (CultureInfo.InvariantCulture);
		}

		/// <summary>
		/// Returns true when <paramref name="outputPath"/> was last written from content with
		/// <paramref name="sourceKey"/> and has not changed since, and keeps that entry for the next build.
		/// </summary>
		public bool IsUpToDate (string key, string sourceKey, AbsolutePath outputPath)
		{
			if (!prior.TryGetValue (key, out var entry) || !string.Equals (entry.SourceKey, sourceKey, StringComparison.Ordinal)) {
				return false;
			}
			var output = new FileInfo (outputPath);
			if (!output.Exists || output.Length != entry.Length || output.LastWriteTimeUtc.Ticks != entry.LastWriteTimeUtcTicks) {
				return false;
			}
			current [key] = entry;
			return true;
		}

		/// <summary>
		/// Records that <paramref name="outputPath"/> now holds content with <paramref name="sourceKey"/>.
		/// </summary>
		public void Record (string key, string sourceKey, AbsolutePath outputPath)
		{
			var output = new FileInfo (outputPath);
			if (output.Exists) {
				current [key] = new Entry (sourceKey, output.Length, output.LastWriteTimeUtc.Ticks);
			}
		}

		/// <summary>
		/// Serializes the entries checked or recorded since this cache was read.
		/// </summary>
		public string ToText ()
		{
			var sb = new StringBuilder ();
			foreach (var pair in current) {
				sb.Append (pair.Key).Append ('\t')
					.Append (pair.Value.SourceKey).Append ('\t')
					.Append (pair.Value.Length.ToString (CultureInfo.InvariantCulture)).Append ('\t')
					.Append (pair.Value.LastWriteTimeUtcTicks.ToString (CultureInfo.InvariantCulture)).Append ('\n');
			}
			return sb.ToString ();
		}
	}
}
