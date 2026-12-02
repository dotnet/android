//
// RemoveDir.cs: Removes a directory.
//
// Author:
//   Marek Sieradzki (marek.sieradzki@gmail.com)
// 
// (C) 2005 Marek Sieradzki
//
// Permission is hereby granted, free of charge, to any person obtaining
// a copy of this software and associated documentation files (the
// "Software"), to deal in the Software without restriction, including
// without limitation the rights to use, copy, modify, merge, publish,
// distribute, sublicense, and/or sell copies of the Software, and to
// permit persons to whom the Software is furnished to do so, subject to
// the following conditions:
//
// The above copyright notice and this permission notice shall be
// included in all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
// EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
// MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
// NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
// LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
// OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
// WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.


#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Build.Framework;
using Xamarin.Android.Tools;
using Microsoft.Android.Build.Tasks;

namespace Xamarin.Android.Tasks
{
	public class RemoveDirFixed : AndroidTask
	{
		public override string TaskPrefix => "RDF";

		const int ERROR_ACCESS_DENIED      = -2147024891; // 0x80070005
		const int ERROR_SHARING_VIOLATION  = -2147024864; // 0x80070020
		// On Unix, .NET maps `ENOTEMPTY` from `rmdir(2)` to this Win32 HResult,
		// so the same constant covers both Windows and Unix sources of
		// "Directory not empty". This is observed on NTFS volumes mounted via
		// the Linux `ntfs3` driver, where directory metadata can momentarily
		// report children that have just been unlinked, but is not specific
		// to that filesystem.
		const int ERROR_DIR_NOT_EMPTY      = -2147024751; // 0x80070091

		public override bool RunTask ()
		{
			var temporaryRemovedDirectories = new List<ITaskItem> (Directories.Length);

			foreach (var directory in Directories) {
				var fullPath = directory.GetMetadata ("FullPath");
				if (!Directory.Exists (fullPath)) {
					Log.LogDebugMessage ($"Directory did not exist: {fullPath}");
					continue;
				}
				int retryCount = 0;
				int attempts = RetryAttempts >= 0 ? RetryAttempts : Files.GetFileWriteRetryAttempts (TaskEnvironment.Fallback);
				int delay = RetryDelayMs >= 0 ? RetryDelayMs : Files.GetFileWriteRetryDelay (TaskEnvironment.Fallback);
				try {
					while (retryCount <= attempts) {
						try {
							// try to do a normal "fast" delete of the directory.
							// only do the set writable on the second attempt
							if (retryCount == 1)
								Files.SetDirectoryWriteable (TaskEnvironment.Fallback.GetAbsolutePath (fullPath));
							DeleteDirectory (fullPath, true);
							temporaryRemovedDirectories.Add (directory);
							break;
						} catch (Exception e) {
							switch (e) {
								case DirectoryNotFoundException:
									if (OS.IsWindows) {
										// .NET Framework rejects \\?\ paths with a trailing directory separator.
										fullPath = Files.ToLongPath (fullPath.TrimEnd (Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
										Log.LogDebugMessage ("Trying long path: " + fullPath);
										break;
									}
									throw;
								case UnauthorizedAccessException:
								case IOException:
									int code = Marshal.GetHRForException(e);
									if ((code != ERROR_ACCESS_DENIED && code != ERROR_SHARING_VIOLATION && code != ERROR_DIR_NOT_EMPTY) || retryCount >= attempts) {
										throw;
									};
									break;
								default:
									throw;
							}
							Thread.Sleep (delay);
							retryCount++;
						}
					}
				} catch (Exception ex) {
					Log.LogUnhandledException (TaskPrefix, ex);
				}
			}

			RemovedDirectories = temporaryRemovedDirectories.ToArray ();

			return !Log.HasLoggedErrors;
		}

		// This is needed for tests.
		internal Action<string, bool> DeleteDirectory { get; set; } = Directory.Delete;

		[Required]
		public ITaskItem [] Directories { get; set; } = [];

		/// <summary>
		/// Number of retry attempts when directory deletion fails.
		/// Defaults to Files.GetFileWriteRetryAttempts (TaskEnvironment) if not specified.
		/// </summary>
		public int RetryAttempts { get; set; } = -1;

		/// <summary>
		/// Delay in milliseconds between retry attempts.
		/// Defaults to Files.GetFileWriteRetryDelay (TaskEnvironment) if not specified.
		/// </summary>
		public int RetryDelayMs { get; set; } = -1;

		[Output]
		public ITaskItem []? RemovedDirectories { get; set; }
	}
}
