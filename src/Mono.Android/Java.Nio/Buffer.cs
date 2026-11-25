using System;
using Android.Runtime;

namespace Java.Nio {

	public partial class Buffer {

		public IntPtr GetDirectBufferAddress ()
		{
#if ANDROID_9
			if (IsDirect) {
				IntPtr address = JNIEnv.GetDirectBufferAddress (Handle);
				GC.KeepAlive (this);
				return address;
			}
#endif
			return IntPtr.Zero;
		}
	}
}
