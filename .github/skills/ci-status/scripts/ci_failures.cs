#!/usr/bin/env dotnet
#:property TargetFramework=net11.0
#:property EnableSourceLink=false
#:property EnableSourceControlManagerQueries=false
// Evidence-based failure analysis for one dnceng-public `dotnet-android` build.
// This tool is read-only: it never retries Azure stages or mutates GitHub issues.
//
// Needs a .NET 11 SDK and `az login`.
// Live:
//   dotnet run ci_failures.cs -- --build-id N [--pr N] [--repo dotnet/android] [--format markdown|json]

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

const string ORG = "https://dev.azure.com/dnceng-public";
const string PROJECT = "public";
const string RES = "499b84ac-1321-427f-aa17-267ca6975798";
const int MaxErrorLength = 2000;
const int MaxStackLines = 10;
const int MaxEvidenceLength = 500;
const int MaxDownloadErrorLines = 10;
const int UnknownAttempt = 0;
const string CrashPattern = @"sigsegv|sigabrt|tombstone|jni detected error|zero tests ran|did not complete";
const string TimeoutPattern = @"ran longer than the maximum time of \d+ minutes";
const string DownloadUrl = @"https?://(?:(?:services|downloads|plugins)\.gradle\.org\b|[^\s'""<>]+/(?:distributions/gradle-[^/\s'""<>]+\.zip\b|maven(?:2|/v1)\b))";
const string DownloadTransportError = @"\b(?:no route to host|unknownhostexception|could not resolve host|no such host is known|remote name could not be resolved|nodename nor servname provided, or not known|name resolution|connection (?:refused|reset|timed out)|(?:connect|read) timed out|sockettimeoutexception|httpclient\.timeout|(?:operation has been|operation) timed out|failed:[ \t]*timeout|(?:http(?: error)?|status code(?: does not indicate success)?|response code)[: ]+(?:429|5\d\d))\b";
const string GenericTransportErrorPattern = @"no route to host|name resolution|could not resolve host|connection refused|http (429|5\d\d)|status code.+(429|5\d\d)";
const string MavenDownloadError = @"\bcannot download (?:maven artifact|pom file for maven artifact)\b";
const string GradleWrapperDownload = @"\bdownloading(?: from)?\s+https?://(?:services|downloads)\.gradle\.org/distributions/gradle-[^/\s'""<>]+\.zip\b";
const string ExceptionChainLine = @"^(?:exception in thread\b|caused by:|[\w.$]*(?:exception|error)\b|at\s+\S+|\.\.\.\s+\d+\s+more\b)";
const string CodedIndependentErrorPattern = @"\berror (?:cs\d+|msb\d+|nu(?!1301\b)\d+|xa(?!423[67]\b)\d+|apt\d+|xagcpu\d+)";
const string IndependentErrorPattern = CodedIndependentErrorPattern + @"|\berror\s*:|assert\.|expected:";
const string GradleExecFailurePattern = @"\berror msb3073\b.*\bgradlew(?:\.(?:bat|cmd|sh))?\b.*\bexited with code\s+[\x27\x22]?\d+";
const string TransportExecFailurePattern = @"\berror msb3073\b.*\b(?:curl|git(?:\.exe)?)\b.*\bexited with code\s+[\x27\x22]?\d+";
const string KnownInfrastructureErrorPattern = @"\b(?:nu1301|atcpu|azure artifacts|azure devops|pkgs\.dev\.azure\.com|dev\.azure\.com)\b";
const string AzureCacheLockPattern = @"\bmsal_token_cache\.(?:bin|json)\.lockfile\b";
const string AzureCacheError = "Azure CLI could not access its MSAL token cache lock. Stop other Azure CLI commands using this profile and rerun the analyzer serially. If the error persists, check the profile's permissions.";
var AzCli = OperatingSystem.IsWindows () ? "az.cmd" : "az";
var gradleDownloadFailure = new Classification ("transient-infrastructure", 0.90, "Gradle could not fetch its distribution or a Maven dependency because of a transport or server failure.");
var significantLogPattern = new Regex (@"(?i)##\[error\]|\berror\b|exception|failed|atcpu|http\s+4\d\d|http\s+5\d\d|status code.+(?:4\d\d|5\d\d)|rate limit|no space|stopped hearing|device offline|timed out|timeout|" +
	CrashPattern + "|" + GenericTransportErrorPattern);

string? buildId = null;
string? pr = null;
string repo = "dotnet/android";
string format = "markdown";
var fetchErrors = new List<string> ();
bool prDiffAvailable = false;
var taskLogs = new Dictionary<string, (bool available, string text)> (StringComparer.Ordinal);

for (int i = 0; i < args.Length; i++) {
	switch (args [i]) {
		case "--build-id":
			buildId = ++i < args.Length ? args [i] : null;
			break;
		case "--pr":
			pr = ++i < args.Length ? args [i] : null;
			break;
		case "--repo":
			repo = ++i < args.Length ? args [i] : repo;
			break;
		case "--format":
			format = ++i < args.Length ? args [i] : format;
			break;
	}
}

if (format != "markdown" && format != "json") {
	Console.Error.WriteLine ("--format must be 'markdown' or 'json'");
	return 1;
}

if (string.IsNullOrEmpty (buildId) || !buildId.All (char.IsAsciiDigit)) {
	Console.Error.WriteLine ("usage: dotnet run ci_failures.cs -- --build-id N [--pr N] [--repo dotnet/android] [--format markdown|json]");
	return 1;
}

var build = AzJson ($"{ORG}/{PROJECT}/_apis/build/builds/{buildId}?api-version=7.1") as JsonObject ?? new JsonObject ();
pr ??= StrN (build ["pr"]);
if (string.IsNullOrEmpty (pr)) {
	var sourceBranch = Str (build ["sourceBranch"]);
	var prMatch = Regex.Match (sourceBranch, @"^refs/pull/(?<pr>\d+)/merge$");
	if (prMatch.Success)
		pr = prMatch.Groups ["pr"].Value;
}

var rootTimeline = AzJson ($"{ORG}/{PROJECT}/_apis/build/builds/{buildId}/timeline?api-version=7.1") as JsonObject ?? new JsonObject ();
var timelines = LoadTimelines (rootTimeline);
var failedTests = AzPagedArray ($"{ORG}/{PROJECT}/_apis/test/ResultsByBuild?buildId={buildId}&outcomes=Failed&api-version=7.1-preview");
var runs = GetArray (AzJson ($"{ORG}/{PROJECT}/_apis/test/runs?buildUri=vstfs:///Build/Build/{buildId}&api-version=7.1&includeRunDetails=true"), "value");
var prFiles = LoadPrFiles ();
var runResults = new ConcurrentDictionary<int, JsonArray> ();
var failures = new List<Failure> ();

AnalyzeFailedTests ();
AnalyzeIncompleteRuns ();
AnalyzeTimelineFailures ();

failures = failures
	.GroupBy (f => $"{f.Stage.RefName}|{f.Fingerprint}", StringComparer.Ordinal)
	.Select (g => MergeFailures (g.ToList ()))
	.OrderBy (f => f.Stage.Name, StringComparer.Ordinal)
	.ThenBy (f => f.Fingerprint, StringComparer.Ordinal)
	.ToList ();

var retryPlan = BuildRetryPlan (failures);
var report = new AnalysisReport {
	SchemaVersion = 1,
	BuildId = buildId,
	Pr = pr,
	Build = new BuildSummary {
		Status = Str (build ["status"]),
		Result = Str (build ["result"]),
		SourceBranch = Str (build ["sourceBranch"]),
		SourceVersion = Str (build ["sourceVersion"]),
	},
	Failures = failures,
	RetryPlan = retryPlan,
	Errors = fetchErrors.Distinct (StringComparer.Ordinal).ToList (),
};

if (format == "json") {
	Console.WriteLine (JsonSerializer.Serialize (report, ReportJsonContext.Default.AnalysisReport));
} else {
	PrintMarkdown (report);
}

return fetchErrors.Count == 0 ? 0 : 2;

void AnalyzeTimelineFailures ()
{
	foreach (var timeline in timelines) {
		var records = timeline.Records;
		foreach (var record in records) {
			if (record is null || !IsFailed (record))
				continue;
			var type = Str (record ["type"]);
			if (type != "Task" && type != "Job")
				continue;

			var stage = StageFor (record, records);
			if (stage is null)
				continue;
			var isGate = type == "Task" && Str (record ["name"]) == "fail if any issues occurred";
			var gatedRoots = isGate ? TasksWithIssues (record, records, stage, timeline.IsCurrent) : [];
			if (isGate && gatedRoots.Count == 0 && JobFor (record, records) is JsonNode gateJob) {
				var jobName = Str (gateJob ["name"]);
				// Without a job name on the test run, only a single-job stage is unambiguous.
				var singleJob = !records.Any (r => r is not null && r != gateJob &&
					Str (r ["type"]) == "Job" && StageFor (r, records) == stage);
				if (failures.Any (failure =>
						(failure.Test is not null || failure.Fingerprint.StartsWith ("incomplete-run|", StringComparison.Ordinal)) &&
						failure.Stage.RefName.Length > 0 && failure.Stage.RefName == Str (stage ["refName"]) &&
						failure.Stage.Attempt == Math.Max (1, ToInt (stage ["attempt"])) &&
						failure.Stage.IsCurrent == timeline.IsCurrent &&
						(failure.Job.Length == 0 ? singleJob : failure.Job == jobName)))
					continue;
			}
			// If tests do not explain this job's gate, report the tasks that ended with errors.
			foreach (var root in gatedRoots.Count > 0 ? gatedRoots : [record])
				AddTimelineFailure (root, type, stage, records, timeline.IsCurrent, gatedRoots.Count > 0);
		}
	}
}

void AddTimelineFailure (JsonNode record, string type, JsonNode stage, JsonArray records, bool isCurrent, bool surfacedByGate)
{
	var timelineMessages = IssueMessages (record);
	var messages = timelineMessages.ToList ();
	var download = messages.Select (FindGradleDownloadFailure).FirstOrDefault (failure => failure is not null);
	string fullTaskLog = "";
	bool downloadLogUnavailable = false;
	if (type == "Task" && (NeedsTaskLog (messages) || download is not null)) {
		var (available, logText) = TaskLog (record);
		if (available) {
			fullTaskLog = logText;
			download ??= FindGradleDownloadFailure (logText);
			messages.AddRange (SignificantLogLines (logText));
		} else if (download is not null)
			downloadLogUnavailable = true;
	}
	messages = DistinctMeaningful (messages);
	var job = JobFor (record, records);
	if (messages.Count == 0) {
		if (!surfacedByGate && type == "Task" && job is not null && IssueMessages (job).Count > 0)
			return;
		if (type == "Job" && HasFailedTaskDescendant (record, records))
			return;
		messages.Add ("No timeline issue or readable task log identified the root cause.");
	}
	var classification = downloadLogUnavailable
		? new Classification ("unknown", 0.45, "The task log was unavailable, so the download may not explain every task error.")
		: ClassifyRoot (messages, timelineMessages, prFiles, download is not null, fullTaskLog);
	var taskName = type == "Task" ? Str (record ["name"]) : "";
	var jobName = job is null ? (type == "Job" ? Str (record ["name"]) : "") : Str (job ["name"]);
	var fingerprint = RootFingerprint (messages, taskName, jobName);
	var terms = SearchTerms (messages, taskName, jobName);
	var retryable = IsRetryable (classification.Category, classification.Confidence);
	var evidence = classification == gradleDownloadFailure && download is { } failure
		? DownloadEvidence (failure)
		: CompactEvidence (messages, classification);
	if (surfacedByGate)
		evidence.Insert (0, $"This task ended with issues ({Str (record ["result"])}); 'fail if any issues occurred' failed the job.");

	failures.Add (new Failure {
		Fingerprint = fingerprint,
		Stage = ToStageInfo (stage, isCurrent),
		Job = jobName,
		Task = taskName,
		Classification = classification.Category,
		Confidence = classification.Confidence,
		Gating = IsGatingStage (stage),
		Evidence = evidence,
		IssueSearchTerms = terms,
		Retry = new RetryRecommendation {
			Recommended = retryable,
			Safe = retryable,
			Reason = classification.Reason,
		},
	});
}

List<JsonNode> TasksWithIssues (JsonNode gate, JsonArray records, JsonNode stage, bool isCurrent)
{
	var parentId = Str (gate ["parentId"]);
	return records
		.Where (r => r is not null && r != gate && parentId.Length > 0 && Str (r ["parentId"]) == parentId &&
			Str (r ["type"]) == "Task" && Str (r ["result"]) == "succeededWithIssues" &&
			(ToInt (r ["errorCount"]) > 0 || (r ["issues"] as JsonArray ?? []).Any (issue => Str (issue? ["type"]) == "error")) &&
			!IsExplainedTestRunnerExit (r, stage, records, isCurrent))
		.Cast<JsonNode> ()
		.OrderBy (r => ToInt (r ["order"]))
		.ToList ();
}

bool IsExplainedTestRunnerExit (JsonNode task, JsonNode stage, JsonArray records, bool isCurrent)
{
	var issueMessages = IssueMessages (task);
	if (issueMessages.Count == 0 || !issueMessages.Any (IsTestRunExitMessage) ||
		issueMessages.Any (message => !IsGenericRunnerMessage (message)))
		return false;

	var (logAvailable, logText) = TaskLog (task);
	if (!logAvailable)
		return false;
	if (FindGradleDownloadFailure (logText) is not null ||
			HasAdditionalTaskLogFailure (logText))
		return false;

	var stageRef = Str (stage ["refName"]);
	var stageAttempt = Math.Max (1, ToInt (stage ["attempt"]));
	var taskName = Str (task ["name"]);
	if (!taskName.StartsWith ("run ", StringComparison.OrdinalIgnoreCase))
		return false;
	var testRunTitle = taskName ["run ".Length..].Trim ();
	var job = JobFor (task, records);
	var jobName = Str (job? ["name"]);
	var jobId = Str (job? ["id"]);
	var singleJob = !records.Any (record => record is not null &&
		Str (record ["type"]) == "Job" && StageFor (record, records) == stage &&
		Str (record ["id"]) != jobId);
	return failures.Any (failure =>
		failure.Fingerprint.StartsWith ("incomplete-run|", StringComparison.Ordinal) &&
		failure.Evidence.Any (evidence => IsMatchingTestRun (evidence, testRunTitle)) &&
		stageRef.Length > 0 && failure.Stage.RefName == stageRef &&
		failure.Stage.Attempt == stageAttempt && failure.Stage.IsCurrent == isCurrent &&
		(failure.Job.Length > 0 && jobName.Length > 0
			? failure.Job == jobName
			: singleJob));
}

bool IsMatchingTestRun (string evidence, string testRunTitle)
	=> Regex.IsMatch (evidence,
		$@"did not complete in {Regex.Escape (testRunTitle)}(?:-\d+)?(?: \(Auto-Retry\))?;",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

bool IsTestRunExitMessage (string message)
	=> Regex.IsMatch (StripLogTimestamp (message), @"(?i)^\s*(?:##\[error\]\s*)?test run failed with exit code -?\d+\.?\s*$");

bool IsGenericRunnerMessage (string message)
{
	var normalized = StripLogTimestamp (message);
	return IsTestRunExitMessage (normalized) ||
		Regex.IsMatch (normalized, @"(?i)^\s*(?:##\[error\]\s*)?(?:powershell|bash|process|command).*(?:exited|failed)\b.*$");
}

string StripLogTimestamp (string message)
	=> Regex.Replace (message, @"^\d{4}-\d{2}-\d{2}T\S+\s+", "");

void AnalyzeFailedTests ()
{
	if (failedTests.Count == 0)
		return;

	var runById = new Dictionary<int, JsonNode> ();
	foreach (var run in runs)
		if (run is not null)
			runById [ToInt (run ["id"])] = run;

	var failedByIdentity = new Dictionary<(string name, string storage, string error), List<JsonNode>> ();
	foreach (var failed in failedTests) {
		if (failed is null)
			continue;
		var name = Str (failed ["automatedTestName"]);
		if (name.Length == 0)
			continue;
		var storage = Str (failed ["automatedTestStorage"]);
		var result = failed;
		// ResultsByBuild omits errorMessage/stackTrace and strips test parameters, for example
		// "Foo.Bar " instead of "Foo.Bar (NativeAOT)". Result IDs are unique within a run.
		var details = ResultsForRun (ToInt (failed ["runId"]))
			.FirstOrDefault (row => row is not null &&
				ToInt (failed ["id"]) > 0 &&
				ToInt (row ["id"]) == ToInt (failed ["id"]) &&
				Str (row ["automatedTestStorage"]) == storage);
		if (details is not null) {
			result = details.DeepClone ();
			result ["runId"] = ToInt (failed ["runId"]);
			name = Str (result ["automatedTestName"]);
		}
		name = name.TrimEnd ();
		var identity = (name, storage, TestErrorSignature (result));
		if (!failedByIdentity.TryGetValue (identity, out var list))
			failedByIdentity [identity] = list = [];
		list.Add (result);
	}

	foreach (var (identity, rows) in failedByIdentity) {
		var (testName, storage, errorSignature) = identity;
		var failedRunIds = rows.Select (r => ToInt (r ["runId"])).Where (id => id > 0).ToHashSet ();
		var family = "";
		foreach (var runId in failedRunIds)
			if (runById.TryGetValue (runId, out var run)) {
				family = BaseOf (Str (run ["name"]));
				break;
			}

		var candidates = runs
			.Where (r => r is not null && (family.Length == 0 || BaseOf (Str (r ["name"])) == family))
			.Cast<JsonNode> ()
			.ToList ();
		var configRows = new Dictionary<string, List<(string completed, string outcome, bool autoRetry, int attempt, int order)>> (StringComparer.Ordinal);
		var rawError = Str (rows [0] ["errorMessage"]);
		var rawStack = Str (rows [0] ["stackTrace"]);
		var errorDetails = rawError + "\n" + rawStack;
		var fullError = Trunc (rawError.Replace ("\r", "").Trim (), MaxErrorLength);
		var error = FirstLine (fullError);
		var stack = string.Join ("\n", Lines (rawStack).Take (MaxStackLines));
		int observationOrder = 0;

		foreach (var run in candidates) {
			var runId = ToInt (run ["id"]);
			var results = ResultsForRun (runId);
			var matches = results
				.Where (row => row is not null && Str (row ["automatedTestName"]).TrimEnd () == testName &&
					Str (row ["automatedTestStorage"]) == storage &&
					(Str (row ["outcome"]) != "Failed" ||
						TestErrorSignature (row) == errorSignature))
				.Cast<JsonNode> ()
				.OrderBy (row => Str (row ["completedDate"]), StringComparer.Ordinal)
				.ToList ();
			if (matches.Count == 0)
				continue;
			var outcomes = matches.Select (row => Str (row ["outcome"])).Where (o => o.Length > 0).ToList ();
			if (outcomes.Count == 0)
				continue;
			var displayName = ConfigName (Str (run ["name"]), family);
			var autoRetry = displayName.EndsWith (" (Auto-Retry)", StringComparison.Ordinal);
			var configName = Regex.Replace (displayName, @" \(Auto-Retry\)$", "");
			if (!configRows.TryGetValue (configName, out var observations))
				configRows [configName] = observations = [];
			var attempt = StageForRun (run)?.Attempt ?? UnknownAttempt;
			foreach (var row in matches) {
				var outcome = Str (row ["outcome"]);
				if (outcome.Length > 0)
					observations.Add ((Str (row ["completedDate"]), outcome, autoRetry, attempt, observationOrder++));
			}
		}

		var configs = configRows
			.OrderBy (pair => pair.Key, StringComparer.Ordinal)
			.Select (pair => {
				var ordered = pair.Value.OrderBy (value => value.completed, StringComparer.Ordinal).ThenBy (value => value.order).ToList ();
				return new TestConfiguration {
					Name = pair.Key,
					Outcomes = ordered.Select (value => value.outcome).ToList (),
					Attempts = ordered.Select (value => value.attempt).ToList (),
				};
			})
			.ToList ();
		var failedConfigs = configs.Count (c => c.Outcomes.Contains ("Failed", StringComparer.Ordinal));
		var passedConfigs = configs.Count (c => c.Outcomes.Count > 0 && c.Outcomes.All (o => o == "Passed"));
		var retryPassed = configs.Any (c => FailedBeforePassed (c.Outcomes));
		var passedAndFailedAcrossAttempts = configs.Any (PassedAndFailedAcrossAttempts);
		var hasRetryEvidence = retryPassed || passedAndFailedAcrossAttempts;
		var failedAfterAutoRetry = configRows.Values.SelectMany (values => values).Any (value => value.autoRetry && value.outcome == "Failed");
		var failedAfterStageRetry = configs.Any (c => c.Outcomes
			.Select ((outcome, i) => (outcome, attempt: c.Attempts [i]))
			.Where (value => value.outcome == "Failed" && value.attempt != UnknownAttempt)
			.Select (value => value.attempt)
			.Distinct ()
			.Count () > 1);
		var xref = FindXref (testName, prFiles);
		var download = FindGradleDownloadFailure (errorDetails);
		var classification = storage.Length == 0 || errorSignature.Length == 0
			? new Classification ("unknown", 0.45, "The test assembly or root error is unavailable; retry evidence cannot be matched reliably.")
			: ClassifyTest (failedConfigs, passedConfigs, hasRetryEvidence, failedAfterAutoRetry || failedAfterStageRetry, xref.Count > 0, prDiffAvailable, download is not null);
		var evidence = new List<string> ();
		if (retryPassed)
			evidence.Add ("The same test changed from Failed to Passed on retry.");
		if (passedAndFailedAcrossAttempts)
			evidence.Add ("The same test passed in one stage attempt and failed in another on the same build.");
		if (failedAfterAutoRetry)
			evidence.Add ("The test failed in the pipeline's Auto-Retry run, so the built-in retry did not clear it.");
		if (failedAfterStageRetry)
			evidence.Add ("The test failed again in a later stage attempt, so the stage retry did not clear it.");
		if (failedConfigs > 0)
			evidence.Add ($"Failed in {failedConfigs} configuration(s).");
		if (passedConfigs > 0)
			evidence.Add ($"Passed in {passedConfigs} sibling configuration(s).");
		if (xref.Count > 0)
			evidence.Add ($"PR file overlap: {string.Join (", ", xref.Take (5))}");
		if (!prDiffAvailable)
			evidence.Add ("PR diff was unavailable.");
		if (download is { } failure)
			evidence.AddRange (DownloadEvidence (failure));
		if (fullError.Length > 0)
			evidence.Add (Trunc (Regex.Replace (fullError, @"\s+", " "), MaxEvidenceLength));
		else
			evidence.Add ($"Azure returned no error message for result {ToInt (rows [0] ["id"])} in test run {ToInt (rows [0] ["runId"])}; inspect the run before classifying.");

		var retryable = IsRetryable (classification.Category, classification.Confidence);
		var failedStages = rows.Select (row => {
			runById.TryGetValue (ToInt (row ["runId"]), out var run);
			return (run, stage: StageForRun (run) ?? UnknownStage ());
		}).GroupBy (value => (value.stage.RefName, value.stage.Attempt, value.stage.IsCurrent));
		foreach (var group in failedStages) {
			var (run, stage) = group.First ();
			failures.Add (new Failure {
				Fingerprint = TestFingerprint (testName, storage, errorSignature),
				Stage = stage,
				Job = StageJobForRun (run),
				Classification = classification.Category,
				Confidence = classification.Confidence,
				Gating = stage.Result == "failed" || stage.Result == "canceled",
				Evidence = evidence,
				IssueSearchTerms = new List<string> { testName, storage, ShortTestName (testName), FirstErrorToken (error) }.Where (s => s.Length > 0).Distinct ().ToList (),
				Retry = new RetryRecommendation {
					Recommended = retryable,
					Safe = retryable,
					Reason = classification.Reason,
				},
				Test = new TestFailure {
					Name = testName,
					Assembly = storage,
					Error = fullError,
					Stack = stack,
					Configurations = configs,
					ChangedFiles = xref,
				},
			});
		}
	}
}

void AnalyzeIncompleteRuns ()
{
	foreach (var run in runs) {
		if (run is null)
			continue;
		var incomplete = ToInt (run ["incompleteTests"]);
		if (incomplete <= 0)
			continue;
		var stage = StageForRun (run) ?? UnknownStage ();
		var name = Str (run ["name"]);
		var evidence = $"{incomplete} test(s) did not complete in {name}; the test runner exited or crashed before publishing complete results.";
		var runtimeOverlap = TouchesRuntime (prFiles);
		var category = runtimeOverlap ? "likely-pr-regression" : "timeout-or-crash";
		var confidence = runtimeOverlap ? 0.70 : 0.90;
		var retryable = !runtimeOverlap;
		failures.Add (new Failure {
			Fingerprint = $"incomplete-run|{Slug (name)}",
			Stage = stage,
			Job = StageJobForRun (run),
			Classification = category,
			Confidence = confidence,
			Gating = stage.Result == "failed" || stage.Result == "canceled",
			Evidence = runtimeOverlap
				? [evidence, "The PR changes runtime/native code that can directly cause this crash shape."]
				: [evidence],
			IssueSearchTerms = [name, "incomplete tests", "native crash"],
			Retry = new RetryRecommendation {
				Recommended = retryable,
				Safe = retryable,
				Reason = runtimeOverlap
					? "The PR changes runtime/native code; inspect logcat before retrying."
					: "The lane published incomplete test results; inspect logcat for the culprit and retry the failed stage.",
			},
		});
	}
}

List<TimelineData> LoadTimelines (JsonNode root)
{
	var result = new List<TimelineData> {
		new TimelineData {
			Id = "current",
			IsCurrent = true,
			Records = GetArray (root, "records"),
		},
	};
	var loaded = new HashSet<string> (StringComparer.Ordinal);
	foreach (var stage in result [0].Records) {
		if (stage is null || Str (stage ["type"]) != "Stage")
			continue;
		var attempts = stage ["previousAttempts"] as JsonArray;
		if (attempts is null)
			continue;
		foreach (var attempt in attempts) {
			var timelineId = Str (attempt? ["timelineId"]);
			if (timelineId.Length == 0 || !loaded.Add (timelineId))
				continue;
			var previous = AzJson ($"{ORG}/{PROJECT}/_apis/build/builds/{buildId}/timeline/{timelineId}?api-version=7.1") ?? new JsonObject ();
			result.Add (new TimelineData {
				Id = timelineId,
				IsCurrent = false,
				Records = GetArray (previous, "records"),
			});
		}
	}
	return result;
}

List<string> LoadPrFiles ()
{
	if (string.IsNullOrEmpty (pr)) {
		fetchErrors.Add ("The PR number could not be derived; PR diff evidence is unavailable.");
		return [];
	}
	var (code, stdout, stderr) = Run ("gh", "pr", "diff", pr, "--repo", repo, "--name-only");
	if (code != 0) {
		Console.Error.WriteLine ($"gh diff failed: {Trunc (stderr, 200)}");
		fetchErrors.Add ($"GitHub PR diff could not be loaded for PR #{pr}.");
		return [];
	}
	prDiffAvailable = true;
	return Lines (stdout).Where (line => line.Length > 0).ToList ();
}

JsonArray ResultsForRun (int runId)
{
	if (runId <= 0)
		return new JsonArray ();
	return runResults.GetOrAdd (runId, id => AzPagedArray ($"{ORG}/{PROJECT}/_apis/test/Runs/{id}/results?api-version=7.1"));
}

(bool available, string text) TaskLog (JsonNode record)
{
	var logId = IntString (record ["log"]? ["id"]) ?? StrN (record ["log"]? ["id"]);
	if (string.IsNullOrEmpty (logId))
		return (false, "");
	if (!taskLogs.TryGetValue (logId, out var result))
		taskLogs [logId] = result = AzText ($"{ORG}/{PROJECT}/_apis/build/builds/{buildId}/logs/{logId}?api-version=7.1");
	return result;
}

JsonNode? StageFor (JsonNode record, JsonArray records)
{
	if (Str (record ["type"]) == "Stage")
		return record;
	var byId = records
		.Where (r => r is not null && Str (r ["id"]).Length > 0)
		.Cast<JsonNode> ()
		.ToDictionary (r => Str (r ["id"]), r => r, StringComparer.Ordinal);
	var current = record;
	var seen = new HashSet<string> (StringComparer.Ordinal);
	while (current is not null) {
		if (Str (current ["type"]) == "Stage")
			return current;
		var parentId = Str (current ["parentId"]);
		if (parentId.Length == 0 || !seen.Add (parentId) || !byId.TryGetValue (parentId, out current))
			break;
	}
	var stages = records.Where (r => r is not null && Str (r ["type"]) == "Stage").Cast<JsonNode> ().ToList ();
	return stages.Count == 1 ? stages [0] : null;
}

JsonNode? JobFor (JsonNode record, JsonArray records)
{
	if (Str (record ["type"]) == "Job")
		return record;
	var byId = records
		.Where (r => r is not null && Str (r ["id"]).Length > 0)
		.Cast<JsonNode> ()
		.ToDictionary (r => Str (r ["id"]), r => r, StringComparer.Ordinal);
	var current = record;
	var seen = new HashSet<string> (StringComparer.Ordinal);
	while (current is not null) {
		if (Str (current ["type"]) == "Job")
			return current;
		var parentId = Str (current ["parentId"]);
		if (parentId.Length == 0 || !seen.Add (parentId) || !byId.TryGetValue (parentId, out current))
			break;
	}
	return null;
}

bool HasFailedTaskDescendant (JsonNode job, JsonArray records)
{
	var jobId = Str (job ["id"]);
	if (jobId.Length == 0)
		return false;
	var byId = records
		.Where (record => record is not null && Str (record ["id"]).Length > 0)
		.Cast<JsonNode> ()
		.ToDictionary (record => Str (record ["id"]), record => record, StringComparer.Ordinal);
	foreach (var task in records.Where (record => record is not null && Str (record ["type"]) == "Task" && IsFailed (record)).Cast<JsonNode> ()) {
		var parentId = Str (task ["parentId"]);
		var seen = new HashSet<string> (StringComparer.Ordinal);
		while (parentId.Length > 0 && seen.Add (parentId)) {
			if (parentId == jobId)
				return true;
			if (!byId.TryGetValue (parentId, out var parent))
				break;
			parentId = Str (parent ["parentId"]);
		}
	}
	return false;
}

StageInfo? StageForRun (JsonNode? run)
{
	if (run is null)
		return null;
	var phaseName = Str (run ["pipelineReference"]? ["phaseReference"]? ["phaseName"]);
	if (phaseName.Length == 0)
		phaseName = Str (run ["phase"]);
	if (phaseName.Length == 0)
		return null;
	// Runs from a retried job keep the same name and phase in every attempt. Use the job
	// time window to find the attempt that produced this run.
	var jobName = Str (run ["pipelineReference"]? ["jobReference"]? ["jobName"]);
	var started = DateTimeOffset.TryParse (Str (run ["startedDate"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value : (DateTimeOffset?) null;
	var missingJobTiming = jobName.Length == 0 || started is null;
	var phaseStages = new List<StageInfo> ();
	var matchingWindows = new List<StageInfo> ();
	StageInfo? fallback = null;
	foreach (var timeline in timelines) {
		var phase = timeline.Records.FirstOrDefault (r => r is not null && Str (r ["type"]) == "Phase" && Str (r ["refName"]) == phaseName);
		if (phase is null)
			continue;
		var stage = StageFor (phase, timeline.Records);
		if (stage is null)
			continue;
		var stageInfo = ToStageInfo (stage, timeline.IsCurrent);
		if (missingJobTiming) {
			phaseStages.Add (stageInfo);
			// Phase records can include jobs carried forward from an earlier attempt.
			if (started is DateTimeOffset time && RunsWithin (time, stage))
				matchingWindows.Add (stageInfo);
			continue;
		}
		var job = timeline.Records.FirstOrDefault (r => r is not null && Str (r ["type"]) == "Job" &&
			Str (r ["refName"]) == jobName && Str (r ["parentId"]) == Str (phase ["id"]));
		if (job is null || started is not DateTimeOffset jobStart || !RunsWithin (jobStart, job))
			continue;
		var jobAttempt = Math.Max (1, ToInt (job ["attempt"]));
		if (jobAttempt == stageInfo.Attempt)
			return stageInfo;
		stageInfo.Attempt = jobAttempt;
		stageInfo.IsCurrent = false;
		fallback ??= stageInfo;
	}
	if (missingJobTiming) {
		if (matchingWindows.Count == 1)
			return matchingWindows [0];
		if (phaseStages.Count == 1 && phaseStages [0].Attempt == 1)
			return phaseStages [0];
	}
	return fallback;
}

bool RunsWithin (DateTimeOffset time, JsonNode record)
{
	if (!DateTimeOffset.TryParse (Str (record ["startTime"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start))
		return false;
	if (time < start)
		return false;
	var finish = Str (record ["finishTime"]);
	return finish.Length == 0 ||
		(DateTimeOffset.TryParse (finish, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end) && time <= end);
}

string StageJobForRun (JsonNode? run)
{
	if (run is null)
		return "";
	var phaseName = Str (run ["pipelineReference"]? ["phaseReference"]? ["phaseName"]);
	if (phaseName.Length == 0)
		phaseName = Str (run ["phase"]);
	var jobName = Str (run ["pipelineReference"]? ["jobReference"]? ["jobName"]);
	foreach (var timeline in timelines) {
		var phase = timeline.Records.FirstOrDefault (r => r is not null && Str (r ["type"]) == "Phase" && Str (r ["refName"]) == phaseName);
		if (phase is null)
			continue;
		var job = timeline.Records.FirstOrDefault (r => r is not null && Str (r ["type"]) == "Job" &&
			Str (r ["refName"]) == jobName && Str (r ["parentId"]) == Str (phase ["id"]));
		return job is null ? "" : Str (job ["name"]);
	}
	return "";
}

StageInfo ToStageInfo (JsonNode stage, bool isCurrent)
	=> new StageInfo {
		Name = Str (stage ["name"]),
		RefName = Str (stage ["refName"]),
		Attempt = Math.Max (1, ToInt (stage ["attempt"])),
		State = Str (stage ["state"]),
		Result = Str (stage ["result"]),
		IsCurrent = isCurrent,
	};

StageInfo UnknownStage ()
	=> new StageInfo {
		Name = "Unknown stage",
		RefName = "",
		Attempt = UnknownAttempt,
	};

Classification ClassifyRoot (List<string> messages, List<string> timelineMessages, List<string> changedFiles, bool gradleDownloadFailed, string fullTaskLog)
{
	var text = string.Join ("\n", messages);
	var classificationText = fullTaskLog.Length == 0 ? text : $"{text}\n{fullTaskLog}";
	var lower = classificationText.ToLowerInvariant ();
	var hasGenericTransportError = Regex.IsMatch (lower, GenericTransportErrorPattern, RegexOptions.IgnoreCase);
	IEnumerable<string> classificationMessages = fullTaskLog.Length == 0 ? messages : messages.Append (fullTaskLog);
	var hasIndependentError = HasIndependentError (classificationMessages, hasGenericTransportError);

	if (hasIndependentError && (gradleDownloadFailed || hasGenericTransportError)) {
		var failureKind = gradleDownloadFailed ? "download" : "transport";
		return new Classification ("unknown", 0.45, $"A separate deterministic error appears alongside a {failureKind} failure, so an automatic retry could mask it.");
	}
	if ((gradleDownloadFailed || hasGenericTransportError) && HasUncorroboratedMavenFailure (timelineMessages, fullTaskLog))
		return new Classification ("unknown", 0.45, "A separate Maven artifact failure has no corroborating transport error, so an automatic retry could mask it.");
	var crashOrIncompleteRun = Regex.IsMatch (lower, CrashPattern);
	if (crashOrIncompleteRun && TouchesRuntime (changedFiles))
		return new Classification ("likely-pr-regression", 0.70, "The evidence identifies a crash or incomplete test run, and the PR changes runtime/native code. Inspect logcat before retrying.");
	if (Regex.IsMatch (lower, TimeoutPattern))
		return new Classification ("timeout-or-crash", 0.99, "Azure terminated the job at its configured maximum duration.");
	if (crashOrIncompleteRun)
		return new Classification ("timeout-or-crash", 0.94, "The evidence identifies a crash or incomplete test run.");
	if (lower.Contains ("atcpu") && Regex.IsMatch (lower, @"500|internal server error|rate limit"))
		return new Classification ("transient-infrastructure", 0.99, "Azure Artifacts rejected the request because of service-side ATCPU/rate limiting.");
	if (lower.Contains ("stopped hearing from agent") || lower.Contains ("remote provider") && lower.Contains ("cancel"))
		return new Classification ("transient-infrastructure", 0.99, "Azure lost the hosted agent or its provider deprovisioned the machine.");
	if (Regex.IsMatch (lower, @"no space left|enospc|free disk space.+lower than"))
		return new Classification ("transient-infrastructure", 0.96, "The hosted agent exhausted local disk space.");
	if (Regex.IsMatch (lower, @"device offline|adb.+broken pipe|can't find service: package|cannot connect to daemon"))
		return new Classification ("transient-infrastructure", 0.90, "The emulator/ADB transport failed without product assertion evidence.");
	if (gradleDownloadFailed)
		return gradleDownloadFailure;
	if (hasGenericTransportError)
		return new Classification ("transient-infrastructure", 0.90, "A task command could not reach an external service or network endpoint.");
	if (lower.Contains ("nu1301") && Regex.IsMatch (lower, @"service index|timed out|timeout|429|5\d\d"))
		return new Classification ("transient-infrastructure", 0.88, "NuGet failed while reaching the package service rather than resolving deterministic package inputs.");

	var changedPath = ExtractChangedPath (classificationText, changedFiles);
	if (changedPath.Length > 0 && Regex.IsMatch (lower, @"error (cs|xa|apt)\d+|failed\s*:|assert\.|expected:"))
		return new Classification ("likely-pr-regression", 0.86, $"The deterministic error names changed file/component {changedPath}.");

	return new Classification ("unknown", 0.45, "The available task/job message is generic or lacks corroborating root-cause evidence.");
}

bool HasIndependentError (IEnumerable<string> messages, bool hasGenericTransportError)
{
	foreach (var line in messages.SelectMany (message => message.Split ('\n'))) {
		if (Regex.IsMatch (line, CodedIndependentErrorPattern, RegexOptions.IgnoreCase)) {
			if (Regex.IsMatch (line, GradleExecFailurePattern, RegexOptions.IgnoreCase) ||
					(hasGenericTransportError && Regex.IsMatch (line, TransportExecFailurePattern, RegexOptions.IgnoreCase)))
				continue;
			return true;
		}
		if (Regex.IsMatch (line, @"assert\.|expected:", RegexOptions.IgnoreCase))
			return true;
		if (Regex.IsMatch (line, @"\berror\s*:", RegexOptions.IgnoreCase) &&
				!Regex.IsMatch (line, GenericTransportErrorPattern, RegexOptions.IgnoreCase))
			return true;
	}
	return false;
}

bool HasUncorroboratedMavenFailure (List<string> timelineMessages, string fullTaskLog)
{
	if (fullTaskLog.Length == 0)
		return HasUncorroboratedMavenFailureInText (string.Join ("\n", timelineMessages));
	var taskLogHeaders = MavenFailureHeaders (fullTaskLog);
	return HasUncorroboratedMavenFailureInText (fullTaskLog) ||
		HasUncorroboratedMavenFailureInText (string.Join ("\n", timelineMessages), taskLogHeaders);
}

bool HasUncorroboratedMavenFailureInText (string text, ISet<string>? corroboratedHeaders = null)
{
	bool blockOpen = false;
	bool blockHasTransport = false;
	bool blockHasNonTransientStatus = false;
	int requestLines = 0;
	string blockHeader = "";
	bool IsUncorroboratedBlock ()
		=> blockOpen && (!blockHasTransport || blockHasNonTransientStatus) &&
			!(requestLines == 0 && corroboratedHeaders?.Contains (blockHeader) == true);

	foreach (var rawLine in text.Split ('\n')) {
		var line = Regex.Replace (rawLine, @"^\d{4}-\d{2}-\d{2}T\S+ ", "").TrimEnd ();
		var content = line.TrimStart ();
		if (Regex.IsMatch (content, MavenDownloadError, RegexOptions.IgnoreCase)) {
			if (IsUncorroboratedBlock ())
				return true;
			blockOpen = true;
			blockHasTransport = false;
			blockHasNonTransientStatus = false;
			requestLines = 0;
			blockHeader = MavenFailureHeader (content);
			continue;
		}
		if (!blockOpen)
			continue;
		if (content.StartsWith ("- ", StringComparison.Ordinal)) {
			if (requestLines >= MaxDownloadErrorLines)
				return true;
			requestLines++;
			if (Regex.IsMatch (content, DownloadTransportError, RegexOptions.IgnoreCase))
				blockHasTransport = true;
			if (Regex.IsMatch (content, @"(?:http(?: error)?|status code(?: does not indicate success)?|response code)[: ]+(?:401|403|404)\b", RegexOptions.IgnoreCase))
				blockHasNonTransientStatus = true;
			continue;
		}
		if (IsUncorroboratedBlock ())
			return true;
		blockOpen = false;
	}
	return IsUncorroboratedBlock ();
}

HashSet<string> MavenFailureHeaders (string text)
	=> Lines (text)
		.Select (rawLine => Regex.Replace (rawLine, @"^\d{4}-\d{2}-\d{2}T\S+ ", "").Trim ())
		.Where (line => Regex.IsMatch (line, MavenDownloadError, RegexOptions.IgnoreCase))
		.Select (MavenFailureHeader)
		.ToHashSet (StringComparer.OrdinalIgnoreCase);

string MavenFailureHeader (string line)
{
	var match = Regex.Match (line, MavenDownloadError, RegexOptions.IgnoreCase);
	return match.Success ? line [match.Index..].Trim () : "";
}

(string request, string transport)? FindGradleDownloadFailure (string text)
{
	string? request = null;
	int requestIndent = 0;
	int requestLines = 0;
	bool mavenBlock = false;
	bool wrapperDownload = false;
	foreach (var rawLine in text.Split ('\n')) {
		var line = Regex.Replace (rawLine, @"^\d{4}-\d{2}-\d{2}T\S+ ", "").TrimEnd ();
		var content = line.TrimStart ();
		var indent = line.Length - content.Length;

		if (mavenBlock) {
			if (request is string mavenRequest &&
					content.StartsWith ("- ", StringComparison.Ordinal) &&
					requestLines < MaxDownloadErrorLines) {
				requestLines++;
				if (Regex.IsMatch (content, DownloadTransportError, RegexOptions.IgnoreCase))
					return (mavenRequest, content);
				continue;
			}
			request = null;
			mavenBlock = false;
			requestLines = 0;
		}

		if (wrapperDownload && request is string wrapperRequest) {
			if (requestLines < MaxDownloadErrorLines &&
					Regex.IsMatch (content, ExceptionChainLine, RegexOptions.IgnoreCase)) {
				requestLines++;
				if (Regex.IsMatch (content, DownloadTransportError, RegexOptions.IgnoreCase))
					return (wrapperRequest, content);
				continue;
			}
			request = null;
			wrapperDownload = false;
			requestLines = 0;
		} else if (request is string gradleRequest) {
			if (indent > requestIndent &&
					requestLines < MaxDownloadErrorLines &&
					content.StartsWith ('>')) {
				requestLines++;
				if (Regex.IsMatch (content, DownloadTransportError, RegexOptions.IgnoreCase))
					return (gradleRequest, content);
				continue;
			}
			request = null;
			requestLines = 0;
		}

		if (Regex.IsMatch (content, MavenDownloadError, RegexOptions.IgnoreCase)) {
			request = content;
			requestIndent = indent;
			requestLines = 0;
			mavenBlock = true;
			continue;
		}

		var url = Regex.Match (content, DownloadUrl, RegexOptions.IgnoreCase);
		if (url.Success && Regex.IsMatch (content [..url.Index], @"\b(?:could not (?:get(?: resource)?|head|download)|downloading(?: from)?)\b", RegexOptions.IgnoreCase)) {
			if (Regex.IsMatch (content [(url.Index + url.Length)..], DownloadTransportError, RegexOptions.IgnoreCase))
				return (content, content);
			if (Regex.IsMatch (content [..url.Index], @"^\s*>\s*could not\b", RegexOptions.IgnoreCase)) {
				request = content;
				requestIndent = indent;
			} else if (Regex.IsMatch (content, GradleWrapperDownload, RegexOptions.IgnoreCase)) {
				request = content;
				wrapperDownload = true;
			}
		}
	}
	return null;
}

string TestErrorSignature (JsonNode result)
{
	var error = Str (result ["errorMessage"]);
	var signature = NormalizeVolatile (FirstLine (error));
	return FindGradleDownloadFailure (error + "\n" + Str (result ["stackTrace"])) is { } failure
		? $"{signature} [Gradle download transport failure: {NormalizeVolatile (failure.transport)}]"
		: signature;
}

List<string> DownloadEvidence ((string request, string transport) failure)
	=> failure.request == failure.transport
		? [Trunc (failure.request, MaxEvidenceLength)]
		: [Trunc (failure.request, MaxEvidenceLength), Trunc (failure.transport, MaxEvidenceLength)];

Classification ClassifyTest (int failedConfigs, int passedConfigs, bool retryPassed, bool failedAfterRetry, bool changedFileOverlap, bool diffAvailable, bool gradleDownloadFailed)
{
	if (failedAfterRetry && changedFileOverlap)
		return new Classification ("likely-pr-regression", 0.88, "The test failed again after a retry and overlaps the PR diff.");
	if (failedAfterRetry)
		return new Classification ("unknown", 0.55, "The test failed again after a retry; retrying again is not yet justified.");
	if (retryPassed)
		return new Classification ("known-flaky-test", 0.95, "The exact test failed and then passed on retry without a code change.");
	if (gradleDownloadFailed)
		return gradleDownloadFailure;
	if (failedConfigs >= 2 && passedConfigs == 0 && changedFileOverlap)
		return new Classification ("likely-pr-regression", 0.90, "The test fails across multiple configurations and the PR changes the implicated component.");
	if (!diffAvailable)
		return new Classification ("unknown", 0.45, "The PR diff was unavailable, so absence of overlap cannot be used as flake evidence.");
	if (failedConfigs >= 1 && passedConfigs >= 1)
		return new Classification ("unknown", 0.55,
			"Sibling configurations pass, but a configuration-specific regression is still possible; require an exact tracker or retry/history evidence.");
	return new Classification ("unknown", 0.45, "An isolated failure or test-file overlap does not establish a regression.");
}

RetryPlan BuildRetryPlan (List<Failure> allFailures)
{
	var currentStages = timelines [0].Records
		.Where (r => r is not null && Str (r ["type"]) == "Stage")
		.Cast<JsonNode> ()
		.Select (r => ToStageInfo (r, true))
		.Where (s => s.RefName.Length > 0)
		.ToDictionary (s => s.RefName, s => s, StringComparer.Ordinal);
	var plan = new RetryPlan {
		RequestBody = """{"state":"retry","forceRetryAllJobs":false}""",
	};
	var unattributed = allFailures.Where (failure => failure.Stage.RefName.Length == 0).ToList ();
	if (unattributed.Count > 0) {
		plan.ExcludedStages.Add (new ExcludedStage {
			RefName = "<unresolved>",
			Reason = $"{unattributed.Count} failure(s) could not be associated with a stage; retry planning fails closed.",
		});
		return plan;
	}

	foreach (var group in allFailures.Where (f => f.Stage.RefName.Length > 0).GroupBy (f => f.Stage.RefName, StringComparer.Ordinal)) {
		var stageRef = group.Key;
		if (!currentStages.TryGetValue (stageRef, out var current)) {
			plan.ExcludedStages.Add (new ExcludedStage {
				RefName = stageRef,
				Reason = "The stage is not present in the current timeline.",
			});
			continue;
		}
		if (current.Attempt > 1) {
			plan.ExcludedStages.Add (new ExcludedStage {
				RefName = stageRef,
				Reason = $"The stage already advanced to attempt {current.Attempt} ({current.State}/{current.Result}); do not recommend another automatic retry.",
			});
			continue;
		}
		if (current.State != "completed" || (current.Result != "failed" && current.Result != "canceled")) {
			plan.ExcludedStages.Add (new ExcludedStage {
				RefName = stageRef,
				Reason = $"The stage is not currently completed and failed ({current.State}/{current.Result}).",
			});
			continue;
		}
		var unsafeFailure = group.FirstOrDefault (f => !f.Retry.Safe || !IsRetryable (f.Classification, f.Confidence));
		if (unsafeFailure is not null) {
			plan.ExcludedStages.Add (new ExcludedStage {
				RefName = stageRef,
				Reason = $"Contains {unsafeFailure.Classification} failure {unsafeFailure.Fingerprint}.",
			});
			continue;
		}
		plan.StageRefNames.Add (stageRef);
		plan.Commands.Add ($"az rest --method patch --resource {RES} --url \"{ORG}/{PROJECT}/_apis/build/builds/{buildId}/stages/{stageRef}?api-version=7.1\" --headers Content-Type=application/json --body '{plan.RequestBody}'");
	}

	plan.StageRefNames.Sort (StringComparer.Ordinal);
	plan.Commands.Sort (StringComparer.Ordinal);
	plan.ExcludedStages = plan.ExcludedStages.OrderBy (s => s.RefName, StringComparer.Ordinal).ToList ();
	return plan;
}

Failure MergeFailures (List<Failure> group)
{
	// Report the most recent attempt as the primary stage; Attempts keeps the history.
	group = group.OrderByDescending (f => f.Stage.IsCurrent).ThenByDescending (f => f.Stage.Attempt).ToList ();
	var first = group [0];
	first.Evidence = group.SelectMany (f => f.Evidence).Distinct (StringComparer.Ordinal).Take (10).ToList ();
	first.IssueSearchTerms = group.SelectMany (f => f.IssueSearchTerms).Where (s => s.Length > 0).Distinct (StringComparer.Ordinal).Take (8).ToList ();
	first.Confidence = group.Max (f => f.Confidence);
	first.Gating = group.Any (f => f.Gating);
	first.Attempts = group.Select (f => f.Stage.Attempt).Distinct ().OrderBy (attempt => attempt).ToList ();
	first.Retry.Recommended = group.All (f => f.Retry.Recommended);
	first.Retry.Safe = group.All (f => f.Retry.Safe);
	if (first.Job.Length == 0)
		first.Job = group.Select (f => f.Job).FirstOrDefault (s => s.Length > 0) ?? "";
	if (first.Task.Length == 0)
		first.Task = group.Select (f => f.Task).FirstOrDefault (s => s.Length > 0) ?? "";
	return first;
}

void PrintMarkdown (AnalysisReport result)
{
	Console.WriteLine ($"# Failure analysis - build {result.BuildId}");
	if (!string.IsNullOrEmpty (result.Pr))
		Console.WriteLine ($"PR #{result.Pr}");
	Console.WriteLine ();
	if (result.Errors.Count > 0) {
		Console.WriteLine ("## Analysis errors");
		Console.WriteLine ();
		foreach (var error in result.Errors)
			Console.WriteLine ($"- {error}");
		Console.WriteLine ();
	}
	if (result.Failures.Count == 0) {
		Console.WriteLine (result.Errors.Count > 0
			? "_Failure analysis is incomplete because required data could not be loaded._"
			: "_No failed task, job, test, timeout, or incomplete-run evidence was found._");
		return;
	}

	Console.WriteLine ("## Classification");
	Console.WriteLine ();
	Console.WriteLine ("| Stage / attempt | Failure | Classification | Confidence | Stage retry |");
	Console.WriteLine ("|---|---|---|---:|---|");
	foreach (var failure in result.Failures) {
		var label = failure.Test is null ? (failure.Task.Length > 0 ? failure.Task : failure.Job) : failure.Test.Name;
		var current = failure.Stage.Attempt == UnknownAttempt ? "unattributed" : failure.Stage.IsCurrent ? "current" : "previous";
		var attempts = failure.Attempts.Count > 0 ? string.Join (",", failure.Attempts.Select (FormatAttempt)) : FormatAttempt (failure.Stage.Attempt);
		var retry = result.RetryPlan.StageRefNames.Contains (failure.Stage.RefName, StringComparer.Ordinal) ? "targeted" : "not selected";
		Console.WriteLine ($"| {Md (failure.Stage.Name)} / {attempts} ({current}) | `{Md (label)}` | `{failure.Classification}` | {Confidence (failure.Confidence)} | {retry} |");
	}
	Console.WriteLine ();

	PrintCategory ("Gating code failures", result.Failures.Where (f => f.Classification == "likely-pr-regression"));
	PrintCategory ("Retryable flakes / infrastructure", result.Failures.Where (f => f.Classification == "known-flaky-test" || f.Classification == "transient-infrastructure" || f.Classification == "timeout-or-crash"));
	PrintCategory ("Unknown failures", result.Failures.Where (f => f.Classification == "unknown"));

	Console.WriteLine ("## Targeted retry plan");
	Console.WriteLine ();
	if (result.RetryPlan.StageRefNames.Count > 0) {
		Console.WriteLine ($"Eligible failed stages: {string.Join (", ", result.RetryPlan.StageRefNames.Select (s => $"`{s}`"))}");
		Console.WriteLine ();
		Console.WriteLine ("Run only after explicit user confirmation:");
		Console.WriteLine ();
		Console.WriteLine ("```bash");
		foreach (var command in result.RetryPlan.Commands)
			Console.WriteLine (command);
		Console.WriteLine ("```");
	} else {
		Console.WriteLine ("No stage is currently safe and eligible for an automatic targeted-retry recommendation.");
	}
	if (result.RetryPlan.ExcludedStages.Count > 0) {
		Console.WriteLine ();
		Console.WriteLine ("Excluded:");
		foreach (var excluded in result.RetryPlan.ExcludedStages)
			Console.WriteLine ($"- `{excluded.RefName}` - {excluded.Reason}");
	}
	Console.WriteLine ();
}

void PrintCategory (string title, IEnumerable<Failure> values)
{
	var list = values.ToList ();
	if (list.Count == 0)
		return;
	Console.WriteLine ($"## {title}");
	Console.WriteLine ();
	foreach (var failure in list) {
		var label = failure.Test is null ? (failure.Task.Length > 0 ? failure.Task : failure.Job) : failure.Test.Name;
		Console.WriteLine ($"### {failure.Stage.Name} - `{label}`");
		Console.WriteLine ();
		Console.WriteLine ($"**{failure.Classification}** ({Confidence (failure.Confidence)}) - {failure.Retry.Reason}");
		foreach (var evidence in failure.Evidence)
			Console.WriteLine ($"- {evidence}");
		if (failure.Test is not null && failure.Test.Configurations.Count > 0) {
			foreach (var config in failure.Test.Configurations)
				Console.WriteLine ($"- `{config.Name}`: {FormatOutcomes (config)}");
		}
		if (failure.IssueSearchTerms.Count > 0)
			Console.WriteLine ($"- issue search: {string.Join (", ", failure.IssueSearchTerms.Select (t => $"`{t}`"))}");
		if (failure.Test is not null && (failure.Test.Error.Length > 0 || failure.Test.Stack.Length > 0)) {
			Console.WriteLine ();
			Console.WriteLine ("```text");
			if (failure.Test.Error.Length > 0)
				Console.WriteLine (failure.Test.Error.Replace ("```", "'''"));
			if (failure.Test.Stack.Length > 0)
				Console.WriteLine (failure.Test.Stack.Replace ("```", "'''"));
			Console.WriteLine ("```");
		}
		Console.WriteLine ();
	}
}

string FormatOutcomes (TestConfiguration config)
{
	if (config.Attempts.All (attempt => attempt == 1))
		return string.Join (" -> ", config.Outcomes);
	return string.Join (" -> ", config.Outcomes.Select ((outcome, i) => $"{outcome} (attempt {FormatAttempt (config.Attempts [i])})"));
}

string FormatAttempt (int attempt)
	=> attempt == UnknownAttempt ? "unknown" : attempt.ToString (CultureInfo.InvariantCulture);

List<string> SignificantLogLines (string log)
{
	if (log.Length == 0)
		return [];
	return Lines (log)
		.Where (IsSignificantLogLine)
		.Select (line => Trunc (line.Trim (), 500))
		.Where (line => line.Length > 0)
		.Distinct (StringComparer.Ordinal)
		.Take (20)
		.ToList ();
}

bool HasAdditionalTaskLogFailure (string log)
	=> Lines (log).Any (line => IsSignificantLogLine (line) && !IsGenericRunnerMessage (line));

bool IsSignificantLogLine (string line)
	=> significantLogPattern.IsMatch (line) &&
		!Regex.IsMatch (line, @"^\s*\d+\s+Error\(s\)\s*$", RegexOptions.IgnoreCase) &&
		(!Regex.IsMatch (line, DownloadTransportError, RegexOptions.IgnoreCase) ||
			Regex.IsMatch (line, IndependentErrorPattern, RegexOptions.IgnoreCase) ||
			Regex.IsMatch (line, KnownInfrastructureErrorPattern, RegexOptions.IgnoreCase) ||
			Regex.IsMatch (line, GenericTransportErrorPattern, RegexOptions.IgnoreCase));

List<string> IssueMessages (JsonNode record)
{
	var issues = record ["issues"] as JsonArray ?? new JsonArray ();
	return issues
		.Where (issue => issue is not null)
		.Select (issue => Str (issue? ["message"]).Trim ())
		.Where (message => message.Length > 0)
		.ToList ();
}

List<string> DistinctMeaningful (List<string> messages)
{
	var result = new List<string> ();
	var seen = new HashSet<string> (StringComparer.Ordinal);
	foreach (var message in messages) {
		var normalized = NormalizeVolatile (message);
		if (normalized.Length == 0 || !seen.Add (normalized))
			continue;
		result.Add (Trunc (message.Replace ("\r", "").Trim (), 1200));
	}
	return result;
}

bool NeedsTaskLog (List<string> messages)
{
	if (messages.Count == 0)
		return true;
	if (messages.Any (message =>
			Regex.IsMatch (message, GradleExecFailurePattern, RegexOptions.IgnoreCase) ||
			Regex.IsMatch (message, TransportExecFailurePattern, RegexOptions.IgnoreCase)))
		return true;
	var text = string.Join ("\n", messages).ToLowerInvariant ();
	if (Regex.IsMatch (text, @"atcpu|stopped hearing from agent|maximum time of|no space left|enospc|device offline|no route to host|status code.+(429|5\d\d)|error (cs|xa|apt|nu|xagcpu)\d+"))
		return false;
	return messages.All (message => Regex.IsMatch (message, @"(?i)^(powershell|bash|process|command).*(exited|failed)|^the operation was canceled|^test run failed with exit code -?\d+\.?$"));
}

List<string> CompactEvidence (List<string> messages, Classification classification)
{
	var text = string.Join ("\n", messages);
	if (text.Contains ("ATCPU", StringComparison.OrdinalIgnoreCase)) {
		var root = messages.FirstOrDefault (message => message.Contains ("ATCPU", StringComparison.OrdinalIgnoreCase)) ?? FirstRootLine (messages);
		return ["Azure Artifacts returned HTTP 500 because the request exceeded the ATCPU resource limit.", Trunc (FirstLine (root), 500)];
	}
	if (text.Contains ("stopped hearing from agent", StringComparison.OrdinalIgnoreCase))
		return [Trunc (messages.First (message => message.Contains ("stopped hearing from agent", StringComparison.OrdinalIgnoreCase)), 500)];
	if (classification.Category == "timeout-or-crash" || classification.Category == "likely-pr-regression") {
		var crash = messages.FirstOrDefault (message => Regex.IsMatch (message, CrashPattern, RegexOptions.IgnoreCase));
		if (crash is not null)
			return [Trunc (FirstLine (crash), 500)];
	}
	if (classification.Category == "timeout-or-crash")
		return [Trunc (FirstRootLine (messages), 500)];
	return messages.Select (message => Trunc (FirstLine (message), 500)).Distinct (StringComparer.Ordinal).Take (4).ToList ();
}

string RootFingerprint (List<string> messages, string task, string job)
{
	var text = string.Join ("\n", messages).ToLowerInvariant ();
	var suffix = Slug (task.Length > 0 ? task : job);
	if (text.Contains ("atcpu"))
		return $"azure-artifacts|atcpu|http-500|{suffix}";
	if (text.Contains ("stopped hearing from agent"))
		return $"hosted-agent|disconnect|{suffix}";
	if (Regex.IsMatch (text, @"ran longer than the maximum time of \d+ minutes")) {
		var match = Regex.Match (text, @"maximum time of (?<minutes>\d+) minutes");
		return $"azure-job-timeout|{(match.Success ? match.Groups ["minutes"].Value : "unknown")}m|{suffix}";
	}
	if (text.Contains ("device offline"))
		return $"adb|device-offline|{suffix}";
	if (Regex.IsMatch (text, @"no space left|enospc"))
		return $"hosted-agent|disk-full|{suffix}";
	return $"root|{Slug (FirstRootLine (messages))}|{suffix}";
}

string TestFingerprint (string name, string storage, string error)
	=> $"test|{name}|{storage}|{NormalizeVolatile (FirstLine (error))}";

List<string> SearchTerms (List<string> messages, string task, string job)
{
	var text = string.Join ("\n", messages);
	var terms = new List<string> ();
	if (text.Contains ("ATCPU", StringComparison.OrdinalIgnoreCase))
		terms.Add ("ATCPU");
	if (text.Contains ("stopped hearing from agent", StringComparison.OrdinalIgnoreCase))
		terms.Add ("stopped hearing from agent");
	if (text.Contains ("device offline", StringComparison.OrdinalIgnoreCase))
		terms.Add ("device offline");
	var errorCode = Regex.Match (text, @"\b(?:NU|XA|APT|CS|XAGCPU)\d+\b", RegexOptions.IgnoreCase);
	if (errorCode.Success)
		terms.Add (errorCode.Value.ToUpperInvariant ());
	if (task.Length > 0)
		terms.Add (task);
	else if (job.Length > 0)
		terms.Add (job);
	return terms.Distinct (StringComparer.OrdinalIgnoreCase).ToList ();
}

List<string> FindXref (string testName, List<string> files)
{
	var parts = UnparameterizedTestName (testName).Split ('.');
	var className = parts.Length >= 2 ? parts [^2] : "";
	var method = parts.Length >= 1 ? parts [^1] : "";
	var result = new SortedSet<string> (StringComparer.Ordinal);
	foreach (var file in files) {
		var leaf = Path.GetFileNameWithoutExtension (file);
		if (leaf == className || leaf == method || className.Length > 0 && file.Contains (className, StringComparison.Ordinal))
			result.Add (file);
	}
	return result.ToList ();
}

bool TouchesRuntime (List<string> files)
	=> files.Any (file =>
		file.StartsWith ("src/native/", StringComparison.Ordinal) ||
		file.StartsWith ("src/Mono.Android/", StringComparison.Ordinal) ||
		file.StartsWith ("src/Java.Interop", StringComparison.Ordinal) ||
		file.StartsWith ("src/Xamarin.Android.Tools.AnnotationSupport/", StringComparison.Ordinal) ||
		file.StartsWith ("src/Xamarin.Android.Tools.ApiXmlAdjuster/", StringComparison.Ordinal) ||
		file.StartsWith ("src/Xamarin.Android.Tools.Bytecode/", StringComparison.Ordinal) ||
		file.StartsWith ("src/Xamarin.SourceWriter/", StringComparison.Ordinal) ||
		file.StartsWith ("src/utils/", StringComparison.Ordinal) ||
		file.StartsWith ("src/monodroid/", StringComparison.Ordinal));

string ExtractChangedPath (string message, List<string> files)
{
	foreach (var line in Lines (message)) {
		if (!Regex.IsMatch (line, @"(?i)error (cs|xa|apt)\d+|failed\s*:|assert\.|expected:"))
			continue;
		var normalizedLine = line.Replace ('\\', '/');
		foreach (var file in files) {
			var leaf = Path.GetFileName (file);
			if (normalizedLine.Contains (file, StringComparison.OrdinalIgnoreCase) ||
					(leaf.Length >= 8 && normalizedLine.Contains (leaf, StringComparison.OrdinalIgnoreCase)))
				return file;
		}
	}
	return "";
}

bool IsRetryable (string category, double confidence)
	=> confidence >= 0.60 && (category == "known-flaky-test" || category == "transient-infrastructure" || category == "timeout-or-crash");

bool FailedBeforePassed (List<string> outcomes)
{
	var failed = outcomes.FindIndex (outcome => outcome == "Failed");
	if (failed < 0)
		return false;
	return outcomes.FindIndex (failed + 1, outcome => outcome == "Passed") >= 0;
}

bool PassedAndFailedAcrossAttempts (TestConfiguration config)
{
	var passedAttempts = config.Outcomes
		.Select ((outcome, i) => (outcome, attempt: config.Attempts [i]))
		.Where (value => value.outcome == "Passed" && value.attempt != UnknownAttempt)
		.Select (value => value.attempt)
		.ToHashSet ();
	return config.Outcomes
		.Select ((outcome, i) => (outcome, attempt: config.Attempts [i]))
		.Any (value => value.outcome == "Failed" && value.attempt != UnknownAttempt && passedAttempts.Any (attempt => attempt != value.attempt));
}

bool IsFailed (JsonNode record)
{
	var result = Str (record ["result"]);
	return result == "failed" || result == "canceled";
}

bool IsGatingStage (JsonNode stage)
	=> Str (stage ["result"]) == "failed" || Str (stage ["result"]) == "canceled";

string ConfigName (string runName, string family)
{
	var result = runName;
	if (family.Length > 0 && result.StartsWith (family, StringComparison.Ordinal))
		result = result [family.Length..];
	result = result.TrimStart (' ', '-');
	return result.Length > 0 ? result : runName;
}

string BaseOf (string name)
{
	var result = Regex.Replace (name, @" \(Auto-Retry\)$", "");
	result = Regex.Replace (result, @" - (macOS|Windows|Linux)(-\d+)?$", "");
	result = Regex.Replace (result, @"-[A-Za-z0-9]+$", "");
	return result;
}

string FirstRootLine (List<string> messages)
{
	foreach (var message in messages)
		foreach (var line in Lines (message))
			if (!Regex.IsMatch (line, @"(?i)^(##\[error\]\s*)?((powershell|bash|process).*(exited|failed)|test run failed with exit code -?\d+\.?$)"))
				return line;
	return messages.Count > 0 ? FirstLine (messages [0]) : "unknown";
}

string FirstErrorToken (string error)
{
	if (error.Length == 0)
		return "";
	var code = Regex.Match (error, @"\b(?:NU|XA|APT|CS|XAGCPU)\d+\b", RegexOptions.IgnoreCase);
	if (code.Success)
		return code.Value.ToUpperInvariant ();
	var status = Regex.Match (error, @"\b(?:HTTP\s*)?(?:429|5\d\d)\b", RegexOptions.IgnoreCase);
	if (status.Success)
		return status.Value.ToUpperInvariant ();
	return Trunc (FirstLine (NormalizeVolatile (error)), 120);
}

string ShortTestName (string testName)
{
	var parts = UnparameterizedTestName (testName).Split ('.');
	return parts.Length >= 2 ? $"{parts [^2]}.{parts [^1]}" : testName;
}

string UnparameterizedTestName (string testName)
{
	var parameterStart = testName.IndexOf ('(');
	return parameterStart < 0 ? testName : testName [..parameterStart].TrimEnd ();
}

string NormalizeVolatile (string value)
{
	var result = value.ToLowerInvariant ();
	result = Regex.Replace (result, @"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", "<guid>");
	result = Regex.Replace (result, @"\bbuild(?:id)?[ =:#/]*\d+\b", "build <id>");
	result = Regex.Replace (result, @"azure pipelines \d+", "azure pipelines <agent>");
	result = Regex.Replace (result, @"\b\d{4}-\d{2}-\d{2}[t ][0-9:.+-]+z?\b", "<timestamp>");
	result = Regex.Replace (result, @"(?i)(?:[a-z]:\\|/)(?:[^\\/\r\n]+[\\/])+(?<file>[^\\/\r\n]+\.(?:cs|csproj|targets|props|proj|slnx|dll|java|cpp|cc|h|xml))", "<path>/${file}");
	result = Regex.Replace (result, @"\(\d+,\d+\)", "(<line>)");
	result = Regex.Replace (result, @"\s+", " ");
	return result.Trim ();
}

string Slug (string value)
{
	var normalized = NormalizeVolatile (value);
	var result = Regex.Replace (normalized, @"[^a-z0-9]+", "-").Trim ('-');
	return Trunc (result.Length > 0 ? result : "unknown", 100);
}

string Md (string value)
	=> value.Replace ("|", "\\|").Replace ("\r", " ").Replace ("\n", " ");

string Confidence (double value)
	=> value.ToString ("0.00", CultureInfo.InvariantCulture);

string FirstLine (string value)
	=> Lines (value).FirstOrDefault () ?? "";

string [] Lines (string value)
{
	var text = value.Replace ("\r\n", "\n").Trim ();
	return text.Length == 0 ? [] : text.Split ('\n');
}

JsonNode? AzJson (string url)
{
	var (code, stdout, stderr) = AzGet (url);
	if (code != 0) {
		Console.Error.WriteLine ($"az error {url}\n{Trunc (stderr, 500)}");
		fetchErrors.Add ($"Azure request failed: {url}");
		return null;
	}
	try {
		return JsonNode.Parse (stdout);
	} catch (JsonException e) {
		Console.Error.WriteLine ($"invalid Azure JSON from {url}: {e.Message}");
		fetchErrors.Add ($"Azure response was not valid JSON: {url}");
		return null;
	}
}

JsonArray AzPagedArray (string baseUrl)
{
	const int pageSize = 1000;
	var result = new JsonArray ();
	for (int skip = 0; skip < 100_000; skip += pageSize) {
		var separator = baseUrl.Contains ('?') ? "&" : "?";
		var page = GetArray (AzJson ($"{baseUrl}{separator}$top={pageSize}&$skip={skip}"), "value");
		foreach (var item in page)
			if (item is not null)
				result.Add (item.DeepClone ());
		if (page.Count < pageSize)
			return result;
	}
	fetchErrors.Add ($"Azure result pagination exceeded 100,000 rows: {baseUrl}");
	return result;
}

(bool available, string text) AzText (string url)
{
	var (code, text, stderr) = AzGet (url);
	if (code != 0) {
		Console.Error.WriteLine ($"az log error {url}\n{Trunc (stderr, 300)}");
		fetchErrors.Add ($"Azure task log could not be loaded: {url}");
		return (false, "");
	}
	if (text.Length >= 2 && text [0] == '"' && text [^1] == '"') {
		try {
			return (true, JsonNode.Parse (text)?.GetValue<string> () ?? "");
		} catch (JsonException) {
			return (true, text);
		}
	}
	return (true, text);
}

(int code, string stdout, string stderr) AzGet (string url)
{
	string path;
	try {
		path = Path.GetTempFileName ();
	} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
		var error = $"Could not create temporary Azure response file: {e.Message}";
		fetchErrors.Add (error);
		return (-1, "", error);
	}

	try {
		(int code, string stdout, string stderr) Get ()
		{
			var result = Run (AzCli, "rest", "--method", "get", "--resource", RES, "--url", url, "--output-file", path);
			if (result.code == 0) {
				try {
					return (0, File.ReadAllText (path, Encoding.UTF8), result.stderr);
				} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
					var error = $"Could not read Azure response file: {e.Message}";
					fetchErrors.Add (error);
					return (-1, "", error);
				}
			}
			return result;
		}

		var result = Get ();
		foreach (var delay in new [] { 250, 500 }) {
			if (!FailedOnCacheLock (result))
				return result;
			Thread.Sleep (delay);
			result = Get ();
		}
		if (FailedOnCacheLock (result) && !fetchErrors.Contains (AzureCacheError)) {
			Console.Error.WriteLine (AzureCacheError);
			fetchErrors.Add (AzureCacheError);
		}
		return result;
	} finally {
		try {
			File.Delete (path);
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
			var error = $"Could not delete temporary Azure response file '{path}': {e.Message}";
			Console.Error.WriteLine (error);
			fetchErrors.Add (error);
		}
	}

	static bool FailedOnCacheLock ((int code, string stdout, string stderr) result)
		=> result.code != 0 && Regex.IsMatch (result.stderr, AzureCacheLockPattern, RegexOptions.IgnoreCase);
}

static (int code, string stdout, string stderr) Run (string file, params string [] cliArgs)
{
	var psi = new ProcessStartInfo (file) {
		RedirectStandardOutput = true,
		RedirectStandardError = true,
		UseShellExecute = false,
		InheritedHandles = [],
	};
	if (OperatingSystem.IsWindows () || OperatingSystem.IsLinux ())
		psi.KillOnParentExit = true;
	if (file.EndsWith (".cmd")) {
		// Quote the args so cmd.exe does not treat & in URLs as an operator.
		psi.FileName = "cmd.exe";
		psi.Arguments = $"/d /c {file} " + string.Join (" ", cliArgs.Select (arg => $"\"{arg}\""));
	} else {
		foreach (var arg in cliArgs)
			psi.ArgumentList.Add (arg);
	}
	try {
		var result = Process.RunAndCaptureText (psi, TimeSpan.FromMinutes (5));
		return (result.ExitStatus.ExitCode, result.StandardOutput, result.StandardError);
	} catch (TimeoutException) {
		return (-1, "", $"{file} timed out after 5 minutes.");
	}
}

static JsonArray GetArray (JsonNode? root, string key)
	=> root? [key] as JsonArray ?? new JsonArray ();

static string Str (JsonNode? node)
	=> node is null || node.GetValueKind () != JsonValueKind.String ? "" : node.GetValue<string> ();

static string? StrN (JsonNode? node)
	=> node is null || node.GetValueKind () != JsonValueKind.String ? null : node.GetValue<string> ();

static string? IntString (JsonNode? node)
	=> node is null || node.GetValueKind () != JsonValueKind.Number ? null : node.ToJsonString ();

static int ToInt (JsonNode? node)
	=> node is null || node.GetValueKind () != JsonValueKind.Number ? 0 : node.GetValue<int> ();

static string Trunc (string value, int length)
	=> value.Length <= length ? value : value [..length];

sealed class TimelineData
{
	public string Id { get; set; } = "";
	public bool IsCurrent { get; set; }
	public JsonArray Records { get; set; } = new JsonArray ();
}

sealed class AnalysisReport
{
	public int SchemaVersion { get; set; }
	public string BuildId { get; set; } = "";
	public string? Pr { get; set; }
	public BuildSummary Build { get; set; } = new BuildSummary ();
	public List<Failure> Failures { get; set; } = [];
	public RetryPlan RetryPlan { get; set; } = new RetryPlan ();
	public List<string> Errors { get; set; } = [];
}

sealed class BuildSummary
{
	public string Status { get; set; } = "";
	public string Result { get; set; } = "";
	public string SourceBranch { get; set; } = "";
	public string SourceVersion { get; set; } = "";
}

sealed class Failure
{
	public string Fingerprint { get; set; } = "";
	public StageInfo Stage { get; set; } = new StageInfo ();
	public string Job { get; set; } = "";
	public string Task { get; set; } = "";
	public string Classification { get; set; } = "unknown";
	public double Confidence { get; set; }
	public bool Gating { get; set; }
	public List<int> Attempts { get; set; } = [];
	public List<string> Evidence { get; set; } = [];
	public List<string> IssueSearchTerms { get; set; } = [];
	public RetryRecommendation Retry { get; set; } = new RetryRecommendation ();
	public TestFailure? Test { get; set; }
}

sealed class StageInfo
{
	public string Name { get; set; } = "";
	public string RefName { get; set; } = "";
	public int Attempt { get; set; } = 1;
	public string State { get; set; } = "";
	public string Result { get; set; } = "";
	public bool IsCurrent { get; set; }
}

sealed class RetryRecommendation
{
	public bool Recommended { get; set; }
	public bool Safe { get; set; }
	public string Reason { get; set; } = "";
}

sealed class TestFailure
{
	public string Name { get; set; } = "";
	public string Assembly { get; set; } = "";
	public string Error { get; set; } = "";
	public string Stack { get; set; } = "";
	public List<TestConfiguration> Configurations { get; set; } = [];
	public List<string> ChangedFiles { get; set; } = [];
}

sealed class TestConfiguration
{
	public string Name { get; set; } = "";
	public List<string> Outcomes { get; set; } = [];
	// Stage attempt for each entry in Outcomes.
	public List<int> Attempts { get; set; } = [];
}

sealed class RetryPlan
{
	public List<string> StageRefNames { get; set; } = [];
	public List<ExcludedStage> ExcludedStages { get; set; } = [];
	public string RequestBody { get; set; } = "";
	public List<string> Commands { get; set; } = [];
}

sealed class ExcludedStage
{
	public string RefName { get; set; } = "";
	public string Reason { get; set; } = "";
}

readonly record struct Classification (string Category, double Confidence, string Reason);

[JsonSourceGenerationOptions (PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable (typeof (AnalysisReport))]
partial class ReportJsonContext : JsonSerializerContext
{
}
