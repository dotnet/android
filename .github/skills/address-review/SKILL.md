---
name: address-review
description: >-
  Handle dotnet/android PR reviews end to end: assess relevance and tests, fix,
  reply, resolve, and check CI. Use for inline review comments and review bodies.
---

# Address review comments

Handle every unresolved thread and unanswered item in a review body. Decide if each item is relevant and needs a test. Give the reasons in the final table. Ask only when a fix needs a design decision from the user.

```
- [ ] 1. List unresolved threads and read review bodies
- [ ] 2. Decide: relevant? test needed?
- [ ] 3. Fix and validate
- [ ] 4. Commit and push
- [ ] 5. Reply and resolve
- [ ] 6. Check CI
- [ ] 7. Report
```

## 1. List unresolved threads and read review bodies

Set `PR` to a number to select a PR; if it is unset, `gh pr view` selects the PR for the current branch. `--paginate` gets all pages; it needs the `$endCursor` variable and `pageInfo`:

```bash
PR=${PR:-$(gh pr view --json number --jq .number)}
PR_HEAD_BRANCH=$(gh pr view "$PR" --repo dotnet/android --json headRefName --jq .headRefName)
PR_HEAD_REPO=$(gh pr view "$PR" --repo dotnet/android --json headRepositoryOwner,headRepository --jq 'if .headRepository then "\(.headRepositoryOwner.login)/\(.headRepository.name)" else "" end')
PR_HEAD_SHA=$(gh pr view "$PR" --repo dotnet/android --json headRefOid --jq .headRefOid)
CURRENT_BRANCH=$(git branch --show-current)
PUSH_URL=$(git remote get-url --push origin)
PUSH_REPO=$(printf '%s\n' "$PUSH_URL" | sed -E 's#^(https?://github\.com/|git@github\.com:|ssh://git@github\.com/)##; s#\.git$##')
test "$CURRENT_BRANCH" = "$PR_HEAD_BRANCH" || { echo "Checkout does not match PR head branch" >&2; exit 1; }
test "$PUSH_REPO" = "$PR_HEAD_REPO" || { echo "origin push URL does not match PR head repository" >&2; exit 1; }
test "$(git rev-parse HEAD)" = "$PR_HEAD_SHA" || { echo "Local branch has unpublished commits; inspect before proceeding" >&2; exit 1; }
gh api graphql --paginate -F n=$PR -f query='
query($n:Int!,$endCursor:String){repository(owner:"dotnet",name:"android"){pullRequest(number:$n){
  reviewThreads(first:100,after:$endCursor){pageInfo{hasNextPage endCursor}
    nodes{id isResolved isOutdated path line comments(first:1){nodes{databaseId url author{__typename login}}}}}}}}' \
  --jq '.data.repository.pullRequest.reviewThreads.nodes[]|select(.isResolved|not)'
```

Keep each thread `id` (`PRRT_...`) and the `databaseId` of its first comment. Then get all comments of each thread:

```bash
gh api graphql --paginate -f id=$THREAD_ID -f query='
query($id:ID!,$endCursor:String){node(id:$id){...on PullRequestReviewThread{
  comments(first:100,after:$endCursor){pageInfo{hasNextPage endCursor}
    nodes{author{__typename login} body url}}}}}' --jq '.data.node.comments.nodes[]'
```

Read the full thread and the current code at `path`; an outdated thread can still apply.

Read review bodies even if there are no unresolved threads:

```bash
gh api --paginate "repos/dotnet/android/pulls/$PR/reviews?per_page=100" \
  --jq '.[] | select(.state == "CHANGES_REQUESTED" or .state == "COMMENTED") | select((.body // "") | test("\\S")) | {id, html_url, author: .user.login, submitted_at, commit_id, body}'
```

Record each review ID and body so you can compare them before the final report. Keep the review URL for each item that needs a decision. Do not skip an unanswered item only because the reviewer reviewed an older commit. If the review body repeats an inline comment, handle it in the thread and do not post a second reply.

## 2. Decide

For each thread or item in a review body, write one line for each question:

- **Relevant?** Yes if the comment finds a real bug, breaks a rule in `.github/copilot-instructions.md` or `.github/skills/code-review/references/`, or is a clear improvement in scope. No if it is wrong, already fixed, out of scope, or conflicts with an earlier decision by the user. Verify the claim in the code; do not trust a reviewer or bot without a check.
- **Test needed?** Apply "Adding tests" in `.github/copilot-instructions.md` and `.github/skills/code-review/references/testing-rules.md`: check existing coverage, then add or extend a focused test only for changed behavior or a reproduced bug that is not covered. Preserve the required on-device Debug and Release test for changes that alter generated binding code. A reviewer or bot request alone is not enough; explain the coverage gap, or why no test is needed, in the reply.

## 3. Fix and validate

Before editing, inspect `git status --short`. Leave unrelated user changes untouched. If a file you need to change already has user changes, or unrelated changes are already staged, stop and ask before proceeding. Fix all relevant items. Run the smallest sufficient validation (`tests` skill) once for all fixes. Record each command and its result.

### If you need to sync the PR base

Do this before editing or validating fixes, while the worktree is clean. For a stacked PR, use the `gh-stack` skill; do not merge `main` or retarget the PR manually. `gh stack sync` rebases branches and may force-push, so ask before syncing a branch already on `origin`. After a stack sync, run `git submodule update --init --recursive`.

For a non-stacked PR, use its actual base branch (`BASE`) and the remote for the base repository (`BASE_REMOTE`), which may differ from the PR-head `origin` for a fork. Verify that remote points to the base repository and fetch the branch explicitly:

```
- [ ] git fetch "$BASE_REMOTE" "+refs/heads/$BASE:refs/remotes/$BASE_REMOTE/$BASE"
- [ ] git merge --no-edit "$BASE_REMOTE/$BASE"
- [ ] On conflicts, resolve and stage only resolved files; explicitly choose the intended commit for `external/` pins instead of blindly staging the current submodule checkout. For an unintended pin conflict use `git restore --staged --source="$BASE_REMOTE/$BASE" -- <path>`
- [ ] If conflicts occurred, complete the merge with `git commit --no-edit`
- [ ] git submodule update --init --recursive
- [ ] git status --short -- external   # must be empty
- [ ] git diff "$BASE_REMOTE/$BASE" HEAD -- external   # only intended pin changes
- [ ] git diff --stat "$BASE_REMOTE/$BASE"...HEAD   # only this PR's changes
```

If `external/` shows a pin change that the PR does not intend, restore it from the base: `git restore --staged --worktree --source="$BASE_REMOTE/$BASE" -- <path>`, then `git submodule update --init --recursive -- <path>`. Commit the staged pin correction before continuing, and push the merge or pin correction even if no review code fix was needed.

## 4. Commit and push

If fixes changed files, stage only the review changes with explicit paths. Never use `git add -A` or `git add .`. Inspect the staged diff and confirm it contains only review fixes or the required pin correction before committing. Commit only when the index has changes. Push if `HEAD` differs from the PR's remote head, including when a base merge changed `HEAD`; otherwise skip the push. Never use `git commit --amend` or force push.

```bash
git add -- <review-change-paths>
git diff --cached
```

After confirming the staged diff contains only review fixes or required pin corrections:

Carry the `PR_HEAD_SHA` value recorded in section 1 into this step. If these commands run in a new shell, set it to that saved value; do not query the current PR head again. The push must stop if the original value is missing.

```bash
PR=${PR:-$(gh pr view --json number --jq .number)}
PR_HEAD_BRANCH=$(gh pr view "$PR" --repo dotnet/android --json headRefName --jq .headRefName)
PR_HEAD_REPO=$(gh pr view "$PR" --repo dotnet/android --json headRepositoryOwner,headRepository --jq 'if .headRepository then "\(.headRepositoryOwner.login)/\(.headRepository.name)" else "" end')
CURRENT_BRANCH=$(git branch --show-current)
PUSH_URL=$(git remote get-url --push origin)
PUSH_REPO=$(printf '%s\n' "$PUSH_URL" | sed -E 's#^(https?://github\.com/|git@github\.com:|ssh://git@github\.com/)##; s#\.git$##')
test "$CURRENT_BRANCH" = "$PR_HEAD_BRANCH" || { echo "Checkout does not match PR head branch" >&2; exit 1; }
test "$PUSH_REPO" = "$PR_HEAD_REPO" || { echo "origin push URL does not match PR head repository" >&2; exit 1; }
: "${PR_HEAD_SHA:?Missing saved PR_HEAD_SHA from section 1; stop rather than refreshing it}"
if ! git diff --cached --quiet; then
  git commit -m "<summary of fixes>" || exit 1
fi
if test "$(git rev-parse HEAD)" != "$PR_HEAD_SHA"; then
  git push origin "HEAD:$PR_HEAD_BRANCH" &&
    test "$(git rev-parse HEAD)" = "$(gh pr view "$PR" --repo dotnet/android --json headRefOid --jq .headRefOid)" ||
    { echo "Push not verified" >&2; exit 1; }
fi
```

For code fixes, do not reply before the push succeeds; the reply must name a commit that is on the PR. If there are no fixes, merge commits, or pin corrections to commit or push, skip both.

## 5. Reply and resolve

For inline comments, reply in the thread, not as a top-level PR comment. Resolve only after the reply succeeds:

```bash
PR=${PR:-$(gh pr view --json number --jq .number)}
gh api repos/dotnet/android/pulls/$PR/comments/$ROOT_COMMENT_ID/replies -f body="$BODY" &&
  gh api graphql -f id=$THREAD_ID -f query='
mutation($id:ID!){resolveReviewThread(input:{threadId:$id}){thread{isResolved}}}' \
    --jq '.data.resolveReviewThread.thread.isResolved'
```

- **Fixed:** "Fixed in <full SHA>: <one line>." Add "No test: <reason>." when you did not add one. Resolve.
- **Not relevant:** give the reason in one or two sentences. Resolve bot threads only after the reply succeeds. Leave human threads open so the reviewer can answer.

Run the combined reply-and-resolve command only for threads that should be resolved. For a human thread that should stay open, run only the reply command. Use `author.__typename` to distinguish bots from people.

For review bodies, post one top-level PR comment per review with `gh pr comment "$PR" --repo dotnet/android --body "$BODY"`. Include the exact review URL in the comment, and give the result for each item you handled outside an inline thread. Before replying, read the PR's issue comments with `gh api --paginate "repos/dotnet/android/issues/$PR/comments?per_page=100" --jq '.[].body'` and look for that exact URL. Do not post a duplicate reply if one already addresses the current body. If the body changed after an earlier reply, address only the new or changed items. Use the same fix or reason as above, but do not try to resolve or dismiss the review.

Keep replies short and plain. No thanks, no restating the comment.

## 6. Check CI

Use the `ci-status` skill on the build for the pushed SHA, not an older build. Check every lane the change can affect. For changes under `src/Xamarin.Android.Build.Tasks/`, `src/Microsoft.Android.Build.Tasks/`, or to `*.targets` files, this includes all parallel `Windows > Tests > MSBuild` jobs, `Linux > Tests > MSBuild 1` and `2`, and `macOS > Tests > MSBuild`. If the build is still running, report the finished lanes and name the lanes that are still running.

## 7. Report

Before you report, run the review-body query in step 1 again. Compare each review ID and body with the values recorded in step 1. Check for new or changed feedback, even if the PR head did not change, and apply steps 2–6 to each new or changed unanswered item. Do not wait for another review.

End with one table: one row for each thread, each item handled from a review body, and each related CI lane.

| Item | Relevant? | Test? | Action | Result |
|---|---|---|---|---|
| [thread](url) `path:line` | Yes: <reason> | No: <reason> | Fixed in `abc1234` | ✅ Resolved |
| [thread](url) `path:line` | No: <reason> | — | Replied | ⏸️ Open (human) |
| [review](url): <item> | Yes: <reason> | No: <reason> | Fixed in `abc1234` | Replied on PR |
| `Windows > Tests > MSBuild` (all jobs) | — | — | — | ✅ Passed / ❌ <classification> / 🟡 Running |

After the table, list the validation commands and results, and any decision the user must make.
