@file:JvmName("Greeters")

package net.dot.android.test.kotlin

class Greeter(val name: String) {
    var tag: String = ""
}

fun Greeter.greet(greeting: String): String = "$greeting, $name"

fun Greeter?.nameOrEmpty(): String = this?.name ?: ""

fun UInt.describeUnsigned(): String = toString()

@OptIn(ExperimentalUnsignedTypes::class)
fun UIntArray.incrementFirst() {
    this[0] += 1u
}

var UInt.unsignedLabel: String
    get() = toString()
    set(value) { }

var Greeter.label: String
    get() = tag
    set(value) {
        tag = value
    }
