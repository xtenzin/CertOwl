[English](DEPLOYMENT.md) | [简体中文](DEPLOYMENT_zh-CN.md)

> 英文版为事实源，本文为其维护中的中文译本。

# CertOwl 部署指南

只发布 Docker 镜像（P2-02 规则 18）。部署资产集中在仓库的 `deploy/` 目录。

## 系统要求

- Docker 与 Docker Compose V2（compose 文件为无 version 字段的格式）
- 至少 512MB 内存、1GB 磁盘

## 目录结构

```
deploy/
├── Dockerfile                # 多阶段构建（.NET 10 SDK 构建 → aspnet 运行）
├── docker-compose.yml        # 服务定义：重启策略、日志轮转、健康探测、相对路径挂载
├── docker-compose_zh-CN.yml  # compose 文件的中文注释译本（配置项与英文一致）
├── .env.example              # 环境变量示例（复制为 .env 后填真实值）
├── .env.example_zh-CN        # 环境变量示例的中文注释译本（配置项与英文一致）
├── .env                      # 真实密钥，不进仓库
└── data/                     # 运行时数据，bind 挂载到容器 /data，不进仓库
```

`data/` 内含：SQLite 库 `certowl.db`、签发机构账户密钥 `issuance-account.key`、证书目录 `certs/`。
备份或迁移只需整目录拷贝。

## 部署步骤

```bash
cd deploy
cp .env.example .env        # 编辑 .env，至少填写 CERTOWL_API_KEY
docker compose up -d --build
```

启动后访问 `http://<主机>:18090/ui`，用 `.env` 中的 `CERTOWL_API_KEY` 登录。

## 配置项（.env / 环境变量）

| 变量 | 说明 | 默认 |
| --- | --- | --- |
| `CERTOWL_API_KEY` | 必填。API/UI 登录密钥，逗号分隔可多个。未设置则 compose 报错 | 无 |
| `CERTOWL_CREDENTIAL_KEY` | 必填。随机 16 字节中段密钥段的 base64；与随密文一同存储的随机首尾字节合成 32 字节 AES-256 密钥，用于 DNS 凭证 Secret 的静态加密。未设置时应用拒绝启动。生成：`openssl rand -base64 16`。丢失即无法还原已存 Secret（需重新录入云凭证）；更换后旧密文无法解密——请与 `.env` 一起备份 | 无 |
| `STAGING_CA` | 一次性升级输入（签发方改为域名级选择后不再是运行时配置）：升级存量数据库时，决定签发方字段出现之前创建的域名绑定到哪个机构——`true` 绑 Let's Encrypt staging 测试机构（证书不被浏览器信任，不耗生产配额），`false` 绑生产机构。示例默认 `true`，生产升级务必显式改 `false`。首次升级启动后即失效 | compose 兜底 `false` |
| `DNS_PROPAGATION_SECONDS` | DNS TXT 下发后等待秒数 | `20` |
| `CONTAINER_NAME` | 容器名；共享服务器并行部署时带上账号标识 | `certowl` |
| `HOST_PORT` | 宿主发布端口（容器内固定监听 80） | `18090` |
| `BUILD_HTTP_PROXY` | 仅构建机直连不了 NuGet/Docker Hub 时填；只作用于镜像构建阶段，不进运行时 | 空 |

容器内固定：`Database__ConnectionString=Data Source=/data/certowl.db`、
`Issuance__AccountKeyPath=/data/issuance-account.key`、`Issuance__CertDirRoot=/data/certs`。
改端口经 `.env` 的 `HOST_PORT`；改挂载路径直接编辑 `docker-compose.yml`。

## 端口与数据

- 端口映射 `${HOST_PORT}:80`：宿主端口经 `.env` 配置，默认 18090；容器内监听 80。
- 数据用相对路径 bind 挂载 `./data:/data`，随 `deploy/` 目录整体保存，不用命名卷。
- 容器策略 `restart: unless-stopped`；日志 `local` 驱动，`max-file=3`、`max-size=10m`。
- 健康探测：每 30 秒在容器内 `curl` 匿名页面 `/ui/Index`（认证只覆盖 `/v1/api`），
  启动宽限 20 秒；`curl` 随 Dockerfile 运行层安装（aspnet 基础镜像本身不带）。

## 备份

停止写入后整目录打包 `deploy/data/` 即可（SQLite 使用回滚日志模式，无 WAL 残留）：

```bash
tar czf certowl-data-backup.tar.gz -C deploy data
```

## 共享测试服务器

在共享/测试服务器上并行部署时，每次部署独立一个目录
`/data/docker/services/{账号}/certowl/{任务标识}/`，各自放自己的 compose 与 `.env`。
在 `.env` 里把 `CONTAINER_NAME` 设为带账号标识的名字、`HOST_PORT` 设为未占用的端口，启动前核对端口占用。
测试服务器上按域名选择测试签发方（或升级时一次性 `STAGING_CA=true`）：只走 staging 机构，不消耗 Let's Encrypt 生产配额。
密钥不进仓库，也不进命令行参数。
