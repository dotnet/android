package xat.bytecode.tests

class AsyncLambdas {
    suspend fun map(block: suspend (Int) -> String): String = block(42)
    suspend fun run(block: suspend () -> Unit) = block()
}
