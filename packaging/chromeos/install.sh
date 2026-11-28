#!/usr/bin/env bash
set -Eeuo pipefail

INSTALL_DIR="${HOME}/.local/opt/hvmc"
BIN_DIR="${HOME}/.local/bin"
APP_DIR="${HOME}/.local/share/applications"
ICON_DIR="${HOME}/.local/share/icons/hicolor/scalable/apps"
SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

fail() { printf 'HVMC-installatie mislukt: %s\n' "$*" >&2; exit 1; }
info() { printf '[HVMC] %s\n' "$*"; }

[[ "$(uname -s)" == "Linux" ]] || fail "Deze installer is bedoeld voor ChromeOS Linux (Crostini)."
[[ "$(uname -m)" == "x86_64" ]] || fail "Deze ChromeOS-build ondersteunt Intel/AMD x86_64-Chromebooks."
[[ -f "$SCRIPT_DIR/HVMC" ]] || fail "HVMC executable ontbreekt. Pak eerst het volledige ChromeOS-archief uit."

if [[ -r /etc/os-release ]]; then
  . /etc/os-release
  [[ "${ID:-}" == "debian" || " ${ID_LIKE:-} " == *" debian "* ]] || info "Niet-Debian Linux gedetecteerd; controleer handmatig de benodigde desktopbibliotheken."
fi

if ! command -v apt-get >/dev/null 2>&1; then
  fail "apt-get ontbreekt. Gebruik de Debian Linux-omgeving van ChromeOS (Crostini)."
fi

info "Benodigde Linux-grafische bibliotheken installeren..."
if [[ "$EUID" -eq 0 ]]; then
  APT=(apt-get)
elif command -v sudo >/dev/null 2>&1; then
  APT=(sudo apt-get)
else
  fail "sudo ontbreekt. Open de ChromeOS Linux-terminal en controleer de Crostini-installatie."
fi

"${APT[@]}" update
AUDIO_PACKAGE="libasound2"
if ! apt-cache show "$AUDIO_PACKAGE" >/dev/null 2>&1; then
  AUDIO_PACKAGE="libasound2t64"
fi
"${APT[@]}" install -y --no-install-recommends \
  libfontconfig1 libfreetype6 libgl1 libglx-mesa0 libx11-6 libxcb1 \
  libxext6 libxrender1 libxi6 libxrandr2 libxcursor1 libxinerama1 \
  libxkbcommon0 libx11-xcb1 libxcb-render0 libxcb-shape0 libxcb-xfixes0 \
  libice6 libsm6 "$AUDIO_PACKAGE"

mkdir -p "$INSTALL_DIR" "$BIN_DIR" "$APP_DIR" "$ICON_DIR"
install -m 0755 "$SCRIPT_DIR/HVMC" "$INSTALL_DIR/HVMC"
install -m 0644 "$SCRIPT_DIR/hvmc.svg" "$ICON_DIR/hvmc.svg"

cat > "$BIN_DIR/hvmc" <<'LAUNCHER'
#!/usr/bin/env bash
set -Eeuo pipefail
APP="${HOME}/.local/opt/hvmc/HVMC"
if [[ ! -x "$APP" ]]; then
  printf 'HVMC is niet geïnstalleerd of niet uitvoerbaar: %s\n' "$APP" >&2
  exit 1
fi
exec "$APP" "$@"
LAUNCHER
chmod 0755 "$BIN_DIR/hvmc"

sed "s|^Exec=hvmc$|Exec=${BIN_DIR}/hvmc|" "$SCRIPT_DIR/hvmc.desktop" > "$APP_DIR/hvmc.desktop"
chmod 0644 "$APP_DIR/hvmc.desktop"

info "HVMC is geïnstalleerd."
info "Open de ChromeOS-app launcher en zoek naar 'HVMC School Launcher'."
info "Je kunt de launcher ook starten met: ~/.local/bin/hvmc"
info "Minecraft wordt in de Crostini Linux-omgeving uitgevoerd; houd ChromeOS en Linux up-to-date."
