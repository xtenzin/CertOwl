[English](README.md) | 简体中文

> 英文版为事实源，本文为其维护中的中文译本。

<p align="center">
  <img src="assets/logo/certowl-logo.png" width="128" height="128" alt="CertOwl 徽标" />
</p>

# CertOwl

CertOwl 是一个自托管的 TLS 证书签发与管理工具。它把 ACME（RFC 8555）DNS-01
验证流程全程自动化：登记好域名和云 DNS 凭证之后，CertOwl 负责写入验证 TXT
记录、向 Let's Encrypt 申请证书、落盘保存，并在到期前自动续签——全部通过
Web 页面和 REST API 操作，不需要手动运行命令行。

## 状态

功能已实现，并在维护者自己的环境中运行。尚未发布首个带版本号的公开发布版；
`main` 是稳定分支，`dev` 是集成分支，两者都不是发布工件。

## 能力

- 域名管理，支持单域名与通配符证书。
- 通过云 DNS API 完成 DNS-01 验证。**当前已实现：华为云 DNS。**
  阿里云与腾讯云已在服务商注册表中声明，但尚未实现。
- 经 Let's Encrypt 签发，可切换测试/生产机构（测试机构走完整流程、
  不消耗生产配额）。
- 定时自动续签，带重试处理。
- Web 页面挂载在 `/ui`，REST API 在 `/v1/api`。所有数据接口需要 API 密钥
  （`X-API-Key` 标头或 `Authorization: Bearer`）。
- API 调用行为日志，日志与界面中的密钥均已掩码。
- SQLite 存储；全部运行状态集中在一个数据目录，整目录拷贝即完成备份。
- 仅以 Docker 分发：多阶段镜像、重启策略、日志轮转、容器健康探测、
  宿主端口可配置。

## 环境要求

- 部署：Docker 与 Docker Compose V2。
- 开发：.NET 10 SDK。

## 快速开始

```bash
cd deploy
cp .env.example .env      # 编辑 .env，至少填写 CERTOWL_API_KEY
docker compose up -d --build
```

访问 `http://<主机>:18090/ui`，用 `.env` 里的 API 密钥登录。
配置说明见 `deploy/.env.example` 与 `docs/DEPLOYMENT.md`（英文为事实源，
同目录 `DEPLOYMENT_zh-CN.md` 为中文译本）。

## 需要知道的限制

- 目前只实现了华为云 DNS，其它服务商会在验证阶段失败。
- Web 界面目前仅有简体中文，双语界面（中/英）已在计划中。
- CertOwl 提供的是明文 HTTP。请置于带 TLS 的反向代理之后，或仅限可信内网
  访问；API 密钥等于实例的完全控制权。
- 单实例、SQLite 后端、单一签发机构账户密钥。不要多个实例共用一个数据目录。

## 文档

- `docs/README.md` —— 文档地图与文件约定。
- `docs/DEPLOYMENT.md` —— 部署、备份与共享服务器注意事项。
- `docs/en-US/`、`docs/zh-CN/` —— P1 层仓库管理与 API 规范。

## 贡献、安全、支持

- 提 Pull Request 前请先读 [CONTRIBUTING_zh-CN.md](CONTRIBUTING_zh-CN.md)。
- 漏洞请私下报告——见 [SECURITY_zh-CN.md](SECURITY_zh-CN.md)；
  未修复的漏洞不要开公开 issue。
- 支持渠道及其边界：[SUPPORT.md](SUPPORT.md)（目前仅英文）。
- 社区行为准则：[CODE_OF_CONDUCT_zh-CN.md](CODE_OF_CONDUCT_zh-CN.md)。

## 许可证

CertOwl 采用 [Apache 许可证 2.0](LICENSE)。`NOTICE` 文件必须保留。
"CertOwl" 名称与 Xtenzin 标识不在许可范围内。
