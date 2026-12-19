# Java library bindings

This document is for binding authors and app developers who use bindings of
Java libraries. It tells how the binding generator changes some Java language
features into C# API. For Kotlin libraries, see
[Kotlin library bindings](KotlinBindings.md).

## Records

A Java [record][records] (Java 16) is a final class with one accessor method
for each record component. The accessor has the component name, for example
`x()`, not `getX()`. The binding makes a C# property for each accessor, and it
adds a `Deconstruct` method, so C# can use tuple deconstruction and positional
patterns.

<table>
<thead><tr><th>Java</th><th>C#</th></tr></thead>
<tbody><tr>
<td>

```java
public record Point(int x, String label) { }

Point point = new Point(1, "one");
int x = point.x();

if (point instanceof Point(int px, String plabel))
    System.out.println(plabel);
```

</td>
<td>

```csharp
var point = new Point (1, "one");
int x = point.X;

var (px, plabel) = point;
if (point is (1, "one"))
    Console.WriteLine (plabel);
```

</td>
</tr></tbody>
</table>

`class-parse` reads the `Record` attribute of the `.class` file and writes the
component names to `api.xml`:

```xml
<class name="Point" extends="java.lang.Record" final="true" record-components="x,label" ...>
```

The generator output for `Point` (from `obj/*/generated/src/Com.Example.Point.cs`,
with the comments and the constructor removed):

```csharp
public sealed partial class Point : global::Java.Lang.Record {
	public string Label {
		[Register ("label", "()Ljava/lang/String;", "")]
		get {
			const string __id = "label.()Ljava/lang/String;";
			unsafe {
				var __rm = _members.InstanceMethods.InvokeAbstractObjectMethod (__id, this, null);
				return JNIEnv.GetString (__rm.Handle, JniHandleOwnership.TransferLocalRef);
			}
		}
	}

	public int X {
		[Register ("x", "()I", "")]
		get {
			const string __id = "x.()I";
			unsafe {
				var __rm = _members.InstanceMethods.InvokeAbstractInt32Method (__id, this, null);
				return __rm;
			}
		}
	}

	// Java record: returns the values of the record components.
	public void Deconstruct (out int x, out string label)
	{
		x = this.X;
		label = this.Label;
	}
}
```

The property getter calls the Java accessor, so an accessor that the record
body overrides is also used.

An accessor stays a method, with the name it had before, when:

  * The component is an array, like other Java getters that return arrays.
  * An implemented interface has a member with the same name, for example
    `name()` of `record Person(String name) implements Named`, where
    `interface Named { String name(); }`. The interface member is a method, so
    the class must have a method too.
  * The property name is the same as the class name, a nested type name,
    `Handle`, or a `System.Object` method name such as `Equals`.

`Deconstruct` then calls the method, for example `values = this.Values ();`.

A record without components gets no `Deconstruct`. No `Deconstruct` is
generated when a component accessor is missing or not public, when the
parameter names (C# keywords get a `_` suffix) are not valid or are the same,
or when the class already has a member named `Deconstruct`. A `setX()` method
of a record stays a method, so the record property has no setter. A component
with a getter name, for example `isEnabled` or `getValue`, is the exception: it
pairs with `setEnabled()` or `setValue()` like other Java getters, for example to
implement an interface property.
`Deconstruct` gets the combined platform availability of the class and its
accessors, like [Kotlin data classes](KotlinBindings.md#data-classes).

The `equals()`, `hashCode()`, and `toString()` methods bind as before.

To keep the old `X()` methods, remove the `record-components` attribute in
`Metadata.xml`:

```xml
<attr path="/api/package[@name='com.example']/class[@name='Point']" name="record-components"></attr>
```

To bind an `<AndroidJavaSource/>` record with `Bind="true"`, set
`$(JavacSourceVersion)` and `$(JavacTargetVersion)` to `17` or later.

## Optional return values

A method that returns [`java.util.Optional<T>`][optional] gets an additional
`*OrNull` method. The original method still returns `Java.Util.Optional`.
The additional method returns the mapped element type, or `null` when the
optional is empty. A Java method that returns `null` instead of an optional
also produces `null`.

<table>
<thead><tr><th>Java</th><th>C#</th></tr></thead>
<tbody><tr>
<td>

```java
public Optional<String> name() {
    return Optional.of("name");
}

public OptionalInt count() {
    return OptionalInt.empty();
}

Optional<String> name = values.name();
String text = name.isPresent() ? name.get() : null;
```

</td>
<td>

```csharp
string? text = values.NameOrNull ();
int? count = values.CountOrNull ();

// The original API is still available.
Java.Util.Optional name = values.Name ();
```

</td>
</tr></tbody>
</table>

`OptionalInt`, `OptionalLong`, and `OptionalDouble` return `int?`, `long?`,
and `double?`. For `Optional<T>`, the element comes from the Java generic
signature. For example, `Optional<String>` returns `string?`, and
`Optional<MyType>` returns `MyType?`. A raw optional, an unbounded or
lower-bounded wildcard, or an erased type parameter uses `Java.Lang.Object?`.
Arrays of interface types and collections whose elements require a stream or
XML reader adapter also fall back to `Java.Lang.Object?`. A direct
`Optional<InputStream>` still returns `Stream?`.
Reference-type `?` annotations are emitted when nullable reference types are
enabled.

These members are generated for library bindings and the Android platform
bindings, except for methods of the Optional types themselves. The new members
require at least Android API 24 and keep any higher API-level requirement,
removal, or deprecation of the original method. Public interfaces get
extension methods for instance methods. If the element type is not publicly
accessible, the wrapper returns `Java.Lang.Object?`. Properties are unchanged.
An override uses the inherited wrapper. A wrapper is not added if it could
redirect a call to an inherited method with the same name and an overlapping
argument count, including overloads from Kotlin default arguments. A wrapper is
also omitted if it would hide another existing member or need an extension
class whose name is used by a bound or generated type.

For `name()` above, the generated method with nullable reference types enabled
is:

```csharp
public string? NameOrNull ()
{
	var __optional = this.Name ();
	if (__optional == null || !__optional.IsPresent)
		return null;
	var __value = global::__JavaOptional.GetValue (__optional);
	try {
		return JNIEnv.GetString (__value.Handle, JniHandleOwnership.DoNotTransfer);
	} finally {
		global::Java.Interop.JniObjectReference.Dispose (ref __value);
	}
}
```

The generated internal `__JavaOptional` helper invokes
`get.()Ljava/lang/Object;` through `JniPeerMembers` and keeps the optional
alive through that call. The wrapper converts and releases the returned JNI
local reference. It does not dispose the optional or the returned managed
object. Primitive optionals use their bound `AsInt`, `AsLong`, or `AsDouble`
property after checking `IsPresent`; they do not need the helper.

[records]: https://docs.oracle.com/en/java/javase/17/language/records.html
[optional]: https://developer.android.com/reference/java/util/Optional
