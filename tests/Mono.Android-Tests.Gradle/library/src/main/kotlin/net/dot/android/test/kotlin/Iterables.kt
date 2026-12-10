package net.dot.android.test.kotlin

// Bound in a project that references Mono.Android, where `Java.Lang.IIterable` implements `IEnumerable`.
interface NameIterable : Iterable<String>

abstract class NameIterableBase : NameIterable

class Names : NameIterableBase() {
    override fun iterator(): Iterator<String> = listOf("a", "b").iterator()
}
