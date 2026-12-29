package xat.bytecode.tests

interface Resettable {
    fun reset()
}

interface OtherResettable {
    fun reset()
}

interface RedeclaredResettable : Resettable {
    override fun reset()
}

interface IndependentDefaults : Resettable, OtherResettable {
    override fun reset() {}
    suspend fun load(): String?
}

interface RedeclaredDefaults : RedeclaredResettable {
    override fun reset() {}
    suspend fun load(): String?
}
