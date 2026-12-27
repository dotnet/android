package xat.bytecode.tests

import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.channels.ReceiveChannel

abstract class ReceiveChannels {
    @JvmField val eventsAsAsyncEnumerable = 0

    abstract val names: ReceiveChannel<String?>
    abstract fun events(): ReceiveChannel<Int>
    abstract fun numbers(): Channel<Int>
    abstract fun nullable(): ReceiveChannel<Int>?
    abstract fun <T> generic(): ReceiveChannel<T>
    abstract fun projected(): Channel<in String>
}
