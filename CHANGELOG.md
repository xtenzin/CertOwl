English | [简体中文](CHANGELOG_zh-CN.md)

# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project
adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.1.0] - 2026-12-04

### Added

- Core functionality: domain management, DNS-01 certificate issuance through
  Let's Encrypt (Huawei Cloud DNS provider), scheduled renewal, web UI and
  REST API with API-key authentication, activity logging with key masking.
- Docker deployment assets: multi-stage build, healthcheck, log rotation,
  configurable `HOST_PORT` and `CONTAINER_NAME`.
- Open-source governance files at the repository root: `LICENSE` (Apache-2.0),
  `NOTICE`, `README`, `CONTRIBUTING`, `SECURITY`, `CODE_OF_CONDUCT`,
  `SUPPORT`, `.editorconfig`, with maintained `*_zh-CN` translations.
- GitHub collaboration and automation under `.github/`: CI workflow (build,
  format check, tests), a `publish-image` workflow that builds, smoke-tests and
  pushes the container image to `ghcr.io` on `v*` tags, issue and pull request
  templates, and a Dependabot configuration.
- Bilingual web UI (Simplified Chinese / English): the language follows the
  browser (`zh-*` → Chinese, everything else → English) and can be switched
  manually; the choice is kept in the browser. Page text, validation messages,
  status badges, provider labels and DNS check report wording are all
  localized client-side.
- API error messages carry fine-grained, reason-level RCODEs with
  machine-readable args (e.g. `data.field`), and the web UI now shows
  localized error wording for known codes; unknown codes fall back to the
  raw English text. Code list: `src/CertOwl/Services/Rcodes.cs`.
- Branding: repository logo (`assets/logo/` SVG source and PNG export), favicon,
  logo header in both READMEs, an ASCII owl console banner printed at startup
  (wordmark over the owl plus a version line), and a UI theme recoloring the
  interface with the logo's navy palette (`wwwroot/css/site.css`).

### Changed

- Code comments and diagnostic log messages across `src/` and `tests/` are now
  English (project baseline: code in English, documents bilingual).
- **Breaking (API shape):** the DNS check report API now returns business codes
  plus machine-readable args instead of human-readable wording. `title`/`note`
  are replaced by `code`/`args`; each step's `name`/`detail`/`hint` is replaced
  by `code`/`status`/`args` (provider errors arrive as `args.errorCode` plus
  their own args). The web UI translates the codes; external API clients must
  map codes to wording themselves. Code list: `src/CertOwl/Services/DnsCheckModels.cs`.
- Provider display names from `/v1/api/dnsproviders` are now English
  (`Huawei Cloud` …); localized provider labels live in the UI.
- `docs/DEPLOYMENT.md` became the English source of truth with a maintained
  `docs/DEPLOYMENT_zh-CN.md` translation; internal test-server specifics were
  removed from public docs.
- The downloaded certificate ZIP now ships a bilingual `README.md` (English
  section first, zh-CN second) and `ssl.conf` comments in both languages.
- The coarse RCODEs `NOT_FOUND` and `VALIDATION_ERROR` were never registered
  and carried no stability promise; they are no longer emitted, replaced by
  the reason-level codes above.

### Notes

- Versioning started with v0.1.0 (2026-12-04, first public release). No
  backward-compatibility commitment applies before 1.0.

[Unreleased]: https://github.com/xtenzin/CertOwl/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/xtenzin/CertOwl/compare/4b26205...v0.1.0
