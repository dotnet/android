package net.dot.android.test.kotlin

import java.util.concurrent.CountDownLatch
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.withContext

// Kotlin flows, enumerated from C# with the generated `*AsAsyncEnumerable` members.
class Flows {
    @Volatile var emitted = 0
    @Volatile var stopped = false
    @Volatile var cleanupFinished = false

    private val cleanupStarted = CountDownLatch(1)
    private val cleanupGate = CountDownLatch(1)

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

    fun slowCleanup(): Flow<Int> = flow {
        try {
            emit(1)
        } finally {
            withContext(NonCancellable) {
                cleanupStarted.countDown()
                cleanupGate.await()
            }
            cleanupFinished = true
        }
    }.flowOn(Dispatchers.Default)

    fun cleanupFails(): Flow<Int> = flow {
        try {
            emit(1)
        } finally {
            throw IllegalStateException("cleanup failed")
        }
    }

    fun awaitCleanupStarted() {
        cleanupStarted.await()
    }

    fun releaseCleanup() {
        cleanupGate.countDown()
    }
}
