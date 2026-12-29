# Multi-stage build for CertOwl (P2-02 rule 18: the container image is the only
# release artifact). The build context is the repository root (compose: context: ..),
# so all COPY paths below are relative to the repository root.

# ---- Build stage ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# The solution is modular and the project list keeps growing (v0.5.0 added five
# projects at once). Copying the whole src/ tree and letting publish restore keeps
# this file correct without maintaining a per-project csproj list; the manual list
# silently missed the new projects and broke the image build (NETSDK1004). The
# repository is small, so dropping the restore-cache layer costs nothing.
COPY src/ src/
RUN dotnet publish src/CertOwl/CertOwl.csproj -c Release -o /app/publish

# ---- Runtime stage ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
# The health probe needs curl: the aspnet base image is Ubuntu 24.04 based and
# ships without curl/wget/nc/ping (verified).
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish ./

# The app listens on port 80 inside the container (the standard HTTP port; the
# container runs as root, so it can bind directly); the external port is mapped by
# compose's HOST_PORT.
# Data (SQLite database, issuer account keys, certificate directory) lives under
# /data and is bind-mounted via a relative path by compose.
ENV ASPNETCORE_URLS=http://+:80 \
    DOTNET_EnableDiagnostics=0
EXPOSE 80
ENTRYPOINT ["dotnet", "CertOwl.dll"]
