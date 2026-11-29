#!/usr/bin/env python3
"""Refresh the HVMC Minecraft 26.3 Fabric mod set from Modrinth."""
import hashlib, json, os, pathlib, re, sys, urllib.parse, urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[1]
MODS = ROOT / "content" / "26.3" / "mods"
PROJECTS = [
    "fabric-api", "sodium", "immediatelyfast", "appleskin", "cloth-config",
    "drippy-loading-screen", "dynamic-fps", "entityculling", "fancymenu",
    "ferrite-core", "konkrete", "language-reload", "melody", "moreculling",
    "not-enough-animations", "quick-pack", "reeses-sodium-options", "sodium-extra",
]
def get_json(url):
    req=urllib.request.Request(url, headers={"User-Agent":"HVMC-Modpack-Updater/1.0 (Bendemen Studios)"})
    with urllib.request.urlopen(req, timeout=45) as r: return json.load(r)
def safe_name(name):
    if not name or pathlib.Path(name).name != name or name in (".",".."):
        raise ValueError("Unsafe Modrinth filename: "+str(name))
    return name
MODS.mkdir(parents=True, exist_ok=True)
manifest=[]
for slug in PROJECTS:
    query=urllib.parse.urlencode({"game_versions":json.dumps(["26.3"]), "loaders":json.dumps(["fabric"]), "version_type":"release"})
    versions=get_json(f"https://api.modrinth.com/v2/project/{slug}/version?{query}")
    if not versions:
        print(f"SKIP {slug}: no stable Fabric build for 26.3")
        continue
    version=versions[0]
    files=[f for f in version.get("files",[]) if f.get("primary")]
    if not files: files=version.get("files",[])
    if not files: print(f"SKIP {slug}: no downloadable file"); continue
    file=files[0]; filename=safe_name(file["filename"])
    dest=MODS/filename
    req=urllib.request.Request(file["url"],headers={"User-Agent":"HVMC-Modpack-Updater/1.0 (Bendemen Studios)"})
    with urllib.request.urlopen(req,timeout=120) as response, open(dest,"wb") as out:
        data=response.read()
        out.write(data)
    sha1=hashlib.sha1(data).hexdigest()
    if file.get("hashes",{}).get("sha1") and sha1.lower()!=file["hashes"]["sha1"].lower():
        dest.unlink(missing_ok=True); raise RuntimeError("SHA1 mismatch: "+filename)
    manifest.append({"project":slug,"version":version["version_number"],"filename":filename,"sha1":sha1,"url":file["url"]})
    print(f"OK {slug}: {version['version_number']} -> {filename}")
# Remove only old copies belonging to managed projects; keep custom HVMC mods untouched.
managed_prefixes=("fabric-api-","sodium-fabric-","ImmediatelyFast-","appleskin-","cloth-config-",
 "drippyloadingscreen_","dynamic-fps-","entityculling-","fancymenu_","ferritecore-",
 "konkrete_","language-reload-","melody_","moreculling-","notenoughanimations-",
 "quick-pack-","reeses-sodium-options-","sodium-extra-")
current={x["filename"] for x in manifest}
for old in MODS.glob("*.jar"):
    if old.name.startswith(managed_prefixes) and old.name not in current:
        old.unlink()
out=ROOT/"content"/"26.3"/"modrinth-lock.json"
out.write_text(json.dumps({"minecraft":"26.3","loader":"fabric","mods":manifest},indent=2)+"\n",encoding="utf-8")
print(f"Updated {len(manifest)} Modrinth mods; lockfile: {out}")
