package xat.bytecode.tests

interface SuspendSource {
    val label: String
    fun reset()
    override fun toString(): String
    suspend fun load(id: String): String?
    suspend fun count(cancellationToken: Int): Int
    suspend fun save()
    suspend fun read(buffer: ByteArray): Int
}

interface DerivedSuspendSource : SuspendSource {
    override suspend fun load(id: String): String?
    suspend fun ready(): Boolean
}

interface AsyncNamedSource : SuspendSource {
    val loadAsync: String
}
