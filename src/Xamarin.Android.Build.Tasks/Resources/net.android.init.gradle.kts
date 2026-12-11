import groovy.json.JsonOutput
import org.gradle.api.artifacts.ProjectDependency
import org.gradle.api.artifacts.ModuleDependency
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
	val nugetDependencies = properties["netAndroidNuGetDependencies"]?.let { java.io.File(it).readLines().filter { it.isNotBlank() } }.orEmpty()
	rootProject.allprojects {
		val target = this
		fun configureNuGetDependencies() {
			val defaults = nugetDependencies.map { dependencies.add("compileOnly", it) }
			val compileOnly = configurations.getByName("compileOnly")
			val nugetCoordinates = nugetDependencies.flatMap {
				val parts = it.split(':', limit = 4)
				val group = parts [0]
				val module = parts [1]
				val version = parts [2]
				listOf("$group:$module:$version", "$group:$module-android:$version", "$group:$module-jvm:$version")
			}.toSet()
			configurations.configureEach {
				val configuration = this
				resolutionStrategy.eachDependency {
					// Rewrite only injected defaults on compile classpaths; leave runtime and transitive requests unchanged.
					if (compileOnly in configuration.hierarchy && "${requested.group}:${requested.name}:${requested.version}" in nugetCoordinates) {
						configuration.allDependencies.firstOrNull { dependency ->
							defaults.none { it === dependency } && dependency.group == requested.group &&
								(dependency.name == requested.name ||
									dependency.name == "${requested.name}-android" || dependency.name == "${requested.name}-jvm" ||
									requested.name == "${dependency.name}-android" || requested.name == "${dependency.name}-jvm") &&
								!dependency.version.isNullOrEmpty()
						}?.version?.let { useVersion(it) }
					}
				}
			}
		}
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
			configureNuGetDependencies()
		}
		plugins.withId("com.android.application") {
			configureAndroidDefaults("ApplicationExtension", target.plugins.getPlugin("com.android.application").javaClass.classLoader)
			configureNuGetDependencies()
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

// Custom init scripts keep the original assemble task. Only the SDK script selects
// netAndroidBuild, after the user's plugins and configurations are available.
gradle.beforeProject {
	val properties = gradle.startParameter.projectProperties
	val requested = properties["netAndroidAssembleTask"] ?: return@beforeProject
	val taskPath = if (requested.startsWith(":")) requested else ":$requested"
	val modulePath = taskPath.substringBeforeLast(':').ifEmpty { ":" }
	val target = this
	if (target.path != modulePath) return@beforeProject
	val configuration = taskPath.substringAfterLast(':').removePrefix("assemble")
	val variant = configuration.replaceFirstChar { it.lowercaseChar() }
	val userApiModules = mutableMapOf<String, MutableSet<String>>()
	afterEvaluate {
		target.configurations.filter { it.name.endsWith("Api", ignoreCase = true) }.forEach { api ->
			userApiModules[api.name] = api.dependencies.filterIsInstance<ModuleDependency>()
				.filter {
					val category = it.attributes.getAttribute(Category.CATEGORY_ATTRIBUTE)?.name
					category != Category.REGULAR_PLATFORM && category != Category.ENFORCED_PLATFORM && it !is ProjectDependency
				}.map { "${it.group}:${it.name}" }.toMutableSet()
		}
	}
	plugins.withId("com.android.library") {
		afterEvaluate {
			val resolve = properties["netAndroidResolveDependencies"] != "false"
			val runtime = target.configurations.getByName("${variant}RuntimeClasspath")
			val apiConfigurations = runtime.hierarchy.filter { it.name.endsWith("Api", ignoreCase = true) }.map { it.name }.toSet()
			val apiModules = apiConfigurations.flatMap { userApiModules[it].orEmpty() }.toSet()
			val sourceSets = target.extensions.findByName("android")?.let { android ->
				android.javaClass.methods.firstOrNull { it.name == "getSourceSets" && it.parameterCount == 0 }?.invoke(android) as? Iterable<*>
			}
			val sourceRoot = target.file("src").canonicalFile.toPath()
			fun hasSourceDirectory(path: File): Boolean {
				val canonical = path.canonicalFile
				return if (!canonical.toPath().startsWith(sourceRoot)) {
					true
				} else {
					canonical.exists() && (canonical.isFile || canonical.walkTopDown().any { it.isFile })
				}
			}
			val hasConfiguredSources = sourceSets == null || sourceSets.any { sourceSet ->
				if (sourceSet == null) {
					false
				} else {
					val sourceDirectories = mutableListOf<File>()
					for (name in listOf("java", "kotlin", "resources", "res", "assets", "jniLibs", "aidl", "renderscript", "shaders", "mlModels")) {
						val sourceDirectorySet = sourceSet.javaClass.methods.firstOrNull {
							it.name == "get" + name.replaceFirstChar { c -> c.uppercaseChar() } && it.parameterCount == 0
						}?.invoke(sourceSet) ?: continue
						val directories = sourceDirectorySet.javaClass.methods.firstOrNull {
							it.name == "getSrcDirs" && it.parameterCount == 0
						}?.invoke(sourceDirectorySet) as? Iterable<*> ?: continue
						sourceDirectories.addAll(directories.filterIsInstance<File>())
					}
					val manifest = sourceSet.javaClass.methods.firstOrNull {
						it.name == "getManifest" && it.parameterCount == 0
					}?.invoke(sourceSet)
					val manifestFile = manifest?.javaClass?.methods?.firstOrNull {
						it.name == "getSrcFile" && it.parameterCount == 0
					}?.invoke(manifest) as? File
					manifestFile?.let(::hasSourceDirectory) == true || sourceDirectories.any(::hasSourceDirectory)
				}
			}
			val hasNonAndroidPlugins = target.plugins.any {
				val name = it.javaClass.name
				!name.startsWith("com.android.") && !name.startsWith("org.gradle.") &&
					!name.startsWith("org.jetbrains.kotlin.gradle.plugin.KotlinBaseApiPlugin")
			}
			val hasProjectDependencies = runtime.allDependencies.any { it is ProjectDependency }
			val hasFileDependencies = runtime.allDependencies.any { it !is ModuleDependency && it !is ProjectDependency }
			val assemble = !resolve || hasConfiguredSources || hasNonAndroidPlugins || hasProjectDependencies || hasFileDependencies
			val artifacts = runtime.incoming.artifactView { lenient(false) }.artifacts
			val content = if (!resolve) target.providers.provider { """{"schemaVersion":1,"outputs":[]}""" }
			else artifacts.resolvedArtifacts.zip(runtime.incoming.resolutionResult.rootComponent) { resolved, root ->
				val libraries = resolved.filter { it.file.extension == "jar" || it.file.extension == "aar" }
				fun key(id: ModuleComponentIdentifier) = "${id.group}:${id.module}"
				val artifactModules = libraries.mapNotNull { (it.id.componentIdentifier as? ModuleComponentIdentifier)?.let(::key) }.toSet()
				val bound = mutableSetOf<String>()
				for (dependency in root.dependencies.filterIsInstance<ResolvedDependencyResult>()) {
					val selector = dependency.requested as? ModuleComponentSelector ?: continue
					if (dependency.isConstraint || "${selector.group}:${selector.module}" !in apiModules) continue
					val component = dependency.selected
					val id = component.id as? ModuleComponentIdentifier ?: continue
					bound.add(key(id))
					// A metadata-only KMP component can forward to one platform module,
					// but ordinary transitive dependencies must remain unbound.
					if (key(id) !in artifactModules) {
						val children = component.dependencies.filterIsInstance<ResolvedDependencyResult>().filter { !it.isConstraint }
						if (children.size == 1) {
							val redirected = children.single().selected.id as? ModuleComponentIdentifier
							if (redirected != null && redirected.group == id.group &&
								redirected.module in setOf("${id.module}-android", "${id.module}-jvm")) {
								bound.add(key(redirected))
							}
						}
					}
				}
				val dependencies = libraries.sortedBy { it.file.absolutePath }.mapNotNull { artifact ->
					val id = artifact.id.componentIdentifier as? ModuleComponentIdentifier
					if (id == null) null else {
						val fileName = artifact.file.name.substringBeforeLast('.')
						val prefix = "${id.module}-${id.version}"
						val classifier = fileName.takeIf { it.startsWith("$prefix-") }?.removePrefix("$prefix-")
						val coordinate = "${id.group}:${id.module}:${id.version}" +
							(classifier?.takeIf { it.isNotEmpty() }?.let { ":$it" } ?: "")
						mapOf(
							"path" to artifact.file.absolutePath,
							"kind" to artifact.file.extension,
							"origin" to "dependency",
							"bind" to (key(id) in bound),
							"javaArtifact" to coordinate
						)
					}
				}
				JsonOutput.toJson(mapOf("schemaVersion" to 1, "includeProjectOutputs" to assemble, "outputs" to dependencies))
			}
			val manifest = target.file(properties.getValue("netAndroidDependencyManifest"))
			target.tasks.register("netAndroidBuild") {
				if (assemble) {
					dependsOn("assemble$configuration")
				}
				if (resolve) inputs.files(artifacts.artifactFiles)
				inputs.property("dependencyManifest", content)
				outputs.file(manifest)
				doLast {
					manifest.parentFile.mkdirs()
					manifest.writeText(content.get())
				}
			}
			gradle.startParameter.setTaskNames(listOf(if (modulePath == ":") ":netAndroidBuild" else "$modulePath:netAndroidBuild"))
		}
	}
}
