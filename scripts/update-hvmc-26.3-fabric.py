#!/usr/bin/env python3
"""Generate the official stable Fabric profile and runtime libraries for Minecraft 26.3."""
import json
import pathlib
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[1]
CONTENT = ROOT / "content" / "26.3"
VERSIONS = CONTENT / "versions"
LIBRARIES = CONTENT / "libraries"
API = "https://meta.fabricmc.net/v2/versions/loader/26.3"
UA = "HVMC-Fabric-Runtime/1.0"


def get_json(url):
    request = urllib.request.Request(url, headers={"User-Agent": UA})
    with urllib.request.urlopen(request, timeout=45) as response:
        return json.load(response)


def download(url, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    request = urllib.request.Request(url, headers={"User-Agent": UA})
    with urllib.request.urlopen(request, timeout=120) as response:
        data = response.read()
    if not data:
        raise RuntimeError("Empty download: " + url)
    destination.write_bytes(data)


def main():
    versions = get_json(API)
    stable = [item for item in versions if item.get("loader", {}).get("stable") is True]
    if not stable:
        raise RuntimeError("Fabric Meta has no stable loader for Minecraft 26.3")
    loader = stable[0]["loader"]["version"]
    profile = get_json(f"{API}/{loader}/profile/json")
    if profile.get("inheritsFrom") != "26.3":
        raise RuntimeError("Fabric profile does not inherit Minecraft 26.3")
    profile_id = profile.get("id", "")
    if not profile_id or "/" in profile_id or "\\" in profile_id:
        raise RuntimeError("Fabric Meta returned an invalid profile ID")

    profile_dir = VERSIONS / profile_id
    profile_path = profile_dir / f"{profile_id}.json"
    profile_dir.mkdir(parents=True, exist_ok=True)

    downloaded = []
    for library in profile.get("libraries", []):
        coordinate = library.get("name", "")
        parts = coordinate.split(":")
        if len(parts) < 3:
            continue
        group, artifact, version = parts[:3]
        classifier = parts[3] if len(parts) > 3 else None
        filename = artifact + "-" + version + (("-" + classifier) if classifier else "") + ".jar"
        relative = pathlib.Path(*group.split(".")) / artifact / version / filename
        destination = LIBRARIES / relative
        base = library.get("url", "https://maven.fabricmc.net/")
        if not base.endswith("/"):
            base += "/"
        download(base + relative.as_posix(), destination)
        downloaded.append({"coordinate": coordinate, "path": relative.as_posix()})

    profile_path.write_text(json.dumps(profile, indent=2) + "\n", encoding="utf-8")
    # Remove only the obsolete 26.2 profile from the 26.3 folder.
    old = VERSIONS / "fabric-loader-0.19.3-26.2"
    if old.exists() and old != profile_dir:
        import shutil
        shutil.rmtree(old)

    print(f"Fabric Loader {loader} profile installed for Minecraft 26.3")
    print(f"Profile: {profile_path.relative_to(ROOT)}")
    print(f"Fabric libraries downloaded: {len(downloaded)}")


if __name__ == "__main__":
    main()
