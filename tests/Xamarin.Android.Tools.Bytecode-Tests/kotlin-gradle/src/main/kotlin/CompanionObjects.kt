package xat.bytecode.tests

class CompanionHost {
    // Not hidden by the companion's `create(Int)`.
    fun create(): Int = 0

    companion object {
        const val CONSTANT = 1
        fun create(value: Int): CompanionHost = CompanionHost()
        val name: String = "name"
        var count: Int = 0
        @JvmStatic fun jvmStatic(): Int = 0
    }
}

class NamedCompanionHost {
    companion object Factory {
        fun make(): NamedCompanionHost = NamedCompanionHost()
    }
}

open class CompanionBase {
    companion object {
        fun parse(): Int = 0
    }
}

// The forwarder hides `CompanionBase.Parse ()`.
class CompanionDerived : CompanionBase() {
    companion object {
        fun parse(): Int = 1
    }
}

interface CompanionInterface {
    companion object {
        fun helper(): Int = 0
    }
}

object Singleton {
    fun work(): Int = 0
    val value: String = "value"
    @JvmStatic fun direct(): Int = 0
}
