#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Java.Interop
{
	static class JniSystem {
		static JniType? _typeRef;
		static JniType TypeRef {
			get {return JniType.GetCachedJniType (ref _typeRef, "java/lang/System");}
		}

		static JniMethodInfo? _identityHashCode;

		// Read on every crossing that resolves a peer, so the per-call cache validity checks
		// in TypeRef/GetCachedStaticMethod and the argument validation in the generated
		// wrapper are worth skipping once the class and method are known.
		// The class and the method are published together as one immutable object: two separate
		// statics could be seen by another thread with the method set and the class still zero,
		// which CheckJNI rejects.
		sealed class IdentityHashCodeBinding {
			public readonly IntPtr  SystemClass;
			public readonly IntPtr  Method;

			public IdentityHashCodeBinding (IntPtr systemClass, IntPtr method)
			{
				SystemClass = systemClass;
				Method      = method;
			}
		}

		static volatile IdentityHashCodeBinding? _identityHashCodeBinding;

		[MethodImpl (MethodImplOptions.NoInlining)]
		static IdentityHashCodeBinding BindIdentityHashCode ()
		{
			var type = TypeRef;
			type.GetCachedStaticMethod (ref _identityHashCode, "identityHashCode", "(Ljava/lang/Object;)I");
			var binding = new IdentityHashCodeBinding (type.PeerReference.Handle, _identityHashCode.ID);
			_identityHashCodeBinding = binding;
			return binding;
		}

		internal static int IdentityHashCode (JniObjectReference value)
		{
			var binding = _identityHashCodeBinding ?? BindIdentityHashCode ();

			unsafe {
				// SAFETY: CallStaticIntMethodA uses this thread's JNIEnv with the cached java.lang.System class and method ID; args lives on this frame through the call.
				var args = stackalloc JniArgumentValue [1];
				args [0] = new JniArgumentValue (value);

				IntPtr __env = JniEnvironment.EnvironmentPointer;
				var tmp = JniNativeMethods.CallStaticIntMethodA (__env, binding.SystemClass, binding.Method, (IntPtr) args);
				if (JniNativeMethods.ExceptionCheck (__env) != 0) {
					Exception? __e = JniEnvironment.GetExceptionForLastThrowable (JniNativeMethods.ExceptionOccurred (__env));
					if (__e != null)
						ExceptionDispatchInfo.Capture (__e).Throw ();
				}
				return tmp;
			}
		}
	}
}
