#nullable enable
using System;
using System.IO;
using Microsoft.Build.Framework;

using Xamarin.Android.Tasks;

namespace Microsoft.Android.Tasks
{
	class CompressedAssemblyInfo
	{
		const string CompressedAssembliesInfoKey = "__CompressedAssembliesInfo";

		public uint DescriptorIndex { get; }

		public CompressedAssemblyInfo (uint descriptorIndex)
		{
			DescriptorIndex = descriptorIndex;
		}

		public static string GetKey (string projectFullPath, string intermediateOutputPath, TaskEnvironment taskEnvironment)
		{
			ArgumentNullException.ThrowIfNull (projectFullPath);
			if (projectFullPath.IsNullOrEmpty ())
				throw new ArgumentException ("must be a non-empty string", nameof (projectFullPath));
			ArgumentNullException.ThrowIfNull (intermediateOutputPath);
			if (intermediateOutputPath.IsNullOrEmpty ())
				throw new ArgumentException ("must be a non-empty string", nameof (intermediateOutputPath));

			string project = Path.GetFullPath (taskEnvironment.GetAbsolutePath (projectFullPath).Value);
			string intermediate = Path.TrimEndingDirectorySeparator (Path.GetFullPath (taskEnvironment.GetAbsolutePath (intermediateOutputPath).Value));
			return $"{CompressedAssembliesInfoKey}:{project}:{intermediate}";
		}

		public static string GetDictionaryKey (ITaskItem assembly)
		{
			ArgumentNullException.ThrowIfNull (assembly);
			// Prefer %(DestinationSubPath) if set
			var path = assembly.GetMetadata ("DestinationSubPath");
			if (!path.IsNullOrEmpty ()) {
				return path;
			}
			// MSBuild sometimes only sets %(DestinationSubDirectory)
			var subDirectory = assembly.GetMetadata ("DestinationSubDirectory");
			return Path.Combine (subDirectory, Path.GetFileName (assembly.ItemSpec));
		}
	}
}
