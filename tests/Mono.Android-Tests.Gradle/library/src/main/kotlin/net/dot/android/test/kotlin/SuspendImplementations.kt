package net.dot.android.test.kotlin

import kotlinx.coroutines.Job
import kotlinx.coroutines.coroutineScope
import kotlin.coroutines.coroutineContext

interface SuspendSource {
    val label: String
    fun reset()
    suspend fun load(id: String): String?
    suspend fun save()
}

class SuspendImplementations {
    @Volatile
    private var current: Job? = null

    suspend fun load(source: SuspendSource, id: String): String? = coroutineScope {
        current = coroutineContext[Job]
        try {
            source.load(id)
        } finally {
            current = null
        }
    }

    suspend fun save(source: SuspendSource): String {
        source.reset()
        source.save()
        return source.label
    }

    fun cancelCurrent() {
        current?.cancel()
    }
}
