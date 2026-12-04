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
		fun configureAndroidDefaults(extensionName: String, pluginClassLoader: ClassLoader) {
			// Init scripts do not have AGP on their compile classpath. Configure its public
			// extension API through the plugin classloader, before the user's script.
			val type = pluginClassLoader.loadClass("com.android.build.api.dsl.$extensionName")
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
			properties["netAndroidCompileSdk"]?.substringBefore('.')?.let { value ->
				value.toIntOrNull()?.let { setDefault(android, "CompileSdk", it) }
					?: setDefault(android, "CompileSdkPreview", value.removePrefix("android-"))
			}
			properties["netAndroidMinSdk"]?.substringBefore('.')?.takeIf { it.isNotEmpty() }?.let { value ->
				val config = android.javaClass.getMethod("getDefaultConfig").invoke(android)
				value.toIntOrNull()?.let { setDefault(config, "MinSdk", it) }
					?: setDefault(config, "MinSdkPreview", value.removePrefix("android-"))
			}
		}
		plugins.withId("com.android.library") {
			configureAndroidDefaults("LibraryExtension", target.plugins.getPlugin("com.android.library").javaClass.classLoader)
		}
		plugins.withId("com.android.application") {
			configureAndroidDefaults("ApplicationExtension", target.plugins.getPlugin("com.android.application").javaClass.classLoader)
		}
	}
	gradle.projectsEvaluated {
		val properties = gradle.startParameter.projectProperties
		properties["netAndroidBuildDirOverride"]?.let { buildDir ->
			// Run after project scripts so this override wins over user buildDirectory assignments.
			rootProject.allprojects {
				// A synthetic root and its user module must not write into the same directory.
				val directory = if (path == ":" && subprojects.isNotEmpty()) file("$buildDir/root-build")
					else if (path == ":" || path == ":module" || path == ":${properties["netAndroidSyntheticModule"]}") file(buildDir)
					else file("$buildDir/projects/${path.trimStart(':').replace(':', '/')}")
				layout.buildDirectory.set(directory)
			}
		}
	}
}
