package xat.bytecode.tests

class GenericBox<T>

val GenericBox<String>.label: String
    get() = ""

val Array<GenericBox<String>>.labelsCount: Int
    get() = size
