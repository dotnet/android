package xat.bytecode.tests

class OperatorVector(val x: Int) {
    operator fun plus(other: OperatorVector) = OperatorVector(x + other.x)
    operator fun minus(other: Int) = OperatorVector(x - other)
    operator fun times(factor: Int) = OperatorVector(x * factor)
    operator fun div(divisor: Int) = OperatorVector(x / divisor)
    operator fun rem(divisor: Int) = OperatorVector(x % divisor)
    operator fun unaryMinus() = OperatorVector(-x)
    operator fun not() = x == 0
    operator fun compareTo(other: OperatorVector) = x.compareTo(other.x)

    private val items = IntArray(4)
    operator fun get(index: Int) = items[index]
    operator fun set(index: Int, value: Int) { items[index] = value }

    // Not an operator: it does not use the `operator` keyword.
    fun inc() = OperatorVector(x + 1)
}

// An extension operator is a static method of another class, so it stays a method.
operator fun OperatorVector.times(other: OperatorVector) = OperatorVector(x * other.x)

class AnnotatedOperatorVector {
    private val items = IntArray(4)

    @Deprecated("Use add.", level = DeprecationLevel.ERROR)
    @ExperimentalWidgetApi
    operator fun plus(other: AnnotatedOperatorVector) = other

    @ExperimentalWidgetApi
    operator fun minus(other: AnnotatedOperatorVector) = other

    @Deprecated("Use element.", level = DeprecationLevel.ERROR)
    @ExperimentalWidgetApi
    operator fun get(index: Int) = items[index]

    @Deprecated("Use update.", level = DeprecationLevel.ERROR)
    @ExperimentalLayoutApi
    operator fun set(index: Int, value: Int) { items[index] = value }
}

class SetterExperimentalIndexVector {
    private val items = IntArray(4)

    operator fun get(index: Int) = items[index]

    @ExperimentalLayoutApi
    operator fun set(index: Int, value: Int) { items[index] = value }
}
