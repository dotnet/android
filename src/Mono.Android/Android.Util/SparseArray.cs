using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

using Android.Runtime;

using Java.Interop;

namespace Android.Util
{
	[Register ("android/util/SparseArray", DoNotGenerateAcw=true)]
	public partial class SparseArray<
			[DynamicallyAccessedMembers (Constructors)]
			E
	> : SparseArray
	{
		[UnsafeAccessor (UnsafeAccessorKind.StaticField, Name = "_members")]
		// Returns a typed, GC-tracked byref to the managed static field; readonly prevents replacing its reference.
		static safe extern ref readonly JniPeerMembers GetPeerMembers (SparseArray? _);

		public SparseArray ()
		{
		}
		
		public SparseArray (int capacity)
			: base (capacity)
		{
		}
		
		// https://developer.android.com/reference/android/util/SparseArray#append(int,%20E)
		[Register ("append", "(ILjava/lang/Object;)V", "")]
		public virtual void Append (int key, E value)
		{
			const string id = "append.(ILjava/lang/Object;)V";
			object? arg = value;
			IntPtr lref = JavaConvert.ToLocalJniHandle (arg);
			try {
				unsafe {
					// SAFETY: The stack arguments match id; invocation retains this peer and finally retains the argument and releases lref.
					JniArgumentValue* args = stackalloc JniArgumentValue [2] { new (key), new (lref) };
					GetPeerMembers (null).InstanceMethods.InvokeVirtualVoidMethod (id, this, args);
				}
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (arg);
			}
		}
		
		[Register ("get", "(I)Ljava/lang/Object;", "")]
		[return: MaybeNull]
		public new virtual E Get (int key)
		{
			const string id = "get.(I)Ljava/lang/Object;";
			unsafe {
				// SAFETY: The stack argument matches id; invocation retains this peer and the result local transfers to conversion.
				JniArgumentValue* args = stackalloc JniArgumentValue [1] { new (key) };
				var result = GetPeerMembers (null).InstanceMethods.InvokeVirtualObjectMethod (id, this, args);
				return JavaConvert.FromJniHandle<E> (result.Handle, JniHandleOwnership.TransferLocalRef);
			}
		}

		[Register ("get", "(ILjava/lang/Object;)Ljava/lang/Object;", "")]
		[return: MaybeNull]
		public virtual E Get (int key, E valueIfKeyNotFound)
		{
			const string id = "get.(ILjava/lang/Object;)Ljava/lang/Object;";
			object? arg = valueIfKeyNotFound;
			IntPtr lref = JavaConvert.ToLocalJniHandle (arg);
			JniObjectReference result;
			try {
				unsafe {
					// SAFETY: The stack arguments match id; invocation retains this peer and finally retains the argument and releases lref.
					JniArgumentValue* args = stackalloc JniArgumentValue [2] { new (key), new (lref) };
					result = GetPeerMembers (null).InstanceMethods.InvokeVirtualObjectMethod (id, this, args);
				}
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (arg);
			}
			// SAFETY: The result local transfers to conversion.
			return unsafe (JavaConvert.FromJniHandle<E> (result.Handle, JniHandleOwnership.TransferLocalRef));
		}

		[Register ("indexOfValue", "(Ljava/lang/Object;)I", "")]
		public virtual int IndexOfValue (E value)
		{
			const string id = "indexOfValue.(Ljava/lang/Object;)I";
			object? arg = value;
			IntPtr lref = JavaConvert.ToLocalJniHandle (arg);
			try {
				unsafe {
					// SAFETY: The stack argument matches id; invocation retains this peer and finally retains the argument and releases lref.
					JniArgumentValue* args = stackalloc JniArgumentValue [1] { new (lref) };
					return GetPeerMembers (null).InstanceMethods.InvokeVirtualInt32Method (id, this, args);
				}
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (arg);
			}
		}

		[Register ("put", "(ILjava/lang/Object;)V", "")]
		public virtual void Put (int key, E value)
		{
			const string id = "put.(ILjava/lang/Object;)V";
			object? arg = value;
			IntPtr lref = JavaConvert.ToLocalJniHandle (arg);
			try {
				unsafe {
					// SAFETY: The stack arguments match id; invocation retains this peer and finally retains the argument and releases lref.
					JniArgumentValue* args = stackalloc JniArgumentValue [2] { new (key), new (lref) };
					GetPeerMembers (null).InstanceMethods.InvokeVirtualVoidMethod (id, this, args);
				}
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (arg);
			}
		}

		[Register ("setValueAt", "(ILjava/lang/Object;)V", "")]
		public virtual void SetValueAt (int index, E value)
		{
			const string id = "setValueAt.(ILjava/lang/Object;)V";
			object? arg = value;
			IntPtr lref = JavaConvert.ToLocalJniHandle (arg);
			try {
				unsafe {
					// SAFETY: The stack arguments match id; invocation retains this peer and finally retains the argument and releases lref.
					JniArgumentValue* args = stackalloc JniArgumentValue [2] { new (index), new (lref) };
					GetPeerMembers (null).InstanceMethods.InvokeVirtualVoidMethod (id, this, args);
				}
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (arg);
			}
		}
		
		[Register ("valueAt", "(I)Ljava/lang/Object;", "")]
		[return: MaybeNull]
		public new virtual E ValueAt (int index)
		{
			const string id = "valueAt.(I)Ljava/lang/Object;";
			unsafe {
				// SAFETY: The stack argument matches id; invocation retains this peer and the result local transfers to conversion.
				JniArgumentValue* args = stackalloc JniArgumentValue [1] { new (index) };
				var result = GetPeerMembers (null).InstanceMethods.InvokeVirtualObjectMethod (id, this, args);
				return JavaConvert.FromJniHandle<E> (result.Handle, JniHandleOwnership.TransferLocalRef);
			}
		}
	}
}
