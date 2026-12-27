package net.dot.android.test.kotlin

import kotlinx.coroutines.Job
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.flow.single
import kotlin.coroutines.coroutineContext

class AsyncLambdas {
    @Volatile
    private var current: Job? = null

    suspend fun map(value: Int, block: suspend (Int) -> String): String = block(value)

    suspend fun combine(block: suspend (Int) -> String): String =
        combine(flowOf(1), flowOf(2)) { first, second -> block(first + second) }.single()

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
