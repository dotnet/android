package net.dot.android.test.kotlin

class Vec(val x: Int, val y: Int) {
    operator fun plus(other: Vec) = Vec(x + other.x, y + other.y)
    operator fun times(factor: Int) = Vec(x * factor, y * factor)
    operator fun unaryMinus() = Vec(-x, -y)
    operator fun not() = x == 0 && y == 0
    operator fun compareTo(other: Vec) = (x * x + y * y).compareTo(other.x * other.x + other.y * other.y)

    private val tags = arrayOfNulls<String>(2)
    operator fun get(index: Int): String? = tags[index]
    operator fun set(index: Int, value: String?) { tags[index] = value }
}
