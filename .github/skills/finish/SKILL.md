---
name: finish
description: >-
  Simplifies, trims tests, rubber-ducks, squashes, and opens the PR. Use for
  "finish", "wrap up", or "clean up and open a PR".
---

# Finish a change

Before the first remote write in this workflow—including `gh stack sync`, `git push`, or opening the PR—check for an earlier instruction that prohibits push or PR. If one exists, use `ask_user` once, quote it, and ask for clear permission for the prohibited action(s). Proceed only after a clear yes. If `ask_user` is unavailable or the answer is no or unclear, stop before remote writes and report the actual worktree/commit state. This permission does not replace separate confirmation before rewriting branches already on `origin`.

For stacked PRs, use the `gh-stack` skill to manage the stack as a whole; its sync and push commands act on all active branches. If a lower PR merged or was squashed, sync/rebase the remaining layers before starting this workflow; otherwise diffs and squashes can include lower-layer commits. Sync needs a clean worktree and may rewrite and push branches. If the worktree is dirty or branches are already on `origin`, stop and ask before syncing. After sync, update submodules and verify `git status --short -- external` is empty.

Do these steps in order. Set `<base-ref>` before using it: for a single PR or the bottom layer of a stack, set it to `<base-remote>/<base>`; for an upper stack layer, set it to its local parent branch. For a single PR or the bottom stack layer, use the PR's base branch (`<base>`) and a remote for the base repository (`<base-remote>`), which may differ from push remote `origin` for a fork. Verify that remote points to the base repository, then fetch with an explicit refspec: `git fetch <base-remote> "+refs/heads/<base>:refs/remotes/<base-remote>/<base>"`. For an upper stack layer, do not use trunk or a stale remote-tracking parent. Work on the full change, including uncommitted and untracked files: `git status`, then check submodules before staging. If `git status` shows changes that are not part of the task, ask before you stage them.

`git add -A` also stages submodule checkouts. Before staging, run `git status --short -- external`. A changed pin that the task does not change is stale, often after a merge or rebase: run `git submodule update --init --recursive -- <path>`. If a stale pin is already staged or committed, restore it with `git restore --staged --worktree --source=$(git merge-base <base-ref> HEAD) -- <path>`, then run `git submodule update --init --recursive -- <path>`. Then run `git add -A` and check `git diff --cached $(git merge-base <base-ref> HEAD) -- external`; it must show only pins that the task changes.

```
- [ ] 1. Simplify and remove AI slop
- [ ] 2. Remove or simplify overkill tests
- [ ] 3. Validate
- [ ] 4. Rubber-duck review
- [ ] 5. Squash into one commit and push
- [ ] 6. Open the PR
```

## 1. Simplify

Read the full diff. Remove the patterns in `.github/skills/code-review/references/ai-pitfalls.md`: unneeded comments, defensive checks, wrappers, options, and abstractions without a caller. Remove unrelated changes. Do not add net code.

## 2. Tests

Ask: are any new tests overkill? Apply "Adding tests" in `.github/copilot-instructions.md` and `.github/skills/code-review/references/testing-rules.md`. Remove tests that restate the implementation, duplicate coverage, or add CI cost when cheaper coverage suffices. Keep focused tests for uncovered changed behavior or reproduced bugs, including required on-device Debug and Release coverage for changes that alter generated binding code. A separate user request is not required for relevant coverage. On release branches, follow the `backport` skill's test rules.

## 3. Validate

If steps 1–2 changed code, or the change is not validated yet, run the smallest sufficient validation (`tests` skill). For changes that alter generated binding code, run the required on-device `tests/Mono.Android-Tests` test in Debug and Release before publishing. Record each command and its result for the PR.

## 4. Rubber duck

Always do this step, also for small changes. Run the `task` tool with `agent_type: rubber-duck` and `model: gemini-4-carbon`. Give it the base branch, the goal of the change, and the diff. Fix real bugs only; ignore style comments. Validate again after fixes.

## 5. Squash and push

Apply the permission check at the start of this skill before any sync that can push, and before the push and PR steps here. A clear yes does not replace the separate confirmation required before rewriting branches already on `origin`.

Never use `git commit --amend`. If the branch is already on `origin`, ask before you squash; if the user says no, add a new commit and `git push`.

Do not run these squash and push steps separately for each stack layer. Finish and squash stack layers bottom-up using the `gh-stack` skill; rebase upper layers onto each new lower-layer commit and update submodules before staging them. Stack push/submit acts on all active layers, so publish only when the full stack is ready. Ask first if the operation rewrites branches already on `origin`.

Write the message in the `pull-request` skill format (title `[Component] Imperative summary`) to a file outside the repository, then push once:

```
git add -A
git reset --soft $(git merge-base <base-ref> HEAD)
git commit -F <message-file>
git push -u origin HEAD    # use --force-with-lease if the user approved a rewrite
```

## 6. Open the PR

Use the `pull-request` skill. Write a plain, short description: why before what, no filler.

- **Changes generated binding code:** follow "Binding and generator changes" in the `pull-request` skill: side-by-side Java/Kotlin and C# usage, the generated C# glue, and an on-device `tests/Mono.Android-Tests` test that passes in Debug and Release.
- **Release branch** (for example `release/11.0.1xx`): set it as the base and prefix the title with `[release/11.0.1xx]`.
- **Fixes an issue:** add a `Fixes:` line with the full issue URL.
- **Claims a speed, size, or time improvement** (in the PR description or summary): include a measured before/after table with columns for what was measured, the command, the before value, and the after value. If you did not measure, write that the benefit is expected but not measured, and do not state a number.

Do not comment `/azp run` on the PR. CI starts by itself.