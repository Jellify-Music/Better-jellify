#!/bin/sh
# Builds from clean and zips the plugin as dist/better-jellify_<version>.zip
set -e
cd "$(dirname "$0")"
rm -rf dist Jellyfin.Plugin.BetterJellify/bin Jellyfin.Plugin.BetterJellify/obj
./build.sh
python3 - <<'PY'
import json, zipfile
version = json.load(open("meta.json"))["version"]
with zipfile.ZipFile(f"dist/better-jellify_{version}.zip", "w", zipfile.ZIP_DEFLATED) as z:
    z.write("dist/Jellyfin.Plugin.BetterJellify.dll", "Jellyfin.Plugin.BetterJellify.dll")
    z.write("meta.json", "meta.json")
    z.write("LICENSE", "LICENSE")
print(f"dist/better-jellify_{version}.zip")
PY
