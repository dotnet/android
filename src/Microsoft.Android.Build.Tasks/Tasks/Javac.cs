// Copyright (C) 2011 Xamarin, Inc. All rights reserved.

#nullable enable

using System;
using System.Globalization;
using System.Linq;
using System.IO;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using System.Text;
using System.Collections.Generic;
using Xamarin.Android.Tools;
using Microsoft.Android.Build.Tasks;
using Xamarin.Android.Tasks;

namespace Microsoft.Android.Tasks
{
	public class Javac : JavaCompileToolTask
	{
		public override string TaskPrefix => "JVC";

		[Required]
		public string ClassesOutputDirectory { get; set; } = "";

		public string? JavaPlatformJarPath { get; set; }

		public string? JavacTargetVersion { get; set; }
		public string? JavacSourceVersion { get; set; }

		public override string DefaultErrorCode => "JAVAC0000";

		public override bool RunTask ()
		{
			if (!Directory.Exists (ClassesOutputDirectory))
				Directory.CreateDirectory (ClassesOutputDirectory);
			return base.RunTask ();
		}

		protected override string GenerateCommandLineCommands ()
		{
			var cmd = new CommandLineBuilder ();

			cmd.AppendSwitchIfNotNull ("-J-Dfile.encoding=", "UTF8");

			// JDK 24+ warns when code in unnamed modules, such as Java agents injected into javac, uses native access
			if (Version.TryParse (JdkVersion, out var jdkVersion) && jdkVersion.Major >= 24) {
				cmd.AppendSwitch ("-J--enable-native-access=ALL-UNNAMED");
			}

			cmd.AppendFileNameIfNotNull (string.Format (CultureInfo.InvariantCulture, "@{0}", TemporarySourceListFile));

			if (int.TryParse (JavacSourceVersion, CultureInfo.InvariantCulture, out int sourceVersion) &&
					int.TryParse (JavacTargetVersion, CultureInfo.InvariantCulture, out int targetVersion) &&
					JavacSupportsRelease ()) {
				cmd.AppendSwitchIfNotNull ("--release ", Math.Max (sourceVersion, targetVersion).ToString (CultureInfo.InvariantCulture));
			} else {
				cmd.AppendSwitchIfNotNull ("-target ", JavacTargetVersion);
				cmd.AppendSwitchIfNotNull ("-source ", JavacSourceVersion);
				// Ignore warning when targeting older Java versions
				// JAVAC : warning : [options] source value 8 is obsolete and will be removed in a future release
				// JAVAC : warning : [options] target value 8 is obsolete and will be removed in a future release
				cmd.AppendSwitchIfNotNull ("-Xlint:", "-options");
			}

			return cmd.ToString ();
		}

		bool JavacSupportsRelease ()
		{
			if (JdkVersion.IsNullOrEmpty ()) {
				return false;
			}
			var jdkVersion  = Version.Parse (JdkVersion);
			return jdkVersion.Major >= 17;
		}

		protected override void WriteOptionsToResponseFile (StreamWriter sw)
		{
			var jars = new List<string> ();
			if (Jars != null)
				jars.AddRange (Jars.Select (i => i.ItemSpec.Replace (@"\", @"\\")));
			if (JavaPlatformJarPath != null)
				jars.Add (JavaPlatformJarPath.Replace (@"\", @"\\"));

			sw.WriteLine ($"-d \"{ClassesOutputDirectory.Replace (@"\", @"\\")}\"");
			sw.WriteLine ("-classpath \"{0}\"", string.Join (Path.PathSeparator.ToString (), jars));
			sw.WriteLine ($"-encoding UTF8");
		}
	}
}
