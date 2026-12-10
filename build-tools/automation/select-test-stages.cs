#!/usr/bin/env dotnet
#:property TargetFramework=net11.0
#:property EnableSourceLink=false
#:property EnableSourceControlManagerQueries=false
// Selects the Azure DevOps test stages to run for a pull request.
//
// Reads NUL-separated changed paths (`git diff --name-only -z`) from stdin,
// maps each path to test targets with a static longest-prefix rule table, and
// emits `RunXxxTests` output variables for the `classify_changes` stage. Paths
// without a rule select every stage (fail open).
//
// Platform builds additionally build the PR base, then the PR incrementally, and
// uses the `hash` and `outputs` modes to select stages from the build outputs
// that actually changed. Test projects run only when both selections ask for them.
// Only explicit false selections skip projects; stage gates also skip empty stages.
//
// This is a trial; to roll it back, remove the call in azure-pipelines-public.yaml
// and set `selectTestsFromOutputs: false` for the mac build.
//
//   git diff --name-only -z HEAD^1 HEAD | dotnet run build-tools/automation/select-test-stages.cs
//   dotnet run build-tools/automation/select-test-stages.cs hash bin Release TestRelease > base.txt
//   git diff --name-only -z HEAD^1 HEAD | dotnet run build-tools/automation/select-test-stages.cs outputs base.txt head.txt
//
// `units` mode reads JSON lines ({"id": ..., "paths": [...]}) and writes the selected
// test units (see test-selection/units.json) for each; test-selection/score.cs uses it.
// `outputs ... --categories` also emits category filters for the existing CI test lanes.

using System.Text;

const string B = "build_tasks_modern";
const string H = "msbuild_host";
const string D = "msbuild_device";
const string T = "trimming";
const string R = "runtime_device";
const string J = "jcwgen_device";
const string W = "hello_world";

string[] all = [
	B, "base_tasks", "android_sdk_tools", "sdk_analysis", "aidl",
	"generator", "generator_tools", "bytecode", "api_xml_adjuster", "java_type_system",
	"java_source", "java_callable_wrappers", "source_writer", "maven",
	H, D, T, R, J, W,
];
string[] heavy = [H, D, T, R, J, W];
string[] appBuild = [H, D, T, W];
string[] genStack = ["generator", .. heavy]; // generator builds Mono.Android bindings + binding projects
string[] jcwStack = ["java_callable_wrappers", "generator", B, .. heavy];
string[] everything = all;
string[] none = [];

// Longest matching prefix wins. A prefix ending in "/" matches a directory;
// otherwise it matches an exact path or a file-name prefix.
(string Prefix, string[] Targets, string Reason)[] rules = [
	// ---------------- Global build infrastructure -> ALL ----------------
	("Configuration.props", everything, "global build configuration"),
	("Configuration.Override.props.in", everything, "global build configuration"),
	("Directory.Build.props", everything, "global MSBuild import"),
	("Directory.Build.targets", everything, "global MSBuild import"),
	("before.Microsoft.Android.sln.targets", everything, "solution-level MSBuild import"),
	("Makefile", everything, "top-level build driver"),
	("build.sh", everything, "top-level build driver"),
	("build.cmd", everything, "top-level build driver"),
	("dotnet-local.sh", everything, "local SDK test driver"),
	("dotnet-local.cmd", everything, "local SDK test driver"),
	("global.json", everything, "SDK/Arcade pin"),
	("NuGet.config", everything, "package feeds"),
	("Microsoft.Android.slnx", everything, "solution file"),
	("Microsoft.Android-Tests.slnx", everything, "solution file"),
	("Microsoft.Android.Build.Tasks.slnx", everything, "solution file"),
	("product.snk", everything, "strong-name key"),
	("msfinal.pub", everything, "strong-name key"),
	(".gitmodules", everything, "submodule pins"),
	(".editorconfig", everything, "analyzer/formatting config affects every compile"),
	(".gitattributes", everything, "line-ending config can affect generated/compared files"),
	("eng/", everything, "Arcade/dependency versions"),
	("external/", everything, "external submodules"),
	("build-tools/automation/", everything, "CI pipeline definitions"),
	("build-tools/scripts/", everything, "shared MSBuild/build scripts"),
	("build-tools/xa-prep-tasks/", everything, "prep tasks (also compiled into Xamarin.Android.Build.Tasks)"),
	("build-tools/Xamarin.Android.Tools.BootstrapTasks/", everything, "bootstrap build tasks used throughout the build (+ base_tasks references it)"),
	("build-tools/create-packs/", everything, "SDK pack creation / local workload"),
	("build-tools/installers/", everything, "SDK installer contents (imported by Xamarin.Android.Build.Tasks)"),
	("build-tools/banned-apis/", everything, "banned API analyzer config"),
	("build-tools/gradle/", everything, "gradle wrapper used by Java tool builds"),
	("build-tools/gradle-composite/", heavy, "Gradle composite build for bundletool, manifestmerger, proguard-android, java-source-utils"),
	("build-tools/mono-android-docs/", heavy, "built by Mono.Android.targets"),
	("build-tools/debian-metadata/", everything, "packaging metadata"),
	("build-tools/build-tools-inventory/", everything, "build tooling inventory"),

	// ---------------- Inert ----------------
	("Documentation/", none, "documentation"),
	("docs/", none, "documentation"),
	(".github/", none, "GitHub docs/agents/skills/templates (CI tests run in Azure DevOps)"),
	(".github/workflows/", none, "GitHub Actions workflows are not Azure DevOps build inputs"),
	(".vscode/", none, "editor settings"),
	(".gdn/", none, "compliance tooling config"),
	(".lgtm.yml", none, "code-scanning config"),
	(".gitignore", none, "git ignore list"),
	("Localize/", none, "auto-generated localization files"),
	("README.md", none, "documentation"),
	("AGENTS.md", none, "agent guidance"),
	("CODE-OF-CONDUCT.md", none, "documentation"),
	("SECURITY.md", none, "documentation"),
	("LICENSE.TXT", none, "license text"),
	("THIRD-PARTY-NOTICES.TXT", none, "license notices"),
	("es-metadata.yml", none, "repo metadata"),

	// ---------------- Java.Interop-family libraries ----------------
	("src/Xamarin.SourceWriter/", ["source_writer", .. genStack], "SourceWriter -> generator -> Mono.Android/binding builds"),
	("src/Xamarin.Android.Tools.Bytecode/", ["bytecode", .. genStack], "Bytecode -> class-parse/generator -> Mono.Android/binding builds"),
	("src/class-parse/", ["bytecode", .. genStack], "class-parse tool -> create-android-api/binding builds"),
	("src/Xamarin.Android.Tools.ApiXmlAdjuster/", ["api_xml_adjuster", "java_source", .. genStack], "ApiXmlAdjuster -> JavaSource, api-xml-adjuster tool, generator"),
	("src/Java.Interop.Tools.JavaSource/", ["java_source", .. genStack], "JavaSource -> generator"),
	("src/Java.Interop.Tools.JavaTypeSystem/", ["java_type_system", .. genStack], "JavaTypeSystem -> generator"),
	("src/Java.Interop.Tools.Cecil/", ["java_type_system", .. jcwStack], "Cecil -> JavaTypeSystem, JCW, generator, Xamarin.Android.Build.Tasks"),
	("src/Java.Interop.Tools.Diagnostics/", ["java_type_system", .. jcwStack], "Diagnostics -> Cecil, JCW, generator, Xamarin.Android.Build.Tasks"),
	("src/Java.Interop.Localization/", everything, "Localization referenced by most Java.Interop tools and Microsoft.Android.Build.Tasks"),
	("src/Java.Interop.Tools.Generator/", ["generator_tools", .. genStack], "Tools.Generator -> generator"),
	("src/Xamarin.Android.Tools.AnnotationSupport/", genStack, "AnnotationSupport -> generator"),
	("src/generator/", genStack, "generator builds Mono.Android and binding projects"),
	("src/Java.Interop.Tools.JavaCallableWrappers/", jcwStack, "JCW -> generator, Xamarin.Android.Build.Tasks, TrimmableTypeMap (Crc64Helper), Mono.Android"),
	("src/Java.Interop.Tools.TypeNameMappings/", jcwStack, "TypeNameMappings compiled into JCW and Mono.Android"),
	("src/Java.Interop.NamingCustomAttributes/", jcwStack, "NamingCustomAttributes projitems imported by JCW, XABT, Mono.Android"),
	("src/Xamarin.Android.NamingCustomAttributes/", jcwStack, "naming attributes compiled into Mono.Android/XABT"),
	("src/Java.Interop/", ["generator", "java_callable_wrappers", .. heavy], "Java.Interop core: generator/JCW tests reference it; ships on device"),
	("src/Java.Interop.Tools.Maven/", ["maven", B, .. appBuild], "Maven -> Microsoft.Android.Build.Tasks / XABT (AndroidMavenLibrary)"),
	("src/Xamarin.Android.Tools.Aidl/", ["aidl", R, .. appBuild], "Aidl -> Xamarin.Android.Build.Tasks and runtime AIDL tests"),

	// ---------------- Android tooling / build tasks ----------------
	("src/Xamarin.Android.Tools.AndroidSdk/", ["android_sdk_tools", B, .. heavy], "AndroidSdk -> MABT, XABT, Microsoft.Android.Run, test runners"),
	("src/Microsoft.Android.Run/", ["android_sdk_tools", .. heavy], "Microsoft.Android.Run: compiled into AndroidSdk-Tests and TestRunner.Core; runs apps"),
	("src/Microsoft.Android.Build.BaseTasks/", ["base_tasks", B, .. heavy], "BaseTasks -> MABT, XABT, TrimmableTypeMap"),
	("src/Microsoft.Android.Build.Tasks/Tests/Microsoft.Android.Build.Tasks.Tests/NativeToolTestHelper", [B, H], "NativeToolTestHelper*.cs also compiled into Xamarin.Android.Build.Tests"),
	("src/Microsoft.Android.Build.Tasks/Tests/", [B], "Microsoft.Android.Build.Tasks tests"),
	("src/Microsoft.Android.Build.Tasks/", [B, .. heavy], "Microsoft.Android.Build.Tasks ships in SDK; R8Mapping.cs also compiled into MSBuildDeviceIntegration"),
	("src/Microsoft.Android.Sdk.TrimmableTypeMap/", [B, .. heavy], "TrimmableTypeMap referenced by MABT and its tests; ships in SDK"),
	("src/Microsoft.Android.Sdk.Analysis/Tests/", ["sdk_analysis"], "analyzer tests"),
	("src/Microsoft.Android.Sdk.Analysis/", ["sdk_analysis", .. heavy], "analyzers ship in the SDK and run in every app build"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/Utilities/", [B, H, D, T], "test utilities compiled into MABT tests, MSBuildDeviceIntegration and TrimmingTests"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/Resources/R.txt", [B, H], "R.txt embedded in MABT tests"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/Resources/mam.", [B, H], "MAM remapping files also used by MABT tests"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/App.config", [H, D, T], "App.config shared with MSBuildDeviceIntegration and TrimmingTests"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/", [H], "Xamarin.Android.Build.Tests"),
	("src/Xamarin.Android.Build.Tasks/Tests/Xamarin.ProjectTools/Resources/Base/Image.9.png", [H, D, T, R], "image also used by Mono.Android.NET-Tests"),
	("src/Xamarin.Android.Build.Tasks/Tests/", [H, D, T], "Xamarin.ProjectTools / test infra used by host, device MSBuild and trimming tests"),
	("src/Xamarin.Android.Build.Tasks/", [B, .. heavy], "XABT tasks/targets ship in SDK; MABT tests load its targets, Utilities and Resources"),
	("src/Xamarin.Android.Build.Debugging.Tasks/", [B, .. appBuild], "debugging tasks (AndroidHelper/Resources compiled into MABT)"),
	("src/Xamarin.Installer.Build.Tasks/", appBuild, "installer tasks referenced by Xamarin.Android.Build.Tests"),
	("src/AndroidBuildConfig/", heavy, "referenced by XABT and Xamarin.Android.Build.Tests"),

	// ---------------- Runtime / SDK contents ----------------
	("src/Mono.Android/", heavy, "Mono.Android bindings ship in SDK and run on device"),
	("src/Microsoft.Android.Runtime.NativeAOT/", heavy, "NativeAOT runtime assembly"),
	("src/Microsoft.Android.TypeMaps.Ref/", heavy, "typemap reference assembly"),
	("src/native/", [B, .. heavy], "native runtime; MABT tests compile native sources and locate repo via native.targets"),
	("src/java-runtime/", [B, .. heavy], "java runtime jar; MABT tests load java-runtime.targets"),
	("src/r8/", heavy, "d8/r8 tooling used in app builds"),
	("src/manifestmerger/", heavy, "manifest merger used in app builds"),
	("src/java-source-utils/", heavy, "Java tool used in Mono.Android and binding builds"),
	("src/aapt2/", [B, .. heavy], "aapt2 provisioning; MABT includes Aapt2Tests"),
	("src/bundletool/", heavy, "bundletool provisioning"),
	("src/androidsdk/", [B, .. heavy], "Android SDK/NDK provisioning"),
	("src/openjdk/", [B, .. heavy], "JDK provisioning"),
	("src/proguard-android/", heavy, "ProGuard config shipped in SDK"),
	("src/workloads/", heavy, "workload manifests"),
	("src/Microsoft.Android.Templates/", heavy, "templates embedded in XABT"),
	("src/Microsoft.Android.Sdk.ILLink/", heavy, "ILLink steps used in app builds"),
	("src/Xamarin.AndroidTools/", heavy, "SDK tooling"),
	("src/mono.pub", heavy, "signing key used in SDK build"),
	("src/utils/", genStack, "shared sources compiled into generator and XABT"),
	("src-ThirdParty/", [B, .. heavy], "third-party sources compiled into XABT and MABT"),

	// ---------------- build-tools that generate Mono.Android / Java.Interop ----------------
	("build-tools/api-xml-adjuster/", heavy, "api-xml-adjuster tool builds Mono.Android API"),
	("build-tools/create-android-api/", heavy, "creates Mono.Android API description"),
	("build-tools/api-merge/", heavy, "merges Mono.Android API"),
	("build-tools/jnienv-gen/", heavy, "generates JNIEnv glue for Mono.Android"),
	("build-tools/java-interop-jnienv-gen/", ["generator", "java_callable_wrappers", .. heavy], "generates Java.Interop JniEnvironment code"),
	("build-tools/trim-analyzers/", ["generator", "java_callable_wrappers", .. heavy], "trim analyzers referenced by Java.Interop"),
	("build-tools/enumification-helpers/", heavy, "Mono.Android enumification data"),
	("build-tools/android-platform-support/", heavy, "Android platform support data"),
	("build-tools/manifest-attribute-codegen/", [B, .. heavy], "generates manifest attribute code for Mono.Android/XABT"),

	// ---------------- Test projects ----------------
	("tests/Microsoft.Android.Build.BaseTasks-Tests/", ["base_tasks"], "test project"),
	("tests/Xamarin.Android.Tools.AndroidSdk-Tests/", ["android_sdk_tools"], "test project"),
	("tests/Xamarin.Android.Tools.Aidl-Tests/", ["aidl"], "test project"),
	("tests/generator-Tests/", ["generator"], "test project"),
	("tests/Java.Interop.Tools.Generator-Tests/", ["generator_tools"], "test project"),
	("tests/Xamarin.Android.Tools.Bytecode-Tests/kotlin-gradle", ["bytecode", "generator"], "kotlin-gradle.targets imported by generator-Tests"),
	("tests/Xamarin.Android.Tools.Bytecode-Tests/", ["bytecode"], "test project"),
	("tests/Xamarin.Android.Tools.ApiXmlAdjuster-Tests/", ["api_xml_adjuster"], "test project"),
	("tests/Java.Interop.Tools.JavaTypeSystem-Tests/", ["java_type_system"], "test project"),
	("tests/Java.Interop.Tools.JavaSource-Tests/", ["java_source"], "test project"),
	("tests/Java.Interop.Tools.JavaCallableWrappers-Tests/", ["java_callable_wrappers"], "test project"),
	("tests/Xamarin.SourceWriter-Tests/", ["source_writer"], "test project"),
	("tests/Java.Interop.Tools.Maven-Tests/", ["maven"], "test project"),
	("tests/TestData/", ["api_xml_adjuster", "java_type_system", "java_source", "generator"], "shared Java API test data"),
	("tests/MSBuildDeviceIntegration/", [D], "test project"),
	("tests/Mono.Android-Tests/Java.Interop-Tests/Java.Interop/JniReferenceLeakMeasurement.cs", [R, J], "also compiled into JcwGen-Tests"),
	("tests/Mono.Android-Tests/Mono.Android-Tests/Xamarin.Android.Net/LocalTestServers.cs", [R, D, H], "also read by MSBuildDeviceIntegration and host netstandard compatibility test"),
	("tests/Mono.Android-Tests/Mono.Android-Tests/Java.Interop/RawInterfaceCollectionHolder.cs", [R, D], "also read by NativeAOT MSBuildDeviceIntegration test"),
	("tests/Mono.Android-Tests/Mono.Android-Tests/InterfaceCollection.proguard.cfg", [R, D], "also read by NativeAOT MSBuildDeviceIntegration test"),
	("tests/Mono.Android-Tests/Mono.Android-Tests/java/net/dot/android/test/InterfaceCollectionFixture.java", [R, D], "also read by NativeAOT MSBuildDeviceIntegration test"),
	("tests/Mono.Android-Tests/Mono.Android-Test.Library/java/net/dot/android/test/ValueProvider.java", [R, D], "also read by NativeAOT MSBuildDeviceIntegration test"),
	("tests/Mono.Android-Tests/Mono.Android-Test.Library/java/net/dot/android/test/ExtendedValueProvider.java", [R, D], "also read by NativeAOT MSBuildDeviceIntegration test"),
	("tests/TrimmingTests/Cases/GenericBindingAliases/AGenericBinding/GenericPeer.cs", [T, D], "also read by MSBuildDeviceIntegration"),
	("tests/TrimmingTests/Cases/GenericBindingAliases/ZNonGenericBinding/NonGenericPeer.cs", [T, D], "also read by MSBuildDeviceIntegration"),
	("tests/Mono.Android-Tests/", [R], "Mono.Android.NET-Tests and referenced libraries"),
	("tests/TestRunner.Core/", [R, J], "instrumentation runner used by device test apps"),
	("tests/TestRunner.MSTest.Android/", [R, J], "MSTest runner used by Mono.Android.NET-Tests and JcwGen-Tests"),
	("tests/Mono.Android-Tests.Gradle/", [R], "Gradle project built by Mono.Android.NET-Tests"),
	("tests/TrimmingTests/", [T], "TrimmingTests"),
	("tests/StartupHook/", [R], "referenced by Mono.Android.NET-Tests"),
	("tests/CodeGen-Binding/", [J], "JcwGen-Tests and its binding libraries"),
	("tests/CodeBehind/", [H], "CodeBehindTests builds tests/CodeBehind"),
	("tests/Utilities/", [B, .. heavy], "compiled into XABT, Xamarin.Android.Build.Tests and MSBuildDeviceIntegration"),
	("tests/api-compatibility/", heavy, "API compat check runs during Mono.Android build"),
	("tests/Android.Benchmarks/", none, "benchmarks: no catalog target"),
	("tests/Xamarin.Android.Tools.Benchmarks/", none, "benchmarks: no catalog target"),
	("tests/msbuild-times-reference/", none, "timing reference data: no catalog target"),

	// ---------------- Misc ----------------
	("samples/NativeAOT/", [D], "built by MSBuildDeviceIntegration"),
	("samples/HelloWorld/", appBuild, "HelloWorld and the MSBuild tests that build samples"),
	("samples/", appBuild, "sample apps (conservative)"),
	("tools/workload-dependencies/", [H], "workload dependency generator (conservative)"),
];

// Independently selected projects in the test stages. Build-stage tests are
// unchanged (e.g. generator and Microsoft.Android.Build.Tasks.Tests).
(string Variable, string Target, string Description)[] projects = [
	("RunMonoAndroidTests", R, "Mono.Android.NET-Tests"),
	("RunJcwGenTests", J, "Xamarin.Android.JcwGen-Tests"),
	("RunAidlTests", "aidl", "Xamarin.Android.Tools.Aidl-Tests"),
	("RunHelloWorld", W, "HelloWorld build smoke test"),
	("RunMSBuildDeviceIntegrationTests", D, "MSBuildDeviceIntegration"),
	("RunTrimmingTests", T, "TrimmingTests"),
	("RunBaseTasksTests", "base_tasks", "Microsoft.Android.Build.BaseTasks-Tests"),
	("RunAndroidSdkTests", "android_sdk_tools", "Xamarin.Android.Tools.AndroidSdk-Tests"),
];

// Xamarin.Android.Build.Tests is already alone behind RunMSBuildTests.
(string Variable, string[] Targets, string Description)[] stages = [
	("RunPackageTests", [R, J, "aidl", W], "Package Tests (Mono.Android.NET-Tests, JcwGen-Tests, Aidl-Tests, HelloWorld)"),
	("RunMSBuildTests", [H], "Linux Tests and MSBuild Tests (Xamarin.Android.Build.Tests)"),
	("RunMSBuildDeviceTests", [D, T], "MSBuild Device Tests (MSBuildDeviceIntegration, TrimmingTests)"),
	("RunToolsTests", ["base_tasks", "android_sdk_tools"], "Android Tools Tests (BaseTasks-Tests, AndroidSdk-Tests)"),
];

// Inert documentation files deeper in the tree, unless under a directory whose
// contents may be packaged or consumed as test data.
string[] inertFileNames = ["README.md", "CHANGELOG.md", "CONTRIBUTING.md"];
string[] nonInertMarkers = ["tests/", "Resources/", "TestData/", "build-tools/create-packs/", "Templates/"];

// Build outputs (relative to bin/) and the test targets that consume them.
// Longest matching prefix wins; outputs without a rule select every stage.
(string Prefix, string[] Targets, string Reason)[] outputRules = [
	("Release/", heavy, "SDK, workload packs or provisioned .NET used to build test apps"),
	("TestRelease/MSBuildDeviceIntegration/", [D], "MSBuildDeviceIntegration"),
	("TestRelease/TrimmingTests/", [T], "TrimmingTests"),
	("TestRelease/net11.0/", [H, "aidl"], "dependency of the host test assemblies"),
	("TestRelease/net12.0/", [B], "Microsoft.Android.Build.Tasks.Tests (runs in the Windows build)"),
	("TestRelease/FullMSBuild/", [B], "Microsoft.Android.Build.Tasks.Tests (runs in the Windows build)"),
	("TestRelease/net11.0/Xamarin.Android.Build.Tests.", [H], "Xamarin.Android.Build.Tests"),
	("TestRelease/net11.0/Xamarin.Android.Tools.Aidl-Tests.", ["aidl"], "Aidl-Tests"),
	("TestRelease/Xamarin.Android.Tools.AndroidSdk", ["android_sdk_tools"], "AndroidSdk-Tests"),
	("TestRelease/net11.0/Java.Interop.Tools.Generator-Tests.", none, "tested in the build stages"),
	("TestRelease/net11.0/Java.Interop.Tools.JavaCallableWrappers-Tests.", none, "tested in the build stages"),
	("TestRelease/net11.0/Java.Interop.Tools.JavaSource-Tests.", none, "tested in the build stages"),
	("TestRelease/net11.0/Java.Interop.Tools.JavaTypeSystem-Tests.", none, "tested in the build stages"),
	("TestRelease/net11.0/Java.Interop.Tools.Maven-Tests.", none, "tested in the build stages"),
	("TestRelease/net11.0/generator-Tests.", none, "tested in the build stages"),
	("TestRelease/net11.0/Xamarin.Android.Tools.Bytecode-Tests.", none, "tested in the build stages"),
	("TestRelease/net11.0/Xamarin.SourceWriter-Tests.", none, "tested in the build stages"),
	("TestRelease/net11.0/Xamarin.Android.Tools.ApiXmlAdjuster-Tests.", none, "tested in the build stages"),
];

// Source paths whose effects reach the test stages only through the outputs
// hashed by `outputs` mode. Everything else (tests/, samples/, build-tools/,
// external/, test projects under src/, and sources the test stages build or
// read themselves) is still selected with the path rules above.
string[] outputOnlySources = ["src/"];
string[] testTimeSources = [
	"src/Microsoft.Android.Build.BaseTasks/",
	"src/Xamarin.Android.Tools.AndroidSdk/",
	"src/Microsoft.Android.Run/",
	"src/Xamarin.Installer.Build.Tasks/",
	"src/native/",
	"src/androidsdk/",
	"src/openjdk/",
	"src/workloads/",
];

// PDBs change whenever source lines move; they do not affect test behavior.
string[] hashExcludedExtensions = [".binlog", ".log", ".pdb"];
// Workload install records are rewritten with a timestamp by every build.
string[] hashExcludedDirectories = ["/metadata/workloads/"];

return args switch {
	[] => SelectFromPaths (ReadPaths (), includeAll: true, outputs: null),
	["hash", var root, .. var dirs] when dirs.Length > 0 => Hash (root, dirs),
	["outputs", var baseHashes, var headHashes] => SelectFromPaths (ReadPaths (), includeAll: false, outputs: DiffOutputs (baseHashes, headHashes)),
	["outputs", var baseHashes, var headHashes, "--categories"] => SelectFromBuild (ReadPaths (), DiffOutputs (baseHashes, headHashes)),
	["units"] => SelectUnits (),
	_ => Usage (),
};

int Usage ()
{
	Console.Error.WriteLine ("""
		Usage:
		  select-test-stages.cs < changed-paths
		  select-test-stages.cs hash <bin-dir> <subdir>... > hashes.txt
		  select-test-stages.cs outputs <base-hashes.txt> <head-hashes.txt> [--categories] < changed-paths
		  select-test-stages.cs units < requests.jsonl
		""");
	return 2;
}

string[] ReadPaths ()
{
	var input = Console.In.ReadToEnd ();
	return input.Split (input.Contains ('\0') ? '\0' : '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

// Prints "<sha256>\t<path relative to root>" for every file under root/dir.
int Hash (string root, string[] dirs)
{
	var files = new List<string> ();
	foreach (var dir in dirs) {
		var full = Path.Combine (root, dir);
		if (Directory.Exists (full))
			files.AddRange (Directory.EnumerateFiles (full, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }));
	}
	var lines = files
		.Where (f => !hashExcludedExtensions.Contains (Path.GetExtension (f), StringComparer.OrdinalIgnoreCase))
		.Where (f => !hashExcludedDirectories.Any (d => f.Replace ('\\', '/').Contains (d, StringComparison.OrdinalIgnoreCase)))
		.AsParallel ()
		.Select (f => $"{HashFile (f)}\t{Path.GetRelativePath (root, f).Replace ('\\', '/')}")
		.OrderBy (l => l [65..], StringComparer.Ordinal)
		.ToList ();
	foreach (var line in lines)
		Console.WriteLine (line);
	return 0;
}

// Managed assemblies are hashed without the fields that a deterministic build derives
// from the PDB (debug directory, MVID, timestamp, checksum, strong-name signature), so
// changes that only move source lines, such as comments, do not count as changes.
string HashFile (string path)
{
	var bytes = File.ReadAllBytes (path);
	var ext = Path.GetExtension (path);
	if (ext.Equals (".dll", StringComparison.OrdinalIgnoreCase) || ext.Equals (".exe", StringComparison.OrdinalIgnoreCase))
		ClearPdbDerivedFields (bytes);
	return Convert.ToHexStringLower (System.Security.Cryptography.SHA256.HashData (bytes));
}

void ClearPdbDerivedFields (byte[] bytes)
{
	try {
		using var pe = new System.Reflection.PortableExecutable.PEReader (new MemoryStream (bytes, writable: false));
		var headers = pe.PEHeaders;
		if (!pe.HasMetadata || headers.PEHeader is not {} peHeader || headers.CorHeader is not {} corHeader)
			return;
		var ranges = new List<(int Start, int Length)> {
			(headers.CoffHeaderStartOffset + 4, 4), // TimeDateStamp
			(headers.PEHeaderStartOffset + 64, 4),  // CheckSum
		};
		if (headers.TryGetDirectoryOffset (corHeader.StrongNameSignatureDirectory, out var signature))
			ranges.Add ((signature, corHeader.StrongNameSignatureDirectory.Size));
		if (headers.TryGetDirectoryOffset (peHeader.DebugTableDirectory, out var debugTable)) {
			ranges.Add ((debugTable, peHeader.DebugTableDirectory.Size));
			foreach (var entry in pe.ReadDebugDirectory ())
				ranges.Add ((entry.DataPointer, entry.DataSize));
		}
		var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader (pe);
		var mvid = metadata.GetModuleDefinition ().Mvid;
		if (!mvid.IsNil) {
			int index = System.Reflection.Metadata.Ecma335.MetadataTokens.GetHeapOffset (mvid);
			ranges.Add ((headers.MetadataStartOffset + System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetHeapMetadataOffset (metadata, System.Reflection.Metadata.Ecma335.HeapIndex.Guid) + (index - 1) * 16, 16));
		}
		foreach (var (start, length) in ranges)
			if (start >= 0 && length > 0 && start + length <= bytes.Length)
				Array.Clear (bytes, start, length);
	} catch (BadImageFormatException) {
		// Not a managed assembly; hash it as is.
	}
}

List<string> DiffOutputs (string baseHashes, string headHashes)
{
	var before = Load (baseHashes);
	var after = Load (headHashes);
	var changed = after.Where (kv => !before.TryGetValue (kv.Key, out var hash) || hash != kv.Value).Select (kv => kv.Key)
		.Concat (before.Keys.Where (k => !after.ContainsKey (k)))
		.Order (StringComparer.Ordinal)
		.ToList ();
	Console.WriteLine ($"{changed.Count} of {after.Count} build output(s) changed:");
	foreach (var path in changed)
		Console.WriteLine ($"  {path}");
	return changed;

	static Dictionary<string, string> Load (string file) =>
		File.ReadLines (file)
			.Select (l => l.Split ('\t', 2))
			.ToDictionary (p => p [1], p => p [0], StringComparer.Ordinal);
}

int SelectFromPaths (string[] paths, bool includeAll, List<string>? outputs)
{
	var reasons = SelectTargets (paths, outputs);

	Console.WriteLine ($"Selected test targets for {paths.Length} changed path(s)" + (outputs is null ? ":" : $" and {outputs.Count} changed build output(s):"));
	foreach (var target in all) {
		if (!reasons.TryGetValue (target, out var why))
			continue;
		why.Sort (StringComparer.Ordinal);
		Console.WriteLine ($"  {target}: {why [0]}" + (why.Count > 1 ? $" (+{why.Count - 1} more)" : ""));
	}
	foreach (var (variable, targets, description) in stages) {
		PrintSelection (variable, targets.Any (reasons.ContainsKey), description);
	}
	foreach (var (variable, target, description) in projects) {
		PrintSelection (variable, reasons.ContainsKey (target), description);
	}
	return 0;

	void PrintSelection (string variable, bool selected, string description)
	{
		var run = selected ? "true" : "false";
		Console.WriteLine ($"{variable}={run}: {description}");
		Console.WriteLine ($"##vso[task.setvariable variable={variable};isOutput=true]{run}");
	}
}

Dictionary<string, List<string>> SelectTargets (string[] paths, List<string>? outputs)
{
	var reasons = new Dictionary<string, List<string>> ();
	foreach (var path in paths) {
		if (outputs is not null && IsOutputOnlySource (path) && Classify (path, rules).Prefix is not null)
			continue;
		var (prefix, targets, reason) = Classify (path, rules);
		Add (targets, prefix is null ? $"{path}: {reason}" : $"{path}: {reason} [{prefix}]");
	}
	foreach (var output in outputs ?? []) {
		var (prefix, targets, reason) = Classify (output, outputRules);
		Add (targets, prefix is null ? $"bin/{output}: unknown build output: fail open" : $"bin/{output}: {reason} [{prefix}]");
	}
	return reasons;

	void Add (string[] targets, string why)
	{
		foreach (var target in targets) {
			if (!reasons.TryGetValue (target, out var list))
				reasons [target] = list = [];
			if (!list.Contains (why))
				list.Add (why);
		}
	}
}

int SelectFromBuild (string[] paths, List<string> outputs)
{
	// Unknown artifacts are evidence the path rules may not describe the change.
	var categoryOutputs = paths.Length > 0 && outputs.All (o => Classify (o, outputRules).Prefix is not null)
		? CreateUnitSelector ().ForPaths (paths)
		: [];
	if (categoryOutputs.Count > 0) {
		foreach (var (name, value) in categoryOutputs) {
			Console.WriteLine ($"##vso[task.setvariable variable={name};isOutput=true]{value}");
		}
	} else {
		Console.WriteLine ("No category filters applied: missing changed paths or unrecognized build outputs.");
	}
	return SelectFromPaths (paths, includeAll: false, outputs);
}

int SelectUnits ()
{
	var (select, _) = CreateUnitSelector ();
	string? line;
	while ((line = Console.In.ReadLine ()) is not null) {
		if (string.IsNullOrWhiteSpace (line))
			continue;
		if (System.Text.Json.Nodes.JsonNode.Parse (line) is not System.Text.Json.Nodes.JsonObject request ||
				request ["id"]?.GetValue<string> () is not string id ||
				request ["paths"] is not System.Text.Json.Nodes.JsonArray paths)
			throw new InvalidDataException ($"invalid request: {line}");
		var selected = select (paths.Select (p => p?.GetValue<string> () ?? ""));
		var result = new System.Text.Json.Nodes.JsonObject {
			["id"] = id,
			["units"] = new System.Text.Json.Nodes.JsonArray (selected.Order (StringComparer.Ordinal)
				.Select (u => System.Text.Json.Nodes.JsonValue.Create (u)).ToArray<System.Text.Json.Nodes.JsonNode?> ()),
		};
		Console.WriteLine (result.ToJsonString ());
	}
	return 0;
}

// Selection units are test projects, or categories of the heavy test projects.
(Func<IEnumerable<string>, HashSet<string>> Select, Func<string[], List<(string, string)>> ForPaths) CreateUnitSelector ()
{
	string[] managedRuntime = [
		R, J, W,
		"trimming.*",
		"device.install_run", "device.r8",
		"host.build_release", "host.nativeaot",
	];
	string[] nativeRuntime = [
		.. managedRuntime,
		"device.install", "device.debugging",
	];
	// The managed HTTP handler runs inside apps; it does not change R8 shrinking/remapping.
	string[] managedNetworking = managedRuntime.Where (u => u != "device.r8").ToArray ();
	// Hand-written Android.* API partials (outside Android.Runtime) and the binding metadata
	// that shapes the generated Android API are ordinary binding surface used by apps; R8
	// remapping, obfuscation and scoped typemaps live in the runtime/interop layers, so R8
	// categories are not semantic consumers of them.
	string[] managedApiSurface = managedNetworking;
	// The trimmable typemap generator only runs when that typemap implementation is
	// selected: its dedicated build tests, the runtime/trimming/R8 lanes that execute
	// generated typemaps and JCWs, and the build categories that inspect its outputs.
	string[] typeMapGenerator = [
		B, .. managedRuntime,
		"host.typemap", "host.build_core", "host.manifest", "host.packaging", "host.linker_dex",
	];
	// Build task message text is only asserted by build-output tests, not by trimming or on-device app behavior.
	string[] taskMessages = [B, H, D];
	// The Gradle wrapper drives Kotlin/Java test inputs for bytecode and generator tests and app/binding builds.
	string[] gradleWrapper = ["bytecode", "generator", B, .. heavy];
	string[] hostUnits = [
		"host.build_core", "host.build_release", "host.incremental", "host.packaging",
		"host.resources", "host.codebehind", "host.bindings", "host.manifest",
		"host.typemap", "host.nativeaot", "host.library", "host.sdk_config",
		"host.device_tasks", "host.linker_dex", "host.task_utils",
	];
	string[] deviceUnits = ["device.install_run", "device.install", "device.r8", "device.debugging"];
	// Mocked-engine unit tests of build task code: only task sources, task
	// infrastructure, provisioning and global configuration can change them.
	string[] taskUnitTests = ["host.device_tasks", "host.task_utils"];
	// Independently runnable tool/library test projects that never consume SDK packs.
	string[] lightUnits = [
		"base_tasks", "android_sdk_tools", "sdk_analysis", "aidl",
		"generator", "generator_tools", "bytecode", "api_xml_adjuster", "java_type_system",
		"java_source", "java_callable_wrappers", "source_writer", "maven",
	];

	// Binding tools and Mono.Android API generators are run as tools while building
	// Mono.Android and binding projects; they are not referenced by the task assemblies,
	// and they do not drive the linker/d8/r8 task tests.
	string[] bindingToolPrefixes = [
		"src/Xamarin.SourceWriter/",
		"src/Xamarin.Android.Tools.Bytecode/",
		"src/class-parse/",
		"src/Xamarin.Android.Tools.ApiXmlAdjuster/",
		"src/Java.Interop.Tools.JavaSource/",
		"src/Java.Interop.Tools.JavaTypeSystem/",
		"src/Java.Interop.Tools.Generator/",
		"src/Xamarin.Android.Tools.AnnotationSupport/",
		"src/generator/",
		"build-tools/api-xml-adjuster/",
		"build-tools/create-android-api/",
		"build-tools/api-merge/",
		"build-tools/jnienv-gen/",
		"build-tools/enumification-helpers/",
		"build-tools/mono-android-docs/",
		"tests/api-compatibility/",
	];
	// SDK contents, app inputs and tools consumed by app builds but never by the
	// mocked-engine task unit tests.
	string[] appContentPrefixes = [
		"src/Microsoft.Android.Runtime.NativeAOT/",
		"src/Microsoft.Android.TypeMaps.Ref/",
		"src/manifestmerger/",
		"src/java-source-utils/",
		"src/Microsoft.Android.Sdk.Analysis/",
		"build-tools/android-platform-support/",
		"src/Microsoft.Android.Templates/",
		"src/Microsoft.Android.Sdk.ILLink/",
		"src/proguard-android/",
		"src/r8/",
		"src/Java.Interop.Tools.Maven/",
		"src/Xamarin.Android.Tools.Aidl/",
		"samples/",
		"samples/HelloWorld/",
	];
	// SDK packaging/installer inputs: shipped in packs, not consumed by the
	// independently runnable tool and library test projects.
	string[] sdkPackagingPrefixes = [
		"build-tools/installers/",
		"build-tools/create-packs/",
		"build-tools/debian-metadata/",
	];
	// Submodules compiled only into the native runtime.
	string[] nativeSubmodules = [
		"external/lz4",
		"external/xxHash",
		"external/constexpr-xxh3",
		"external/robin-map",
		"external/libunwind",
		"external/mman-win32",
	];
	const string projectTemplates = "src/Xamarin.Android.Build.Tasks/Tests/Xamarin.ProjectTools/Resources/";
	const string taskMessageResources = "src/Xamarin.Android.Build.Tasks/Properties/Resources";
	const string managedNetworkingSources = "src/Mono.Android/Xamarin.Android.Net/";
	const string monoAndroidSources = "src/Mono.Android/";
	const string buildTasksSources = "src/Xamarin.Android.Build.Tasks/";

	// Individual MSBuild task sources: specialised categories run only when the task
	// name (or its folder) mentions their subsystem. Keyword lists are deliberately broad.
	// Core build, release, incremental, packaging, library, linker/dex, NativeAOT, task
	// utilities, trimming and the on-device app lanes always stay selected.
	(string Unit, string[] Keywords)[] specialisedTaskUnits = [
		("host.codebehind", ["Layout", "CodeBehind", "Binding", "Res", "Widget", "Xml", "Designer", "Aapt"]),
		("host.resources", ["Res", "Aapt", "Layout", "Drawable", "Designer", "Case", "Asset", "Library", "Libraries", "Aar", "Xml", "Png", "Image", "Crunch", "Values", "Style", "Manifest", "Compile", "Link", "Flat", "Java", "Dir"]),
		("host.sdk_config", ["Sdk", "Jdk", "Ndk", "Java", "Resolve", "Validate", "Version", "Dependenc", "NuGet", "Workload", "Tool", "Platform", "Api", "Config", "Check", "Requirement", "Runtime", "Target", "Framework", "Propert", "Env"]),
		("host.manifest", ["Manifest", "Wear", "Permission", "Application", "Activity", "Intent", "Package", "Version", "Api", "Merge", "Provider", "Service", "Receiver", "Attribute", "Xml", "Acw", "Jcw", "Type", "Generate"]),
		("host.bindings", ["Bind", "Jar", "Aar", "Java", "Class", "Api", "Aidl", "Gradle", "Maven", "Remap", "Library", "Libraries", "Import", "Generator", "Dependenc", "Kotlin", "Javac", "Proguard", "Extract", "Duplicate", "Download", "Xml", "Annotation", "Doc", "Metadata", "Transform", "Compile"]),
		("host.typemap", ["TypeMap", "Jcw", "Callable", "Acw", "Marshal", "Native", "Assembl", "Generate", "Java", "Type", "Scan", "Trimm", "Peer", "Register", "Llvm", "Application", "Manifest", "Link", "Aot", "Runtime", "Proguard", "R8", "Dex", "Jni", "Class"]),
		("host.device_tasks", ["Device", "Emulator", "Adb", "Run", "Debug", "Launch", "Install", "Deploy", "Avd", "Boot", "App", "Dotnet", "Tool", "Detect", "Start", "Process", "Logcat", "Wait"]),
		("device.debugging", ["Debug", "Deploy", "Install", "Fast", "Run", "Adb", "Device", "Symbol", "Pdb", "Runtime", "Environment", "Native", "Assembl", "Apk", "Package", "Sign", "Launch", "Start", "Upload", "Copy", "Strip", "Abi", "Config"]),
		("device.install", ["Install", "Deploy", "Fast", "Bundle", "Aab", "Apk", "Adb", "Device", "Sign", "Package", "Zip", "Split", "Abi", "Upload", "Assembl", "Native", "Asset", "Build", "Align", "Key", "Copy"]),
		("device.r8", ["R8", "D8", "Dex", "Proguard", "Desugar", "Multi", "Remap", "Mapping", "Java", "Jar", "Class", "TypeMap", "Jcw", "Callable", "Acw", "Obfusc", "Keep", "Compile", "Scoped", "Link", "Trim", "Aot", "Marshal", "Type"]),
	];
	// Shared task infrastructure: base classes and helpers used by many tasks.
	string[] taskInfrastructureMarkers = [
		"Base", "Helper", "Util", "Common", "Abstract", "Extension", "ToolTask", "Shared",
		"Wrapper", "Cache", "Log", "Interface", "Context", "Settings", "Options",
	];
	// Specialised subsystem .targets files are narrowed like task sources. Generic or
	// pipeline-wide targets keep every category.
	string[] targetsGenericMarkers = [
		"Common", "Default", "Before", "After", "Import", "Core", "BuildOrder", "Legacy",
		"Tasks", "Versions", "Props", "Shared", "Sdk",
	];
	// Resource processing and layout code-behind generation are wired into the design-time
	// and build pipelines through many targets files, so any targets change keeps them.
	string[] targetsAlwaysKept = ["host.resources", "host.codebehind"];

	// Test classes owned by one category: editing only that class's file cannot
	// change what other categories test. Unknown files keep the whole project.
	var hostClasses = new Dictionary<string, string> (StringComparer.Ordinal);
	AddClasses (hostClasses, "host.build_core", "BuildTest", "BuildTest3", "ApplicationBuildTests", "BuildOrderTests", "DeferredBuildTest", "SingleProjectTest");
	AddClasses (hostClasses, "host.build_release", "BuildTest2");
	AddClasses (hostClasses, "host.incremental", "IncrementalBuildTest");
	AddClasses (hostClasses, "host.packaging", "PackagingTest", "PackagingUtilsTests", "DexUtilsTests", "AssetPackTests", "BuildAssetsTest");
	AddClasses (hostClasses, "host.resources", "AndroidUpdateResourcesTest", "ManagedResourceParserTests", "GenerateLibraryResourcesTests", "AndroidComputeResPathsTests", "AndroidResourceTests", "ConvertResourcesCasesTests", "GenerateResourceCaseMapTests", "ResolveLibraryProjectImportsTests");
	AddClasses (hostClasses, "host.codebehind", "CodeBehindTests");
	AddClasses (hostClasses, "host.bindings", "BindingBuildTest", "AndroidGradleProjectTests", "AidlTest", "ExtractJarsFromAarTests", "MergeRemapXmlTests", "CheckDuplicateJavaLibrariesTests", "MavenDownloadTests", "GetDependenciesTest", "ReadImportedLibrariesCacheTests");
	AddClasses (hostClasses, "host.manifest", "ManifestTest", "WearTests");
	AddClasses (hostClasses, "host.typemap", "TrimmableTypeMapBuildTests");
	AddClasses (hostClasses, "host.nativeaot", "NativeAotBuildTests");
	AddClasses (hostClasses, "host.library", "BuildWithLibraryTests");
	AddClasses (hostClasses, "host.sdk_config", "XASdkTests", "InvalidConfigTests", "AndroidDependenciesTests", "ResolveSdksTaskTests", "ResolveMonoAndroidSdksTests", "ValidateJavaVersionTests", "OpenJdkSignatureTests", "GoogleSdkRequirementsTests", "GetMicrosoftNuGetPackagesMapTests", "AndroidNdkToolsTests");
	AddClasses (hostClasses, "host.device_tasks", "GetAvailableAndroidDevicesTests", "BootAndroidEmulatorTests", "AppDetectionTests", "ComputeRunArgumentsDiscoveryTests", "AndroidDotnetToolTests", "DebuggingTasksTests");
	AddClasses (hostClasses, "host.linker_dex", "LinkerTests", "R8Tests", "D8Tests", "ProcessAssembliesTests", "FilterAssembliesTests", "ProcessNativeLibrariesTests");
	AddClasses (hostClasses, "host.task_utils", "RemoveDirTests", "CopyIfChangedTests", "MultiThreadedMigrationTests", "MonoAndroidHelperTests", "SymbolicLinkTests", "JsonExtensionsTests", "JavaToolTaskTests", "AndroidRegExTests", "CollectNonEmptyDirectoriesTests", "ZipAlignTests", "BundleToolTaskTests", "AndroidCreateDebugKeyTests");

	var deviceClasses = new Dictionary<string, string> (StringComparer.Ordinal);
	AddClasses (deviceClasses, "device.install_run", "InstallAndRunTests", "UncaughtExceptionTests", "NativeLibraryLoadTests", "ExportAttributeBuildTest", "WebViewJavascriptInterfaceTests", "InterfaceCollectionTests", "KotlinSuspendTests");
	AddClasses (deviceClasses, "device.install", "InstallTests", "BundleToolTests", "BundleToolNoAbiSplitTests", "FastDevTest");
	AddClasses (deviceClasses, "device.r8", "R8RuntimeRemappingBuildTests", "R8RuntimeRemappingTests", "ScopedTypeMapR8Tests", "R8ObfuscationTests");
	AddClasses (deviceClasses, "device.debugging", "DebuggingTest");

	return (Select, ForPaths);

	HashSet<string> Select (IEnumerable<string> paths)
	{
		var selected = new HashSet<string> (StringComparer.Ordinal);
		foreach (var path in paths) {
			var normalized = path.Replace ('\\', '/').TrimStart ('/');
			var (prefix, targets, _) = Classify (path, rules);

			// SDK compilation still runs; select semantic runtime consumers rather
			// than every test category that builds against the runtime assemblies.
			string[] units = prefix switch {
				"src/Mono.Android/" when normalized.StartsWith (managedNetworkingSources, StringComparison.Ordinal) => managedNetworking,
				"src/Mono.Android/" when IsMonoAndroidApiSurface (normalized) => managedApiSurface,
				"src/Mono.Android/" => managedRuntime,
				"src/Java.Interop/" => ["generator", "java_callable_wrappers", .. managedRuntime],
				"src/native/" or "src/java-runtime/" => [B, .. nativeRuntime],
				"src/Microsoft.Android.Sdk.TrimmableTypeMap/" => typeMapGenerator,
				"src/Xamarin.Android.Build.Tasks/" when normalized.StartsWith (taskMessageResources, StringComparison.Ordinal) => taskMessages,
				"src/Xamarin.Android.Build.Tasks/" when TargetsSubsystem (normalized) is string subsystem => TaskUnits (targets, subsystem, targetsAlwaysKept),
				"src/Xamarin.Android.Build.Tasks/" or "src/Microsoft.Android.Build.Tasks/" when TaskSource (normalized) is string task => TaskUnits (targets, task, []),
				"build-tools/gradle/" => gradleWrapper,
				"src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/" => OwningUnit (normalized, hostClasses) ?? targets,
				"tests/MSBuildDeviceIntegration/" => OwningUnit (normalized, deviceClasses) ?? targets,
				"src/Xamarin.Android.Build.Tasks/Tests/" when normalized.StartsWith (projectTemplates, StringComparison.Ordinal) => Without (targets, taskUnitTests),
				"external/" when IsUnder (normalized, "external/android-api-docs") => Without (heavy, [.. taskUnitTests, "host.linker_dex"]),
				"external/" when nativeSubmodules.Any (s => IsUnder (normalized, s)) => [B, .. nativeRuntime],
				string p when bindingToolPrefixes.Contains (p) => Without (targets, [.. taskUnitTests, "host.linker_dex"]),
				string p when appContentPrefixes.Contains (p) => Without (targets, taskUnitTests),
				string p when sdkPackagingPrefixes.Contains (p) => Without (targets, lightUnits),
				_ => targets,
			};
			if (IsInertDocument (normalized))
				units = none;
			foreach (var unit in units) {
				selected.Add (unit switch {
					H => "host.*",
					D => "device.*",
					T => "trimming.*",
					_ => unit,
				});
			}
		}

		return selected;
	}

	List<(string, string)> ForPaths (string[] paths)
	{
		var selected = Select (paths);
		Console.WriteLine ($"Selected test units: {string.Join (", ", selected.Order (StringComparer.Ordinal))}");
		return [
			("HostCategoryFilter", ClassFilter ("host.*", hostUnits, hostClasses)),
			("DeviceCategoryFilter", ClassFilter ("device.*", deviceUnits, deviceClasses)),
			("RunCoreClrFullTrimming", RunTrimming ("trimming.coreclr_full")),
			("RunNativeAotTrimming", RunTrimming ("trimming.nativeaot")),
			("RunPartialTrimming", RunTrimming ("trimming.partial")),
		];

		string RunTrimming (string unit) => selected.Contains ("trimming.*") || selected.Contains (unit) ? "true" : "false";

		string ClassFilter (string wildcard, string[] projectUnits, Dictionary<string, string> classes)
		{
			if (selected.Contains (wildcard) || projectUnits.All (selected.Contains))
				return "all";
			var classNames = classes.Where (p => selected.Contains (p.Value)).Select (p => p.Key).Order (StringComparer.Ordinal).ToArray ();
			if (classNames.Length == 0)
				return "none";
			return string.Join ('|', classNames.SelectMany (name => new [] {
				$"ClassName=Xamarin.Android.Build.Tests.{name}",
				$"ClassName=Xamarin.Android.Build.Tests.Tasks.{name}",
			}));
		}
	}

	static void AddClasses (Dictionary<string, string> map, string unit, params string[] classes)
	{
		foreach (var c in classes)
			map [c] = unit;
	}

	// Maps a test source file (Name.cs or Name.Part.cs) to the category owning that class.
	static string[]? OwningUnit (string path, Dictionary<string, string> classes)
	{
		if (!path.EndsWith (".cs", StringComparison.Ordinal))
			return null;
		var name = path [(path.LastIndexOf ('/') + 1)..];
		name = name [..name.IndexOf ('.')];
		if (classes.TryGetValue (name, out var unit))
			return [unit];
		return null;
	}

	// Returns the path of a C# task source relative to a build task assembly's Tasks/ folder.
	static string? TaskSource (string path)
	{
		foreach (var root in new [] { "src/Xamarin.Android.Build.Tasks/Tasks/", "src/Microsoft.Android.Build.Tasks/Tasks/" }) {
			if (path.StartsWith (root, StringComparison.Ordinal) && path.EndsWith (".cs", StringComparison.Ordinal))
				return path [root.Length..];
		}
		return null;
	}

	// Returns the subsystem name of a specialised .targets file shipped by Xamarin.Android.Build.Tasks,
	// or null for generic, pipeline-wide or non-targets files.
	string? TargetsSubsystem (string path)
	{
		const string extension = ".targets";
		if (!path.StartsWith (buildTasksSources, StringComparison.Ordinal) ||
				!path.EndsWith (extension, StringComparison.Ordinal) ||
				path.Contains ("/Tests/", StringComparison.Ordinal))
			return null;
		var name = path [(path.LastIndexOf ('/') + 1)..];
		name = name [..(name.Length - extension.Length)];
		if (name == "Microsoft.Android.Sdk")
			return null;
		foreach (var p in new [] { "Microsoft.Android.Sdk.", "Xamarin.Android." }) {
			if (name.StartsWith (p, StringComparison.Ordinal)) {
				name = name [p.Length..];
				break;
			}
		}
		if (name.Length == 0 || targetsGenericMarkers.Any (m => name.Contains (m, StringComparison.OrdinalIgnoreCase)))
			return null;
		return name;
	}

	static bool IsUnder (string path, string dir) =>
		path == dir || path.StartsWith (dir + "/", StringComparison.Ordinal);

	// C# sources in Mono.Android's hand-written Android.* API namespaces, excluding the
	// Android.Runtime interop layer (JNIEnv, type manager, remapping), plus the binding
	// metadata (transforms, enum/method maps, public API baselines) that shapes the API.
	static bool IsMonoAndroidApiSurface (string path)
	{
		if (!path.StartsWith (monoAndroidSources, StringComparison.Ordinal))
			return false;
		var rest = path [monoAndroidSources.Length..];
		if (IsMonoAndroidApiMetadata (rest))
			return true;
		if (!rest.EndsWith (".cs", StringComparison.Ordinal))
			return false;
		var slash = rest.IndexOf ('/');
		if (slash <= 0)
			return false;
		var dir = rest [..slash];
		return dir.StartsWith ("Android.", StringComparison.Ordinal) && dir != "Android.Runtime";
	}

	// Binding metadata files relative to src/Mono.Android/: API transforms, root-level
	// enum/method mapping tables and public API baseline files.
	static bool IsMonoAndroidApiMetadata (string rest)
	{
		if (rest.StartsWith ("Transforms/", StringComparison.Ordinal) || rest.Contains ("PublicAPI", StringComparison.Ordinal))
			return true;
		if (rest.Contains ('/'))
			return false;
		return rest.EndsWith (".csv", StringComparison.Ordinal) || rest == "metadata";
	}

	// Drops specialised categories whose subsystem keywords the task source or targets name does not mention.
	string[] TaskUnits (string[] targets, string task, string[] alwaysKept)
	{
		if (taskInfrastructureMarkers.Any (m => task.Contains (m, StringComparison.OrdinalIgnoreCase)))
			return targets;
		var dropped = specialisedTaskUnits
			.Where (s => !alwaysKept.Contains (s.Unit))
			.Where (s => !s.Keywords.Any (k => task.Contains (k, StringComparison.OrdinalIgnoreCase)))
			.Select (s => s.Unit)
			.ToArray ();
		if (dropped.Length == 0)
			return targets;
		return targets.SelectMany (t => t == H ? hostUnits : t == D ? deviceUnits : new [] { t })
			.Where (t => !dropped.Contains (t))
			.ToArray ();
	}

	// Expands the Xamarin.Android.Build.Tests target into its categories and drops excluded units.
	string[] Without (string[] targets, string[] excluded) =>
		targets.SelectMany (t => t == H ? hostUnits : new [] { t })
			.Where (t => !excluded.Contains (t))
			.ToArray ();

	bool IsInertDocument (string path) =>
		path.EndsWith (".md", StringComparison.OrdinalIgnoreCase) &&
		!nonInertMarkers.Any (m => (path + "/").Contains (m, StringComparison.Ordinal));
}

bool IsOutputOnlySource (string path)
{
	path = path.Replace ('\\', '/').TrimStart ('/');
	return outputOnlySources.Any (p => path.StartsWith (p, StringComparison.Ordinal)) &&
		!testTimeSources.Any (p => path.StartsWith (p, StringComparison.Ordinal)) &&
		!path.Contains ("/Tests/", StringComparison.Ordinal);
}

(string? Prefix, string[] Targets, string Reason) Classify (string path, (string Prefix, string[] Targets, string Reason)[] table)
{
	path = path.Replace ('\\', '/').TrimStart ('/');
	var fileName = path [(path.LastIndexOf ('/') + 1)..];
	if (table == rules && inertFileNames.Contains (fileName) && !nonInertMarkers.Any (m => (path + "/").Contains (m, StringComparison.Ordinal)))
		return (fileName, none, "documentation file");

	(string? Prefix, string[] Targets, string Reason) best = (null, everything, "unmatched path: fail open");
	foreach (var rule in table) {
		if (path.StartsWith (rule.Prefix, StringComparison.Ordinal) && rule.Prefix.Length > (best.Prefix?.Length ?? -1))
			best = rule;
	}
	return best;
}
