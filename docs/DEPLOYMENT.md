[English](DEPLOYMENT.md) | [简体中文](DEPLOYMENT_zh-CN.md)

# CertOwl deployment guide

Only Docker images are published (P2-02 rule 18). Deployment assets live in the repository's `deploy/` directory.

## Requirements

- Docker and Docker Compose V2 (the compose file uses the version-key-less format)
- At least 512 MB memory and 1 GB disk

## Layout

```
deploy/
├── Dockerfile                # multi-stage build (.NET 10 SDK build → aspnet runtime)
├── docker-compose.yml        # service definition: restart policy, log rotation, healthcheck, relative-path bind mounts
├── docker-compose_zh-CN.yml  # Chinese annotated copy of the compose file (identical configuration)
├── .env.example              # environment variable template (copy to .env and fill in real values)
├── .env.example_zh-CN        # Chinese annotated copy of the env sample (identical variables)
├── .env                      # real secrets, never committed
└── data/                     # runtime data, bind-mounted to /data in the container, never committed
```

`data/` holds: the SQLite database `certowl.db`, the issuance authority account key `issuance-account.key`, and the certificate directory `certs/`.
Backing up or migrating is a whole-directory copy.

## Deploying

```bash
cd deploy
cp .env.example .env        # edit .env; CERTOWL_API_KEY is required
docker compose up -d --build
```

Then open `http://<host>:18090/ui` and log in with the `CERTOWL_API_KEY` from `.env`.

## Configuration (.env / environment variables)

| Variable | Purpose | Default |
| --- | --- | --- |
| `CERTOWL_API_KEY` | Required. API/UI login key(s); comma-separated for several. compose fails with an error when unset | none |
| `CERTOWL_CREDENTIAL_KEY` | Required. Base64 of a random 16-byte middle key segment; together with the random per-record prefix/suffix stored beside the ciphertext it forms the 32-byte AES-256 key that encrypts DNS credential secrets at rest. The app refuses to start when unset. Generate with `openssl rand -base64 16`. Losing the key makes stored secrets unrecoverable (re-enter the cloud credentials); changing it makes existing ciphertext undecryptable — keep a backup together with `.env` | none |
| `STAGING_CA` | One-time upgrade input (since the per-domain issuer selection, no longer a runtime item): when upgrading an existing database it decides which authority the domains created before the issuer field existed are bound to — `true` the Let's Encrypt staging authority (certs not trusted by browsers, no production quota consumed), `false` production. The example defaults to `true`; production upgrades must explicitly set `false`. Inert after the first upgrade start | `false` (compose fallback) |
| `DNS_PROPAGATION_SECONDS` | Seconds to wait after the DNS TXT record is written | `20` |
| `CONTAINER_NAME` | Container name; on shared servers include an account tag for parallel deployments | `certowl` |
| `HOST_PORT` | Host port published by the container (the container itself always listens on 80) | `18090` |
| `BUILD_HTTP_PROXY` | Only when the build machine cannot reach NuGet/Docker Hub directly; applies to the image build stage only, never to runtime | empty |

Fixed inside the container: `Database__ConnectionString=Data Source=/data/certowl.db`,
`Issuance__AccountKeyPath=/data/issuance-account.key`, `Issuance__CertDirRoot=/data/certs`.
Change the port through `HOST_PORT` in `.env`; to change mount paths, edit `docker-compose.yml` directly.

## Ports and data

- Port mapping `${HOST_PORT}:80`: the host port is configured via `.env`, default 18090; the container listens on 80.
- Data uses a relative-path bind mount `./data:/data`, saved with the whole `deploy/` directory; no named volumes.
- Restart policy `unless-stopped`; logging via the `local` driver with `max-file=3` and `max-size=10m`.
- Healthcheck: every 30 seconds the container `curl`s the anonymous page `/ui/Index` (authentication covers `/v1/api` only),
  with a 20-second start period; `curl` is installed by the Dockerfile runtime layer (the aspnet base image does not ship it).

## Backup

Stop writes and archive the whole `deploy/data/` directory (SQLite runs in rollback-journal mode, no WAL leftovers):

```bash
tar czf certowl-data-backup.tar.gz -C deploy data
```

## Shared test servers

On shared/staging servers, give each deployment its own directory
`/data/docker/services/{account}/certowl/{task-tag}/` with its own compose file and `.env`.
In `.env`, set `CONTAINER_NAME` to a name tagged with the account and `HOST_PORT` to a free port, and check
port usage before starting. On test servers select the staging issuer per domain (or upgrade with
`STAGING_CA=true` once): only the staging authority is used, so no Let's Encrypt production quota is
consumed. Never put secrets in the repository or in command-line arguments.
