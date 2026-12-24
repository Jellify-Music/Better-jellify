#!/usr/bin/env python3
"""Adds a release to manifest.json, the Jellyfin plugin repository file.

Plugin details (guid, name, description...) come from meta.json, so the
manifest stays in step with the plugin. A version that is already listed is
replaced, and the newest version goes first.

    python3 scripts/update_manifest.py --manifest manifest.json \
        --zip dist/better-jellify_0.3.0.0.zip --url https://... \
        --changelog-file notes.md
"""
import argparse
import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PLUGIN_FIELDS = ("guid", "name", "description", "overview", "owner", "category")


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--manifest", required=True, type=Path)
    p.add_argument("--meta", default=ROOT / "meta.json", type=Path)
    p.add_argument("--zip", required=True, type=Path)
    p.add_argument("--url", required=True, help="public download URL of the zip")
    p.add_argument("--changelog-file", type=Path)
    p.add_argument("--timestamp", help="ISO 8601, UTC; defaults to now")
    a = p.parse_args()

    meta = json.loads(a.meta.read_text())
    manifest = json.loads(a.manifest.read_text()) if a.manifest.exists() else []

    plugin = next((x for x in manifest if x["guid"] == meta["guid"]), None)
    if plugin is None:
        plugin = {"versions": []}
        manifest.append(plugin)
    for field in PLUGIN_FIELDS:
        plugin[field] = meta[field]

    changelog = a.changelog_file.read_text().strip() if a.changelog_file else ""
    entry = {
        "version": meta["version"],
        "changelog": changelog,
        "targetAbi": meta["targetAbi"],
        "sourceUrl": a.url,
        "checksum": hashlib.md5(a.zip.read_bytes()).hexdigest(),
        "timestamp": a.timestamp
        or datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }

    versions = [v for v in plugin.get("versions", []) if v["version"] != entry["version"]]
    versions.append(entry)
    versions.sort(key=lambda v: tuple(int(n) for n in v["version"].split(".")), reverse=True)
    # Keep plugin fields first and versions last, as Jellyfin's own repository does.
    ordered = {k: plugin[k] for k in PLUGIN_FIELDS}
    ordered["versions"] = versions
    manifest[manifest.index(plugin)] = ordered

    a.manifest.write_text(json.dumps(manifest, indent=2) + "\n")
    print(f"{a.manifest}: {entry['version']} md5 {entry['checksum']}")


if __name__ == "__main__":
    main()
