@file:JvmName("ValueClassLists")

package net.dot.android.test.kotlin

fun echoLengths(values: List<Meters>?): List<Meters>? = values

fun firstLength(values: List<Meters>): Meters = values[0]
