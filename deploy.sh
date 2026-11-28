#!/usr/bin/env bash
#
# HVMC Account Pool deployment updater
# Usage: sudo bash deploy.sh updates
#
set -Eeuo pipefail
umask 077

readonly REPO_URL_DEFAULT="https://github.com/Bendemen-Studios/HVMC.git"
readonly APP_ROOT_DEFAULT="/opt/hvmc-account-pool"
readonly SERVICE_NAME_DEFAULT="hvmc-account-pool"
readonly BACKUP_ROOT_DEFAULT="/var/backups/hvmc-account-pool"

log() {
  printf '[HVMC deploy] %s\n' "$*"
}

die() {
  printf '[HVMC deploy] ERROR: %s\n' "$*" >&2
  exit 1
}

usage() {
  cat <<'EOF'
HVMC Account Pool deployment updater

Usage:
  sudo bash deploy.sh updates

Environment overrides:
  HVMC_REPO_URL       Git repository URL
  HVMC_BRANCH         Branch to deploy (default: main)
  HVMC_APP_ROOT       Installation root (default: /opt/hvmc-account-pool)
  HVMC_BACKUP_ROOT    Backup directory (default: /var/backups/hvmc-account-pool)
  HVMC_SERVICE        systemd service name (default: hvmc-account-pool)
EOF
}

require_command() {
  command -v "$1" >/dev/null 2>&1 || die "Required command not found: $1"
}

[[ "${EUID}" -eq 0 ]] || die "Run this script as root: sudo bash deploy.sh updates"

if [[ "${1:-}" != "updates" || "$#" -ne 1 ]]; then
  usage
  exit 2
fi

readonly REPO_URL="${HVMC_REPO_URL:-$REPO_URL_DEFAULT}"
readonly BRANCH="${HVMC_BRANCH:-main}"
readonly APP_ROOT="${HVMC_APP_ROOT:-$APP_ROOT_DEFAULT}"
readonly APP_DIR="$APP_ROOT/app"
readonly BACKUP_ROOT="${HVMC_BACKUP_ROOT:-$BACKUP_ROOT_DEFAULT}"
readonly SERVICE="${HVMC_SERVICE:-$SERVICE_NAME_DEFAULT}"
readonly TIMESTAMP="$(date -u +%Y%m%dT%H%M%SZ)"
readonly BACKUP_DIR="$BACKUP_ROOT/$TIMESTAMP"
readonly PREVIOUS_APP="$APP_ROOT/app.previous.$TIMESTAMP"

for command_name in git node npm systemctl tar cp mv install curl find sed tail; do
  require_command "$command_name"
done

[[ -d "$APP_ROOT" ]] || die "Installation directory not found: $APP_ROOT. Run server/install-ubuntu.sh first."
[[ -d "$APP_DIR" ]] || die "Application directory not found: $APP_DIR"
[[ -f "$APP_ROOT/.env" ]] || die "Environment file not found: $APP_ROOT/.env"
systemctl cat "$SERVICE" >/dev/null 2>&1 || die "systemd service '$SERVICE' is not installed."

TMP_DIR="$(mktemp -d /tmp/hvmc-deploy.XXXXXX)"
STAGE_DIR="$APP_ROOT/.app.staging.$TIMESTAMP"
SERVICE_STOPPED=0
DB_EXISTED_BEFORE=0
DB_BACKUP_READY=0

cleanup() {
  rm -rf -- "$TMP_DIR"
  [[ ! -d "$STAGE_DIR" ]] || rm -rf -- "$STAGE_DIR"
}

rollback() {
  log "An error occurred during deployment; restoring the previous release."
  systemctl stop "$SERVICE" || true

  if [[ -d "$PREVIOUS_APP" ]]; then
    rm -rf -- "$APP_DIR"
    mv -- "$PREVIOUS_APP" "$APP_DIR"
    log "Previous application files restored."
  fi

  if [[ "$DB_BACKUP_READY" -eq 1 ]]; then
    mkdir -p -- "$(dirname -- "$DB_PATH")"
    rm -f -- "$DB_PATH" "$DB_PATH-wal" "$DB_PATH-shm"
    cp -a -- "$BACKUP_DIR/database/db.sqlite" "$DB_PATH"
    [[ ! -f "$BACKUP_DIR/database/db.sqlite-wal" ]] || cp -a -- "$BACKUP_DIR/database/db.sqlite-wal" "$DB_PATH-wal"
    [[ ! -f "$BACKUP_DIR/database/db.sqlite-shm" ]] || cp -a -- "$BACKUP_DIR/database/db.sqlite-shm" "$DB_PATH-shm"
    log "SQLite database restored."
  elif [[ "$DB_EXISTED_BEFORE" -eq 0 ]]; then
    rm -f -- "$DB_PATH" "$DB_PATH-wal" "$DB_PATH-shm"
  fi

  if [[ -f "$BACKUP_DIR/hvmc-account-pool.service" ]]; then
    install -m 0644 "$BACKUP_DIR/hvmc-account-pool.service" "/etc/systemd/system/$SERVICE.service"
    systemctl daemon-reload || true
  fi

  systemctl start "$SERVICE" || true
  SERVICE_STOPPED=0
}

on_exit() {
  local exit_code="$1"
  trap - EXIT
  if [[ "$exit_code" -ne 0 && "$SERVICE_STOPPED" -eq 1 ]]; then
    rollback
  fi
  cleanup
  exit "$exit_code"
}
trap 'on_exit $?' EXIT

log "Preparing update from $REPO_URL (branch: $BRANCH)"
log "Installation: $APP_DIR"
log "Backup: $BACKUP_DIR"

mkdir -p -- "$BACKUP_DIR" "$STAGE_DIR"

git clone --quiet --depth 1 --branch "$BRANCH" "$REPO_URL" "$TMP_DIR/repository" ||
  die "Could not clone branch '$BRANCH'. Check network access and repository permissions."

SOURCE_SERVER="$TMP_DIR/repository/server"
[[ -f "$SOURCE_SERVER/server.js" ]] || die "The selected branch does not contain server/server.js."
[[ -f "$SOURCE_SERVER/package.json" ]] || die "server/package.json is missing."
[[ -f "$SOURCE_SERVER/hvmc-account-pool.service" ]] || die "systemd service definition is missing."

cp -a "$SOURCE_SERVER/." "$STAGE_DIR/"
(
  cd "$STAGE_DIR"
  log "Installing production dependencies..."
  npm install --omit=dev --no-audit --no-fund
  log "Checking JavaScript syntax..."
  while IFS= read -r -d '' js_file; do
    node --check "$js_file"
  done < <(find . -type f -name '*.js' -print0)
  log "Running server tests..."
  npm test
)

# Read DB_PATH from dotenv without sourcing/evaluating it as shell code.
DB_PATH="$(sed -nE 's/^DB_PATH=(.*)$/\1/p' "$APP_ROOT/.env" | tail -n 1)"
DB_PATH="${DB_PATH%\"}"
DB_PATH="${DB_PATH#\"}"
DB_PATH="${DB_PATH%\'}"
DB_PATH="${DB_PATH#\'}"
DB_PATH="${DB_PATH:-$APP_ROOT/data/hvmc-pool.db}"
[[ "$DB_PATH" == /* ]] || die "DB_PATH must be an absolute path. Current value: $DB_PATH"

log "Pre-deployment checks passed. Creating installation backup."
tar -czf "$BACKUP_DIR/installation.tar.gz" -C "$(dirname "$APP_ROOT")" "$(basename "$APP_ROOT")"

if [[ -f "/etc/systemd/system/$SERVICE.service" ]]; then
  cp -a "/etc/systemd/system/$SERVICE.service" "$BACKUP_DIR/hvmc-account-pool.service"
fi

log "Stopping $SERVICE so SQLite can be backed up safely..."
systemctl stop "$SERVICE"
SERVICE_STOPPED=1

if [[ -f "$DB_PATH" ]]; then
  DB_EXISTED_BEFORE=1
  mkdir -p "$BACKUP_DIR/database"
  cp -a "$DB_PATH" "$BACKUP_DIR/database/db.sqlite"
  for suffix in -wal -shm; do
    if [[ -f "$DB_PATH$suffix" ]]; then
      cp -a "$DB_PATH$suffix" "$BACKUP_DIR/database/db.sqlite$suffix"
    fi
  done
  DB_BACKUP_READY=1
fi

mv -- "$APP_DIR" "$PREVIOUS_APP"
mv -- "$STAGE_DIR" "$APP_DIR"

install -m 0644 "$APP_DIR/hvmc-account-pool.service" "/etc/systemd/system/$SERVICE.service"
systemctl daemon-reload

log "Starting updated service..."
systemctl restart "$SERVICE"
SERVICE_STOPPED=0

PORT="$(sed -nE 's/^PORT=([0-9]+)$/\1/p' "$APP_ROOT/.env" | tail -n 1)"
PORT="${PORT:-8080}"

HEALTH_OK=0
for attempt in $(seq 1 20); do
  if curl --silent --fail --max-time 3 "http://127.0.0.1:$PORT/admin" >/dev/null 2>&1; then
    HEALTH_OK=1
    break
  fi
  sleep 2
done

if [[ "$HEALTH_OK" -ne 1 ]]; then
  SERVICE_STOPPED=1
  die "Health check failed at http://127.0.0.1:$PORT/admin; automatic rollback will run."
fi

rm -rf -- "$PREVIOUS_APP"

# Keep the VPS copy of this updater current so the next update can be run
# directly from /opt/hvmc-account-pool without a separate git checkout.
if [[ -f "$TMP_DIR/repository/deploy.sh" ]]; then
  install -m 0755 "$TMP_DIR/repository/deploy.sh" "$APP_ROOT/deploy.sh"
fi

log "Update completed successfully."
log "Service: $SERVICE"
log "Health check: http://127.0.0.1:$PORT/admin"
log "Backup retained at: $BACKUP_DIR"
log "Check logs with: journalctl -u $SERVICE -n 100 --no-pager"
