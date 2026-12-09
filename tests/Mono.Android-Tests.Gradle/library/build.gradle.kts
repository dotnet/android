plugins {
    id("com.android.library")
}

android {
    namespace = "net.dot.android.test"
    compileSdk = 37

    defaultConfig {
        minSdk = 24
    }
}

dependencies {
    // Mono.Android.NET-Tests gets kotlinx.coroutines from the Xamarin.KotlinX.Coroutines.Core NuGet package.
    compileOnly("org.jetbrains.kotlinx:kotlinx-coroutines-core:1.10.2")
    // Mono.Android.NET-Tests gets ListenableFuture from the Xamarin.Google.Guava.ListenableFuture NuGet package.
    compileOnly("com.google.guava:listenablefuture:1.0")
    // `androidx.annotation.RequiresOptIn` has CLASS retention, so it is not needed at run time.
    compileOnly("androidx.annotation:annotation-experimental:1.5.1")
}
