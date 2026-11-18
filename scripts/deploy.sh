#!/usr/bin/env bash
# Tests, builds and deploys MultiLedger on Linux/macOS. Deployment is aborted if any test fails.
#
#   ./scripts/deploy.sh local [port]     # run with Kestrel from artifacts/deploy/local (default port 5080)
#   ./scripts/deploy.sh docker [port]    # build the Docker image (tests run inside the build) and start it
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TARGET="${1:-local}"
PORT="${2:-5080}"
PUBLISH="$ROOT/artifacts/publish"

wait_for_health() {
  for _ in $(seq 1 60); do
    if curl -fsS "http://localhost:$PORT/health" >/dev/null 2>&1; then return 0; fi
    sleep 1
  done
  return 1
}

if [ "$TARGET" = "docker" ]; then
  echo "==> Building Docker image (runs all tests during the build)"
  docker build -t multiledger:latest "$ROOT"
  if [ ! -f "$ROOT/.env" ]; then
    echo "JWT_SIGNING_KEY=$(openssl rand -base64 48 | tr -d '\n')" > "$ROOT/.env"
    echo "Generated $ROOT/.env with a random JWT signing key"
  fi
  HOST_PORT="$PORT" docker compose -f "$ROOT/docker-compose.yml" up -d
  wait_for_health || { echo "Smoke test failed" >&2; exit 1; }
  echo "Deployed: http://localhost:$PORT"
  exit 0
fi

echo "==> Running all tests (deployment gate)"
if ! "$ROOT/scripts/test.sh"; then
  echo "DEPLOYMENT ABORTED: tests failed. Nothing was deployed." >&2
  exit 1
fi

echo "==> Building client"
(cd "$ROOT/client" && npm ci --no-fund --no-audit && npm run build)

echo "==> Publishing API"
rm -rf "$PUBLISH"
dotnet publish "$ROOT/src/MultiLedger.Api/MultiLedger.Api.csproj" -c Release -o "$PUBLISH" --nologo
mkdir -p "$PUBLISH/wwwroot"
cp -R "$ROOT/client/dist/." "$PUBLISH/wwwroot/"
rm -f "$PUBLISH/appsettings.Development.json"

DEST="$ROOT/artifacts/deploy/local"
mkdir -p "$DEST/logs"
if [ -f "$DEST/multiledger.pid" ] && kill -0 "$(cat "$DEST/multiledger.pid")" 2>/dev/null; then
  echo "==> Stopping previous instance"
  kill "$(cat "$DEST/multiledger.pid")"; sleep 2
fi
rsync -a --delete --exclude App_Data --exclude logs --exclude appsettings.Production.json --exclude multiledger.pid "$PUBLISH/" "$DEST/"
if [ ! -f "$DEST/appsettings.Production.json" ]; then
  printf '{ "Jwt": { "SigningKey": "%s" } }\n' "$(openssl rand -base64 48 | tr -d '\n')" > "$DEST/appsettings.Production.json"
  chmod 600 "$DEST/appsettings.Production.json"
fi

echo "==> Starting on http://localhost:$PORT"
(cd "$DEST" && ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://localhost:$PORT" Security__UseHttpsRedirection=false \
  nohup dotnet MultiLedger.Api.dll >logs/stdout.log 2>logs/stderr.log & echo $! > multiledger.pid)
wait_for_health || { tail -n 30 "$DEST/logs/stderr.log" >&2; echo "Smoke test failed" >&2; exit 1; }
echo "Deployed: http://localhost:$PORT  (stop with: kill \$(cat $DEST/multiledger.pid))"
