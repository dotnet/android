#!/usr/bin/env dotnet
#:property TargetFramework=net11.0
#:property EnableSourceLink=false
#:property EnableSourceControlManagerQueries=false
#:property PublishAot=false
// Scores the PR test selector against labeled change scenarios.
//
// Every scenario lists changed paths and the selection units (test projects or
// categories of the heavy test projects, see units.json) that should run. The
// selector is run once in `units` mode and each (scenario, unit) pair is counted
// as a true/false positive/negative, by count and by estimated agent-minutes.
//
//   dotnet run build-tools/automation/test-selection/score.cs [-- --verbose] [--scenario <id>] [--json <file>]
//
// Labels may use aliases from units.json (e.g. "@apps"), "prefix.*" wildcards and
// "!unit" exclusions, applied in order.

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

var dir = Path.GetDirectoryName (Path.GetFullPath (AppContext.GetData ("EntryPointFilePath") as string ?? "score.cs")) ?? ".";
var repo = Path.GetFullPath (Path.Combine (dir, "..", "..", ".."));
var selector = Path.Combine (repo, "build-tools", "automation", "select-test-stages.cs");
var verbose = args.Contains ("--verbose");
var only = ArgValue ("--scenario");
var jsonOut = ArgValue ("--json");
const double FnWeight = 100;

var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip };
var catalog = JsonSerializer.Deserialize<Catalog> (File.ReadAllText (Path.Combine (dir, "units.json")), jsonOptions) ?? throw new InvalidOperationException ("units.json is empty");
var units = catalog.Units;
var unitIds = units.Select (u => u.Id).ToList ();
var minutes = units.ToDictionary (u => u.Id, u => u.Minutes);
var aliases = catalog.Aliases;

var errors = CheckCoverage ();

var scenarios = (JsonSerializer.Deserialize<ScenarioFile> (File.ReadAllText (Path.Combine (dir, "scenarios.json")), jsonOptions)?.Scenarios ?? [])
	.Where (s => only is null || s.Id == only)
	.ToList ();
var duplicates = scenarios.GroupBy (s => s.Id).Where (g => g.Count () > 1).Select (g => g.Key).ToList ();
foreach (var id in duplicates)
	errors.Add ($"duplicate scenario id '{id}'");

var expected = new Dictionary<string, HashSet<string>> ();
foreach (var s in scenarios) {
	try {
		expected [s.Id] = Expand (s.Expected);
	} catch (ArgumentException e) {
		errors.Add ($"scenario '{s.Id}': {e.Message}");
	}
}
if (errors.Count > 0) {
	foreach (var e in errors)
		Console.Error.WriteLine ($"error: {e}");
	return 1;
}

var actual = RunSelector (scenarios.Select (s => (s.Id, s.Paths)).ToList ());

long tp = 0, tn = 0, fp = 0, fn = 0;
double tpMin = 0, fpMin = 0, fnMin = 0, selectedMin = 0, expectedMin = 0;
var allMin = units.Sum (u => u.Minutes);
var unitFp = unitIds.ToDictionary (u => u, _ => 0);
var unitFn = unitIds.ToDictionary (u => u, _ => 0);
int unsafeScenarios = 0, exactScenarios = 0;
var rows = new List<(string Id, string Description, List<string> Fp, List<string> Fn)> ();
foreach (var s in scenarios) {
	var want = expected [s.Id];
	var got = actual [s.Id];
	var sFp = new List<string> ();
	var sFn = new List<string> ();
	foreach (var u in unitIds) {
		bool w = want.Contains (u), g = got.Contains (u);
		if (g) selectedMin += minutes [u];
		if (w) expectedMin += minutes [u];
		if (w && g) { tp++; tpMin += minutes [u]; }
		else if (!w && !g) tn++;
		else if (g) { fp++; fpMin += minutes [u]; unitFp [u]++; sFp.Add (u); }
		else { fn++; fnMin += minutes [u]; unitFn [u]++; sFn.Add (u); }
	}
	if (sFn.Count > 0) unsafeScenarios++;
	if (sFn.Count == 0 && sFp.Count == 0) exactScenarios++;
	rows.Add ((s.Id, s.Description ?? "", sFp, sFn));
}

var total = tp + tn + fp + fn;
double precision = tp + fp == 0 ? 1 : (double) tp / (tp + fp);
double recall = tp + fn == 0 ? 1 : (double) tp / (tp + fn);
double score = 100.0 * (tp + tn - fp - FnWeight * fn) / total;
double runAllMin = allMin * scenarios.Count;

Console.WriteLine ($"Scenarios: {scenarios.Count}   units: {unitIds.Count}   decisions: {total}");
Console.WriteLine ($"  TP {tp,6}   FP {fp,6}");
Console.WriteLine ($"  FN {fn,6}   TN {tn,6}");
Console.WriteLine ($"  precision {precision:P1}   recall {recall:P1}   exact scenarios {exactScenarios}/{scenarios.Count}   scenarios with a missed unit {unsafeScenarios}");
Console.WriteLine ($"  score {score:F2}   (= 100 * (TP + TN - FP - {FnWeight} * FN) / decisions; 100 is perfect)");
Console.WriteLine ($"Agent-minutes (estimates): selected {selectedMin:N0}, ideal {expectedMin:N0}, run-all {runAllMin:N0}");
Console.WriteLine ($"  wasted (FP) {fpMin:N0}   missed (FN) {fnMin:N0}   saved vs run-all {1 - selectedMin / runAllMin:P1} (ideal {1 - expectedMin / runAllMin:P1})");

Console.WriteLine ("Per unit (FP = ran needlessly, FN = missed):");
foreach (var u in unitIds.Where (u => unitFp [u] + unitFn [u] > 0).OrderByDescending (u => FnWeight * unitFn [u] + unitFp [u]))
	Console.WriteLine ($"  {u,-24} FP {unitFp [u],4}   FN {unitFn [u],4}");

var shown = rows.Where (r => r.Fn.Count > 0 || r.Fp.Count > 0).OrderByDescending (r => r.Fn.Count * FnWeight + r.Fp.Count);
Console.WriteLine (verbose || only is not null ? "Scenarios with errors:" : "Worst scenarios (--verbose for all):");
foreach (var r in verbose || only is not null ? shown : shown.Take (15)) {
	Console.WriteLine ($"  {r.Id}: {r.Description}");
	if (r.Fn.Count > 0) Console.WriteLine ($"    missed: {string.Join (' ', r.Fn)}");
	if (r.Fp.Count > 0) Console.WriteLine ($"    extra:  {Compress (r.Fp)}");
}

if (jsonOut is not null) {
	var result = new JsonObject {
		["score"] = score, ["tp"] = tp, ["tn"] = tn, ["fp"] = fp, ["fn"] = fn,
		["precision"] = precision, ["recall"] = recall, ["selectedMinutes"] = selectedMin, ["idealMinutes"] = expectedMin, ["runAllMinutes"] = runAllMin,
	};
	File.WriteAllText (jsonOut, result.ToJsonString (new JsonSerializerOptions { WriteIndented = true }));
}
return 0;

string? ArgValue (string name)
{
	var i = Array.IndexOf (args, name);
	return i >= 0 && i + 1 < args.Length ? args [i + 1] : null;
}

HashSet<string> Expand (IEnumerable<string> labels, int depth = 0)
{
	if (depth > 10)
		throw new ArgumentException ("alias recursion");
	var set = new HashSet<string> ();
	foreach (var label in labels) {
		var exclude = label.StartsWith ('!');
		var name = exclude ? label [1..] : label;
		IEnumerable<string> items;
		if (aliases.TryGetValue (name, out var members))
			items = Expand (members, depth + 1);
		else if (name == "*")
			items = unitIds;
		else if (name.EndsWith (".*"))
			items = unitIds.Where (u => u.StartsWith (name [..^1], StringComparison.Ordinal));
		else if (unitIds.Contains (name))
			items = [name];
		else
			throw new ArgumentException ($"unknown unit or alias '{name}'");
		if (exclude) set.ExceptWith (items); else set.UnionWith (items);
	}
	return set;
}

string Compress (List<string> list)
{
	var set = list.ToHashSet ();
	var parts = new List<string> ();
	foreach (var alias in new [] { "@all", "@sdk", "@apps", "@host_build", "@host", "@device", "@trimming", "@device_apps", "@jitools" }) {
		var members = Expand ([alias]);
		if (members.IsSubsetOf (set)) {
			parts.Add (alias);
			set.ExceptWith (members);
		}
	}
	parts.AddRange (set.Order (StringComparer.Ordinal));
	return string.Join (' ', parts);
}

Dictionary<string, HashSet<string>> RunSelector (List<(string Id, string[] Paths)> items)
{
	var psi = new ProcessStartInfo ("dotnet", ["run", selector, "--", "units"]) {
		RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = repo,
	};
	using var p = Process.Start (psi) ?? throw new InvalidOperationException ("could not start the selector");
	var stdout = p.StandardOutput.ReadToEndAsync ();
	foreach (var (id, paths) in items)
		p.StandardInput.WriteLine (new JsonObject { ["id"] = id, ["paths"] = new JsonArray (paths.Select (x => JsonValue.Create (x)).ToArray<JsonNode?> ()) }.ToJsonString ());
	p.StandardInput.Close ();
	p.WaitForExit ();
	if (p.ExitCode != 0)
		throw new InvalidOperationException ($"selector exited with {p.ExitCode}");
	var result = new Dictionary<string, HashSet<string>> ();
	foreach (var line in stdout.Result.Split ('\n', StringSplitOptions.RemoveEmptyEntries)) {
		var selection = JsonSerializer.Deserialize<Selection> (line, jsonOptions) ?? throw new InvalidOperationException ($"bad selector output: {line}");
		result [selection.Id] = Expand (selection.Units);
	}
	foreach (var (id, _) in items)
		if (!result.ContainsKey (id))
			throw new InvalidOperationException ($"selector produced no result for '{id}'");
	return result;
}

// Every test class in the split projects must belong to exactly one unit.
List<string> CheckCoverage ()
{
	var problems = new List<string> ();
	var owners = new Dictionary<string, string> ();
	foreach (var u in units)
		foreach (var c in u.Classes)
			if (!owners.TryAdd ($"{u.Project}:{c}", u.Id))
				problems.Add ($"class {c} is in both {owners [$"{u.Project}:{c}"]} and {u.Id}");
	var ignored = catalog.NotRunOnPullRequests ?? [];
	var testAttribute = new System.Text.RegularExpressions.Regex (@"^\s*\[(Test|TestMethod|DataTestMethod)\b", System.Text.RegularExpressions.RegexOptions.Multiline);
	var classDecl = new System.Text.RegularExpressions.Regex (@"\bclass\s+([A-Za-z_][A-Za-z0-9_]*)");
	foreach (var (project, relativeDir) in catalog.Projects) {
		var found = new HashSet<string> ();
		foreach (var file in Directory.EnumerateFiles (Path.Combine (repo, relativeDir), "*.cs", SearchOption.AllDirectories)) {
			var text = File.ReadAllText (file);
			if (!testAttribute.IsMatch (text))
				continue;
			var classes = classDecl.Matches (text).Select (m => m.Groups [1].Value).ToList ();
			found.UnionWith (classes);
			if (!classes.Any (c => owners.ContainsKey ($"{project}:{c}") || ignored.Contains (c)))
				problems.Add ($"{Path.GetRelativePath (repo, file)}: no class is assigned to a unit ({string.Join (", ", classes)})");
		}
		foreach (var u in units.Where (u => u.Project == project))
			foreach (var c in u.Classes.Where (c => !found.Contains (c)))
				problems.Add ($"{u.Id}: class {c} not found in {relativeDir}");
	}
	return problems;
}

record Unit (string Id, string Project, double Minutes, string? Description, string? Filter, string[]? Classes)
{
	public string[] Classes { get; init; } = Classes ?? [];
}
record Catalog (Dictionary<string, string> Projects, List<Unit> Units, Dictionary<string, string[]> Aliases, string[]? NotRunOnPullRequests);
record Scenario (string Id, string? Source, string? Description, string[] Paths, string[] Expected);
record ScenarioFile (List<Scenario> Scenarios);
record Selection (string Id, string[] Units);
