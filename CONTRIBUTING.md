English | [简体中文](CONTRIBUTING_zh-CN.md)

# Contributing to CertOwl

Thanks for your interest. This project is maintained by a small team; please
read this guide before opening a pull request.

## What we accept

- Bug fixes with a reproducible report or a linked issue.
- Features that fit the project's scope (see README). For anything larger,
  open an issue first and wait for a maintainer's go-ahead before coding.
- Documentation fixes, including translations.

Provider integrations (DNS vendors) are on the roadmap; if you plan to add
one, say so in an issue first so the interface contract can be reviewed early.

## Reporting issues

For bugs, include:

- Version or commit, and how you deployed (Docker image tag / branch).
- Your environment: OS, Docker version, and which DNS provider you use.
- Exact steps to reproduce, expected result, and actual result.
- Relevant container logs (mask your API keys and cloud credentials first).

For security issues, never open a public issue — see [SECURITY.md](SECURITY.md).

## Development environment

- .NET 10 SDK.
- The solution file is `CertOwl.slnx` at the repository root.
- Source lives in `src/CertOwl/`, tests in `tests/CertOwl.Tests/`.

Before submitting, run all three of these from the repository root and make
sure they pass:

```bash
dotnet build
dotnet format --verify-no-changes
dotnet test
```

CI is not configured yet, so these checks are how every change is gated.

## Branches and pull requests

1. Fork the repository and create a topic branch from `dev`.
2. Keep each pull request small and focused on one thing.
3. Open the pull request against `dev` (`main` is release-only and direct
   PRs to it are not accepted).
4. The PR description should state: what changes, why, how it was tested,
   and any configuration or schema impact.
5. A maintainer reviews and performs the merge. Passing build, format and
   tests is a hard requirement; so is that the change does not break the
   deployment described in `docs/DEPLOYMENT.md`.

## Commit conventions

- One commit does one thing; do not mix unrelated changes.
- Subject format: `type(scope): summary` (for example `fix(dns): retry TXT
  lookup on throttled responses`). Common types: `feat`, `fix`, `docs`,
  `refactor`, `test`, `chore`.
- English is preferred for new commits and code comments.

## Code and documentation conventions

- Formatting follows `.editorconfig`; repository-wide coding standards are in
  `docs/en-US/P1-01-repository-management-and-development-guidelines.md`.
- JSON API field names are `snake_case` regardless of internal naming.
- Governance and documentation files here are bilingual: English files are
  the source of truth, and `*_zh-CN.md` files are maintained translations.
  A substantial change to an English file must update its translation in the
  same pull request.

## Never commit secrets

No API keys, cloud credentials, TLS private keys, or certificate material in
the repository, test fixtures, or logs. Runtime data lives under `deploy/data/`
which is excluded from Git.

## Copyright and licensing

Contributions are accepted under the project's Apache License 2.0. You assert
that you have the right to contribute the code and that it is original or
properly authorized. The `NOTICE` file and project name policy must be kept
as they are.
