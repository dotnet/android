using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Android.Runtime;

using Java.Interop;

namespace Android.Runtime {

	[Register ("java/util/HashMap", DoNotGenerateAcw=true)]
	// java.util.HashMap allows null keys and values
	public class JavaDictionary : Java.Lang.Object, System.Collections.IDictionary {

		class DictionaryEnumerator : IDictionaryEnumerator {

			IEnumerator simple_enumerator;

			public DictionaryEnumerator (JavaDictionary owner)
			{
				simple_enumerator = (owner as IEnumerable).GetEnumerator ();
			}

			public object? Current {
				get { return simple_enumerator.Current; }
			}
				
			public DictionaryEntry Entry {
				get { return (DictionaryEntry) Current!; }
			}

			public object Key {
				get { return Entry.Key; }
			}

			public object? Value {
				get { return Entry.Value; }
			}

			public bool MoveNext ()
			{
				return simple_enumerator.MoveNext ();
			}

			public void Reset ()
			{
				simple_enumerator.Reset ();
			}
		}


		internal static IntPtr map_class = JNIEnv.FindClass ("java/util/Map");

		// Members used to enumerate Map.entrySet (), resolved on first enumeration.
		static class EntryIteration {
			internal static readonly IntPtr id_entrySet;
			internal static readonly IntPtr id_iterator;
			internal static readonly IntPtr id_next;
			internal static readonly IntPtr id_getKey;
			internal static readonly IntPtr id_getValue;

			static EntryIteration ()
			{
				unsafe {
					// SAFETY: map_class, set_class, and the owned class references are live; each name and signature
					// matches the interface method. The finally blocks release the owned class references.
					id_entrySet = JNIEnv.GetMethodID (map_class, "entrySet", "()Ljava/util/Set;");
					id_iterator = JNIEnv.GetMethodID (JavaSet.set_class, "iterator", "()Ljava/util/Iterator;");
					IntPtr iterator_class = JNIEnv.FindClass ("java/util/Iterator");
					try {
						id_next = JNIEnv.GetMethodID (iterator_class, "next", "()Ljava/lang/Object;");
					} finally {
						JNIEnv.DeleteGlobalRef (iterator_class);
					}
					IntPtr entry_class = JNIEnv.FindClass ("java/util/Map$Entry");
					try {
						id_getKey = JNIEnv.GetMethodID (entry_class, "getKey", "()Ljava/lang/Object;");
						id_getValue = JNIEnv.GetMethodID (entry_class, "getValue", "()Ljava/lang/Object;");
					} finally {
						JNIEnv.DeleteGlobalRef (entry_class);
					}
				}
			}
		}

		static IntPtr id_clear;
		internal static IntPtr id_containsKey;
		internal static IntPtr id_get;
		static IntPtr id_keySet;
		internal static IntPtr id_put;
		internal static IntPtr id_remove;
		static IntPtr id_size;
		static IntPtr id_values;

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.Collection.get(Object, Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/Map#get(java.lang.Object)
		//
		internal object? Get (object key)
		{
			// SAFETY: InvokeGet returns an owned local result reference, which transfers to conversion.
			return unsafe (JavaConvert.FromJniHandle (InvokeGet (key), JniHandleOwnership.TransferLocalRef));
		}

		// Calls Map.get(Object) for both the non-generic and generic dictionaries; returns an owned local reference.
		internal IntPtr InvokeGet<TKey> (TKey key, bool requireExistingKey = false, [CallerMemberName] string? caller = null)
		{
			if (id_get == IntPtr.Zero)
				// SAFETY: get.(Ljava/lang/Object;)Ljava/lang/Object; is resolved from the retained collection class.
				id_get = unsafe (JNIEnv.GetMethodID (map_class, "get", "(Ljava/lang/Object;)Ljava/lang/Object;"));
			IntPtr lref = JavaConvert.ToLocalJniHandle (key);
			try {
				unsafe {
					// SAFETY: get.(Ljava/lang/Object;)Ljava/lang/Object; and containsKey.(Ljava/lang/Object;)Z
					// match this peer and its stack argument slot;
					// finally retains this peer and the key, and releases lref, after the synchronous call.
					JValue* args = stackalloc JValue [1] { new JValue (lref) };
					if (requireExistingKey) {
						if (id_containsKey == IntPtr.Zero)
							id_containsKey = JNIEnv.GetMethodID (map_class, "containsKey", "(Ljava/lang/Object;)Z");
						// Preserve containsKey-before-get semantics, using the same Java key for both calls.
						if (!JNIEnv.CallBooleanMethod (Handle, id_containsKey, args))
							throw new KeyNotFoundException ();
					}
					return JNIEnv.CallObjectMethod (Handle, id_get, args);
				}
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
				throw new NullReferenceException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (key);
				GC.KeepAlive (this);
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//    `java.util.Map.keySet()` is not documented to throw any exceptions.
		//
		internal IntPtr GetKeys ()
		{
			unsafe {
				// SAFETY: java.util.Map.keySet.()Ljava/util/Set; matches this peer's JNI ABI; GC.KeepAlive (this) retains this peer across the call.
				if (id_keySet == IntPtr.Zero)
					id_keySet = JNIEnv.GetMethodID (map_class, "keySet", "()Ljava/util/Set;");
				IntPtr keys = JNIEnv.CallObjectMethod (Handle, id_keySet);
				GC.KeepAlive (this);
				return keys;
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//    `java.util.Map.values()` is not documented to throw any exceptions.
		//
		internal IntPtr GetValues ()
		{
			unsafe {
				// SAFETY: java.util.Map.values.()Ljava/util/Collection; matches this peer's JNI ABI; GC.KeepAlive (this) retains this peer across the call.
				if (id_values == IntPtr.Zero)
					id_values = JNIEnv.GetMethodID (map_class, "values", "()Ljava/util/Collection;");
				IntPtr values = JNIEnv.CallObjectMethod (Handle, id_values);
				GC.KeepAlive (this);
				return values;
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//    `java.util.Map.entrySet()` and `java.util.Set.iterator()` are not documented to throw any exceptions.
		//
		// Enumerators read each key and value from its entry. Looking each key up instead would convert it back
		// to Java for every entry, and Map.get() reorders access-ordered maps while their iterators are in use.
		internal Java.Util.IIterator GetEntryIterator ()
		{
			unsafe {
				// SAFETY: entrySet.()Ljava/util/Set; matches this peer and iterator.()Ljava/util/Iterator; matches the
				// returned set; GC.KeepAlive (this) retains this peer, the set local is released after the iterator call,
				// and the iterator local transfers to its peer.
				IntPtr entries = JNIEnv.CallObjectMethod (Handle, EntryIteration.id_entrySet);
				GC.KeepAlive (this);
				IntPtr iterator;
				try {
					iterator = JNIEnv.CallObjectMethod (entries, EntryIteration.id_iterator);
				} finally {
					JNIEnv.DeleteLocalRef (entries);
				}
				return Java.Lang.Object.GetObject<Java.Util.IIterator> (iterator, JniHandleOwnership.TransferLocalRef)
					?? throw new InvalidOperationException ("java.util.Set.iterator() returned null.");
			}
		}

		// Returns the iterator's next java.util.Map.Entry as an owned local reference.
		internal static IntPtr NextEntry (Java.Util.IIterator entries)
		{
			// SAFETY: next.()Ljava/lang/Object; matches the iterator peer, which GC.KeepAlive retains across the call.
			IntPtr entry = unsafe (JNIEnv.CallObjectMethod (entries.Handle, EntryIteration.id_next));
			GC.KeepAlive (entries);
			return entry;
		}

		// Returns the entry's key as an owned local reference.
		internal static IntPtr GetEntryKey (IntPtr entry)
		{
			// SAFETY: entry is a live java.util.Map.Entry reference and getKey.()Ljava/lang/Object; matches it.
			return unsafe (JNIEnv.CallObjectMethod (entry, EntryIteration.id_getKey));
		}

		// Returns the entry's value as an owned local reference.
		internal static IntPtr GetEntryValue (IntPtr entry)
		{
			// SAFETY: entry is a live java.util.Map.Entry reference and getValue.()Ljava/lang/Object; matches it.
			return unsafe (JNIEnv.CallObjectMethod (entry, EntryIteration.id_getValue));
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.Map.put(K, V)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/Map#put(K,%20V)
		//
		internal void Put (object key, object? value)
		{
			IntPtr r = InvokePut (key, value);
			unsafe {
				// SAFETY: r is the returned owned local; this preserves its existing release point.
				JNIEnv.DeleteLocalRef (r);
			}
		}

		// Calls Map.put(Object, Object) for both the non-generic and generic dictionaries; returns an owned local reference.
		internal IntPtr InvokePut<TKey, TValue> (TKey key, TValue value, [CallerMemberName] string? caller = null)
		{
			if (id_put == IntPtr.Zero)
				// SAFETY: put.(Ljava/lang/Object;Ljava/lang/Object;)Ljava/lang/Object; is resolved from the retained collection class.
				id_put = unsafe (JNIEnv.GetMethodID (map_class, "put", "(Ljava/lang/Object;Ljava/lang/Object;)Ljava/lang/Object;"));
			IntPtr lrefKey = JavaConvert.ToLocalJniHandle (key);
			try {
				IntPtr lrefValue = JavaConvert.ToLocalJniHandle (value);
				try {
					unsafe {
						// SAFETY: put.(Ljava/lang/Object;Ljava/lang/Object;)Ljava/lang/Object; matches this peer and its stack
						// argument slots; the finally blocks retain this peer and the arguments, and release the locals, after the synchronous call.
						JValue* args = stackalloc JValue [2] { new JValue (lrefKey), new JValue (lrefValue) };
						return JNIEnv.CallObjectMethod (Handle, id_put, args);
					}
				} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
					throw new NotSupportedException (ex.Message, ex);
				} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
					throw new InvalidCastException (ex.Message, ex);
				} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
					throw new NullReferenceException (ex.Message, ex);
				} catch (Java.Lang.IllegalArgumentException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
					throw new ArgumentException (ex.Message, ex);
				} finally {
					unsafe {
						// SAFETY: lrefValue is this method's owned local.
						JNIEnv.DeleteLocalRef (lrefValue);
					}
					GC.KeepAlive (value);
				}
			} finally {
				unsafe {
					// SAFETY: lrefKey is this method's owned local.
					JNIEnv.DeleteLocalRef (lrefKey);
				}
				GC.KeepAlive (key);
				GC.KeepAlive (this);
			}
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//    `java.util.HasMap.ctor()` is not documented to throw any exceptions. The `else` clause below
		//    instantiates a type we don't know at this time, so we have no information about the exceptions
		//    it may throw.
		//
		[Register (".ctor", "()V", "")]
		public JavaDictionary ()
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: AllocObject supplies this peer's owned handle; FinishCreateInstance invokes
				// the ()V constructor while GC.KeepAlive retains this.
				if (GetType () == typeof (JavaDictionary)) {
					SetHandle (
							// SAFETY: The complete ASCII literal supplies stable, NUL-terminated JNI class-name bytes.
							unsafe (JNIEnv.AllocObject ("java/util/HashMap"u8)),
							JniHandleOwnership.TransferLocalRef);
					JNIEnv.FinishCreateInstance (Handle, "()V"u8);
				} else {
					SetHandle (
							JNIEnv.AllocObject (GetType ()),
							JniHandleOwnership.TransferLocalRef);
					JNIEnv.FinishCreateInstance (Handle, "()V"u8);
				}
				GC.KeepAlive (this);
			}
		}

		/// <safety>
		/// A nonzero <paramref name="handle"/> must be a live reference from this VM compatible with java.util.Map.
		/// Local references must belong to this thread; retain the input until construction returns or throws.
		/// <paramref name="transfer"/> must match ownership the caller holds. Exclude concurrent use/release
		/// through aliases to a transferred handle; construction can consume it before a later failure.
		/// Zero is the existing empty-peer initialization path, not a usable Java instance.
		/// Caller-unsafe enforcement on raw peer constructors is deferred; existing initialization APIs are unchanged.
		/// </safety>
		public JavaDictionary (IntPtr handle, JniHandleOwnership transfer)
			: base (handle, transfer)
		{
		}

		public JavaDictionary (IDictionary items) : this ()
		{
			if (items == null) {
				Dispose ();
				throw new ArgumentNullException ("items");
			}

#pragma warning disable CS8605 // Unboxing a possibly null value.
			foreach (DictionaryEntry item in items)
#pragma warning restore CS8605 // Unboxing a possibly null value.
				Add (item.Key, item.Value);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    No need to wrap thrown exceptions in a BCL class
		//
		//  Rationale
		//    `java.util.Map.size()` is not documented to throw any exceptions.
		//
		public int Count {
			get {
				unsafe {
					// SAFETY: java.util.Map.size.()I matches this peer's JNI ABI; GC.KeepAlive (this) retains this peer across the call.
					if (id_size == IntPtr.Zero)
						id_size = JNIEnv.GetMethodID (map_class, "size", "()I");
					int count = JNIEnv.CallIntMethod (Handle, id_size);
					GC.KeepAlive (this);
					return count;
				}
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

		public ICollection Keys {
			get { return new JavaSet (GetKeys (), JniHandleOwnership.TransferLocalRef); }
		}

#pragma warning disable CS8766 // Preserve the legacy nullable API and null SyncRoot behavior.
		public object? SyncRoot {
			get { return null; }
		}
#pragma warning restore CS8766

		public ICollection Values {
			get { return new JavaCollection (GetValues (), JniHandleOwnership.TransferLocalRef); }
		}

		public object? this [object key] {
			get { return Get (key); }
			set { Put (key, value); }
		}

		public void Add (object key, object? value)
		{
			if (Contains (key))
				throw new ArgumentException ("The key '" + key + "' already exists.", "key");
			Put (key, value);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.Map.clear()` throws an exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/Map.html?hl=en#clear()
		//
		public void Clear ()
		{
			if (id_clear == IntPtr.Zero)
				// SAFETY: clear.()V is resolved from the retained collection class.
				id_clear = unsafe(JNIEnv.GetMethodID (map_class, "clear", "()V"));
			try {
				unsafe {
					// SAFETY: clear.()V matches this peer; GC.KeepAlive (this) retains this peer across the call.
					JNIEnv.CallVoidMethod (Handle, id_clear);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex)) {
				throw new NotSupportedException (ex.Message, ex);
			}
			GC.KeepAlive (this);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.Map.containsKey(Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/Map.html?hl=en#containsKey(java.lang.Object)
		//
		public bool Contains (object key)
		{
			return InvokeContainsKey (key);
		}

		// Calls Map.containsKey(Object) for both the non-generic and generic dictionaries.
		internal bool InvokeContainsKey<TKey> (TKey key, [CallerMemberName] string? caller = null)
		{
			if (id_containsKey == IntPtr.Zero)
				// SAFETY: containsKey.(Ljava/lang/Object;)Z is resolved from the retained collection class.
				id_containsKey = unsafe (JNIEnv.GetMethodID (map_class, "containsKey", "(Ljava/lang/Object;)Z"));
			IntPtr lref = JavaConvert.ToLocalJniHandle (key);
			try {
				unsafe {
					// SAFETY: containsKey.(Ljava/lang/Object;)Z matches this peer and its stack argument slot;
					// finally retains this peer and the key, and releases lref, after the synchronous call.
					JValue* args = stackalloc JValue [1] { new JValue (lref) };
					return JNIEnv.CallBooleanMethod (Handle, id_containsKey, args);
				}
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
				throw new NullReferenceException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (key);
				GC.KeepAlive (this);
			}
		}

		public void CopyTo (Array array, int array_index)
		{
			if (array == null)
				throw new ArgumentNullException ("array");
			else if (array_index < 0)
				throw new ArgumentOutOfRangeException ("array_index");
			else if (array.Length < array_index + Count)
				throw new ArgumentException ("array");
			int i = 0;
			foreach (var o in this)
				array.SetValue (o, array_index + i++);
		}

		IEnumerator IEnumerable.GetEnumerator ()
		{
			using (var entries = GetEntryIterator ())
				while (entries.HasNext) {
					IntPtr entry = NextEntry (entries);
					object? key, value;
					try {
						// SAFETY: GetEntryKey and GetEntryValue return owned local references, which transfer to conversion.
						key = unsafe (JavaConvert.FromJniHandle (GetEntryKey (entry), JniHandleOwnership.TransferLocalRef));
						value = unsafe (JavaConvert.FromJniHandle (GetEntryValue (entry), JniHandleOwnership.TransferLocalRef));
					} finally {
						unsafe {
							// SAFETY: entry is this method's owned local; no JNI reference spans the yield.
							JNIEnv.DeleteLocalRef (entry);
						}
					}
#pragma warning disable CS8604 // java.util.HashMap allows null keys.
					yield return new DictionaryEntry (key, value);
#pragma warning restore CS8604
				}
		}

		public IDictionaryEnumerator GetEnumerator ()
		{
			return new DictionaryEnumerator (this);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.Map.remove(Object, Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/Map.html?hl=en#remove(java.lang.Object,%20java.lang.Object)
		//
		public void Remove (object key)
		{
			IntPtr r = InvokeRemove (key);
			unsafe {
				// SAFETY: r is the returned owned local; this preserves its existing release point.
				JNIEnv.DeleteLocalRef (r);
			}
		}

		// Calls Map.remove(Object) for both the non-generic and generic dictionaries; returns an owned local reference.
		internal IntPtr InvokeRemove<TKey> (TKey key, [CallerMemberName] string? caller = null)
		{
			if (id_remove == IntPtr.Zero)
				// SAFETY: remove.(Ljava/lang/Object;)Ljava/lang/Object; is resolved from the retained collection class.
				id_remove = unsafe (JNIEnv.GetMethodID (map_class, "remove", "(Ljava/lang/Object;)Ljava/lang/Object;"));
			IntPtr lref = JavaConvert.ToLocalJniHandle (key);
			try {
				unsafe {
					// SAFETY: remove.(Ljava/lang/Object;)Ljava/lang/Object; matches this peer and its stack argument slot;
					// finally retains this peer and the key, and releases lref, after the synchronous call.
					JValue* args = stackalloc JValue [1] { new JValue (lref) };
					return JNIEnv.CallObjectMethod (Handle, id_remove, args);
				}
			} catch (Java.Lang.UnsupportedOperationException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
				throw new NotSupportedException (ex.Message, ex);
			} catch (Java.Lang.ClassCastException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
				throw new InvalidCastException (ex.Message, ex);
			} catch (Java.Lang.NullPointerException ex) when (JNIEnv.ShouldWrapJavaException (ex, caller)) {
				throw new NullReferenceException (ex.Message, ex);
			} finally {
				unsafe {
					// SAFETY: lref is this method's owned local.
					JNIEnv.DeleteLocalRef (lref);
				}
				GC.KeepAlive (key);
				GC.KeepAlive (this);
			}
		}
		
		/// <safety>
		/// <paramref name="handle"/> must be null or a live reference to the matching Java collection/array
		/// from this VM, usable on this thread until conversion returns or throws. Generic element types
		/// must match the array/collection conversion; a cached peer does not validate an arbitrary handle.
		/// <paramref name="transfer"/> must describe ownership the caller holds. Do not race reference
		/// release or reuse aliases after ownership is consumed, including when conversion later fails.
		/// </safety>
		public static IDictionary? FromJniHandle (IntPtr handle, JniHandleOwnership transfer)
		{
			if (handle == IntPtr.Zero)
				return null;

			var inst = (IJavaObject?) Java.Lang.Object.PeekObject (handle, typeof (IDictionary));
			if (inst == null)
				inst = new JavaDictionary (handle, transfer);
			else
				unsafe {
					// SAFETY: the caller's transfer contract covers this reference; the cached peer replaces it.
					JNIEnv.DeleteRef (handle, transfer);
				}

			return (IDictionary) inst;
		}

		public static IntPtr ToLocalJniHandle (IDictionary? dictionary)
		{
			if (dictionary == null)
				return IntPtr.Zero;

			var d = dictionary as JavaDictionary;
			if (d != null)
				return JNIEnv.ToLocalJniHandle (d);

			using (d = new JavaDictionary (dictionary))
				return JNIEnv.ToLocalJniHandle (d);
		}
	}

	//
	// Exception audit:
	//
	//  Verdict
	//    No need to wrap thrown exceptions in a BCL class
	//
	//  Rationale
	//    `java.util.HasMap.ctor()` is not documented to throw any exceptions. The `else` clause below
	//    instantiates a type we don't know at this time, so we have no information about the exceptions
	//    it may throw.
	//
	[Register ("java/util/HashMap", DoNotGenerateAcw=true)]
	public class JavaDictionary<
			[DynamicallyAccessedMembers (Constructors)]
			K,
			[DynamicallyAccessedMembers (Constructors)]
			V
	> : JavaDictionary, IDictionary<K, V> {

		[Register (".ctor", "()V", "")]
		public JavaDictionary ()
			: base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)
		{
			if (Handle != IntPtr.Zero)
				return;

			unsafe {
				// SAFETY: AllocObject supplies this peer's owned handle; FinishCreateInstance invokes
				// the ()V constructor while GC.KeepAlive retains this.
				if (GetType () == typeof (JavaDictionary<K, V>)) {
					SetHandle (
							// SAFETY: The complete ASCII literal supplies stable, NUL-terminated JNI class-name bytes.
							unsafe (JNIEnv.AllocObject ("java/util/HashMap"u8)),
							JniHandleOwnership.TransferLocalRef);
				} else {
					SetHandle (
							JNIEnv.AllocObject (GetType ()),
							JniHandleOwnership.TransferLocalRef);
				}
				JNIEnv.FinishCreateInstance (Handle, "()V"u8);
				GC.KeepAlive (this);
			}
		}

		/// <safety>
		/// A nonzero <paramref name="handle"/> must be a live reference from this VM compatible with java.util.Map.
		/// Local references must belong to this thread; retain the input until construction returns or throws.
		/// <paramref name="transfer"/> must match ownership the caller holds. Exclude concurrent use/release
		/// through aliases to a transferred handle; construction can consume it before a later failure.
		/// Zero is the existing empty-peer initialization path, not a usable Java instance.
		/// Caller-unsafe enforcement on raw peer constructors is deferred; existing initialization APIs are unchanged.
		/// </safety>
		public JavaDictionary (IntPtr handle, JniHandleOwnership transfer)
			: base (handle, transfer)
		{
		}

		public JavaDictionary (IDictionary<K, V> items) : this ()
		{
			if (items == null) {
				Dispose ();
				throw new ArgumentNullException ("items");
			}

			foreach (K key in items.Keys)
				Add (key, items [key]);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.Collection.get(Object, Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/Map#get(java.lang.Object)
		//
		internal V? Get (K key)
		{
			// SAFETY: InvokeGet returns an owned local result reference, which transfers to conversion.
			return unsafe (JavaConvert.FromJniHandle<V>(InvokeGet (key), JniHandleOwnership.TransferLocalRef));
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.Map.put(K, V)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/Map#put(K,%20V)
		//
		internal void Put (K key, V value)
		{
			IntPtr r = InvokePut (key, value);
			unsafe {
				// SAFETY: r is the returned owned local; this preserves its existing release point.
				JNIEnv.DeleteLocalRef (r);
			}
		}

		// C#'s IDictionary is documented as allowing implementations to determine if null is supported or not,
		// but is not annotated as MaybeNull.  Our implementation allows null.
		[MaybeNull]
		public V this [K key] {
			[return: MaybeNull]
#pragma warning disable CS8766 // Nullability of reference types in return type doesn't match implicitly implemented member because of nullability attributes.
			get {
#pragma warning restore CS8766 // Nullability of reference types in return type doesn't match implicitly implemented member because of nullability attributes.
				// SAFETY: InvokeGet returns an owned local result reference, which transfers to conversion.
				return unsafe (JavaConvert.FromJniHandle<V> (InvokeGet (key, requireExistingKey: true), JniHandleOwnership.TransferLocalRef));
			}
			set {
				Put (key, value);
			}
		}

		public new ICollection<K> Keys {
			get { return new JavaSet<K> (GetKeys (), JniHandleOwnership.TransferLocalRef); }
		}

		public new ICollection<V> Values {
			get { return new JavaCollection<V> (GetValues (), JniHandleOwnership.TransferLocalRef); }
		}

		public void Add (KeyValuePair<K, V> item)
		{
			Add (item.Key, item.Value);
		}

		public void Add (K key, V value)
		{
			if (ContainsKey (key))
				throw new ArgumentException ("The key '" + key + "' already exists.", "key");
			Put (key, value);
		}

		public bool Contains (KeyValuePair<K, V> item)
		{
			return ContainsKey (item.Key) && EqualityComparer<V>.Default.Equals (Get (item.Key), item.Value);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.Map.containsKey(Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/Map.html?hl=en#containsKey(java.lang.Object)
		//
		public bool ContainsKey (K key)
		{
			return InvokeContainsKey (key);
		}

		public void CopyTo (KeyValuePair<K, V>[] array, int array_index)
		{
			if (array == null)
				throw new ArgumentNullException ("array");
			else if (array_index < 0)
				throw new ArgumentOutOfRangeException ("array_index");
			else if (array.Length < array_index + Count)
				throw new ArgumentException ("array");
			int i = 0;
			foreach (KeyValuePair<K, V> pair in this)
				array [array_index + i++] = pair;
		}

		IEnumerator IEnumerable.GetEnumerator ()
		{
			return GetEnumerator ();
		}

		public new IEnumerator<KeyValuePair<K, V>> GetEnumerator ()
		{
			using (var entries = GetEntryIterator ())
				while (entries.HasNext) {
					IntPtr entry = NextEntry (entries);
					K? key;
					V? value;
					try {
						// SAFETY: GetEntryKey and GetEntryValue return owned local references, which transfer to conversion.
						key = unsafe (JavaConvert.FromJniHandle<K> (GetEntryKey (entry), JniHandleOwnership.TransferLocalRef));
						value = unsafe (JavaConvert.FromJniHandle<V> (GetEntryValue (entry), JniHandleOwnership.TransferLocalRef));
					} finally {
						unsafe {
							// SAFETY: entry is this method's owned local; no JNI reference spans the yield.
							JNIEnv.DeleteLocalRef (entry);
						}
					}
#pragma warning disable CS8604 // Possible null reference argument.
					yield return new KeyValuePair<K, V> (key, value);
#pragma warning restore CS8604 // Possible null reference argument.
				}
		}

		public bool Remove (KeyValuePair<K, V> pair)
		{
			return Contains (pair) && Remove (pair.Key);
		}

		//
		// Exception audit:
		//
		//  Verdict
		//    Exception wrapping is required.
		//
		//  Rationale
		//    `java.util.Map.remove(Object, Object)` throws a number of exceptions, see:
		//
		//     https://developer.android.com/reference/java/util/Map.html?hl=en#remove(java.lang.Object,%20java.lang.Object)
		//
		public bool Remove (K key)
		{
			bool contains = ContainsKey (key);
			IntPtr r = InvokeRemove (key);
			unsafe {
				// SAFETY: r is the returned owned local; this preserves its existing release point.
				JNIEnv.DeleteLocalRef (r);
			}
			return contains;
		}

		public bool TryGetValue (K key, out V value)
		{
#pragma warning disable CS8601 // Possible null reference assignment.
			value = Get (key);
#pragma warning restore CS8601 // Possible null reference assignment.
			return ContainsKey (key);
		}
		
		/// <safety>
		/// <paramref name="handle"/> must be null or a live reference to the matching Java collection/array
		/// from this VM, usable on this thread until conversion returns or throws. Generic element types
		/// must match the array/collection conversion; a cached peer does not validate an arbitrary handle.
		/// <paramref name="transfer"/> must describe ownership the caller holds. Do not race reference
		/// release or reuse aliases after ownership is consumed, including when conversion later fails.
		/// </safety>
		public new static IDictionary<K, V>? FromJniHandle (IntPtr handle, JniHandleOwnership transfer)
		{
			if (handle == IntPtr.Zero)
				return null;

			var inst = (IJavaObject?) Java.Lang.Object.PeekObject (handle, typeof (IDictionary<K, V>));
			if (inst == null)
				inst = new JavaDictionary<K, V> (handle, transfer);
			else
				unsafe {
					// SAFETY: the caller's transfer contract covers this reference; the cached peer replaces it.
					JNIEnv.DeleteRef (handle, transfer);
				}

			return (IDictionary<K, V>) inst;
		}

		public static IntPtr ToLocalJniHandle (IDictionary<K, V>? dictionary)
		{
			if (dictionary == null)
				return IntPtr.Zero;

			var d = dictionary as JavaDictionary<K, V>;
			if (d != null)
				return JNIEnv.ToLocalJniHandle (d);

			using (d = new JavaDictionary<K, V>(dictionary))
				return JNIEnv.ToLocalJniHandle (d);
		}
	}
}
