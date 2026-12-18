package xat.bytecode.tests

class PropertyTarget {
    val shadowed: Int = 1
    val text: CharSequence = ""
}

interface PropertyShape

var PropertyTarget.label: String
    get() = ""
    set(value) {}
val PropertyTarget.size: Int
    get() = 1
var PropertyTarget.isEnabled: Boolean
    get() = true
    set(value) {}
var PropertyTarget.title: String
    get() = ""
    private set(value) {}
var PropertyTarget.empty: Boolean
    get() = false
    set(value) {}
@get:JvmName("getNullableEmpty")
val PropertyTarget?.empty: Boolean
    get() = false
@Suppress("EXTENSION_SHADOWED_BY_MEMBER")
val MemberLength.rounded: Int
    get() = -1
val SuspendFunctions.getIntAsync: Int
    get() = 0
val Int.toString: String
    get() = "$this"
val String.empty: Boolean
    get() = isEmpty()
val PropertyTarget.propertyTarget: Int
    get() = 0
val PropertyTarget?.nameOrEmpty: String
    get() = ""
val PropertyShape.area: Int
    get() = 0
val PropertyShape.handle: String
    get() = ""
val CharSequence.handle: String
    get() = ""
val PropertyShape.isReady: Boolean
    get() = true
val PropertyTarget.isReady: Boolean
    get() = true
val MyColor.brightness: Int
    get() = 0
val MyColor.getType: String
    get() = ""
val MyColor?.hasValue: Boolean
    get() = this == null
var UInt.unsignedText: String
    get() = ""
    set(value) {}
val <T> List<T>.second: T
    get() = this[1]
val String?.length: Int
    get() = this?.length ?: 0
val Array<String>.length: Int
    get() = size
val List<String>.count: Int
    get() = size
val java.io.InputStream.length: Long
    get() = 0L
val PropertyTarget.textFormatted: Int
    get() = 0
val PropertyTarget.handle: String
    get() = ""
@Suppress("EXTENSION_SHADOWED_BY_MEMBER")
val PropertyTarget.shadowed: Int
    get() = 2
val PropertyTarget.count: Int
    get() = 0
fun PropertyTarget.count(): Int = 0
var PropertyTarget.oldName: String
    get() = ""
    @Deprecated("Use label", level = DeprecationLevel.ERROR)
    set(value) {}
