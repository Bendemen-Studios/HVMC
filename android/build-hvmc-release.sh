#!/usr/bin/env bash
set -Eeuo pipefail

# Builds a signed HVMC Android release-candidate APK from pinned Amethyst source.
# Production distribution remains blocked until the documented Chromebook release gates pass.

readonly UPSTREAM_URL="https://github.com/AngelAuraMC/Amethyst-Android.git"
readonly UPSTREAM_COMMIT="9423d6054115767b56de7ed0b83ed18fc1eba3c2"
readonly APP_ID="nl.bendemen.hvmc"
readonly APP_LABEL="HVMC School Launcher"

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
AMETHYST_DIR="${AMETHYST_DIR:-${RUNNER_TEMP:-/tmp}/hvmc-amethyst-android}"
OUTPUT_DIR="${OUTPUT_DIR:-${ROOT_DIR}/artifacts/android-release-candidate}"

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

SDK_DIR="${ANDROID_SDK_ROOT:-${ANDROID_HOME:-}}"
[[ -n "$SDK_DIR" && -d "$SDK_DIR/platform-tools" ]] || fail "ANDROID_SDK_ROOT/ANDROID_HOME must point to the installed Android SDK."
printf 'sdk.dir=%s\n' "$SDK_DIR" > "$AMETHYST_DIR/local.properties"

: "${HVMC_KEYSTORE_BASE64:?Missing GitHub secret HVMC_KEYSTORE_BASE64}"
: "${HVMC_KEYSTORE_PASSWORD:?Missing GitHub secret HVMC_KEYSTORE_PASSWORD}"
: "${HVMC_KEY_ALIAS:?Missing GitHub secret HVMC_KEY_ALIAS}"
mkdir -p "$AMETHYST_DIR/app_pojavlauncher"
printf '%s' "$HVMC_KEYSTORE_BASE64" | base64 --decode > "$AMETHYST_DIR/app_pojavlauncher/hvmc-release.jks"
[[ -s "$AMETHYST_DIR/app_pojavlauncher/hvmc-release.jks" ]] || fail "Decoded HVMC release keystore is empty."
chmod 600 "$AMETHYST_DIR/app_pojavlauncher/hvmc-release.jks"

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

replacements = {
    'resValue "string", "app_name", "Amethyst (Debug)"': f'resValue "string", "app_name", "{label} (Debug)"',
    'resValue "string", "app_short_name", "Amethyst (Debug)"': f'resValue "string", "app_short_name", "{label} (Debug)"',
    'resValue "string", "app_name", "Amethyst"': f'resValue "string", "app_name", "{label}"',
    'resValue "string", "app_short_name", "Amethyst"': f'resValue "string", "app_short_name", "{label}"',
}
for old, new in replacements.items():
    if old not in source:
        raise SystemExit(f"Expected upstream branding entry not found: {old}")
    source = source.replace(old, new)

old_signing = '''        customRelease {
            storeFile file("aamc_upload.jks")
            storePassword System.getenv("GPLAY_KEYSTORE_PASSWORD")
            keyAlias "android_github_release"
            keyPassword System.getenv("GPLAY_KEYSTORE_PASSWORD")
        }'''
new_signing = '''        customRelease {
            storeFile file("hvmc-release.jks")
            storePassword System.getenv("HVMC_KEYSTORE_PASSWORD")
            keyAlias System.getenv("HVMC_KEY_ALIAS")
            keyPassword System.getenv("HVMC_KEY_PASSWORD") ?: System.getenv("HVMC_KEYSTORE_PASSWORD")
        }'''
if old_signing not in source:
    raise SystemExit("Expected upstream customRelease signing config not found.")
source = source.replace(old_signing, new_signing)

for old, new in [
    ('resValue "string", "app_name", "Amethyst"', 'resValue "string", "app_name", "HVMC School Launcher"'),
    ('resValue "string", "app_short_name", "Amethyst"', 'resValue "string", "app_short_name", "HVMC"'),
]:
    if old not in source:
        raise SystemExit(f"Expected release branding entry not found: {old}")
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

for name in ("AccountPoolClient.java", "HvmcLaunchSession.java", "HvmcContentSync.java", "HvmcChromeOsUpdates.java"):
    source = repo / "android/integration" / name
    if not source.is_file():
        raise SystemExit(f"Missing HVMC Android integration source: {source}")
    (java_root / name).write_text(source.read_text(encoding="utf-8"), encoding="utf-8")

main_activity = java_root / "MainActivity.java"
source = main_activity.read_text(encoding="utf-8")
old = "Tools.launchMinecraft(this, minecraftAccount, minecraftProfile, versionId, requiredJavaVersion);"
new = "HvmcLaunchSession.launch(this, minecraftAccount, minecraftProfile, versionId, requiredJavaVersion);"
if source.count(old) != 1:
    raise SystemExit("Pinned Amethyst MainActivity launch hook changed; refusing an unsafe patch.")
source = source.replace(old, new)

# Run the official Google Play in-app update check whenever the launcher returns
# to the foreground. Managed Google Play remains the authority for school devices.
resume = """    public void onResume() {
        super.onResume();
        if(PREF_ENABLE_GYRO) mGyroControl.enable();"""
resume_new = """    public void onResume() {
        super.onResume();
        HvmcChromeOsUpdates.check(this);
        HvmcChromeOsUpdates.onResume(this);
        if(PREF_ENABLE_GYRO) mGyroControl.enable();"""
if source.count(resume) != 1:
    raise SystemExit("Pinned Amethyst onResume hook changed; refusing unsafe update integration.")
source = source.replace(resume, resume_new)
main_activity.write_text(source, encoding="utf-8")

# Add Play's official in-app update client. Production updates must be distributed
# with the same signing key through Managed Google Play.
gradle = upstream / "app_pojavlauncher/build.gradle"
build = gradle.read_text(encoding="utf-8")
dependency = "    implementation 'com.google.android.play:app-update:2.1.0'"
if dependency not in build:
    marker = "dependencies {"
    if build.count(marker) != 1:
        raise SystemExit("Pinned Gradle dependencies block changed; refusing unsafe Play update dependency patch.")
    build = build.replace(marker, marker + "\n" + dependency, 1)
    gradle.write_text(build, encoding="utf-8")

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

info "Building the signed Android release APK..."
(cd "$AMETHYST_DIR" && ./gradlew --no-daemon :app_pojavlauncher:assembleRelease)

APK="$AMETHYST_DIR/app_pojavlauncher/build/outputs/apk/release/app_pojavlauncher-release.apk"
[[ -s "$APK" ]] || fail "Gradle completed but the expected signed release APK was not created."

rm -rf "$OUTPUT_DIR"
mkdir -p "$OUTPUT_DIR"
cp "$APK" "$OUTPUT_DIR/HVMC-ChromeOS-Android.apk"
cp "$AMETHYST_DIR/LICENSE" "$OUTPUT_DIR/AMETHYST-LICENSE-LGPL-3.0.txt"

cat > "$OUTPUT_DIR/BUILD-PROVENANCE.txt" <<EOF
HVMC ChromeOS / Android release candidate
Status: SIGNED RELEASE CANDIDATE - NOT YET APPROVED FOR SCHOOL PRODUCTION DEPLOYMENT
Upstream: $UPSTREAM_URL
Upstream commit: $UPSTREAM_COMMIT
Upstream license: GNU LGPL v3
HVMC application ID: $APP_ID
Displayed app label: $APP_LABEL
Build type: Android release build, signed with the dedicated HVMC release keystore
Source modifications: HVMC launcher icon/name, Android Keystore account-pool client, one-time device authorization, Java runtime preflight, approved modpack sync with Git blob verification, lease-bound Minecraft session injection and heartbeat/release wrapper
Not completed: full HVMC-native launcher UI and Chromebook device validation. This is a signed release candidate, not an approved school production release. Google Play In-App Updates are integrated for Play-installed packages; Managed Google Play remains the school fleet update channel.
Rebuild: run android/build-hvmc-preview.sh from the HVMC repository with JDK 21, Android SDK/NDK prerequisites, Gradle dependencies and the upstream JRE component artifact installed.
EOF

(cd "$OUTPUT_DIR" && sha256sum HVMC-ChromeOS-Android.apk > SHA256SUMS.txt)
info "Preview artifact created: $OUTPUT_DIR"
