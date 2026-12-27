#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.Android.Build.Tasks;

namespace Xamarin.Android.Tasks
{
	[MSBuildMultiThreadableTask]
	public class CopyGeneratedJavaResourceClasses : MultithreadedAndroidTask
	{
		public override string TaskPrefix => "CGJ";

		[Required]
		public string SourceTopDirectory { get; set; } = "";
		public string? DestinationTopDirectory { get; set; }
		[Required]
		public string PrimaryPackageName { get; set; } = "";

		public string? ExtraPackages { get; set; }
		[Output]
		public string? PrimaryJavaResgenFile { get; set; }

		public override bool RunTask ()
		{
			var list = new List<string> ();
			foreach (var pkg in GetPackages ()) {
				string subpath = Path.Combine (pkg.Split ('.'));
				string src = Path.Combine (SourceTopDirectory, subpath, "R.java");

				if (!File.Exists (TaskEnvironment.GetAbsolutePath (src)))
					continue;

				//NOTE: DestinationTopDirectory is optional, and we can just use the file in SourceTopDirectory
				if (!DestinationTopDirectory.IsNullOrEmpty ()) {
					string dst = Path.Combine (DestinationTopDirectory, subpath, "R.java");
					Files.CopyIfChanged (TaskEnvironment.GetAbsolutePath (src), TaskEnvironment.GetAbsolutePath (dst), TaskEnvironment);
					list.Add (dst);
				} else {
					list.Add (src);
				}
			}
			// so far we only need the package's R.java for GenerateResourceDesigner input.
			PrimaryJavaResgenFile = list.FirstOrDefault ();

			return true;
		}

		IEnumerable<string> GetPackages ()
		{
			yield return PrimaryPackageName.ToLowerInvariant ();
			if (!ExtraPackages.IsNullOrEmpty ())
				foreach (var pkg in ExtraPackages.Split (':'))
					yield return pkg;
		}
	}
}

