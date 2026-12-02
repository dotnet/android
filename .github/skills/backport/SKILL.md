---
name: backport
description: >-
  Backports a merged dotnet/android change to a `release/*` branch. Use for
  "backport #1234 to release/11.0.1xx", cherry-picks to release branches, or
  fixing a failed `/backport` bot run. Overrides the local build and test rules
  in `.github/copilot-instructions.md` and the `tests` and `local-build` skills.
---

# Backport

Release branches can lack this skill. When a session on `main` starts a backport session, paste these rules into the kickoff.

## 1. Try the bot first

Comment `/backport to release/<version>` on the merged PR. The bot opens a PR named `[release/<version>] <title>`. If the bot comments that the backport failed, port the change manually.

## 2. Port manually

Work in a worktree on the release branch and cherry-pick the merge commit:

```
git cherry-pick -x <sha>
```

* Port only the fix. Keep the release branch's design, names, versions, and native code.
* Don't bring over main-only refactors, dependency bumps, or new tests unless the user asks. Drop tests that need main-only infrastructure.
* If the release branch deleted or replaced a file the change touches, keep the release branch's version and port the fix to its replacement.

## 3. Validate with CI

* Build only a changed project whose prerequisites already exist in this worktree (for example, `bin/Build<cfg>` outputs for `Xamarin.Android.Build.Tasks.csproj`). Standalone projects such as `Microsoft.Android.Build.BaseTasks` can also run their own tests.
* Otherwise let CI validate. Don't build prerequisites, provision the SDK, run `build.cmd`, `make`, or `-t:Prepare`, or run tests on a device unless the user asks.
* If a build stops on missing prerequisites (MSB4062, NETSDK1147), record it and stop. Don't fix the environment.

## 4. Open the PR

Use the `pull-request` skill. Set the release branch as the base.

* Title: `[release/<version>]` followed by the full original title, including its `[Component]`. For example, `[release/11.0.1xx] [Xamarin.Android.Build.Tasks] Fix X`.
* Body: `Backport of #<number>.`, then a short summary. If you resolved conflicts, add a `### Conflict resolutions` list that says what you kept from each side and why. End with each validation command and its result, including the ones that stopped on missing prerequisites.
