#nullable enable

using System;

namespace Java.Interop {

	/// <summary>Reads Java boxed primitives without constructing managed Java peers.</summary>
	/// <remarks>
	/// The <c>TryGet*Value</c> methods borrow <c>reference</c>; the caller keeps ownership and must dispose it.
	/// They return <see langword="false"/> for a null reference or an incompatible Java type, so callers
	/// can fall back to another conversion. Pending Java exceptions are thrown, not reported as <see langword="false"/>.
	/// </remarks>
	internal static class JniBoxedValue {
		static JniType? numberType;
		static JniType? booleanType;
		static JniType? characterType;
		static JniMethodInfo? booleanValue;
		static JniMethodInfo? byteValue;
		static JniMethodInfo? charValue;
		static JniMethodInfo? shortValue;
		static JniMethodInfo? intValue;
		static JniMethodInfo? longValue;
		static JniMethodInfo? floatValue;
		static JniMethodInfo? doubleValue;

		/// <summary>Reads a Java Boolean without creating a managed Java peer.</summary>
		/// <param name="reference">The borrowed Java object reference to read.</param>
		/// <param name="value">The primitive value, or the default value when the reference cannot be read.</param>
		/// <returns><see langword="true"/> if <paramref name="reference"/> is a Java Boolean; otherwise <see langword="false"/>.</returns>
		/// <safety>
		/// A non-null reference must belong to this VM and be live and usable on the current thread
		/// until return or exception. Retain any owner of a borrowed peer reference through the call,
		/// and do not concurrently release the reference.
		/// </safety>
		public static unsafe bool TryGetBooleanValue (JniObjectReference reference, out bool value)
		{
			var type = TryGetValueType (reference, ref booleanType, "java/lang/Boolean");
			if (type == null) {
				value = default;
				return false;
			}
			var method = type.GetCachedInstanceMethod (ref booleanValue, "booleanValue", "()Z");
			// SAFETY: the live reference is an instance of Boolean and the cached method returns boolean.
			value = unsafe (JniEnvironment.InstanceMethods.CallBooleanMethod (reference, method));
			return true;
		}

		/// <summary>Reads a Java Number as a signed 8-bit value without creating a managed Java peer.</summary>
		/// <param name="reference">The borrowed Java object reference to read.</param>
		/// <param name="value">The primitive value, or the default value when the reference cannot be read.</param>
		/// <returns><see langword="true"/> if <paramref name="reference"/> is a Java Number; otherwise <see langword="false"/>.</returns>
		public static unsafe bool TryGetSByteValue (JniObjectReference reference, out sbyte value)
		{
			var type = TryGetNumberType (reference);
			if (type == null) {
				value = default;
				return false;
			}
			var method = type.GetCachedInstanceMethod (ref byteValue, "byteValue", "()B");
			// SAFETY: the live reference is a Number and the cached method returns byte.
			value = unsafe (JniEnvironment.InstanceMethods.CallByteMethod (reference, method));
			return true;
		}

		/// <summary>Reads a Java Number as an unsigned 8-bit value without creating a managed Java peer.</summary>
		/// <param name="reference">The borrowed Java object reference to read.</param>
		/// <param name="value">Java's signed <c>byteValue()</c> reinterpreted as an unsigned byte, or 0.</param>
		/// <returns><see langword="true"/> if <paramref name="reference"/> is a Java Number; otherwise <see langword="false"/>.</returns>
		public static unsafe bool TryGetByteValue (JniObjectReference reference, out byte value)
		{
			bool result = unsafe (TryGetSByteValue (reference, out sbyte signed));
			value = unchecked ((byte) signed);
			return result;
		}

		/// <summary>Reads a Java Character without creating a managed Java peer.</summary>
		/// <param name="reference">The borrowed Java object reference to read.</param>
		/// <param name="value">The primitive value, or the default value when the reference cannot be read.</param>
		/// <returns><see langword="true"/> if <paramref name="reference"/> is a Java Character; otherwise <see langword="false"/>.</returns>
		public static unsafe bool TryGetCharValue (JniObjectReference reference, out char value)
		{
			var type = TryGetValueType (reference, ref characterType, "java/lang/Character");
			if (type == null) {
				value = default;
				return false;
			}
			var method = type.GetCachedInstanceMethod (ref charValue, "charValue", "()C");
			// SAFETY: the live reference is an instance of Character and the cached method returns char.
			value = unsafe (JniEnvironment.InstanceMethods.CallCharMethod (reference, method));
			return true;
		}

		/// <summary>Reads a Java Number as a 16-bit integer without creating a managed Java peer.</summary>
		/// <param name="reference">The borrowed Java object reference to read.</param>
		/// <param name="value">The primitive value, or the default value when the reference cannot be read.</param>
		/// <returns><see langword="true"/> if <paramref name="reference"/> is a Java Number; otherwise <see langword="false"/>.</returns>
		public static unsafe bool TryGetShortValue (JniObjectReference reference, out short value)
		{
			var type = TryGetNumberType (reference);
			if (type == null) {
				value = default;
				return false;
			}
			var method = type.GetCachedInstanceMethod (ref shortValue, "shortValue", "()S");
			// SAFETY: the live reference is a Number and the cached method returns short.
			value = unsafe (JniEnvironment.InstanceMethods.CallShortMethod (reference, method));
			return true;
		}

		/// <summary>Reads a Java Number as a 32-bit integer without creating a managed Java peer.</summary>
		/// <param name="reference">The borrowed Java object reference to read.</param>
		/// <param name="value">The primitive value, or the default value when the reference cannot be read.</param>
		/// <returns><see langword="true"/> if <paramref name="reference"/> is a Java Number; otherwise <see langword="false"/>.</returns>
		public static unsafe bool TryGetIntValue (JniObjectReference reference, out int value)
		{
			var type = TryGetNumberType (reference);
			if (type == null) {
				value = default;
				return false;
			}
			var method = type.GetCachedInstanceMethod (ref intValue, "intValue", "()I");
			// SAFETY: the live reference is a Number and the cached method returns int.
			value = unsafe (JniEnvironment.InstanceMethods.CallIntMethod (reference, method));
			return true;
		}

		/// <summary>Reads a Java Number as a 64-bit integer without creating a managed Java peer.</summary>
		/// <param name="reference">The borrowed Java object reference to read.</param>
		/// <param name="value">The primitive value, or the default value when the reference cannot be read.</param>
		/// <returns><see langword="true"/> if <paramref name="reference"/> is a Java Number; otherwise <see langword="false"/>.</returns>
		public static unsafe bool TryGetLongValue (JniObjectReference reference, out long value)
		{
			var type = TryGetNumberType (reference);
			if (type == null) {
				value = default;
				return false;
			}
			var method = type.GetCachedInstanceMethod (ref longValue, "longValue", "()J");
			// SAFETY: the live reference is a Number and the cached method returns long.
			value = unsafe (JniEnvironment.InstanceMethods.CallLongMethod (reference, method));
			return true;
		}

		/// <summary>Reads a Java Number as a single-precision value without creating a managed Java peer.</summary>
		/// <param name="reference">The borrowed Java object reference to read.</param>
		/// <param name="value">The primitive value, or the default value when the reference cannot be read.</param>
		/// <returns><see langword="true"/> if <paramref name="reference"/> is a Java Number; otherwise <see langword="false"/>.</returns>
		public static unsafe bool TryGetFloatValue (JniObjectReference reference, out float value)
		{
			var type = TryGetNumberType (reference);
			if (type == null) {
				value = default;
				return false;
			}
			var method = type.GetCachedInstanceMethod (ref floatValue, "floatValue", "()F");
			// SAFETY: the live reference is a Number and the cached method returns float.
			value = unsafe (JniEnvironment.InstanceMethods.CallFloatMethod (reference, method));
			return true;
		}

		/// <summary>Reads a Java Number as a double-precision value without creating a managed Java peer.</summary>
		/// <param name="reference">The borrowed Java object reference to read.</param>
		/// <param name="value">The primitive value, or the default value when the reference cannot be read.</param>
		/// <returns><see langword="true"/> if <paramref name="reference"/> is a Java Number; otherwise <see langword="false"/>.</returns>
		public static unsafe bool TryGetDoubleValue (JniObjectReference reference, out double value)
		{
			var type = TryGetNumberType (reference);
			if (type == null) {
				value = default;
				return false;
			}
			var method = type.GetCachedInstanceMethod (ref doubleValue, "doubleValue", "()D");
			// SAFETY: the live reference is a Number and the cached method returns double.
			value = unsafe (JniEnvironment.InstanceMethods.CallDoubleMethod (reference, method));
			return true;
		}

		static JniType? TryGetNumberType (JniObjectReference reference)
			=> TryGetValueType (reference, ref numberType, "java/lang/Number");

		static JniType? TryGetValueType (JniObjectReference reference, ref JniType? cachedType, string className)
		{
			if (!reference.IsValid)
				return null;

			var type = JniType.GetCachedJniType (ref cachedType, className);
			return type.IsInstanceOfType (reference) ? type : null;
		}
	}
}
