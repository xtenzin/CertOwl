[English](README.md) | 简体中文

> 英文版为事实源，本文为其维护中的中文译本。

<p align="center">
  <img src="assets/logo/certowl-logo.png" width="128" height="128" alt="CertOwl 徽标" />
</p>

# CertOwl

<p align="center">
  <a href="https://github.com/xtenzin/CertOwl/releases"><img src="https://img.shields.io/github/v/release/xtenzin/CertOwl?style=flat-square" alt="Release" /></a>
  <a href="https://github.com/xtenzin/CertOwl/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/xtenzin/CertOwl/ci.yml?branch=dev&style=flat-square" alt="CI" /></a>
  <a href="https://github.com/xtenzin?tab=packages"><img src="https://img.shields.io/badge/image-ghcr.io%2Fxtenzin%2Fcertowl-2496ED?style=flat-square&logo=docker&logoColor=white" alt="Container image" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue?style=flat-square" alt="许可证：Apache-2.0" /></a>
</p>

CertOwl 是一个自托管的 TLS 证书签发与管理工具。它把 ACME（RFC 8555）DNS-01
验证流程全程自动化：登记好域名和云 DNS 凭证之后，CertOwl 负责写入验证 TXT
记录、向 Let's Encrypt 申请证书、落盘保存，并在到期前自动续签——全部通过
Web 页面和 REST API 操作，不需要手动运行命令行。

## 状态

已发布：**v0.4.0**（2026-12-28），在维护者自己的环境中持续运行。`main` 是
稳定分支（发布时切出），`dev` 是集成分支。容器镜像随每个发布标签发布在
`ghcr.io/xtenzin/certowl`。

## 快速开始（预构建镜像）

预构建镜像发布在 `ghcr.io/xtenzin/certowl`：

```bash
docker run -d --name certowl \
  -e CERTOWL_API_KEY=换成你自己的密钥 \
  -v ./data:/data \
  -p 18090:80 \
  ghcr.io/xtenzin/certowl:latest
```

打开 `http://localhost:18090/ui`，用 API KEY 登录。证书、ACME 账户密钥与
SQLite 数据库都存放在 `./data` 卷中。签发机构（Let's Encrypt 生产/测试）
在界面上按域名选择；升级存量数据库时，一次性设置
`-e Issuance__Staging=true|false`，把签发方字段出现之前创建的域名绑定到
对应机构。compose 部署
与全部配置项见 [`deploy/`](deploy/) 与
[`docs/DEPLOYMENT_zh-CN.md`](docs/DEPLOYMENT_zh-CN.md)。

## 能力

- 域名管理，支持单域名与通配符证书。
- 通过云 DNS API 完成 DNS-01 验证。**服务商：华为云、阿里云、腾讯云**，
  各自基于官方 SDK 实现。
- 经 Let's Encrypt 签发，按域名选择签发方：生产或测试机构
  （测试机构走完整流程、不消耗生产配额）。
- 定时自动续签，带重试处理。
- 证书同步到云托管（华为云 SCM、阿里云 CAS、腾讯云 SSL）、CDN 加速域名
  HTTPS 证书更新（华为云、阿里云、腾讯云 CDN）。续签后自动同步托管，
  CDN 下发保持人工一键。
- **DDNS**：让云端解析记录始终指向你当前的公网 IP。每条记录把一个域名绑定到
  一个 DNS 凭证配置与一个公网 IP 源，按自身间隔或手动触发更新，并可携带可选
  描述，在云平台支持时同步到云端记录。
- **公网 IP 源**：可管理的显 IP 抓取配置（纯 IP 响应或从文本中智能提取），
  带一键测试，为 DDNS 记录提供当前 IP。
- 列表分页：默认每页 10 条，可切换 10/15/30/50/100。
- Web 页面挂载在 `/ui`，REST API 在 `/v1/api`。所有数据接口需要 API 密钥
  （`X-API-Key` 标头或 `Authorization: Bearer`）。
- **Webhook 通知**：证书生命周期与 DDNS 结果推送到外部端点，可选 HMAC
  签名与重试；证书临期按档位每档只通知一次。
- **活动日志保留策略**：可配置保留天数，每日自动清理并支持立即清理。
- **模块化架构**：`CertOwl.Core` 加独立的云平台与签发实现库，各经核心注册
  表注册并自带测试；新增服务商不触碰主项目。
- API 调用行为日志，日志与界面中的密钥均已掩码。
- SQLite 存储；全部运行状态集中在一个数据目录，整目录拷贝即完成备份。
- 仅以 Docker 分发：多阶段镜像、重启策略、日志轮转、容器健康探测、
  宿主端口可配置。

## 界面截图

以下截图来自填充了虚构数据的演示实例。

![仪表盘](assets/screenshots/zh-dashboard.png)

![证书管理](assets/screenshots/zh-certificates.png)

![DNS 配置](assets/screenshots/zh-dns-configs.png)

![DDNS 记录](assets/screenshots/zh-ddns.png)

![公网 IP 源](assets/screenshots/zh-ip-sources.png)

## 环境要求

- 部署：Docker 与 Docker Compose V2。
- 开发：.NET 10 SDK。

## 快速开始（Docker Compose）

```bash
cd deploy
cp .env.example .env      # 编辑 .env，至少填写 CERTOWL_API_KEY
docker compose up -d --build
```

访问 `http://<主机>:18090/ui`，用 `.env` 里的 API 密钥登录。
配置说明见 `deploy/.env.example` 与 `docs/DEPLOYMENT.md`（英文为事实源，
同目录 `DEPLOYMENT_zh-CN.md` 为中文译本）。

## 需要知道的限制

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
