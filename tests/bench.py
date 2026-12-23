#!/usr/bin/env python3
"""Time the playlist lookups and save their responses, to compare before and after a change. Read-only.

Usage: JF_URL=... JF_KEY=... python3 tests/bench.py snapshot.json [earlier-snapshot.json]
The set of items looked up is taken from the earlier snapshot when one is given.
"""
import collections, json, os, statistics, sys, time, urllib.parse, urllib.request

URL, KEY = os.environ["JF_URL"].rstrip("/"), os.environ["JF_KEY"]


def get(path, **q):
    url = URL + path + ("?" + urllib.parse.urlencode(q) if q else "")
    req = urllib.request.Request(url, headers={"Authorization": f'MediaBrowser Token="{KEY}"'})
    with urllib.request.urlopen(req, timeout=120) as r:
        return json.loads(r.read())


def pick(uid):
    on, names, artists = collections.Counter(), {}, collections.defaultdict(set)
    for p in get("/Items", userId=uid, includeItemTypes="Playlist", recursive="true")["Items"]:
        for i in get(f"/Playlists/{p['Id']}/Items", userId=uid)["Items"]:
            on[i["Id"]] += 1
            for a in i.get("ArtistItems", []):
                artists[a["Id"]].add(i["Id"])
    ranked = sorted(artists, key=lambda a: (-len(artists[a]), a))
    unlisted = next(i["Id"] for i in get("/Items", userId=uid, includeItemTypes="Audio", recursive="true", limit=200)["Items"] if i["Id"] not in on)
    return {"song on many": f"Songs/{on.most_common(1)[0][0]}", "song on none": f"Songs/{unlisted}",
            "artist, most tracks": f"Artists/{ranked[0]}", "artist, one track": f"Artists/{ranked[-1]}"}


earlier = json.load(open(sys.argv[2])) if len(sys.argv) > 2 else {}
out, same = {}, True
for user in get("/Users"):
    uid = user["Id"]
    cases = {k: v["path"] for k, v in earlier[user["Name"]].items()} if earlier else pick(uid)
    out[user["Name"]] = {}
    for label, path in cases.items():
        times = []
        for _ in range(15):
            t = time.perf_counter()
            body = get(f"/BetterJellify/{path}/Playlists", userId=uid)
            times.append((time.perf_counter() - t) * 1000)
        out[user["Name"]][label] = {"path": path, "body": body}
        note = ""
        if earlier:
            match = body == earlier[user["Name"]][label]["body"]
            same &= match
            note = "same response" if match else "RESPONSE DIFFERS"
        print(f"{user['Name']:5} {label:20} {statistics.median(times):6.0f} ms  {len(body['Playlists']):3} playlists  {note}")
json.dump(out, open(sys.argv[1], "w"))
sys.exit(not same)
