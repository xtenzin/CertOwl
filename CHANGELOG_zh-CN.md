[English](CHANGELOG.md) | 简体中文

> 英文版为事实源，本文为其维护中的中文译本。

# 变更记录

本项目的显著变更均记录于此。格式遵循
[Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循
[语义化版本](https://semver.org/lang/zh-CN/)。

## [未发布]

## [0.1.0] - 2026-12-04

### 新增

- 核心功能：域名管理、经 Let's Encrypt 的 DNS-01 证书签发（华为云 DNS
  服务商）、定时续签、带 API 密钥认证的 Web 页面与 REST API、
  带密钥掩码的行为日志。
- Docker 部署资产：多阶段构建、健康探测、日志轮转、
  可配置的 `HOST_PORT` 与 `CONTAINER_NAME`。
- 仓库根目录开源治理文件：`LICENSE`（Apache-2.0）、`NOTICE`、`README`、
  `CONTRIBUTING`、`SECURITY`、`CODE_OF_CONDUCT`、`SUPPORT`、`.editorconfig`，
  及配套维护的 `*_zh-CN` 译本。
- `.github/` 下的协作与自动化配置：CI 工作流（构建、格式检查、测试）、
  `publish-image` 工作流（打 `v*` 标签时构建镜像、冒烟验证并推送到
  `ghcr.io`）、issue 与 PR 模板、Dependabot 配置。
- Web 界面双语（简体中文 / 英文）：语种跟随浏览器（`zh-*` → 中文，其余 →
  英文），支持手动切换并在浏览器保持选择。页面文字、校验提示、状态徽标、
  服务商名称与 DNS 测试报告文案均在界面端本地化。
- API 错误 message 携带细化到原因级的 RCODE，机器可读参数放 `data`
  （如 `data.field`），Web 界面对已知码显示本地化文案，未知码回退英文
  原文。代码清单：`src/CertOwl/Services/Rcodes.cs`。
- 项目品牌：仓库 logo（`assets/logo/` 下 SVG 源文件与 PNG 导出）、favicon、
  双语 README 头部徽标、启动时打印的 ASCII 猫头鹰控制台横幅（词标与版本行），
  以及以 logo 深蓝为主色的界面主题（`wwwroot/css/site.css`）。

### 变更

- `src/` 与 `tests/` 的代码注释、诊断日志文案全面换成英文
  （项目基线：代码以英文为主，文档双语）。
- **破坏性（API 形状）：** DNS 测试报告 API 不再返回人类可读文案，改为
  业务代码 + 机器可读参数。`title`/`note` 由 `code`/`args` 取代；每一步的
  `name`/`detail`/`hint` 由 `code`/`status`/`args` 取代（服务商错误以
  `args.errorCode` 加各自参数返回）。Web 界面负责把代码翻译成文案；外部
  API 调用方需自行映射代码。代码清单见
  `src/CertOwl/Services/DnsCheckModels.cs`。
- `/v1/api/dnsproviders` 返回的服务商显示名改为英文（`Huawei Cloud` 等），
  本地化的服务商名称改由界面维护。
- `docs/DEPLOYMENT.md` 改为英文事实源，配套维护中文译本
  `docs/DEPLOYMENT_zh-CN.md`；内部测试服务器细节从公开文档中移除。
- 下载的证书 ZIP 内 `README.md` 改为双语（英文在前、简体中文在后），
  `ssl.conf` 注释同样双语。
- 粗码 `NOT_FOUND`、`VALIDATION_ERROR` 从未登记、无稳定承诺，不再发出，
  由上条的细化码替代。

### 说明

- 版本编号自 v0.1.0（2026-12-04，首个公开发布版）启动；1.0 之前不存在
  向后兼容承诺。

[未发布]: https://github.com/xtenzin/CertOwl/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/xtenzin/CertOwl/compare/4b26205...v0.1.0
