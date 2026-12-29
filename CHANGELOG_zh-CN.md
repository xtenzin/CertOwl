[English](CHANGELOG.md) | 简体中文

> 英文版为事实源，本文为其维护中的中文译本。

# 变更记录

本项目的显著变更均记录于此。格式遵循
[Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循
[语义化版本](https://semver.org/lang/zh-CN/)。

## [0.5.0] - 2026-12-29

### 新增

- **Webhook 通知**：事件驱动的对外 HTTP 推送，把证书生命周期与 DDNS 结果
  投递到外部端点。八类事件（证书临期/签发成功/签发失败/续签成功/续签失败、
  DDNS 更新成功/更新失败、IP 源连续获取失败），按配置订阅事件，可选
  HMAC-SHA256 请求签名（`X-CertOwl-Timestamp` + `X-CertOwl-Signature`），
  失败按 1/5/15 分钟三次重试。证书临期按三档递减阈值（界面可编辑）每档只
  通知一次；投递失败只写活动日志、绝不阻塞主流程。Webhook 签名密钥与 DNS
  凭证密钥同用自洽式 AES-256-GCM 加密落库。非 http(s) 推送地址在写入时即
  拒绝（`[RCODE:WEBHOOK_URL_INVALID]`）。
- **活动日志保留策略**：可配置保留天数（0 表示不限制）存于系统设置表，
  每天 03:00（UTC）自动清理，并提供「立即清理」动作；保留值与立即清理均
  在界面与 `POST /v1/api/activity-logs/cleanup` 暴露。
- 系统设置 API（`GET/PUT /v1/api/settings`）与 Webhook 配置 API
  （`/v1/api/webhook-configs`），配套双语界面页面。
- **模块化架构**：代码拆分为 `CertOwl.Core`（模型、DTO、能力抽象、平台注册
  表）、三个云平台实现库（阿里云、腾讯云、华为云）与 Let's Encrypt 签发库。
  各实现库经核心注册表注册并自带测试工程（厂商 API 以替身模拟）；新增云平台
  或签发方不再触碰主项目。实体模型属性为 `virtual`，便于下游层扩展。
- 证书签发方按域名选择（Let's Encrypt 生产或测试机构），存量行在启动时
  一次性绑定。

### 变更

- **修正性（线协议）：** 全部 API 路由段收口为小写 kebab-case
  （`/v1/api/dns-auth-configs`、`/v1/api/webhook-configs` 等），完成 P1
  线协议统一。旧 PascalCase 段从来不是稳定契约；文档（P2-05）与代码现已一致。
- 活动日志与 Webhook 事件名遵循大写线枚举约定；数据库值仍为小写。

### 修复

- IP 源快照状态（上次获取时间、最新 IP、最近错误）在列表 API 与界面暴露；
  Webhook 去重状态持久化于设置表，重启不重复、不丢通知。

## [0.4.1] - 2026-12-28

### 新增

- 公网 IP 源现在记录最近一次抓取的状态：最近一次真实抓取的时间、最近一次成功解析出的
  IP、以及最近一次失败的原因（成功后清空）。列表页展示最近抓取时间与最新 IP（失败附
  原因），API 为所有源返回 `last_fetched_at`、`last_ip`、`last_error_message`。
- 对已保存 IP 源的「测试」（`POST /v1/api/ip-sources/test`，可携带可选 `id`）会刷新该源
  的快照；测试未保存的配置仍然不触碰任何记录。
- DDNS 记录带有「最后执行时间」心跳：每次调度检查都刷新 `last_run_at`，包括因 IP 未变
  而跳过的运行。记录列表展示该列，API 同步返回该字段。

### 变更

- 自动 DDNS 运行因 IP 未变而跳过时不再写活动日志；运行失败、手动运行与真正写云端的
  运行照常记录，高频调度下活动日志保持可读。
- 同一 IP 源的一次成功抓取结果在 5 秒内按源复用，并发调用合并为一次真实请求，多个
  DDNS 记录共用一个源时不再成倍调用显 IP；失败与空结果永不复用。

### 修复

- Web 界面时间改为按浏览器所在时区显示，替代原先的直接 UTC 输出，显示时刻与读者时钟
  一致；存储与 API 保持 UTC 不变。

## [0.4.0] - 2026-12-28

### 新增

- DDNS：让云端解析记录跟随你当前的公网 IP。一条记录把一个域名绑定到一个 DNS
  凭证配置与一个公网 IP 源，按自身间隔（下限 10 秒，默认 600 秒）或手动触发
  更新，手动触发可显式选择覆盖方式；本地 IP 缓存比对，地址未变则跳过云端调用。
- 公网 IP 源：可管理的显 IP 抓取配置（`url` 提供方），两种解析规则——纯 IP
  响应或从文本智能提取首个有效 IP——并提供一键测试，页面 `/ui/IpSources`，
  接口 `POST /v1/api/ip-sources/test`。
- DDNS 记录可携带可选描述，在云平台支持时同步到云端记录（华为云记录集
  Description、腾讯云 DNSPod Remark），两者统一截断至 48 字符；阿里云 DNS
  记录无描述字段，保持不动。
- 新增 `/ui/Ddns` 与 `/ui/IpSources` 页面，完整支持简中英双语；REST API 位于
  `/v1/api/ddns-records` 与 `/v1/api/ip-sources`。
- 行为日志除域名、证书、DNS 凭证配置外，现可关联 DDNS 记录与公网 IP 源。

## [0.3.2] - 2026-12-26

### 安全

- DNS 凭证的 Access Key Secret 改为静态加密存储：自洽式 AES-256-GCM——32 字节密钥由随密文存放的
  随机首 8 字节、随机尾 8 字节（存储格式 `v1.`）与部署配置注入的固定 16 字节中段
  （`Security__CredentialKey` / `CERTOWL_CREDENTIAL_KEY`）合成；单凭数据库或单凭配置都无法解密。
  密钥未配置时应用拒绝启动；旧版本写入的明文凭证在首次启动时一次性迁移为密文。Access Key ID
  非机密，保持明文。部署需生成密钥（`openssl rand -base64 16`）并妥善备份：丢失即无法还原
  已存 Secret，更换后旧密文无法解密。

## [0.3.1] - 2026-12-26

### 新增

- 证书同步到云托管与 CDN 证书更新支持一次指向多个 DNS 凭证配置：
  `POST /v1/api/certificates/{id}/sync` 与 `POST /v1/api/certificates/{id}/cdn-update`
  接受可选请求体 `dns_config_ids`，多目标时按配置逐个执行并返回报告列表
  （单目标仍返回历史的对象形态）。不传请求体时沿用域名绑定的凭证配置，行为不变。
- 证书页面的「同步」「CDN」按钮改为先弹出目标选择层：默认勾选域名绑定的凭证，
  可再勾选其它平台的凭证，一次在多个云平台执行。

### 变更

- **修正（线协议）**：所有 JSON 请求与响应字段名统一收口为
  P1 标准要求的 snake_case 线协议命名（如 `providerType` → `provider_type`、
  `dnsAuthConfigId` → `dns_auth_config_id`、同步请求体字段 → `dns_config_ids`）。
  .NET 内部成员名不变，映射发生在序列化层；P2-05 API 定义已同步修正。
  公共 API 调用方需改用 snake_case 字段名。
- **修正（线协议）**：检查报告 `args` 字典的键名同样收口为 snake_case
  （如 `configName` → `config_name`、`errorDetail` → `error_detail`）。供应商
  SDK 键与供应商请求参数不受影响；界面 i18n 模板与 `api.js` 的读取已在同一次
  变更中同步更新，P2-05-CE03 已同步修正。

## [0.3.0] - 2026-12-24

### 新增

- 多云覆盖：在华为云之外，阿里云（云解析 DNS、CAS 证书托管、CDN）与腾讯云
  （DNSPod、SSL 证书、CDN）全部实现。DNS-01 签发、同步到云托管、CDN HTTPS
  证书更新三项功能三家全通，各自基于官方 SDK；面向供应商的契约（TXT 记录
  管理、托管同步、CDN 绑定）不变。
- DNS 认证配置表单内置按服务商的授权引导（与既有华为云引导并列）：可直接
  粘贴的 RAM（阿里云）与 CAM（腾讯云）自定义策略 JSON 模板，按功能分立
  （DNS 必需、托管、CDN），DNS 带所有域名/单域名作用范围页签，每份模板
  自带要抄填的「名称」「描述」。
- i18n 资源文件：Web 界面全部文案迁入按语种的 JSON 资源文件
  （`wwwroot/i18n/zh-CN.json`、`wwwroot/i18n/en-US.json`），由 `api.js` 启动时
  按当前语种加载；页面与脚本内不再内嵌双语字面量。新增语言=新增一份
  资源文件。

### 变更

- 凭据的「区域」字段仅华为云必填；阿里云与腾讯云各服务都在中心端点
  （alidns/cas/cdn.aliyuncs.com、dnspod/sslv2/cdn.tencentcloudapi.com），
  区域留空即可。
- 阿里云 CAS 没有证书更新操作、且拒绝同名证书，托管同步改为导入前
  先替换已有同名证书；华为云与腾讯云维持原有行为。

## [0.2.0] - 2026-12-04

### 新增

- 证书云托管同步：签发/续签后的证书（完整链 + 私钥）可推送到云证书托管服务
  （首发实现为华为云 SCM，能力本身不锁定厂商）。CertOwl 按域名维护稳定的
  托管证书名，导入完整链并删除被替换的旧版本。证书页提供同步按钮并双语
  报告每一步；续签成功后自动同步托管（托管失败绝不导致续签失败）。
- CDN HTTPS 证书更新：把托管证书绑定到 CDN 加速域名（首发实现为华为云
  CDN）。域名发现列出全部加速域名（含 HTTPS 未启用者），按证书覆盖范围
  匹配（单域名精确匹配，通配符覆盖主域名与单级子域名），逐域名绑定并携带
  `scm_certificate_id`。续签绝不自动下发 CDN——那是生产流量操作，由人在
  证书页手动触发。
- Web 界面所有列表分页：默认每页 10 条，可切换 15/30/50/100 并按列表记忆。
  列表接口选用式分页：不传参数返回全量（既有调用方不受影响），
  `page_size` 落在允许集合之外回退为 10。
- 所有页面（含登录页）页脚：「Powered by CertOwl v{版本} · Apache-2.0」，
  程序版本号写入项目文件。登录页：加高卡片、品牌渐变背景、粘性页脚。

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

[0.1.0]: https://github.com/xtenzin/CertOwl/compare/4b26205...v0.1.0
[0.2.0]: https://github.com/xtenzin/CertOwl/compare/v0.1.0...v0.2.0
[0.3.0]: https://github.com/xtenzin/CertOwl/compare/v0.2.0...v0.3.0
[0.3.1]: https://github.com/xtenzin/CertOwl/compare/v0.3.0...v0.3.1
[0.3.2]: https://github.com/xtenzin/CertOwl/compare/v0.3.1...v0.3.2
[0.4.0]: https://github.com/xtenzin/CertOwl/compare/v0.3.2...v0.4.0
[0.5.0]: https://github.com/xtenzin/CertOwl/compare/v0.4.1...v0.5.0
