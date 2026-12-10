package net.dot.android.test.kotlin

import kotlinx.coroutines.Job
import kotlinx.coroutines.coroutineScope
import kotlin.coroutines.coroutineContext

class AsyncLambdas {
    @Volatile
    private var current: Job? = null

    suspend fun map(value: Int, block: suspend (Int) -> String): String = block(value)

    suspend fun run(block: suspend () -> Unit): String = coroutineScope {
        current = coroutineContext[Job]
        try {
            block()
            "done"
        } finally {
            current = null
        }
    }

    fun cancelCurrent() {
        current?.cancel()
    }
}
