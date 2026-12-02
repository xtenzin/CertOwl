English | [简体中文](SECURITY_zh-CN.md)

# Security Policy

## Reporting a vulnerability

**Do not report security vulnerabilities in a public issue.**

Preferred channel: this repository's **Security → Report a vulnerability**
(GitHub private vulnerability reporting). Only maintainers can see the report.

If that feature is unavailable, open an issue **without any technical detail**
stating that you need a private channel to report a security issue, and a
maintainer will arrange contact.

## What to include

- Affected version or commit.
- Vulnerability class and impact (for example: authentication bypass on
  `/v1/api`, credential leakage in logs, path traversal in certificate
  storage, DNS credential exposure).
- Minimal reproduction steps.
- The consequence you believe is achievable.
- A suggested fix direction, if you have one.

## Supported versions

No versioned release has been published yet. Until the first release there is
no security-update commitment; reports are still handled as described below.
After the first release, this file will list the supported version lines.

## Process

1. A maintainer acknowledges the report privately as soon as practical
   (best effort, no fixed SLA).
2. The issue is investigated and fixed in a private branch; no public
   discussion until a fix is available.
3. Once fixed, a release and a security advisory describe the impact and
   the mitigation.

## Notes for deployers

These points are part of the security posture of a CertOwl deployment:

- **The API key is full administrative control.** Anyone holding it can
  issue certificates, read configuration, and manage domains. Treat it like
  a root password; the activity log masks keys but does not replace access
  control.
- **Do not expose the HTTP endpoint directly to the public internet.** Put
  CertOwl behind a reverse proxy with TLS, or restrict it to a trusted
  network.
- **Protect the data directory.** `deploy/data/` contains the SQLite
  database, the issuance account key, and issued certificates. Restrict
  filesystem permissions and keep backups private.
- **Keep cloud DNS credentials minimal.** Grant only the DNS record
  permissions CertOwl actually uses (for Huawei Cloud: zone list plus
  recordset list/create/update/delete).
- **Use the staging CA for testing** (`STAGING_CA=true`) so experiments
  cannot burn production issuance quota.
