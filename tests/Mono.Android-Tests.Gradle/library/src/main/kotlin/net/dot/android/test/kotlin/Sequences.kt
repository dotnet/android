package net.dot.android.test.kotlin

class Sequences {
    val names: Sequence<String> = sequenceOf("a", "b", "c")

    fun once(): Sequence<Int> = sequenceOf(1, 2).constrainOnce()
}
