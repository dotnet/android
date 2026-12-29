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

val netAndroidProperties = gradle.startParameter.projectProperties
if (gradle.parent == null) netAndroidProperties["netAndroidDependencyManifest"]?.let { manifestPath ->
	val requested = netAndroidProperties.getValue("netAndroidAssembleTask")
	val assembleTask = requested.substringAfterLast(':')
	require(assembleTask.startsWith("assemble")) { "Expected an Android assemble task, got '$requested'." }

	var modulePath: String? = null
	var scopeProjects = emptySet<Project>()
	gradle.projectsLoaded {
		val currentDir = (gradle.startParameter.projectDir ?: gradle.startParameter.currentDir).canonicalFile
		val current = rootProject.allprojects.firstOrNull { it.projectDir.canonicalFile == currentDir } ?: rootProject
		if (requested.contains(':')) {
			val prefix = requested.substringBeforeLast(':')
			val resolved = when {
				requested.startsWith(":") -> prefix.ifEmpty { ":" }
				current.path == ":" -> ":$prefix"
				else -> "${current.path}:$prefix"
			}
			modulePath = resolved
			scopeProjects = setOfNotNull(rootProject.findProject(resolved))
		} else {
			scopeProjects = current.allprojects
		}
	}

	val androidProjects = mutableMapOf<Project, List<Dependency>>()
	val applicationProjects = mutableSetOf<Project>()
	gradle.beforeProject {
		val target = this
		if (target !in scopeProjects) return@beforeProject
		fun stdlibApi() = target.configurations.findByName("api")?.dependencies.orEmpty()
			.filter { it.group == "org.jetbrains.kotlin" && it.name == "kotlin-stdlib" }
		var declaredStdlib = emptyList<Dependency>()
		afterEvaluate { declaredStdlib = stdlibApi() }
		fun trackAndroid(application: Boolean = false) {
			// AGP adds kotlin-stdlib to api in its afterEvaluate; export it at runtime, but do not bind it.
			afterEvaluate {
				androidProjects[target] = stdlibApi().filter { d -> declaredStdlib.none { it === d } }
				if (application) applicationProjects.add(target)
			}
		}
		plugins.withId("com.android.library") { trackAndroid() }
		plugins.withId("com.android.application") { trackAndroid(application = true) }
	}

	gradle.projectsEvaluated {
		val matches = androidProjects.keys.filter { it.tasks.findByName(assembleTask) != null }
		require(matches.isNotEmpty()) { "'$requested' does not select an Android module with task '$assembleTask'." }
		require(matches.size == 1) {
			"'$requested' selects multiple Android modules (${matches.joinToString { it.path }}). Specify a module-qualified task."
		}
		val target = matches.single()
		val implicitStdlib = androidProjects[target].orEmpty()
		val visited = mutableSetOf<Task>()
		fun runtimes(task: Task): List<Configuration> {
			if (!visited.add(task)) return emptyList()
			val variant = task.name.removePrefix("assemble").replaceFirstChar { it.lowercaseChar() }
			target.configurations.findByName("${variant}RuntimeClasspath")?.let { return listOf(it) }
			return task.taskDependencies.getDependencies(task)
				.filter { it.project == target && it.name.startsWith("assemble") }
				.flatMap(::runtimes)
		}
		val assemble = target.tasks.getByName(assembleTask)
		val selected = runtimes(assemble)
		require(selected.isNotEmpty()) { "'$requested' does not select an Android variant with a runtime classpath." }
		val manifest = rootProject.file(manifestPath)
		val export = target.tasks.register("netAndroidBuild") {
			dependsOn(assemble)
			val content = if (target in applicationProjects) {
				// Application outputs are APKs; their runtime dependencies are already packaged.
				target.providers.provider { JsonOutput.toJson(mapOf("schemaVersion" to 1, "includeProjectOutputs" to true, "outputs" to emptyList<Any>())) }
			} else {
				val manifests = selected.map { runtime ->
					val apiConfig = target.configurations.findByName("${runtime.name.removeSuffix("RuntimeClasspath")}ApiElements")
					val apiModules = apiConfig?.allDependencies.orEmpty()
						.filterIsInstance<ExternalModuleDependency>()
						.filter {
							val category = it.attributes.getAttribute(Category.CATEGORY_ATTRIBUTE)?.name
							category != Category.REGULAR_PLATFORM && category != Category.ENFORCED_PLATFORM &&
								implicitStdlib.none { implicit -> implicit === it }
						}.map { "${it.group}:${it.name}" }.toSet()
					val artifacts = runtime.incoming.artifactView {
						componentFilter { it is ModuleComponentIdentifier }
					}.artifacts
					inputs.files(artifacts.artifactFiles)
					artifacts.resolvedArtifacts.zip(runtime.incoming.resolutionResult.rootComponent) { resolved, root ->
						NetAndroidDependencies.manifest(resolved, root, apiModules)
					}
				}
				// .NET consumes one payload. Combining different classpaths would mix variant-specific artifacts.
				manifests.reduce { first, next ->
					first.zip(next) { left, right ->
						require(left == right) { "'$requested' selects variants with different dependencies. Select a single Android variant." }
						left
					}
				}
			}
			inputs.property("dependencyManifest", content)
			outputs.file(manifest)
			doLast {
				manifest.parentFile.mkdirs()
				manifest.writeText(content.get())
			}
		}
		if (modulePath == null && target != rootProject) {
			rootProject.tasks.register("netAndroidBuild") { dependsOn(export) }
		}
	}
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
