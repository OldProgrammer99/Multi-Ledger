# syntax=docker/dockerfile:1
# Multi-stage build. The image is only produced if every backend and frontend test passes.

# ---- 1. Client: install, typecheck, test, build ----
# Keep the Node major version in step with .github/workflows/ci.yml and client/package.json "engines".
FROM node:26-alpine AS client
WORKDIR /src/client
COPY client/package.json client/package-lock.json ./
RUN npm ci --no-fund --no-audit
COPY client/ ./
RUN npm run typecheck && npx vitest run && npx vite build

# ---- 2. Server: restore, test, publish ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS server
WORKDIR /src
COPY global.json Directory.Build.props MultiLedger.sln ./
COPY src/MultiLedger.Domain/MultiLedger.Domain.csproj src/MultiLedger.Domain/
COPY src/MultiLedger.Infrastructure/MultiLedger.Infrastructure.csproj src/MultiLedger.Infrastructure/
COPY src/MultiLedger.Api/MultiLedger.Api.csproj src/MultiLedger.Api/
COPY tests/MultiLedger.Tests/MultiLedger.Tests.csproj tests/MultiLedger.Tests/
RUN dotnet restore MultiLedger.sln
COPY src/ src/
COPY tests/ tests/
RUN dotnet test MultiLedger.sln -c Release --no-restore
RUN dotnet publish src/MultiLedger.Api/MultiLedger.Api.csproj -c Release -o /app --no-restore \
 && rm -f /app/appsettings.Development.json

# ---- 3. Runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=server /app ./
COPY --from=client /src/client/dist ./wwwroot
RUN mkdir -p /app/App_Data && chown -R app:app /app/App_Data
USER app
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_URLS=http://+:8080 \
    ConnectionStrings__Default="Data Source=/app/App_Data/multiledger.db" \
    Security__UseHttpsRedirection=false
EXPOSE 8080
# Health endpoint: GET /health (probe it from your orchestrator / load balancer).
ENTRYPOINT ["dotnet", "MultiLedger.Api.dll"]
