package xat.bytecode.tests

@RequiresOptIn(message = "This API is experimental.")
@Retention(AnnotationRetention.BINARY)
annotation class ExperimentalWidgetApi

@RequiresOptIn(message = "The layout API is experimental.")
@Retention(AnnotationRetention.BINARY)
annotation class ExperimentalLayoutApi

class DeprecatedMembers {
    @Deprecated("Use newWarning")
    fun deprecatedWarning() {}

    @Deprecated("Use newError", level = DeprecationLevel.ERROR)
    fun deprecatedError() {}

    @Deprecated("Use newHidden", level = DeprecationLevel.HIDDEN)
    fun deprecatedHidden() {}

    @Deprecated("Use newProperty", level = DeprecationLevel.ERROR)
    var deprecatedProperty: Int = 0

    @ExperimentalWidgetApi
    fun experimental() {}

    @ExperimentalWidgetApi
    @ExperimentalLayoutApi
    var experimentalProperty: Int = 0

    @ExperimentalWidgetApi
    @ExperimentalLayoutApi
    fun experimentalBoth() {}

}

@ExperimentalWidgetApi
class ExperimentalWidget

abstract class DeprecatedAbstractMembers {
    @Deprecated("Use newAbstractProperty", level = DeprecationLevel.ERROR)
    abstract val abstractProperty: Int
}

abstract class WarningDeprecatedAbstractMembers {
    @Deprecated("A warning deprecation")
    abstract val warningProperty: Int
}

abstract class ErrorDeprecatedAbstractOverride : WarningDeprecatedAbstractMembers() {
    @Deprecated("An error deprecation", level = DeprecationLevel.ERROR)
    abstract override val warningProperty: Int
}

abstract class MixedDeprecatedAbstractMembers {
    @get:Deprecated("A warning getter")
    @set:Deprecated("An error setter", level = DeprecationLevel.ERROR)
    abstract var mixedProperty: Int
}

interface DeprecatedInterfaceMembers {
    @get:Deprecated("Use newInterfaceProperty", level = DeprecationLevel.ERROR)
    val interfaceProperty: Int
}
