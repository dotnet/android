using System;

namespace Android.Content {

	sealed partial class ContentProviderAttribute : Attribute, Java.Interop.IJniNameProviderAttribute {
		public string Name { get; set; }
	}
}
