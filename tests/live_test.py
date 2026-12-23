#!/usr/bin/env python3
"""Check the plugin against ground truth built from Jellyfin's own playlist endpoints. Read-only.

Usage: JF_URL=http://host:8097 JF_KEY=<api key> python3 tests/live_test.py
"""
import datetime, json, os, random, sys, time, urllib.error, urllib.parse, urllib.request
from collections import defaultdict

URL, KEY = os.environ["JF_URL"].rstrip("/"), os.environ["JF_KEY"]


def get(path, **q):
    url = URL + path + ("?" + urllib.parse.urlencode(q) if q else "")
    req = urllib.request.Request(url, headers={"Authorization": f'MediaBrowser Token="{KEY}"'})
    with urllib.request.urlopen(req, timeout=120) as r:
        return json.loads(r.read())


def status(path, key=KEY, **q):
    url = URL + path + ("?" + urllib.parse.urlencode(q) if q else "")
    headers = {"Authorization": f'MediaBrowser Token="{key}"'} if key else {}
    try:
        with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=120) as r:
            return r.status
    except urllib.error.HTTPError as e:
        return e.code


fails = []
def check(ok, what):
    if not ok:
        fails.append(what)
        print("FAIL", what)


random.seed(1)
timings = defaultdict(list)


def lookup(kind, item, uid):
    t = time.time()
    r = get(f"/BetterJellify/{kind}/{item}/Playlists", userId=uid)
    timings[kind].append(time.time() - t)
    return {p["Id"]: {x["Id"] for x in p["Tracks"]} for p in r["Playlists"]}


for user in get("/Users"):
    uid = user["Id"]
    playlists = get("/Items", userId=uid, includeItemTypes="Playlist", recursive="true")["Items"]
    contents = {p["Id"]: get(f"/Playlists/{p['Id']}/Items", userId=uid)["Items"] for p in playlists}
    songs, artists, names = defaultdict(set), defaultdict(lambda: defaultdict(set)), {}
    for pid, items in contents.items():
        for i in items:
            if i["Type"] != "Audio":
                continue
            songs[i["Id"]].add(pid)
            for a in i.get("ArtistItems", []) + i.get("AlbumArtists", []):
                artists[a["Id"]][pid].add(i["Id"])
                names[a["Id"]] = a["Name"]
    print(f"{user['Name']}: {len(playlists)} playlists, {len(songs)} songs, {len(artists)} artists on them")

    shared = sorted(songs, key=lambda s: -len(songs[s]))[:10]
    for s in set(shared + random.sample(sorted(songs), min(40, len(songs)))):
        got = lookup("Songs", s, uid)
        check(set(got) == songs[s], f"{user['Name']} song {s}: got {len(got)} want {len(songs[s])}")

    big = sorted(artists, key=lambda a: -len(artists[a]))[:10]
    for a in set(big + random.sample(sorted(artists), min(40, len(artists)))):
        got, want = lookup("Artists", a, uid), dict(artists[a])
        check(got == want, f"{user['Name']} artist {names[a]}: got {len(got)} playlists want {len(want)}")

    all_songs = get("/Items", userId=uid, includeItemTypes="Audio", recursive="true", limit=200)["Items"]
    unlisted = next(i for i in all_songs if i["Id"] not in songs)
    check(lookup("Songs", unlisted["Id"], uid) == {}, f"{user['Name']} unlisted song should match nothing")

zero = "00000000000000000000000000000001"
some_uid = get("/Users")[0]["Id"]
check(status(f"/BetterJellify/Songs/{zero}/Playlists", userId=some_uid) == 404, "unknown song -> 404")
check(status(f"/BetterJellify/Artists/{zero}/Playlists", userId=some_uid) == 404, "unknown artist -> 404")
check(status(f"/BetterJellify/Songs/{zero}/Playlists") == 400, "API key without userId -> 400")
check(status(f"/BetterJellify/Songs/{zero}/Playlists", key=None) == 401, "no token -> 401")

# NewMusic, against favourites and tracks read through Jellyfin's own endpoints
def paged(**q):
    out = []
    while True:
        r = get("/Items", recursive="true", startIndex=len(out), limit=2000, **q)
        out += r["Items"]
        if not r["Items"] or len(out) >= r["TotalRecordCount"]:
            return out


def expected_favourites(uid):
    ids = {a["Id"]: a["Name"] for a in get("/Artists", userId=uid, filters="IsFavorite")["Items"]}
    by_name = set()
    for i in paged(userId=uid, filters="IsFavorite", includeItemTypes="Audio,MusicAlbum"):
        credited = i.get("AlbumArtists", []) + (i.get("ArtistItems", []) if i["Type"] == "Audio" else [])
        for a in credited:
            by_name.add(a["Id"])
            ids.setdefault(a["Id"], a["Name"])
    return {k for k, v in ids.items() if v.lower() != "various artists"}


for user in get("/Users"):
    uid, name = user["Id"], user["Name"]
    favs = expected_favourites(uid)
    for by, days in (("released", 90), ("released", 3650), ("added", 30)):
        t = time.time()
        r = get("/BetterJellify/NewMusic", userId=uid, by=by, days=days, limit=500)
        took = time.time() - t
        since = (datetime.datetime.now(datetime.timezone.utc) - datetime.timedelta(days=days)).isoformat()[:19]
        field = "PremiereDate" if by == "released" else "DateCreated"
        want = set()
        if favs:
            tracks = paged(userId=uid, includeItemTypes="Audio", artistIds=",".join(sorted(favs)), fields="DateCreated")
            want = {i["Id"] for i in tracks if i.get(field, "")[:19] >= since}
        got = {x["Id"] for rel in r["Releases"] for x in rel["Tracks"]}
        complete = r["TotalReleases"] <= len(r["Releases"])
        check(got == want if complete else got <= want, f"{name} {by} {days}: got {len(got)} want {len(want)}")
        check(r["FavouriteArtistCount"] == len(favs), f"{name} favourites: got {r['FavouriteArtistCount']} want {len(favs)}")
        dates = [rel["Added" if by == "added" else "ReleaseDate"] for rel in r["Releases"]]
        check(dates == sorted(dates, reverse=True), f"{name} {by} {days}: not newest first")
        print(f"{name} {by} {days}d: {len(favs)} favourite artists, {r['TotalReleases']} releases, {len(got)} tracks, {took:.2f}s")

check(status("/BetterJellify/NewMusic", userId=some_uid, by="nonsense") == 400, "bad 'by' -> 400")
check(status("/BetterJellify/NewMusic", userId=some_uid, days=0) == 400, "days=0 -> 400")
check(status("/BetterJellify/NewMusic") == 400, "NewMusic with API key, no userId -> 400")

for kind, t in timings.items():
    print(f"{kind}: {len(t)} lookups, median {sorted(t)[len(t)//2]:.2f}s, max {max(t):.2f}s")
print("FAILED" if fails else "PASSED", len(fails))
sys.exit(bool(fails))
