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

@JvmInline
value class InputStreamId(val value: java.io.InputStream)

@JvmInline
value class Names(val value: List<String>)

class ReferenceValues {
    internal var hiddenNames: Names = Names(emptyList())
    var nullableNames: Names? = null

    fun echo(value: UserId): UserId = value
    fun nullable(value: UserId?): UserId? = value
    fun maybe(value: MaybeName): MaybeName = value
    fun boxed(value: MaybeName?): MaybeName? = value
    fun payload(value: PayloadId): PayloadId = value
    fun stream(value: InputStreamId): InputStreamId = value
    fun names(value: Names): Names = value
    fun overload(value: UserId): Int = 1
    fun overload(value: UserId?): Int = 0
    fun ordinary(handler: Thread.UncaughtExceptionHandler, ref: java.lang.ref.WeakReference<String>): java.lang.ref.WeakReference<String> = ref
    fun nested(value: Nested): Nested = value

    @JvmInline
    value class Nested(val value: String)
}
