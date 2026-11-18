#!/usr/bin/env bash
# Online backup of the MultiLedger SQLite database when it runs under Docker Compose.
# Safe while the app is running: it uses SQLite's backup API, checks the copy with
# PRAGMA integrity_check, gzips it, and deletes backups older than KEEP_DAYS.
#
#   bash scripts/backup.sh                                  # -> /var/backups/multiledger
#   BACKUP_DIR=~/ml-backups KEEP_DAYS=30 bash scripts/backup.sh
#
# Optional off-site copy: install rclone, configure a remote, and set
#   BACKUP_RCLONE_REMOTE="myremote:bucket/multiledger"
#
# Nightly at 03:15 (crontab -e, as a user that can run docker):
#   15 3 * * * bash /opt/multiledger/scripts/backup.sh >> /var/log/multiledger-backup.log 2>&1
set -euo pipefail
umask 077   # backups contain password hashes

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"  # so docker compose picks up .env (including COMPOSE_FILE)

BACKUP_DIR="${BACKUP_DIR:-/var/backups/multiledger}"
KEEP_DAYS="${KEEP_DAYS:-14}"
DB_PATH="${DB_PATH:-/app/App_Data/multiledger.db}"
HELPER_IMAGE="multiledger-sqlite-tools:latest"

log() { echo "$(date -u +%FT%TZ) $*"; }

container="$(docker compose ps -q multiledger)"
if [ -z "$container" ]; then
  log "ERROR: the multiledger container is not running (run from the deployment folder)" >&2
  exit 1
fi

# Run sqlite3 as the same user as the app, so no root-owned -wal/-shm files end up in the volume.
owner="$(docker exec "$container" sh -c 'echo "$(id -u):$(id -g)"')"

# Small image with the sqlite3 CLI. It's built once and then cached.
if ! docker image inspect "$HELPER_IMAGE" >/dev/null 2>&1; then
  log "Building $HELPER_IMAGE"
  docker build -q -t "$HELPER_IMAGE" - >/dev/null <<'EOF'
FROM alpine:3
RUN apk add --no-cache sqlite
EOF
fi

mkdir -p "$BACKUP_DIR"
out="$BACKUP_DIR/multiledger-$(date -u +%Y%m%dT%H%M%SZ).db.gz"
tmp="$out.partial"
trap 'rm -f "$tmp"' EXIT

log "Backing up $DB_PATH"
docker run --rm --network none --user "$owner" --volumes-from "$container" "$HELPER_IMAGE" sh -euc '
  sqlite3 -cmd ".timeout 15000" "$1" ".backup /tmp/backup.db"
  result="$(sqlite3 /tmp/backup.db "PRAGMA integrity_check;")"
  if [ "$result" != "ok" ]; then echo "integrity_check failed: $result" >&2; exit 1; fi
  cat /tmp/backup.db
' sh "$DB_PATH" | gzip -9 > "$tmp"

mv "$tmp" "$out"
log "Wrote $out ($(du -h "$out" | cut -f1))"

if [ -n "${BACKUP_RCLONE_REMOTE:-}" ]; then
  log "Copying to $BACKUP_RCLONE_REMOTE"
  rclone copy "$out" "$BACKUP_RCLONE_REMOTE"
fi

find "$BACKUP_DIR" -maxdepth 1 -name 'multiledger-*.db.gz' -mtime +"$KEEP_DAYS" -print -delete \
  | sed "s/^/$(date -u +%FT%TZ) Pruned /"
log "Done"
