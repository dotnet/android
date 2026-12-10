using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace Microsoft.Android.Tasks;

/// <summary>
/// Reads %(OutputPath)net-android-gradle.results.json for each AndroidGradleProject and
/// returns the recorded outputs. A results file that is invalid, has an unsupported
/// schema version, or refers to a missing file is deleted, so the next build runs Gradle again.
/// </summary>
[MSBuildMultiThreadableTask]
public class ResolveAndroidGradleOutputs : MultithreadedAndroidTask
{
	public const string ResultsFileName = "net-android-gradle.results.json";
	const int SchemaVersion = 1;

	public override string TaskPrefix => "RAGO";

	[Required]
	public ITaskItem [] Projects { get; set; } = [];

	[Output]
	public ITaskItem []? AndroidLibraries { get; set; }

	[Output]
	public ITaskItem []? AppOutputs { get; set; }

	public override bool RunTask ()
	{
		var libraries = new List<ITaskItem> ();
		var apps = new List<ITaskItem> ();
		foreach (var project in Projects) {
			string results = TaskEnvironment.GetAbsolutePath (Path.Combine (project.GetMetadata ("OutputPath"), ResultsFileName));
			if (!File.Exists (results)) {
				continue;
			}
			var outputs = Read (results, TaskEnvironment);
			if (outputs is null) {
				Log.LogDebugMessage ("Ignoring invalid or stale Gradle results '{0}'.", results);
				File.Delete (results);
				continue;
			}
			foreach (var (path, kind) in outputs) {
				var item = new TaskItem (path);
				if (kind == "apk") {
					apps.Add (item);
				} else if (string.Equals (project.GetMetadata ("CreateAndroidLibrary"), "true", StringComparison.OrdinalIgnoreCase)) {
					item.SetMetadata ("Bind", project.GetMetadata ("Bind"));
					item.SetMetadata ("Pack", project.GetMetadata ("Pack"));
					item.SetMetadata ("Visible", project.GetMetadata ("Visible"));
					libraries.Add (item);
				}
			}
		}
		AndroidLibraries = libraries.ToArray ();
		AppOutputs = apps.ToArray ();
		return !Log.HasLoggedErrors;
	}

	static List<(string Path, string Kind)>? Read (string results, TaskEnvironment environment)
	{
		try {
			using var document = JsonDocument.Parse (File.ReadAllBytes (environment.GetAbsolutePath (results)));
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object ||
					!root.TryGetProperty ("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32 () != SchemaVersion ||
					!root.TryGetProperty ("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Array) {
				return null;
			}
			var list = new List<(string, string)> ();
			foreach (var output in outputs.EnumerateArray ()) {
				if (output.ValueKind != JsonValueKind.Object ||
						!output.TryGetProperty ("path", out var p) || p.ValueKind != JsonValueKind.String ||
						!output.TryGetProperty ("kind", out var k) || k.ValueKind != JsonValueKind.String) {
					return null;
				}
				string path = p.GetString () ?? "";
				string kind = k.GetString () ?? "";
				if ((kind != "aar" && kind != "apk") || !Path.IsPathFullyQualified (path) || !File.Exists (environment.GetAbsolutePath (path))) {
					return null;
				}
				list.Add ((path, kind));
			}
			return list;
		} catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException) {
			return null;
		}
	}

	/// <summary>
	/// Writes a results file that lists the .aar and .apk files in the Gradle output directories.
	/// </summary>
	internal static void Write (string results, string outputPath, TaskEnvironment environment)
	{
		var files = new List<string> ();
		foreach (string relativeDirectory in new [] { "outputs", Path.Combine ("root-build", "outputs"), "projects" }) {
			var directory = environment.GetAbsolutePath (Path.Combine (outputPath, relativeDirectory));
			if (!Directory.Exists (directory)) {
				continue;
			}
			foreach (string file in Directory.EnumerateFiles (directory, "*", SearchOption.AllDirectories)) {
				string extension = Path.GetExtension (file);
				if (!extension.Equals (".aar", StringComparison.OrdinalIgnoreCase) && !extension.Equals (".apk", StringComparison.OrdinalIgnoreCase)) {
					continue;
				}
				// Below projects/, only use files in a module's outputs/ directory, not its intermediates.
				string relative = Path.GetRelativePath (outputPath, file);
				if (relative.Split (Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains ("outputs")) {
					files.Add (file);
				}
			}
		}
		files.Sort (StringComparer.Ordinal);
		WriteFiles (results, files, environment);
	}

	internal static void WriteFiles (string results, IEnumerable<string> files, TaskEnvironment environment)
	{
		using var stream = new MemoryStream ();
		using (var writer = new Utf8JsonWriter (stream, new JsonWriterOptions { Indented = true })) {
			writer.WriteStartObject ();
			writer.WriteNumber ("schemaVersion", SchemaVersion);
			writer.WriteStartArray ("outputs");
			foreach (string file in files) {
				writer.WriteStartObject ();
				writer.WriteString ("path", file);
				writer.WriteString ("kind", Path.GetExtension (file).TrimStart ('.').ToLowerInvariant ());
				writer.WriteEndObject ();
			}
			writer.WriteEndArray ();
			writer.WriteEndObject ();
		}
		Files.CopyIfStreamChanged (stream, environment.GetAbsolutePath (results), environment);
	}
}
