package xat.bytecode.tests

class ExtensionTarget {
    fun shadowed(): Int = 1
}

class ExtensionsKtExtensions

fun ExtensionTarget.bar(x: Int): Int = x
fun ExtensionTarget?.describe(): String = ""
fun UInt.describeUnsigned(): String = toString()
@OptIn(ExperimentalUnsignedTypes::class)
fun UIntArray.unsignedLength(): Int = size
suspend fun UInt.loadUnsigned(): Int = toInt()
var UInt.unsignedLabel: String
    get() = toString()
    set(value) { }
fun MyColor.lighten(): MyColor = this
var ExtensionTarget.label: String
    get() = ""
    set(value) {}
fun <T> T.generic(): T = this
@Suppress("EXTENSION_SHADOWED_BY_MEMBER")
fun ExtensionTarget.shadowed(): Int = 2
suspend fun ExtensionTarget.load(): Int = 1
fun notExtension(target: ExtensionTarget): Int = 0

@JvmField
val clash: String = ""
fun getClash(): String? = null
