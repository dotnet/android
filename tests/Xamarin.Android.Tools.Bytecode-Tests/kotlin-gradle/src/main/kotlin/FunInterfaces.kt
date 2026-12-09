package xat.bytecode.tests

fun interface SamAction {
    fun accept(value: Int)
}

fun interface SamTransform {
    fun transform(value: Int, text: String?): String
}

fun interface OtherSamAction {
    fun accept(value: Int)
}

fun interface SamVarargs {
    fun accept(vararg values: Int)
}

fun interface AnySamAction {
    fun accept(value: Any)
}

interface OrdinarySam {
    fun accept(value: Int)
}

class FunInterfaces {
    fun run(action: SamAction) = action.accept(3)
    fun runAny(action: AnySamAction) = action.accept(3)
    fun runVarargs(action: SamVarargs) = action.accept(1, 2)
    fun map(transform: SamTransform): String = transform.transform(2, null)
    fun optional(action: SamAction?) = action?.accept(3)
    fun ordinary(action: OrdinarySam) = action.accept(3)
    fun collide(action: SamAction) = action.accept(3)
    fun collide(action: OtherSamAction) = action.accept(3)
}

interface SamCaller {
    fun run(action: SamAction)
}
