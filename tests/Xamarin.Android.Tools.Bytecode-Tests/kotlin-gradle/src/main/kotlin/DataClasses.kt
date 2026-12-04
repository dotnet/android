package xat.bytecode.tests

data class DataPoint(val x: Int, var label: String?, val color: MyColor) {
    // Not a component: it is not in the primary constructor.
    var weight: Int = 0
}

data class DataUnit(val id: Int, val token: Unit)

data class DataDeconstruct(val value: Int) {
    @JvmField
    val Deconstruct = true
}
