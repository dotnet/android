import groovy.json.JsonOutput
import org.gradle.api.artifacts.ExternalModuleDependency
import org.gradle.api.artifacts.component.*
import org.gradle.api.artifacts.result.*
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
	val target = this
	if (target.path != taskPath.substringBeforeLast(':').ifEmpty { ":" }) return@beforeProject
	val assembleTask = taskPath.substringAfterLast(':')
	require(assembleTask.startsWith("assemble")) { "Expected an Android assemble task, got '$requested'." }

	fun stdlibApi() = target.configurations.findByName("api")?.dependencies.orEmpty()
		.filter { it.group == "org.jetbrains.kotlin" && it.name == "kotlin-stdlib" }
	var declaredStdlib = emptyList<Dependency>()
	var implicitStdlib = emptyList<Dependency>()
	afterEvaluate { declaredStdlib = stdlibApi() }

	fun configureExport() {
		// AGP adds kotlin-stdlib to api in its afterEvaluate; export it at runtime, but do not bind it.
		afterEvaluate { implicitStdlib = stdlibApi().filter { d -> declaredStdlib.none { it === d } } }
		gradle.projectsEvaluated {
			val visited = mutableSetOf<Task>()
			fun runtimes(task: Task): List<Configuration> {
				if (!visited.add(task)) return emptyList()
				val variant = task.name.removePrefix("assemble").replaceFirstChar { it.lowercaseChar() }
				target.configurations.findByName("${variant}RuntimeClasspath")?.let { return listOf(it) }
				return task.taskDependencies.getDependencies(task)
					.filter { it.project == target && it.name.startsWith("assemble") }
					.flatMap(::runtimes)
			}
			val selected = runtimes(target.tasks.getByName(assembleTask))
			require(selected.isNotEmpty()) { "'$requested' does not select an Android variant with a runtime classpath." }
			val manifest = target.file(manifestPath)
			target.tasks.register("netAndroidBuild") {
				dependsOn(assembleTask)
				val manifests = selected.map { runtime ->
					val apiModules = runtime.hierarchy
						.filter { it.name.endsWith("Api", ignoreCase = true) }
						.flatMap { it.allDependencies.filterIsInstance<ExternalModuleDependency>() }
						.filter {
							val category = it.attributes.getAttribute(Category.CATEGORY_ATTRIBUTE)?.name
							category != Category.REGULAR_PLATFORM && category != Category.ENFORCED_PLATFORM &&
								implicitStdlib.none { implicit -> implicit === it }
						}.map { "${it.group}:${it.name}" }.toSet()
					val artifacts = runtime.incoming.artifacts
					inputs.files(artifacts.artifactFiles)
					artifacts.resolvedArtifacts.zip(runtime.incoming.resolutionResult.rootComponent) { resolved, root ->
						NetAndroidDependencies.manifest(resolved, root, apiModules)
					}
				}
				// .NET consumes one payload. Combining different classpaths would mix variant-specific artifacts.
				val content = manifests.reduce { first, next ->
					first.zip(next) { left, right ->
						require(left == right) { "'$requested' selects variants with different dependencies. Select a single Android variant." }
						left
					}
				}
				inputs.property("dependencyManifest", content)
				outputs.file(manifest)
				doLast {
					manifest.parentFile.mkdirs()
					manifest.writeText(content.get())
				}
			}
		}
	}
	plugins.withId("com.android.library") { configureExport() }
	plugins.withId("com.android.application") { configureExport() }
}

object NetAndroidDependencies {
	fun manifest(resolved: Set<ResolvedArtifactResult>, root: ResolvedComponentResult, apiModules: Set<String>): String {
		val bound = root.dependencies.filterIsInstance<ResolvedDependencyResult>()
			.filter { !it.isConstraint && (it.requested as? ModuleComponentSelector)?.let { s -> "${s.group}:${s.module}" in apiModules } == true }
			.map { generateSequence(it.resolvedVariant) { v -> v.externalVariant.orElse(null) }.last().owner }
			.toSet()
		val outputs = resolved
			.filter { it.file.extension == "jar" || it.file.extension == "aar" }
			.sortedBy { it.file.absolutePath }
			.mapNotNull { artifact ->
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
					"bind" to (id in bound),
					"javaArtifact" to "${id.group}:${id.module}:${id.version}" + (classifier?.let { ":$it" } ?: "")
				)
			}
		return JsonOutput.toJson(mapOf("schemaVersion" to 1, "includeProjectOutputs" to true, "outputs" to outputs))
	}
}
