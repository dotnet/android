package net.dot.android.test.kotlin

@JvmInline
value class MemberLength(val value: Double) {
    fun doubled(): MemberLength = MemberLength(value * 2)
    operator fun plus(other: MemberLength): MemberLength = MemberLength(value + other.value)
    val isZero: Boolean get() = value == 0.0
    var checked: MemberLength
        get() = this
        set(value) { require(value.value == this.value) }
    fun orOther(other: MemberLength?): MemberLength = other ?: this
}
