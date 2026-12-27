#!/usr/bin/env bash
# Category: Missing XA Message Documentation

cat << 'GUIDANCE'
## Category: Missing XA Message Documentation

### What to look for
`XA####` codes that have a message in
`src/Xamarin.Android.Build.Tasks/Properties/Resources.resx` but no page at
`Documentation/docs-mobile/messages/xa####.md`. Customers see these codes in
build output and search for them, so each code needs a page.

### How to fix
Write the page for one code. If several missing codes are closely related
(for example, the same task or feature), you can document up to 3 of them in
one PR.

1. Read the English message text in `Resources.resx` and its comment.
2. Read every source location that logs the code (listed below). Find out the
   exact condition that causes the message, and if it is a warning or an error.
3. Copy the structure of a nearby existing page, for example
   `Documentation/docs-mobile/messages/xa0141.md`:
   front matter (`title`, `description`, `ms.date`, `f1_keywords`),
   `# .NET for Android error|warning XA####`, `## Issue`, `## Solution`, and
   `## Example messages` (use the real resx text with sample arguments).
4. In `Documentation/docs-mobile/messages/index.md`, link the code to the new
   page, for example `+ [XA1014](xa1014.md): ...`. If the code is not listed
   yet, add it in numeric order with the same text style as the entries
   around it.
5. Add the page to `Documentation/docs-mobile/TOC.yml` in numeric order.

Describe only behavior that you confirmed in the source. Do not invent
properties, workarounds, or links. Every URL you add must resolve.

### What NOT to flag
- Codes that already have a page, including a shared page that documents
  several codes (the scan skips codes that `index.md` links to a page, or
  that another page lists in its `f1_keywords` or `# ` heading)
- Codes that the source does not log anymore (report them in the `noop`
  message; removing them is a separate change)
- Pages already added or changed by an open PR (excluded using the
  workflow's OPEN_PR_FILES inventory)
- Non-English `.resx` or `.lcl` files — never edit them
GUIDANCE

echo ""
echo "## Scan Data"

RESX="src/Xamarin.Android.Build.Tasks/Properties/Resources.resx"
DOCS="Documentation/docs-mobile/messages"
INDEX="$DOCS/index.md"

OPEN_PR_PATHS=""
if [ -n "${OPEN_PR_FILES:-}" ]; then
    OPEN_PR_PATHS=$(cat "$OPEN_PR_FILES") || exit 1
fi

# Codes that a shared page documents: index.md links the code to a page, or
# another page names the code in its f1_keywords or in a "# " heading.
SHARED=$( {
    grep -oP '\[\KXA[0-9]{4}(?=\]\([^)]+\.md\))' "$INDEX" 2>/dev/null
    grep -hP --exclude=index.md '^\s*-\s*"?XA[0-9]{4}"?\s*$|^#\s' "$DOCS"/*.md \
        | grep -oP 'XA[0-9]{4}'
} | sort -u)

MISSING=$(grep -oP '<data name="\KXA[0-9]{4}(?=")' "$RESX" \
  | sort -u \
  | while IFS= read -r code; do
        lower=$(echo "$code" | tr 'A-Z' 'a-z')
        if [ ! -f "$DOCS/$lower.md" ] \
            && ! echo "$SHARED" | grep -qx "$code" \
            && ! grep -Fxq "$DOCS/$lower.md" <<< "$OPEN_PR_PATHS"; then
            echo "$code"
        fi
    done)

if [ -z "$MISSING" ]; then
    echo "### XA codes in Resources.resx without a docs page"
    echo "None found"
    # 78: no candidates; the nightly selector tries another script.
    exit 78
fi

echo "### XA codes in Resources.resx without a docs page ($(echo "$MISSING" | wc -l) total, sample of 8)"
echo "$MISSING" | shuf -n 8 | sort | while IFS= read -r code; do
    echo ""
    echo "#### $code"
    echo "Message:"
    # Print the <value> of the resx entry, which can span several lines.
    awk -v name="$code" '
        $0 ~ "<data name=\"" name "\"" { inside = 1 }
        inside { print "    " $0 }
        inside && /<\/data>/ { exit }
    ' "$RESX"
    echo "Mentioned in index.md:"
    grep -n "$code" "$INDEX" 2>/dev/null | sed 's/^/    /' || echo "    (no)"
    echo "Source locations:"
    grep -rn --include='*.cs' --include='*.targets' --include='*.props' \
        --exclude-dir=obj --exclude-dir=bin --exclude-dir=Tests \
        --exclude='*.Designer.cs' \
        -e "Resources\.$code\b" -e "\"$code\"" \
        src/ 2>/dev/null | head -n 5 | sed 's/^/    /' || true
done
