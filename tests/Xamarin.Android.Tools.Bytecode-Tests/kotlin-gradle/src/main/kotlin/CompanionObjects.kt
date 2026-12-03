package xat.bytecode.tests

import xat.bytecode.tests.a.Widget as WidgetA
import xat.bytecode.tests.b.Widget as WidgetB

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

class AccessorNameCollision {
    companion object {
        fun __Companion(): Int = 0
    }
}

class AccessorParameterCollision {
    companion object {
        fun create(__Companion: Int): Int = __Companion
    }
}

class AccessorTypeNameCollision {
    companion object {
        fun create(AccessorTypeNameCollision: Int): Int = AccessorTypeNameCollision
    }
}

class InlineCompanionHost {
    companion object {
        fun accept(color: MyColor): Int = 0
        fun accept(color: MyColor?): Int = 1
    }
}

class NamespaceCompanionHost {
    companion object {
        fun choose(widget: WidgetA): Int = 0
        fun choose(widget: WidgetB): Int = 1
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

open class InstanceAndCompanionBase {
    open fun parse(): Int = 0

    companion object {
        fun parse(): Int = 1
    }
}

class InstanceAndCompanionDerived : InstanceAndCompanionBase() {
    companion object {
        fun parse(): Int = 2
    }
}

open class AbstractMethodCompanionBase {
    companion object {
        fun parse(): Int = 0
    }
}

abstract class AbstractMethodCompanionMiddle : AbstractMethodCompanionBase() {
    abstract fun parse(): Int
}

abstract class AbstractMethodCompanionDerived : AbstractMethodCompanionMiddle() {
    companion object {
        fun parse(): Int = 1
    }
}

abstract class AbstractPropertyBase {
    abstract val count: Int
}

abstract class AbstractPropertyMiddle : AbstractPropertyBase() {
    companion object {
        val count: Int = 1
    }
}

abstract class AbstractPropertyDerived : AbstractPropertyMiddle() {
    companion object {
        val count: Int = 2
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
