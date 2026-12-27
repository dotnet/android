@file:JvmName("Annotations")

package net.dot.android.test.kotlin

@RequiresOptIn(message = "The sum API is experimental.")
@Retention(AnnotationRetention.BINARY)
@Target(AnnotationTarget.FUNCTION, AnnotationTarget.PROPERTY)
annotation class ExperimentalSumApi

@Deprecated("Use sum.")
fun warningSum(a: Int, b: Int): Int = a + b

@Deprecated("Use sum.", level = DeprecationLevel.ERROR)
fun errorSum(a: Int, b: Int): Int = a + b

@Deprecated("Use sum.", level = DeprecationLevel.HIDDEN)
fun hiddenSum(a: Int, b: Int): Int = a + b

@JvmName("-deprecated_replacementSum")
@Deprecated("Use replacementSum.", level = DeprecationLevel.ERROR)
fun ReplacementSum(a: Int, b: Int): Int = 0

fun replacementSum(a: Int, b: Int): Int = a + b

@ExperimentalSumApi
fun experimentalSum(a: Int, b: Int): Int = a + b

// Kotlin puts property annotations on the synthetic `getExperimentalAnswer$annotations` method.
@ExperimentalSumApi
val experimentalAnswer: Int
    get() = 42
