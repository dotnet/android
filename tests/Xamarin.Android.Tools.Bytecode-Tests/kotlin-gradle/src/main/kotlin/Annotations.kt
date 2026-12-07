package xat.bytecode.tests

@RequiresOptIn(message = "This API is experimental.")
@Retention(AnnotationRetention.BINARY)
annotation class ExperimentalWidgetApi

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
    var experimentalProperty: Int = 0
}

@ExperimentalWidgetApi
class ExperimentalWidget
