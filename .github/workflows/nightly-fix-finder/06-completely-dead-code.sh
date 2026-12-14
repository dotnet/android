#!/usr/bin/env bash
# Category: Completely Dead Code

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
## Category: Completely Dead Code

### What to look for
Code under `src/` that can be proven to have no callers and no execution path:
- Private members or nested types whose identifier has no references
- Branches that are unconditionally unreachable
- Disabled `#if false` blocks with no documented reason to retain them

The proof must account for every target framework and build configuration in
the owning project. "Probably unused" is not sufficient.

### How to fix
Delete the smallest complete dead member or block, then remove imports or helper
code that became unused as a direct result. Proven dead-code removal needs no
new test. If removal changes a reachable code path, recheck the finding: it does
not meet this category's requirement for no execution path. Follow Phase 4,
step 3 of the workflow and "Adding tests" in `.github/copilot-instructions.md`.

Before deleting a private member, search the full repository for its identifier
and inspect attributes, interfaces, partial declarations, build targets, and
generated-code inputs that could reference it indirectly.

### What NOT to flag
- Public, protected, or internal API
- JNI callbacks, `[Register]` members, Java peer members, or native entry points
- MSBuild task types or properties, serialization members, reflection targets,
  dependency-injection entry points, or members referenced by name
- Platform-, runtime-, ABI-, or TFM-specific code that is live in another build
- Compatibility code retained for older Android or .NET versions
- Generated files, submodules under `external/`, or test code
- Code that is merely redundant, inefficient, or currently untested
GUIDANCE

echo ""
echo "## Scan Data"
echo "### Explicitly unreachable or disabled constructs"
OBVIOUS=$(grep -rnP '^\s*(#if\s+false\b|if\s*\(\s*false\s*\)|while\s*\(\s*false\s*\))' \
    --include='*.cs' \
    --exclude-dir=obj --exclude-dir=bin \
    --exclude-dir=Tests --exclude-dir=Test --exclude-dir=tests \
    --exclude='*.generated.cs' --exclude='*.Designer.cs' --exclude='*.g.cs' \
    src/ 2>/dev/null \
  | skip_open_pr_files \
  | shuf -n 20)
if [ -n "$OBVIOUS" ]; then
    echo "$OBVIOUS"
else
    echo "None found"
fi

echo ""
echo "### Private declarations whose identifier appears only once in repository C# source"
SINGLETON_TOKENS=$(mktemp)
PRIVATE_DECLARATIONS=$(mktemp)
trap 'rm -f "$SINGLETON_TOKENS" "$PRIVATE_DECLARATIONS"' EXIT

grep -rhoP '\b[A-Za-z_][A-Za-z0-9_]*\b' \
    --include='*.cs' \
    --exclude-dir=obj --exclude-dir=bin \
    src/ 2>/dev/null \
  | sort | uniq -c \
  | awk '$1 == 1 { print $2 }' > "$SINGLETON_TOKENS"

grep -rnPo '^\s*private\s+(?:(?:static|readonly|const|async|unsafe|partial|volatile|new|sealed)\s+)*(?:[A-Za-z_][A-Za-z0-9_.<>,?\[\]]*\s+)+\K[A-Za-z_][A-Za-z0-9_]*(?=\s*(?:\(|\{|=>|=|;))' \
    --include='*.cs' \
    --exclude-dir=obj --exclude-dir=bin \
    --exclude-dir=Tests --exclude-dir=Test --exclude-dir=tests \
    --exclude='*.generated.cs' --exclude='*.Designer.cs' --exclude='*.g.cs' \
    src/ 2>/dev/null > "$PRIVATE_DECLARATIONS"

CANDIDATES=$(awk -F: '
    NR == FNR {
        singleton [$1] = 1
        next
    }
    length ($NF) >= 4 && singleton [$NF] {
        print
    }
' "$SINGLETON_TOKENS" "$PRIVATE_DECLARATIONS" | skip_open_pr_files | shuf -n 20)

if [ -n "$CANDIDATES" ]; then
    echo "$CANDIDATES"
else
    echo "None found"
    if [ -z "$OBVIOUS" ]; then
        # 78: no candidates; the nightly selector tries another script.
        exit 78
    fi
fi
