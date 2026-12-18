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

class ISourceAsync {
    interface Source {
        suspend fun load(): String
    }
}

class IOuterSourceAsync {
    interface Outer {
        interface Source {
            suspend fun load(): String
        }
    }
}

class WorkerContainer {
    fun iWorkerAsync(): String = ""

    interface Worker {
        suspend fun load(): String
    }
}

class SuspendWorkerMethodContainer {
    suspend fun iWorker(): String = ""

    interface Worker {
        suspend fun load(): String
    }
}

interface SuspendWorkerMethodContract {
    suspend fun iWorker(): String
}

abstract class SuspendWorkerInheritedMethodContainer : SuspendWorkerMethodContract {
    interface Worker {
        suspend fun load(): String
    }
}

class SuspendWorkerCompanionContainer {
    companion object {
        fun iWorkerAsync(): String = ""
    }

    interface Worker {
        suspend fun load(): String
    }
}

interface PublicSuspendResult {
    fun onResult(value: String)
}

interface HiddenSuspendResult : PublicSuspendResult

interface SuspendResultLeaf : HiddenSuspendResult {
    suspend fun load(): String
}

interface GenericSuspendResult<T> {
    fun onResult(value: T)
}

interface HiddenGenericSuspendResult : GenericSuspendResult<String>

interface SuspendGenericResultLeaf : HiddenGenericSuspendResult {
    suspend fun load(): String
}

interface ChildAsyncName {
    fun iChildAsync(): String
}

interface NestedAsyncTypeBase : ChildAsyncName {
    interface Child {
        suspend fun load(): String
    }
}

interface NestedAsyncTypeDerived : NestedAsyncTypeBase
