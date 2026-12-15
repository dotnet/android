import groovy.json.JsonOutput
import org.gradle.api.artifacts.ExternalModuleDependency
import org.gradle.api.artifacts.component.ModuleComponentIdentifier
import org.gradle.api.artifacts.component.ModuleComponentSelector
import org.gradle.api.artifacts.result.ResolvedDependencyResult
import org.gradle.api.attributes.Category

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
		properties["netAndroidBuildDirOverride"]?.let { buildDir ->
			// Register before AGP's afterEvaluate callbacks, but run after the project script.
			afterEvaluate {
				// A synthetic root and its user module must not write into the same directory.
				val directory = if (path == ":" && subprojects.isNotEmpty()) file("$buildDir/root-build")
					else if (path == ":" || path == ":module" || path == ":${properties["netAndroidSyntheticModule"]}") file(buildDir)
					else file("$buildDir/projects/${path.trimStart(':').replace(':', '/')}")
				layout.buildDirectory.set(directory)
			}
		}
	}
}

gradle.beforeProject {
	val properties = gradle.startParameter.projectProperties
	val manifestPath = properties["netAndroidDependencyManifest"] ?: return@beforeProject
	val requested = properties.getValue("netAndroidAssembleTask")
	val taskPath = if (requested.startsWith(":")) requested else ":$requested"
	val modulePath = taskPath.substringBeforeLast(':').ifEmpty { ":" }
	val target = this
	if (target.path != modulePath) return@beforeProject

	val assembleTask = taskPath.substringAfterLast(':')
	require(assembleTask.startsWith("assemble") && assembleTask.length > "assemble".length) {
		"Expected an assemble task for a library variant, got '$requested'."
	}
	val variant = assembleTask.removePrefix("assemble").replaceFirstChar { it.lowercaseChar() }
	val userApiModules = mutableMapOf<String, List<Pair<String, String?>>>()
	// Capture declarations before AGP adds dependencies to the configurations.
	afterEvaluate {
		target.configurations.filter { it.name.endsWith("Api", ignoreCase = true) }.forEach { api ->
			userApiModules[api.name] = api.dependencies.filterIsInstance<ExternalModuleDependency>()
				.filter {
					val category = it.attributes.getAttribute(Category.CATEGORY_ATTRIBUTE)?.name
					category != Category.REGULAR_PLATFORM && category != Category.ENFORCED_PLATFORM
				}.flatMap { dependency ->
					val module = "${dependency.group}:${dependency.name}"
					dependency.artifacts.map { module to it.classifier }.ifEmpty { listOf(module to null) }
				}
		}
	}
	plugins.withId("com.android.library") {
		afterEvaluate {
			val runtime = target.configurations.findByName("${variant}RuntimeClasspath")
				?: error("'$requested' does not identify a single Android library variant. Select a variant such as assembleDemoRelease.")
			val apiModules = runtime.hierarchy.flatMap { userApiModules[it.name].orEmpty() }
				.groupBy({ it.first }, { it.second })
			val artifacts = runtime.incoming.artifactView { lenient(false) }.artifacts
			val content = artifacts.resolvedArtifacts.zip(runtime.incoming.resolutionResult.rootComponent) { resolved, root ->
				val libraries = resolved.filter { it.file.extension == "jar" || it.file.extension == "aar" }
				fun key(id: ModuleComponentIdentifier) = "${id.group}:${id.module}"
				val artifactModules = libraries.mapNotNull { (it.id.componentIdentifier as? ModuleComponentIdentifier)?.let(::key) }.toSet()
				val bound = mutableSetOf<Pair<String, String?>>()
				for (dependency in root.dependencies.filterIsInstance<ResolvedDependencyResult>()) {
					val selector = dependency.requested as? ModuleComponentSelector ?: continue
					if (dependency.isConstraint) continue
					val classifiers = apiModules["${selector.group}:${selector.module}"] ?: continue
					val component = dependency.selected
					val id = component.id as? ModuleComponentIdentifier ?: continue
					classifiers.forEach { bound.add(key(id) to it) }
					// A metadata-only Kotlin module can forward to a single platform module.
					if (null in classifiers && key(id) !in artifactModules) {
						val children = component.dependencies.filterIsInstance<ResolvedDependencyResult>().filter { !it.isConstraint }
						val redirected = children.singleOrNull()?.selected?.id as? ModuleComponentIdentifier
						if (redirected != null && redirected.group == id.group &&
							redirected.module in setOf("${id.module}-android", "${id.module}-jvm")) {
							bound.add(key(redirected) to null)
						}
					}
				}
				val dependencies = libraries.sortedBy { it.file.absolutePath }.mapNotNull { artifact ->
					val id = artifact.id.componentIdentifier as? ModuleComponentIdentifier ?: return@mapNotNull null
					if (id.group.isBlank() || id.version.isBlank()) {
						org.gradle.api.logging.Logging.getLogger("net.android").warn(
							"Skipping ${artifact.file.name}: .NET for Android requires a Maven group and version. Use AndroidLibrary to include this file."
						)
						return@mapNotNull null
					}
					val prefix = "${id.module}-${id.version}-"
					val name = artifact.file.nameWithoutExtension
					val classifier = name.removePrefix(prefix).takeIf { it != name && it.isNotEmpty() }
					mapOf(
						"path" to artifact.file.absolutePath,
						"kind" to artifact.file.extension,
						"origin" to "dependency",
						"bind" to ((key(id) to classifier) in bound),
						"javaArtifact" to "${id.group}:${id.module}:${id.version}" + (classifier?.let { ":$it" } ?: "")
					)
				}
				JsonOutput.toJson(mapOf("schemaVersion" to 1, "includeProjectOutputs" to true, "outputs" to dependencies))
			}
			val manifest = target.file(manifestPath)
			target.tasks.register("netAndroidBuild") {
				dependsOn(assembleTask)
				inputs.files(artifacts.artifactFiles)
				inputs.property("dependencyManifest", content)
				outputs.file(manifest)
				doLast {
					manifest.parentFile.mkdirs()
					manifest.writeText(content.get())
				}
			}
		}
	}
}
