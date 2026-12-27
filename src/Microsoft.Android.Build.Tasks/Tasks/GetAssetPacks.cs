#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.Android.Build.Tasks;
using System.Text.RegularExpressions;
using Xamarin.Android.Tasks;
using Properties = Xamarin.Android.Tasks.Properties;

namespace Microsoft.Android.Tasks
{
	// We have a list of files, we want to get the
	// ones that actually exist on disk.
	[MSBuildMultiThreadableTask]
	public partial class GetAssetPacks : MultithreadedAndroidTask
	{
		[GeneratedRegex ("^[A-Za-z0-9_]+$")]
		static partial Regex ValidAssetPackName { get; }

		public override string TaskPrefix => "GAP";

		[Required]
		public ITaskItem[] Assets { get; set; } = [];

		[Required]
		public ITaskItem IntermediateDir { get; set; } = null!;  // NRT - guarded by [Required]

		public string[] MetadataToCopy { get; set; } = { "DeliveryType" };

		[Output]
		public ITaskItem[]? AssetPacks { get; set; }

		public override bool RunTask ()
		{
			Dictionary<string, ITaskItem> assetPacks = new Dictionary<string, ITaskItem> ();
			Dictionary<string, List<string>> files = new Dictionary<string, List<string>> ();
			foreach (var asset in Assets) {
				var assetPack = asset.GetMetadata ("AssetPack");
				if (assetPack.IsNullOrEmpty () || string.Equals (assetPack, "base", StringComparison.OrdinalIgnoreCase))
					continue;
				if (!ValidAssetPackName.IsMatch (assetPack)) {
					Log.LogCodedError ("XA0140", Properties.Resources.XA0140, asset.ItemSpec, assetPack);
					continue;
				}
				if (!assetPacks.TryGetValue (assetPack, out ITaskItem? item)) {
					item = new TaskItem (assetPack);
					item.SetMetadata ("AssetPack", assetPack);
					item.SetMetadata ("AssetPackCacheFile", Path.Combine (IntermediateDir.ItemSpec, assetPack, "assetpack.cache"));
					assetPacks[assetPack] = item;
				}
				foreach (var metadata in MetadataToCopy) {
					if (item.GetMetadata (metadata).IsNullOrEmpty ())
						item.SetMetadata (metadata, asset.GetMetadata (metadata));
				}
				if (!files.ContainsKey (assetPack)) {
					files[assetPack] = new List<string> ();
				}
				files[assetPack].Add (asset.ItemSpec);
			}

			foreach (var kvp in assetPacks) {
				// write out the file cache list
				// write out the metadata as well.
				ITaskItem item = kvp.Value;
				var cacheFile = kvp.Value.GetMetadata ("AssetPackCacheFile");
				using (var sw = MemoryStreamPool.Shared.CreateStreamWriter ()) { 
					foreach (var file in files [kvp.Key]) {
						sw.WriteLine ($"{file}:{File.GetLastWriteTimeUtc (TaskEnvironment.GetAbsolutePath (file)).ToString (CultureInfo.InvariantCulture)}");
					}
					var deliveryType = item.GetMetadata ("DeliveryType") ?? "InstallTime";
					if (!IsDeliveryTypeValid (item, deliveryType)) {
						Log.LogCodedError ("XA1039", Properties.Resources.XA1039, item.ItemSpec, deliveryType);
					}
					sw.WriteLine (deliveryType);
					sw.Flush (); 
					Files.CopyIfStreamChanged (sw.BaseStream, TaskEnvironment.GetAbsolutePath (cacheFile), TaskEnvironment);
				}
			}

			AssetPacks = assetPacks.Values.ToArray();

			return !Log.HasLoggedErrors;
		}

		bool IsDeliveryTypeValid (ITaskItem item, string deliveryType)
		{
			if (string.Equals (deliveryType, "installtime", StringComparison.OrdinalIgnoreCase) &&
				string.Equals (deliveryType, "ondemand", StringComparison.OrdinalIgnoreCase) &&
				string.Equals (deliveryType, "fastfollow", StringComparison.OrdinalIgnoreCase)) {
					return false;
				}
			return true;
		}
	}
}