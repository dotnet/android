# Repository instructions

If not already loaded, read and follow [`.github/copilot-instructions.md`](.github/copilot-instructions.md), the complete repository guidance.

## Skills

When a task matches a skill that is not already loaded, read and follow `.github/skills/<name>/SKILL.md`. When you add, rename, or remove a skill, update this list:

- `address-review`: PR review comments
- `agentic-workflows`: GitHub Agentic Workflows
- `android-devices`: Android device tests and experiments
- `azdo-build-investigator`: Azure DevOps build failures
- `backport`: backports to release branches
- `bind-android-api`: preview Android API bindings
- `ci-status`: PR CI status
- `code-review`: code and PR reviews
- `finish`: preparing a change for a PR
- `flaky-tests`: flaky tests
- `gh-stack`: stacked PRs
- `local-build`: local SDK builds
- `perf-measurement`: performance measurements
- `pull-request`: PR descriptions and commit messages
- `tests`: finding and running tests
- `update-androidsdk-packages`: Android SDK package pins
- `update-tpn`: third-party notices

## Scoped instructions

If not already loaded, read the matching file before you change files in its scope. The `applyTo` front matter of each `.github/instructions` file lists its exact paths.

- [`gradle.instructions.md`](.github/instructions/gradle.instructions.md): Gradle files
- [`java-interop.instructions.md`](.github/instructions/java-interop.instructions.md): Java.Interop, generator, class-parse, bytecode tools, and their tests
- [`msbuild.instructions.md`](.github/instructions/msbuild.instructions.md): MSBuild project, `.props`, and `.targets` files
- [`eng/common/AGENTS.md`](eng/common/AGENTS.md): `eng/common/`
