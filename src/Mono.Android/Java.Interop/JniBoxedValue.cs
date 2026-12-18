using System;
using System.Diagnostics.CodeAnalysis;

namespace Java.Interop {

	/// <summary>Reads and creates Java boxed primitives through JNI, without creating managed peers.</summary>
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
		static JniMethodInfo? boxBoolean;
		static JniMethodInfo? boxCharacter;
		static JniMethodInfo? boxByte;
		static JniMethodInfo? boxShort;
		static JniMethodInfo? boxInteger;
		static JniMethodInfo? boxLong;
		static JniMethodInfo? newFloat;
		static JniMethodInfo? newDouble;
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

		/// <summary>
		/// Creates a local reference to a <c>java.lang</c> box for the primitive <typeparamref name="T"/>,
		/// without a managed peer: <see cref="bool"/> as a
		/// <c>java.lang.Boolean</c>, <see cref="char"/> as a <c>java.lang.Character</c>, <see cref="byte"/> and
		/// <see cref="sbyte"/> as a <c>java.lang.Byte</c>, and so on. <c>Nullable&lt;T&gt;</c> of these primitives boxes
		/// the underlying value, and null produces an invalid reference. Integral and Boolean values use Java's
		/// <c>valueOf</c> caches, so equal values may share a Java object.
		/// </summary>
		/// <returns>
		/// <see langword="false"/> if <typeparamref name="T"/> is not one of these primitives. Otherwise
		/// <paramref name="reference"/> is a new local reference owned by the caller.
		/// </returns>
		public static bool TryCreateLocalReference<T> (T value, out JniObjectReference reference)
		{
			// As in TryGetValue, the JIT keeps only the branch for T, and `value is TValue` does not box.
			if (typeof (T) == typeof (bool) && value is bool z) {
				reference = ValueOf (ref booleanType, "java/lang/Boolean", ref boxBoolean, "(Z)Ljava/lang/Boolean;", new JniArgumentValue (z));
				return true;
			}
			if (typeof (T) == typeof (char) && value is char c) {
				reference = ValueOf (ref characterType, "java/lang/Character", ref boxCharacter, "(C)Ljava/lang/Character;", new JniArgumentValue (c));
				return true;
			}
			if (typeof (T) == typeof (sbyte) && value is sbyte b) {
				reference = ValueOf (ref byteType, "java/lang/Byte", ref boxByte, "(B)Ljava/lang/Byte;", new JniArgumentValue (b));
				return true;
			}
			// Java has no unsigned byte, so byte is reinterpreted as Java's signed byte.
			if (typeof (T) == typeof (byte) && value is byte ub) {
				reference = ValueOf (ref byteType, "java/lang/Byte", ref boxByte, "(B)Ljava/lang/Byte;", new JniArgumentValue (unchecked ((sbyte) ub)));
				return true;
			}
			if (typeof (T) == typeof (short) && value is short s) {
				reference = ValueOf (ref shortType, "java/lang/Short", ref boxShort, "(S)Ljava/lang/Short;", new JniArgumentValue (s));
				return true;
			}
			if (typeof (T) == typeof (int) && value is int i) {
				reference = ValueOf (ref integerType, "java/lang/Integer", ref boxInteger, "(I)Ljava/lang/Integer;", new JniArgumentValue (i));
				return true;
			}
			if (typeof (T) == typeof (long) && value is long j) {
				reference = ValueOf (ref longType, "java/lang/Long", ref boxLong, "(J)Ljava/lang/Long;", new JniArgumentValue (j));
				return true;
			}
			if (typeof (T) == typeof (float) && value is float f) {
				reference = NewBox (ref floatType, "java/lang/Float", ref newFloat, "(F)V", new JniArgumentValue (f));
				return true;
			}
			if (typeof (T) == typeof (double) && value is double d) {
				reference = NewBox (ref doubleType, "java/lang/Double", ref newDouble, "(D)V", new JniArgumentValue (d));
				return true;
			}
			if (typeof (T) == typeof (bool?))
				return TryCreateNullableLocalReference<bool, T> (value, out reference);
			if (typeof (T) == typeof (char?))
				return TryCreateNullableLocalReference<char, T> (value, out reference);
			if (typeof (T) == typeof (sbyte?))
				return TryCreateNullableLocalReference<sbyte, T> (value, out reference);
			if (typeof (T) == typeof (byte?))
				return TryCreateNullableLocalReference<byte, T> (value, out reference);
			if (typeof (T) == typeof (short?))
				return TryCreateNullableLocalReference<short, T> (value, out reference);
			if (typeof (T) == typeof (int?))
				return TryCreateNullableLocalReference<int, T> (value, out reference);
			if (typeof (T) == typeof (long?))
				return TryCreateNullableLocalReference<long, T> (value, out reference);
			if (typeof (T) == typeof (float?))
				return TryCreateNullableLocalReference<float, T> (value, out reference);
			if (typeof (T) == typeof (double?))
				return TryCreateNullableLocalReference<double, T> (value, out reference);
			reference = default;
			return false;
		}

		// T must be Nullable<TValue>.
		static bool TryCreateNullableLocalReference<TValue, T> (T value, out JniObjectReference reference)
			where TValue : struct
		{
			// T is TValue?, so (TValue?) (object?) does not box.
			var nullable = (TValue?) (object?) value;
			if (nullable.HasValue)
				return TryCreateLocalReference (nullable.Value, out reference);
			reference = default;
			return true;
		}

		static JniObjectReference NewBox (ref JniType? type, string className, ref JniMethodInfo? constructor, string signature, JniArgumentValue argument)
		{
			var javaType = JniType.GetCachedJniType (ref type, className);
			javaType.GetCachedConstructor (ref constructor, signature);
			unsafe {
				// SAFETY: constructor is the one-argument constructor of javaType matching argument, which
				// stays on this stack frame for the synchronous call.
				return javaType.NewObject (constructor, &argument);
			}
		}

		static JniObjectReference ValueOf (ref JniType? type, string className, ref JniMethodInfo? method, string signature, JniArgumentValue argument)
		{
			var javaType = JniType.GetCachedJniType (ref type, className);
			javaType.GetCachedStaticMethod (ref method, "valueOf", signature);
			unsafe {
				// SAFETY: method is the static valueOf method of javaType matching argument, which remains live for the call.
				return JniEnvironment.StaticMethods.CallStaticObjectMethod (javaType.PeerReference, method, &argument);
			}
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
