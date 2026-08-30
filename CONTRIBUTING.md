# Contributing

Use .NET SDK 10.0.400 and run `dotnet build MpcOrderManager.slnx` plus
`dotnet test MpcOrderManager.slnx` before submitting changes. Keep Models and Services UI-free
because they are compiled by `MpcOrderManager.Core`.

Set `MPCFILL_TEST_CORPUS` to a local directory of real order XML files to run corpus coverage; those tests otherwise skip.

## Branches and pull requests

Create a short-lived branch using `feat/`, `fix/`, `docs/`, or `chore/` followed by a brief
kebab-case description. Normal changes should go through a pull request and be squash-merged.
Local work-in-progress commits can use any message style; only the pull request title, which becomes
the squash commit, must use Conventional Commits.

Examples:

- `feat(search): add source presets`
- `fix(export): preserve custom cardbacks`
- `docs: clarify portable installation`
- `feat!: change the project format`

Allowed types are `feat`, `fix`, `perf`, `refactor`, `docs`, `test`, `build`, `ci`, `chore`, and
`revert`. Use `feat` for a user-facing capability, `fix` for a bug fix, and `perf` for a measurable
performance improvement. Add `!` before the colon for a breaking change. CI validates this format
on pull requests; there is deliberately no local commit hook.

## Changelog and releases

Do not edit `CHANGELOG.md` in normal feature branches. Release Please reads squash commits on
`main`, maintains a single release pull request, updates `CHANGELOG.md` and `version.txt`, and
chooses the next semantic version. Features bump the minor version, fixes and performance work bump
the patch version, and breaking changes bump the minor version while the project remains below 1.0.

Merge the automated release pull request when the accumulated changes are ready to ship. The
release workflow creates a draft GitHub Release, rebuilds and tests the released revision, produces
the x64 and ARM64 setup/portable artifacts, verifies them, and publishes the release only after all
steps succeed. Users update manually from GitHub Releases.

The first automated release is `v0.1.0`. Before merging that first release pull request, expand its
generated changelog section once with the existing application capabilities summarized in
`CHANGELOG.md`. Later releases require no hand-written changelog entries.

Repository administrators should enable squash merging and allow GitHub Actions to create pull
requests. Release Please intentionally uses the repository `GITHUB_TOKEN`; no personal access token
is required.
