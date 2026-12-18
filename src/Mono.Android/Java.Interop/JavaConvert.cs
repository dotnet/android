using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;

using Android.Runtime;
using Microsoft.Android.Runtime;

namespace Java.Interop {

	static class JavaConvert {
		const DynamicallyAccessedMemberTypes Constructors = DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors;
		const JniObjectReferenceOptions DisposeSource = JniObjectReferenceOptions.CopyAndDispose & ~JniObjectReferenceOptions.Copy;

		static Dictionary<Type, Func<IntPtr, JniHandleOwnership, object?>> JniHandleConverters = new Dictionary<Type, Func<IntPtr, JniHandleOwnership, object?>>() {
			// SAFETY: converters receive a live handle together with its owned transfer.
			{ typeof (bool), (handle, transfer) => unsafe (FromBoxedPrimitive<bool> (handle, transfer)) },
			{ typeof (byte), (handle, transfer) => unsafe (FromBoxedPrimitive<byte> (handle, transfer)) },
			{ typeof (sbyte), (handle, transfer) => unsafe (FromBoxedPrimitive<sbyte> (handle, transfer)) },
			{ typeof (char), (handle, transfer) => unsafe (FromBoxedPrimitive<char> (handle, transfer)) },
			{ typeof (short), (handle, transfer) => unsafe (FromBoxedPrimitive<short> (handle, transfer)) },
			{ typeof (int), (handle, transfer) => unsafe (FromBoxedPrimitive<int> (handle, transfer)) },
			{ typeof (long), (handle, transfer) => unsafe (FromBoxedPrimitive<long> (handle, transfer)) },
			{ typeof (float), (handle, transfer) => unsafe (FromBoxedPrimitive<float> (handle, transfer)) },
			{ typeof (double), (handle, transfer) => unsafe (FromBoxedPrimitive<double> (handle, transfer)) },
			// Nullable<T> converters map a null reference to null.
			{ typeof (bool?), (handle, transfer) => unsafe (FromNullableBoxedPrimitive<bool> (handle, transfer)) },
			{ typeof (byte?), (handle, transfer) => unsafe (FromNullableBoxedPrimitive<byte> (handle, transfer)) },
			{ typeof (sbyte?), (handle, transfer) => unsafe (FromNullableBoxedPrimitive<sbyte> (handle, transfer)) },
			{ typeof (char?), (handle, transfer) => unsafe (FromNullableBoxedPrimitive<char> (handle, transfer)) },
			{ typeof (short?), (handle, transfer) => unsafe (FromNullableBoxedPrimitive<short> (handle, transfer)) },
			{ typeof (int?), (handle, transfer) => unsafe (FromNullableBoxedPrimitive<int> (handle, transfer)) },
			{ typeof (long?), (handle, transfer) => unsafe (FromNullableBoxedPrimitive<long> (handle, transfer)) },
			{ typeof (float?), (handle, transfer) => unsafe (FromNullableBoxedPrimitive<float> (handle, transfer)) },
			{ typeof (double?), (handle, transfer) => unsafe (FromNullableBoxedPrimitive<double> (handle, transfer)) },
			{ typeof (string), (handle, transfer) => unsafe (FromJavaString (handle, transfer)) },
		};

		/// <safety>
		/// <paramref name="handle"/> must be a live JNI object reference usable on the current thread.
		/// Own the indicated <paramref name="transfer"/>; it is consumed, even if conversion throws.
		/// </safety>
		static unsafe string? FromJavaString (IntPtr handle, JniHandleOwnership transfer)
			// SAFETY: the caller's contract covers handle and transfer.
			=> unsafe (ReadJavaString (handle, transfer, IsJavaString (handle)));

		/// <safety>
		/// <paramref name="handle"/> must be a live JNI object reference usable on the current thread, and a
		/// java.lang.String when <paramref name="isString"/> is set. Own the indicated <paramref name="transfer"/>;
		/// it is consumed, even if conversion throws.
		/// </safety>
		static unsafe string? ReadJavaString (IntPtr handle, JniHandleOwnership transfer, bool isString)
		{
			try {
				// SAFETY: the caller keeps handle live until the finally below and only sets isString for a String.
				unsafe {
					if (isString)
						return JniEnvironment.Strings.ToString (new JniObjectReference (handle));
					// Any other object (e.g. a CharSequence stored in a JavaList<string>) converts through
					// toString (), as the Java.Lang.String peer this replaces did.
					return JNIEnv.GetCharSequence (handle, JniHandleOwnership.DoNotTransfer);
				}
			} finally {
				// SAFETY: the caller's transfer contract covers handle, which nothing above consumed.
				unsafe {
					JNIEnv.DeleteRef (handle, transfer);
				}
			}
		}

		/// <safety>
		/// <paramref name="handle"/> must be a live JNI object reference usable on the current thread.
		/// </safety>
		static unsafe bool IsJavaString (IntPtr handle)
			// SAFETY: the caller keeps handle live; Class.String is a retained global class reference.
			=> unsafe (JNIEnv.IsInstanceOf (handle, Java.Lang.Class.String));

		/// <safety>
		/// <paramref name="handle"/> must be a live JNI object reference usable on the current thread.
		/// Own the indicated <paramref name="transfer"/>; it is consumed.
		/// </safety>
		static unsafe object? FromBoxedPrimitive<T> (IntPtr handle, JniHandleOwnership transfer)
		{
			// SAFETY: the caller's contract covers handle and transfer; a failed read leaves both to the fallback.
			if (unsafe (TryFromBoxedPrimitive (handle, transfer, out T? value)))
				return value;

			// Not the matching Java type (e.g. java.lang.Integer read as bool): convert through the peer's IConvertible.
			return Convert.ChangeType (Java.Lang.Object.GetObject (handle, transfer), typeof (T), CultureInfo.InvariantCulture);
		}

		/// <safety>
		/// <paramref name="handle"/> must be null or a live JNI object reference usable on the current thread.
		/// Own the indicated <paramref name="transfer"/>; it is consumed.
		/// </safety>
		static unsafe object? FromNullableBoxedPrimitive<T> (IntPtr handle, JniHandleOwnership transfer)
			where T : struct
		{
			if (handle == IntPtr.Zero)
				return null;
			// SAFETY: the caller's contract covers the nonnull handle and its transfer.
			return unsafe (FromBoxedPrimitive<T> (handle, transfer));
		}

		/// <summary>
		/// Reads <paramref name="handle"/> without creating a peer when it is the <c>java.lang</c> box of the
		/// primitive <paramref name="type"/> (<c>java.lang.Float</c> for <see cref="float"/>, ...). Otherwise,
		/// returns its peer, so that the caller's <see cref="Convert.ChangeType(object, Type, IFormatProvider)"/>
		/// keeps .NET rounding and overflow checks for cross-type conversions. <see cref="byte"/> always returns
		/// the peer: <c>java.lang.Byte</c> is signed, and its <see cref="IConvertible.ToByte"/> rejects negative values.
		/// </summary>
		/// <safety>
		/// <paramref name="handle"/> must be a live JNI object reference usable on the current thread.
		/// Own the indicated <paramref name="transfer"/>; it is consumed.
		/// </safety>
		internal static unsafe object? FromExactBoxedPrimitiveOrPeer (IntPtr handle, JniHandleOwnership transfer, Type type)
		{
			unsafe {
				// SAFETY: the caller's contract covers handle and transfer.
				if (type == typeof (bool))   return FromExactBoxedPrimitiveOrPeer<bool> (handle, transfer);
				if (type == typeof (sbyte))  return FromExactBoxedPrimitiveOrPeer<sbyte> (handle, transfer);
				if (type == typeof (char))   return FromExactBoxedPrimitiveOrPeer<char> (handle, transfer);
				if (type == typeof (short))  return FromExactBoxedPrimitiveOrPeer<short> (handle, transfer);
				if (type == typeof (int))    return FromExactBoxedPrimitiveOrPeer<int> (handle, transfer);
				if (type == typeof (long))   return FromExactBoxedPrimitiveOrPeer<long> (handle, transfer);
				if (type == typeof (float))  return FromExactBoxedPrimitiveOrPeer<float> (handle, transfer);
				if (type == typeof (double)) return FromExactBoxedPrimitiveOrPeer<double> (handle, transfer);
			}
			return Java.Lang.Object.GetObject (handle, transfer);
		}

		/// <safety>
		/// Same contract as <see cref="FromExactBoxedPrimitiveOrPeer(IntPtr, JniHandleOwnership, Type)"/>.
		/// </safety>
		static unsafe object? FromExactBoxedPrimitiveOrPeer<T> (IntPtr handle, JniHandleOwnership transfer)
		{
			// SAFETY: the caller's contract covers handle and transfer; a failed read leaves both to GetObject ().
			if (unsafe (TryFromBoxedPrimitive (handle, transfer, out T? value, exactBox: true)))
				return value;
			return Java.Lang.Object.GetObject (handle, transfer);
		}

		/// <safety>
		/// <paramref name="handle"/> must be a live JNI object reference usable on the current thread. Own the indicated
		/// <paramref name="transfer"/>; it is consumed when this returns <see langword="true"/> or throws, and kept otherwise.
		/// With <paramref name="exactBox"/>, numeric types are read only from their own <c>java.lang</c> box.
		/// </safety>
		internal static unsafe bool TryFromBoxedPrimitive<T> (IntPtr handle, JniHandleOwnership transfer, [MaybeNullWhen (false)] out T value, bool exactBox = false)
		{
			bool read;
			try {
				// SAFETY: the caller keeps handle live; the read only borrows it.
				read = exactBox
					? unsafe (JniBoxedValue.TryGetExactValue (new JniObjectReference (handle), out value))
					: unsafe (JniBoxedValue.TryGetValue (new JniObjectReference (handle), out value));
			} catch {
				// SAFETY: the caller's transfer contract covers handle.
				unsafe {
					JNIEnv.DeleteRef (handle, transfer);
				}
				throw;
			}
			if (read) {
				// SAFETY: the caller's transfer contract covers handle.
				unsafe {
					JNIEnv.DeleteRef (handle, transfer);
				}
			}
			return read;
		}

		static Func<IntPtr, JniHandleOwnership, object?>? GetJniHandleConverter (Type? target)
		{
			if (target == null)
				return null;

			if (JniHandleConverters.TryGetValue (target, out var converter))
				return converter;

			if (target.IsArray)
				return GetArrayConverter (target.GetElementType ());

			if (target.IsGenericType && !target.IsGenericTypeDefinition) {
				var collectionConverter = GetGenericCollectionConverter (target);
				if (collectionConverter != null)
					return collectionConverter;
			}

			if (typeof (IDictionary).IsAssignableFrom (target))
				// SAFETY: conversion supplies h's live Map reference and t's owned transfer.
				return (h, t) => unsafe(JavaDictionary.FromJniHandle (h, t));
			if (typeof (IList).IsAssignableFrom (target))
				// SAFETY: conversion supplies h's live List reference and t's owned transfer.
				return (h, t) => unsafe(JavaList.FromJniHandle (h, t));
			if (typeof (ICollection).IsAssignableFrom (target))
				// SAFETY: conversion supplies h's live Collection reference and t's owned transfer.
				return (h, t) => unsafe(JavaCollection.FromJniHandle (h, t));

			return null;
		}

		// Capturing lambdas live in helpers; captured locals would make GetJniHandleConverter allocate a closure on every call.
		static Func<IntPtr, JniHandleOwnership, object?> GetArrayConverter (Type? elementType)
			// SAFETY: conversion supplies h's live array reference and t's owned transfer.
			=> (h, t) => unsafe (JNIEnv.GetArray (h, t, elementType));

		static Func<IntPtr, JniHandleOwnership, object?>? GetGenericCollectionConverter (Type target)
		{
			// Normal CoreCLR builds close the wrapper types by reflection, so they don't keep the statically generated
			// converter universe. PublishAot=true builds, including Debug CoreCLR ones, use the AOT-safe path. See #12793.
			// ILC treats IsDynamicCodeSupported as a guard only when it is tested on its own: combined with && or ||,
			// NativeAOT apps get IL3050 for TryMakeGenericCollectionTypeFactory ().
			// The NativeAOT build in JavaPeerActivationTests.JavaConvertActivatesGenericCollectionWrappersWithoutWarnings
			// checks for this warning (https://github.com/dotnet/android/pull/13657).
			if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported) {
				if (!RuntimeFeature.UseTypeMapAttributesForJavaDictionaryValueTypeLookups)
					return TryMakeGenericCollectionTypeFactory (target);
			}
			return SafeJavaCollectionFactory.TryGetFromJniHandleConverter (target, out var converter) ? converter : null;
		}

		[UnconditionalSuppressMessage ("ReflectionAnalysis", "IL2055:RequiresUnreferencedCode",
			Justification = "MakeGenericType () cannot prove that the runtime element types satisfy the DynamicallyAccessedMembers(Constructors) requirement " +
				"on the wrapper's element parameters. The wrapper only consumes it when TrimmableTypeMap.CreateInstance () activates a closed generic Java peer " +
				"element by reflection, and the generated proxy for its open generic definition keeps that constructor with [DynamicDependency]; " +
				"other elements are activated by their generated JavaPeerProxy.")]
		[RequiresDynamicCode ("This API uses reflection to create generic types at runtime, which is not supported in AOT scenarios.")]
		static Func<IntPtr, JniHandleOwnership, object?>? TryMakeGenericCollectionTypeFactory (Type target)
		{
			var genericDefinition = target.GetGenericTypeDefinition ();
			if (genericDefinition == typeof (IDictionary<,>) || genericDefinition == typeof (JavaDictionary<,>)) {
				Type t = genericDefinition == typeof (JavaDictionary<,>)
					? target
					: typeof (JavaDictionary<,>).MakeGenericType (target.GetGenericArguments ());
				return GetJniHandleConverterForType (t, typeof (JavaDictionary<,>).GetMethod (
					nameof (JavaDictionary<object, object>.FromJniHandle),
					BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly,
					[typeof (IntPtr), typeof (JniHandleOwnership)]));
			}
			if (genericDefinition == typeof (IList<>) || genericDefinition == typeof (JavaList<>)) {
				Type t = genericDefinition == typeof (JavaList<>)
					? target
					: typeof (JavaList<>).MakeGenericType (target.GetGenericArguments ());
				return GetJniHandleConverterForType (t, typeof (JavaList<>).GetMethod (
					nameof (JavaList<object>.FromJniHandle),
					BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly,
					[typeof (IntPtr), typeof (JniHandleOwnership)]));
			}
			if (genericDefinition == typeof (ICollection<>) || genericDefinition == typeof (JavaCollection<>)) {
				Type t = genericDefinition == typeof (JavaCollection<>)
					? target
					: typeof (JavaCollection<>).MakeGenericType (target.GetGenericArguments ());
				return GetJniHandleConverterForType (t, typeof (JavaCollection<>).GetMethod (
					nameof (JavaCollection<object>.FromJniHandle),
					BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly,
					[typeof (IntPtr), typeof (JniHandleOwnership)]));
			}

			return null;
		}

		static Func<IntPtr, JniHandleOwnership, object> GetJniHandleConverterForType (Type t, MethodInfo? definitionMethod)
		{
			if (definitionMethod is null)
				throw new MissingMethodException (t.FullName, nameof (JavaList.FromJniHandle));

			// The open definition roots the method; mapping it does not require preserving all public methods.
			var m = (MethodInfo) t.GetMemberWithSameMetadataDefinitionAs (definitionMethod);
			return (Func<IntPtr, JniHandleOwnership, object>) Delegate.CreateDelegate (
					typeof (Func<IntPtr, JniHandleOwnership, object>), m);
		}

		internal readonly struct ArrayElementConverter
		{
			readonly Type? elementType;
			readonly Func<IntPtr, JniHandleOwnership, object?>? converter;
			readonly bool useRuntimeTypeMapping;

			public ArrayElementConverter (Array array)
			{
				elementType = array.GetType ().GetElementType ();
				converter = elementType != null ? GetJniHandleConverter (elementType) : null;
				useRuntimeTypeMapping = elementType is null || elementType == typeof (object);
			}

			/// <safety>
			/// <paramref name="handle"/> must be null or a live object reference compatible with this converter's
			/// element type, usable on this thread until conversion returns or throws. Own the requested transfer;
			/// conversion may consume it before a later failure, so do not race release or reuse consumed aliases.
			/// </safety>
			public unsafe object? FromJniHandle (IntPtr handle, JniHandleOwnership transfer)
			{
				unsafe {
					// SAFETY: the caller supplies the element reference and transfer; cached-peer lookup
					// does not validate raw addresses, and each branch retains its existing ownership/failure path.
					if (handle == IntPtr.Zero)
						return null;

					if (useRuntimeTypeMapping)
						return FromJniHandleWithRuntimeTypeMapping (handle, transfer);

					if (elementType != null) {
						var peeked = Java.Lang.Object.PeekObject (handle, elementType);
						if (peeked != null) {
							JNIEnv.DeleteRef (handle, transfer);
							return peeked;
						}
					}

					if (converter != null)
						return converter (handle, transfer);

					if (elementType != null && elementType.IsArray)
						return JNIEnv.GetArray (handle, transfer, elementType.GetElementType ());

					if (elementType != null && typeof (IJavaPeerable).IsAssignableFrom (elementType)) {
						return FromJniHandleWithTrimmableTypeMapping (handle, transfer, elementType);
					}

					var value = FromJniHandleWithRuntimeTypeMapping (handle, transfer);
					if (value == null || elementType == null || elementType.IsAssignableFrom (value.GetType ()))
						return value;
					return Convert.ChangeType (value, elementType, CultureInfo.InvariantCulture);
				}
			}
		}

		/// <safety>
		/// Retain the supplied live, current-thread JNI object reference until type lookup/conversion finishes,
		/// including failure; transfer must match owned reference kind and exclude concurrent release or reuse.
		/// </safety>
		static unsafe object? FromJniHandleWithRuntimeTypeMapping (IntPtr handle, JniHandleOwnership transfer)
		{
			// SAFETY: the caller's contract above covers type lookup and conversion of handle.
			var converter = GetJniHandleConverter (unsafe (GetTypeMapping (handle)));
			if (converter != null)
				return converter (handle, transfer);
			return unsafe (FromJniHandle (handle, transfer));
		}

		/// <safety>
		/// Supply a live current-thread JNI object reference compatible with elementType and own the indicated
		/// transfer. This path may consume the reference on success or failure; do not access released aliases.
		/// </safety>
		static unsafe object? FromJniHandleWithTrimmableTypeMapping (IntPtr handle, JniHandleOwnership transfer, Type elementType)
		{
			bool consumed = false;
			try {
				// Closed generic element types are activated through the constructor that the generated proxy
				// for their open generic definition preserves, so elementType needs no DAM annotation here.
				var peer = TrimmableTypeMap.Instance.CreateInstance (handle, elementType);
				if (peer != null) {
					consumed = true;
					unsafe {
						// SAFETY: the caller's transfer contract covers handle; consumed prevents a second release.
						JNIEnv.DeleteRef (handle, transfer);
					}
					return peer;
				}

				throw new NotSupportedException (
					FormattableString.Invariant ($"Cannot convert Java collection element to array element type '{elementType}' using the trimmable type map."));
			} finally {
				if (!consumed) {
					unsafe {
						// SAFETY: the caller's transfer contract covers handle, which was not consumed above.
						JNIEnv.DeleteRef (handle, transfer);
					}
				}
			}
		}

		/// <safety>
		/// A nonzero handle must be a live current-thread JNI object reference compatible with the requested
		/// conversion to T. Retain it until conversion returns or throws and own the indicated transfer.
		/// Conversion may consume the handle before a later failure; exclude release/use through aliases.
		/// </safety>
		public static unsafe T? FromJniHandle<
				[DynamicallyAccessedMembers (Constructors)]
				T
		>(IntPtr handle, JniHandleOwnership transfer)
		{
			bool set;
			// SAFETY: the caller's contract above applies unchanged to the inner conversion.
			return unsafe (FromJniHandle<T>(handle, transfer, out set));
		}

		/// <safety>
		/// A nonzero handle must be a live current-thread JNI object reference compatible with the requested
		/// conversion to T. Retain it until conversion returns or throws and own the indicated transfer.
		/// Conversion may consume the handle before a later failure; exclude release/use through aliases.
		/// </safety>
		public static unsafe T? FromJniHandle<
				[DynamicallyAccessedMembers (Constructors)]
				T
		>(IntPtr handle, JniHandleOwnership transfer, out bool set)
		{
			if (handle == IntPtr.Zero) {
				set = false;
				return default (T);
			}

			// A java.lang box gives the same primitive whether or not it has an interned peer, so read it
			// directly: no peer lookup, peer, global reference, or managed box. Nullable<T> of a primitive
			// is read the same way; other value types fall through.
			// SAFETY: the caller's contract covers handle and transfer; a failed read leaves both to the paths below.
			if (typeof (T).IsValueType && unsafe (TryFromBoxedPrimitive (handle, transfer, out T? primitive))) {
				set = true;
				return primitive;
			}

			// A java.lang.String reads to the same string whether or not it has an interned peer, so skip the peer
			// lookup. Other objects in a string collection still go through it: a cached JavaObject peer converts its
			// managed instance rather than calling toString ().
			// SAFETY: the caller's contract covers handle and transfer; the read consumes the transfer.
			if (typeof (T) == typeof (string) && unsafe (IsJavaString (handle))) {
				set = true;
				return (T?) (object?) unsafe (ReadJavaString (handle, transfer, isString: true));
			}

			var interned = (IJavaObject?) Java.Lang.Object.PeekObject (handle);
			// SAFETY: the caller's contract keeps handle live for the shared-box comparison.
			if (interned != null && !(typeof (T) == typeof (object) && unsafe (IsSharedJavaLangBox (interned, handle)))) {
				T? r = FromJavaObject<T>(interned, out set);
				if (set) {
					unsafe {
						// SAFETY: the caller's transfer contract covers handle; the cached peer replaces it.
						JNIEnv.DeleteRef (handle, transfer);
					}
					return r;
				}
			}

			set = true;

			if (typeof (IJavaObject).IsAssignableFrom (typeof (T)))
				return (T?) Java.Lang.Object._GetObject<T> (handle, transfer);

			// SAFETY: the caller's contract above keeps handle live for the type lookup.
			var converter = GetJniHandleConverter (typeof (T)) ??
				GetJniHandleConverter (unsafe (GetTypeMapping (handle)));
			if (converter != null)
				return (T?) converter (handle, transfer);

			var v = Java.Lang.Object.GetObject (handle, transfer);
			if (v is T)
				return (T) v;

			// hail mary pass; perhaps there's a MCW which participates in normal
			// .NET type conversion?
			return (T?) Convert.ChangeType (v, typeof (T), CultureInfo.InvariantCulture);
		}

		internal static object? FromObjectReference (
			ref JniObjectReference reference,
			JniObjectReferenceOptions options,
			[DynamicallyAccessedMembers (Constructors)]
			Type? targetType = null)
		{
			// Conversion borrows the handle, and this method alone releases it, so the caller's reference is
			// cleared exactly when it is released, even if conversion throws after reading it.
			bool dispose = (options & DisposeSource) == DisposeSource &&
				reference.Type is JniObjectReferenceType.Local or JniObjectReferenceType.Global;
			try {
				unsafe {
					// SAFETY: the value manager supplies this live typed reference, which stays valid until the finally below.
					return FromJniHandle (reference.Handle, JniHandleOwnership.DoNotTransfer, targetType);
				}
			} finally {
				if (dispose) {
					JniObjectReference.Dispose (ref reference);
				}
			}
		}

		/// <safety>
		/// A nonzero handle must be a live JNI object reference from this VM usable on this thread and
		/// compatible with targetType's conversion. Own the requested transfer, keep the reference until
		/// conversion returns or throws, and do not race release or reuse aliases after ownership is consumed.
		/// </safety>
		public static unsafe object? FromJniHandle (
				IntPtr handle,
				JniHandleOwnership transfer,
				[DynamicallyAccessedMembers (Constructors)]
				Type? targetType = null)
		{
			if (handle == IntPtr.Zero) {
				return null;
			}

			var interned = (IJavaObject?) Java.Lang.Object.PeekObject (handle);
			// SAFETY: the caller's contract keeps handle live for the shared-box comparison.
			if (interned != null && !(targetType == null && unsafe (IsSharedJavaLangBox (interned, handle)))) {
				var unwrapped = FromJavaObject (interned, targetType);
				if (unwrapped != null) {
					unsafe {
						// SAFETY: the caller's transfer contract covers handle; the cached peer replaces it.
						JNIEnv.DeleteRef (handle, transfer);
					}
					return unwrapped;
				}
			}

			if (targetType != null && typeof (IJavaObject).IsAssignableFrom (targetType))
				return Java.Lang.Object.GetObject (handle, transfer, targetType);

			// SAFETY: the caller's contract above keeps handle live for the type lookup.
			var converter = targetType != null
				? (GetJniHandleConverter (targetType) ?? GetJniHandleConverter (unsafe (GetTypeMapping (handle))))
				: GetJniHandleConverter (unsafe (GetTypeMapping (handle)));
			if (converter != null)
				return converter (handle, transfer);

			var v = Java.Lang.Object.GetObject (handle, transfer);
			if (v != null && (targetType == null || targetType.IsAssignableFrom (v.GetType ())))
				return v;

			// hail mary pass; perhaps there's a MCW which participates in normal
			// .NET type conversion?
			return Convert.ChangeType (v, targetType!, CultureInfo.InvariantCulture);
		}

		/// <safety>
		/// <paramref name="handle"/> must be a live JNI object reference usable on the current thread, borrowed for the call.
		/// </safety>
		// valueOf () shares boxes, so a peer surfaced elsewhere for a shared box must not change what a round-tripped
		// value reads back as in untyped reads. A distinct box, such as one created with new Java.Lang.Integer (),
		// keeps its peer identity.
		static unsafe bool IsSharedJavaLangBox (IJavaObject value, IntPtr handle) => value switch {
			// SAFETY: the caller's contract covers handle for each comparison.
			Java.Lang.Boolean b => unsafe (IsSharedBox (b.BooleanValue (), handle)),
			Java.Lang.Byte b => unsafe (IsSharedBox (b.ByteValue (), handle)),
			Java.Lang.Character c => unsafe (IsSharedBox (c.CharValue (), handle)),
			Java.Lang.Short s => unsafe (IsSharedBox (s.ShortValue (), handle)),
			Java.Lang.Integer i => unsafe (IsSharedBox (i.IntValue (), handle)),
			Java.Lang.Long l => unsafe (IsSharedBox (l.LongValue (), handle)),
			_ => false,
		};

		/// <safety>
		/// <paramref name="handle"/> must be a live JNI object reference usable on the current thread, borrowed for the call.
		/// </safety>
		static unsafe bool IsSharedBox<T> (T value, IntPtr handle)
		{
			if (!JniBoxedValue.TryCreateLocalReference (value, out var shared))
				return false;
			try {
				// SAFETY: the caller keeps handle live; the comparison only borrows it.
				return JniEnvironment.Types.IsSameObject (shared, unsafe (new JniObjectReference (handle)));
			} finally {
				JniObjectReference.Dispose (ref shared);
			}
		}

		static Dictionary<string, Type> TypeMappings = new Dictionary<string, Type> (9, StringComparer.Ordinal) {
			{ "java/lang/Boolean",    typeof (bool) },
			{ "java/lang/Byte",       typeof (byte) },
			{ "java/lang/Character",  typeof (char) },
			{ "java/lang/Short",      typeof (short) },
			{ "java/lang/Integer",    typeof (int) },
			{ "java/lang/Long",       typeof (long) },
			{ "java/lang/Float",      typeof (float) },
			{ "java/lang/Double",     typeof (double) },
			{ "java/lang/String",     typeof (string) },
		};

		static JniType? stringType;

		/// <safety>
		/// Supply a live JNI object reference from this VM usable on this thread through the type checks,
		/// including exception unwinding. The reference is only borrowed.
		/// </safety>
		static unsafe Type? GetTypeMapping (IntPtr handle)
		{
			// Instance checks against cached classes avoid reading the class name into a new string.
			// java.lang.String and the java.lang boxes are final, so they match the exact classes in TypeMappings.
			var reference = new JniObjectReference (handle);
			if (JniType.GetCachedJniType (ref stringType, "java/lang/String").IsInstanceOfType (reference))
				return typeof (string);
			// SAFETY: the caller keeps reference live; the check only borrows it.
			var primitive = unsafe (JniBoxedValue.GetPrimitiveType (reference));
			if (primitive != null)
				return primitive;
			if (JniEnvironment.Types.IsInstanceOf (reference, new JniObjectReference (JavaDictionary.map_class)))
				return typeof (JavaDictionary);
			if (JniEnvironment.Types.IsInstanceOf (reference, JavaList.list_members.JniPeerType.PeerReference))
				return typeof (JavaList);
			if (JniEnvironment.Types.IsInstanceOf (reference, new JniObjectReference (JavaCollection.collection_class)))
				return typeof (JavaCollection);
			return null;
		}

		internal static string? GetJniClassForType (Type type)
		{
			foreach (var e in TypeMappings) {
				if (e.Value == type)
					return e.Key;
			}
			return null;
		}

		public static T? FromJavaObject<
				[DynamicallyAccessedMembers (Constructors)]
				T
		>(IJavaObject? value)
		{
			bool set;
			return FromJavaObject<T>(value, out set);
		}

		public static T? FromJavaObject<
				[DynamicallyAccessedMembers (Constructors)]
				T
		>(IJavaObject? value, out bool set)
		{
			if (value == null) {
				set = false;
				return default (T);
			}
			if (typeof (IJavaObject).IsAssignableFrom (typeof (T))) {
				set = true;
				return value._JavaCast<T>();
			}
			if (value is Android.Runtime.JavaObject o) {
				set = true;
				if (o.Instance is T)
					return (T) o.Instance;
				return (T) Convert.ChangeType (o.Instance, typeof (T), CultureInfo.InvariantCulture);
			}
			if (value is T) {
				set = true;
				return (T) value;
			}
			IntPtr lrefValue  = JNIEnv.ToLocalJniHandle (value);
			if (lrefValue == IntPtr.Zero) {
				set = false;
				return default (T);
			}
			set = true;
			var converter = GetJniHandleConverter (typeof (T));
			if (converter != null)
				return (T?) converter (lrefValue, JniHandleOwnership.TransferLocalRef);
			unsafe {
				// SAFETY: lrefValue is the owned local from ToLocalJniHandle; this is its existing normal-path release.
				JNIEnv.DeleteLocalRef (lrefValue);
			}
			return (T) Convert.ChangeType (value, typeof (T), CultureInfo.InvariantCulture);
		}

		public static object? FromJavaObject (
				IJavaObject value,
				[DynamicallyAccessedMembers (Constructors)]
				Type? targetType = null)
		{
			if (value == null)
				return null;

			if (targetType != null && typeof (IJavaObject).IsAssignableFrom (targetType)) {
				return JavaObjectExtensions.JavaCast (value, targetType);
			}

			if (value is Android.Runtime.JavaObject o) {
				if (targetType == null)
					return o.Instance;
				return Convert.ChangeType (o.Instance, targetType, CultureInfo.InvariantCulture);
			}

			if (targetType == null || targetType.IsAssignableFrom (value.GetType ()))
				return value;

			IntPtr lrefValue  = JNIEnv.ToLocalJniHandle (value);
			if (lrefValue == IntPtr.Zero) {
				return null;
			}
			var converter = GetJniHandleConverter (targetType);
			if (converter != null)
				return converter (lrefValue, JniHandleOwnership.TransferLocalRef);
			unsafe {
				// SAFETY: lrefValue is the owned local from ToLocalJniHandle; this is its existing normal-path release.
				JNIEnv.DeleteLocalRef (lrefValue);
			}
			return Convert.ChangeType (value, targetType, CultureInfo.InvariantCulture);
		}

		[System.Diagnostics.CodeAnalysis.SuppressMessage ("Interoperability", "CA1422:Validate platform compatibility", Justification = "Suggested replacement uses instance sharing")]
		static Dictionary<Type, Func<object, IJavaObject>> JavaObjectConverters = new Dictionary<Type, Func<object, IJavaObject>>() {
			{ typeof (bool),   value => new Java.Lang.Boolean ((bool) value) },
			{ typeof (byte),   value => new Java.Lang.Byte ((sbyte) (byte) value) },
			{ typeof (sbyte),  value => new Java.Lang.Byte ((sbyte) value) },
			{ typeof (char),   value => new Java.Lang.Character ((char) value) },
			{ typeof (short),  value => new Java.Lang.Short ((short) value) },
			{ typeof (int),    value => new Java.Lang.Integer ((int) value) },
			{ typeof (long),   value => new Java.Lang.Long ((long) value) },
			{ typeof (float),  value => new Java.Lang.Float ((float) value) },
			{ typeof (double), value => new Java.Lang.Double ((double) value) },
			{ typeof (string), value => new Java.Lang.String (value.ToString ()!) },
		};

		static Func<object, IJavaObject>? GetJavaObjectConverter (Type source)
		{
			if (JavaObjectConverters.TryGetValue (source, out var converter))
				return converter;
			return null;
		}

		public static IJavaObject? ToJavaObject<T>([AllowNull]T value)
		{
			if (value is IJavaObject)
				return (IJavaObject) value;
			if (value == null)
				return null;
			var converter = GetJavaObjectConverter (typeof (T));
			if (converter != null)
				return converter (value);
			return new Android.Runtime.JavaObject (value);
		}

		static Dictionary<Type, Func<object, IntPtr>> LocalJniHandleConverters = new Dictionary<Type, Func<object, IntPtr>> {
			{ typeof (bool),   value => ToLocalJniHandle ((bool) value) },
			{ typeof (byte),   value => ToLocalJniHandle ((byte) value) },
			{ typeof (sbyte),  value => ToLocalJniHandle ((sbyte) value) },
			{ typeof (char),   value => ToLocalJniHandle ((char) value) },
			{ typeof (short),  value => ToLocalJniHandle ((short) value) },
			{ typeof (int),    value => ToLocalJniHandle ((int) value) },
			{ typeof (long),   value => ToLocalJniHandle ((long) value) },
			{ typeof (float),  value => ToLocalJniHandle ((float) value) },
			{ typeof (double), value => ToLocalJniHandle ((double) value) },
			{ typeof (string), value => JNIEnv.NewString ((string) value) },
			{ typeof (Array), value => {
				return JNIEnv.NewArray ((Array) value);
			} },
			{ typeof (Android.Runtime.JavaObject), value => {
				return value == null ? IntPtr.Zero : JNIEnv.ToLocalJniHandle (new Android.Runtime.JavaObject (value));
			} },
		};

		static Func<object, IntPtr> GetLocalJniHandleConverter (object value)
		{
			Type sourceType = value.GetType ();
			Type? underlyingType = Nullable.GetUnderlyingType (sourceType);
			if (underlyingType != null)
				sourceType = underlyingType;

			Func<object, IntPtr>? converter;
			if (LocalJniHandleConverters.TryGetValue (sourceType, out converter))
				return converter;
			if (value != null && LocalJniHandleConverters.TryGetValue (value.GetType (), out converter))
				return converter;
			if (sourceType.IsArray)
				return LocalJniHandleConverters [typeof (Array)];
			return LocalJniHandleConverters [typeof (Android.Runtime.JavaObject)];
		}

		internal static IntPtr ToLocalJniHandle (object? value)
		{
			if (value == null) {
				return IntPtr.Zero;
			}
			if (value is IJavaObject v) {
				return JNIEnv.ToLocalJniHandle (v);
			}
			Func<object, IntPtr> converter = GetLocalJniHandleConverter (value);
			return converter (value);
		}

		// Primitives and their Nullable<T> become Java boxes without a managed box, peer, or converter
		// lookup; other values take the object path.
		internal static IntPtr ToLocalJniHandle<T> (T value)
		{
			if (JniBoxedValue.TryCreateLocalReference (value, out var reference))
				return reference.Handle;
			return ToLocalJniHandle ((object?) value);
		}

		// Converts values that map to a well-known Java peer (IJavaObject instances, boxed
		// primitives/strings, and arrays) to a local JNI handle. Unlike ToLocalJniHandle, this
		// does NOT fall back to wrapping unknown objects in Android.Runtime.JavaObject; instead it
		// returns false so callers (e.g. the trimmable typemap value manager) can provide their own
		// proxy for arbitrary .NET objects.
		internal static bool TryConvertKnownValueToLocalJniHandle (object? value, out IntPtr handle)
		{
			if (value == null) {
				handle = IntPtr.Zero;
				return true;
			}
			if (value is IJavaObject v) {
				handle = JNIEnv.ToLocalJniHandle (v);
				return true;
			}

			Type sourceType = value.GetType ();
			Func<object, IntPtr>? converter;
			if (LocalJniHandleConverters.TryGetValue (sourceType, out converter)) {
				handle = converter (value);
				return true;
			}
			if (sourceType.IsArray) {
				handle = LocalJniHandleConverters [typeof (Array)] (value);
				return true;
			}

			handle = IntPtr.Zero;
			return false;
		}
	}
}
