@file:JvmName("DataClasses")

package net.dot.android.test.kotlin

data class Point(val x: Int, val label: String?)

// `length` is a value class, so the JVM name of `component2` is mangled.
data class Segment(val start: Point, val length: Meters)

fun segment(start: Point, length: Meters): Segment = Segment(start, length)
