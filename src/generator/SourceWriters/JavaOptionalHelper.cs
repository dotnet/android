#nullable enable

using MonoDroid.Generation;

namespace generator.SourceWriters
{
	public static class JavaOptionalHelper
	{
		public static void Generate (CodeGenerationOptions opt, GenerationInfo genInfo)
		{
			using var writer = genInfo.OpenStream (opt.GetFileName ("__JavaOptional__"));
			writer.Write ("""
				#nullable enable

				[global::System.Runtime.Versioning.SupportedOSPlatform ("android24.0")]
				internal static class __JavaOptional
				{
					static readonly global::Java.Interop.JniPeerMembers members = new global::Java.Interop.JniPeerMembers ("java/util/Optional", typeof (global::Java.Util.Optional));

					internal static global::Java.Interop.JniObjectReference GetValue (global::Java.Interop.IJavaPeerable optional)
					{
						try {
							// SAFETY: get() takes no arguments; optional stays alive through the JNI call.
							unsafe {
								return members.InstanceMethods.InvokeVirtualObjectMethod ("get.()Ljava/lang/Object;", optional, null);
							}
						} finally {
							global::System.GC.KeepAlive (optional);
						}
					}
				}
				""");
		}
	}
}
