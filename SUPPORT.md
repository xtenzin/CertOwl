# Support

This document explains where to get help, and what we **do not** promise.

## Channels

| Channel | Use |
|---|---|
| GitHub Issues | Bug reports, feature proposals, documentation errors |
| `docs/DEPLOYMENT.md` | Deployment, configuration, backup, and shared-server notes (English, with a zh-CN translation) |
| `SECURITY.md` | Private vulnerability reporting — never use public issues for this |

## What we do not promise

- **No fixed response time.** This is a small open-source project; maintainers
  do their best, but no SLA applies.
- **No free technical support.** Issues are a collaboration channel, not a
  ticket queue.
- **No backward compatibility before 1.0.** API, configuration, and data model
  may change between releases.
- **No deployment or operations service.** Deployment, capacity planning,
  TLS termination, and backups are the deployer's responsibility.

## Before asking

1. Read `docs/DEPLOYMENT.md` and `deploy/.env.example` — most setup questions
   are answered there.
2. Check the container status and logs (`docker compose ps`,
   `docker compose logs certowl`) and mask any secrets before pasting.
3. Reproduce against the current `dev` branch if you can; the fix may already
   exist.

## Commercial support

No commercial support offering exists at this time.
