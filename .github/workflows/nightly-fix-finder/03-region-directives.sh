#!/usr/bin/env bash
# Category: #region / #endregion Directives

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
## Category: #region / #endregion Directives

### What to look for
`#region` and `#endregion` directives in shipped C# code under `src/`.
The repo style is explicit: **Do NOT use `#region` or `#endregion`.**

### How to fix
Delete the `#region NAME` and matching `#endregion` lines. Do not replace
region labels with comments, delete the code between them, or reflow the
surrounding lines — keep the diff to just the two directive lines per region.

### What NOT to flag
- Generated files (`*.generated.cs`, `*.Designer.cs`, `*.g.cs`)
- Files under `external/` (submodules — not owned by this repo)
- `#region` appearing inside a string literal or comment (rare but verify
  by opening the file before changing it)
GUIDANCE

echo ""
echo "## Scan Data"
echo "### \`#region\` directives in shipped code (sample)"
REGIONS=$(grep -rnP '^\s*#region\b' \
    --include='*.cs' \
    --exclude-dir=obj --exclude-dir=bin \
    --exclude='*.generated.cs' --exclude='*.Designer.cs' --exclude='*.g.cs' \
    src/ 2>/dev/null)
STATUS=$?
if [ "$STATUS" -gt 1 ]; then
    echo "Region scan failed (grep exit code $STATUS)" >&2
    exit "$STATUS"
fi
REGIONS=$(printf '%s\n' "$REGIONS" | skip_open_pr_files)
if [ -z "$REGIONS" ]; then
    echo "None found"
    # 78: no candidates; the nightly selector tries another script.
    exit 78
fi
printf '%s\n' "$REGIONS" | shuf -n 20

echo ""
echo "### Per-file region counts (top offenders)"
printf '%s\n' "$REGIONS" | cut -d: -f1 | sort -u \
  | while read -r f; do
        c=$(grep -cP '^\s*#region\b' "$f" 2>/dev/null || echo 0)
        echo "  $c  $f"
    done \
  | sort -rn | head -10
