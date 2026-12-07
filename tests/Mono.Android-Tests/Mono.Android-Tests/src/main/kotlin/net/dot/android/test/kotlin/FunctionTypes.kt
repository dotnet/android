package net.dot.android.test.kotlin

class Lambdas {
    fun run(action: () -> Unit) = action()

    fun map(value: Int, transform: (Int, String?) -> String): String = transform(value, "x")

    fun build(block: StringBuilder.() -> Unit): String = StringBuilder().apply(block).toString()
}
