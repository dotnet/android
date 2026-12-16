---
on:
  slash_command:
    name: review
    events: [pull_request_comment]
  roles: [admin, maintainer, write]
# ###############################################################
# Select a PAT from the pool and override COPILOT_GITHUB_TOKEN.
# Run agentic jobs in an isolated `copilot-pat-pool` environment.
#
# When org-level billing is available, this will be removed.
# See `shared/pat_pool.README.md` for more information.
# ###############################################################
imports:
  - uses: shared/pat_pool.md
    with:
      environment: copilot-pat-pool
  - shared/network-allowlist.md

environment: copilot-pat-pool
permissions:
  checks: read
  contents: read
  pull-requests: read
model: gpt-6.1-sol
engine:
  id: copilot
  # GPT-6.1 Sol requires Copilot CLI 1.0.90 or newer.
  version: 1.0.117
  checksums-sha256: 961321546a8ae8c0f93e301939dd9690ab85f8cebaa5fa48d8c66c8841bc6712
  env:
    # /run/user/<uid> does not exist in the AWF sandbox, which breaks .NET named mutexes.
    XDG_RUNTIME_DIR: ${{ '' }}
    COPILOT_GITHUB_TOKEN: |
      ${{ case(
        needs.pat_pool.outputs.pat_number == '0', secrets.COPILOT_PAT_0,
        needs.pat_pool.outputs.pat_number == '1', secrets.COPILOT_PAT_1,
        needs.pat_pool.outputs.pat_number == '2', secrets.COPILOT_PAT_2,
        needs.pat_pool.outputs.pat_number == '3', secrets.COPILOT_PAT_3,
        needs.pat_pool.outputs.pat_number == '4', secrets.COPILOT_PAT_4,
        needs.pat_pool.outputs.pat_number == '5', secrets.COPILOT_PAT_5,
        needs.pat_pool.outputs.pat_number == '6', secrets.COPILOT_PAT_6,
        needs.pat_pool.outputs.pat_number == '7', secrets.COPILOT_PAT_7,
        needs.pat_pool.outputs.pat_number == '8', secrets.COPILOT_PAT_8,
        needs.pat_pool.outputs.pat_number == '9', secrets.COPILOT_PAT_9,
        'NO COPILOT PAT AVAILABLE')
      }}
max-daily-ai-credits: -1
max-ai-credits: -1
timeout-minutes: 60
tools:
  bash:
    - az *
    - c++ *
    - cat
    - command *
    - curl *
    - dotnet *
    - git *
    - grep
    - head
    - jq
    - sed
    - tail
    - wc
  github:
    github-token: ${{ secrets.GITHUB_TOKEN }}
    toolsets: [pull_requests, repos]
    # Allow reading PR content from external/first-time contributors.
    # The /review command is gated to maintainers, so only trusted users can trigger it.
    min-integrity: none
safe-outputs:
  github-token: ${{ secrets.GITHUB_TOKEN }}
  create-pull-request-review-comment:
    max: 50
  submit-pull-request-review:
    max: 1
    allowed-events: [COMMENT]
runtimes:
  dotnet:
    version: "11.0"
---

# Android PR Reviewer

A maintainer commented `/review` on this pull request. Perform a thorough code review following the dotnet/android review guidelines.

## Instructions

1. Read the review methodology from `.github/skills/code-review/SKILL.md` — this defines the review workflow, mindset, severity levels, comment format, and which rule files to load based on changed file types.
2. Follow the skill's workflow to analyze the pull request:
   - Gather context: read the diff and changed files
   - For each changed file, read the **full source file** to understand surrounding context
   - Form an independent assessment before reading the PR description
   - Read the PR title and description — treat claims as things to verify
   - Check GitHub CI status for the current PR head. If an Azure DevOps check is failing, investigate with the available tools on a best-effort basis. Do not wait for queued or running checks or require independent Azure verification to finish the review.
   - Analyze the diff against the review rules
3. Queue all inline findings with `create_pull_request_review_comment` before submitting the review. Then call `submit_pull_request_review` exactly once with `event: "COMMENT"` and the complete review summary in `body`; this single submission publishes both the queued inline comments and the summary. If there are no inline findings, still submit the summary once. Do not submit a separate review for the inline findings or a second review for the summary.

In the review summary, report the CI status you could verify, distinguish pending or failing checks from unavailable results, and note when a failure's cause could not be verified. Do not give an LGTM or say CI is green unless all required checks are confirmed passing. A completed code review with these limitations disclosed is still complete: do not call `report_incomplete` solely because CI is pending or cannot be verified. Use `report_incomplete` if you cannot complete the code review itself or cannot submit it.

## Constraints

- Only comment on added/modified lines visible in the diff.
- One issue per inline comment.
- If the same issue appears many times, flag it once listing all affected files.
- Don't flag what CI catches (compiler errors, linter issues).
- Avoid false positives — verify concerns given the full file context and project configuration (TargetFramework, references, available APIs).
- If Azure DevOps is needed, run each `az devops invoke` as a standalone shell call with literal arguments; do not use variable preambles, chaining, pipes, or redirection.
- Run local Git inspection commands separately; do not chain shell commands or use command substitution. Compare changes with `git diff origin/main...HEAD` when the range is available; otherwise use the GitHub pull request diff.
- **Always submit the review as a COMMENT event.** Never APPROVE or REQUEST_CHANGES — surface issues in the comment body instead.
- Prioritize: bugs > safety > performance > duplication > consistency > documentation. Apply "Adding tests" in `.github/copilot-instructions.md`: request a focused test only after identifying changed behavior or a reproduced bug that existing tests do not cover. Enforce required on-device Debug and Release coverage for changes that alter generated binding code. Do not request tests merely because code changed or flag relevant tests merely because the user did not request them.
- **Post suggestions as inline comments, not just in the summary.** If a suggestion can't be posted inline, omit it.