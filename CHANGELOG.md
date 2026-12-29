English | [简体中文](CHANGELOG_zh-CN.md)

# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project
adheres to [Semantic Versioning](https://semver.org/).

## [0.5.0] - 2026-12-29

### Added

- **Webhook notifications**: event-driven HTTP delivery of certificate lifecycle
  and DDNS outcomes to external endpoints. Eight event types (certificate
  expiring/issued/issue-failed/renewed/renewal-failed, DDNS updated/update
  failed, IP source consecutive fetch failure), per-config event subscriptions,
  optional HMAC-SHA256 request signing (`X-CertOwl-Timestamp` +
  `X-CertOwl-Signature`), and retry with backoff (three attempts at 1/5/15
  minutes). Expiring certificates are notified once per tier (three descending
  day thresholds, editable from the UI); delivery failures only ever land in
  the activity log and never block the main flow. Webhook signing secrets are
  stored encrypted at rest with the same self-contained AES-256-GCM scheme as
  DNS credential secrets. Non-http(s) delivery URLs are rejected at write time
  (`[RCODE:WEBHOOK_URL_INVALID]`).
- **Activity log retention**: a configurable retention period (0 means
  unlimited) stored in the settings table, a daily cleanup pass at 03:00 UTC,
  and an on-demand "clean up now" action; both the retention value and the
  immediate cleanup are exposed in the UI and under
  `POST /v1/api/activity-logs/cleanup`.
- System settings API (`GET/PUT /v1/api/settings`) and webhook configuration
  API (`/v1/api/webhook-configs`), with full bilingual UI pages.
- **Modular architecture**: the codebase is split into `CertOwl.Core` (models,
  DTOs, capability abstractions, platform registry), three cloud-platform
  implementation libraries (Alibaba Cloud, Tencent Cloud, Huawei Cloud) and a
  Let's Encrypt issuer library. Each implementation library registers behind
  the core registry and ships its own test project with vendor APIs faked;
  adding a cloud platform or an issuer no longer touches the main project.
  Entity model properties are `virtual` so downstream layers can extend them.
- Certificate issuer is selected per domain (production or staging Let's
  Encrypt), bound once at startup for existing rows.

### Changed

- **Corrective (wire protocol):** all API route segments are now lowercase
  kebab-case (`/v1/api/dns-auth-configs`, `/v1/api/webhook-configs`, …),
  completing the P1 wire-protocol unification. The old PascalCase segments were
  never a stable contract; documentation (P2-05) and code now agree.
- Activity log and webhook event names follow the uppercase wire-enum
  convention; database values stay lowercase.

### Fixed

- IP source snapshot state (last fetch time, latest IP, last error) is exposed
  on the list API and UI, and webhook delivery no longer duplicates or drops
  notifications across restarts (dedup state persists in the settings table).

## [0.4.1] - 2026-12-28

### Added

- Public IP sources now record the state of their last fetch: the time of the last real
  fetch, the latest successfully parsed IP, and the reason of the last failure (cleared
  after a success). The list page shows the last fetch time and the latest IP with the
  failure reason attached, and the API returns `last_fetched_at`, `last_ip` and
  `last_error_message` on every source.
- Testing a saved IP source (`POST /v1/api/ip-sources/test` with an optional `id`)
  refreshes that source's snapshot; testing an unsaved configuration still touches no record.
- DDNS records carry a last-run heartbeat: every scheduled check refreshes `last_run_at`,
  including runs that skipped because the IP did not change. The record list shows the
  column and the API returns the field.

### Changed

- Automatic DDNS runs no longer write activity logs when they skip because the IP did not
  change; failures, manual runs and real cloud writes are still logged, keeping the
  activity log readable on frequent schedules.
- A successful IP source fetch is reused per source for 5 seconds and concurrent runs merge
  into one real request, so several DDNS records sharing one source no longer multiply the
  show-IP calls; failures and empty results are never reused.

### Fixed

- Web UI timestamps are now shown in the browser's local timezone instead of raw UTC, so
  displayed times match the reader's clock; storage and the API stay UTC.

## [0.4.0] - 2026-12-28

### Added

- DDNS: cloud DNS records that follow your current public IP. A record binds one
  domain name to one DNS credential config and one public IP source, refreshes
  on its own interval (lower bound 10 seconds, default 600) or on demand with an
  explicit overwrite option, and compares against a local IP cache so unchanged
  addresses skip the cloud call.
- Public IP sources: managed show-IP fetch configurations (`url` provider) with
  two parse rules — plain IP body or smart extraction of the first valid IP from
  text — plus a one-click test action, at `/ui/IpSources` and
  `POST /v1/api/ip-sources/test`.
- DDNS records carry an optional description that is synced to the cloud record
  where the provider supports it (Huawei Cloud record-set description, Tencent
  Cloud DNSPod Remark); both are truncated to a unified 48-character cap, and
  Alibaba Cloud DNS records carry no description and stay untouched.
- New web pages `/ui/Ddns` and `/ui/IpSources` with full Simplified Chinese and
  English locales, and REST APIs under `/v1/api/ddns-records` and
  `/v1/api/ip-sources`.
- Activity logs can now be associated with DDNS records and public IP sources in
  addition to domains, certificates and DNS credential configs.

## [0.3.2] - 2026-12-26

### Security

- DNS credential Access Key Secrets are now stored encrypted at rest using a self-contained
  AES-256-GCM scheme: a 32-byte per-record data key assembled from a random 8-byte prefix and a
  random 8-byte suffix that travel with the ciphertext (`v1.` storage format) plus a fixed
  16-byte middle segment injected via the `Security__CredentialKey` / `CERTOWL_CREDENTIAL_KEY`
  configuration. Neither the database alone nor the configuration alone can decrypt a secret.
  The app refuses to start when the key is unset; plaintext secrets written by earlier versions
  are migrated to the encrypted form on first startup. Access Key IDs are not secret and stay
  in the clear. Deployments must generate a key (`openssl rand -base64 16`) and keep it backed
  up: losing it makes stored secrets unrecoverable, changing it makes existing ciphertext
  undecryptable.

## [0.3.1] - 2026-12-26

### Added

- Certificate hosting sync and CDN HTTPS update can now target several DNS
  credential configs in one call: `POST /v1/api/certificates/{id}/sync` and
  `POST /v1/api/certificates/{id}/cdn-update` accept an optional
  `dns_config_ids` body and run the action once per config, answering with a
  list of step reports (a single target keeps the historical object shape).
  Without a body the domain's bound credential is used, as before.
- The certificate page's sync and CDN buttons now open a target picker: the
  credential bound to the domain is preselected and credentials of other
  platforms can be checked to act on several clouds at once.

### Changed

- **Corrective (wire protocol):** all JSON request and response field names now
  follow the snake_case wire convention mandated by the P1 standards (e.g.
  `providerType` becomes `provider_type`, `dnsAuthConfigId` becomes
  `dns_auth_config_id`, the sync request body field becomes `dns_config_ids`).
  .NET member names are unchanged; the mapping happens at serialization. The
  P2-05 API definition was corrected to match. Callers of the public API must
  adopt the snake_case names.
- **Corrective (wire protocol):** check-report `args` dictionary keys now also
  follow the snake_case wire convention (e.g. `configName` becomes
  `config_name`, `errorDetail` becomes `error_detail`). Vendor SDK keys and
  vendor request parameters are untouched; the UI's i18n templates and
  `api.js` reads were updated in the same change. P2-05-CE03 was corrected
  accordingly.

## [0.3.0] - 2026-12-24

### Added

- Multi-cloud coverage: Alibaba Cloud (Cloud DNS, CAS certificate hosting,
  CDN) and Tencent Cloud (DNSPod, SSL certificates, CDN) are now fully
  implemented alongside Huawei Cloud. DNS-01 issuance, sync-to-hosting and
  CDN HTTPS certificate update all work on the three vendors, each built on
  its official SDK; the vendor-facing contract (TXT record management,
  hosting sync, CDN binding) is unchanged.
- Per-provider grant guides in the DNS credential form, alongside the
  existing Huawei Cloud one: paste-ready RAM (Alibaba Cloud) and CAM
  (Tencent Cloud) custom policy JSON templates, split by feature (DNS
  required, hosting, CDN) with all-domain / single-domain scope tabs, each
  carrying the Name and Description values to fill into the policy form.
- i18n resource files: all web UI wording now lives in per-language JSON
  resources (`wwwroot/i18n/zh-CN.json`, `wwwroot/i18n/en-US.json`) that `api.js`
  loads at startup; no bilingual literals remain embedded in pages or
  scripts. Adding a language is adding one resource file.

### Changed

- The credential Region field is required only for Huawei Cloud; Alibaba
  Cloud and Tencent Cloud services sit on central endpoints
  (alidns/cas/cdn.aliyuncs.com, dnspod/sslv2/cdn.tencentcloudapi.com), so
  the region stays empty for them.
- Alibaba Cloud CAS offers no update-certificate operation and rejects
  duplicate certificate names, so hosting sync now replaces an existing
  same-name certificate before importing the new one; Huawei Cloud and
  Tencent Cloud keep their previous behavior.

## [0.2.0] - 2026-12-04

### Added

- Certificate hosting sync: issued and renewed certificates (full chain +
  key) can be pushed to a cloud certificate hosting service (first
  implementation: Huawei Cloud SCM; the feature itself is not locked to a
  vendor). CertOwl keeps stable per-domain hosted names, imports full
  chains, and deletes superseded versions. The certificates page shows a
  sync button with a bilingual per-step report; a successful renewal
  syncs to hosting automatically (a hosting failure never fails the
  renewal).
- CDN HTTPS certificate update: bind the hosted certificate to CDN
  accelerated domains (first implementation: Huawei Cloud CDN). Discovery
  lists every accelerated domain (HTTPS-off domains included), matching is
  by certificate coverage (single domains exact; wildcards cover the apex
  and single-level subdomains), and binding runs per domain carrying
  `scm_certificate_id`. Renewals never auto-push to CDN — that is
  production traffic; a human triggers it from the certificates page.
- Pagination on every web UI list: 10 entries per page by default,
  switchable to 15/30/50/100 and remembered per list. List APIs page
  opt-in: with no parameters they return the full list (existing callers
  are unaffected); a `page_size` outside the allowed set falls back to 10.
- Footer on every page (sign-in included): "Powered by CertOwl
  v{version} · Apache-2.0"; the program version is now declared in the
  project file. Login page: taller card, brand gradient background,
  sticky footer.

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

[0.1.0]: https://github.com/xtenzin/CertOwl/compare/4b26205...v0.1.0
[0.2.0]: https://github.com/xtenzin/CertOwl/compare/v0.1.0...v0.2.0
[0.3.0]: https://github.com/xtenzin/CertOwl/compare/v0.2.0...v0.3.0
[0.3.1]: https://github.com/xtenzin/CertOwl/compare/v0.3.0...v0.3.1
[0.3.2]: https://github.com/xtenzin/CertOwl/compare/v0.3.1...v0.3.2
[0.4.0]: https://github.com/xtenzin/CertOwl/compare/v0.3.2...v0.4.0
[0.5.0]: https://github.com/xtenzin/CertOwl/compare/v0.4.1...v0.5.0
