#!/usr/bin/env python3
"""Selects the Azure DevOps test stages to run for a pull request.

Reads NUL-separated changed paths (`git diff --name-only -z`) from stdin,
maps each path to test targets with a static longest-prefix rule table, and
emits `RunXxxTests` output variables for the `classify_changes` stage. Paths
without a rule select every stage (fail open).

This is a trial; to roll it back, remove the call in azure-pipelines-public.yaml.
"""

import posixpath
import sys

ALL = (
	"build_tasks_modern", "base_tasks", "android_sdk_tools", "sdk_analysis", "aidl",
	"generator", "generator_tools", "bytecode", "api_xml_adjuster", "java_type_system",
	"java_source", "java_callable_wrappers", "source_writer", "maven",
	"msbuild_host", "msbuild_device", "runtime_device", "jcwgen_device",
)

B = "build_tasks_modern"
H = "msbuild_host"
D = "msbuild_device"
R = "runtime_device"
J = "jcwgen_device"
HEAVY = (H, D, R, J)
APP_BUILD = (H, D)
GEN_STACK = ("generator",) + HEAVY  # generator builds Mono.Android bindings + binding projects
JCW_STACK = ("java_callable_wrappers", "generator", B) + HEAVY

# Sentinel meaning "select everything".
EVERYTHING = ("*",)

# (prefix, targets, reason). Longest matching prefix wins. A prefix ending in "/"
# matches a directory; otherwise it matches an exact path or a file-name prefix.
RULES = [
	# ---------------- Global build infrastructure -> ALL ----------------
	("Configuration.props", EVERYTHING, "global build configuration"),
	("Configuration.Override.props.in", EVERYTHING, "global build configuration"),
	("Directory.Build.props", EVERYTHING, "global MSBuild import"),
	("Directory.Build.targets", EVERYTHING, "global MSBuild import"),
	("before.Microsoft.Android.sln.targets", EVERYTHING, "solution-level MSBuild import"),
	("Makefile", EVERYTHING, "top-level build driver"),
	("build.sh", EVERYTHING, "top-level build driver"),
	("build.cmd", EVERYTHING, "top-level build driver"),
	("dotnet-local.sh", EVERYTHING, "local SDK test driver"),
	("dotnet-local.cmd", EVERYTHING, "local SDK test driver"),
	("global.json", EVERYTHING, "SDK/Arcade pin"),
	("NuGet.config", EVERYTHING, "package feeds"),
	("Microsoft.Android.slnx", EVERYTHING, "solution file"),
	("Microsoft.Android-Tests.slnx", EVERYTHING, "solution file"),
	("Microsoft.Android.Build.Tasks.slnx", EVERYTHING, "solution file"),
	("product.snk", EVERYTHING, "strong-name key"),
	("msfinal.pub", EVERYTHING, "strong-name key"),
	(".gitmodules", EVERYTHING, "submodule pins"),
	(".editorconfig", EVERYTHING, "analyzer/formatting config affects every compile"),
	(".gitattributes", EVERYTHING, "line-ending config can affect generated/compared files"),
	("eng/", EVERYTHING, "Arcade/dependency versions"),
	("external/", EVERYTHING, "external submodules"),
	("build-tools/automation/", EVERYTHING, "CI pipeline definitions"),
	("build-tools/scripts/", EVERYTHING, "shared MSBuild/build scripts"),
	("build-tools/xa-prep-tasks/", EVERYTHING, "prep tasks (also compiled into Xamarin.Android.Build.Tasks)"),
	("build-tools/Xamarin.Android.Tools.BootstrapTasks/", EVERYTHING, "bootstrap build tasks used throughout the build (+ base_tasks references it)"),
	("build-tools/create-packs/", EVERYTHING, "SDK pack creation / local workload"),
	("build-tools/installers/", EVERYTHING, "SDK installer contents (imported by Xamarin.Android.Build.Tasks)"),
	("build-tools/banned-apis/", EVERYTHING, "banned API analyzer config"),
	("build-tools/gradle/", EVERYTHING, "gradle wrapper used by Java tool builds"),
	("build-tools/gradle-composite/", HEAVY, "Gradle composite build for bundletool, manifestmerger, proguard-android, java-source-utils"),
	("build-tools/mono-android-docs/", HEAVY, "built by Mono.Android.targets"),
	("build-tools/debian-metadata/", EVERYTHING, "packaging metadata"),
	("build-tools/build-tools-inventory/", EVERYTHING, "build tooling inventory"),

	# ---------------- Inert ----------------
	("Documentation/", (), "documentation"),
	("docs/", (), "documentation"),
	(".github/", (), "GitHub docs/agents/skills/templates (CI tests run in Azure DevOps)"),
	(".github/workflows/", (), "GitHub Actions workflows are not Azure DevOps build inputs"),
	(".vscode/", (), "editor settings"),
	(".gdn/", (), "compliance tooling config"),
	(".lgtm.yml", (), "code-scanning config"),
	(".gitignore", (), "git ignore list"),
	("Localize/", (), "auto-generated localization files"),
	("README.md", (), "documentation"),
	("AGENTS.md", (), "agent guidance"),
	("CODE-OF-CONDUCT.md", (), "documentation"),
	("SECURITY.md", (), "documentation"),
	("LICENSE.TXT", (), "license text"),
	("THIRD-PARTY-NOTICES.TXT", (), "license notices"),
	("es-metadata.yml", (), "repo metadata"),

	# ---------------- Java.Interop-family libraries ----------------
	("src/Xamarin.SourceWriter/", ("source_writer",) + GEN_STACK, "SourceWriter -> generator -> Mono.Android/binding builds"),
	("src/Xamarin.Android.Tools.Bytecode/", ("bytecode",) + GEN_STACK, "Bytecode -> class-parse/generator -> Mono.Android/binding builds"),
	("src/class-parse/", ("bytecode",) + GEN_STACK, "class-parse tool -> create-android-api/binding builds"),
	("src/Xamarin.Android.Tools.ApiXmlAdjuster/", ("api_xml_adjuster", "java_source") + GEN_STACK, "ApiXmlAdjuster -> JavaSource, api-xml-adjuster tool, generator"),
	("src/Java.Interop.Tools.JavaSource/", ("java_source",) + GEN_STACK, "JavaSource -> generator"),
	("src/Java.Interop.Tools.JavaTypeSystem/", ("java_type_system",) + GEN_STACK, "JavaTypeSystem -> generator"),
	("src/Java.Interop.Tools.Cecil/", ("java_type_system",) + JCW_STACK, "Cecil -> JavaTypeSystem, JCW, generator, Xamarin.Android.Build.Tasks"),
	("src/Java.Interop.Tools.Diagnostics/", ("java_type_system",) + JCW_STACK, "Diagnostics -> Cecil, JCW, generator, Xamarin.Android.Build.Tasks"),
	("src/Java.Interop.Localization/", EVERYTHING, "Localization referenced by most Java.Interop tools and Microsoft.Android.Build.Tasks"),
	("src/Java.Interop.Tools.Generator/", ("generator_tools",) + GEN_STACK, "Tools.Generator -> generator"),
	("src/Xamarin.Android.Tools.AnnotationSupport/", GEN_STACK, "AnnotationSupport -> generator"),
	("src/generator/", GEN_STACK, "generator builds Mono.Android and binding projects"),
	("src/Java.Interop.Tools.JavaCallableWrappers/", JCW_STACK, "JCW -> generator, Xamarin.Android.Build.Tasks, TrimmableTypeMap (Crc64Helper), Mono.Android"),
	("src/Java.Interop.Tools.TypeNameMappings/", JCW_STACK, "TypeNameMappings compiled into JCW and Mono.Android"),
	("src/Java.Interop.NamingCustomAttributes/", JCW_STACK, "NamingCustomAttributes projitems imported by JCW, XABT, Mono.Android"),
	("src/Xamarin.Android.NamingCustomAttributes/", JCW_STACK, "naming attributes compiled into Mono.Android/XABT"),
	("src/Java.Interop/", ("generator", "java_callable_wrappers") + HEAVY, "Java.Interop core: generator/JCW tests reference it; ships on device"),
	("src/Java.Interop.Tools.Maven/", ("maven", B) + APP_BUILD, "Maven -> Microsoft.Android.Build.Tasks / XABT (AndroidMavenLibrary)"),
	("src/Xamarin.Android.Tools.Aidl/", ("aidl",) + APP_BUILD, "Aidl -> Xamarin.Android.Build.Tasks"),

	# ---------------- Android tooling / build tasks ----------------
	("src/Xamarin.Android.Tools.AndroidSdk/", ("android_sdk_tools", B) + HEAVY, "AndroidSdk -> MABT, XABT, Microsoft.Android.Run, test runners"),
	("src/Microsoft.Android.Run/", ("android_sdk_tools",) + HEAVY, "Microsoft.Android.Run: compiled into AndroidSdk-Tests and TestRunner.Core; runs apps"),
	("src/Microsoft.Android.Build.BaseTasks/", ("base_tasks", B) + HEAVY, "BaseTasks -> MABT, XABT, TrimmableTypeMap"),
	("src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/NativeToolTestHelper", (B, H), "NativeToolTestHelper*.cs also compiled into Xamarin.Android.Build.Tests"),
	("src/Microsoft.Android.Build.Tasks/Tests/", (B,), "Microsoft.Android.Build.Tasks tests"),
	("src/Microsoft.Android.Build.Tasks/", (B,) + HEAVY, "Microsoft.Android.Build.Tasks ships in SDK; R8Mapping.cs also compiled into MSBuildDeviceIntegration"),
	("src/Microsoft.Android.Sdk.TrimmableTypeMap/", (B,) + HEAVY, "TrimmableTypeMap referenced by MABT and its tests; ships in SDK"),
	("src/Microsoft.Android.Sdk.Analysis/Tests/", ("sdk_analysis",), "analyzer tests"),
	("src/Microsoft.Android.Sdk.Analysis/", ("sdk_analysis",) + HEAVY, "analyzers ship in the SDK and run in every app build"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/Utilities/", (B, H, D), "test utilities compiled into MABT tests and MSBuildDeviceIntegration"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/Resources/R.txt", (B, H), "R.txt embedded in MABT tests"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/Resources/mam.", (B, H), "MAM remapping files also used by MABT tests"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/App.config", (H, D), "App.config shared with MSBuildDeviceIntegration"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/", (H,), "Xamarin.Android.Build.Tests"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.ProjectTools/Resources/Base/Image.9.png", (H, D, R), "image also used by Mono.Android.NET-Tests"),
	("src/Xamarin.Android.Build.Tasks/Tests/", (H, D), "Xamarin.ProjectTools / test infra used by host and device MSBuild tests"),
	("src/Xamarin.Android.Build.Tasks/", (B,) + HEAVY, "XABT tasks/targets ship in SDK; MABT tests load its targets, Utilities and Resources"),
	("src/Xamarin.Android.Build.Debugging.Tasks/", (B,) + APP_BUILD, "debugging tasks (AndroidHelper/Resources compiled into MABT)"),
	("src/Xamarin.Installer.Build.Tasks/", APP_BUILD, "installer tasks referenced by Xamarin.Android.Build.Tests"),
	("src/AndroidBuildConfig/", HEAVY, "referenced by XABT and Xamarin.Android.Build.Tests"),

	# ---------------- Runtime / SDK contents ----------------
	("src/Mono.Android/", HEAVY, "Mono.Android bindings ship in SDK and run on device"),
	("src/Microsoft.Android.Runtime.NativeAOT/", HEAVY, "NativeAOT runtime assembly"),
	("src/Microsoft.Android.TypeMaps.Ref/", HEAVY, "typemap reference assembly"),
	("src/native/", (B,) + HEAVY, "native runtime; MABT tests compile native sources and locate repo via native.targets"),
	("src/java-runtime/", (B,) + HEAVY, "java runtime jar; MABT tests load java-runtime.targets"),
	("src/r8/", HEAVY, "d8/r8 tooling used in app builds"),
	("src/manifestmerger/", HEAVY, "manifest merger used in app builds"),
	("src/java-source-utils/", HEAVY, "Java tool used in Mono.Android and binding builds"),
	("src/aapt2/", HEAVY, "aapt2 provisioning"),
	("src/bundletool/", HEAVY, "bundletool provisioning"),
	("src/androidsdk/", (B,) + HEAVY, "Android SDK/NDK provisioning"),
	("src/openjdk/", (B,) + HEAVY, "JDK provisioning"),
	("src/proguard-android/", HEAVY, "ProGuard config shipped in SDK"),
	("src/workloads/", HEAVY, "workload manifests"),
	("src/Microsoft.Android.Templates/", HEAVY, "templates embedded in XABT"),
	("src/Microsoft.Android.Sdk.ILLink/", HEAVY, "ILLink steps used in app builds"),
	("src/Xamarin.AndroidTools/", HEAVY, "SDK tooling"),
	("src/mono.pub", HEAVY, "signing key used in SDK build"),
	("src/utils/", GEN_STACK, "shared sources compiled into generator and XABT"),
	("src-ThirdParty/", (B,) + HEAVY, "third-party sources compiled into XABT and MABT"),

	# ---------------- build-tools that generate Mono.Android / Java.Interop ----------------
	("build-tools/api-xml-adjuster/", HEAVY, "api-xml-adjuster tool builds Mono.Android API"),
	("build-tools/create-android-api/", HEAVY, "creates Mono.Android API description"),
	("build-tools/api-merge/", HEAVY, "merges Mono.Android API"),
	("build-tools/jnienv-gen/", HEAVY, "generates JNIEnv glue for Mono.Android"),
	("build-tools/java-interop-jnienv-gen/", ("generator", "java_callable_wrappers") + HEAVY, "generates Java.Interop JniEnvironment code"),
	("build-tools/trim-analyzers/", ("generator", "java_callable_wrappers") + HEAVY, "trim analyzers referenced by Java.Interop"),
	("build-tools/enumification-helpers/", HEAVY, "Mono.Android enumification data"),
	("build-tools/android-platform-support/", HEAVY, "Android platform support data"),
	("build-tools/manifest-attribute-codegen/", (B,) + HEAVY, "generates manifest attribute code for Mono.Android/XABT"),

	# ---------------- Test projects ----------------
	("tests/Microsoft.Android.Build.BaseTasks-Tests/", ("base_tasks",), "test project"),
	("tests/Xamarin.Android.Tools.AndroidSdk-Tests/", ("android_sdk_tools",), "test project"),
	("tests/Xamarin.Android.Tools.Aidl-Tests/", ("aidl",), "test project"),
	("tests/generator-Tests/", ("generator",), "test project"),
	("tests/Java.Interop.Tools.Generator-Tests/", ("generator_tools",), "test project"),
	("tests/Xamarin.Android.Tools.Bytecode-Tests/kotlin-gradle", ("bytecode", "generator"), "kotlin-gradle.targets imported by generator-Tests"),
	("tests/Xamarin.Android.Tools.Bytecode-Tests/", ("bytecode",), "test project"),
	("tests/Xamarin.Android.Tools.ApiXmlAdjuster-Tests/", ("api_xml_adjuster",), "test project"),
	("tests/Java.Interop.Tools.JavaTypeSystem-Tests/", ("java_type_system",), "test project"),
	("tests/Java.Interop.Tools.JavaSource-Tests/", ("java_source",), "test project"),
	("tests/Java.Interop.Tools.JavaCallableWrappers-Tests/", ("java_callable_wrappers",), "test project"),
	("tests/Xamarin.SourceWriter-Tests/", ("source_writer",), "test project"),
	("tests/Java.Interop.Tools.Maven-Tests/", ("maven",), "test project"),
	("tests/TestData/", ("api_xml_adjuster", "java_type_system", "java_source", "generator"), "shared Java API test data"),
	("tests/MSBuildDeviceIntegration/", (D,), "test project"),
	("tests/Mono.Android-Tests/Java.Interop-Tests/Java.Interop/JniReferenceLeakMeasurement.cs", (R, J), "also compiled into JcwGen-Tests"),
	("tests/Mono.Android-Tests/Mono.Android-Tests/Xamarin.Android.Net/LocalTestServers.cs", (R, D), "also read by MSBuildDeviceIntegration"),
	("tests/Mono.Android-Tests/", (R,), "Mono.Android.NET-Tests and referenced libraries"),
	("tests/TestRunner.Core/", (R, J), "instrumentation runner used by device test apps"),
	("tests/TestRunner.MSTest.Android/", (R, J), "MSTest runner used by Mono.Android.NET-Tests and JcwGen-Tests"),
	("tests/Mono.Android-Tests.Gradle/", (R,), "Gradle project built by Mono.Android.NET-Tests"),
	("tests/TrimmingTests/", (D,), "TrimmingTests run in the MSBuild device tests stage"),
	("tests/StartupHook/", (R,), "referenced by Mono.Android.NET-Tests"),
	("tests/CodeGen-Binding/", (J,), "JcwGen-Tests and its binding libraries"),
	("tests/CodeBehind/", (H,), "CodeBehindTests builds tests/CodeBehind"),
	("tests/Utilities/", (B,) + HEAVY, "compiled into XABT, Xamarin.Android.Build.Tests and MSBuildDeviceIntegration"),
	("tests/api-compatibility/", HEAVY, "API compat check runs during Mono.Android build"),
	("tests/Android.Benchmarks/", (), "benchmarks: no catalog target"),
	("tests/Xamarin.Android.Tools.Benchmarks/", (), "benchmarks: no catalog target"),
	("tests/msbuild-times-reference/", (), "timing reference data: no catalog target"),

	# ---------------- Misc ----------------
	("samples/NativeAOT/", (D,), "built by MSBuildDeviceIntegration"),
	("samples/HelloWorld/", APP_BUILD + (R,), "HelloWorld is built by the package tests stage"),
	("samples/", APP_BUILD, "sample apps (conservative)"),
	("tools/workload-dependencies/", (H,), "workload dependency generator (conservative)"),
]

# Inert documentation files appearing deeper in the tree (only when not under a
# directory whose contents may be packaged or consumed as test data).
_INERT_BASENAMES = {"README.md", "CHANGELOG.md", "CONTRIBUTING.md"}
_NON_INERT_MARKERS = ("tests/", "Resources/", "TestData/", "build-tools/create-packs/", "Templates/")


def _normalize (path):
	p = path.strip ().replace ("\\", "/")
	while p.startswith ("./"):
		p = p [2:]
	p = p.lstrip ("/")
	return posixpath.normpath (p) if p else ""


def _split_paths (entry):
	if not isinstance (entry, str):
		return []
	for sep in ("\t", " -> ", " => "):
		if sep in entry:
			return [e for e in (_normalize (x) for x in entry.split (sep)) if e and e != "."]
	n = _normalize (entry)
	return [n] if n and n != "." else []


def _matches (prefix, path):
	if prefix.endswith ("/"):
		return path.startswith (prefix)
	return path == prefix or path.startswith (prefix)


def classify (path):
	base = posixpath.basename (path)
	if base in _INERT_BASENAMES and not any (m in path + "/" for m in _NON_INERT_MARKERS):
		return (base, (), "documentation file")
	best = None
	for prefix, targets, reason in RULES:
		if _matches (prefix, path) and (best is None or len (prefix) > len (best [0])):
			best = (prefix, targets, reason)
	if best is not None:
		return best
	return (None, EVERYTHING, "unmatched path: fail open")


def select (changed_files):
	reasons = {}

	def add (target, why):
		lst = reasons.setdefault (target, [])
		if why not in lst:
			lst.append (why)

	for entry in changed_files or []:
		for path in _split_paths (entry):
			prefix, targets, reason = classify (path)
			why = f"{path}: {reason}" + (f" [{prefix}]" if prefix else "")
			if targets == EVERYTHING:
				for t in ALL:
					add (t, why)
			else:
				for t in targets:
					add (t, why)
	order = {t: i for i, t in enumerate (ALL)}
	targets = sorted (reasons, key=lambda t: order [t])
	return {"targets": targets, "reasons": {t: sorted (reasons [t]) for t in targets}}


# Test stages gated by this script, and the targets each stage covers.
# Targets without a stage (e.g. generator, bytecode) run in the build stages.
STAGES = (
	("RunPackageTests", (R, J, "aidl"), "Package Tests (Mono.Android.NET-Tests, JcwGen-Tests, Aidl-Tests, HelloWorld)"),
	("RunMSBuildTests", (H,), "Linux Tests and MSBuild Tests (Xamarin.Android.Build.Tests)"),
	("RunMSBuildDeviceTests", (D,), "MSBuild Device Tests (MSBuildDeviceIntegration, TrimmingTests)"),
	("RunToolsTests", ("base_tasks", "android_sdk_tools"), "Android Tools Tests (BaseTasks-Tests, AndroidSdk-Tests)"),
)


def main ():
	data = sys.stdin.buffer.read ().decode ("utf-8", "surrogateescape")
	paths = [p for p in data.split ("\0" if "\0" in data else "\n") if p.strip ()]
	result = select (paths)
	print (f"Selected test targets for {len (paths)} changed path(s):")
	for target in result ["targets"]:
		why = result ["reasons"][target]
		print (f"  {target}: {why [0]}" + (f" (+{len (why) - 1} more)" if len (why) > 1 else ""))
	selected = set (result ["targets"])
	for variable, targets, description in STAGES:
		run = "true" if selected.intersection (targets) else "false"
		print (f"{variable}={run}: {description}")
		print (f"##vso[task.setvariable variable={variable};isOutput=true]{run}")
	return 0


if __name__ == "__main__":
	sys.exit (main ())
