// Copyright (C) 2011 Xamarin, Inc. All rights reserved.

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using System.Security.Cryptography;
using Microsoft.Android.Build.Tasks;

namespace Xamarin.Android.Tasks
{
	// When we regenerate the Resource.designer.cs, if we write it
	// when it hasn't actually changed, the user will get a "Reload?"
	// prompt in IDEs, so we only want to copy the file if there is
	// an actual change.
	[MSBuildMultiThreadableTask]
	public class CopyIfChanged : MultithreadedAndroidTask
	{
		public override string TaskPrefix => "CIC";

		[Required]
		public ITaskItem[] SourceFiles { get; set; } = [];

		[Required]
		public ITaskItem[] DestinationFiles { get; set; } = [];

		public bool CompareFileLengths { get; set; } = true;

		// When true, always compare file contents instead of trusting timestamps and lengths.
		public bool VerifyContent { get; set; }

		[Output]
		public ITaskItem[]? ModifiedFiles { get; set; }

		private List<ITaskItem> modifiedFiles = new List<ITaskItem>();

		public CopyIfChanged ()
		{
		}

		public override bool RunTask ()
		{
			if (SourceFiles.Length != DestinationFiles.Length)
				throw new ArgumentException ("source and destination count mismatch");

			for (int i = 0; i < SourceFiles.Length; i++) {
				var srcPath = SourceFiles [i].ItemSpec;
				var src = new FileInfo (TaskEnvironment.GetAbsolutePath (srcPath));
				if (!src.Exists) {
					Log.LogDebugMessage ($"  Skipping {srcPath} it does not exist");
					continue;
				}
				var dest = new FileInfo (TaskEnvironment.GetAbsolutePath (DestinationFiles [i].ItemSpec));
				if (!VerifyContent && dest.Exists && dest.LastWriteTimeUtc > src.LastWriteTimeUtc && (CompareFileLengths ? dest.Length == src.Length : true)) {
					Log.LogDebugMessage ($"  Skipping {srcPath} it is up to date");
					continue;
				}
				if (!Files.CopyIfChanged (new AbsolutePath (src.FullName), new AbsolutePath (dest.FullName), TaskEnvironment)) {
					Log.LogDebugMessage ($"  Skipping {srcPath} it was not changed.");
					Files.SetWriteable (new AbsolutePath (dest.FullName));
					continue;
				}
				modifiedFiles.Add (new TaskItem (dest.FullName));
			}

			ModifiedFiles = modifiedFiles.ToArray ();

			return true;
		}
	}
}
