package net.dot.android.test.kotlin

import java.util.OptionalInt

open class OptionalParent {
    fun countOrNull(index: Int = 42): Int = index
}

class OptionalChild : OptionalParent() {
    fun count(): OptionalInt = OptionalInt.empty()
}
