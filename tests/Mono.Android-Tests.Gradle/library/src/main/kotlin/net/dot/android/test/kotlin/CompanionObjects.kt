package net.dot.android.test.kotlin

// C# gets static forwarders on the outer class for these companion members.

class CompanionCounter(val value: Int) {
    companion object {
        var created: Int = 0
        val label: String = "counter"
        fun create(value: Int): CompanionCounter {
            created++
            return CompanionCounter(value)
        }
        @JvmStatic fun twice(value: Int): Int = value * 2
    }
}

class NamedCompanionCounter {
    companion object Factory {
        fun make(): Int = 42
        @JvmStatic fun nugetDependency(): String {
            val map = androidx.collection.ArrayMap<String, String>()
            map["source"] = "NuGet"
            return map["source"] ?: error("Missing AndroidX value")
        }
    }
}
