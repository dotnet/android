using System;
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
			if (typeof (T) == typeof (sbyte) && IsInstanceOf (reference, ref numberType, "java/lang/Number")) {
				var method = numberType.GetCachedInstanceMethod (ref byteValue, "byteValue", "()B");
				// SAFETY: reference is a live java.lang.Number, and method is Number.byteValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallByteMethod (reference, method));
				return true;
			}
			// Java has no unsigned byte, so byte reinterprets byteValue ().
			// SAFETY: the caller's contract covers reference for the nested read.
			if (typeof (T) == typeof (byte) && unsafe (TryGetValue (reference, out sbyte signed))) {
				value = (T) (object) unchecked ((byte) signed);
				return true;
			}
			if (typeof (T) == typeof (short) && IsInstanceOf (reference, ref numberType, "java/lang/Number")) {
				var method = numberType.GetCachedInstanceMethod (ref shortValue, "shortValue", "()S");
				// SAFETY: reference is a live java.lang.Number, and method is Number.shortValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallShortMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (int) && IsInstanceOf (reference, ref numberType, "java/lang/Number")) {
				var method = numberType.GetCachedInstanceMethod (ref intValue, "intValue", "()I");
				// SAFETY: reference is a live java.lang.Number, and method is Number.intValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallIntMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (long) && IsInstanceOf (reference, ref numberType, "java/lang/Number")) {
				var method = numberType.GetCachedInstanceMethod (ref longValue, "longValue", "()J");
				// SAFETY: reference is a live java.lang.Number, and method is Number.longValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallLongMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (float) && IsInstanceOf (reference, ref numberType, "java/lang/Number")) {
				var method = numberType.GetCachedInstanceMethod (ref floatValue, "floatValue", "()F");
				// SAFETY: reference is a live java.lang.Number, and method is Number.floatValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallFloatMethod (reference, method));
				return true;
			}
			if (typeof (T) == typeof (double) && IsInstanceOf (reference, ref numberType, "java/lang/Number")) {
				var method = numberType.GetCachedInstanceMethod (ref doubleValue, "doubleValue", "()D");
				// SAFETY: reference is a live java.lang.Number, and method is Number.doubleValue ().
				value = (T) (object) unsafe (JniEnvironment.InstanceMethods.CallDoubleMethod (reference, method));
				return true;
			}
			// SAFETY: the caller's contract covers reference for the nested reads.
			if (typeof (T) == typeof (bool?))
				return unsafe (TryGetNullableValue<bool, T> (reference, out value));
			if (typeof (T) == typeof (char?))
				return unsafe (TryGetNullableValue<char, T> (reference, out value));
			if (typeof (T) == typeof (sbyte?))
				return unsafe (TryGetNullableValue<sbyte, T> (reference, out value));
			if (typeof (T) == typeof (byte?))
				return unsafe (TryGetNullableValue<byte, T> (reference, out value));
			if (typeof (T) == typeof (short?))
				return unsafe (TryGetNullableValue<short, T> (reference, out value));
			if (typeof (T) == typeof (int?))
				return unsafe (TryGetNullableValue<int, T> (reference, out value));
			if (typeof (T) == typeof (long?))
				return unsafe (TryGetNullableValue<long, T> (reference, out value));
			if (typeof (T) == typeof (float?))
				return unsafe (TryGetNullableValue<float, T> (reference, out value));
			if (typeof (T) == typeof (double?))
				return unsafe (TryGetNullableValue<double, T> (reference, out value));
			value = default;
			return false;
		}

		/// <safety>
		/// Same contract as <see cref="TryGetValue{T}"/>; <typeparamref name="T"/> must be <c>Nullable&lt;TValue&gt;</c>.
		/// </safety>
		static unsafe bool TryGetNullableValue<TValue, T> (JniObjectReference reference, [MaybeNullWhen (false)] out T value)
			where TValue : struct
		{
			// SAFETY: the caller's contract covers reference for the nested read.
			if (unsafe (TryGetValue (reference, out TValue primitive))) {
				// T is TValue?, so (T) (object) does not box.
				value = (T) (object) (TValue?) primitive;
				return true;
			}
			value = default;
			return false;
		}

		/// <summary>
		/// Returns the primitive type boxed by <paramref name="reference"/>'s class: <see cref="bool"/> for
		/// <c>java.lang.Boolean</c>, <see cref="int"/> for <c>java.lang.Integer</c>, and so on, or
		/// <see langword="null"/> for null references and other classes, including other <c>java.lang.Number</c> subclasses.
		/// </summary>
		/// <safety>
		/// <paramref name="reference"/> must be null or a live JNI object reference usable on the current thread until
		/// this returns or throws. It is only borrowed; the caller keeps ownership.
		/// </safety>
		public static unsafe Type? GetPrimitiveType (JniObjectReference reference)
		{
			// The java.lang box classes are final, so an instance check matches the exact class.
			if (IsInstanceOf (reference, ref numberType, "java/lang/Number")) {
				if (IsInstanceOf (reference, ref integerType, "java/lang/Integer"))
					return typeof (int);
				if (IsInstanceOf (reference, ref longType, "java/lang/Long"))
					return typeof (long);
				if (IsInstanceOf (reference, ref floatType, "java/lang/Float"))
					return typeof (float);
				if (IsInstanceOf (reference, ref doubleType, "java/lang/Double"))
					return typeof (double);
				if (IsInstanceOf (reference, ref shortType, "java/lang/Short"))
					return typeof (short);
				if (IsInstanceOf (reference, ref byteType, "java/lang/Byte"))
					return typeof (byte);
				return null;
			}
			if (IsInstanceOf (reference, ref booleanType, "java/lang/Boolean"))
				return typeof (bool);
			if (IsInstanceOf (reference, ref characterType, "java/lang/Character"))
				return typeof (char);
			return null;
		}

		// JNI IsInstanceOf () is true for null, so null references are rejected first.
		static bool IsInstanceOf (JniObjectReference reference, [NotNull] ref JniType? type, string className)
		{
			var javaType = JniType.GetCachedJniType (ref type, className);
			return reference.IsValid && javaType.IsInstanceOfType (reference);
		}
	}
}
