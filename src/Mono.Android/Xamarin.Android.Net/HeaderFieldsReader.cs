using System;

using Java.Interop;
using Java.Net;

namespace Xamarin.Android.Net
{
	/// <summary>
	/// Reads <c>HttpURLConnection.getHeaderFields ()</c> through JNI, using only local references.
	/// Reading it through its <c>IDictionary&lt;string, IList&lt;string&gt;&gt;</c> binding creates managed
	/// peers, each holding a global reference, for the map, its key set and that set's iterator, and for
	/// every header's value list, and converts each key back to a <c>java.lang.String</c> twice.
	/// </summary>
	static class HeaderFieldsReader
	{
		static JniType? urlConnectionType;
		static JniType? mapType;
		static JniType? iterableType;
		static JniType? iteratorType;
		static JniType? mapEntryType;
		static JniType? listType;
		static JniMethodInfo? getHeaderFields;
		static JniMethodInfo? entrySet;
		static JniMethodInfo? iterator;
		static JniMethodInfo? hasNext;
		static JniMethodInfo? next;
		static JniMethodInfo? getKey;
		static JniMethodInfo? getValue;
		static JniMethodInfo? size;
		static JniMethodInfo? get;

		// Returns a local reference to an iterator over getHeaderFields ().entrySet (), or an invalid
		// reference if getHeaderFields () returned null. The caller owns the returned reference.
		public static JniObjectReference GetEntryIterator (HttpURLConnection connection)
		{
			var type = JniType.GetCachedJniType (ref urlConnectionType, "java/net/URLConnection");
			var method = type.GetCachedInstanceMethod (ref getHeaderFields, "getHeaderFields", "()Ljava/util/Map;");
			// SAFETY: connection is a live java.net.URLConnection kept alive below, and method is URLConnection.getHeaderFields ().
			var map = unsafe (JniEnvironment.InstanceMethods.CallObjectMethod (connection.PeerReference, method));
			GC.KeepAlive (connection);
			if (!map.IsValid)
				return map;

			JniObjectReference set = default;
			try {
				type = JniType.GetCachedJniType (ref mapType, "java/util/Map");
				method = type.GetCachedInstanceMethod (ref entrySet, "entrySet", "()Ljava/util/Set;");
				// SAFETY: map is the live local java.util.Map returned above, and method is Map.entrySet ().
				set = unsafe (JniEnvironment.InstanceMethods.CallObjectMethod (map, method));

				type = JniType.GetCachedJniType (ref iterableType, "java/lang/Iterable");
				method = type.GetCachedInstanceMethod (ref iterator, "iterator", "()Ljava/util/Iterator;");
				// SAFETY: set is the live local java.util.Set returned above, and method is Iterable.iterator ().
				return unsafe (JniEnvironment.InstanceMethods.CallObjectMethod (set, method));
			} finally {
				JniObjectReference.Dispose (ref set);
				JniObjectReference.Dispose (ref map);
			}
		}

		// Reads the next Map.Entry from the iterator; the caller owns the returned entry reference.
		public static bool MoveNext (JniObjectReference entries, out JniObjectReference entry)
		{
			entry = default;
			if (!entries.IsValid)
				return false;

			var type = JniType.GetCachedJniType (ref iteratorType, "java/util/Iterator");
			var method = type.GetCachedInstanceMethod (ref hasNext, "hasNext", "()Z");
			// SAFETY: entries is the caller's live local java.util.Iterator, and method is Iterator.hasNext ().
			if (!unsafe (JniEnvironment.InstanceMethods.CallBooleanMethod (entries, method)))
				return false;

			method = type.GetCachedInstanceMethod (ref next, "next", "()Ljava/lang/Object;");
			// SAFETY: entries is the caller's live local java.util.Iterator, and method is Iterator.next ().
			entry = unsafe (JniEnvironment.InstanceMethods.CallObjectMethod (entries, method));
			return true;
		}

		public static string? GetKey (JniObjectReference entry)
		{
			var type = JniType.GetCachedJniType (ref mapEntryType, "java/util/Map$Entry");
			var method = type.GetCachedInstanceMethod (ref getKey, "getKey", "()Ljava/lang/Object;");
			// SAFETY: entry is the caller's live local java.util.Map.Entry, and method is Map.Entry.getKey ().
			var key = unsafe (JniEnvironment.InstanceMethods.CallObjectMethod (entry, method));
			return JniEnvironment.Strings.ToString (ref key, JniObjectReferenceOptions.CopyAndDispose);
		}

		// Reads the entry's List<String> value; a null list reads as no values.
		public static string?[] GetValues (JniObjectReference entry)
		{
			var type = JniType.GetCachedJniType (ref mapEntryType, "java/util/Map$Entry");
			var method = type.GetCachedInstanceMethod (ref getValue, "getValue", "()Ljava/lang/Object;");
			// SAFETY: entry is the caller's live local java.util.Map.Entry, and method is Map.Entry.getValue ().
			var list = unsafe (JniEnvironment.InstanceMethods.CallObjectMethod (entry, method));
			if (!list.IsValid)
				return [];

			try {
				type = JniType.GetCachedJniType (ref listType, "java/util/List");
				method = type.GetCachedInstanceMethod (ref size, "size", "()I");
				// SAFETY: list is the live local java.util.List returned above, and method is List.size ().
				int count = unsafe (JniEnvironment.InstanceMethods.CallIntMethod (list, method));
				if (count == 0)
					return [];

				method = type.GetCachedInstanceMethod (ref get, "get", "(I)Ljava/lang/Object;");
				var values = new string? [count];
				unsafe {
					// SAFETY: list is the live local java.util.List returned above, method is List.get (int),
					// and the stack argument slot outlives each synchronous call.
					JniArgumentValue* args = stackalloc JniArgumentValue [1];
					for (int i = 0; i < count; i++) {
						args [0] = new JniArgumentValue (i);
						var value = JniEnvironment.InstanceMethods.CallObjectMethod (list, method, args);
						values [i] = JniEnvironment.Strings.ToString (ref value, JniObjectReferenceOptions.CopyAndDispose);
					}
				}
				return values;
			} finally {
				JniObjectReference.Dispose (ref list);
			}
		}
	}
}
