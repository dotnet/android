package xat.bytecode.tests

@JvmInline
value class ListItem(val value: Int)

class ValueClassLists {
    fun echo(values: List<ListItem>): List<ListItem> = values
    fun nested(values: List<List<ListItem>>): List<List<ListItem>> = values
    fun array(values: Array<List<ListItem>>): Array<List<ListItem>> = values
    fun collection(values: Collection<ListItem>): Collection<ListItem> = values
}

interface ValueClassListCallback {
    fun echo(values: List<ListItem>): List<ListItem>
}
