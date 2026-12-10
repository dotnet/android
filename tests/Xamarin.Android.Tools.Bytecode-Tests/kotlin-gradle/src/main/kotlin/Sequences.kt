package xat.bytecode.tests

import java.util.stream.Stream

class Sequences {
    val names: Sequence<String> = sequenceOf("a", "b")
    fun numbers(count: Int): Sequence<Int> = generateSequence(1) { it + 1 }.take(count)
    fun maybeNumbers(): Sequence<Int>? = null
    fun lines(): Stream<String?> = Stream.of("a", null)
}
