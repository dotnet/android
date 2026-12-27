#!/usr/bin/env bash
# Category: Multithreaded Task Migration

if [ -n "${OPEN_PR_FILES:-}" ] && [ ! -r "$OPEN_PR_FILES" ]; then
    echo "Cannot read open PR file list: $OPEN_PR_FILES" >&2
    exit 1
fi

# Drop lines for files that open PRs already change. Each input line starts
# with a repository path, optionally followed by ":". The workflow supplies
# OPEN_PR_FILES; when it is unset, nothing is dropped.
skip_open_pr_files () {
    awk -F: 'FILENAME == ARGV[1] { open [$0] = 1; next } !($1 in open)' "${OPEN_PR_FILES:-/dev/null}" -
}

cat << 'GUIDANCE'
## Category: Multithreaded Task Migration

### What to look for
MSBuild tasks that still derive from `AndroidTask` or `AndroidToolTask`.
These bases capture the process working directory, so MSBuild cannot run the
task in-process with `-mt`. Migrate exactly **one** task per PR.

The scan shows candidate task files, but it cannot detect file or process use
through every helper. Before migrating a task, trace its helper calls and check
all path inputs. PR #13802 shows a simple in-memory migration.

Read `Documentation/guides/MSBuildBestPractices.md#multithreaded-tasks`
before you start. Example migrations: #13802 (in-memory tasks), #13587
(`LinkAssembliesNoShrink`, paths through `TaskEnvironment`), and #13504
(`MultithreadedAndroidToolTask`).

### How to fix
1. Change the base class:
   - `AndroidTask` → `MultithreadedAndroidTask`
   - `AndroidToolTask` → `MultithreadedAndroidToolTask`
2. Put `[MSBuildMultiThreadableTask]` directly on the concrete task class.
   The attribute is not inherited. Never put it on an abstract class.
3. Resolve every project-relative path with
   `TaskEnvironment.GetAbsolutePath (path)`. Use `.GetCanonicalForm ()` only
   when the code needs `.` and `..` removed. Keep the original item specs in
   outputs unless the task already returned full paths.
4. Replace `Environment.GetEnvironmentVariable`, `Environment.CurrentDirectory`,
   `Directory.GetCurrentDirectory`, `Path.GetFullPath`, and direct
   `Process.Start` calls with the `TaskEnvironment` equivalents.
5. Check every helper the task calls, and all `static` fields, for thread
   safety. If a helper in another assembly is not safe, do not migrate the task.
6. Do not change task parameters, outputs, messages, or the `.targets` files.

The `Microsoft.Build.TaskAuthoring.Analyzer` reports unsafe calls in a
marked task as build errors. Build the local SDK with
`dotnet build Microsoft.Android.slnx` (after the SDK setup in Phase 4) so all
task assemblies are current, then run the task's existing
unit tests and `MultiThreadedMigrationTests` (in
`src/Xamarin.Android.Build.Tasks/Tests/Xamarin.Android.Build.Tests/Tasks/`).

### What NOT to flag
- Tasks that derive from `AsyncTask`, `AndroidRunToolTask`, `JavaToolTask`,
  `Aapt2`, `D8`, `BundleTool`, or other intermediate bases. Their bases are
  not migrated yet.
- Abstract classes.
- Tasks that use process-wide state that `TaskEnvironment` cannot replace,
  for example `AppDomain`, `Console`, or mutable static caches without locks.
GUIDANCE

echo ""
echo "## Scan Data"

TASK_DIRS="src/Xamarin.Android.Build.Tasks/Tasks src/Microsoft.Android.Build.Tasks"

# Concrete classes whose direct base is AndroidTask or AndroidToolTask.
# shellcheck disable=SC2086
LEGACY=$(grep -rlP '^\s*(public|internal)\s+(sealed\s+|partial\s+)*class\s+\w+\s*:\s*(AndroidTask|AndroidToolTask)\b' \
    --include='*.cs' --exclude-dir=obj --exclude-dir=bin \
    $TASK_DIRS 2>/dev/null \
  | xargs -r grep -L 'MSBuildMultiThreadableTask' \
  | skip_open_pr_files \
  | sort)

if [ -z "$LEGACY" ]; then
    echo "### Tasks on AndroidTask or AndroidToolTask"
    echo "None found"
    # 78: no candidates; the nightly selector tries another script.
    exit 78
fi

print_tasks () {
    if [ -z "$1" ]; then
        echo "None found"
        return
    fi
    echo "$1" | shuf -n 10 | sort | while IFS= read -r f; do
        base=$(grep -oP '^\s*(public|internal)\s+(sealed\s+|partial\s+)*class\s+\w+\s*:\s*\K(AndroidTask|AndroidToolTask)\b' "$f" | head -n 1)
        echo "  $f ($base, $(wc -l < "$f") lines)"
    done
}

echo "### Candidate task files (sample of 10)"
print_tasks "$LEGACY"
echo ""
echo "### Totals"
echo "Legacy tasks: $(echo "$LEGACY" | wc -l)"
echo "Already marked [MSBuildMultiThreadableTask]: $(grep -rl 'MSBuildMultiThreadableTask\]' --include='*.cs' $TASK_DIRS 2>/dev/null | wc -l)"
