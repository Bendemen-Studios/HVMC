#!/bin/bash
# Run as the normal ChromeOS Linux user, never as root.
set -euo pipefail
if [[ "$(uname -m)" != x86_64 ]]; then echo "Deze ChromeOS Java-launcher vereist een x86_64 Linux-container."; exit 1; fi
if [[ "$(id -u)" == 0 ]]; then echo "Start zonder sudo."; exit 1; fi
command -v curl >/dev/null; command -v python3 >/dev/null; command -v sha256sum >/dev/null
root="$HOME/.local/share/Bendemen/HVMC-ChromeOS"
dest="$root/HVMC-chromeos-x86_64.AppImage"
mkdir -p "$root" "$HOME/.local/share/applications"
if [[ -f "$dest" ]]; then echo "HVMC is al geïnstalleerd; start de launcher voor updates."; exit 0; fi
tmp=$(mktemp -d "$root/.install.XXXXXX")
trap 'rm -rf -- "$tmp"' EXIT
tag=$(curl -fsSL --max-time 30 'https://accounts.hvmc.nl/v1/launcher/releases/launcher/current' | python3 -c 'import json,re,sys; d=json.load(sys.stdin); t=d["sourceRef"]; assert re.fullmatch(r"v[0-9]+\.[0-9]+",t) and t=="v"+d["version"]; print(t)')
asset="HVMC-chromeos-x86_64.AppImage"
url="https://github.com/Bendemen-Studios/HVMC/releases/download/$tag/$asset"
curl -fL --retry 2 --max-time 900 "$url" -o "$tmp/$asset"
curl -fsSL --max-time 30 "$url.sha256" -o "$tmp/$asset.sha256"
(cd "$tmp"; python3 -c 'import re,sys; s=open(sys.argv[1]+".sha256").read().split(); assert len(s)==2 and re.fullmatch(r"[a-fA-F0-9]{64}",s[0]) and s[1].lstrip("*")==sys.argv[1]; print(s[0]+"  "+sys.argv[1])' "$asset" | sha256sum --check)
chmod 700 "$tmp/$asset"
# -n preserves another concurrent installation.
mv -n "$tmp/$asset" "$dest"
# Desktop Exec quoting from the freedesktop spec. Reject unsafe home paths.
if [[ "$dest" == *$'\n'* || "$dest" == *'"'* || "$dest" == *'\'* || "$dest" == *'$'* || "$dest" == *'`'* || "$dest" == *'%'* ]]; then
  echo "Start handmatig: $dest --appimage-extract-and-run"; exit 0
fi
cat > "$HOME/.local/share/applications/hvmc-chromeos.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=HVMC School Launcher (ChromeOS)
Exec="$dest" --appimage-extract-and-run
Terminal=false
Categories=Game;
DESKTOP
echo "HVMC geïnstalleerd. Start via het ChromeOS Linux-appmenu of:"
printf '%q --appimage-extract-and-run\n' "$dest"
