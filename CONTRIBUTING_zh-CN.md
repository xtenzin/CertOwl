[English](CONTRIBUTING.md) | 简体中文

> 英文版为事实源，本文为其维护中的中文译本。

# 向 CertOwl 贡献

感谢关注。本项目由小型团队维护，提 Pull Request 前请先读完本指南。

## 接受哪类贡献

- 附带可复现报告或关联 issue 的缺陷修复。
- 符合项目范围（见 README）的功能。范围较大的改动，请先开 issue，
  等维护者确认后再动手写代码。
- 文档修订，包括翻译。

DNS 服务商接入在路线图上；如果你打算新增一家，请先在 issue 里说明，
好让接口契约提前接受评审。

## 报告问题

报缺陷时请包含：

- 版本或 commit 号，以及部署方式（Docker 镜像标签 / 分支）。
- 你的环境：操作系统、Docker 版本、使用的 DNS 服务商。
- 精确的复现步骤、预期结果与实际结果。
- 相关容器日志（贴出前先把 API 密钥与云凭证打码）。

安全问题绝不公开开 issue——见 [SECURITY_zh-CN.md](SECURITY_zh-CN.md)。

## 开发环境

- .NET 10 SDK。
- 仓库根目录的解决方案文件是 `CertOwl.slnx`。
- 源码在 `src/CertOwl/`，测试在 `tests/CertOwl.Tests/`。

提交前在仓库根目录跑完下面三条命令并全部通过：

```bash
dotnet build
dotnet format --verify-no-changes
dotnet test
```

CI 尚未配置，这三条就是每次变更的门槛。

## 分支与 Pull Request

1. Fork 本仓库，从 `dev` 创建主题分支。
2. 每个 PR 保持小而专注，只做一件事。
3. PR 目标分支是 `dev`（`main` 只用于发布，不接受直接 PR）。
4. PR 描述写明：改了什么、为什么、如何测试、对配置或数据模式的影响。
5. 由维护者评审并执行合并。构建、格式化、测试通过是硬要求；
   变更不得破坏 `docs/DEPLOYMENT.md` 描述的部署方式，同样是硬要求。

## 提交规范

- 一个提交只做一件事，不混入无关修改。
- 标题格式：`type(scope): summary`（例如 `fix(dns): retry TXT
  lookup on throttled responses`）。常用类型：`feat`、`fix`、`docs`、
  `refactor`、`test`、`chore`。
- 新提交与代码注释优先使用英文。

## 代码与文档约定

- 格式化遵循 `.editorconfig`；仓库级编码规范见
  `docs/zh-CN/P1-01-仓库管理与开发规范.md`。
- JSON API 字段名一律 `snake_case`，不受内部命名影响。
- 本仓库的治理与文档文件为双语：英文文件是事实源，`*_zh-CN.md` 是维护中的
  译本。英文文件有实质性变更时，同一个 PR 里必须同步更新译本。

## 绝不提交密钥

仓库、测试夹具、日志里不得出现 API 密钥、云凭证、TLS 私钥或证书材料。
运行时数据位于 `deploy/data/`，已被 Git 排除。

## 版权与许可

贡献按本项目的 Apache License 2.0 接受。你须声明：你有权贡献这些代码，
且代码为原创或已获正当授权。`NOTICE` 文件与项目名称政策保持不变。
