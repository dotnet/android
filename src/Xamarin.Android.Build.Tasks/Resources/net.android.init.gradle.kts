/**
 * This is a generated file used by the .NET for Android build process to override the build output directory of a Gradle project.
 * See:
 *    https://docs.gradle.org/current/dsl/org.gradle.api.file.ProjectLayout.html#org.gradle.api.file.ProjectLayout:buildDirectory
 *    https://docs.gradle.org/current/kotlin-dsl/gradle/org.gradle.api.invocation/-gradle/projects-loaded.html
 */
gradle.projectsLoaded {
	val properties = gradle.startParameter.projectProperties
	rootProject.allprojects {
		val target = this
		properties["netAndroidBuildDirOverride"]?.let { buildDir ->
			// A synthetic root and its user module must not write into the same directory.
			val directory = if (path == ":" && subprojects.isNotEmpty()) file("$buildDir/root-build")
				else if (path == ":" || path == ":module") file(buildDir)
				else file("$buildDir/projects/${path.trimStart(':').replace(':', '/')}")
			layout.buildDirectory.set(directory)
		}
		plugins.withId("com.android.library") {
			// Init scripts do not have AGP on their compile classpath. Configure its public
			// LibraryExtension API through the plugin classloader, before the user's script.
			val type = javaClass.classLoader.loadClass("com.android.build.api.dsl.LibraryExtension")
			val android = target.extensions.getByType(type)
			fun setDefault(receiver: Any, name: String, value: Any) {
				val getter = receiver.javaClass.methods.first { it.name == "get$name" && it.parameterCount == 0 }
				if (getter.invoke(receiver) == null) {
					receiver.javaClass.methods.first { it.name == "set$name" && it.parameterCount == 1 }.invoke(receiver, value)
				}
			}
			properties["netAndroidDefaultNamespace"]?.let { value ->
				val namespace = value.split('.').joinToString(".") {
					if (it.isNotEmpty() && it.first().isLetter() && javax.lang.model.SourceVersion.isName(it)) it else "net_$it"
				}
				setDefault(android, "Namespace", namespace)
			}
			properties["netAndroidCompileSdk"]?.substringBefore('.')?.toInt()?.let { setDefault(android, "CompileSdk", it) }
			properties["netAndroidMinSdk"]?.substringBefore('.')?.toInt()?.let {
				val config = android.javaClass.getMethod("getDefaultConfig").invoke(android)
				setDefault(config, "MinSdk", it)
			}
		}
	}
}
