using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Java.Interop;

namespace Android.Runtime {

	[Register ("java/util/ArrayList", DoNotGenerateAcw=true)]
	// java.util.ArrayList allows null values
	public partial class JavaList : Java.Lang.Object, System.Collections.IList {

		internal static readonly JniPeerMembers list_members = new JniPeerMembers ("java/util/List", typeof (JavaList), isInterface: true);
		internal static readonly JniPeerMembers iterator_members = new JniPeerMembers ("java/util/Iterator", typeof (JavaList), isInterface: true);

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.get(int)` throws an exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List.html?hl=en#get(int)
		//
		internal object? InternalGet (
				int location,
				[DynamicallyAccessedMembers (Constructors)]
				Type? targetType = null)
		{
			var obj = InternalGetReference (location);
			// SAFETY: List.get returned this owned local element reference; conversion consumes that
			// reference for synchronous use, while the managed location/type inputs add no raw caller obligation.
			return unsafe(JavaConvert.FromJniHandle (
					obj.Handle,
					JniHandleOwnership.TransferLocalRef,
					targetType));
		}

		internal JniObjectReference InternalGetReference (int location)
		{
			const string id = "get.(I)Ljava/lang/Object;";
			try {
				unsafe {
					// SAFETY: get.(I)Ljava/lang/Object; matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (location),
					};
					return list_members.InstanceMethods.InvokeAbstractObjectMethod (id, this, parameters);
				}
			} catch (Java.Lang.IndexOutOfBoundsException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentOutOfRangeException (ex.Message, ex);
			}
		}

		internal JniObjectReference GetArraySnapshot ()
		{
			// SAFETY: List.toArray() returns an owned local reference to an Object[].
			return unsafe (list_members.InstanceMethods.InvokeAbstractObjectMethod ("toArray.()[Ljava/lang/Object;", this, null));
		}

		internal int GetCopyCount (Array array, int array_index, string arrayIndexName)
		{
			if (array == null)
				throw new ArgumentNullException (nameof (array));
			if (array_index < 0)
				throw new ArgumentOutOfRangeException (arrayIndexName);
			int count = Count;
			if (array.Length - array_index < count)
				throw new ArgumentException (nameof (array));
			return count;
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//    `java.util.List.iterator()` is not documented to throw any exceptions.
		//
		public virtual Java.Util.IIterator Iterator ()
		{
			const string id = "iterator.()Ljava/util/Iterator;";
			unsafe {
				// SAFETY: java.util.List.iterator.()Ljava/util/Iterator; matches this peer's JNI ABI. Result locals transfer to conversion.
				JniObjectReference obj = list_members.InstanceMethods.InvokeAbstractObjectMethod (id, this, null);
				return Java.Lang.Object.GetObject<Java.Util.IIterator> (
						obj.Handle,
						JniHandleOwnership.TransferLocalRef)!;
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.set(int, Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List.html?hl=en#set(int,%20E)
		//
		internal void InternalSet (int location, object? value)
		{
			const string id = "set.(ILjava/lang/Object;)Ljava/lang/Object;";
			IntPtr lref = JavaConvert.ToLocalJniHandle (value);
			try {
				unsafe {
					// SAFETY: set.(ILjava/lang/Object;)Ljava/lang/Object; matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [2] {
						new JniArgumentValue (location),
						new JniArgumentValue (lref),
					};
					var r = list_members.InstanceMethods.InvokeAbstractObjectMethod (id, this, parameters);
					JniObjectReference.Dispose (ref r);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} catch (Java.Lang.IllegalArgumentException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentException (ex.Message, ex);
			} catch (Java.Lang.IndexOutOfBoundsException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentOutOfRangeException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (value);
			}
		}


		//
		// Exception audit:
		//
		//  Verdict
		//    No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//    `java.util.ArrayList.ctor()` is not documented to throw any exceptions. The `else` clause below
		//    instantiates a type we don't know at this time, so we have no information about the exceptions
		//    it may throw.
		//
		[Register (".ctor", "()V", "")]
		public JavaList ()
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: java.util.List.()V matches this peer's JNI ABI. Result locals transfer to conversion.
				const string id = "()V";
				var methods = JniPeerMembers.InstanceMethods;
				var obj = methods.StartCreateInstance (id, GetType (), null);
				SetHandle (obj.Handle, JniHandleOwnership.TransferLocalRef);
				methods.FinishCreateInstance (id, this, null);
			}
		}

		/// <safety>
		/// A nonzero <paramref name="handle"/> must be a live reference from this VM compatible with java.util.List.
		/// Local references must belong to this thread; retain the input until construction returns or throws.
		/// <paramref name="transfer"/> must match ownership the caller holds. Exclude concurrent use/release
		/// through aliases to a transferred handle; construction can consume it before a later failure.
		/// Zero is the existing empty-peer initialization path, not a usable Java instance.
		/// Caller-unsafe enforcement on raw peer constructors is deferred; existing initialization APIs are unchanged.
		/// </safety>
		public JavaList (IntPtr handle, JniHandleOwnership transfer) : base (handle, transfer) {}

		public JavaList (IEnumerable items) : this ()
		{
			if (items == null) {
				Dispose ();
				throw new ArgumentNullException ("items");
			}

			foreach (var item in items)
				Add (item);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//    `java.util.List.size()` is not documented to throw any exceptions.
		//
		public int Count {
			get {
				const string id = "size.()I";
				// SAFETY: java.util.List.size.()I matches this peer's JNI ABI.
				return unsafe(list_members.InstanceMethods.InvokeAbstractInt32Method (id, this, null));
			}
		}

		public bool IsFixedSize {
			get { return false; }
		}

		public bool IsReadOnly {
			get { return false; }
		}

		public bool IsSynchronized {
			get { return false; }
		}

#pragma warning disable CS8766 // Preserve the legacy nullable API and null SyncRoot behavior.
		public object? SyncRoot {
			get { return null; }
		}
#pragma warning restore CS8766

		public object? this [int index] {
			get {
				if (index < 0 || index >= Count)
					throw new ArgumentOutOfRangeException ("index");
				return InternalGet (index);
			}
			set { InternalSet (index, value); }
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.add(Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#add(E)
		//
		public int Add (object? item)
		{
			const string id = "add.(Ljava/lang/Object;)Z";
			IntPtr lref = JavaConvert.ToLocalJniHandle (item);
			try {
				unsafe {
					// SAFETY: add.(Ljava/lang/Object;)Z matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (lref),
					};
					list_members.InstanceMethods.InvokeAbstractBooleanMethod (id, this, parameters);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} catch (Java.Lang.IllegalArgumentException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (item);
			}
			return Count - 1;
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.clear()` throws an exception, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#clear()
		//
		public void Clear ()
		{
			const string id = "clear.()V";
			try {
				unsafe {
					// SAFETY: clear.()V matches this peer and its stack argument slots; invocation completes before they expire.
					list_members.InstanceMethods.InvokeAbstractVoidMethod (id, this, null);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.contains(Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#contains(java.lang.Object)
		//
		public bool Contains (object? item)
		{
			const string id = "contains.(Ljava/lang/Object;)Z";
			IntPtr lref = JavaConvert.ToLocalJniHandle (item);
			try {
				unsafe {
					// SAFETY: contains.(Ljava/lang/Object;)Z matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (lref),
					};
					return list_members.InstanceMethods.InvokeAbstractBooleanMethod (id, this, parameters);
				}
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (item);
			}
		}

		public void CopyTo (Array array, int array_index)
		{
			int count = GetCopyCount (array, array_index, nameof (array_index));
			if (count == 0)
				return;

			var snapshot = count == 1 ? default : GetArraySnapshot ();
			try {
				if (snapshot.IsValid) {
					count = JniEnvironment.Arrays.GetArrayLength (snapshot);
					if (array.Length - array_index < count)
						throw new ArgumentException (nameof (array));
				}

				var converter = new JavaConvert.ArrayElementConverter (array);
				for (int i = 0; i < count; i++) {
					var obj = snapshot.IsValid ? JniEnvironment.Arrays.GetObjectArrayElement (snapshot, i) : InternalGetReference (i);
					// SAFETY: Both paths return an owned local, transferred to conversion.
					var value = unsafe (converter.FromJniHandle (obj.Handle, JniHandleOwnership.TransferLocalRef));
					array.SetValue (value, array_index + i);
				}
			} finally {
				JniObjectReference.Dispose (ref snapshot);
			}
		}

		public IEnumerator GetEnumerator ()
		{
			return System.Linq.Extensions.ToEnumerator_Dispose (Iterator ());
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.indexOf(Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#indexOf(java.lang.Object)
		//
		public virtual int IndexOf (object? item)
		{
			const string id = "indexOf.(Ljava/lang/Object;)I";
			IntPtr lref = JavaConvert.ToLocalJniHandle (item);
			try {
				unsafe {
					// SAFETY: indexOf.(Ljava/lang/Object;)I matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (lref),
					};
					return list_members.InstanceMethods.InvokeAbstractInt32Method (id, this, parameters);
				}
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (item);
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.lastIndexOf(Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#lastIndexOf(java.lang.Object)
		//
		public virtual int LastIndexOf (object item)
		{
			const string id = "lastIndexOf.(Ljava/lang/Object;)I";
			IntPtr lref = JavaConvert.ToLocalJniHandle (item);
			try {
				unsafe {
					// SAFETY: lastIndexOf.(Ljava/lang/Object;)I matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (lref),
					};
					return list_members.InstanceMethods.InvokeAbstractInt32Method (id, this, parameters);
				}
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (item);
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.add(int, Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#add(int,%20E)
		//
		public void Insert (int index, object? item)
		{
			const string id = "add.(ILjava/lang/Object;)V";
			IntPtr lref = JavaConvert.ToLocalJniHandle (item);
			try {
				unsafe {
					// SAFETY: add.(ILjava/lang/Object;)V matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [2] {
						new JniArgumentValue (index),
						new JniArgumentValue (lref),
					};
					list_members.InstanceMethods.InvokeAbstractVoidMethod (id, this, parameters);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} catch (Java.Lang.IllegalArgumentException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentException (ex.Message, ex);
			} catch (Java.Lang.IndexOutOfBoundsException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentOutOfRangeException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (item);
			}
		}

		public void Remove (object? item)
		{
			int i = IndexOf (item);
			if (i < 0 || i >= Count)
				return;
			RemoveAt (i);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.remove(int)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#remove(int)
		//
		public void RemoveAt (int index)
		{
			const string id = "remove.(I)Ljava/lang/Object;";
			try {
				unsafe {
					// SAFETY: remove.(I)Ljava/lang/Object; matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (index),
					};
					JniObjectReference r = list_members.InstanceMethods.InvokeAbstractObjectMethod (id, this, parameters);
					JniObjectReference.Dispose (ref r);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			} catch (Java.Lang.IndexOutOfBoundsException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentOutOfRangeException (ex.Message, ex);
			}
		}
		
		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.set(int, Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#set(int,%20E)
		//
		public virtual Java.Lang.Object? Set (int location, Java.Lang.Object item)
		{
			const string id = "set.(ILjava/lang/Object;)Ljava/lang/Object;";
			JniObjectReference obj;
			try {
				unsafe {
					// SAFETY: set.(ILjava/lang/Object;)Ljava/lang/Object; matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [2] {
						new JniArgumentValue (location),
						new JniArgumentValue (item),
					};
					obj = list_members.InstanceMethods.InvokeAbstractObjectMethod (id, this, parameters);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} catch (Java.Lang.IllegalArgumentException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentException (ex.Message, ex);
			} catch (Java.Lang.IndexOutOfBoundsException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentOutOfRangeException (ex.Message, ex);
			} finally {
				GC.KeepAlive (item);
			}
			return Java.Lang.Object.GetObject<Java.Lang.Object> (
					obj.Handle,
					JniHandleOwnership.TransferLocalRef);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.subList(int, int)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#subList(int,%20int)
		//     https://developer.android.com/reference/java/util/ArrayList?hl=en#subList(int,%20int)
		//
		public virtual JavaList SubList (int start, int end)
		{
			const string id = "subList.(II)Ljava/util/List;";
			JniObjectReference obj;
			try {
				unsafe {
					// SAFETY: subList.(II)Ljava/util/List; matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [2] {
						new JniArgumentValue (start),
						new JniArgumentValue (end),
					};
					obj = list_members.InstanceMethods.InvokeAbstractObjectMethod (id, this, parameters);
				}
			} catch (Java.Lang.IllegalArgumentException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentException (ex.Message, ex);
			} catch (Java.Lang.IndexOutOfBoundsException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentOutOfRangeException (ex.Message, ex);
			}
			return new JavaList (
					obj.Handle,
					JniHandleOwnership.TransferLocalRef);
		}
		
		/// <safety>
		/// <paramref name="handle"/> must be null or a live reference to the matching Java collection/array
		/// from this VM, usable on this thread until conversion returns or throws. Generic element types
		/// must match the array/collection conversion; a cached peer does not validate an arbitrary handle.
		/// <paramref name="transfer"/> must describe ownership the caller holds. Do not race reference
		/// release or reuse aliases after ownership is consumed, including when conversion later fails.
		/// </safety>
		public static IList? FromJniHandle (IntPtr handle, JniHandleOwnership transfer)
		{
			if (handle == IntPtr.Zero)
				return null;

			var inst = (IJavaObject?) Java.Lang.Object.PeekObject (handle, typeof (IList));
			if (inst == null)
				inst = new JavaList (handle, transfer);
			else
				unsafe {
					// SAFETY: the caller's transfer contract covers this reference; the cached peer replaces it.
					JNIEnv.DeleteRef (handle, transfer);
				}

			return (IList) inst;
		}

		public static IntPtr ToLocalJniHandle (IList? items)
		{
			if (items == null)
				return IntPtr.Zero;

			var c = items as JavaList;
			if (c != null)
				return JNIEnv.ToLocalJniHandle (c);

			using (c = new JavaList (items))
				return JNIEnv.ToLocalJniHandle (c);
		}

		//
		// They provide "implementation" of java.util.ArrayList methods.
		// They could be "overriden" in derived classes if there is
		// some class that derives from ArrayList (since some methods
		// are abstract, it is mandatory to implement them.
		//
		// Here's the scenario that happens to any class that derives
		// from ArrayList and overrides add() method:
		//
		// - jar2xml excludes the add() override from the result api xml.
		//   In general, jar2xml excludes (AOSP excluded) any overrides
		//   that are defined enough in the base class. ArrayList has
		//   add() method, so the derived class does not need it.
		// - but in reality, it is not java.util.ArrayList but our
		//   JavaList which actually takes part of the base class.
		// - Since there is no API definition for add() because of above,
		//   they don't appear in the generated class.
		// - but after that, the generator tries to *implement* missing
		//   methods from its implementing interfaces, which includes
		//   java.util.List. And that interface contains add() method.
		//
		// Java.Util.IList does not exist, so we cannot implement explicitly.
		//	
		public virtual bool Add (Java.Lang.Object? item)
		{
			Add ((object?) item);
			return true;
		}

		public virtual bool Add (int index, Java.Lang.Object? item)
		{
			Insert (index, (object?) item);
			return true;
		}

		public virtual bool Add (JavaList collection)
		{
			return AddAll (0, collection);
		}
		
		public virtual bool AddAll (int location, JavaList collection)
		{
			int pos = location;
			bool ret = false;
			foreach (Java.Lang.Object? item in collection)
				ret |= Add (pos++, item);
			return ret;
		}
		
		// Clear() exists.
		
		public virtual bool Contains (Java.Lang.Object? item)
		{
			return Contains ((object?) item);
		}
		
		public virtual bool ContainsAll (JavaList collection)
		{
			foreach (Java.Lang.Object? item in collection)
				if (!Contains (item))
					return false;
			return true;
		}
		
		public virtual new bool Equals (Java.Lang.Object obj)
		{
			var collection = obj as JavaList;
			if (collection == null || Count != collection.Count)
				return false;
			// I'm not sure if this should be valid (i.e. Count doesn't change), hopefully it can be premised...
			for (int i = 0; i < Count; i++)
				if (!(this [i]?.Equals (collection [i]) == true))
					return false;
			return true;
		}
		
		public virtual Java.Lang.Object? Get (int location)
		{
			return (Java.Lang.Object?) InternalGet (location);
		}

		public virtual int IndexOf (Java.Lang.Object? item)
		{
			return IndexOf ((object?) item);
		}

		public virtual bool IsEmpty {
			get { return Count == 0; }
		}
		
		// Iterate() exists.

		// LastIndexOf() exists (added above, for code style consistency).
		
		// ListIterator does not exist in MfA, so listIterator() methods cannot be implemented.
		
		public virtual Java.Lang.Object? Remove (int location)
		{
			var ret = Get (location);
			RemoveAt (location);
			return ret;
		}
		
		public virtual bool Remove (Java.Lang.Object? item)
		{
			int i = IndexOf (item);
			if (i < 0 || i >= Count)
				return false;
			RemoveAt (i);
			return true;
		}
		
		public virtual bool RemoveAll (JavaList collection)
		{
			if (collection == null)
				throw new ArgumentNullException (nameof (collection));

			bool ret = false;
			for (int i = 0; i < Count;) {
				var reference = InternalGetReference (i);
				Java.Lang.Object? item = null;
				bool disposeItem = false;
				try {
					item = Java.Lang.Object.PeekObject<Java.Lang.Object> (reference.Handle);
					if (item == null && reference.IsValid) {
						// SAFETY: List.get returned this owned local, retained through the virtual calls below.
						item = unsafe(new Java.Lang.Object (reference.Handle, JniHandleOwnership.DoNotTransfer | JniHandleOwnership.DoNotRegister));
						disposeItem = true;
					}
					if (collection.Contains (item) && Remove (item))
						ret = true;
					else
						i++;
				} finally {
					// Do not leave temporary peers interned or dispose a caller's existing peer.
					if (disposeItem)
						item?.Dispose ();
					JniObjectReference.Dispose (ref reference);
				}
			}
			return ret;
		}
		
		public virtual bool RetainAll (JavaList collection)
		{
			bool ret = false;
			for (int i = 0; i < Count; i++) {
				var item = Get (i);
				if (!collection.Contains (item!)) {
					Remove (item!);
					ret = true;
					i--;
				}
			}
			return ret;
		}
		
		// Set() exists (added above, for code style consistency).
		
		public virtual int Size ()
		{
			return Count;
		}
		
		// SubList() exists (added above, for code style consistency).
		
		public virtual Java.Lang.Object [] ToArray (Java.Lang.Object [] array)
		{
			int arrayLength = array.Length;
			if (Count == 0)
				return array;

			var snapshot = GetArraySnapshot ();
			try {
				int count = JniEnvironment.Arrays.GetArrayLength (snapshot);
				if (arrayLength < count)
					array = new Java.Lang.Object [count];

				var converter = new JavaConvert.ArrayElementConverter (array);
				for (int i = 0; i < count; i++) {
					var obj = JniEnvironment.Arrays.GetObjectArrayElement (snapshot, i);
					// SAFETY: the snapshot owns the array local; the converter takes ownership of each element local.
					var value = unsafe (converter.FromJniHandle (obj.Handle, JniHandleOwnership.TransferLocalRef));
					array.SetValue (value, i);
				}
				return array;
			} finally {
				JniObjectReference.Dispose (ref snapshot);
			}
		}
		
		public virtual Java.Lang.Object [] ToArray ()
		{
			return ToArray (new Java.Lang.Object [0]);
		}
	}

	[Register ("java/util/ArrayList", DoNotGenerateAcw=true)]
	public class JavaList<
			[DynamicallyAccessedMembers (Constructors)]
			T
	> : JavaList, IList<T>, System.Collections.IList {

		readonly Func<IntPtr, JniHandleOwnership, T>? fromJniHandle;
		readonly Func<T, IntPtr>? toLocalJniHandle;

		JavaList (IntPtr handle, JniHandleOwnership transfer, Func<IntPtr, JniHandleOwnership, T> fromJniHandle, Func<T, IntPtr> toLocalJniHandle)
			: this (handle, transfer)
		{
			this.fromJniHandle = fromJniHandle;
			this.toLocalJniHandle = toLocalJniHandle;
		}

		JavaList (Func<IntPtr, JniHandleOwnership, T> fromJniHandle, Func<T, IntPtr> toLocalJniHandle)
			: this ()
		{
			this.fromJniHandle = fromJniHandle;
			this.toLocalJniHandle = toLocalJniHandle;
		}

		// SAFETY: Each caller supplies an owned local, consumed even if conversion throws.
		T? FromLocalJniHandle (IntPtr handle) => fromJniHandle != null
			? fromJniHandle (handle, JniHandleOwnership.TransferLocalRef)
			: unsafe (JavaConvert.FromJniHandle<T> (handle, JniHandleOwnership.TransferLocalRef));

		IntPtr ToLocalJniHandle (T value) => toLocalJniHandle != null
			? toLocalJniHandle (value)
			: JavaConvert.ToLocalJniHandle (value);

		//
		// Exception audit:
		//
		//  Verdict
		//    No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//    `java.util.ArrayList.ctor()` is not documented to throw any exceptions. The `else` clause below
		//    instantiates a type we don't know at this time, so we have no information about the exceptions
		//    it may throw.
		//
		[Register (".ctor", "()V", "")]
		public JavaList ()
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: java.util.List.()V matches this peer's JNI ABI. Result locals transfer to conversion.
				const string id = "()V";
				var methods = JniPeerMembers.InstanceMethods;
				var obj = methods.StartCreateInstance (id, GetType (), null);
				SetHandle (obj.Handle, JniHandleOwnership.TransferLocalRef);
				methods.FinishCreateInstance (id, this, null);
			}
		}

		/// <safety>
		/// A nonzero <paramref name="handle"/> must be a live reference from this VM compatible with java.util.List.
		/// Local references must belong to this thread; retain the input until construction returns or throws.
		/// <paramref name="transfer"/> must match ownership the caller holds. Exclude concurrent use/release
		/// through aliases to a transferred handle; construction can consume it before a later failure.
		/// Zero is the existing empty-peer initialization path, not a usable Java instance.
		/// Caller-unsafe enforcement on raw peer constructors is deferred; existing initialization APIs are unchanged.
		/// </safety>
		public JavaList (IntPtr handle, JniHandleOwnership transfer)
			: base (handle, transfer)
		{
		}

		public JavaList (IEnumerable<T> items) : this ()
		{
			if (items == null) {
				Dispose ();
				throw new ArgumentNullException ("items");
			}

			foreach (T item in items)
				Add (item);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.get(int)` throws an exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List.html?hl=en#get(int)
		//
		internal T? InternalGet (int location)
		{
			var obj = InternalGetReference (location);
			return FromLocalJniHandle (obj.Handle);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.set(int, Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List.html?hl=en#set(int,%20E)
		//
		internal void InternalSet (int location, T value)
		{
			const string id = "set.(ILjava/lang/Object;)Ljava/lang/Object;";
			IntPtr lref = ToLocalJniHandle (value);
			try {
				unsafe {
					// SAFETY: set.(ILjava/lang/Object;)Ljava/lang/Object; matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [2] {
						new JniArgumentValue (location),
						new JniArgumentValue (lref),
					};
					var r = list_members.InstanceMethods.InvokeAbstractObjectMethod (id, this, parameters);
					JniObjectReference.Dispose (ref r);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} catch (Java.Lang.IllegalArgumentException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentException (ex.Message, ex);
			} catch (Java.Lang.IndexOutOfBoundsException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentOutOfRangeException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (value);
			}
		}

		// C#'s IList<T> allows nulls but is not annotated as MaybeNull.
		[MaybeNull]
		public new T this [int index] {
			[return: MaybeNull]
#pragma warning disable CS8766 // Nullability of reference types in return type doesn't match implicitly implemented member because of nullability attributes.
			get {
#pragma warning restore CS8766 // Nullability of reference types in return type doesn't match implicitly implemented member because of nullability attributes.
				if (index < 0 || index >= Count)
					throw new ArgumentOutOfRangeException ("index");
				return InternalGet (index);
			}
			set { InternalSet (index, value); }
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.add(Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#add(E)
		//
		public void Add (T item)
		{
			const string id = "add.(Ljava/lang/Object;)Z";
			IntPtr lref = ToLocalJniHandle (item);
			try {
				unsafe {
					// SAFETY: add.(Ljava/lang/Object;)Z matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (lref),
					};
					list_members.InstanceMethods.InvokeAbstractBooleanMethod (id, this, parameters);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} catch (Java.Lang.IllegalArgumentException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (item);
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.contains(Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#contains(java.lang.Object)
		//
		public bool Contains (T item)
		{
			const string id = "contains.(Ljava/lang/Object;)Z";
			IntPtr lref = ToLocalJniHandle (item);
			try {
				unsafe {
					// SAFETY: contains.(Ljava/lang/Object;)Z matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (lref),
					};
					return list_members.InstanceMethods.InvokeAbstractBooleanMethod (id, this, parameters);
				}
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (item);
			}
		}

		public void CopyTo (T[] array, int array_index)
		{
			int count = GetCopyCount (array, array_index, nameof (array_index));
			if (count == 0)
				return;

			var snapshot = count == 1 ? default : GetArraySnapshot ();
			try {
				if (snapshot.IsValid) {
					count = JniEnvironment.Arrays.GetArrayLength (snapshot);
					if (array.Length - array_index < count)
						throw new ArgumentException (nameof (array));
				}

				// Java lists can contain null elements even when T is a non-nullable reference type.
				T?[] destination = array;
				for (int i = 0; i < count; i++) {
					var obj = snapshot.IsValid ? JniEnvironment.Arrays.GetObjectArrayElement (snapshot, i) : InternalGetReference (i);
					destination [array_index + i] = FromLocalJniHandle (obj.Handle);
				}
			} finally {
				JniObjectReference.Dispose (ref snapshot);
			}
		}

		System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator ()
		{
			return GetEnumerator ()!;
		}

#pragma warning disable CS8613 // Java lists can contain null elements even when T is non-nullable.
		public new IEnumerator<T?> GetEnumerator ()
		{
			if (fromJniHandle != null)
				return GetConvertedEnumerator ();
			return System.Linq.Extensions.ToEnumerator_Dispose<T> (Iterator ());
		}
#pragma warning restore CS8613

		IEnumerator<T?> GetConvertedEnumerator ()
		{
			using var iterator = Iterator ();
			while (iterator.HasNext)
				yield return GetNext (iterator);
		}

		T? GetNext (Java.Util.IIterator iterator)
		{
			// SAFETY: Iterator.next returns an owned local, consumed by FromLocalJniHandle.
			var obj = unsafe (iterator_members.InstanceMethods.InvokeAbstractObjectMethod ("next.()Ljava/lang/Object;", iterator, null));
			return FromLocalJniHandle (obj.Handle);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.indexOf(Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#indexOf(java.lang.Object)
		//
		public int IndexOf (T item)
		{
			const string id = "indexOf.(Ljava/lang/Object;)I";
			IntPtr lref = ToLocalJniHandle (item);
			try {
				unsafe {
					// SAFETY: indexOf.(Ljava/lang/Object;)I matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [1] {
						new JniArgumentValue (lref),
					};
					return list_members.InstanceMethods.InvokeAbstractInt32Method (id, this, parameters);
				}
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (item);
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.List.add(int, Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/List?hl=en#add(int,%20E)
		//
		public void Insert (int index, T item)
		{
			const string id = "add.(ILjava/lang/Object;)V";
			IntPtr lref = ToLocalJniHandle (item);
			try {
				unsafe {
					// SAFETY: add.(ILjava/lang/Object;)V matches this peer and its stack argument slots; invocation completes before they expire.
					JniArgumentValue* parameters = stackalloc JniArgumentValue [2] {
						new JniArgumentValue (index),
						new JniArgumentValue (lref),
					};
					list_members.InstanceMethods.InvokeAbstractVoidMethod (id, this, parameters);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NullReferenceException (ex.Message, ex);
			} catch (Java.Lang.IllegalArgumentException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentException (ex.Message, ex);
			} catch (Java.Lang.IndexOutOfBoundsException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new ArgumentOutOfRangeException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local; the existing finally releases it on return or throw.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (item);
			}
		}

		public bool Remove (T item)
		{
			int i = IndexOf (item);
			if (i < 0 || i >= Count)
				return false;
			RemoveAt (i);
			return true;
		}

		T GetTypedItem (object? item)
		{
			if (item is T typedItem)
				return typedItem;
			if (item == null)
				throw new ArgumentNullException (nameof (item));
			throw new InvalidCastException ($"Value must be of type '{typeof (T)}'.");
		}

		object? System.Collections.IList.this [int index] {
			get => fromJniHandle == null ? base [index] : this [index];
			set {
				if (fromJniHandle == null)
					base [index] = value;
				else
					this [index] = GetTypedItem (value);
			}
		}

#pragma warning disable CS8768 // Preserve the legacy null SyncRoot behavior.
		object? System.Collections.ICollection.SyncRoot => null;
#pragma warning restore CS8768

		int System.Collections.IList.Add (object? item)
		{
			if (fromJniHandle == null)
				return base.Add (item);
			int index = Count;
			Add (GetTypedItem (item));
			return index;
		}

		bool System.Collections.IList.Contains (object? item)
			=> fromJniHandle == null ? base.Contains (item) : item is T typedItem && Contains (typedItem);

		int System.Collections.IList.IndexOf (object? item)
			=> fromJniHandle == null ? ((JavaList) this).IndexOf (item) : item is T typedItem ? IndexOf (typedItem) : -1;

		void System.Collections.IList.Insert (int index, object? item)
		{
			if (fromJniHandle == null)
				base.Insert (index, item);
			else
				Insert (index, GetTypedItem (item));
		}

		void System.Collections.IList.Remove (object? item)
		{
			if (fromJniHandle == null)
				base.Remove (item);
			else if (item is T typedItem)
				Remove (typedItem);
		}

		void System.Collections.ICollection.CopyTo (Array array, int index)
		{
			if (fromJniHandle == null) {
				base.CopyTo (array, index);
				return;
			}

			int count = GetCopyCount (array, index, nameof (index));
			if (count == 0)
				return;

			var snapshot = count == 1 ? default : GetArraySnapshot ();
			try {
				if (snapshot.IsValid) {
					count = JniEnvironment.Arrays.GetArrayLength (snapshot);
					if (array.Length - index < count)
						throw new ArgumentException (nameof (array));
				}

				for (int i = 0; i < count; i++) {
					var obj = snapshot.IsValid ? JniEnvironment.Arrays.GetObjectArrayElement (snapshot, i) : InternalGetReference (i);
					array.SetValue (FromLocalJniHandle (obj.Handle), index + i);
				}
			} finally {
				JniObjectReference.Dispose (ref snapshot);
			}
		}
		
		/// <safety>
		/// <paramref name="handle"/> must be null or a live reference to the matching Java collection/array
		/// from this VM, usable on this thread until conversion returns or throws. Generic element types
		/// must match the array/collection conversion; a cached peer does not validate an arbitrary handle.
		/// <paramref name="transfer"/> must describe ownership the caller holds. Do not race reference
		/// release or reuse aliases after ownership is consumed, including when conversion later fails.
		/// </safety>
		public new static IList<T>? FromJniHandle (IntPtr handle, JniHandleOwnership transfer)
		{
			if (handle == IntPtr.Zero)
				return null;

			var inst = (IJavaObject?) Java.Lang.Object.PeekObject (handle, typeof (IList<T>));
			if (inst == null)
				inst = new JavaList<T> (handle, transfer);
			else
				unsafe {
					// SAFETY: the caller's transfer contract covers this reference; the cached peer replaces it.
					JNIEnv.DeleteRef (handle, transfer);
				}

			return (IList<T>) inst;
		}

		public static IntPtr ToLocalJniHandle (IList<T>? items)
		{
			if (items == null)
				return IntPtr.Zero;

			var c = items as JavaList<T>;
			if (c != null)
				return JNIEnv.ToLocalJniHandle (c);

			using (c = new JavaList<T>(items))
				return JNIEnv.ToLocalJniHandle (c);
		}

		/// <summary>Wraps a Java list with custom item converters.</summary>
		/// <param name="handle">A JNI reference to a Java list, or zero.</param>
		/// <param name="transfer">The ownership of <paramref name="handle"/>.</param>
		/// <param name="fromJniHandle">Converts an item and consumes its transferred reference, including on failure.</param>
		/// <param name="toLocalJniHandle">Boxes an item and returns an owned JNI local reference.</param>
		/// <safety>
		/// The list and item references must match the converters' types and be usable on this thread.
		/// Retain the list reference until this call returns; transfer must match the caller's ownership.
		/// </safety>
		public static IList<T>? FromJniHandle (IntPtr handle, JniHandleOwnership transfer, Func<IntPtr, JniHandleOwnership, T> fromJniHandle, Func<T, IntPtr> toLocalJniHandle)
		{
			if (fromJniHandle == null || toLocalJniHandle == null) {
				unsafe {
					// SAFETY: Release the transferred reference even when converter validation fails.
					JNIEnv.DeleteRef (handle, transfer);
				}
				ArgumentNullException.ThrowIfNull (fromJniHandle);
				ArgumentNullException.ThrowIfNull (toLocalJniHandle);
			}
			if (handle == IntPtr.Zero)
				return null;

			if (Java.Lang.Object.PeekObject (handle, typeof (IList<T>)) is JavaList<T> list &&
					list.fromJniHandle == fromJniHandle && list.toLocalJniHandle == toLocalJniHandle) {
				// SAFETY: The cached peer retains the list; consume the caller's transferred reference.
				unsafe {
					JNIEnv.DeleteRef (handle, transfer);
				}
				return list;
			}
			return new JavaList<T> (handle, transfer, fromJniHandle, toLocalJniHandle);
		}

		/// <summary>Creates a local Java list reference with custom item converters.</summary>
		/// <param name="items">The list to pass to Java, or null.</param>
		/// <param name="fromJniHandle">Converts an item and consumes its transferred reference, including on failure.</param>
		/// <param name="toLocalJniHandle">Boxes an item and returns an owned JNI local reference.</param>
		public static IntPtr ToLocalJniHandle (IList<T>? items, Func<IntPtr, JniHandleOwnership, T> fromJniHandle, Func<T, IntPtr> toLocalJniHandle)
		{
			ArgumentNullException.ThrowIfNull (fromJniHandle);
			ArgumentNullException.ThrowIfNull (toLocalJniHandle);
			if (items == null)
				return IntPtr.Zero;
			if (items is JavaList<T> list &&
					list.fromJniHandle == fromJniHandle &&
					list.toLocalJniHandle == toLocalJniHandle)
				return JNIEnv.ToLocalJniHandle (list);

			using var copy = new JavaList<T> (fromJniHandle, toLocalJniHandle);
			foreach (var item in items)
				copy.Add (item);
			return JNIEnv.ToLocalJniHandle (copy);
		}
	}
}
