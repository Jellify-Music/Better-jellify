#!/usr/bin/env python3
"""Check /BetterJellify/Info, and /BetterJellify/LetterIndex against the lists Jellyfin's own endpoints return. Read-only.

For every user, list (tracks by Name, albums and album artists by SortName) and scope (each music
library, and no library), it pages through the full list, works out where each letter starts and
how many items it has, and compares that with the index.

Usage: JF_URL=http://host:8096 JF_KEY=<api key> python3 tests/letter_index_test.py
"""
import json, os, sys, time, unicodedata, uuid, urllib.error, urllib.parse, urllib.request

URL, KEY = os.environ["JF_URL"].rstrip("/"), os.environ["JF_KEY"]
PAGE = 10000


def get(path, **q):
    url = URL + path + ("?" + urllib.parse.urlencode(q) if q else "")
    req = urllib.request.Request(url, headers={"Authorization": f'MediaBrowser Token="{KEY}"'})
    with urllib.request.urlopen(req, timeout=300) as r:
        return json.loads(r.read())


def status(path, **q):
    url = URL + path + ("?" + urllib.parse.urlencode(q) if q else "")
    try:
        with urllib.request.urlopen(urllib.request.Request(url, headers={"Authorization": f'MediaBrowser Token="{KEY}"'}), timeout=300) as r:
            return r.status
    except urllib.error.HTTPError as e:
        return e.code


fails = []
def check(ok, what):
    if not ok:
        fails.append(what)
        print("FAIL", what)


# The server sorts by CleanName for Name (the name without accents, lowercased) and by SortName.
def key_of(item, sort_by):
    if sort_by == "Name":
        name = unicodedata.normalize("NFKD", item["Name"] or "")
        return "".join(c for c in name if not unicodedata.combining(c)).lower()
    return item.get("SortName") or ""


def letter_of(key):
    c = key[:1].lower()
    return c.upper() if "a" <= c <= "z" else "#"


def full_list(path, **q):
    items, start = [], 0
    while True:
        page = get(path, **q, startIndex=start, limit=PAGE, fields="SortName", enableImages="false", enableUserData="false")
        items += page["Items"]
        start += PAGE
        if start >= page["TotalRecordCount"]:
            return items


def expected(items, sort_by):
    first, count = {}, {}
    for i, item in enumerate(items):
        letter = letter_of(key_of(item, sort_by))
        first.setdefault(letter, i)
        count[letter] = count.get(letter, 0) + 1
    return {letter: (first[letter], count[letter]) for letter in first}


CASES = [
    ("Audio", "Name", "/Items", None),
    ("Audio", "Name", "/Items", True),
    ("Audio", "Name", "/Items", False),
    ("Audio", "SortName", "/Items", None),
    ("MusicAlbum", "SortName", "/Items", None),
    ("MusicAlbum", "Name", "/Items", None),
    ("MusicArtist", "SortName", "/Artists/AlbumArtists", None),
]
some_uid = None
for user in get("/Users"):
    uid, name = user["Id"], user["Name"]
    some_uid = some_uid or uid
    libraries = [v["Id"] for v in get("/UserViews", userId=uid)["Items"] if v.get("CollectionType") == "music"]
    for kind, sort_by, path, favourite in CASES:
        for parent in [None, *libraries]:
            scope = {"parentId": parent} if parent else {}
            if favourite is not None:
                scope["isFavorite"] = str(favourite).lower()
            q = dict(userId=uid, sortBy=sort_by, sortOrder="Ascending", **scope)
            if path == "/Items":
                q.update(includeItemTypes=kind, recursive="true")
            items = full_list(path, **q)
            t = time.perf_counter()
            r = get("/BetterJellify/LetterIndex", userId=uid, includeItemTypes=kind, sortBy=sort_by, **scope)
            first_ms = (time.perf_counter() - t) * 1000
            t = time.perf_counter()
            again = get("/BetterJellify/LetterIndex", userId=uid, includeItemTypes=kind, sortBy=sort_by, **scope)
            cached_ms = (time.perf_counter() - t) * 1000
            label = f"{name} {kind} by {sort_by}{' in library' if parent else ''}{'' if favourite is None else f', isFavorite={favourite}'}"
            got = {e["Letter"]: (e["StartIndex"], e["Count"]) for e in r["Letters"]}
            want = expected(items, sort_by)
            check(r["TotalRecordCount"] == len(items), f"{label}: total {r['TotalRecordCount']} want {len(items)}")
            check(sum(c for _, c in got.values()) == len(items), f"{label}: counts add up to {sum(c for _, c in got.values())}")
            for letter in sorted(set(got) | set(want)):
                check(got.get(letter) == want.get(letter), f"{label}: {letter} got {got.get(letter)} want {want.get(letter)}")
            check(again == r, f"{label}: second answer differs")
            print(f"{label}: {len(items)} items, {len(got)} letters, {first_ms:.0f} ms, then {cached_ms:.0f} ms")

info = get("/BetterJellify/Info")
version = json.load(open(os.path.join(os.path.dirname(__file__), "..", "meta.json")))["version"]
check(info["Version"] == version, f"Info version {info['Version']} want {version}")
check("LetterIndex" in info["Features"], f"Info features {info['Features']} lack LetterIndex")
check(status("/BetterJellify/LetterIndex", userId=some_uid, includeItemTypes="Movie") == 400, "includeItemTypes=Movie -> 400")
check(status("/BetterJellify/LetterIndex", userId=some_uid, sortBy="Album") == 400, "sortBy=Album -> 400")
check(status("/BetterJellify/LetterIndex", userId=some_uid, parentId=uuid.uuid4().hex) == 404, "unknown parentId -> 404")
check(status("/BetterJellify/LetterIndex") == 400, "LetterIndex with API key, no userId -> 400")

print("FAILED" if fails else "PASSED", len(fails))
sys.exit(bool(fails))
