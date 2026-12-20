plugins {
    id("com.android.library")
}

android {
    namespace = "net.dot.android.test"
    compileSdk = 37

    defaultConfig {
        minSdk = 24
    }

    // Java records need Java 16 or later; D8 desugars them for older Android versions.
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

dependencies {
    // Mono.Android.NET-Tests gets kotlinx.coroutines from the Xamarin.KotlinX.Coroutines.Core NuGet package.
    compileOnly("org.jetbrains.kotlinx:kotlinx-coroutines-core:1.10.2")
    // Mono.Android.NET-Tests gets ListenableFuture from the Xamarin.Google.Guava.ListenableFuture NuGet package.
    compileOnly("com.google.guava:listenablefuture:1.0")
    compileOnly("org.reactivestreams:reactive-streams:1.0.4")
    // `androidx.annotation.RequiresOptIn` has CLASS retention, so it is not needed at run time.
    compileOnly("androidx.annotation:annotation-experimental:1.5.1")
    // `@NonNull` on Java parameters; the annotations are not needed at run time.
    compileOnly("androidx.annotation:annotation:1.9.1")
}
