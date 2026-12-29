English | [简体中文](README_zh-CN.md)

<p align="center">
  <img src="assets/logo/certowl-logo.png" width="128" height="128" alt="CertOwl logo" />
</p>

# CertOwl

<p align="center">
  <a href="https://github.com/xtenzin/CertOwl/releases"><img src="https://img.shields.io/github/v/release/xtenzin/CertOwl?style=flat-square" alt="Release" /></a>
  <a href="https://github.com/xtenzin/CertOwl/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/xtenzin/CertOwl/ci.yml?branch=dev&style=flat-square" alt="CI" /></a>
  <a href="https://github.com/xtenzin?tab=packages"><img src="https://img.shields.io/badge/image-ghcr.io%2Fxtenzin%2Fcertowl-2496ED?style=flat-square&logo=docker&logoColor=white" alt="Container image" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue?style=flat-square" alt="License: Apache-2.0" /></a>
</p>

CertOwl is a self-hosted tool for issuing and managing TLS certificates. It
automates the whole ACME (RFC 8555) DNS-01 flow: you register your domains and
cloud DNS credentials once, and CertOwl writes the validation TXT records,
obtains the certificate from Let's Encrypt, stores it on disk, and renews it
before it expires — through a web UI and a REST API, with no command-line runs.

## Status

Released: **v0.4.0** (2026-12-28), running in the maintainers' own environment.
`main` is the stable branch (cut at releases), `dev` the integration branch.
Container images are published to `ghcr.io/xtenzin/certowl` on every release tag.

## Quick start (prebuilt image)

A prebuilt image is published at `ghcr.io/xtenzin/certowl`:

```bash
docker run -d --name certowl \
  -e CERTOWL_API_KEY=change-me \
  -v ./data:/data \
  -p 18090:80 \
  ghcr.io/xtenzin/certowl:latest
```

Open `http://localhost:18090/ui` and sign in with the API key. Certificates,
the ACME account key and the SQLite database all live in the `./data` volume.
The certificate issuer (Let's Encrypt production or staging) is selected per
domain in the UI; when upgrading an existing database, set
`-e Issuance__Staging=true|false` once so the domains created before the issuer
selection existed are bound to the matching authority.
For compose-based deployment and every configuration option see
[`deploy/`](deploy/) and [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md).

## Features

- Domain management for single-domain and wildcard certificates.
- DNS-01 validation through cloud DNS APIs. **Providers: Huawei Cloud,
  Alibaba Cloud, Tencent Cloud**, each built on its official SDK.
- Issuance through Let's Encrypt, with the issuer selected per domain:
  production or staging (staging validates the full flow without consuming
  production quota).
- Scheduled automatic renewal with retry handling.
- Push certificates to cloud certificate hosting (Huawei Cloud SCM, Alibaba
  Cloud CAS, Tencent Cloud SSL) and update CDN accelerated-domain HTTPS
  certificates (Huawei Cloud, Alibaba Cloud and Tencent Cloud CDN). Renewals
  sync hosting automatically; pushing to CDN stays a human-triggered
  one-click action.
- **DDNS**: keep cloud DNS records pointed at your current public IP. Each
  record binds one domain name to one DNS credential config and one public IP
  source, refreshes on its own interval or on demand, and carries an optional
  description that is synced to the cloud record where the provider supports it.
- **Public IP sources**: managed show-IP fetch configurations (plain IP body or
  smart extraction from text) with a one-click test, feeding the DDNS records.
- Paginated lists: 10 entries per page by default, switchable to
  10/15/30/50/100.
- Web UI served at `/ui`, REST API under `/v1/api`. All data endpoints require
  an API key (`X-API-Key` header or `Authorization: Bearer`).
- **Webhook notifications**: certificate lifecycle and DDNS outcomes pushed
  to external endpoints with optional HMAC signing and retry; expiring
  certificates are notified once per tier.
- **Activity log retention**: configurable retention period with a daily
  cleanup pass and an on-demand cleanup action.
- **Modular architecture**: `CertOwl.Core` plus separate cloud-platform and
  issuer implementation libraries, each registering behind the core registry
  with its own tests; new providers do not touch the main project.
- Activity logging of API calls with API-key masking in logs and UI.
- SQLite storage; the whole runtime state lives in one data directory that can
  be backed up by copying it.
- Docker-only distribution: multi-stage image, restart policy, log rotation,
  container healthcheck, configurable host port.

## Screenshots

The screenshots below come from a demo instance populated with fictional data.

![Dashboard](assets/screenshots/en-dashboard.png)

![Certificates](assets/screenshots/en-certificates.png)

![DNS configurations](assets/screenshots/en-dns-configs.png)

![DDNS records](assets/screenshots/en-ddns.png)

![Public IP sources](assets/screenshots/en-ip-sources.png)

## Requirements

- Deployment: Docker and Docker Compose V2.
- Development: .NET 10 SDK.

## Quick start (Docker Compose)

```bash
cd deploy
cp .env.example .env      # edit .env, at minimum set CERTOWL_API_KEY
docker compose up -d --build
```

Open `http://<host>:18090/ui` and sign in with the API key from `.env`.
Configuration reference: `deploy/.env.example` and `docs/DEPLOYMENT.md`
(with a maintained Simplified Chinese translation,
`docs/DEPLOYMENT_zh-CN.md`).

## Limitations you should know

- CertOwl serves plain HTTP. Put it behind a reverse proxy with TLS, or keep
  it on a trusted network. The API key grants full control of the instance.
- Single instance, SQLite backend, one issuance account key. Do not run
  multiple instances against one data directory.

## Documentation

- `docs/README.md` — documentation map and file conventions.
- `docs/DEPLOYMENT.md` — deployment, backup, and shared-server notes.
- `docs/en-US/`, `docs/zh-CN/` — the P1 repository and API standards.

## Contributing, security, support

- Read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a pull request.
- Report vulnerabilities privately — see [SECURITY.md](SECURITY.md). Do not
  open a public issue for an unfixed vulnerability.
- Support channels and their limits: [SUPPORT.md](SUPPORT.md).
- Community conduct: [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md).

## License

CertOwl is licensed under the [Apache License 2.0](LICENSE). The `NOTICE` file
must be preserved. The "CertOwl" name and Xtenzin marks are not licensed for
reuse.
