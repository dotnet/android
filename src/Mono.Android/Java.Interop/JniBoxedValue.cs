using System.Diagnostics.CodeAnalysis;

namespace Java.Interop {

	/// <summary>Reads Java boxed primitives through JNI, without creating managed peers.</summary>
	static class JniBoxedValue {
		static JniType? booleanType;
		static JniType? characterType;
		static JniType? numberType;
		static JniType? byteType;
		static JniType? shortType;
		static JniType? integerType;
		static JniType? longType;
		static JniType? floatType;
		static JniType? doubleType;
		static JniMethodInfo? booleanValue;
		static JniMethodInfo? charValue;
		static JniMethodInfo? byteValue;
		static JniMethodInfo? shortValue;
		static JniMethodInfo? intValue;
		static JniMethodInfo? longValue;
		static JniMethodInfo? floatValue;
		static JniMethodInfo? doubleValue;

		/// <summary>
		/// Reads <paramref name="reference"/> as the primitive <typeparamref name="T"/>: <see cref="bool"/> from a
		/// <c>java.lang.Boolean</c>, <see cref="char"/> from a <c>java.lang.Character</c>, and numeric types from
		/// any <c>java.lang.Number</c>, narrowing as its <c>xxxValue()</c> methods do. <c>Nullable&lt;T&gt;</c> of
		/// these primitives reads the underlying value.
		/// </summary>
		/// <returns>
		/// <see langword="false"/> if <typeparamref name="T"/> is not one of these primitives, or if
		/// <paramref name="reference"/> is null or not of the matching Java type. Java exceptions are thrown.
		/// </returns>
		/// <safety>
		/// <paramref name="reference"/> must be a live JNI object reference usable on the current thread until this
		/// returns or throws. It is only borrowed; the caller keeps ownership.
		/// </safety>
		public static unsafe bool TryGetValue<T> (JniObjectReference reference, [MaybeNullWhen (false)] out T value)
		{
			// SAFETY: the caller's contract covers reference.
			return unsafe (TryGetValue (reference, exactBox: false, out value));
		}

		/// <summary>
		/// Like <see cref="TryGetValue{T}"/>, but numeric types are read only from their own box
		/// (<c>java.lang.Integer</c> for <see cref="int"/>, <c>java.lang.Byte</c> for <see cref="byte"/> and
		/// <see cref="sbyte"/>, ...) rather than from any <c>java.lang.Number</c>.
		/// </summary>
		/// <safety>
		/// Same contract as <see cref="TryGetValue{T}"/>.
		/// </safety>
		public static unsafe bool TryGetExactValue<T> (JniObjectReference reference, [MaybeNullWhen (false)] out T value)
		{
			// SAFETY: the caller's contract covers reference.
			return unsafe (TryGetValue (reference, exactBox: true, out value));
		}

		/// <safety>
		/// Same contract as <see cref="TryGetValue{T}"/>.
		/// </safety>
		static unsafe bool TryGetValue<T> (JniObjectReference reference, bool exactBox, [MaybeNullWhen (false)] out T value)
		{
			// The JIT keeps only the branch for T, where (T) (object) converts without boxing.
			if (typeof (T) == typeof (bool) && IsInstanceOf (reference, ref booleanType, "java/lang/Boolean")) {
				var method = booleanType.GetCachedInstanceMethod (ref booleanValue, "booleanValue", "()Z");
				// SAFETY: reference is a live java.lang.Boolean, and method is Boolean.booleanValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallBooleanMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (char) && IsInstanceOf (reference, ref characterType, "java/lang/Character")) {
				var method = characterType.GetCachedInstanceMethod (ref charValue, "charValue", "()C");
				// SAFETY: reference is a live java.lang.Character, and method is Character.charValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallCharMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (sbyte) && IsNumber (reference, exactBox, ref byteType, "java/lang/Byte")) {
				var method = NumberType.GetCachedInstanceMethod (ref byteValue, "byteValue", "()B");
				// SAFETY: reference is a live java.lang.Number, and method is Number.byteValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallByteMethod (reference, method));
				return true;
			}
			// Java has no unsigned byte, so byte reinterprets byteValue ().
			// SAFETY: the caller's contract covers reference for the nested read.
			if (typeof (T) == typeof (byte) && unsafe (TryGetValue (reference, exactBox, out sbyte signed))) {
				value = (T) (object) unchecked ((byte) signed);
				return true;
			}
			if (typeof (T) == typeof (short) && IsNumber (reference, exactBox, ref shortType, "java/lang/Short")) {
				var method = NumberType.GetCachedInstanceMethod (ref shortValue, "shortValue", "()S");
				// SAFETY: reference is a live java.lang.Number, and method is Number.shortValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallShortMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (int) && IsNumber (reference, exactBox, ref integerType, "java/lang/Integer")) {
				var method = NumberType.GetCachedInstanceMethod (ref intValue, "intValue", "()I");
				// SAFETY: reference is a live java.lang.Number, and method is Number.intValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallIntMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (long) && IsNumber (reference, exactBox, ref longType, "java/lang/Long")) {
				var method = NumberType.GetCachedInstanceMethod (ref longValue, "longValue", "()J");
				// SAFETY: reference is a live java.lang.Number, and method is Number.longValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallLongMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (float) && IsNumber (reference, exactBox, ref floatType, "java/lang/Float")) {
				var method = NumberType.GetCachedInstanceMethod (ref floatValue, "floatValue", "()F");
				// SAFETY: reference is a live java.lang.Number, and method is Number.floatValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallFloatMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (double) && IsNumber (reference, exactBox, ref doubleType, "java/lang/Double")) {
				var method = NumberType.GetCachedInstanceMethod (ref doubleValue, "doubleValue", "()D");
				// SAFETY: reference is a live java.lang.Number, and method is Number.doubleValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallDoubleMethod (reference, method));
				return true;
			}
			// SAFETY: the caller's contract covers reference for the nested reads.
			if (typeof (T) == typeof (bool?))
				return unsafe (TryGetNullableValue<bool, T> (reference, exactBox, out value));
			if (typeof (T) == typeof (char?))
				return unsafe (TryGetNullableValue<char, T> (reference, exactBox, out value));
			if (typeof (T) == typeof (sbyte?))
				return unsafe (TryGetNullableValue<sbyte, T> (reference, exactBox, out value));
			if (typeof (T) == typeof (byte?))
				return unsafe (TryGetNullableValue<byte, T> (reference, exactBox, out value));
			if (typeof (T) == typeof (short?))
				return unsafe (TryGetNullableValue<short, T> (reference, exactBox, out value));
			if (typeof (T) == typeof (int?))
				return unsafe (TryGetNullableValue<int, T> (reference, exactBox, out value));
			if (typeof (T) == typeof (long?))
				return unsafe (TryGetNullableValue<long, T> (reference, exactBox, out value));
			if (typeof (T) == typeof (float?))
				return unsafe (TryGetNullableValue<float, T> (reference, exactBox, out value));
			if (typeof (T) == typeof (double?))
				return unsafe (TryGetNullableValue<double, T> (reference, exactBox, out value));
			value = default;
			return false;
		}

		/// <safety>
		/// Same contract as <see cref="TryGetValue{T}"/>; <typeparamref name="T"/> must be <c>Nullable&lt;TValue&gt;</c>.
		/// </safety>
		static unsafe bool TryGetNullableValue<TValue, T> (JniObjectReference reference, bool exactBox, [MaybeNullWhen (false)] out T value)
			where TValue : struct
		{
			// SAFETY: the caller's contract covers reference for the nested read.
			if (unsafe (TryGetValue (reference, exactBox, out TValue primitive))) {
				// T is TValue?, so (T) (object) does not box.
				value = (T) (object) (TValue?) primitive;
				return true;
			}
			value = default;
			return false;
		}

		static JniType NumberType => JniType.GetCachedJniType (ref numberType, "java/lang/Number");

		// Number methods work on every subclass, so an exact box check still uses the cached Number methods.
		static bool IsNumber (JniObjectReference reference, bool exactBox, ref JniType? boxType, string boxClassName) =>
			exactBox
				? IsInstanceOf (reference, ref boxType, boxClassName)
				: IsInstanceOf (reference, ref numberType, "java/lang/Number");

		// JNI IsInstanceOf () is true for null, so null references are rejected first.
		static bool IsInstanceOf (JniObjectReference reference, [NotNull] ref JniType? type, string className)
		{
			var javaType = JniType.GetCachedJniType (ref type, className);
			return reference.IsValid && javaType.IsInstanceOfType (reference);
		}
	}
}
