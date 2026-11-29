#!/usr/bin/env python3
"""Safely refresh HVMC Minecraft 26.3 Fabric mods from stable Modrinth releases."""
import hashlib
import json
import pathlib
import shutil
import tempfile
import urllib.parse
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[1]
MODS = ROOT / "content" / "26.3" / "mods"
LOCK = ROOT / "content" / "26.3" / "modrinth-lock.json"
PROJECTS = [
    "fabric-api", "sodium", "immediatelyfast", "appleskin", "cloth-config",
    "drippy-loading-screen", "dynamic-fps", "entityculling", "fancymenu",
    "ferrite-core", "konkrete", "language-reload", "melody", "moreculling",
    "not-enough-animations", "quick-pack", "reeses-sodium-options", "sodium-extra",
]
MANAGED_PREFIXES = (
    "fabric-api-", "sodium-fabric-", "ImmediatelyFast-", "appleskin-",
    "cloth-config-", "drippyloadingscreen_", "dynamic-fps-", "entityculling-",
    "fancymenu_", "ferritecore-", "konkrete_", "language-reload-", "melody_",
    "moreculling-", "notenoughanimations-", "quick-pack-",
    "reeses-sodium-options-", "sodium-extra-",
)

def get_json(url):
    request = urllib.request.Request(url, headers={"User-Agent": "HVMC-Modpack-Updater/1.1"})
    with urllib.request.urlopen(request, timeout=45) as response:
        return json.load(response)

def safe_name(name):
    if not name or pathlib.Path(name).name != name or name in (".", ".."):
        raise ValueError("Unsafe Modrinth filename: " + str(name))
    return name

def main():
    MODS.mkdir(parents=True, exist_ok=True)
    staging = pathlib.Path(tempfile.mkdtemp(prefix="hvmc-26.3-mods-"))
    manifest = []
    unavailable = []
    try:
        for slug in PROJECTS:
            query = urllib.parse.urlencode({
                "game_versions": json.dumps(["26.3"]),
                "loaders": json.dumps(["fabric"]),
                "version_type": "release",
            })
            versions = get_json(f"https://api.modrinth.com/v2/project/{slug}/version?{query}")
            if not versions:
                unavailable.append(slug)
                print(f"REMOVE-OLD {slug}: no stable Fabric 26.3 release; old jar will not be retained")
                continue
            version = versions[0]
            files = [item for item in version.get("files", []) if item.get("primary")] or version.get("files", [])
            if not files:
                unavailable.append(slug)
                print(f"REMOVE-OLD {slug}: release has no downloadable file")
                continue
            file = files[0]
            filename = safe_name(file.get("filename"))
            request = urllib.request.Request(file["url"], headers={"User-Agent": "HVMC-Modpack-Updater/1.1"})
            with urllib.request.urlopen(request, timeout=120) as response:
                data = response.read()
            sha1 = hashlib.sha1(data).hexdigest()
            expected = file.get("hashes", {}).get("sha1")
            if expected and sha1.lower() != expected.lower():
                raise RuntimeError("SHA1 mismatch: " + filename)
            (staging / filename).write_bytes(data)
            manifest.append({
                "project": slug,
                "version": version["version_number"],
                "filename": filename,
                "sha1": sha1,
                "url": file["url"],
            })
            print(f"STAGED {slug}: {version['version_number']} -> {filename}")

        # Do not alter the live mod folder until every available download has passed SHA1 validation.
        keep = {entry["filename"] for entry in manifest}
        for old in MODS.glob("*.jar"):
            if old.name.startswith(MANAGED_PREFIXES) and old.name not in keep:
                old.unlink()
        for staged in staging.iterdir():
            shutil.move(str(staged), str(MODS / staged.name))

        LOCK.write_text(json.dumps({
            "minecraft": "26.3",
            "loader": "fabric",
            "mods": manifest,
            "unavailableStableProjects": unavailable,
            "updatedAt": __import__("datetime").datetime.now(__import__("datetime").timezone.utc).isoformat(),
        }, indent=2) + "\n", encoding="utf-8")
        print(f"Updated {len(manifest)} stable Modrinth mods; unavailable: {len(unavailable)}")
    finally:
        shutil.rmtree(staging, ignore_errors=True)

if __name__ == "__main__":
    main()

# Explicitly requested mod refresh: 2026-11-29.
