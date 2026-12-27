package net.dot.android.test.kotlin

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.channels.ReceiveChannel
import kotlinx.coroutines.channels.produce

@OptIn(ExperimentalCoroutinesApi::class)
class ReceiveChannels {
    val names: ReceiveChannel<String?> = Channel<String?>(Channel.UNLIMITED).apply {
        trySend("a")
        trySend(null)
        trySend("b")
        close()
    }

    val waiting: Channel<Int> = Channel()

    fun numbers(count: Int): ReceiveChannel<Int> =
        CoroutineScope(Dispatchers.Default).produce {
            for (i in 1..count)
                send(i)
        }

    fun failing(): ReceiveChannel<Int> = Channel<Int>(Channel.UNLIMITED).apply {
        trySend(1)
        close(IllegalStateException("channel failed"))
    }

    val waitingIsClosed: Boolean
        get() = waiting.isClosedForReceive
}
