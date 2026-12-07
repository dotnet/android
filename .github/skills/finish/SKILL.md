---
name: finish
description: >-
  Simplifies, trims tests, rubber-ducks, squashes, and opens the PR. Use for
  "finish", "wrap up", or "clean up and open a PR".
---

# Finish a change

Do these steps in order. Work on the full change against the base branch, including uncommitted and untracked files: `git fetch origin <base>`, `git status`, `git add -A`, then `git diff --cached $(git merge-base origin/<base> HEAD)`. If `git status` shows changes that are not part of the task, ask before you stage them.

For stacked PRs, use the `gh-stack` skill for steps 5–6 of each layer.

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

Ask: are any new tests overkill? Apply "Adding tests" in `.github/copilot-instructions.md` and `.github/skills/code-review/references/testing-rules.md`. Remove tests that restate the implementation, duplicate other tests, or slow CI. Keep tests the user asked for. On release branches, remove all new tests unless the user asked for them.

## 3. Validate

If steps 1–2 changed code, or the change is not validated yet, run the smallest sufficient validation (`tests` skill). Record each command and its result for the PR.

## 4. Rubber duck

Always do this step, also for small changes. Run the `task` tool with `agent_type: rubber-duck` and `model: gemini-4-carbon`. Give it the base branch, the goal of the change, and the diff. Fix real bugs only; ignore style comments. Validate again after fixes.

## 5. Squash and push

Never use `git commit --amend`. If the branch is already on `origin`, ask before you squash; if the user says no, add a new commit and `git push`.

Write the message in the `pull-request` skill format (title `[Component] Imperative summary`) to a file outside the repository, then push once:

```
git add -A
git reset --soft $(git merge-base origin/<base> HEAD)
git commit -F <message-file>
git push -u origin HEAD    # use --force-with-lease if the user approved a rewrite
```

## 6. Open the PR

Use the `pull-request` skill. Write a plain, short description: why before what, no filler.

- **Release branch** (for example `release/11.0.1xx`): set it as the base and prefix the title with `[release/11.0.1xx]`.
- **Fixes an issue:** add a `Fixes:` line with the full issue URL.
- **Claims a speed, size, or time improvement** (in the PR description or summary): include a measured before/after table with columns for what was measured, the command, the before value, and the after value. If you did not measure, write that the benefit is expected but not measured, and do not state a number.

Do not comment `/azp run` on the PR. CI starts by itself.