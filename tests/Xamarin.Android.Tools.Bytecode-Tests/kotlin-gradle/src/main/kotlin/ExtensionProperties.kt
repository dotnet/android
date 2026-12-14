package xat.bytecode.tests

class PropertyTarget {
    val shadowed: Int = 1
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
val PropertyTarget.empty: Boolean
    get() = false
@get:JvmName("getNullableEmpty")
val PropertyTarget?.empty: Boolean
    get() = false
val PropertyTarget.propertyTarget: Int
    get() = 0
val PropertyTarget?.nameOrEmpty: String
    get() = ""
val PropertyShape.area: Int
    get() = 0
val PropertyShape.isReady: Boolean
    get() = true
val PropertyTarget.isReady: Boolean
    get() = true
val MyColor.brightness: Int
    get() = 0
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
