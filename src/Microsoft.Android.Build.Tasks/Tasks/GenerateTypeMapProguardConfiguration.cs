using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Properties = Xamarin.Android.Tasks.Properties;

namespace Microsoft.Android.Tasks;

[MSBuildMultiThreadableTask]
public class GenerateTypeMapProguardConfiguration : MultithreadedAndroidTask
{
	public override string TaskPrefix => "GTMPC";

	[Required]
	public ITaskItem [] TypeMapKeyFiles { get; set; } = [];

	[Required]
	public string OutputFile { get; set; } = "";

	public bool KeepInterfaceImplementations { get; set; }
	public bool EnableRuntimeRemapping { get; set; }

	public override bool RunTask ()
	{
		var classes = new SortedSet<string> (StringComparer.Ordinal);
		string currentFile = "";
		try {
			if (TypeMapKeyFiles.Length == 0) {
				Log.LogCodedError ("XA4328", Properties.Resources.XA4328, OutputFile, Properties.Resources.XA4328_NoInputs);
				return !Log.HasLoggedErrors;
			}

			foreach (var file in TypeMapKeyFiles) {
				currentFile = file.ItemSpec;
				using var reader = new StreamReader (TaskEnvironment.GetAbsolutePath (currentFile), new UTF8Encoding (false, true), detectEncodingFromByteOrderMarks: false);
				string? name;
				int lineNumber = 0;
				while ((name = reader.ReadLine ()) != null) {
					lineNumber++;
					if (string.IsNullOrWhiteSpace (name)) {
						continue;
					}
					if (!IsClassName (name)) {
						Log.LogCodedError ("XA4328", Properties.Resources.XA4328, currentFile,
							string.Format (CultureInfo.CurrentCulture, Properties.Resources.XA4328_InvalidName, lineNumber, name));
						return !Log.HasLoggedErrors;
					}
					// Static-member companions use a synthetic key, but JNI looks up the real interface.
					if (name.StartsWith ("mono/internal/", StringComparison.Ordinal)) {
						name = name.Substring ("mono/internal/".Length);
					}
					classes.Add (name.Replace ('/', '.'));
				}
			}

			currentFile = OutputFile;
			var outputFile = TaskEnvironment.GetAbsolutePath (OutputFile);
			var directory = Path.GetDirectoryName (outputFile);
			if (directory != null && directory.Length > 0) {
				Directory.CreateDirectory (directory);
			}
			var temporaryOutputFile = TaskEnvironment.GetAbsolutePath (outputFile + "." + Guid.NewGuid ().ToString ("N") + ".tmp");
			try {
				using (var writer = new StreamWriter (temporaryOutputFile, append: false, new UTF8Encoding (false)) { NewLine = "\n" }) {
					WriteHeader (writer);
					foreach (var name in classes) {
						WriteClassRule (writer, name);
					}
				}
				File.Move (temporaryOutputFile, outputFile, overwrite: true);
			} finally {
				File.Delete (temporaryOutputFile);
			}
		} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is DecoderFallbackException ||
				ex is ArgumentException || ex is NotSupportedException) {
			Log.LogCodedError ("XA4328", Properties.Resources.XA4328, currentFile, ex.Message);
			return !Log.HasLoggedErrors;
		}
		return !Log.HasLoggedErrors;
	}

	protected virtual void WriteHeader (TextWriter writer)
	{
		if (EnableRuntimeRemapping) {
			writer.WriteLine ("-keepclasseswithmembers,allowobfuscation interface * { public static <fields>; }");
			writer.WriteLine ("-keepclassmembers,includedescriptorclasses interface * { public static <fields>; }");
		}
	}

	protected virtual void WriteClassRule (TextWriter writer, string name)
	{
		if (EnableRuntimeRemapping) {
			writer.WriteLine ($"-keep,allowobfuscation class {name} {{ *; }}");
			writer.WriteLine ($"-keep,allowobfuscation interface {name} {{ *; }}");
			return;
		}

		writer.WriteLine ($"-keep class {name}");
		writer.WriteLine ($"-keep interface {name}");
		if (KeepInterfaceImplementations) {
			// Managed interface proxy selection observes Class.getInterfaces(), which R8 cannot see.
			// R8 "implements" also matches subclasses, so limit the rule to interface keys.
			writer.WriteLine ($"-if interface {name}");
			writer.WriteLine ($"-keep,allowshrinking,allowobfuscation class * implements {name}");
		}
	}

	internal static bool IsClassName (string name)
		=> TypeMapClassName.IsClassName (name);
}
