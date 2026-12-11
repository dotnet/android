// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Cecil;

namespace Xamarin.Android.Build.Tests;

[TestClass]
public class BannedPInvokeTests
{
	// This is the Microsoft banned C API list that BinScope checks. It is copied from `BannedCApi` in
	// https://github.com/dotnet/macios/blob/main/tests/cecil-tests/Test.cs (copied at commit 2b19c99),
	// without the `malloc` entry, which is a macios-only rule. Keep the two lists in sync.
	//
	// Names are compared without regard to case: the list is lower case, but Win32 functions have names
	// such as `CopyMemory`. A trailing 'A' or 'W' is ignored as well: `lstrlenW` is the Unicode variant
	// of the banned `lstrlen`.
	static readonly HashSet<string> BannedCApi = new (StringComparer.OrdinalIgnoreCase) {
		"_alloca", "_ftcscat", "_ftcscpy", "_getts", "_gettws", "_i64toa",
		"_i64tow", "_itoa", "_itow", "_makepath", "_mbccat", "_mbccpy",
		"_mbscat", "_mbscpy", "_mbslen", "_mbsnbcat", "_mbsnbcpy", "_mbsncat",
		"_mbsncpy", "_mbstok", "_mbstrlen", "_snprintf", "_sntprintf",
		"_sntscanf", "_snwprintf", "_splitpath", "_stprintf", "_stscanf",
		"_tccat", "_tccpy", "_tcscat", "_tcscpy", "_tcsncat", "_tcsncpy",
		"_tcstok", "_tmakepath", "_tscanf", "_tsplitpath", "_ui64toa",
		"_ui64tot", "_ui64tow", "_ultoa", "_ultot", "_ultow", "_vsnprintf",
		"_vsntprintf", "_vsnwprintf", "_vstprintf", "_wmakepath", "_wsplitpath",
		"alloca", "changewindowmessagefilter", "chartooem", "chartooema",
		"chartooembuffa", "chartooembuffw", "chartooemw", "copymemory", "gets",
		"isbadcodeptr", "isbadhugereadptr", "isbadhugewriteptr", "isbadreadptr",
		"isbadstringptr", "isbadwriteptr", "lstrcat", "lstrcata", "lstrcatn",
		"lstrcatna", "lstrcatnw", "lstrcatw", "lstrcpy", "lstrcpya", "lstrcpyn",
		"lstrcpyna", "lstrcpynw", "lstrcpyw", "lstrlen", "lstrncat", "makepath",
		"memcpy", "oemtochar", "oemtochara", "oemtocharw", "rtlcopymemory", "scanf",
		"snscanf", "snwscanf", "sprintf", "sprintfa", "sprintfw", "sscanf", "strcat",
		"strcata", "strcatbuff", "strcatbuffa", "strcatbuffw", "strcatchainw",
		"strcatn", "strcatna", "strcatnw", "strcatw", "strcpy", "strcpya", "strcpyn",
		"strcpyna", "strcpynw", "strcpyw", "strlen", "strncat", "strncata", "strncatw",
		"strncpy", "strncpya", "strncpyw", "strtok", "swprintf", "swscanf", "vsnprintf",
		"vsprintf", "vswprintf", "wcscat", "wcscpy", "wcslen", "wcsncat", "wcsncpy",
		"wcstok", "wmemcpy", "wnsprintf", "wnsprintfa", "wnsprintfw", "wscanf", "wsprintf",
		"wsprintfa", "wsprintfw", "wvnsprintf", "wvnsprintfa", "wvnsprintfw", "wvsprintf",
		"wvsprintfa", "wvsprintfw",
	};

	// Name prefixes of the assemblies that we build and ship. The directories we scan also hold
	// third-party assemblies, which are not ours to change.
	static readonly string [] FirstPartyAssemblyPrefixes = [
		"AndroidBuildConfig",
		"Java.Interop",
		"Microsoft.Android.",
		"Mono.Android",
		"Xamarin.",
		"class-parse",
		"generator",
	];

	// This only finds methods that are declared as P/Invokes (`DllImport`, and the `DllImport` stubs that
	// `LibraryImport` generates). It does not find native functions that are loaded in other ways, such as
	// function pointers from `NativeLibrary.GetExport` or `dlsym`.
	[TestMethod]
	public void ShippedAssembliesDoNotImportBannedCFunctions ()
	{
		var banned = new List<string> ();
		int pinvokeCount = 0;

		foreach (var assemblyPath in GetShippedAssemblies ()) {
			using var module = ModuleDefinition.ReadModule (assemblyPath);
			foreach (var type in module.GetTypes ()) {
				foreach (var method in type.Methods.Where (m => m.IsPInvokeImpl)) {
					pinvokeCount++;
					var entryPoint = method.PInvokeInfo.EntryPoint;
					if (IsBanned (entryPoint))
						banned.Add ($"{assemblyPath}: {type.FullName}.{method.Name} imports '{entryPoint}' from '{method.PInvokeInfo.Module.Name}'");
				}
			}
		}

		Assert.AreNotEqual (0, pinvokeCount, "No P/Invokes were found in the shipped assemblies, so nothing was checked. If they really have none any more, remove this test.");
		if (banned.Count > 0)
			Assert.Fail ($"Found P/Invokes of banned C functions (see {nameof (BannedCApi)}):{Environment.NewLine}{string.Join (Environment.NewLine, banned)}");
	}

	static bool IsBanned (string entryPoint)
	{
		if (BannedCApi.Contains (entryPoint))
			return true;
		return entryPoint.Length > 1 && (entryPoint [^1] is 'A' or 'a' or 'W' or 'w') && BannedCApi.Contains (entryPoint [..^1]);
	}

	// Assemblies in the runtime and SDK packs, and the analyzer in the reference pack.
	// Microsoft.Android.dll is built for each API level, and the build packs each configured level that has one.
	static List<string> GetShippedAssemblies ()
	{
		var runtimeRoot = GetBuildMetadata ("RuntimePackAssembliesRoot");
		var sdkToolsDirectory = GetBuildMetadata ("SdkPackToolsDirectory");
		var analyzerAssembly = GetBuildMetadata ("ReferencePackAnalyzerAssembly");
		var apiLevels = GetBuildMetadata ("RuntimePackApiLevels").Split (';');
		var stableDirectory = Path.Combine (runtimeRoot, GetBuildMetadata ("RuntimePackLatestStableApiLevel"));
		AssertDirectoryExists (runtimeRoot);
		AssertFileExists (Path.Combine (stableDirectory, "Microsoft.Android.dll"));
		AssertFileExists (Path.Combine (stableDirectory, "Microsoft.Android.Runtime.NativeAOT.dll"));
		AssertFileExists (analyzerAssembly);

		var apiLevelDirectories = Directory.EnumerateDirectories (runtimeRoot)
			.Where (directory => apiLevels.Contains (Path.GetFileName (directory)) && File.Exists (Path.Combine (directory, "Microsoft.Android.dll")))
			.ToList ();
		foreach (var directory in apiLevelDirectories)
			AssertFileExists (Path.Combine (directory, "Java.Interop.dll"));

		var assemblies = new List<string> { analyzerAssembly };
		foreach (var directory in apiLevelDirectories.Append (sdkToolsDirectory).Append (Path.Combine (sdkToolsDirectory, "net"))) {
			AssertDirectoryExists (directory);
			var found = Directory.EnumerateFiles (directory, "*.dll")
				.Where (path => FirstPartyAssemblyPrefixes.Any (prefix => Path.GetFileName (path).StartsWith (prefix, StringComparison.Ordinal)))
				.ToList ();
			Assert.IsNotEmpty (found, $"No assemblies to scan in '{directory}'.");
			assemblies.AddRange (found);
		}
		return assemblies;
	}

	static void AssertDirectoryExists (string directory) =>
		Assert.IsTrue (Directory.Exists (directory),
			$"The directory '{directory}' does not exist. Build the SDK first, in the same configuration as this test (`make prepare && make leeroy`, or `build.cmd` on Windows).");

	static void AssertFileExists (string file) =>
		Assert.IsTrue (File.Exists (file),
			$"The assembly '{file}' does not exist. Build the SDK first, in the same configuration as this test (`make prepare && make leeroy`, or `build.cmd` on Windows).");

	static string GetBuildMetadata (string key) =>
		typeof (BannedPInvokeTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute> ()
			.Single (attribute => attribute.Key == key).Value ?? throw new InvalidOperationException ($"Missing assembly metadata: {key}");
}
