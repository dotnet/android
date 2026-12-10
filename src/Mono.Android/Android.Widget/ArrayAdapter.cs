using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Android.Runtime;

using Java.Interop;

namespace Android.Widget {

	[Register ("android/widget/ArrayAdapter", DoNotGenerateAcw=true)]
	public partial class ArrayAdapter<
			[DynamicallyAccessedMembers (Constructors)]
			T
	> : ArrayAdapter {

		[UnsafeAccessor (UnsafeAccessorKind.StaticField, Name = "_members")]
		// Returns a typed, GC-tracked byref to the managed static field; readonly prevents replacing its reference.
		static safe extern ref readonly JniPeerMembers GetPeerMembers (ArrayAdapter? _);

		/// <safety>
		/// A nonzero <paramref name="handle"/> must be a live ArrayAdapter-compatible reference from this VM
		/// usable on this thread until construction returns or throws, with elements compatible with T's conversion.
		/// Own the requested transfer and exclude release/use of consumed aliases; zero preserves empty-peer initialization.
		/// Caller-unsafe enforcement on raw peer constructors is deferred; existing initialization APIs are unchanged.
		/// </safety>
		public ArrayAdapter (IntPtr handle, JniHandleOwnership transfer)
			: base (handle, transfer)
		{
		}

		static IntPtr id_ctor_Landroid_content_Context_I;
		[Register (".ctor", "(Landroid/content/Context;I)V", "")]
		public ArrayAdapter (Android.Content.Context context, int textViewResourceId)
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: AllocObject supplies this peer's owned handle; FinishCreateInstance runs
				// ArrayAdapter.<init>.(Landroid/content/Context;I)V while GC.KeepAlive retains context and this.
				if (GetType () == typeof (ArrayAdapter<T>)) {
					if (id_ctor_Landroid_content_Context_I == IntPtr.Zero)
						id_ctor_Landroid_content_Context_I = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "<init>", "(Landroid/content/Context;I)V");
					SetHandle (
							JNIEnv.AllocObject (GetPeerMembers (null).GetPeerTypeHandle ()),
							JniHandleOwnership.TransferLocalRef);
					JNIEnv.FinishCreateInstance (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_ctor_Landroid_content_Context_I, new JValue (context), new JValue (textViewResourceId));
				} else {
					SetHandle (
							JNIEnv.AllocObject (GetType ()),
							JniHandleOwnership.TransferLocalRef);
					JNIEnv.FinishCreateInstance (Handle, "(Landroid/content/Context;I)V"u8, new JValue (context), new JValue (textViewResourceId));
				}
				GC.KeepAlive (context);
				GC.KeepAlive (this);
			}
		}

		static IntPtr id_ctor_Landroid_content_Context_II;
		[Register (".ctor", "(Landroid/content/Context;II)V", "")]
		public ArrayAdapter (Android.Content.Context context, int resource, int textViewResourceId)
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: AllocObject supplies this peer's owned handle; FinishCreateInstance runs
				// ArrayAdapter.<init>.(Landroid/content/Context;II)V while GC.KeepAlive retains context and this.
				if (GetType () == typeof (ArrayAdapter<T>)) {
					if (id_ctor_Landroid_content_Context_II == IntPtr.Zero)
						id_ctor_Landroid_content_Context_II = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "<init>", "(Landroid/content/Context;II)V");
					SetHandle (
							JNIEnv.AllocObject (GetPeerMembers (null).GetPeerTypeHandle ()),
							JniHandleOwnership.TransferLocalRef);
					JNIEnv.FinishCreateInstance (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_ctor_Landroid_content_Context_II, new JValue (context), new JValue (resource), new JValue (textViewResourceId));
				} else {
					SetHandle (
							JNIEnv.AllocObject (GetType ()),
							JniHandleOwnership.TransferLocalRef);
					JNIEnv.FinishCreateInstance (Handle, "(Landroid/content/Context;II)V"u8, new JValue (context), new JValue (resource), new JValue (textViewResourceId));
				}
				GC.KeepAlive (context);
				GC.KeepAlive (this);
			}
		}

		static IntPtr id_ctor_Landroid_content_Context_IarrayLjava_lang_Object_;
		[Register (".ctor", "(Landroid/content/Context;I[Ljava/lang/Object;)V", "")]
		public ArrayAdapter (Android.Content.Context context, int textViewResourceId, T[] objects)
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: AllocObject supplies this peer's owned handle; finally deletes the temporary
				// array local and keeps context and this alive across FinishCreateInstance.
				IntPtr native_objects = JNIEnv.NewObjectArray (objects);
				try {
					if (GetType () == typeof (ArrayAdapter<T>)) {
						if (id_ctor_Landroid_content_Context_IarrayLjava_lang_Object_ == IntPtr.Zero)
							id_ctor_Landroid_content_Context_IarrayLjava_lang_Object_ = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "<init>", "(Landroid/content/Context;I[Ljava/lang/Object;)V");
						SetHandle (
								JNIEnv.AllocObject (GetPeerMembers (null).GetPeerTypeHandle ()),
								JniHandleOwnership.TransferLocalRef);
						JNIEnv.FinishCreateInstance (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_ctor_Landroid_content_Context_IarrayLjava_lang_Object_, new JValue (context), new JValue (textViewResourceId), new JValue (native_objects));
					} else {
						SetHandle (
								JNIEnv.AllocObject (GetType ()),
								JniHandleOwnership.TransferLocalRef);
						JNIEnv.FinishCreateInstance (Handle, "(Landroid/content/Context;I[Ljava/lang/Object;)V"u8, new JValue (context), new JValue (textViewResourceId), new JValue (native_objects));
					}
				} finally {
					JNIEnv.DeleteLocalRef (native_objects);
					GC.KeepAlive (context);
					GC.KeepAlive (this);
				}
			}
		}

		static IntPtr id_ctor_Landroid_content_Context_IIarrayLjava_lang_Object_;
		[Register (".ctor", "(Landroid/content/Context;II[Ljava/lang/Object;)V", "")]
		public ArrayAdapter (Android.Content.Context context, int resource, int textViewResourceId, T[] objects)
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: AllocObject supplies this peer's owned handle; finally deletes the temporary
				// array local and keeps context and this alive across FinishCreateInstance.
				IntPtr native_objects = JNIEnv.NewObjectArray<T> (objects);
				try {
					if (GetType () == typeof (ArrayAdapter<T>)) {
						if (id_ctor_Landroid_content_Context_IIarrayLjava_lang_Object_ == IntPtr.Zero)
							id_ctor_Landroid_content_Context_IIarrayLjava_lang_Object_ = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "<init>", "(Landroid/content/Context;II[Ljava/lang/Object;)V");
						SetHandle (
								JNIEnv.AllocObject (GetPeerMembers (null).GetPeerTypeHandle ()),
								JniHandleOwnership.TransferLocalRef);
						JNIEnv.FinishCreateInstance (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_ctor_Landroid_content_Context_IIarrayLjava_lang_Object_, new JValue (context), new JValue (resource), new JValue (textViewResourceId), new JValue (native_objects));
					} else {
						SetHandle (
								JNIEnv.AllocObject (GetType ()),
								JniHandleOwnership.TransferLocalRef);
						JNIEnv.FinishCreateInstance (Handle, "(Landroid/content/Context;II[Ljava/lang/Object;)V"u8, new JValue (context), new JValue (resource), new JValue (textViewResourceId), new JValue (native_objects));
					}
				} finally {
					JNIEnv.DeleteLocalRef (native_objects);
					GC.KeepAlive (context);
					GC.KeepAlive (this);
				}
			}
		}

		static IntPtr id_ctor_Landroid_content_Context_ILjava_util_List_;
		[Register (".ctor", "(Landroid/content/Context;ILjava/util/List;)V", "")]
		public ArrayAdapter (Android.Content.Context context, int textViewResourceId, System.Collections.Generic.IList<T> objects)
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: AllocObject supplies this peer's owned handle; finally deletes the temporary
				// list local and keeps context and this alive across FinishCreateInstance.
				IntPtr lrefObjects = JavaList<T>.ToLocalJniHandle (objects);
				try {
					if (GetType () == typeof (ArrayAdapter<T>)) {
						if (id_ctor_Landroid_content_Context_ILjava_util_List_ == IntPtr.Zero)
							id_ctor_Landroid_content_Context_ILjava_util_List_ = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "<init>", "(Landroid/content/Context;ILjava/util/List;)V");
						SetHandle (
								JNIEnv.AllocObject (GetPeerMembers (null).GetPeerTypeHandle ()),
								JniHandleOwnership.TransferLocalRef);
						JNIEnv.FinishCreateInstance (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_ctor_Landroid_content_Context_ILjava_util_List_, new JValue (context), new JValue (textViewResourceId), new JValue (lrefObjects));
					} else {
						SetHandle (
								JNIEnv.AllocObject (GetType ()),
								JniHandleOwnership.TransferLocalRef);
						JNIEnv.FinishCreateInstance (Handle, "(Landroid/content/Context;ILjava/util/List;)V"u8, new JValue (context), new JValue (textViewResourceId), new JValue (lrefObjects));
					}
				} finally {
					JNIEnv.DeleteLocalRef (lrefObjects);
					GC.KeepAlive (context);
					GC.KeepAlive (this);
				}
			}
		}

		static IntPtr id_ctor_Landroid_content_Context_IILjava_util_List_;
		[Register (".ctor", "(Landroid/content/Context;IILjava/util/List;)V", "")]
		public ArrayAdapter (Android.Content.Context context, int resource, int textViewResourceId, System.Collections.Generic.IList<T> objects)
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: AllocObject supplies this peer's owned handle; finally deletes the temporary
				// list local and keeps context and this alive across FinishCreateInstance.
				IntPtr lrefObjects = JavaList<T>.ToLocalJniHandle (objects);
				try {
					if (GetType () == typeof (ArrayAdapter<T>)) {
						if (id_ctor_Landroid_content_Context_IILjava_util_List_ == IntPtr.Zero)
							id_ctor_Landroid_content_Context_IILjava_util_List_ = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "<init>", "(Landroid/content/Context;IILjava/util/List;)V");
						SetHandle (
								JNIEnv.AllocObject (GetPeerMembers (null).GetPeerTypeHandle ()),
								JniHandleOwnership.TransferLocalRef);
						JNIEnv.FinishCreateInstance (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_ctor_Landroid_content_Context_IILjava_util_List_, new JValue (context), new JValue (resource), new JValue (textViewResourceId), new JValue (lrefObjects));
					} else {
						SetHandle (
								JNIEnv.AllocObject (GetType ()),
								JniHandleOwnership.TransferLocalRef);
						JNIEnv.FinishCreateInstance (Handle, "(Landroid/content/Context;IILjava/util/List;)V"u8, new JValue (context), new JValue (resource), new JValue (textViewResourceId), new JValue (lrefObjects));
					}
				} finally {
					JNIEnv.DeleteLocalRef (lrefObjects);
					GC.KeepAlive (context);
					GC.KeepAlive (this);
				}
			}
		}

		static IntPtr id_add_Ljava_lang_Object_;
		[Register ("add", "(Ljava/lang/Object;)V", "GetAdd_Ljava_lang_Object_Handler")]
		public void Add (T @object)
		{
			unsafe {
				// SAFETY: ArrayAdapter.add.(Ljava/lang/Object;)V matches this peer's JNI ABI.
				if (id_add_Ljava_lang_Object_ == IntPtr.Zero)
					id_add_Ljava_lang_Object_ = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "add", "(Ljava/lang/Object;)V");
			}
			object? arg = @object;
			IntPtr lref = JavaConvert.ToLocalJniHandle (arg);
			try {
				unsafe {
					// SAFETY: The stack arguments match the method ID; finally retains this peer and the argument and releases lref.
					JValue* args = stackalloc JValue [1] { new JValue (lref) };
					JNIEnv.CallNonvirtualVoidMethod (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_add_Ljava_lang_Object_, args);
				}
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (arg);
				GC.KeepAlive (this);
			}
		}

		static IntPtr id_createFromResource_Landroid_content_Context_II;
		[Register ("createFromResource", "(Landroid/content/Context;II)Landroid/widget/ArrayAdapter;", "")]
		public new static Android.Widget.ArrayAdapter<Java.Lang.ICharSequence> CreateFromResource (Android.Content.Context context, int textArrayResId, int textViewResId)
		{
			unsafe {
				// SAFETY: ArrayAdapter.createFromResource.(Landroid/content/Context;II)Landroid/widget/ArrayAdapter; matches this peer's JNI ABI. Result locals transfer to conversion.
				if (id_createFromResource_Landroid_content_Context_II == IntPtr.Zero)
					id_createFromResource_Landroid_content_Context_II = JNIEnv.GetStaticMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "createFromResource", "(Landroid/content/Context;II)Landroid/widget/ArrayAdapter;");
				var result = JavaConvert.FromJniHandle<ArrayAdapter<Java.Lang.ICharSequence>> (
						JNIEnv.CallStaticObjectMethod (GetPeerMembers (null).GetPeerTypeHandle (), id_createFromResource_Landroid_content_Context_II, new JValue (context), new JValue (textArrayResId), new JValue (textViewResId)),
							JniHandleOwnership.TransferLocalRef);
				GC.KeepAlive (context);
				return result ?? throw new InvalidOperationException ("Unable to marshal the return value to an Android.Widget.ArrayAdapter instance.");
			}
		}

		static IntPtr id_getItem_I;
		[Register ("getItem", "(I)Ljava/lang/Object;", "GetGetItem_IHandler")]
		public new T? GetItem (int position)
		{
			unsafe {
				// SAFETY: ArrayAdapter.getItem.(I)Ljava/lang/Object; matches this peer's JNI ABI.
				// GC.KeepAlive retains this peer and result locals transfer to conversion.
				if (id_getItem_I == IntPtr.Zero)
					id_getItem_I = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "getItem", "(I)Ljava/lang/Object;");
				JValue* args = stackalloc JValue [1] { new JValue (position) };
				IntPtr lref = JNIEnv.CallNonvirtualObjectMethod (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_getItem_I, args);
				GC.KeepAlive (this);
				return JavaConvert.FromJniHandle<T> (lref, JniHandleOwnership.TransferLocalRef);
			}
		}

		static IntPtr id_getPosition_Ljava_lang_Object_;
		[Register ("getPosition", "(Ljava/lang/Object;)I", "GetGetPosition_Ljava_lang_Object_Handler")]
		public int GetPosition (T item)
		{
			unsafe {
				// SAFETY: ArrayAdapter.getPosition.(Ljava/lang/Object;)I matches this peer's JNI ABI.
				if (id_getPosition_Ljava_lang_Object_ == IntPtr.Zero)
					id_getPosition_Ljava_lang_Object_ = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "getPosition", "(Ljava/lang/Object;)I");
			}
			object? arg = item;
			IntPtr lref = JavaConvert.ToLocalJniHandle (arg);
			try {
				unsafe {
					// SAFETY: The stack arguments match the method ID; finally retains this peer and the argument and releases lref.
					JValue* args = stackalloc JValue [1] { new JValue (lref) };
					return JNIEnv.CallNonvirtualIntMethod (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_getPosition_Ljava_lang_Object_, args);
				}
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (arg);
				GC.KeepAlive (this);
			}
		}

		static IntPtr id_insert_Ljava_lang_Object_I;
		[Register ("insert", "(Ljava/lang/Object;I)V", "GetInsert_Ljava_lang_Object_IHandler")]
		public void Insert (T @object, int index)
		{
			unsafe {
				// SAFETY: ArrayAdapter.insert.(Ljava/lang/Object;I)V matches this peer's JNI ABI.
				if (id_insert_Ljava_lang_Object_I == IntPtr.Zero)
					id_insert_Ljava_lang_Object_I = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "insert", "(Ljava/lang/Object;I)V");
			}
			object? arg = @object;
			IntPtr lref = JavaConvert.ToLocalJniHandle (arg);
			try {
				unsafe {
					// SAFETY: The stack arguments match the method ID; finally retains this peer and the argument and releases lref.
					JValue* args = stackalloc JValue [2] { new JValue (lref), new JValue (index) };
					JNIEnv.CallNonvirtualVoidMethod (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_insert_Ljava_lang_Object_I, args);
				}
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (arg);
				GC.KeepAlive (this);
			}
		}

		static IntPtr id_remove_Ljava_lang_Object_;
		[Register ("remove", "(Ljava/lang/Object;)V", "GetRemove_Ljava_lang_Object_Handler")]
		public void Remove (T @object)
		{
			unsafe {
				// SAFETY: ArrayAdapter.remove.(Ljava/lang/Object;)V matches this peer's JNI ABI.
				if (id_remove_Ljava_lang_Object_ == IntPtr.Zero)
					id_remove_Ljava_lang_Object_ = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "remove", "(Ljava/lang/Object;)V");
			}
			object? arg = @object;
			IntPtr lref = JavaConvert.ToLocalJniHandle (arg);
			try {
				unsafe {
					// SAFETY: The stack arguments match the method ID; finally retains this peer and the argument and releases lref.
					JValue* args = stackalloc JValue [1] { new JValue (lref) };
					JNIEnv.CallNonvirtualVoidMethod (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_remove_Ljava_lang_Object_, args);
				}
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (arg);
				GC.KeepAlive (this);
			}
		}

		static IntPtr id_sort_Ljava_util_Comparator_;
		[Register ("sort", "(Ljava/util/Comparator;)V", "GetSort_Ljava_util_Comparator_Handler")]
		public new void Sort (Java.Util.IComparator comparator)
		{
			unsafe {
				// SAFETY: ArrayAdapter.sort.(Ljava/util/Comparator;)V matches this peer's JNI ABI.
				if (id_sort_Ljava_util_Comparator_ == IntPtr.Zero)
					id_sort_Ljava_util_Comparator_ = JNIEnv.GetMethodID (GetPeerMembers (null).GetPeerTypeHandle (), "sort", "(Ljava/util/Comparator;)V");
				JNIEnv.CallNonvirtualVoidMethod (Handle, GetPeerMembers (null).GetPeerTypeHandle (), id_sort_Ljava_util_Comparator_, new JValue (comparator));
				GC.KeepAlive (comparator);
				GC.KeepAlive (this);
			}
		}
	}
}
