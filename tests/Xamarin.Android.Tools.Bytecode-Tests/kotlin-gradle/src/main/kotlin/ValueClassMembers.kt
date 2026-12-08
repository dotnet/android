package xat.bytecode.tests

@JvmInline
value class MemberLength(val value: Double) : MemberCalculator {
    fun doubled(): MemberLength = MemberLength(value * 2)
    operator fun plus(other: MemberLength): MemberLength = MemberLength(value + other.value)
    fun plus(other: Double): MemberLength = MemberLength(value + other)
    val isZero: Boolean get() = value == 0.0
    var isReady: Boolean
        get() = value > 0.0
        set(value) { require(value == (this.value > 0.0)) }
    val rounded: Int get() = value.toInt()
    var checked: MemberLength
        get() = this
        set(value) { require(value.value == this.value) }
    fun orOther(other: MemberLength?): MemberLength = other ?: this
    fun describe(prefix: String): String = prefix + value
    fun scale(__this: Double): MemberLength = MemberLength(value * __this)
    fun MemberLength.addReceiver(): MemberLength = MemberLength(this@MemberLength.value + value)
    fun compute(): Int = value.toInt()
    override fun compute(other: Double): Int = (value + other).toInt()
    internal fun hidden(): Double = value
    private fun secret(): Double = value

    companion object {
        @JvmStatic
        fun create(value: Double): MemberLength = MemberLength(value)
    }
}

interface MemberCalculator {
    fun compute(other: Double): Int
}
