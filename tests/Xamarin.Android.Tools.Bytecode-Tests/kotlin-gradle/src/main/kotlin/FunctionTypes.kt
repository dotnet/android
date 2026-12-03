package xat.bytecode.tests

class FunctionTypes {
    fun run(action: () -> Unit) = action()
    fun map(value: Int, transform: (Int, String?) -> String): String = transform(value, null)
    fun withReceiver(block: StringBuilder.() -> Unit) = StringBuilder().block()
    fun <T> generic(value: T, block: (T) -> T): T = block(value)
    fun optional(action: (() -> Unit)?) = action?.invoke()
    suspend fun edit(transform: suspend (Long) -> Boolean): Boolean = transform(1L)
}

interface FunctionCallback {
    fun call(block: (Int) -> Unit)
}