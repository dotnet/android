import groovy.json.JsonOutput
import org.gradle.api.artifacts.ProjectDependency
import org.gradle.api.artifacts.ModuleDependency
import org.gradle.api.artifacts.component.ModuleComponentIdentifier
import org.gradle.api.artifacts.component.ModuleComponentSelector
import org.gradle.api.artifacts.result.ResolvedDependencyResult
import org.gradle.api.attributes.Category
import org.gradle.api.tasks.compile.JavaCompile
import org.gradle.api.tasks.bundling.Jar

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
			val output = file(properties.getValue("netAndroidBuildDirOverride"))
			val classpath = file("$output/compile-classpath.txt")
			if (classpath.exists()) {
				target.dependencies.add("compileOnly", target.files(classpath.readLines().filter { it.isNotBlank() }))
			}
			val taskPath = ":" + properties.getValue("netAndroidAssembleTask").trimStart(':')
			val modulePath = taskPath.substringBeforeLast(':').ifEmpty { ":" }
			if (path == modulePath && properties["netAndroidBind"] != "false" && file("$output/javasource-bound").exists()) {
				val sets = android.javaClass.getMethod("getSourceSets").invoke(android) as org.gradle.api.NamedDomainObjectContainer<*>
				val main = sets.getByName("main") ?: error("Missing main source set")
				val java = main.javaClass.getMethod("getJava").invoke(main)
				java.javaClass.getMethod("srcDir", Any::class.java).invoke(java, file("$output/javasource-bound"))
			}
			target.tasks.withType(JavaCompile::class.java).configureEach {
				options.compilerArgs.add("-parameters")
			}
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
	val apiModules = mutableSetOf<String>()
	// Capture declarations before AGP adds defaults such as Kotlin's standard library.
	afterEvaluate {
		apiModules.addAll(target.configurations.filter {
			it.name == "api" || it.name == "${variant}Api" ||
				(it.name.endsWith("Api") && variant.startsWith(it.name.removeSuffix("Api"), ignoreCase = true))
		}.flatMap { it.dependencies }.filterIsInstance<ModuleDependency>()
			.filter {
				val category = it.attributes.getAttribute(Category.CATEGORY_ATTRIBUTE)?.name
				category != Category.REGULAR_PLATFORM && category != Category.ENFORCED_PLATFORM && it !is ProjectDependency
			}.map { "${it.group}:${it.name}" })
	}
	plugins.withId("com.android.library") {
		afterEvaluate {
			val resolve = properties["netAndroidResolveDependencies"] != "false"
			val output = target.file(properties.getValue("netAndroidBuildDirOverride"))
			fun sources(name: String): List<java.io.File> {
				val list = target.file("$output/javasource-$name.txt")
				return if (list.exists()) list.readLines().filter { it.isNotBlank() }.map { target.file(it) } else emptyList()
			}
			val boundSources = sources("bound")
			val unboundSources = sources("unbound")
			val javaOutputs = mutableListOf<Map<String, Any>>()
			val javaJars = mutableListOf<org.gradle.api.tasks.TaskProvider<Jar>>()
			if (boundSources.isNotEmpty() || unboundSources.isNotEmpty()) {
				val mainJava = target.tasks.named("compile${configuration}JavaWithJavac", JavaCompile::class.java)
				val mainClasspath = target.files(mainJava.map { it.classpath }, mainJava.flatMap { it.destinationDirectory })
				target.tasks.findByName("compile${configuration}Kotlin")?.let { mainClasspath.from(it.outputs.files) }
				fun compileJava(name: String, sources: List<java.io.File>, bind: Boolean): org.gradle.api.tasks.TaskProvider<JavaCompile> {
					val compile = target.tasks.register("netAndroidCompile${name}Java", JavaCompile::class.java) {
						source(sources)
						classpath = mainClasspath
						dependsOn(mainJava)
						options.bootstrapClasspath = mainJava.get().options.bootstrapClasspath
						javaCompiler.set(mainJava.flatMap { it.javaCompiler })
						options.encoding = mainJava.get().options.encoding
						options.compilerArgumentProviders.addAll(mainJava.get().options.compilerArgumentProviders)
						sourceCompatibility = mainJava.get().sourceCompatibility
						targetCompatibility = mainJava.get().targetCompatibility
						destinationDirectory.set(target.layout.buildDirectory.dir("intermediates/net-android-${name.lowercase()}"))
					}
					val jarFile = target.file("$output/outputs/net-android-${if (bind) "javasource-bound" else "unbound"}.jar")
					val jar = target.tasks.register("netAndroidJar$name", Jar::class.java) {
						from(compile.flatMap { it.destinationDirectory })
						archiveFileName.set(jarFile.name)
						destinationDirectory.set(jarFile.parentFile)
					}
					javaJars.add(jar)
					javaOutputs.add(mapOf("path" to jarFile.absolutePath, "kind" to "jar", "origin" to "javasource", "bind" to bind))
					return compile
				}
				val bound = if (properties["netAndroidBind"] == "false" && boundSources.isNotEmpty())
					compileJava("JavaSourceBound", boundSources, true) else null
				if (unboundSources.isNotEmpty()) {
					val unbound = compileJava("Unbound", unboundSources, false)
					if (bound != null) unbound.configure {
						classpath = classpath.plus(target.files(bound.flatMap { it.destinationDirectory }))
						dependsOn(bound)
					}
				}
			}
			val sourceDirectory = target.file("src")
			val hasSources = (properties["netAndroidBind"] != "false" && boundSources.isNotEmpty()) ||
				(sourceDirectory.exists() && sourceDirectory.walkTopDown().any { it.isFile })
			val runtime = target.configurations.getByName("${variant}RuntimeClasspath")
			val hasProjectDependencies = runtime.allDependencies.any { it is ProjectDependency }
			val assemble = !resolve || hasSources || hasProjectDependencies
			val artifacts = runtime.incoming.artifactView { lenient(false) }.artifacts
			val content = if (!resolve) target.providers.provider { JsonOutput.toJson(mapOf("schemaVersion" to 1, "outputs" to javaOutputs)) }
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
					if (id == null) null else mapOf(
						"path" to artifact.file.absolutePath,
						"kind" to artifact.file.extension,
						"origin" to "dependency",
						"bind" to (key(id) in bound),
						"javaArtifact" to "${id.group}:${id.module}:${id.version}"
					)
				}
				JsonOutput.toJson(mapOf("schemaVersion" to 1, "includeProjectOutputs" to assemble, "outputs" to (dependencies + javaOutputs)))
			}
			val manifest = target.file(properties.getValue("netAndroidDependencyManifest"))
			target.tasks.register("netAndroidBuild") {
				if (assemble) {
					dependsOn("assemble$configuration")
				}
				dependsOn(javaJars)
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
