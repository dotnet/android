import groovy.json.JsonOutput
import org.gradle.api.artifacts.ExternalModuleDependency
import org.gradle.api.artifacts.component.ModuleComponentIdentifier
import org.gradle.api.artifacts.component.ModuleComponentSelector
import org.gradle.api.artifacts.result.ResolvedArtifactResult
import org.gradle.api.artifacts.result.ResolvedComponentResult
import org.gradle.api.artifacts.result.ResolvedDependencyResult
import org.gradle.api.artifacts.result.ResolvedVariantResult
import org.gradle.api.attributes.Category

data class NetAndroidApiArtifact(val classifier: String?, val capabilities: Set<String>)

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
	require(assembleTask.startsWith("assemble")) {
		"Expected an Android assemble task, got '$requested'."
	}
	fun kotlinStdlibDeclarations() = target.configurations.findByName("api")?.dependencies
		.orEmpty().filter { it.group == "org.jetbrains.kotlin" && it.name == "kotlin-stdlib" }
	var declaredStdlib = emptyList<Dependency>()
	afterEvaluate {
		declaredStdlib = kotlinStdlibDeclarations()
	}
	fun configureExport() {
		// AGP adds the implicit Kotlin runtime in its afterEvaluate callback. Keep it
		// in the runtime export, but do not treat it as a user API declaration.
		var implicitStdlib = emptyList<Dependency>()
		afterEvaluate {
			implicitStdlib = kotlinStdlibDeclarations().filter { dependency -> declaredStdlib.none { it === dependency } }
		}
		gradle.projectsEvaluated {
			val userApiModules = mutableMapOf<String, MutableList<Pair<String, NetAndroidApiArtifact>>>()
			target.configurations.filter { it.name.endsWith("Api", ignoreCase = true) }.forEach { api ->
				api.allDependencies.filterIsInstance<ExternalModuleDependency>()
					.filter {
						val category = it.attributes.getAttribute(Category.CATEGORY_ATTRIBUTE)?.name
						category != Category.REGULAR_PLATFORM && category != Category.ENFORCED_PLATFORM &&
							implicitStdlib.none { implicit -> implicit === it }
					}.forEach { dependency ->
						val module = "${dependency.group}:${dependency.name}"
						val capabilities = dependency.requestedCapabilities
							.map { "${it.group}:${it.name}" }.toSet()
						val declaredArtifacts = dependency.artifacts.map {
							NetAndroidApiArtifact(it.classifier, capabilities)
						}.ifEmpty { listOf(NetAndroidApiArtifact(null, capabilities)) }
						userApiModules.getOrPut(api.name) { mutableListOf() }
							.addAll(declaredArtifacts.map { module to it })
					}
			}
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
					val apiModules = runtime.hierarchy.flatMap { userApiModules[it.name].orEmpty() }
						.groupBy({ it.first }, { it.second })
					val artifacts = runtime.incoming.artifactView { lenient(false) }.artifacts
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
	fun variantCapabilities(variant: ResolvedVariantResult): Set<String> =
		variant.capabilities.map { "${it.group}:${it.name}:${it.version}" }.toSet()

	fun manifest(
		resolved: Set<ResolvedArtifactResult>,
		root: ResolvedComponentResult,
		apiModules: Map<String, List<NetAndroidApiArtifact>>,
	): String {
		val libraries = resolved.filter { it.file.extension == "jar" || it.file.extension == "aar" }
		fun key(id: ModuleComponentIdentifier) = "${id.group}:${id.module}"
		val artifactModules = libraries.mapNotNull { (it.id.componentIdentifier as? ModuleComponentIdentifier)?.let(::key) }.toSet()
		val bound = mutableSetOf<Pair<String, String?>>()
		val boundVariants = mutableSetOf<Pair<String, Set<String>>>()
		for (dependency in root.dependencies.filterIsInstance<ResolvedDependencyResult>()) {
			val selector = dependency.requested as? ModuleComponentSelector ?: continue
			if (dependency.isConstraint) continue
			val declarations = apiModules["${selector.group}:${selector.module}"] ?: continue
			val component = dependency.selected
			val id = component.id as? ModuleComponentIdentifier ?: continue
			for (declaration in declarations) {
				if (declaration.capabilities.isEmpty()) {
					bound.add(key(id) to declaration.classifier)
				} else if (dependency.resolvedVariant.capabilities.any {
					"${it.group}:${it.name}" in declaration.capabilities
				}) {
					boundVariants.add(key(id) to variantCapabilities(dependency.resolvedVariant))
				}
			}
			// A metadata-only Kotlin module can forward to a single platform module.
			if (declarations.any { it.classifier == null } && key(id) !in artifactModules) {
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
			val artifactName = artifact.id.javaClass.methods
				.firstOrNull { it.name == "getName" && it.parameterCount == 0 }?.invoke(artifact.id)
			fun artifactProperty(name: String): String? = artifactName?.javaClass?.methods
				?.firstOrNull { it.name == "get$name" && it.parameterCount == 0 }?.invoke(artifactName) as? String
			val selectorName = artifactProperty("Name")
			val selectorType = artifactProperty("Type")
			val selectorExtension = artifactProperty("Extension")
			val metadataClassifier = artifactProperty("Classifier")
			val prefix = "${id.module}-${id.version}-"
			val name = artifact.file.nameWithoutExtension
			// Gradle module metadata variants do not always expose a classifier in the artifact identifier.
			val classifier = metadataClassifier ?: name.removePrefix(prefix).takeIf { it != name && it.isNotEmpty() }
			val artifactCapabilities = variantCapabilities(artifact.variant)
			val selectedCapabilities = artifact.variant.capabilities
				.filterNot { it.group == id.group && it.name == id.module && it.version == id.version }
				.sortedWith(compareBy({ it.group }, { it.name }, { it.version }))
				.map { mapOf("group" to it.group, "name" to it.name, "version" to it.version) }
			val selectedAttributes = artifact.variant.attributes.keySet()
				// artifactType selects the file artifact; "kind" already preserves its extension.
				.filterNot { it.name == "artifactType" }
				.sortedBy { it.name }
				.mapNotNull { attribute ->
					val value = artifact.variant.attributes.getAttribute(attribute) ?: return@mapNotNull null
					val valueString = when (value) {
						is org.gradle.api.Named -> value.name
						is Enum<*> -> value.name
						else -> value.toString()
					}
					mapOf("name" to attribute.name, "type" to attribute.type.name, "value" to valueString)
				}
			mapOf(
				"path" to artifact.file.absolutePath,
				"kind" to artifact.file.extension,
				"origin" to "dependency",
				"bind" to ((key(id) to classifier) in bound || (key(id) to artifactCapabilities) in boundVariants),
				"javaArtifact" to "${id.group}:${id.module}:${id.version}" + (classifier?.let { ":$it" } ?: ""),
				"artifactSelector" to if (selectorName != null && selectorType != null && selectorExtension != null) {
					mapOf("name" to selectorName, "type" to selectorType, "extension" to selectorExtension, "classifier" to metadataClassifier)
				} else null,
				"variantCapabilities" to selectedCapabilities,
				"variantAttributes" to selectedAttributes
			)
		}
		return JsonOutput.toJson(mapOf("schemaVersion" to 1, "includeProjectOutputs" to true, "outputs" to dependencies))
	}
}
