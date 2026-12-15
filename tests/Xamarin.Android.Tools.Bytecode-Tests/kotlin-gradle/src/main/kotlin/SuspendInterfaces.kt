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

interface ShadowedAsyncNameSource {
    suspend fun load(LoadAsync: String): String?
}

interface WorkerMethods {
    suspend fun iWorker(): String?
}

interface Worker : WorkerMethods

interface ReservedMethodName {
    suspend fun `return`(): String?
}

interface SuspendRoot {
    suspend fun load(): String?
    fun reset()
}

interface SuspendLeft : SuspendRoot

interface SuspendMiddle : SuspendRoot {
    override suspend fun load(): String? = "right"
    override fun reset() {}
}

interface SuspendRight : SuspendMiddle

interface SuspendDiamond : SuspendLeft, SuspendRight {
    suspend fun ready(): Boolean
}
