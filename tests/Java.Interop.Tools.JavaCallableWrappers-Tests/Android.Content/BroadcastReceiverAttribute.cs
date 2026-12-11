using System;

namespace Android.Content {

	sealed partial class BroadcastReceiverAttribute : Attribute, Java.Interop.IJniNameProviderAttribute {
		public string Name { get; set; }
	}
}
