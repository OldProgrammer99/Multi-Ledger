#!/usr/bin/env bash
# Runs all backend and frontend tests. Exits non-zero if any test fails.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
RESULTS="$ROOT/artifacts/test-results"
mkdir -p "$RESULTS"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
failed=()

echo "==> Backend tests (.NET)"
if ! dotnet test "$ROOT/MultiLedger.sln" -c Release \
     --logger "trx;LogFileName=backend.trx" --logger "console;verbosity=minimal" \
     --results-directory "$RESULTS"; then
  failed+=("backend")
fi

echo "==> Frontend tests (Vitest)"
pushd "$ROOT/client" >/dev/null
[ -d node_modules ] || npm ci --no-fund --no-audit
npm run typecheck || failed+=("frontend-typecheck")
npx vitest run --reporter=default --reporter=junit --outputFile.junit="$RESULTS/frontend-junit.xml" || failed+=("frontend")
popd >/dev/null

if [ ${#failed[@]} -gt 0 ]; then
  echo "TESTS FAILED: ${failed[*]}" >&2
  exit 1
fi
echo "ALL TESTS PASSED"
