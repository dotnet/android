package xat.bytecode.tests

@JvmInline
value class UserId(val value: String) {
    init { require(value.isNotEmpty()) }
}

@JvmInline
value class MaybeName(val value: String?)

class ReferencePayload(val text: String)

@JvmInline
value class PayloadId(val value: ReferencePayload)

class ReferenceValues {
    fun echo(value: UserId): UserId = value
    fun nullable(value: UserId?): UserId? = value
    fun maybe(value: MaybeName): MaybeName = value
    fun boxed(value: MaybeName?): MaybeName? = value
    fun payload(value: PayloadId): PayloadId = value
    fun overload(value: UserId): Int = 1
    fun overload(value: UserId?): Int = 0
}
