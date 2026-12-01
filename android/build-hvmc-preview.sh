#!/usr/bin/env bash
set -Eeuo pipefail

# Builds the HVMC Android client from a pinned Amethyst source revision.
# debug is preview-only; release requires a dedicated HVMC signing keystore supplied via environment.

readonly UPSTREAM_URL="https://github.com/AngelAuraMC/Amethyst-Android.git"
readonly UPSTREAM_COMMIT="9423d6054115767b56de7ed0b83ed18fc1eba3c2"
readonly APP_ID="nl.bendemen.hvmc"
readonly APP_LABEL="HVMC"

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
AMETHYST_DIR="${AMETHYST_DIR:-${RUNNER_TEMP:-/tmp}/hvmc-amethyst-android}"
OUTPUT_DIR="${OUTPUT_DIR:-${ROOT_DIR}/artifacts/chromebook-${BUILD_VARIANT:-debug}}"
BUILD_VARIANT="${BUILD_VARIANT:-debug}"
[[ "$BUILD_VARIANT" == "debug" || "$BUILD_VARIANT" == "release" ]] || fail "BUILD_VARIANT must be debug or release."
if [[ "$BUILD_VARIANT" == "release" ]]; then
  [[ -n "${HVMC_KEYSTORE_PATH:-}" && -f "${HVMC_KEYSTORE_PATH}" ]] || fail "HVMC_KEYSTORE_PATH must point to the dedicated HVMC release keystore."
  [[ -n "${HVMC_KEYSTORE_PASSWORD:-}" && -n "${HVMC_KEY_ALIAS:-}" ]] || fail "HVMC_KEYSTORE_PASSWORD and HVMC_KEY_ALIAS are required for release signing."
fi

fail() { printf '[HVMC Android] ERROR: %s\n' "$*" >&2; exit 1; }
info() { printf '[HVMC Android] %s\n' "$*"; }

if [[ ! -d "$AMETHYST_DIR/.git" ]]; then
  rm -rf "$AMETHYST_DIR"
  mkdir -p "$(dirname "$AMETHYST_DIR")"
  git clone --no-checkout "$UPSTREAM_URL" "$AMETHYST_DIR"
fi

git -C "$AMETHYST_DIR" fetch --depth 1 origin "$UPSTREAM_COMMIT"
git -C "$AMETHYST_DIR" checkout --detach "$UPSTREAM_COMMIT"
git -C "$AMETHYST_DIR" submodule sync --recursive
git -C "$AMETHYST_DIR" submodule update --init --recursive

actual_commit="$(git -C "$AMETHYST_DIR" rev-parse HEAD)"
[[ "$actual_commit" == "$UPSTREAM_COMMIT" ]] || fail "Unexpected Amethyst revision: $actual_commit"

JRE_DIR="$AMETHYST_DIR/app_pojavlauncher/src/main/assets/components/jre"
[[ -d "$JRE_DIR" ]] || fail "JRE component directory missing. Fetch the pinned Amethyst JRE build artifact first."
find "$JRE_DIR" -type f -print -quit | grep -q . || fail "The upstream JRE component directory is empty."
[[ -x "$AMETHYST_DIR/gradlew" ]] || chmod +x "$AMETHYST_DIR/gradlew"

python3 - "$AMETHYST_DIR" "$APP_ID" "$APP_LABEL" <<'PY'
from pathlib import Path
import sys

root = Path(sys.argv[1])
app_id = sys.argv[2]
label = sys.argv[3]

gradle = root / "app_pojavlauncher/build.gradle"
source = gradle.read_text(encoding="utf-8")
old_package = "org.angelauramc.amethyst"
if old_package not in source:
    raise SystemExit("Pinned Amethyst build.gradle no longer contains the expected application ID.")
source = source.replace(old_package, app_id)
source = source.replace("org.angelauramc.amethyst.scoped.gamefolder.debug", f"{app_id}.scoped.gamefolder.debug")
source = source.replace("org.angelauramc.amethyst.scoped.controlfolder.debug", f"{app_id}.scoped.controlfolder.debug")
source = source.replace("org.angelauramc.amethyst.scoped.gamefolder", f"{app_id}.scoped.gamefolder")
source = source.replace("org.angelauramc.amethyst.scoped.controlfolder", f"{app_id}.scoped.controlfolder")

replacements = {
    'resValue "string", "app_name", "Amethyst (Debug)"': f'resValue "string", "app_name", "{label} (Debug)"',
    'resValue "string", "app_short_name", "Amethyst (Debug)"': f'resValue "string", "app_short_name", "{label} (Debug)"',
    'resValue "string", "app_name", "Amethyst"': f'resValue "string", "app_name", "{label}"',
    'resValue "string", "app_short_name", "Amethyst"': f'resValue "string", "app_short_name", "{label}"',
    'storeFile file("aamc_upload.jks")': 'storeFile file(System.getenv("HVMC_KEYSTORE_PATH") ?: "aamc_upload.jks")',
    'storePassword System.getenv("GPLAY_KEYSTORE_PASSWORD")': 'storePassword System.getenv("HVMC_KEYSTORE_PASSWORD")',
    'keyAlias "android_github_release"': 'keyAlias System.getenv("HVMC_KEY_ALIAS") ?: "hvmc_release"',
    'keyPassword System.getenv("GPLAY_KEYSTORE_PASSWORD")': 'keyPassword System.getenv("HVMC_KEYSTORE_PASSWORD")',
}
for old, new in replacements.items():
    if old not in source:
        raise SystemExit(f"Expected upstream branding entry not found: {old}")
    source = source.replace(old, new)
gradle.write_text(source, encoding="utf-8")

strings = root / "app_pojavlauncher/src/main/res/values/strings.xml"
xml = strings.read_text(encoding="utf-8")
old = '<string name="app_name" translatable="false">Amethyst</string>'
if old not in xml:
    raise SystemExit("Expected upstream app_name resource not found.")
strings.write_text(xml.replace(old, f'<string name="app_name" translatable="false">{label}</string>'), encoding="utf-8")

manifest = root / "app_pojavlauncher/src/main/AndroidManifest.xml"
manifest_xml = manifest.read_text(encoding="utf-8")
if 'android:allowBackup="true"' not in manifest_xml:
    raise SystemExit("Expected Amethyst backup setting not found; refusing an unsafe manifest patch.")
manifest.write_text(manifest_xml.replace('android:allowBackup="true"', 'android:allowBackup="false"'), encoding="utf-8")

if old_package in gradle.read_text(encoding="utf-8"):
    raise SystemExit("Upstream application ID replacement was incomplete.")
PY

# Overlay the HVMC Android account-pool client and lease-bound launch adapter.
python3 - "$ROOT_DIR" "$AMETHYST_DIR" <<'PY'
from pathlib import Path
import sys

repo = Path(sys.argv[1])
upstream = Path(sys.argv[2])
java_root = upstream / "app_pojavlauncher/src/main/java/net/kdt/pojavlaunch"
java_root.mkdir(parents=True, exist_ok=True)

for name in ("AccountPoolClient.java", "HvmcLaunchSession.java", "HvmcContentSync.java", "HvmcHomeActivity.java"):
    source = repo / "android/integration" / name
    if not source.is_file():
        raise SystemExit(f"Missing HVMC Android integration source: {source}")
    (java_root / name).write_text(source.read_text(encoding="utf-8"), encoding="utf-8")

# Route the Android app's first screen through the native HVMC home surface.
test_storage = java_root / "TestStorageActivity.java"
storage_source = test_storage.read_text(encoding="utf-8")
old_home = "new Intent(this, LauncherActivity.class)"
if storage_source.count(old_home) != 1:
    raise SystemExit("Pinned Amethyst TestStorageActivity flow changed; refusing an unsafe home-screen patch.")
test_storage.write_text(storage_source.replace(old_home, "new Intent(this, HvmcHomeActivity.class)"), encoding="utf-8")

manifest = upstream / "app_pojavlauncher/src/main/AndroidManifest.xml"
manifest_source = manifest.read_text(encoding="utf-8")
launcher_activity = """        <activity
            android:name=".LauncherActivity"
            android:label="@string/app_short_name"
            android:windowSoftInputMode="adjustResize"/>"""
if manifest_source.count(launcher_activity) != 1:
    raise SystemExit("Pinned Amethyst LauncherActivity manifest entry changed; refusing an unsafe patch.")
manifest_source = manifest_source.replace(
    launcher_activity,
    launcher_activity + """
        <activity
            android:name=".HvmcHomeActivity"
            android:exported="false"
            android:label="@string/app_name" />"""
)
manifest.write_text(manifest_source, encoding="utf-8")

main_activity = java_root / "MainActivity.java"
source = main_activity.read_text(encoding="utf-8")
old = "Tools.launchMinecraft(this, minecraftAccount, minecraftProfile, versionId, requiredJavaVersion);"
new = "HvmcLaunchSession.launch(this, minecraftAccount, minecraftProfile, versionId, requiredJavaVersion);"
if source.count(old) != 1:
    raise SystemExit("Pinned Amethyst MainActivity launch hook changed; refusing an unsafe patch.")
main_activity.write_text(source.replace(old, new), encoding="utf-8")

# Apply native HVMC launcher icon assets for legacy and adaptive-icon Android versions.
branding = repo / "android/branding"
res = upstream / "app_pojavlauncher/src/main/res"
(res / "drawable").mkdir(parents=True, exist_ok=True)
(res / "values").mkdir(parents=True, exist_ok=True)
(res / "mipmap-anydpi").mkdir(parents=True, exist_ok=True)
(res / "mipmap-anydpi-v26").mkdir(parents=True, exist_ok=True)
(res / "drawable/hvmc_launcher_foreground.xml").write_text(
    (branding / "hvmc_launcher_foreground.xml").read_text(encoding="utf-8"), encoding="utf-8")
(res / "values/hvmc_colors.xml").write_text(
    (branding / "hvmc_colors.xml").read_text(encoding="utf-8"), encoding="utf-8")
icon = (branding / "hvmc_launcher_icon.xml").read_text(encoding="utf-8")
(res / "mipmap-anydpi/ic_launcher.xml").write_text(icon, encoding="utf-8")
(res / "mipmap-anydpi/ic_launcher_round.xml").write_text(icon, encoding="utf-8")
adaptive = (branding / "ic_launcher_adaptive.xml").read_text(encoding="utf-8")
(res / "mipmap-anydpi-v26/ic_launcher.xml").write_text(adaptive, encoding="utf-8")
(res / "mipmap-anydpi-v26/ic_launcher_round.xml").write_text(adaptive, encoding="utf-8")

print("[HVMC Android] Account-pool, content sync and HVMC branding overlays applied.")
PY

info "Generating Amethyst language resources..."
(cd "$AMETHYST_DIR" && bash scripts/languagelist_updater.sh)

info "Building the HVMC Android $BUILD_VARIANT APK..."
(cd "$AMETHYST_DIR" && ./gradlew --no-daemon ":app_pojavlauncher:assemble${BUILD_VARIANT^}")

APK="$AMETHYST_DIR/app_pojavlauncher/build/outputs/apk/$BUILD_VARIANT/app_pojavlauncher-$BUILD_VARIANT.apk"
[[ -s "$APK" ]] || fail "Gradle completed but the expected debug APK was not created."

rm -rf "$OUTPUT_DIR"
mkdir -p "$OUTPUT_DIR"
cp "$APK" "$OUTPUT_DIR/HVMC-Chromebook-$BUILD_VARIANT.apk"
cp "$AMETHYST_DIR/LICENSE" "$OUTPUT_DIR/AMETHYST-LICENSE-LGPL-3.0.txt"

cat > "$OUTPUT_DIR/BUILD-PROVENANCE.txt" <<EOF
HVMC Chromebook $BUILD_VARIANT build
Status: $([[ "$BUILD_VARIANT" == "release" ]] && echo "RELEASE-SIGNED - PENDING DEVICE VALIDATION" || echo "EXPERIMENTAL - NOT FOR SCHOOL/PRODUCTION DEPLOYMENT")
Upstream: $UPSTREAM_URL
Upstream commit: $UPSTREAM_COMMIT
Upstream license: GNU LGPL v3
HVMC application ID: $APP_ID$([[ "$BUILD_VARIANT" == "debug" ]] && echo ".debug")
Displayed app label: $APP_LABEL
Build type: Android $BUILD_VARIANT build
Source modifications: HVMC launcher icon/name, Android Keystore account-pool client, one-time device authorization, Java runtime preflight, approved modpack sync with Git blob verification, lease-bound Minecraft session injection and heartbeat/release wrapper
Not implemented: approved in-app update enforcement, hiding all upstream configuration surfaces, full Chromebook device validation
Rebuild: run android/build-hvmc-preview.sh from the HVMC repository with JDK 21, Android SDK/NDK prerequisites, Gradle dependencies and the upstream JRE component artifact installed.
EOF

(cd "$OUTPUT_DIR" && sha256sum HVMC-Chromebook-Preview-debug.apk > SHA256SUMS.txt)
info "Preview artifact created: $OUTPUT_DIR"
