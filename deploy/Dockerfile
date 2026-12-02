# CertOwl 多阶段构建（P2-02 规则 18：只发布 Docker 镜像）。
# 构建上下文为仓库根目录（compose 中 context: ..），因此下面 COPY 路径都相对仓库根。

# ---- 构建阶段 ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# 先只拷工程文件做还原，源码不变时可命中层缓存
COPY CertOwl.slnx ./
COPY src/CertOwl/CertOwl.csproj src/CertOwl/
COPY tests/CertOwl.Tests/CertOwl.Tests.csproj tests/CertOwl.Tests/
RUN dotnet restore src/CertOwl/CertOwl.csproj
COPY . .
RUN dotnet publish src/CertOwl/CertOwl.csproj -c Release -o /app/publish --no-restore

# ---- 运行阶段 ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
# 健康探测需要 curl：aspnet 基础镜像基于 Ubuntu 24.04，实测不含 curl/wget/nc/ping
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish ./

# 应用监听容器内 80（标准 HTTP 端口，容器以 root 运行可直接绑定）；对外端口由 compose 的 HOST_PORT 映射。
# 数据（SQLite 库、签发机构账户密钥、证书目录）统一放在 /data，由 compose 以相对路径 bind 挂载。
ENV ASPNETCORE_URLS=http://+:80 \
    DOTNET_EnableDiagnostics=0
EXPOSE 80
ENTRYPOINT ["dotnet", "CertOwl.dll"]
