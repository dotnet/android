package net.dot.android.test.kotlin

interface NamedSource {
    val sourceName: String
}

interface DefaultNamedSuspendSource : NamedSource {
    override val sourceName: String get() = "default"
    suspend fun load(): String?
}

interface ResultCallback<T> {
    fun onResult(result: T)
}

interface GenericBaseSuspendSource : ResultCallback<String> {
    suspend fun load(): String?
}

interface DelayedSuspendSource : java.util.concurrent.Delayed {
    suspend fun load(): String?
}
