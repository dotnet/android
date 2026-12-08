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
// The mac build additionally builds the PR base, then the PR incrementally, and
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
	("src/aapt2/", heavy, "aapt2 provisioning"),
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
	_ => Usage (),
};

int Usage ()
{
	Console.Error.WriteLine ("""
		Usage:
		  select-test-stages.cs < changed-paths
		  select-test-stages.cs hash <bin-dir> <subdir>... > hashes.txt
		  select-test-stages.cs outputs <base-hashes.txt> <head-hashes.txt> < changed-paths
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
