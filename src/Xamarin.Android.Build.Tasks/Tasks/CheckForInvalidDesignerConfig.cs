#nullable enable

using Microsoft.Android.Build.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using System;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.IO;

namespace Xamarin.Android.Tasks
{
	/// <summary>
	/// Emits XA1034 is an assembly has a reference to _Microsoft.Android.Resource.Designer.dll
	/// * NOTE: only called when $(AndroidUseDesignerAssembly) is false
	/// </summary>
	[MSBuildMultiThreadableTask]
	public class CheckForInvalidDesignerConfig : MultithreadedAndroidTask
	{
		public override string TaskPrefix => "CIRF";

		public ITaskItem[]? Assemblies { get; set; }

		public override bool RunTask ()
		{
			if (Assemblies == null)
				return true;

			foreach (var assembly in Assemblies) {
				if (HasResourceDesignerAssemblyReference (assembly)) {
					Log.LogCodedError ("XA1034", Properties.Resources.XA1034, assembly);
				}
			}

			return !Log.HasLoggedErrors;
		}

		bool HasResourceDesignerAssemblyReference (ITaskItem assembly)
		{
			var path = TaskEnvironment.GetAbsolutePath (assembly.ItemSpec);
			if (!File.Exists (path)) {
				return false;
			}
			using var pe = new PEReader (File.OpenRead (path));
			if (!pe.HasMetadata) {
				return false;
			}
			var reader = pe.GetMetadataReader ();
			return HasResourceDesignerAssemblyReference (reader);
		}

		static bool HasResourceDesignerAssemblyReference (MetadataReader reader)
		{
			foreach (var handle in reader.AssemblyReferences) {
				var reference = reader.GetAssemblyReference (handle);
				var name = reader.GetString (reference.Name);
				if (string.Equals (name, "_Microsoft.Android.Resource.Designer", StringComparison.Ordinal)) {
					return true;
				}
			}
			return false;
		}
	}
}