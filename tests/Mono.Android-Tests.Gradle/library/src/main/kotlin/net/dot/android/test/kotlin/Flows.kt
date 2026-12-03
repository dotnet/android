package net.dot.android.test.kotlin

import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.flow.flowOf

// Kotlin flows, enumerated from C# with the generated `*AsAsyncEnumerable` members.
class Flows {
    @Volatile var emitted = 0
    @Volatile var stopped = false

    val names: Flow<String> = flowOf("a", "b", "c")

    fun numbers(count: Int): Flow<Int> = flow {
        stopped = false
        try {
            for (i in 1..count) {
                emitted = i
                emit(i)
            }
        } finally {
            stopped = true
        }
    }

    fun failing(message: String): Flow<Int> = flow {
        emit(1)
        throw IllegalStateException(message)
    }
}
