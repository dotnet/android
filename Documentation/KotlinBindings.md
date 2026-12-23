# Kotlin library bindings

This document is for binding authors and app developers who use bindings of
Kotlin libraries. It tells how the binding generator changes Kotlin language
features into C# API.

The Kotlin compiler (kotlinc) writes a `kotlin.Metadata` annotation in each
`.class` file. The metadata keeps Kotlin information that the JVM bytecode does
not have, for example nullability, value classes, and the real types of
`suspend` functions and lambdas. `class-parse` reads this metadata and writes it
to `api.xml`. Then the generator uses it to make a better C# API.

The features work automatically in a binding project that binds a Kotlin
`.aar` or `.jar`, for example with `<AndroidLibrary/>`,
`<AndroidMavenLibrary/>`, or `<AndroidGradleProject/>`. You do not set a
property to enable them. The existing bound members do not change; most
features add new members next to them.

| Kotlin feature | C# API | Requires |
|---|---|---|
| [`internal` members, unsigned types, names](#basic-kotlin-support) | Hidden members, `uint`/`ulong`/…, Kotlin names | |
| [Nullability](#nullability) | Nullable reference type annotations | `<Nullable>enable</Nullable>` |
| [Value classes](#value-classes) | `readonly struct` | |
| [Default arguments](#default-arguments) | Overloads | |
| [`suspend` functions](#suspend-functions) | `*Async` methods that return `Task` | `Xamarin.Kotlin.StdLib` |
| [Implementing `suspend` interfaces](#implementing-suspend-interfaces) | Abstract `I*Async` base classes | `Xamarin.Kotlin.StdLib` |
| [Data classes](#data-classes) | `Deconstruct` | |
| [Operator functions](#operator-functions) | C# operators and indexers | |
| [Extension functions](#extension-functions) | C# extension methods | |
| [Companion objects](#companion-objects) | Static members on the outer class | |
| [Function types](#function-types) | `Action<>` and `Func<>` overloads | `Xamarin.Kotlin.StdLib` |
| [`fun interface`](#fun-interface) | `Action<>` and `Func<>` overloads | |
| [Java functional interfaces](#java-functional-interfaces) | `Action<>` and `Func<>` overloads | |
| [Async streams](#async-streams) | `*AsAsyncEnumerable` methods that return `IAsyncEnumerable<T>` | Kotlin coroutine bindings or Reactive Streams bindings; see below |
| [`Sequence<T>`](#sequencet) | `ISequence` implements `IEnumerable<Java.Lang.Object>` | `Xamarin.Kotlin.StdLib` built with this version |
| [`Iterable<T>`](#iterablet) | `Java.Lang.IIterable` implements `IEnumerable<Java.Lang.Object>` | |
| [`@Deprecated` and opt-in markers](#annotations) | `[Obsolete]` and `[Experimental]` | |

The "Requires" column shows the bindings that the binding project must
reference. A Kotlin library that uses these features usually already depends on
them. If the binding does not reference them, the generator does not add the
new members.

Some features add internal helper classes to the binding assembly:
`__KotlinCoroutines` (for `suspend` functions, flows, and channels) and
`__KotlinFunctions` (for function types), and `__FunctionalInterfaces` (for
`fun interface` and Java functional interface parameters). They are not public
API, and `Mono.Android.dll` does not have them. You do not need to add ProGuard or R8
rules for them.

## Basic Kotlin support

`class-parse` has used Kotlin metadata for many releases (this code came from
dotnet/java-interop). These fixups apply to all Kotlin bindings.

### `internal` and `private` members are hidden

On the JVM, Kotlin `internal` types and members are `public`. `class-parse`
marks them as not visible, so they are not bound. Nested types of hidden types,
`internal` properties, `internal` fields with `@JvmField`, and private synthetic
constructors are also hidden.

```kotlin
internal class Example {          // not bound
    fun pubFun() {}
    internal fun intFun() {}
}

class Widget {
    internal var size: Int = 0    // getSize/setSize are not bound
}
```

`internal` types and members stay in `api.xml` (classes with
`visibility="private"`, interfaces with `visibility=""`, and members with
`visibility="kotlin-internal"`), so you can bind one with
`Transforms/Metadata.xml`:

```xml
<attr path="/api/package[@name='com.example']/class[@name='Example']" name="visibility">public</attr>
```

### Unsigned types

The JVM has no unsigned types. Kotlin unsigned types are bound as C# unsigned
types:

| Kotlin | C# |
|---|---|
| `UByte`, `UShort`, `UInt`, `ULong` | `byte`, `ushort`, `uint`, `ulong` |
| `UByteArray`, `UShortArray`, `UIntArray`, `ULongArray` | `byte[]`, `ushort[]`, `uint[]`, `ulong[]` |

```kotlin
fun next(until: UInt): UInt
```

```csharp
public static uint Next (uint until);
```

### Names

  * Parameter names come from the Kotlin metadata, not `p0`, `p1`, ….
  * kotlinc adds a hash to the JVM names of functions that use unsigned types
    or value classes, for example `tint-Rn_QMJI`. The C# name does not have
    the hash: `Tint`.
  * If two of these functions get the same C# signature, only the first one is
    bound, and the build shows warning BG8C02. Use `Metadata.xml` to remove
    the one you do not want.

    ```
    warning BG8C02: For type 'Widgets', the Kotlin name-mangled method 'Tint' (originally 'tint-uzYZ1wI') has multiple hash-suffixed siblings that erase to the same C# signature. Only the first will be emitted; remove the duplicate via Metadata.xml to suppress this warning.
    ```

    [Value classes](#value-classes) prevent most of these collisions, because
    each value class gets its own C# type.

## Nullability

C# nullable annotations come from the `not-null` and `return-not-null`
attributes in `api.xml`. kotlinc writes `@org.jetbrains.annotations.NotNull`
and `@Nullable` annotations, but tools such as R8 often remove them from
published `.aar` files. Without them, all reference types in the binding were
"oblivious", and callers got no nullable warnings.

`class-parse` now also gets nullability from the Kotlin metadata. Explicit
Java annotations are used first.

```kotlin
class Nullability(val name: String, val nickname: String?) {
    fun join(text: String, other: String?, count: Int): String = text
    fun find(text: String): String? = null
}
```

With `<Nullable>enable</Nullable>` in the binding project:

```csharp
public sealed partial class Nullability : Java.Lang.Object {
	public Nullability (string name, string? nickname);
	public string Name { get; }
	public string? Nickname { get; }
	public string Join (string text, string? other, int count);
	public string? Find (string text);
}
```

The metadata is used for constructor and function parameters, extension
receivers, return types, property getters and setters, and fields.

These are not marked as non-null:

  * Type parameters such as `T`, because they can be null.
  * Platform (flexible) types from Java, such as `String!`.
  * Value classes that are passed as their underlying type, such as
    `value class Maybe(val value: String?)`.
  * The backing field of a `lateinit` property, because it is null until set.
    The property getter and setter are non-null.
  * Accessors and fields whose JVM name or type does not exactly match the
    Kotlin property. For example, `fun getX(): String?` next to
    `@get:JvmName("fetchX") val x: String` keeps its own nullability.

### Ambiguous metadata (XA4268)

`class-parse` finds the Kotlin function for each Java method. If more than one
Kotlin function matches a Java method, the method gets no Kotlin fixups, and it
is bound as a usual Java method.

For example, kotlinc emits a synthetic bridge method `put(Ljava/lang/Object;)V`
for this code, and both `put` functions match it:

```kotlin
abstract class AmbiguousBase<T> { abstract fun put(value: T) }
class AmbiguousOverloads : AmbiguousBase<String>() {
    @PublishedApi internal fun put(count: Int) { }
    override fun put(value: String) { }
}
```

The bridge is synthetic, so there is only a debug message. Synthetic, private,
and package-private methods are not bound API. For a public or protected
method that is not synthetic, the build shows warning XA4268:

```
warning XA4268: The Kotlin metadata for Java method 'com/example/Widget.put(Ljava/lang/Object;)V' matches more than one Kotlin function: put(I)V, put(Ljava/lang/String;)V. The Kotlin fixups for this method are skipped.
```

See [XA4268](docs-mobile/messages/xa4268.md) for the solution.

## Value classes

A Kotlin `@JvmInline value class` wraps one value. kotlinc erases it to that
value on the JVM, and mangles the names of functions that use it. The binding
makes each value class a C# `readonly partial struct`.

For example, a file `Lengths.kt`:

```kotlin
package example

@JvmInline
value class Meters(val value: Double) {
    init { require(value >= 0) { "Meters cannot be negative" } }
}

@JvmInline
value class Id(val value: Long)

fun add(a: Meters, b: Meters): Meters = Meters(a.value + b.value)
fun Meters.doubled(): Meters = Meters(value * 2)
fun orZero(meters: Meters?): Meters = meters ?: Meters(0.0)
fun findId(value: Long): Id? = if (value >= 0) Id(value) else null
```

The top-level functions go into the JVM class `example.LengthsKt` (the "file
facade"; `@file:JvmName` changes its name):

| Kotlin | JVM method in `LengthsKt` |
|---|---|
| `add(a: Meters, b: Meters): Meters` | `add-…(DD)D` |
| `Meters.doubled(): Meters` | `doubled-…(D)D` |
| `orZero(meters: Meters?): Meters` | `orZero-…(Lexample/Meters;)D` |
| `findId(value: Long): Id?` | `findId(J)Lexample/Id;` |

A non-null `Meters` is passed as a `double`. A nullable `Meters?` is passed as
the *boxed* `Meters` object.

### Generated C# API

```csharp
namespace Example;

[Register ("example/Id", DoNotGenerateAcw=true)]
public readonly partial struct Id : IEquatable<Id> {
	public readonly long Value;
	public Id (long value) { Value = value; }

	public static implicit operator long (Id value) => value.Value;
	public static implicit operator Id (long value) => new Id (value);
	// Equals, ==, GetHashCode, ToString …

	// For values from Java.
	[EditorBrowsable (EditorBrowsableState.Never)]
	public static Id FromJniValue (long value) { … }

	// Calls Kotlin's `box-impl`. The caller owns the returned JNI local reference.
	public static IntPtr ToLocalJniHandle (Id? value) { … }
	// Calls Kotlin's `unbox-impl` on a boxed value, then releases `handle` as `transfer` specifies.
	public static Id? FromJniHandle (IntPtr handle, JniHandleOwnership transfer) { … }
}
```

Members use the struct, with the Kotlin names (not the mangled JVM names):

```csharp
public sealed partial class LengthsKt : Java.Lang.Object {
	[Register ("add-…", "(DD)D", "")]
	public static Meters Add (Meters a, Meters b);

	[Register ("doubled-…", "(D)D", "")]
	public static Meters Doubled (Meters obj);

	[Register ("orZero-…", "(Lexample/Meters;)D", "")]
	public static Meters OrZero (Meters? meters);

	[Register ("findId", "(J)Lexample/Id;", "")]
	public static Id? FindId (long value);
}
```

### Usage

```csharp
using Example;
using static Example.LengthsKt;

var sum = Add (new Meters (1.5), new Meters (2)); // 3.5
var twice = new Meters (2).Doubled ();            // 4, see "Extension functions"
var zero = OrZero (null);                         // 0
var id = FindId (-1);                             // null (Id?)
new Meters (-1);                                  // throws Java.Lang.IllegalArgumentException
```

The same code in Kotlin:

```kotlin
val sum = add(Meters(1.5), Meters(2.0))
val twice = Meters(2.0).doubled()
val zero = orZero(null)
val id = findId(-1)
Meters(-1.0) // throws IllegalArgumentException
```

### Reference-backed value classes

A value class can also wrap a reference type, such as `String` or a Java or
Kotlin class. The struct's `Value` field then has the type `string`, or the
bound C# type of the class. Values go through the same JNI conversions as
`string` and `Java.Lang.Object` parameters.

Kotlin and C# side by side:

<table>
<tr><th>Kotlin</th><th>C#</th></tr>
<tr><td>

```kotlin
@file:JvmName("ReferenceValues")
package example

@JvmInline
value class UserId(val value: String) {
    init { require(value.isNotEmpty()) }
}

@JvmInline
value class MaybeName(val value: String?)

class Payload(val text: String)

@JvmInline
value class PayloadId(val value: Payload)

fun echo(value: UserId): UserId = value
fun nullable(value: UserId?): UserId? = value
fun maybe(value: MaybeName): MaybeName = value
fun boxed(value: MaybeName?): MaybeName? = value
fun payload(value: PayloadId): PayloadId = value
```

</td><td>

```csharp
namespace Example;

public readonly partial struct UserId {
	public readonly string? Value;
	public UserId (string? value); // runs `init`
}

public readonly partial struct MaybeName {
	public readonly string? Value;
	public MaybeName (string? value);
}

public sealed partial class Payload : Java.Lang.Object { … }

public readonly partial struct PayloadId {
	public readonly Payload? Value;
	public PayloadId (Payload? value);
}

public sealed partial class ReferenceValues : Java.Lang.Object {
	public static UserId Echo (UserId value);
	public static UserId? Nullable (UserId? value);
	public static MaybeName Maybe (MaybeName value);
	public static MaybeName? Boxed (MaybeName? value);
	public static PayloadId Payload (PayloadId value);
}
```

</td></tr>
</table>

On the JVM, the value class erases to its underlying type, except for a
nullable value class whose underlying type is also nullable:

| Kotlin | JVM signature | C# |
|---|---|---|
| `echo(value: UserId): UserId` | `echo-…(Ljava/lang/String;)Ljava/lang/String;` | `UserId Echo (UserId value)` |
| `nullable(value: UserId?): UserId?` | `nullable-…(Ljava/lang/String;)Ljava/lang/String;` | `UserId? Nullable (UserId? value)` |
| `maybe(value: MaybeName): MaybeName` | `maybe-…(Ljava/lang/String;)Ljava/lang/String;` | `MaybeName Maybe (MaybeName value)` |
| `boxed(value: MaybeName?): MaybeName?` | `boxed-…(Lexample/MaybeName;)Lexample/MaybeName;` | `MaybeName? Boxed (MaybeName? value)` |
| `payload(value: PayloadId): PayloadId` | `payload-…(Lexample/Payload;)Lexample/Payload;` | `PayloadId Payload (PayloadId value)` |

`UserId` cannot contain null, so Kotlin passes `UserId?` as a nullable
`String` without boxing. In C#, `null` is a `UserId?` with no value.
`MaybeName` can contain null, so `MaybeName (null)` is a non-null struct, and
Kotlin must box `MaybeName?` to tell it apart from `null`. The binding keeps
this difference.

Usage in C#:

```csharp
using Example;
using static Example.ReferenceValues;

var id = Echo (new UserId ("hello"));            // UserId ("hello")
var none = Nullable (null);                      // null (UserId?)
var empty = Maybe (new MaybeName (null));        // MaybeName (null), not null
var boxed = Boxed (null);                        // null (MaybeName?)
using var p = new Payload ("text");
var text = Payload (new PayloadId (p)).Value?.Text; // "text"
new UserId ("");                                 // throws Java.Lang.IllegalArgumentException
```

The same code in Kotlin:

```kotlin
val id = echo(UserId("hello"))
val none = nullable(null)
val empty = maybe(MaybeName(null))
val boxed = boxed(null)
val text = payload(PayloadId(Payload("text"))).value.text
UserId("") // throws IllegalArgumentException
```

#### Generated glue

This is the generator output for the `GeneratorMarshalsReferenceBackedValueClasses`
test, with shorter names, without `global::` and comments, and with static
calls for the file facade. A non-null `UserId` is passed as a Java `String`:

```csharp
[Register ("echo-tzYfajE", "(Ljava/lang/String;)Ljava/lang/String;", "")]
public static UserId Echo (UserId value)
{
	const string __id = "echo-tzYfajE.(Ljava/lang/String;)Ljava/lang/String;";
	unsafe {
		IntPtr native_value = JNIEnv.NewString (value.Value);
		try {
			JniArgumentValue* __args = stackalloc JniArgumentValue [1];
			__args [0] = new JniArgumentValue (native_value);
			var __rm = _members.StaticMethods.InvokeObjectMethod (__id, __args);
			return UserId.FromJniValue (JNIEnv.GetString (__rm.Handle, JniHandleOwnership.TransferLocalRef));
		} finally {
			JNIEnv.DeleteLocalRef (native_value);
		}
	}
}
```

`UserId?` is also passed as a `String`. A Java `null` becomes a C# `null`:

```csharp
IntPtr native_value = JNIEnv.NewString (value?.Value);
…
return (__rm.Handle == IntPtr.Zero ? (UserId?) null : UserId.FromJniValue (JNIEnv.GetString (__rm.Handle, JniHandleOwnership.TransferLocalRef)));
```

`MaybeName?` is passed as the boxed Kotlin object:

```csharp
IntPtr native_value = MaybeName.ToLocalJniHandle (value);
…
return MaybeName.FromJniHandle (__rm.Handle, JniHandleOwnership.TransferLocalRef);
```

`PayloadId` is passed as its `Payload` object:

```csharp
IntPtr native_value = JNIEnv.ToLocalJniHandle (value.Value);
…
return PayloadId.FromJniValue (global::Java.Lang.Object.GetObject<Payload> (__rm.Handle, JniHandleOwnership.TransferLocalRef));
```

The `UserId` struct:

```csharp
[Register ("example/UserId", DoNotGenerateAcw=true)]
public readonly partial struct UserId : IEquatable<UserId> {
	public readonly string? Value;

	// Calls Kotlin's `constructor-impl`, which runs the `init` block checks.
	public UserId (string? value) { Value = ConstructorImpl (value); }

	UserId (string? value, bool raw) { Value = value; }

	// For values from Java, which already ran the `init` block.
	[EditorBrowsable (EditorBrowsableState.Never)]
	public static UserId FromJniValue (string? value) => new UserId (value, raw: true);

	public static implicit operator string? (UserId value) => value.Value;
	public static explicit operator UserId (string? value) => new UserId (value);

	// Equals, ==, !=, GetHashCode, ToString …

	static string? ConstructorImpl (string? value)
	{
		var native_value = JNIEnv.NewString (value);
		try {
			unsafe {
				var __m = __GetJniType ().GetCachedStaticMethod (ref __constructorImpl, "constructor-impl", "(Ljava/lang/String;)Ljava/lang/String;");
				JniArgumentValue* __args = stackalloc JniArgumentValue [1];
				__args [0] = new JniArgumentValue (native_value);
				return JNIEnv.GetString (JniEnvironment.StaticMethods.CallStaticObjectMethod (__GetJniType ().PeerReference, __m, __args).Handle, JniHandleOwnership.TransferLocalRef);
			}
		} finally {
			JNIEnv.DeleteLocalRef (native_value);
		}
	}

	// Calls Kotlin's `box-impl`. The caller owns the returned JNI local reference.
	public static IntPtr ToLocalJniHandle (UserId? value)
	{
		if (value is not UserId __value)
			return IntPtr.Zero;
		var native_value = JNIEnv.NewString (__value.Value);
		try {
			unsafe {
				var __m = __GetJniType ().GetCachedStaticMethod (ref __boxImpl, "box-impl", "(Ljava/lang/String;)Lexample/UserId;");
				JniArgumentValue* __args = stackalloc JniArgumentValue [1];
				__args [0] = new JniArgumentValue (native_value);
				return JniEnvironment.StaticMethods.CallStaticObjectMethod (__GetJniType ().PeerReference, __m, __args).Handle;
			}
		} finally {
			JNIEnv.DeleteLocalRef (native_value);
		}
	}

	// Calls Kotlin's `unbox-impl` on a boxed value, then releases `handle` as `transfer` specifies.
	public static UserId? FromJniHandle (IntPtr handle, JniHandleOwnership transfer)
	{
		if (handle == IntPtr.Zero)
			return null;
		unsafe {
			try {
				var __m = __GetJniType ().GetCachedInstanceMethod (ref __unboxImpl, "unbox-impl", "()Ljava/lang/String;");
				return FromJniValue (JNIEnv.GetString (JniEnvironment.InstanceMethods.CallObjectMethod (new JniObjectReference (handle), __m).Handle, JniHandleOwnership.TransferLocalRef));
			} finally {
				if (transfer == JniHandleOwnership.TransferLocalRef)
					JNIEnv.DeleteLocalRef (handle);
				else if (transfer == JniHandleOwnership.TransferGlobalRef)
					JNIEnv.DeleteGlobalRef (handle);
			}
		}
	}
}
```

`MaybeName` has no `init` block, so its constructor stores the value and its
conversion from `string?` is `implicit`. A non-null reference type, such as
`String` in `UserId`, also makes kotlinc emit a null check in
`constructor-impl`, so `new UserId (null)` throws. The struct keeps its
`Register` attribute, so another binding assembly that uses `UserId` imports
it as the same struct.

### Construction

In Kotlin, `Meters(-1.0)` runs the `init` block. To do the same, the C#
constructor calls Kotlin's static `constructor-impl` method when it contains
checks, including `init` blocks and non-null reference checks. This call does
not box the value class.

| | No `init` block (`Id`) | `init` block (`Meters`) |
|---|---|---|
| `new Foo (v)` | Stores `v`. No JNI call. | One JNI call to `constructor-impl`, which can throw. |
| Conversion from the underlying type | `implicit` | `explicit`, because implicit conversions must not throw |
| Values from Java | Stores the value. | Stores the value. Kotlin already ran the `init` block. |

`default (Foo)` and array elements do not run the `init` block, as for any C#
struct.

A Java object is created only where Kotlin also passes the boxed value, for
example for `Foo?` parameters (one call to `box-impl`).

### Declared members

Public methods and computed properties declared inside a value class become
instance members on the struct. Kotlin compiles each member to a static
method on the value class, with the underlying value as an extra first
parameter. For example, `fun doubled(): MemberLength` becomes the JVM method
`static double doubled-k-EVRm8(double)`. The struct member calls this static
method with `Value` as the first JNI argument. Parameters and return values use
the same value-class marshaling as top-level functions. Operator functions
remain named methods, for example `plus` becomes `Plus`.

Kotlin:

```kotlin
@JvmInline
value class MemberLength(val value: Double) {
    fun doubled(): MemberLength = MemberLength(value * 2)
    operator fun plus(other: MemberLength): MemberLength = MemberLength(value + other.value)
    val isZero: Boolean get() = value == 0.0
    var checked: MemberLength
        get() = this
        set(value) { require(value.value == this.value) }
    fun orOther(other: MemberLength?): MemberLength = other ?: this
}
```

C# API:

```csharp
public readonly partial struct MemberLength : IEquatable<MemberLength> {
	public readonly double Value;
	public MemberLength (double value);

	public MemberLength Doubled ();
	public MemberLength Plus (MemberLength other);
	public bool IsZero { get; }
	public MemberLength Checked { get; set; }
	public MemberLength OrOther (MemberLength? other);
}
```

Usage, C# and Kotlin:

```csharp
var length = new MemberLength (2);
var twice = length.Doubled ();                 // 4
var sum = length.Plus (new MemberLength (3));  // 5
var zero = new MemberLength (0).IsZero;        // true
var other = length.OrOther (null);             // 2
length.Checked = new MemberLength (3);         // throws Java.Lang.IllegalArgumentException
```

```kotlin
val length = MemberLength(2.0)
val twice = length.doubled()
val sum = length + MemberLength(3.0)
val zero = MemberLength(0.0).isZero
val other = length.orOther(null)
length.checked = MemberLength(3.0) // throws IllegalArgumentException
```

The generator emits this glue for `Doubled ()` and `IsZero` (comments are
removed here):

```csharp
static global::Java.Interop.JniMethodInfo? __member4;
public Xat.Bytecode.Tests.MemberLength Doubled ()
{
	var __this = this.Value;
	unsafe {
		JniArgumentValue* __args = stackalloc JniArgumentValue [1];
		__args [0] = new JniArgumentValue (__this);
		var __rm = global::Java.Interop.JniEnvironment.StaticMethods.CallStaticDoubleMethod (__GetJniType ().PeerReference, __GetJniType ().GetCachedStaticMethod (ref __member4, "doubled-k-EVRm8", "(D)D"), __args);
		return Xat.Bytecode.Tests.MemberLength.FromJniValue (__rm);
	}
}

static global::Java.Interop.JniMethodInfo? __member7;
public bool IsZero {
	get {
		var __this = this.Value;
		unsafe {
			JniArgumentValue* __args = stackalloc JniArgumentValue [1];
			__args [0] = new JniArgumentValue (__this);
			var __rm = global::Java.Interop.JniEnvironment.StaticMethods.CallStaticBooleanMethod (__GetJniType ().PeerReference, __GetJniType ().GetCachedStaticMethod (ref __member7, "isZero-impl", "(D)Z"), __args);
			return __rm;
		}
	}
}
```

A `MemberLength?` parameter is passed boxed, as Kotlin expects. The generated
`OrOther` calls `box-impl` through `ToLocalJniHandle` and deletes the local
reference after the call:

```csharp
IntPtr native_other = Xat.Bytecode.Tests.MemberLength.ToLocalJniHandle (other);
try {
	JniArgumentValue* __args = stackalloc JniArgumentValue [2];
	__args [0] = new JniArgumentValue (__this);
	__args [1] = new JniArgumentValue (native_other);
	var __rm = global::Java.Interop.JniEnvironment.StaticMethods.CallStaticDoubleMethod (__GetJniType ().PeerReference, __GetJniType ().GetCachedStaticMethod (ref __member8, "orOther-1E5FYSY", "(DLxat/bytecode/tests/MemberLength;)D"), __args);
	return Xat.Bytecode.Tests.MemberLength.FromJniValue (__rm);
} finally {
	JNIEnv.DeleteLocalRef (native_other);
}
```

These members are not bound:

  * Compiler helpers such as `box-impl`, `equals-impl` and `hashCode-impl`.
  * Companion bridges, for example a `@JvmStatic` function in `companion object`.
  * `internal` and `private` members.

### R8

The struct helpers call `box-impl`, `unbox-impl`, and `constructor-impl` by
name. The build keeps these methods only for the value classes that the app
uses, so you do not need to add R8 rules.

### Lists

A `List<Foo>` or `MutableList<Foo>` of a value class becomes `IList<Foo>`.
For example, the runtime test library has these functions. The C# column
shows the API with nullable annotations enabled.

| Kotlin | C# |
|---|---|
| `fun lengths(count: Int): List<Meters>` | `static IList<Meters> Lengths (int count)` |
| `fun echoLengths(values: List<Meters>?): List<Meters>?` | `static IList<Meters>? EchoLengths (IList<Meters>? values)` |

```csharp
IList<Meters> lengths = ValueClasses.Lengths (3);
Meters second = lengths [1];
lengths.Add (new Meters (4));
```

The list adapter calls `unbox-impl` when it reads an item and `box-impl` when
it writes an item. It does not create a managed Java peer for each item.
The adapter keeps the Java list, so changes to a mutable list are visible
to Kotlin. A C# list passed to Kotlin is copied to a new Java list.
Kotlin read-only lists can reject changes with `NotSupportedException`.

The struct also has `FromJniListHandle` and `ToLocalJniListHandle` helpers
for direct JNI calls. They use `JavaList<T>` overloads with item converters.
A null item causes `InvalidOperationException`; nullable value-class items
are not supported.

This is the generated JNI call inside the runtime test binding's
`ValueClassLists.EchoLengths` method:

```csharp
const string __id = "echoLengths.(Ljava/util/List;)Ljava/util/List;";
unsafe {
	// SAFETY: __id fixes argument types/count; initialized stack arguments and JNI locals stay on this thread for the synchronous call.
	IntPtr native_values = global::Net.Dot.Android.Test.Kotlin.Meters.ToLocalJniListHandle (values);
	try {
		JniArgumentValue* __args = stackalloc JniArgumentValue [1];
		__args [0] = new JniArgumentValue (native_values);
		var __rm = _members.StaticMethods.InvokeObjectMethod (__id, __args);
		return global::Net.Dot.Android.Test.Kotlin.Meters.FromJniListHandle (__rm.Handle, JniHandleOwnership.TransferLocalRef);
	} finally {
		JNIEnv.DeleteLocalRef (native_values);
		global::System.GC.KeepAlive (values);
	}
}
```

### Limitations

  * A value class in other generic positions, including `Set`, `Map`,
    `Collection`, and nested lists, becomes `Java.Lang.Object`. Convert each item,
    and keep `item` alive until the conversion is done:

    ```csharp
    var value = Foo.FromJniHandle (item.Handle, JniHandleOwnership.DoNotTransfer);
    GC.KeepAlive (item);
    ```
  * Members that use arrays of value classes are not bound.
  * Types nested in a value class (for example `Companion`), and members that
    use those types, are not bound. Generic and suspend member functions are
    not bound. The struct keeps its generated equality, hash code and string
    conversion instead of calling Kotlin overrides.
  * Generic value classes, value classes backed by a parameterized type (for
    example, `List<String>`), and value classes backed by an array keep the
    class binding.
  * A value class named `Value` keeps the class binding, because the struct's
    `Value` field cannot have the type's name.
  * Kotlin interfaces and open classes with value-class parameters have
    mangled names, so C# cannot implement or override these members.

## Default arguments

Kotlin parameters can have default values:

```kotlin
class DefaultArguments (val name: String, val count: Int = 1) {
    fun greet (greeting: String, times: Int = 2, loud: Boolean = false): String
}
```

Before, C# had to give every argument:

```csharp
var d = new DefaultArguments ("bob", 1);
d.Greet ("hi", 2, false);
```

The binding now also has one overload for each trailing parameter with a
default value:

```csharp
public string Greet (string greeting, int times, bool loud)  // existing, calls greet
public string Greet (string greeting, int times)             // new, calls greet$default, mask 0b100
public string Greet (string greeting)                        // new, calls greet$default, mask 0b110

public DefaultArguments (string name, int count)             // existing
public DefaultArguments (string name)                        // new, calls the DefaultConstructorMarker constructor
```

`greeting` and `name` have no default values, so there is no `Greet ()` and no
`DefaultArguments ()`.

```csharp
var d = new DefaultArguments ("bob");
d.Greet ("hi");
d.Greet ("hi", 5);
```

### How it works

For each function with default values, kotlinc emits a static helper, for
example `greet$default`. Its arguments are the receiver, all the parameters,
and an `int` bit mask. Each bit tells Kotlin to use the default value for that
parameter. Constructors get a synthetic constructor with a
`DefaultConstructorMarker` parameter. The generated overloads call these
helpers (part of the JNI code is removed):

```csharp
// Kotlin default arguments: calls 'greet$default' to compute the omitted parameters.
public string Greet (string greeting)
{
	var __self = this;
	var times = default (int);  // ignored: bit 1 is set
	var loud = default (bool);  // ignored: bit 2 is set
	const int __mask0 = 6;
	var __marker = default (global::Java.Lang.Object);
	const string __id = "greet$default.(Lxat/bytecode/tests/DefaultArguments;Ljava/lang/String;IZILjava/lang/Object;)Ljava/lang/String;";
	...
}
```

Kotlin, not C#, computes the default values at run time. A default such as
`count: Int = items.size` works, and a new version of the library can change
its defaults. Instance methods pass `this` to the helper, so Kotlin still calls
the overriding method of a subclass.

C# optional parameters are not used: they need a compile-time constant, and
the Kotlin metadata only tells that a parameter has a default value, not the
value.

### Limitations

The binding keeps only the full-argument API when:

  * The helper with the exact expected signature is not found. This includes
    helpers that exist only on an interface's `$DefaultImpls` class (older
    Kotlin).
  * The defaulted parameter is not at the end. `fun middle (first: Int = 1, second: Int)`
    gets no `Middle (int second)`.
  * The function is an extension function or a `suspend` function.
  * A member with the same C# signature already exists, for example from
    `@JvmOverloads` or a base class.
  * The class is not `final` (constructors only).
  * The constructor is `protected`, or a parameter or return type is a
    generated enum.

Interface overloads are generated only when default interface methods are
enabled.

## `suspend` functions

On the JVM, a `suspend` function takes an extra
`kotlin.coroutines.Continuation` parameter and returns `Object`. The binding
keeps this method, and adds an `*Async` method that returns a `Task`:

<table>
<tr><th>Kotlin library</th><th>C# binding (new <code>*Async</code> methods)</th></tr>
<tr><td>

```kotlin
class WeatherClient {
    suspend fun temperature(city: String): Int

    suspend fun forecast(city: String): String?

    suspend fun refresh()
}
```

</td><td>

```csharp
public sealed partial class WeatherClient : Java.Lang.Object {
    public Task<int> TemperatureAsync (string city,
        CancellationToken cancellationToken = default);

    public Task<string?> ForecastAsync (string city,
        CancellationToken cancellationToken = default);

    public Task RefreshAsync (
        CancellationToken cancellationToken = default);
}
```

</td></tr>
<tr><td>

```kotlin
val client = WeatherClient()
val t = client.temperature("Paris")
val f = client.forecast("Paris")
client.refresh()
```

</td><td>

```csharp
var client = new WeatherClient ();
int t = await client.TemperatureAsync ("Paris");
string? f = await client.ForecastAsync ("Paris");
await client.RefreshAsync (cancellationToken);
```

</td></tr>
</table>

The result type comes from the Kotlin metadata, not from the erased `Object`:

| Kotlin result | C# result |
|---|---|
| `Unit` | `Task` |
| `Int`, `Boolean`, `Long`, … | `Task<int>`, `Task<bool>`, `Task<long>`, … |
| `Int?` | `Task<int?>` |
| `String` / `String?` | `Task<string>` / `Task<string?>` |
| A bound class, such as `Preferences` | `Task<Preferences>` |
| Type parameter, value class, or a type that the binding does not generate | `Task<Java.Lang.Object>` |
| Java platform type (`String!`) | Nullable, for example `Task<string?>` |

A `suspend` extension function gets a static `*Async` method on its file
facade, and also an `*Async` extension method (see
[Extension functions](#extension-functions)). For example, from
`androidx.datastore:datastore-preferences-core-jvm`:

```kotlin
suspend fun DataStore<Preferences>.edit(transform: suspend (MutablePreferences) -> Unit): Preferences
```

```csharp
// PreferencesKt
public static Task<Preferences> EditAsync (IDataStore obj, IFunction2 transform, CancellationToken cancellationToken = default);

// PreferencesKtExtensions
public static Task<Preferences> EditAsync (this IDataStore obj, IFunction2 transform, CancellationToken cancellationToken = default);
```

### Generated code

The wrapper calls the bound method through the generated internal
`__KotlinCoroutines` class:

```csharp
[Register ("temperature", "(Ljava/lang/String;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "")]
public global::Java.Lang.Object? Temperature (string city, global::Kotlin.Coroutines.IContinuation _completion)
{
	// unchanged JNI call
}

public global::System.Threading.Tasks.Task<int> TemperatureAsync (string city, global::System.Threading.CancellationToken cancellationToken = default)
{
	return global::__KotlinCoroutines.InvokeAsync<int> (__continuation => Temperature (city!, __continuation), __value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value)!.IntValue (), cancellationToken);
}
```

### Behavior

  * If the Kotlin function returns `COROUTINE_SUSPENDED`, the `Task` completes
    when Kotlin calls `resumeWith`. Other return values complete it
    immediately.
  * A Kotlin exception becomes the matching managed exception, for example
    `Java.Lang.IllegalStateException`.
  * The `CancellationToken` always cancels the `Task`. If the binding also
    references `kotlinx.coroutines`, the token also cancels the Kotlin `Job`, so
    cancellable Kotlin code (`delay`, `withContext`, …) stops. Without
    `kotlinx.coroutines`, the Kotlin work continues after the `Task` is
    canceled.

### Limitations

No `*Async` method is added for overrides, explicit interface
implementations, methods that already use `generateAsyncWrapper` in
`Metadata.xml`, or when a member with the `*Async` name already exists.

### Implementing `suspend` interfaces

For a public, non-generic interface with abstract `suspend` methods, the binding
adds an abstract base class named after the C# interface with an `Async` suffix.
The existing interface does not change. Derive from the base class to implement
the suspend methods with `Task`, without handling a `Continuation`.

<table>
<tr><th>Kotlin library</th><th>C# implementation</th></tr>
<tr><td>

```kotlin
interface SuspendSource {
    val label: String
    fun reset()
    suspend fun load(id: String): String?
    suspend fun save()
}

suspend fun use(source: SuspendSource) {
    source.reset()
    val value = source.load("42")
    source.save()
}
```

</td><td>

```csharp
sealed class Source : ISuspendSourceAsync {
    public override string Label => "Managed source";
    public override void Reset () { }

    public override Task<string?> LoadAsync (
        string id, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?> (id);

    public override Task SaveAsync (
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
```

</td></tr>
</table>

Normal methods and properties remain abstract. The base class also includes
inherited abstract members. Each supported suspend method becomes an abstract
`*Async` method with a final `CancellationToken` parameter. Return types use the
same mapping as the [suspend function wrappers](#suspend-functions).

The generated glue below has shorter type names and omits `global::`:

```csharp
public abstract partial class ISuspendSourceAsync : Java.Lang.Object, ISuspendSource {
    public abstract string Label { get; }
    public abstract void Reset ();
    public abstract Task<string?> LoadAsync (
        string id, CancellationToken cancellationToken = default);
    public abstract Task SaveAsync (CancellationToken cancellationToken = default);

    Java.Lang.Object? ISuspendSource.Load (string id, IContinuation p1)
    {
        return __KotlinCoroutines.InvokeSuspend (p1, async cancellationToken => {
            var __result = await LoadAsync (id, cancellationToken).ConfigureAwait (false);
            return (Java.Lang.Object?) __result;
        });
    }

    Java.Lang.Object? ISuspendSource.Save (IContinuation p0)
    {
        return __KotlinCoroutines.InvokeSuspend (p0, async cancellationToken => {
            await SaveAsync (cancellationToken).ConfigureAwait (false);
            return Kotlin.Unit.Instance;
        });
    }
}
```

The original interface keeps its `[Register]` attributes, including each JVM
method's continuation parameter. Java callable wrappers use those registrations
to call the explicit implementations above.

`InvokeSuspend` uses the same helper as [async suspend lambdas](#async-suspend-lambdas).
It returns `COROUTINE_SUSPENDED`, starts the managed method on the thread pool,
and resumes the intercepted continuation with the result or a Kotlin failure.
Kotlin controls where the coroutine continues. Managed cancellation becomes a
Kotlin `CancellationException`.

When the binding references `Xamarin.KotlinX.Coroutines.Core.Jvm`, cancellation
of the Kotlin coroutine's `Job` cancels the managed token. The managed method
must observe that token. Without the coroutine binding, the token is
`CancellationToken.None`.

No base class is added when its name already belongs to a bound type, when the
interface or a type that contains it is not public, or when a JVM method name is
not a valid Java identifier. This includes Kotlin value-class names such as
`load-WZ4Q5Ns` and reserved words such as `return`. A method that cannot have a
suspend wrapper remains an abstract continuation method. Examples are a method
whose `*Async` name is already in use, a method whose generated name would
collide with the async base class, and a method with an array parameter, because
the callback copies the array back to Java before the `Task` runs. Interfaces
with conflicting inherited C# member signatures or explicit-interface metadata
use the existing interface API instead of an async base class. This also applies
when a default method implements only one of several inherited C# declarations
with the same signature, or when the interface inherits a parameterized Java
or Kotlin interface, such as `Callback<String>`. An inherited abstract property
remains abstract on the async base class even if a derived Kotlin interface
provides a default getter. This also covers framework interfaces such as
`java.util.concurrent.Delayed`, whose `Comparable<Delayed>` base is exposed as
the non-generic `Java.Lang.IComparable` binding.

## Data classes

A Kotlin data class has `componentN()` functions for its primary constructor
parameters. The binding adds a `Deconstruct` method, so C# can use tuple
deconstruction and positional patterns.

<table>
<thead><tr><th>Kotlin</th><th>C#</th></tr></thead>
<tbody><tr>
<td>

```kotlin
data class Point(val x: Int, val label: String?)

val (x, label) = Point(1, "one")
```

</td>
<td>

```csharp
var point = new Point (1, "one");
var (x, label) = point;

if (point is (1, "one"))
    Console.WriteLine ("match");
```

</td>
</tr></tbody>
</table>

The generated method calls the bound `ComponentN()` methods:

```csharp
// Kotlin data class: returns the values of the 'componentN ()' functions.
public void Deconstruct (out int x, out string? label)
{
    x = this.Component1 ();
    label = this.Component2 ();
}
```

Components with value-class types also work (their `componentN` JVM names are
mangled).

The method gets the combined platform availability of the class and its
components. It starts at the latest `api-since` and ends at the earliest
`removed-since`. If that range is empty, there is no `Deconstruct`.

No `Deconstruct` is generated when a component is missing, not public, or
returns `void`; when the parameter names are not valid C# identifiers or are
the same; or when the class already has a member named `Deconstruct`.

## Operator functions

A Kotlin `operator fun` is bound as a normal method. The binding also adds a C#
operator or indexer that calls the method, so C# can use the same syntax as
Kotlin.

<table>
<thead><tr><th>Kotlin</th><th>C#</th></tr></thead>
<tbody><tr>
<td>

```kotlin
class Vec(val x: Int, val y: Int) {
    operator fun plus(other: Vec) = Vec(x + other.x, y + other.y)
    operator fun times(factor: Int) = Vec(x * factor, y * factor)
    operator fun unaryMinus() = Vec(-x, -y)
    operator fun not() = x == 0 && y == 0
    operator fun compareTo(other: Vec) =
        (x * x + y * y).compareTo(other.x * other.x + other.y * other.y)

    private val tags = arrayOfNulls<String>(2)
    operator fun get(index: Int): String? = tags[index]
    operator fun set(index: Int, value: String?) { tags[index] = value }
}

val v = -(Vec(1, 2) + Vec(3, 4)) * 2
val zero = !Vec(0, 0)
val less = Vec(1, 0) < Vec(0, 2)
v[1] = "one"
val tag = v[1]
```

</td>
<td>

```csharp
var v = -(new Vec (1, 2) + new Vec (3, 4)) * 2;
var zero = !new Vec (0, 0);
var less = new Vec (1, 0) < new Vec (0, 2);
v [1] = "one";
var tag = v [1];

// The methods are still available:
var sum = new Vec (1, 2).Plus (new Vec (3, 4));
var same = v.Get (1);
```

</td>
</tr></tbody>
</table>

The generator adds these members to `Vec`. They call the bound methods
(`Plus`, `Times`, `CompareTo`, `Get`, `Set`, and so on):

```csharp
public static bool operator < (global::Net.Dot.Android.Test.Kotlin.Vec left, global::Net.Dot.Android.Test.Kotlin.Vec right)
{
	return left.CompareTo (right) < 0;
}

// operator >, <= and >= are the same, with a different comparison.

public static bool operator ! (global::Net.Dot.Android.Test.Kotlin.Vec value)
{
	return value.Not ();
}

public static global::Net.Dot.Android.Test.Kotlin.Vec operator + (global::Net.Dot.Android.Test.Kotlin.Vec left, global::Net.Dot.Android.Test.Kotlin.Vec right)
{
	return left.Plus (right);
}

public static global::Net.Dot.Android.Test.Kotlin.Vec operator * (global::Net.Dot.Android.Test.Kotlin.Vec left, int right)
{
	return left.Times (right);
}

public static global::Net.Dot.Android.Test.Kotlin.Vec operator - (global::Net.Dot.Android.Test.Kotlin.Vec value)
{
	return value.UnaryMinus ();
}

public string this [int index] {
	get { return this.Get (index); }
	set { this.Set (index, value); }
}
```

| Kotlin | C# |
|---|---|
| `plus`, `minus`, `times`, `div`, `rem` with 1 parameter | `+`, `-`, `*`, `/`, `%` |
| `unaryPlus`, `unaryMinus`, `not` | unary `+`, `-`, `!` |
| `compareTo` that returns `Int` | `<`, `>`, `<=`, `>=` |
| `get` with 1 or more parameters | indexer `get` |
| `set` that has the same index types as `get`, and a value of the `get` return type | indexer `set` |

Operators and indexers retain deprecation and opt-in diagnostics from their
Kotlin functions. An indexer's getter and setter keep their own opt-in markers,
so reading requires only the getter's opt-in and writing requires only the
setter's opt-in (see [Annotations](#annotations)).

### Limitations

These operators stay methods only:

- Extension operators, for example `operator fun Vec.plus(other: Vec)`. A C#
  operator must be declared in one of its operand types.
- Operators of interfaces and value classes.
- Overrides, also of Java or interface methods. If the base class has the
  operator, it calls the virtual method, so the override is used.
- Operators that have no C# equivalent, for example `contains`, `invoke`,
  `rangeTo`, `inc`, `dec`, `iterator`, and `plusAssign`.
- `set` without a matching `get`, or with a return value.
- An indexer when the class already has a member named `Item`, when a base
  class has a `get` method, or when an index parameter is named `value`.
- Operators that use an obsolete type, when the class is not obsolete.

`compareTo` does not add `==` or `!=`, because `Equals` can give a different
result.

## Extension functions

Kotlin extension functions are bound as static methods on their file facade.
The binding now also adds C# extension methods, so callers can use the same
receiver syntax as in Kotlin:

```kotlin
@file:JvmName("Greeters")

package net.dot.android.test.kotlin

class Greeter(val name: String)

fun Greeter.greet(greeting: String): String =
    "$greeting, $name"

fun example() {
    val greeter = Greeter("Kotlin")
    println(greeter.greet("Hello"))
}
```

```csharp
using System;
using Net.Dot.Android.Test.Kotlin;

var greeter = new Greeter ("Kotlin");
Console.WriteLine (greeter.Greet ("Hello"));
```

The generator keeps the static binding and adds a sibling static class with
forwarders (simplified here):

```csharp
public static partial class GreetersExtensions
{
    public static string Greet (this Greeter obj, string greeting)
    {
        return Greeters.Greet (obj, greeting);
    }
}
```

The original call `Greeters.Greet (greeter, "Hello")` stays valid.

Other rules:

  * The extension class is named `<Facade>Extensions`. If that name is already
    used, a number is added, for example `ExtensionsKtExtensions2`.
  * A nullable receiver (`fun Greeter?.nameOrEmpty()`) can be called on a
    `null` value.
  * Extension properties (`var Greeter.label: String`) become `GetLabel ()`
    and `SetLabel (value)` extension methods.
  * Value-class receivers use the struct: `new Meters (2).Doubled ()`.
  * Unsigned receivers use the unsigned C# type, for example
    `uint.MaxValue.DescribeUnsigned ()`. The existing signed static methods
    stay.
  * `suspend` extension functions also get `*Async` extension methods.
  * Generic facade classes and non-public functions get no extension methods.

## Companion objects

Kotlin `companion object` members are instance members of a nested
`Foo.Companion` class. The JVM gets the instance from the static field
`Foo.Companion`. In C#, that field has the same name as the nested type, so it
is not bound (BG8401). The binding now adds static members on the outer class
that forward to the companion instance:

<table>
<tr><th>Kotlin</th><th>C#</th></tr>
<tr><td>

```kotlin
class CompanionCounter(val value: Int) {
    companion object {
        var created: Int = 0
        val label: String = "counter"
        fun create(value: Int): CompanionCounter
        @JvmStatic fun twice(value: Int): Int
    }
}

class NamedCompanionCounter {
    companion object Factory {
        fun make(): Int = 42
    }
}
```

</td><td>

```csharp
var c = CompanionCounter.Create (5);
CompanionCounter.Created = 0;
string label = CompanionCounter.Label;

// @JvmStatic: real static method, as before
int six = CompanionCounter.Twice (3);

// Named companion
int answer = NamedCompanionCounter.Make ();
```

</td></tr>
</table>

The generated code on the outer class (simplified):

```csharp
public sealed partial class CompanionCounter : Java.Lang.Object {
	// Reads the static field "Companion"
	private static CompanionCounter.Companion __Companion {
		get {
			const string __id = "Companion.Lnet/dot/android/test/kotlin/CompanionCounter$Companion;";
			var __v = _members.StaticFields.GetObjectValue (__id);
			return global::Java.Lang.Object.GetObject<CompanionCounter.Companion> (__v.Handle, JniHandleOwnership.TransferLocalRef);
		}
	}

	public static int Created {
		get { return __Companion.Created; }
		set { __Companion.Created = value; }
	}

	public static string Label {
		get { return __Companion.Label; }
	}

	public static CompanionCounter Create (int value)
	{
		return __Companion.Create (value);
	}

	// `twice` has @JvmStatic, so the existing JNI static method is kept and not duplicated.
	[Register ("twice", "(I)I", "")]
	public static int Twice (int value) { /* JNI static method call */ }
}
```

The nested `Foo.Companion` type and the existing members do not change.

### Limitations

  * Only public, non-generic companion methods and properties are forwarded.
  * A forwarder is not added when it has the same name or signature as a member
    of the outer class. This includes `@JvmStatic` members.
  * Companion methods that override a base method (such as `toString ()`) are
    not forwarded.
  * A companion with `@RestrictTo` is not forwarded.
  * `string` overloads of `ICharSequence` members are not forwarded.
  * Interface companions are not forwarded. `object` declarations do not
    change; use `Foo.Instance`.
  * Bindings in other assemblies do not see the forwarders of referenced base
    classes. A derived class that declares the same name can get a CS0108
    warning.

## Function types

Kotlin function types such as `(Int, String?) -> String` compile to
`kotlin.jvm.functions.FunctionN`, and are bound as
`Kotlin.Jvm.Functions.IFunctionN`. The JVM erases the parameter and return
types to `Object`. The binding now adds an overload that takes `Action<>` or
`Func<>`, with the types from the Kotlin metadata:

<table>
<tr><th>Kotlin library</th><th>C# usage</th></tr>
<tr>
<td>

```kotlin
class Lambdas {
    fun run(action: () -> Unit) =
        action()

    fun map(value: Int,
            transform: (Int, String?) -> String): String =
        transform(value, "x")

    fun build(block: StringBuilder.() -> Unit): String =
        StringBuilder().apply(block).toString()
}
```

</td>
<td>

```csharp
using var lambdas = new Lambdas ();

lambdas.Run (() => Console.WriteLine ("hi"));


var s = lambdas.Map (2, (i, s) => $"{s}{i}");
// s == "x2"


var b = lambdas.Build (sb => sb.Append ("hi"));
// b == "hi"
```

</td>
</tr>
</table>

Before, each lambda needed a hand-written adapter:

```csharp
class MapFunction : Java.Lang.Object, Kotlin.Jvm.Functions.IFunction2 {
	public Java.Lang.Object Invoke (Java.Lang.Object p0, Java.Lang.Object p1) =>
		new Java.Lang.String ($"{p1}{((Java.Lang.Integer) p0).IntValue ()}");
}
lambdas.Map (2, new MapFunction ());
```

### Generated code

The overload is next to the existing `Map (int, IFunction2)` binding:

```csharp
public string Map (int value, global::System.Func<int, string, string> transform)
{
	return this.Map (value, (global::Kotlin.Jvm.Functions.IFunction2) new global::__KotlinFunctions.Function2 ((__p0, __p1) => { var __result = transform (global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__p0).IntValue (), __p1?.ToString ()); return (global::Java.Lang.Object) __result; }));
}

public void Run (global::System.Action action)
{
	this.Run ((global::Kotlin.Jvm.Functions.IFunction0) new global::__KotlinFunctions.Function0 (() => { action (); return global::__KotlinFunctions.Unit; }));
}
```

The internal `__KotlinFunctions` class has one `FunctionN` adapter for each
arity that the binding uses. The cast to `IFunctionN` prevents an ambiguous
call when the method also has a `Java.Lang.Object` overload.

### Rules

  * A `Unit` return becomes `Action<>`. Other returns become `Func<>`.
  * Primitives, `String`, and bound types are converted. Other types stay
    `Java.Lang.Object`.
  * A lambda with a receiver (`StringBuilder.() -> Unit`) gets the receiver as
    the first delegate parameter.
  * A `suspend` lambda gets a synchronous delegate. For a `suspend` function,
    the overload is added to the `*Async` method. For example, DataStore's
    `suspend fun DataStore<Preferences>.edit(transform: suspend (MutablePreferences) -> Unit)`
    can be called as:

    ```csharp
    await PreferencesKt.EditAsync (store, preferences => preferences.Clear ());
    ```

  * An interface instance method gets an extension method.

### Async `suspend` lambdas

A `suspend` lambda also gets an overload that takes
`Func<..., CancellationToken, Task>` for `Unit`, or
`Func<..., CancellationToken, Task<T>>` for a result. C# code can then use
`await` inside the lambda. The token is an extra lambda parameter, so existing
synchronous lambdas keep their overload:

<table>
<tr><th>Kotlin library</th><th>C# usage</th></tr>
<tr>
<td>

```kotlin
class AsyncLambdas {
    suspend fun map(value: Int,
            block: suspend (Int) -> String): String =
        block(value)

    suspend fun run(block: suspend () -> Unit) =
        block()
}
```

</td>
<td>

```csharp
using var lambdas = new AsyncLambdas ();

var s = await lambdas.MapAsync (42, async (value, token) => {
    await Task.Delay (10, token);
    return $"value={value}";
});
// s == "value=42"

await lambdas.RunAsync (async token => {
    await Task.Delay (10, token);
});

// The synchronous overload still works:
s = await lambdas.MapAsync (42, value => "sync");
```

</td>
</tr>
</table>

For DataStore:

```csharp
await PreferencesKt.EditAsync (store, async (preferences, token) => {
    await LoadDefaultsAsync (token);
    preferences.Clear ();
});
```

#### Generated code

The async overload is next to the synchronous one:

```csharp
public global::System.Threading.Tasks.Task<string> MapAsync (int value, global::System.Func<int, string> block, global::System.Threading.CancellationToken cancellationToken = default)
{
	return this.MapAsync (value, (global::Kotlin.Jvm.Functions.IFunction2) new global::__KotlinFunctions.Function2 ((__p0, __p1) => { var __result = block (global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__p0).IntValue ()); return (global::Java.Lang.Object) __result; }), cancellationToken);
}

public global::System.Threading.Tasks.Task<string> MapAsync (int value, global::System.Func<int, global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task<string>> block, global::System.Threading.CancellationToken cancellationToken = default)
{
	return this.MapAsync (value, (global::Kotlin.Jvm.Functions.IFunction2) new global::__KotlinFunctions.Function2 ((__p0, __p1) => global::__KotlinCoroutines.InvokeSuspend (global::Android.Runtime.Extensions.JavaCast<global::Kotlin.Coroutines.IContinuation> (__p1), async __cancellationToken => { var __result = await block (global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__p0).IntValue (), __cancellationToken).ConfigureAwait (false); return (global::Java.Lang.Object) __result; })), cancellationToken);
}
```

The Kotlin compiler adds a `Continuation` as the last lambda argument
(`__p1`). The internal `__KotlinCoroutines.InvokeSuspend` helper starts the
managed task and returns `COROUTINE_SUSPENDED`. When the task completes, it
resumes the continuation:

```csharp
public static global::Java.Lang.Object InvokeSuspend (global::Kotlin.Coroutines.IContinuation continuation, Func<CancellationToken, Task<global::Java.Lang.Object>> invoke)
{
	continuation = global::Kotlin.Coroutines.Intrinsics.IntrinsicsKt.Intercepted (continuation);
	// Resume through Kotlin's dispatcher, and never re-enter the caller on this stack.
	_ = Task.Run (async () => {
		global::Java.Lang.Object result;
		var cancellation = new CancellationTokenSource ();
		Task pendingCancellation = Task.CompletedTask;
		global::Xamarin.KotlinX.Coroutines.ICompletableJob childJob = null;
		global::Xamarin.KotlinX.Coroutines.IDisposableHandle registration = null;
		// ...
		try {
			var parentJob = GetJob (continuation);
			if (parentJob != null) {
				childJob = global::Xamarin.KotlinX.Coroutines.JobKt.Job (parentJob);
				registration = childJob.InvokeOnCompletion (handler);
			}
			result = await invoke (cancellation.Token).ConfigureAwait (false);
		} catch (Exception e) {
			// ... a `kotlin.Result.Failure` with the exception
		} finally {
			registration?.Dispose ();
			childJob?.Complete ();
		}
		try {
			continuation.ResumeWith (result);
		} finally {
			try {
				await pendingCancellation.ConfigureAwait (false);
			} finally {
				cancellation.Dispose ();
			}
		}
	});
	return Continuation.Suspended;
}
```

The continuation resumes through its dispatcher. Exceptions
return to Kotlin as a failed result. The managed callback runs on the thread
pool. With the kotlinx.coroutines bindings, its token is cancelled when the
coroutine's `Job` is cancelled. The helper completes the child job after the
callback finishes so successful callbacks do not cancel flow scopes. Without a
`Job` in the continuation's context, the token cannot be cancelled. No public
`Mono.Android` API is added.

### Limitations

  * A nullable function type (`(() -> Unit)?`) gets no overload, so a `null`
    argument is not ambiguous.
  * The maximum is 16 parameters (`Func<>`), including a receiver. A `suspend`
    lambda can have 15, because the `Continuation` is one more parameter.
  * If two Kotlin overloads give the same C# signature (for example
    `() -> Unit` and `suspend () -> Unit`), no delegate overload is added.
  * Nested types and `const` aliases in function types become
    `Java.Lang.Object`.
  * The overloads do not get a `new` modifier when they hide a base method.

## `fun interface`

A Kotlin `fun interface` has one abstract method. Methods that take a non-null
`fun interface` parameter get an overload that takes a C# delegate:

<table>
<tr><th>Kotlin library</th><th>C# usage</th></tr>
<tr>
<td>

```kotlin
fun interface ResultConsumer {
    fun accept(value: Int)
}

fun interface ResultTransform {
    fun transform(value: Int, text: String?): String
}

class FunInterfaces {
    fun retain(consumer: ResultConsumer) { /* ... */ }
    fun deliver(value: Int) { /* ... */ }
    fun map(transform: ResultTransform): String =
        transform.transform(2, null)
}
```

</td>
<td>

```csharp
using var callbacks = new FunInterfaces ();

int result = 0;
callbacks.Retain (value => result = value);
callbacks.Deliver (7);
// result == 7

var s = callbacks.Map ((value, text) => $"{text ?? "null"}{value}");
// s == "null2"
```

</td>
</tr>
</table>

Before, each lambda needed a hand-written class:

```csharp
class Consumer : Java.Lang.Object, IResultConsumer {
	public int Result;
	public void Accept (int value) => Result = value;
}
callbacks.Retain (new Consumer ());
```

### Generated code

The overloads are next to the existing interface overloads:

```csharp
public string Map (global::System.Func<int, string, string> transform)
{
	return this.Map ((global::Net.Dot.Android.Test.Kotlin.IResultTransform) global::__FunctionalInterfaces.Interface2.From (transform));
}

public void Retain (global::System.Action<int> consumer)
{
	this.Retain ((global::Net.Dot.Android.Test.Kotlin.IResultConsumer) global::__FunctionalInterfaces.Interface3.From (consumer));
}
```

The internal `__FunctionalInterfaces` class has one adapter for each
functional interface that the binding uses. See
[Java functional interfaces](#java-functional-interfaces) for an example.

An interface method gets an extension method instead. For
`interface SamCaller { fun run(action: SamAction) }`, the generator writes:

```csharp
public static partial class ISamCallerExtensions {
	public static void Run (this Xat.Bytecode.Tests.ISamCaller self, global::System.Action<int> action)
	{
		self.Run ((Xat.Bytecode.Tests.ISamAction) global::__FunctionalInterfaces.Interface1.From (action));
	}
}
```

### Rules

A `void` return becomes `Action<>`; other return types become `Func<>`. The
delegate uses the bound method's parameter and return types. The original
interface overload remains available.

`class-parse` writes `functional-interface="true"` to `api.xml` for a
`fun interface`. The generator writes an internal adapter that implements the
bound interface. No new `Mono.Android` API or ProGuard rules are needed.

An ordinary Kotlin `interface` gets no delegate overload, because Kotlin does
not accept a lambda for it either.

### Limitations

Nullable parameters get no delegate overload, to avoid ambiguity for `null`.
Overloads that would have the same C# signature are skipped.

Inherited interfaces, interfaces with properties, `*Listener` interfaces,
generic and `suspend` methods, and methods with more than 16 parameters keep
the interface overload only.

## Java functional interfaces

A Java functional interface (also known as a single abstract method, or SAM,
interface) has one abstract method. Java code can pass a lambda for it. Methods
that take a non-null functional interface parameter get an overload that takes
a C# delegate. The overloads work the same as for a
[`fun interface`](#fun-interface):

<table>
<tr><th>Java library</th><th>C# usage</th></tr>
<tr>
<td>

```java
public final class FunctionalInterfaces {
    public interface IntTransform {
        int apply(int value);
    }

    public void addListener(@NonNull Consumer<String> listener) { /* ... */ }
    public void removeListener(@NonNull Consumer<String> listener) { /* ... */ }
    public void send(@NonNull String message) { /* ... */ }
    public int transform(@NonNull IntTransform transform, int value) {
        return transform.apply(value);
    }
}
```

</td>
<td>

```csharp
using var callbacks = new FunctionalInterfaces ();

Action<Java.Lang.Object> listener = message =>
	Console.WriteLine (message);
callbacks.AddListener (listener);
callbacks.Send ("added");         // prints "added"
callbacks.RemoveListener (listener);
callbacks.Send ("removed");       // prints nothing

int six = callbacks.Transform (value => value * 2, 3);
```

</td>
</tr>
</table>

Before, each lambda needed a hand-written class:

```csharp
class Transform : Java.Lang.Object, FunctionalInterfaces.IIntTransform {
	public int Apply (int value) => value * 2;
}
int six = callbacks.Transform (new Transform (), 3);
```

The interface can be in the binding, or in a referenced binding assembly, for
example `java.util.function.Consumer` and `java.util.concurrent.Callable` in
`Mono.Android.dll`. For example, a binding of `androidx.core:core` gets this
`androidx.core.os.HandlerCompat` method:

```csharp
public static global::Android.OS.Handler CreateAsync (global::Android.OS.Looper looper, global::System.Func<global::Android.OS.Message, bool> @callback)
```

### Generated code

This is the generator output for the `FunctionalInterfaces` class above. The
overloads are next to the existing interface overloads:

```csharp
public void AddListener (global::System.Action<global::Java.Lang.Object> listener)
{
	this.AddListener ((global::Java.Util.Functions.IConsumer) global::__FunctionalInterfaces.Interface0.From (listener));
}

public void RemoveListener (global::System.Action<global::Java.Lang.Object> listener)
{
	this.RemoveListener ((global::Java.Util.Functions.IConsumer) global::__FunctionalInterfaces.Interface0.From (listener));
}

public int Transform (global::System.Func<int, int> transform, int value)
{
	return this.Transform ((global::Net.Dot.Android.Test.Java.FunctionalInterfaces.IIntTransform) global::__FunctionalInterfaces.Interface1.From (transform), value);
}
```

The internal `__FunctionalInterfaces` class has one adapter for each functional
interface that the binding uses:

```csharp
static class __FunctionalInterfaces
{
	internal sealed class Interface0 : global::Java.Lang.Object, global::Java.Util.Functions.IConsumer
	{
		static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Action<global::Java.Lang.Object>, Interface0> instances = new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Action<global::Java.Lang.Object>, Interface0> ();
		readonly global::System.Action<global::Java.Lang.Object> invoke;
		Interface0 (global::System.Action<global::Java.Lang.Object> invoke) => this.invoke = invoke;
		public static Interface0 From (global::System.Action<global::Java.Lang.Object> invoke)
		{
			lock (instances) {
				if (!instances.TryGetValue (invoke, out var adapter) || !adapter.PeerReference.IsValid)
					instances.AddOrUpdate (invoke, adapter = new Interface0 (invoke));
				return adapter;
			}
		}
		void global::Java.Util.Functions.IConsumer.Accept (global::Java.Lang.Object t)
		{
			this.invoke (t);
		}
	}
	internal sealed class Interface1 : global::Java.Lang.Object, global::Net.Dot.Android.Test.Java.FunctionalInterfaces.IIntTransform
	{
		static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Func<int, int>, Interface1> instances = new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Func<int, int>, Interface1> ();
		readonly global::System.Func<int, int> invoke;
		Interface1 (global::System.Func<int, int> invoke) => this.invoke = invoke;
		public static Interface1 From (global::System.Func<int, int> invoke)
		{
			lock (instances) {
				if (!instances.TryGetValue (invoke, out var adapter) || !adapter.PeerReference.IsValid)
					instances.AddOrUpdate (invoke, adapter = new Interface1 (invoke));
				return adapter;
			}
		}
		int global::Net.Dot.Android.Test.Java.FunctionalInterfaces.IIntTransform.Apply (int p0)
		{
			return this.invoke (p0);
		}
	}
	...
}
```

`From` gives the same Java object for the same delegate instance. Thus
`RemoveListener (listener)` removes the object that `AddListener (listener)`
added. Two different lambdas, even with the same code, give two different Java
objects.

Each binding assembly has its own adapters. If a library adds a callback with a
method in one binding, and removes it with a method in another binding, the two
delegate overloads give two different Java objects. Use one interface instance
for both calls instead.

### Rules

`class-parse` writes `functional-interface="true"` to `api.xml` for a Java
interface that has:

  * No base interfaces, and is not `sealed`.
  * Exactly one abstract method. `default` and `static` methods, and the
    `equals`, `hashCode`, and `toString` methods of `java.lang.Object`, do not
    count.

The `@FunctionalInterface` annotation is optional, as in Java. Many Android and
AndroidX callback interfaces, for example `androidx.core.util.Consumer`, do not
have it.

For an interface in a referenced binding assembly, the generator does the same
check on the bound C# interface. The abstract method must not be bound as a C#
property.

A generic interface is supported. Its type parameters bind as
`Java.Lang.Object`, the same as in the bound interface method. For example,
`Consumer<String>` gets `Action<Java.Lang.Object>`, not `Action<string>`.

To remove the delegate overloads for an interface in the binding, set the
attribute to `false` in `Metadata.xml`:

```xml
<attr path="/api/package[@name='com.example']/interface[@name='Callback']" name="functional-interface">false</attr>
```

### Limitations

The parameter must be non-null, for example with `@NonNull`. Many Java
parameters do not have a nullability annotation. They keep the interface
overload only, because `Foo (null)` would otherwise become ambiguous.

`*Listener` interfaces get no delegate overloads. A `setOnXListener` method
already gets a C# event.

An interface with a method whose Kotlin name is mangled, for example
`accept-V5j3Lk8` for a value class parameter, gets no delegate overloads. The
adapter's Java class cannot declare a method with that name.

A `protected` or package-private interface, or an interface nested in one, gets
no delegate overloads. The adapter's Java class is in another package and cannot
implement it.

`java.lang.Runnable` gets no delegate overloads. `Mono.Android.dll` has its own
`Action` overloads for it, for example `Handler.Post (Action)`, and
`Handler.RemoveCallbacks (Action)` only finds the runnables that they create.

`Mono.Android.dll` does not get delegate overloads for its own methods.

A Kotlin interface in a referenced binding assembly is checked like a Java
interface, because the assembly does not keep the Kotlin `fun interface` flag or
the Java `sealed` modifier. With the default `$(JavacSourceVersion)` (1.8), `javac`
accepts the adapter for a `sealed` interface.

The other limitations of [`fun interface`](#fun-interface) also apply.

## Async streams

For methods and properties that return a non-null stream of a type listed
below, the generator adds a `*AsAsyncEnumerable` method next to the existing
bound member. The new method returns `IAsyncEnumerable<T>` and takes an
optional `CancellationToken`.

| Supported return types | What `break` or cancellation stops |
|---|---|
| [`Flow<T>`](#flowt), `SharedFlow<T>`, `StateFlow<T>`, `MutableSharedFlow<T>`, `MutableStateFlow<T>` | The current collection. The adapter waits for its cleanup. |
| [`ReceiveChannel<T>`](#receivechannelt), `Channel<T>` | The channel itself. The adapter does not wait for producer cleanup. |
| [`org.reactivestreams.Publisher<T>`](#reactive-streams), including implementations such as RxJava `Flowable<T>` | Only the current subscription, not the publisher or other subscribers. |

For Kotlin flows and channels, the element type comes from Kotlin metadata.
For a type parameter, `Unit`, or an `in` projection, the element type is
`Java.Lang.Object`.

### `Flow<T>`

Kotlin APIs such as `DataStore.data` return `kotlinx.coroutines.flow.Flow<T>`.
The wrapper collects the flow without requiring the C# caller to implement a
`FlowCollector` or `Continuation`.

<table>
<tr><th>Kotlin library</th><th>C# consumer</th></tr>
<tr><td>

```kotlin
class Flows {
    val names: Flow<String> =
        flowOf("a", "b", "c")

    fun numbers(count: Int): Flow<Int> = flow {
        for (i in 1..count)
            emit(i)
    }
}

// Kotlin caller
flows.numbers(100).collect { i ->
    if (i == 3) cancel()
}
```

</td><td>

```csharp
var flows = new Flows ();

await foreach (var name in flows.NamesAsAsyncEnumerable ())
    Console.WriteLine (name);

using var cts = new CancellationTokenSource ();
await foreach (int i in flows.NumbersAsAsyncEnumerable (100, cts.Token)) {
    if (i == 3)
        break; // or cts.Cancel ()
}
```

</td></tr>
</table>

  * The adapter suspends each call to its collector's `emit` until the
    consumer asks for the next item. It does not change how the source flow
    buffers or conflates values.
  * `emit` resumes on the flow's dispatcher, not on the consumer's thread.
  * `break` stops the current collection. Enumeration waits for the
    collection's `finally` blocks and reports an exception from them.
  * When the token is canceled, the enumeration waits for the flow's `finally`
    blocks, and then throws `OperationCanceledException`.
  * An exception in the flow becomes the matching managed exception, for
    example `Java.Lang.IllegalStateException`.

### `ReceiveChannel<T>`

Kotlin `produce { }` starts a producer and returns a
`kotlinx.coroutines.channels.ReceiveChannel<T>`.

<table>
<tr><th>Kotlin library</th><th>C# consumer</th></tr>
<tr><td>

```kotlin
class Messages {
    fun numbers(count: Int): ReceiveChannel<Int> =
        CoroutineScope(Dispatchers.Default).produce {
            for (i in 1..count)
                send(i)
        }
}
```

</td><td>

```csharp
var messages = new Messages ();
using var cts = new CancellationTokenSource ();
await foreach (int i in messages.NumbersAsAsyncEnumerable (100, cts.Token)) {
    Console.WriteLine (i);
    if (i == 3)
        break;
}
```

</td></tr>
</table>

The internal helper calls `channel.Iterator ()`, awaits the suspend
`iterator.HasNext (continuation)`, and converts `iterator.Next ()`.
A normal channel close ends enumeration. A failed close throws the matching
managed exception after all buffered items have been read.

A channel is hot: its producer can run before enumeration starts. Unlike a
cold flow, enumerating a channel does not start a new producer or replay items.
Use one consumer. Multiple consumers of the same channel compete for items.

Enumeration owns consumption of the returned channel. The helper calls
`channel.Cancel (null)` in `finally`, including on `break`, consumer failure,
normal completion, or cancellation. This discards unread buffered items and
cancels a `produce` producer. Cancellation applies to the whole channel, not
only the enumerator; do not use this adapter when other consumers must keep
the channel open. Canceling the token also cancels a pending receive and
throws `OperationCanceledException`. A pre-canceled token cancels the channel
without reading an item.

### Reactive Streams

Methods and properties that return `org.reactivestreams.Publisher<T>` or an
implementation get the same `*AsAsyncEnumerable (CancellationToken)` API.
This includes RxJava `Flowable<T>` without a separate RxJava adapter. The
binding must include or reference the `Publisher`, `Subscriber`, and
`Subscription` bindings. Kotlin coroutine bindings are not needed.

The adapter subscribes once for each enumeration. It requests one item for
each `MoveNextAsync` and does not request the next item while the C# caller
processes the current item. `onComplete` ends enumeration. `onError` throws
the Java exception after any item already received.

`break`, disposal, and token cancellation call `Subscription.cancel ()` when
the publisher has not terminated. After `onComplete` or `onError`, the
subscription is already terminal. Cancellation before `onSubscribe` also
cancels a subscription that arrives later. A terminal signal ends the
enumeration even if it arrives before `onSubscribe`. This does not cancel the
publisher or other subscriptions. A new enumeration makes a new subscription;
whether it replays items depends on the publisher.

The element type comes from the declared JVM generic signature, followed
through implemented interfaces and base classes. Kotlin metadata refines the
type and nullability when available. Without that metadata, Java boxed
primitives become nullable C# values, for example `Publisher<Integer>` becomes
`IAsyncEnumerable<int?>`. Raw types, lower-bounded wildcards, unresolved type
parameters, and nested generic elements use `Java.Lang.Object`.
If a referenced binding has erased its generic interface arguments, the
wrapper also uses `Java.Lang.Object` rather than guessing the element type.

```csharp
await foreach (var item in service.MessagesAsAsyncEnumerable (cancellationToken)) {
    Console.WriteLine (item);
    if (ShouldStop (item))
        break; // cancels this subscription
}
```

`java.util.concurrent.Flow.Publisher<T>` is a different interface and is not
supported. Push-only types such as RxJava `Observable<T>` and Android
`LiveData<T>` are not supported: this adapter needs explicit demand.

### Generated async stream bindings

Both `NumbersAsAsyncEnumerable` examples generate the same wrapper. The
return type of `Numbers` selects the overload of the internal
`__KotlinCoroutines.AsAsyncEnumerable` helper.

```csharp
public global::System.Collections.Generic.IAsyncEnumerable<int> NumbersAsAsyncEnumerable (int count, global::System.Threading.CancellationToken cancellationToken = default)
{
    return global::__KotlinCoroutines.AsAsyncEnumerable<int> (Numbers (count), __value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value).IntValue (), cancellationToken);
}
```

Kotlin `vararg` parameters become regular C# arrays, so the cancellation
token stays last:

```csharp
public global::System.Collections.Generic.IAsyncEnumerable<int> ValuesAsAsyncEnumerable (int[] values, global::System.Threading.CancellationToken cancellationToken = default)
```

Instance interface members get extension methods. The element type of
`DataStore<T>.data` is a type parameter, so the wrapper uses `Java.Lang.Object`:

```csharp
public static global::System.Collections.Generic.IAsyncEnumerable<global::Java.Lang.Object> DataAsAsyncEnumerable (this Androidx.Datastore.Core.IDataStore self, global::System.Threading.CancellationToken cancellationToken = default)
```

### Async stream limitations

  * Nullable return types, such as `Flow<T>?` and `ReceiveChannel<T>?`, get
    no wrapper.
  * No wrapper is added for overrides, explicit interface implementations, or
    when a member with the `*AsAsyncEnumerable` name already exists.
  * Default interface members get no wrapper when default interface methods
    are disabled.
  * For flows and channels, the binding must reference `Xamarin.Kotlin.StdLib` and
    `Xamarin.KotlinX.Coroutines.Core`. The flow adapter needs `Flow`,
    `FlowCollector`, and `kotlin.Unit`; the channel adapter needs
    `ReceiveChannel` and `ChannelIterator`. Both need the Kotlin coroutine
    types, including `Continuation`.

## `Sequence<T>`

Kotlin APIs can return a lazy `kotlin.sequences.Sequence<T>`, for example
`ViewGroup.children: Sequence<View>` in `androidx.core:core-ktx`. The binding
returns it as `Kotlin.Sequences.ISequence`. The generator makes `ISequence`
implement `IEnumerable<Java.Lang.Object>`, so you can use `foreach` and LINQ
directly on each `ISequence`:

<table>
<tr><th>Kotlin library</th><th>C# consumer</th></tr>
<tr><td>

```kotlin
// androidx.core:core-ktx
val ViewGroup.children: Sequence<View>
    get() = sequence {
        for (index in 0 until childCount)
            yield(getChildAt(index))
    }

// Kotlin caller
for (child in viewGroup.children)
    println(child)
```

</td><td>

```csharp
foreach (View child in ViewGroupKt.GetChildren (viewGroup))
    Console.WriteLine (child);

var firstThree = ViewGroupKt.GetChildren (viewGroup)
    .Cast<View> ()
    .Take (3)
    .ToList ();
```

</td></tr>
</table>

The items are `Java.Lang.Object`, because the binding of `ISequence` has no
type parameter. Convert each item to its C# type:

  * For a class type such as `View`, use a cast: `foreach (View v in seq)` or
    `seq.Cast<View> ()`.
  * For an interface type, use `JavaCast`, because a usual cast can fail:
    `seq.Select (i => i.JavaCast<IMyListener> ())`.
  * For `Int` and the other primitive types, the items are boxed Java values:
    `seq.Cast<Java.Lang.Integer> ().Select (i => i.IntValue ())`.
  * For `String`, the items are `Java.Lang.String`:
    `seq.Select (s => s?.ToString ())`.

### Generated code

The generator adds this to the `ISequence` interface in the
`Xamarin.Kotlin.StdLib` binding (other members are not shown):

```csharp
public partial interface ISequence : IJavaObject, IJavaPeerable, global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object?> {
	Java.Util.IIterator Iterator ();

	global::System.Collections.Generic.IEnumerator<global::Java.Lang.Object?> global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object?>.GetEnumerator ()
	{
		var iterator = Iterator ();
		while (iterator.HasNext)
			yield return iterator.Next ();
	}

	global::System.Collections.IEnumerator global::System.Collections.IEnumerable.GetEnumerator ()
	{
		return ((global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object?>) this).GetEnumerator ();
	}
}
```

The `GetEnumerator` methods are default interface members, so the invoker and
C# classes that implement `ISequence` do not need to change.

### Behavior

  * Items are read lazily, one at a time, while you enumerate. Thus you can
    use `Take` on an infinite sequence.
  * `Current` keeps the item that `MoveNext ()` read. Reading `Current` does
    not advance the Java iterator.
  * A `Sequence` can be enumerated more than one time. Each enumeration calls
    `iterator ()` again. A sequence that can be iterated only once, for example
    one from `constrainOnce ()`, throws `Java.Lang.IllegalStateException` the
    second time.
  * The Java iterator is not disposed when enumeration ends. `iterator ()` can
    return an iterator that the caller owns, for example through Kotlin's
    `Iterator.asSequence ()`; disposing it would make that caller-held iterator
    unusable.

### Limitations

  * This needs a `Xamarin.Kotlin.StdLib` package that was built with this
    version of .NET for Android, or later. An older package has an `ISequence`
    that does not implement `IEnumerable`.
  * The binding must enable default interface methods. They are enabled by
    default.
  * The element type is always `Java.Lang.Object`. The Kotlin metadata for the
    element type of each member is not used.

## `Iterable<T>`

Kotlin `Iterable<T>` and the Kotlin collection types compile to the Java
`java.lang.Iterable<T>` interface. Many Java and Android types implement it
too, for example `java.util.ArrayList`, `java.util.ArrayDeque`,
`android.util.ArraySet`, and `android.text.TextUtils.SimpleStringSplitter`.
`Mono.Android.dll` binds it as `Java.Lang.IIterable`.

The generator gives `java.lang.Iterable` the same `GetEnumerator` members as
[`Sequence<T>`](#sequencet). Thus `Java.Lang.IIterable` implements
`IEnumerable<Java.Lang.Object>`, and you can use `foreach` and LINQ on each
bound type that implements `java.lang.Iterable`:

<table>
<tr><th>Kotlin</th><th>C#</th></tr>
<tr><td>

```kotlin
class Repository {
    val names: Iterable<String> = listOf("a", "b")
}

// Kotlin caller
for (name in Repository().names)
    println(name)
```

</td><td>

```csharp
// Names returns Java.Lang.IIterable.
foreach (var name in new Repository ().Names)
    Console.WriteLine (name);

using var list = new Java.Util.ArrayList ();
list.Add (new Java.Lang.String ("a"));
var count = list.Count ();
```

</td></tr>
</table>

This is in `Mono.Android.dll`, so it does not need a new
`Xamarin.Kotlin.StdLib` package. The items are `Java.Lang.Object`. Convert
them as for [`Sequence<T>`](#sequencet).

A Kotlin or Java method that returns `List`, `Set`, `Collection`, or `Map`
continues to return `IList`, `ICollection`, or `IDictionary`, as before.

### Limitations

  * A type that implements `ISequence` or `IIterable`, and also another
    `IEnumerable<T>`, for example `ICharSequence` (`IEnumerable<char>`), makes
    `foreach` ambiguous. Cast it to one of the interfaces first.
  * A bound type that implements both `java.lang.Iterable` and
    `kotlin.sequences.Sequence` gets two default `GetEnumerator` members, and
    the binding fails with error CS8705. Add a `partial` class with explicit
    `IEnumerable<Java.Lang.Object>.GetEnumerator ()` and
    `IEnumerable.GetEnumerator ()` members to the binding project.
  * Overload resolution can select a different method for a bound collection
    type. For example, `string.Join (",", javaArrayList)` now joins the items,
    because it selects the `IEnumerable<T>` overload, not the
    `params object[]` overload.
  * Types that can be iterated only once, for example
    `java.nio.file.DirectoryStream`, throw `Java.Lang.IllegalStateException`
    when you enumerate them the second time.

## Annotations

### Example

Kotlin library:

```kotlin
@RequiresOptIn (message = "The sum API is experimental.")
@Retention (AnnotationRetention.BINARY)
@Target (AnnotationTarget.FUNCTION, AnnotationTarget.PROPERTY)
annotation class ExperimentalSumApi

@RequiresOptIn (message = "The other API is experimental.")
annotation class ExperimentalOtherApi

@Deprecated ("Use sum.")
fun warningSum (a: Int, b: Int): Int = a + b

@Deprecated ("Use sum.", level = DeprecationLevel.ERROR)
fun errorSum (a: Int, b: Int): Int = a + b

@Deprecated ("Use sum.", level = DeprecationLevel.HIDDEN)
fun hiddenSum (a: Int, b: Int): Int = a + b

@ExperimentalSumApi
fun experimentalSum (a: Int, b: Int): Int = a + b

@ExperimentalSumApi
@ExperimentalOtherApi
fun experimentalBoth () { }

@ExperimentalSumApi
val experimentalAnswer: Int
    get () = 42
```

Kotlin and C# callers side by side:

| Kotlin | C# |
|---|---|
| `warningSum (1, 2) // warning` | `Annotations.WarningSum (1, 2); // warning CS0618` |
| `errorSum (1, 2) // error` | `Annotations.ErrorSum (1, 2); // error CS0619` |
| `hiddenSum (1, 2) // error: unresolved` | `Annotations.HiddenSum (1, 2); // error CS0117: not bound` |
| `experimentalSum (1, 2) // error: opt-in required` | `Annotations.ExperimentalSum (1, 2); // error ExperimentalSumApi` |
| `@OptIn (ExperimentalSumApi::class)` | `#pragma warning disable ExperimentalSumApi` or `<NoWarn>$(NoWarn);ExperimentalSumApi</NoWarn>` |
| `@OptIn (ExperimentalSumApi::class, ExperimentalOtherApi::class)` | `#pragma warning disable ExperimentalOtherApi_AND_ExperimentalSumApi` |

The generated C# binding (method bodies removed):

```csharp
#pragma warning disable ExperimentalSumApi
// ...
public sealed partial class Annotations : global::Java.Lang.Object {

	[global::System.Diagnostics.CodeAnalysis.Experimental ("ExperimentalSumApi", Message = @"The sum API is experimental.")]
	public static int ExperimentalAnswer {
		[Register ("getExperimentalAnswer", "()I", "")]
		get { ... }
	}

	[global::System.Obsolete (@"Use sum.", error: true)]
	[Register ("errorSum", "(II)I", "")]
	public static int ErrorSum (int a, int b) { ... }

	[global::System.Diagnostics.CodeAnalysis.Experimental ("ExperimentalSumApi", Message = @"The sum API is experimental.")]
	[Register ("experimentalSum", "(II)I", "")]
	public static int ExperimentalSum (int a, int b) { ... }

	[global::System.Obsolete (@"Use sum.")]
	[Register ("warningSum", "(II)I", "")]
	public static int WarningSum (int a, int b) { ... }
}
```

`#pragma warning disable` cannot disable CS0619. To call an error-level
member, call it from a member that is `[Obsolete]`:

```csharp
[Obsolete]
static int CallErrorSum () => Annotations.ErrorSum (1, 2);
```

### `@Deprecated`

Kotlin `@Deprecated` has a `level`. The generator maps it like this:

| Kotlin | C# |
|---|---|
| `@Deprecated ("Use b()")` (`level = WARNING`) | `[Obsolete ("Use b()")]` |
| `@Deprecated ("Use b()", level = DeprecationLevel.ERROR)` | `[Obsolete ("Use b()", error: true)]` |
| `@Deprecated ("Use b()", level = DeprecationLevel.HIDDEN)` | Not bound |

kotlinc also writes the JVM `Deprecated` attribute, so the warning level
worked before. `class-parse` now writes the Kotlin message and
`kotlin-deprecated-level="ERROR"` (or `"HIDDEN"`) to `api.xml`. For a
property, the annotation is on the synthetic `get<Name>$annotations ()`
method, and `class-parse` reads it from there.

kotlinc marks `HIDDEN` members as `synthetic` in the bytecode. Kotlin callers
cannot use them, and the generator does not bind synthetic members. They stay
unbound, so C# callers cannot use them either.

If an `ERROR` or `HIDDEN` method with a `-deprecated_` JVM name appears in
`api.xml` and has the same C# signature as a non-error-deprecated method,
the generator keeps the replacement. Deprecated overloads with distinct
signatures are not removed by this rule.

`error: true` is used on methods, constructors, properties, and overrides.
Types and the generated `n_*` callbacks keep `[Obsolete]` without
`error: true`, so that a derived class or a callback still compiles.

### Opt-in markers

A Kotlin opt-in marker is an annotation class that has `@RequiresOptIn`, for
example `@ExperimentalCoroutinesApi`. Kotlin callers must opt in before they
use an API that has the marker. The generator adds
[`[Experimental]`](https://learn.microsoft.com/dotnet/api/system.diagnostics.codeanalysis.experimentalattribute)
to these types and members (see the example above).

  * For one marker, the diagnostic ID is the simple name of its annotation
    class, which Kotlin developers know and is a legal C# identifier.
  * If an API has multiple markers, their simple names are sorted and joined
    with `_AND_` to form one diagnostic ID. The `Message` lists each marker's
    message. For example, `ExperimentalSumApi` and `ExperimentalOtherApi`
    become `ExperimentalOtherApi_AND_ExperimentalSumApi`.
  * C# code that uses the API gets an error with the ID. To opt in, add the ID
    to `<NoWarn/>` or use `#pragma warning disable <ID>`.
  * Each generated `.cs` file starts with `#pragma warning disable` for the IDs
    from the binding and its referenced assemblies. These directives do not
    suppress diagnostics in handwritten C# code.

`class-parse` finds the markers in the input `.jar` files and in the
`--reference` `.jar` files. For example, a binding of a library that uses
`@ExperimentalCoroutinesApi` must reference `kotlinx-coroutines-core`.

#### Java libraries

Java libraries use `@androidx.annotation.RequiresOptIn` (from
`androidx.annotation:annotation-experimental`) for the same purpose, for
example CameraX `@ExperimentalGetImage`. The generator uses the same rules for
these markers. A marker can be on a Java class, interface, method,
constructor, or field. A marker on a package (in `package-info.java`) applies
to each type in the package, because C# has no attribute for a namespace.

Java library:

```java
@RequiresOptIn
@Retention(RetentionPolicy.CLASS)
@Target({ElementType.TYPE, ElementType.METHOD, ElementType.CONSTRUCTOR, ElementType.FIELD, ElementType.PACKAGE})
public @interface ExperimentalJavaApi {
}

public final class JavaOptIn {
    @ExperimentalJavaApi
    public static final int EXPERIMENTAL_CONSTANT = 42;

    @ExperimentalJavaApi
    public final int value;

    @ExperimentalJavaApi
    public JavaOptIn(int value) { this.value = value; }

    @ExperimentalJavaApi
    public static int experimentalSum(int a, int b) { return a + b; }
}

// package-info.java
@ExperimentalJavaApi
package net.dot.android.test.optin.pkg;

// PackageOptIn.java
package net.dot.android.test.optin.pkg;
public final class PackageOptIn {
    public static int answer() { return 42; }
}
```

| Java | C# |
|---|---|
| `JavaOptIn.experimentalSum(1, 2) // lint error: opt-in required` | `JavaOptIn.ExperimentalSum (1, 2); // error ExperimentalJavaApi` |
| `new JavaOptIn(7)` | `new JavaOptIn (7); // error ExperimentalJavaApi` |
| `JavaOptIn.EXPERIMENTAL_CONSTANT` | `JavaOptIn.ExperimentalConstant; // error ExperimentalJavaApi` |
| `PackageOptIn.answer()` | `PackageOptIn.Answer (); // error ExperimentalJavaApi` |
| `@OptIn(markerClass = ExperimentalJavaApi.class)` | `#pragma warning disable ExperimentalJavaApi` or `<NoWarn>$(NoWarn);ExperimentalJavaApi</NoWarn>` |

The generated C# (method bodies removed):

```csharp
public sealed partial class JavaOptIn : Java.Lang.Object {
	[Register ("EXPERIMENTAL_CONSTANT")]
	[global::System.Diagnostics.CodeAnalysis.Experimental ("ExperimentalJavaApi")]
	public const int ExperimentalConstant = (int) 42;

	[Register ("value")]
	[global::System.Diagnostics.CodeAnalysis.Experimental ("ExperimentalJavaApi")]
	public int Value { get { ... } set { ... } }

	[Register (".ctor", "(I)V", "")]
	[global::System.Diagnostics.CodeAnalysis.Experimental ("ExperimentalJavaApi")]
	public JavaOptIn (int p0) { ... }

	[global::System.Diagnostics.CodeAnalysis.Experimental ("ExperimentalJavaApi")]
	[Register ("experimentalSum", "(II)I", "")]
	public static int ExperimentalSum (int p0, int p1) { ... }
}

[global::System.Diagnostics.CodeAnalysis.Experimental ("ExperimentalJavaApi")]
[global::Android.Runtime.Register ("net/dot/android/test/optin/pkg/PackageOptIn", DoNotGenerateAcw=true)]
public sealed partial class PackageOptIn : Java.Lang.Object { ... }
```

`@androidx.annotation.RequiresOptIn` has no message, so `[Experimental]` has
no `Message`.

Copies of a marked member also get `[Experimental]`: an interface constant
in the `InterfaceConsts` class of an implementing type, the class that holds
the constants and static methods of a marked interface, and an enum member
that replaces a marked Java constant. A copied constant also gets the marker
of its interface, because the implementing type can be in an unmarked package.

### Limitations

  * Markers on Kotlin `const val` and `@JvmField` properties are not read,
    because Kotlin stores property annotations on a synthetic method, not on
    the field.
  * C# reports a marker on a type only where the code uses the type name.
    For example, `var x = Factory.Create (); x.Run ();` gets no diagnostic
    when only the type of `x` has the marker.
  * Code in the `Additions` folder of the binding project, and other binding
    projects that use an experimental type, must opt in with `<NoWarn/>`.
  * Two libraries can have markers with the same simple name. They then share
    one diagnostic ID.
