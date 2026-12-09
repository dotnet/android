package net.dot.android.test.kotlin

fun interface ResultConsumer {
    fun accept(value: Int)
}

fun interface ResultTransform {
    fun transform(value: Int, text: String?): String
}

class FunInterfaces {
    private var consumer: ResultConsumer? = null

    fun retain(consumer: ResultConsumer) { this.consumer = consumer }
    fun deliver(value: Int) { consumer?.accept(value) }
    fun map(transform: ResultTransform): String = transform.transform(2, null)
}
