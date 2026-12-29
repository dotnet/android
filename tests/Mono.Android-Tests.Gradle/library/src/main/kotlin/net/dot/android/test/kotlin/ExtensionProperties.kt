@file:JvmName("ExtensionProperties")

package net.dot.android.test.kotlin

val Greeter.shout: String
    get() = name.uppercase()

val Greeter?.isAnonymous: Boolean
    get() = this == null

val Meters.centimeters: Double
    get() = value * 100
