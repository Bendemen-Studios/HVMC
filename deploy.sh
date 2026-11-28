#!/usr/bin/env bash
set -Eeuo pipefail

APP_DIR="/opt/hvmc-account-pool"
SERVER_DIR="$APP_DIR/server"
SERVICE="hvmc-account-pool"
BACKUP_DIR="/opt/hvmc-backups"
MODE="${1:-updates}"

log() { printf '\n[%s] %s\n' "$(date '+%F %T')" "$*"; }
die() { printf '\nFOUT: %s\n' "$*" >&2; exit 1; }

[[ "$EUID" -eq 0 ]] || die "Voer dit script uit als root: sudo bash deploy.sh updates"
[[ -d "$APP_DIR/.git" ]] || die "Git-repository niet gevonden op $APP_DIR"
[[ -f "$APP_DIR/.env" ]] || die ".env ontbreekt; update afgebroken om configuratie te beschermen."
[[ -f "$SERVER_DIR/server.js" ]] || die "Actieve server/server.js ontbreekt."

exec 9>"$APP_DIR/.deploy.lock"
flock -n 9 || die "Er draait al een deploy-proces."

mkdir -p "$BACKUP_DIR"
STAMP="$(date +%Y%m%d-%H%M%S)"
BACKUP="$BACKUP_DIR/hvmc-deploy-$STAMP.tar.gz"
PREVIOUS_COMMIT="$(git -C "$APP_DIR" rev-parse HEAD)"

log "Maak volledige backup (inclusief .env en database, exclusief Git en node_modules)."
tar -czf "$BACKUP" --exclude='./.git' --exclude='./server/node_modules' -C "$APP_DIR" .
[[ -s "$BACKUP" ]] || die "Backup is niet aangemaakt."
log "Backup opgeslagen: $BACKUP"

if [[ "$MODE" != "updates" ]]; then
  die "Onbekende opdracht '$MODE'. Gebruik: sudo bash deploy.sh updates"
fi

cd "$APP_DIR"
git fetch origin main

# De enige bekende lokale tracked wijziging is de inmiddels op GitHub opgenomen
# null-check in admin.html. Bewaar deze eerst; andere tracked wijzigingen blokkeren.
mapfile -t CHANGED_FILES < <(git diff --name-only)
if (("${#CHANGED_FILES[@]}" > 0)); then
  if (("${#CHANGED_FILES[@]}" == 1)) && [[ "${CHANGED_FILES[0]}" == "server/public/admin.html" ]]; then
    cp -a "$SERVER_DIR/public/admin.html" "$BACKUP_DIR/admin-local-$STAMP.html"
    git restore --source=HEAD -- server/public/admin.html
    log "Lokale admin.html-wijziging apart geback-upt; GitHub-versie wordt gebruikt."
  else
    printf 'Lokale tracked wijzigingen gevonden:\n%s\n' "${CHANGED_FILES[*]}" >&2
    die "Update afgebroken. Onbekende lokale codewijzigingen worden niet overschreven."
  fi
fi

if ! git diff --cached --quiet; then
  die "Er staan staged wijzigingen klaar. Commit of herstel deze eerst."
fi

log "Werk main bij vanaf GitHub."
git pull --ff-only origin main

[[ -f "$SERVER_DIR/password-reset.js" ]] || die "Nieuwe password-reset module ontbreekt na update."
[[ -f "$SERVER_DIR/public/profile.html" ]] || die "Nieuwe profielpagina ontbreekt na update."

log "Controleer JavaScript-syntax."
node --check "$SERVER_DIR/server.js"
node --check "$SERVER_DIR/password-reset.js"
node --check "$SERVER_DIR/pc-management.js"
node --check "$SERVER_DIR/release-management.js"

log "Installeer productie-afhankelijkheden."
cd "$SERVER_DIR"
npm install --omit=dev

log "Voer tests uit."
npm test

log "Herstart $SERVICE."
systemctl restart "$SERVICE"
sleep 2
if ! systemctl is-active --quiet "$SERVICE"; then
  log "Service startte niet; herstel vorige Git-versie."
  cd "$APP_DIR"
  git reset --hard "$PREVIOUS_COMMIT"
  cd "$SERVER_DIR"
  npm install --omit=dev || true
  systemctl restart "$SERVICE" || true
  journalctl -u "$SERVICE" -n 60 --no-pager || true
  die "Deploy mislukt. Vorige codeversie is teruggezet. Backup: $BACKUP"
fi

log "Deploy geslaagd."
git -C "$APP_DIR" --no-pager log -1 --oneline
systemctl --no-pager --full status "$SERVICE" | head -18
log "Backup: $BACKUP"
