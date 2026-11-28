#!/usr/bin/env bash
#
# HVMC Account Pool deployment updater
# Usage: sudo bash deploy.sh updates
#
set -Eeuo pipefail
umask 077

readonly REPO_URL_DEFAULT="https://github.com/Bendemen-Studios/HVMC.git"
readonly APP_ROOT_DEFAULT="/opt/hvmc-account-pool"
readonly APP_DIR_NAME="app"
readonly SERVICE_NAME="hvmc-account-pool"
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
readonly APP_DIR="$APP_ROOT/$APP_DIR_NAME"
readonly BACKUP_ROOT="${HVMC_BACKUP_ROOT:-$BACKUP_ROOT_DEFAULT}"
readonly SERVICE="${HVMC_SERVICE:-$SERVICE_NAME}"
readonly TIMESTAMP="$(date -u +%Y%m%dT%H%M%SZ)"
readonly BACKUP_DIR="$BACKUP_ROOT/$TIMESTAMP"
readonly PREVIOUS_APP="$APP_ROOT/app.previous.$TIMESTAMP"

for command_name in git node npm systemctl tar cp mv install curl; do
  require_command "$command_name"
done

[[ -d "$APP_ROOT" ]] || die "Installation directory not found: $APP_ROOT. Run server/install-ubuntu.sh first."
[[ -d "$APP_DIR" ]] || die "Application directory not found: $APP_DIR"
[[ -f "$APP_ROOT/.env" ]] || die "Environment file not found: $APP_ROOT/.env"
systemctl cat "$SERVICE" >/dev/null 2>&1 || die "systemd service '$SERVICE' is not installed."

TMP_DIR="$(mktemp -d /tmp/hvmc-deploy.XXXXXX)"
STAGE_DIR="$APP_ROOT/.app.staging.$TIMESTAMP"
ROLLBACK_NEEDED=0
DEPLOYED=0

cleanup() {
  rm -rf -- "$TMP_DIR"
  if [[ -d "$STAGE_DIR" ]]; then
    rm -rf -- "$STAGE_DIR"
  fi
}
trap cleanup EXIT

rollback() {
  local reason="$1"
  log "Deployment failed: $reason"

  if [[ "$DEPLOYED" -eq 1 ]]; then
    systemctl stop "$SERVICE" || true
    if [[ -d "$PREVIOUS_APP" ]]; then
      rm -rf -- "$APP_DIR"
      mv -- "$PREVIOUS_APP" "$APP_DIR"
      log "Previous application files restored."
    fi

    if [[ -d "$BACKUP_DIR/database" ]]; then
      while IFS= read -r -d '' backup_file; do
        local original_path="${backup_file#"$BACKUP_DIR/database/"}"
        mkdir -p -- "$(dirname -- "$original_path")"
        cp -a -- "$backup_file" "$original_path"
      done < <(find "$BACKUP_DIR/database" -type f -print0)
      log "Database backup files restored."
    fi

    if [[ -f "$BACKUP_DIR/hvmc-account-pool.service" ]]; then
      install -m 0644 "$BACKUP_DIR/hvmc-account-pool.service" "/etc/systemd/system/$SERVICE.service"
      systemctl daemon-reload || true
    fi
    systemctl start "$SERVICE" || true
  fi
}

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

# Read DB_PATH from the dotenv file without sourcing/evaluating it as shell code.
DB_PATH="$(sed -nE 's/^DB_PATH=(.*)$/\1/p' "$APP_ROOT/.env" | tail -n 1)"
DB_PATH="${DB_PATH%\"}"
DB_PATH="${DB_PATH#\"}"
DB_PATH="${DB_PATH%\'}"
DB_PATH="${DB_PATH#\'}"
DB_PATH="${DB_PATH:-$APP_ROOT/data/hvmc-pool.db}"

log "Pre-deployment checks passed. Creating backup before stopping the service."
tar -czf "$BACKUP_DIR/installation.tar.gz" -C "$(dirname "$APP_ROOT")" "$(basename "$APP_ROOT")"

# If the configured database is outside APP_ROOT, include it and its SQLite
# sidecar files in the backup as well.
case "$DB_PATH" in
  /*)
    if [[ "$DB_PATH" != "$APP_ROOT/"* && -f "$DB_PATH" ]]; then
      mkdir -p "$BACKUP_DIR/database/$(dirname "$DB_PATH")"
      cp -a "$DB_PATH" "$BACKUP_DIR/database/$DB_PATH"
      for suffix in -wal -shm; do
        if [[ -f "$DB_PATH$suffix" ]]; then
          cp -a "$DB_PATH$suffix" "$BACKUP_DIR/database/$DB_PATH$suffix"
        fi
      done
    fi
    ;;
  *)
    die "DB_PATH must be an absolute path. Current value: $DB_PATH"
    ;;
esac

if [[ -f "/etc/systemd/system/$SERVICE.service" ]]; then
  cp -a "/etc/systemd/system/$SERVICE.service" "$BACKUP_DIR/hvmc-account-pool.service"
fi

log "Stopping $SERVICE..."
systemctl stop "$SERVICE"

# Copy the database after stopping Node so SQLite WAL data is no longer changing.
if [[ -f "$DB_PATH" ]]; then
  mkdir -p "$BACKUP_DIR/database"
  cp -a "$DB_PATH" "$BACKUP_DIR/database/$(basename "$DB_PATH")"
  for suffix in -wal -shm; do
    if [[ -f "$DB_PATH$suffix" ]]; then
      cp -a "$DB_PATH$suffix" "$BACKUP_DIR/database/$(basename "$DB_PATH")$suffix"
    fi
  done
fi

mv -- "$APP_DIR" "$PREVIOUS_APP"
mv -- "$STAGE_DIR" "$APP_DIR"
DEPLOYED=1

install -m 0644 "$APP_DIR/hvmc-account-pool.service" "/etc/systemd/system/$SERVICE.service"
systemctl daemon-reload

log "Starting updated service..."
if ! systemctl restart "$SERVICE"; then
  rollback "systemd could not restart the service."
  die "Update rolled back. Previous version restored."
fi

# Read PORT from .env without executing the file.
PORT="$(sed -nE 's/^PORT=([0-9]+)$/\1/p' "$APP_ROOT/.env" | tail -n 1)"
PORT="${PORT:-8080}"

HEALTH_OK=0
for attempt in $(seq 1 20); do
  if curl --silent --show-error --fail --max-time 3 "http://127.0.0.1:$PORT/admin" >/dev/null 2>&1; then
    HEALTH_OK=1
    break
  fi
  sleep 2
done

if [[ "$HEALTH_OK" -ne 1 ]]; then
  rollback "health check failed at http://127.0.0.1:$PORT/admin."
  die "Update rolled back. The previous version was restored."
fi

DEPLOYED=0
rm -rf -- "$PREVIOUS_APP"

log "Update completed successfully."
log "Service: $SERVICE"
log "Health check: http://127.0.0.1:$PORT/admin"
log "Backup retained at: $BACKUP_DIR"
log "Check logs with: journalctl -u $SERVICE -n 100 --no-pager"
