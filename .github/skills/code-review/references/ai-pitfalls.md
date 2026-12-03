# AI Code Generation Pitfalls

Patterns that AI-generated code consistently gets wrong. Always loaded during
reviews.

---

## Common AI Mistakes

| Pattern | What to watch for |
|---------|------------------|
| **Reinventing the wheel** | AI creates new infrastructure instead of using existing utilities. ALWAYS check if a similar utility exists before accepting new wrapper code. This is the most expensive AI pattern — hundreds of lines of plausible code that duplicates what's already there. |
| **Over-engineering** | HttpClient injection "for testability", speculative helper classes, unused overloads. If no caller needs it today, remove it. Also unneeded mechanisms: a new flag on an existing type, an extra lookup (for example, a device serial), or a `cmd.exe` wrapper when a direct call works. |
| **Not doing what was asked** | When the user names a method or approach (for example, skipping a test in C#), use it. If the named API is unavailable, state that and use the supported equivalent. Do not replace it with an unrelated mechanism (for example, a CI YAML change). |
| **Oversized diffs** | Make the smallest change that is easy to revert: when disabling behavior, remove the entry point rather than whole files. A version bump changes only the requested version and its required companion updates. Avoid changing unrelated signatures or files. If API compatibility and callers permit it, prefer a default parameter or overload over editing many call sites. |
| **Unrequested PR state changes** | Do not close, reopen, draft, or undraft a PR unless the user asks. |
| **Warning suppressions** | Do not use `#pragma warning disable` to hide a fixable warning (for example, CS8603); fix the cause. If a suppression is needed to preserve required behavior or compatibility, keep it narrowly scoped and explain why. |
| **Unrequested artifacts** | Workflows, scripts, `.editorconfig`/`Directory.*` files, build-script tests, or build-time-generated files nobody asked for; "simplifications" that add net code. |
| **Unmeasured performance claims** | Perf "improvements" without before/after numbers from the same configuration. |
| **Swallowed errors** | AI catch blocks love to eat exceptions silently. Check EVERY catch block. Also check that exit codes are checked consistently. |
| **Null-forgiving operator (`!`)** | AI sprinkles `!` everywhere to silence nullable warnings. This is banned — use null checks, `IsNullOrEmpty()`, or make types non-nullable. See `csharp-rules.md` for the full NRT rules. |
| **Wrong formatting** | AI generates standard C# formatting (no space before parens). This repo requires Mono style: `Foo ()`, `array [0]`, and tabs, not spaces. Run `git diff --check` and look at the whitespace before each commit. |
| **`string.Empty` and `Array.Empty<T>()`** | AI defaults to these. Use `""` and `[]` instead. |
| **Sloppy structure** | Multiple types in one file, block-scoped namespaces, `#region` directives, classes where records would do. New helpers marked `public` when `internal` suffices. |
| **Docs describe intent not reality** | AI doc comments often describe what the code *should* do, not what it *actually* does. Review doc comments against the implementation. (Postmortem `#59`) |
| **Unused parameters** | AI adds `CancellationToken` parameters but never observes them, or accepts `additionalArgs` as a string and interpolates it into a command. Unused CancellationToken is a broken contract; string args are injection risks. |
| **Confidently wrong domain facts** | AI makes authoritative claims about platform-specific behavior that are wrong (e.g., claiming a deprecated env var is recommended). Always verify domain-specific claims against official docs. |
| **Low-value tests** | Flag duplicates, brittle GC-timing tests, and tests that only assert trivial implementation details or removed code. Preserve meaningful regression and characterization coverage. |
| **Over-mocking** | Prefer meaningful integration coverage when appropriate. Skip only for documented missing prerequisites or unsupported platforms, not failing assertions. |
| **`Debug.WriteLine` for logging** | AI catch blocks often log with `System.Diagnostics.Debug.WriteLine()` or `Console.WriteLine()` — neither integrates with MSBuild or codebase logger patterns. Use the task's logging facilities instead. |
| **Modifying localization files** | AI modifies non-English `.resx` or `.lcl` files. Only the main English resource files should be edited. |
| **`git commit --amend`** | AI uses `--amend` on commits. Always create new commits — the maintainer will squash as needed. |
| **Commit messages omit non-obvious choices** | Behavioral decisions ("styleable arrays are cached, not copied per-access") and known limitations ("this leaks N bytes on Android 9") belong in the commit message. (Postmortem `#13`, `#69`) |
| **Typos in user-visible strings** | Users copy-paste error messages into bug reports. Get them right. (Postmortem `#61`) |
| **Filler words in docs** | "So" at the start of a sentence adds nothing. Be direct. (Postmortem `#71`) |
| **Ignoring trimmer/AOT** | AI uses `Type.GetType()`, `Activator.CreateInstance()`, or reflection APIs without `[DynamicallyAccessedMembers]` annotations. These break silently under trimming and NativeAOT. Prefer direct type references or typemap lookups; use `[UnconditionalSuppressMessage]` (not `#pragma`) when a suppression is genuinely required. |
