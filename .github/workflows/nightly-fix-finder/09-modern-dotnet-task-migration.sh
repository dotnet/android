#!/usr/bin/env bash
# Category: Move an MSBuild Task to Modern .NET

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

set -eo pipefail

cat << 'GUIDANCE'
## Category: Move an MSBuild Task to Modern .NET

### What to look for
Choose one shipped MSBuild task to move from `Xamarin.Android.Build.Tasks` to
`Microsoft.Android.Build.Tasks`. Pick a task with a concrete modernization
that the legacy `netstandard2.0` target prevents. Prefer a task that already
supports multithreaded MSBuild, so this move does not overlap with category 07.
The scan lists task declarations and possible modernization leads; confirm
the task and its dependencies before editing.

### How to fix
- Follow #13476 for a move that uses `[GeneratedRegex]`. Move the task into
  `src/Microsoft.Android.Build.Tasks/Tasks/` under `Microsoft.Android.Tasks`.
  Check all registrations, direct callers, helpers, and tests. Keep the
  short MSBuild task name, parameters, outputs, diagnostics, and behavior.
- Use `$(_MicrosoftAndroidBuildTasksAssembly)` and `Runtime="NET"` for both
  `UsingTask` registrations. Use `TaskFactory="TaskHostFactory"` only for
  `MSBuildRuntimeType` `Full`; omit it for `Core`. Preserve any other conditions.
- Keep the task multithreadable. If it is not already, follow
  `Documentation/guides/MSBuildBestPractices.md#multithreaded-tasks` and move it
  only if the conversion is small. Put `[MSBuildMultiThreadableTask]` on the
  concrete class and use `TaskEnvironment` for paths and processes.
- Replace fixed regexes with `[GeneratedRegex]` on a partial type. Preserve
  matching behavior, culture, and timeout. Keep runtime-built patterns as
  runtime regexes. Use other modern .NET APIs where they remove an existing
  workaround without changing behavior, such as a matching `ThrowIf*` guard or
  an applicable single-character `string.Split` overload.
- Move or update existing tests as needed. Build both task projects and both
  task test projects to catch stale references to the moved task. Run the
  relevant tests and exercise the new registration in .NET MSBuild, both
  normally and with `-m -mt -nr:false -warnaserror:MSB4286,MSB4287,MSB4288`.
  Check the `Full` registration against the existing pattern and do not claim
  to have run .NET Framework MSBuild if it is unavailable.

### What NOT to flag
- Tasks already moved or covered by an open migration PR.
- Tasks that require moving another task, adding a dependency on the legacy
  task assembly, or making broad changes to shared helpers or packaging.
- Tasks with no useful modernization or whose move cannot be validated.
GUIDANCE

echo ""
echo "## Scan Data"

legacy_dir=src/Xamarin.Android.Build.Tasks
registrations=$(git grep -h -E '<UsingTask[[:space:]][^>]*AssemblyFile="(Xamarin\.Android\.Build\.Tasks\.dll|\$\(_XamarinAndroidBuildTasksAssembly\))"' \
    -- 'src/**/*.targets' 'src/**/*.props' ':(exclude)**/Tests/**') || {
    status=$?
    if [ "$status" -ne 1 ]; then
        exit "$status"
    fi
}

registered_tasks=$(
    printf '%s\n' "$registrations" \
        | sed -nE 's/.*[[:space:]]TaskName="Xamarin\.Android\.Tasks\.([A-Za-z_][A-Za-z0-9_]*)".*/\1/p' \
        | sort -u
)

if [ -z "$registered_tasks" ]; then
    echo "None found"
    exit 78
fi

task_files=()
for task in $registered_tasks; do
    declarations=$(git grep -l -E "(public|internal)[[:space:]]+(sealed[[:space:]]+|partial[[:space:]]+)*class[[:space:]]+$task[[:space:]]*:[[:space:]]*MultithreadedAndroid(Task|ToolTask)([^[:alnum:]_]|$)" \
        -- "$legacy_dir/**/*.cs" ':(exclude)**/Tests/**') || {
        status=$?
        if [ "$status" -ne 1 ]; then
            exit "$status"
        fi
    }

    while IFS= read -r declaration; do
        [ -n "$declaration" ] || continue
        context=$(git grep -n -B 5 -E "(public|internal)[[:space:]]+(sealed[[:space:]]+|partial[[:space:]]+)*class[[:space:]]+$task[[:space:]]*:[[:space:]]*MultithreadedAndroid(Task|ToolTask)([^[:alnum:]_]|$)" \
            -- "$declaration") || {
            status=$?
            if [ "$status" -ne 1 ]; then
                exit "$status"
            fi
        }
        case "$context" in
            *"[MSBuildMultiThreadableTask]"*) ;;
            *) continue ;;
        esac

        task_files+=("$declaration")
        partials=$(git grep -l -E "partial[[:space:]]+class[[:space:]]+$task([^[:alnum:]_]|$)" \
            -- "$legacy_dir/**/*.cs" ':(exclude)**/Tests/**') || {
            status=$?
            if [ "$status" -ne 1 ]; then
                exit "$status"
            fi
        }
        while IFS= read -r partial; do
            [ -n "$partial" ] || continue
            task_files+=("$partial")
        done <<< "$partials"
    done <<< "$declarations"
done

if [ "${#task_files[@]}" -eq 0 ]; then
    echo "No registered task classes have a multithreadable base and attribute"
    exit 78
fi

echo ""
echo "### Modernization leads in registered, multithreaded task classes"
matches=$(git grep -n -E 'new[[:space:]]+Regex[[:space:]]*\(|throw[[:space:]]+new[[:space:]]+(ArgumentNullException|ArgumentException|ObjectDisposedException)[[:space:]]*\(|\.Split[[:space:]]*\([[:space:]]*new[[:space:]]+char[[:space:]]*\[\][[:space:]]*\{' \
    -- "${task_files[@]}") || {
    status=$?
    if [ "$status" -ne 1 ]; then
        exit "$status"
    fi
}
matches=$(printf '%s\n' "$matches" | skip_open_pr_files)

if [ -z "$matches" ]; then
    echo "None found"
    exit 78
fi

echo "### Possible modernization leads in eligible task source files (verify type and exact behavior)"
printf '%s\n' "$matches"
echo ""
echo "### Related task source files"
printf '%s\n' "$matches" | cut -d: -f1 | sort -u
