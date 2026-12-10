package net.dot.android.test.kotlin

class Sequences {
    val names: Sequence<String> = sequenceOf("a", "b", "c")

    // Infinite, so callers must enumerate lazily.
    fun numbers(start: Int): Sequence<Int> = generateSequence(start) { it + 1 }

    fun once(): Sequence<Int> = sequenceOf(1, 2).constrainOnce()
}
