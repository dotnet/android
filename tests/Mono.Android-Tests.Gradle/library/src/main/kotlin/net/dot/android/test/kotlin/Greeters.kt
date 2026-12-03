@file:JvmName("Greeters")

package net.dot.android.test.kotlin

class Greeter(val name: String) {
    var tag: String = ""
}

fun Greeter.greet(greeting: String): String = "$greeting, $name"

fun Greeter?.nameOrEmpty(): String = this?.name ?: ""

var Greeter.label: String
    get() = tag
    set(value) {
        tag = value
    }
