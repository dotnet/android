#!/usr/bin/env bash
# Category: Missing XML Documentation (src/Mono.Android/ only)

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
## Category: Missing XML Documentation (src/Mono.Android/ only)

### What to look for
Public declarations in `src/Mono.Android/` (the shipped product `Mono.Android.dll`)
without `///` XML doc comments. Focus on types developers actually consume.

### How to fix
Add `///` XML documentation:
- `<summary>` describing what the API does
- `<param>` for each parameter
- `<returns>` if non-void
- `<exception>` for documented exceptions
- Link to the corresponding Android documentation when relevant

### What NOT to flag
- `Android.Runtime` namespace — plumbing/bridge types (`InputStreamInvoker`, `JNIEnv`)
- `Java.Interop` namespace — low-level interop, not user-facing
- Build tasks, tools, test code — all internal
- Generated files (`*.generated.cs`, `*.Designer.cs`, `AssemblyInfo.cs`)
- Members that already have a doc on the base/interface (inheritdoc applies)
GUIDANCE

echo ""
echo "## Scan Data"
echo "### Public declarations in src/Mono.Android/ (sample, filtered)"
CANDIDATES=$(grep -rn 'public ' \
    --include='*.cs' \
    --exclude-dir=obj --exclude-dir=bin \
    --exclude='*.generated.cs' --exclude='*.Designer.cs' --exclude='AssemblyInfo.cs' \
    src/Mono.Android/ 2>/dev/null \
    | grep -v 'Android\.Runtime' \
    | grep -v 'Java\.Interop' \
    | grep -v '/obj/' \
    | skip_open_pr_files \
    | shuf -n 20)
STATUS=$?
if [ "$STATUS" -gt 1 ]; then
    echo "XML-doc scan failed (grep exit code $STATUS)" >&2
    exit "$STATUS"
fi

if [ -z "$CANDIDATES" ]; then
    echo "None found"
    # 78: no candidates; the nightly selector tries another script.
    exit 78
fi

printf '%s\n' "$CANDIDATES"
